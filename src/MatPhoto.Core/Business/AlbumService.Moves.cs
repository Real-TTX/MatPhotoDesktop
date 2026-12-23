using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Platform;

namespace MatPhoto.Core.Business;

/// <summary>Photos into albums: a move, a new album from chosen photos, two albums into one – and each of them back ("Rückgängig").</summary>
public static partial class AlbumService
{
    /// <summary>The last change of albums in the open library that can be taken back (Strg+Z); null when there is none.</summary>
    public static AlbumStep? LastStep => LibraryService.Session?.LastStep;

    /// <summary>
    /// Moves photos into an album (with their sidecars, a Live Photo with its video). One that cannot move stays and is named in the answer, the others move; the
    /// collections follow what moved, also when the move is stopped halfway (<paramref name="cancellationToken"/>: the answer says what moved until then).
    /// <paramref name="progress"/>: how many photos are done.
    /// </summary>
    public static async Task<PhotoChange> MovePhotosAsync(IReadOnlyCollection<long> ids, string albumPath, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var photos = session.Store.FindMany(ids);
        if (photos.Count == 0)
        {
            return PhotoChange.None;
        }

        await EnsureTakesPhotosAsync(session, albumPath, cancellationToken);
        return await MoveIntoAsync(session, photos, albumPath, made: null, progress, cancellationToken);
    }

    /// <summary>
    /// Makes an album (<see cref="CreateAsync"/>) and moves the photos into it, in one step for "Rückgängig". When no photo could move, the album goes again: the
    /// answer says why, and its path is null.
    /// </summary>
    public static async Task<(string? Path, PhotoChange Change)> CreateWithPhotosAsync(IReadOnlyCollection<long> ids, DateOnly? date, string title, string? parent = null,
        IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        var path = await CreateAsync(date, title, parent, CancellationToken.None); // stopped meanwhile: no photo moves, and the album goes again
        var change = PhotoChange.None;
        try
        {
            change = await MoveIntoAsync(session, session.Store.FindMany(ids), path, path, progress, cancellationToken);
        }
        finally
        {
            if (change.Done == 0)
            {
                await RemoveIfEmptyAsync(session, path);
                LibraryService.RaiseChanged();
            }
        }

        return (change.Done > 0 ? path : null, change);
    }

    private static async Task<PhotoChange> MoveIntoAsync(LibrarySession session, IReadOnlyList<PhotoRecord> photos, string albumPath, string? made, IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        var there = photos.Count(photo => photo.AlbumPath.Equals(albumPath, StringComparison.OrdinalIgnoreCase));
        var change = await session.Source.MovePhotosAsync(session.Store, photos, albumPath, progress, cancellationToken);
        var note = await CollectionService.FollowMovesAsync(session, change.Files);
        LibraryService.EnsureOpen(session);
        AlbumStep? step = null;
        if (change.Files.Count > 0)
        {
            var asked = photos.Select(photo => photo.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            step = session.KeepStep(new AlbumStep
            {
                Photos = [.. change.Files.Select(file => new MovedFile(file.From, file.To, asked.Contains(file.From)))],
                Emptied = [.. change.Files.Select(file => LibraryLayout.ParentOf(file.From)).Distinct(StringComparer.OrdinalIgnoreCase).Where(album => session.Store.PhotoPathsIn(album).Count == 0)],
                Made = made,
            });
            RememberTarget(session, albumPath);
        }

        LibraryService.RaiseChanged();
        return change.Result with
        {
            Note = note,
            Undo = step,
            AlreadyThere = there,
            IsStopped = cancellationToken.IsCancellationRequested && change.Done + change.Failed.Count + there < photos.Count,
        };
    }

    /// <summary>
    /// Merges an album into another one: its photos go into <paramref name="into"/>, the albums inside it too – one of a name that is there already is merged with
    /// that one –, and the empty album goes. What cannot move stays, in the album, and is named in the answer.
    /// </summary>
    public static async Task<PhotoChange> MergeAsync(string path, string into, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        EnsureAlbum(session, path);
        if (LibraryLayout.IsSameOrInside(into, path))
        {
            throw new BusinessException(T("Ein Album lässt sich nicht mit sich selbst oder einem Album darin zusammenführen.", "An album can’t be merged into itself or an album inside it."));
        }

        await EnsureTakesPhotosAsync(session, into, cancellationToken);
        var merge = new Merge(session, path, progress, cancellationToken);
        await merge.RunAsync(path, into);
        if (!KnownFolders(session.Store.Albums()).Contains(path))
        {
            await RemoveIfEmptyYearAsync(session, LibraryLayout.ParentOf(path), CancellationToken.None);
        }

        LibraryService.EnsureOpen(session);
        AlbumStep? step = null;
        if (merge.Files.Count > 0 || merge.Albums.Count > 0 || merge.Removed.Count > 0)
        {
            step = session.KeepStep(new AlbumStep
            {
                Photos = [.. merge.Files.Select(file => new MovedFile(file.From, file.To, IsAsked: true))],
                Albums = merge.Albums,
                Emptied = merge.Removed,
            });
            RememberTarget(session, into);
        }

        LibraryService.RaiseChanged();
        return new PhotoChange(merge.Files.Count, merge.Failed)
        {
            Note = merge.Note,
            Undo = step,
            IsStopped = cancellationToken.IsCancellationRequested && KnownFolders(session.Store.Albums()).Contains(path),
        };
    }

    /// <summary>One merge: what it moved so far, also when it stops halfway.</summary>
    private sealed class Merge(LibrarySession session, string path, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        public List<(string From, string To)> Files { get; } = [];

        public List<(string From, string To)> Albums { get; } = [];

        public List<string> Removed { get; } = [];

        public List<PhotoFailure> Failed { get; } = [];

        public string? Note { get; private set; }

        public async Task RunAsync(string from, string into)
        {
            var photos = session.Store.PhotoPathsIn(from).Where(photo => LibraryLayout.ParentOf(photo).Equals(from, StringComparison.OrdinalIgnoreCase))
                .Select(session.Store.FindByPath).OfType<PhotoRecord>().ToList();
            if (photos.Count > 0)
            {
                var before = Files.Count;
                try
                {
                    var change = await session.Source.MovePhotosAsync(session.Store, photos, into, progress is null ? null : new Report(done => progress.Report(before + done)), cancellationToken);
                    Files.AddRange(change.Files);
                    Failed.AddRange(change.Failed);
                    Note = await CollectionService.FollowMovesAsync(session, change.Files) ?? Note;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or StorageException or BusinessException)
                {
                    // the album they go into went meanwhile, the share is away: these stay, and what moved before is told
                    Failed.Add(new PhotoFailure(0, ex.Message.TrimEnd('.', ' ')));
                }
            }

            foreach (var inner in KnownFolders(session.Store.Albums()).Where(folder => LibraryLayout.ParentOf(folder).Equals(from, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).ToList())
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                // an album inside named like this one, merged into the folder this one lies in: its place there is this very album, so its photos go on into it
                var target = LibraryLayout.Join(into, LibraryLayout.NameOf(inner));
                if (target.Equals(path, StringComparison.OrdinalIgnoreCase))
                {
                    await RunAsync(inner, into);
                }
                else if (IsTaken(session, target))
                {
                    await RunAsync(inner, target);
                }
                else
                {
                    await MoveAlbumAsync(inner, target);
                }
            }

            if (!cancellationToken.IsCancellationRequested && !session.Store.PhotoPathsIn(from).Any() && !KnownFolders(session.Store.Albums()).Any(folder => folder.StartsWith(from + "/", StringComparison.OrdinalIgnoreCase)))
            {
                if (await RemoveIfEmptyAsync(session, from))
                {
                    Removed.Add(from);
                }
                else if (Failed.Count == 0)
                {
                    Note ??= F("„{0}“ bleibt, darin liegt noch etwas anderes", "“{0}” stays, something else is still in it", LibraryLayout.NameOf(from));
                }
            }
        }

        private async Task MoveAlbumAsync(string from, string to)
        {
            try
            {
                EnsureNamesTaken(session, to, null);
                await session.Source.RenameAlbumAsync(session.Store, from, to, CancellationToken.None);
                Albums.Add((from, to));
                FollowTargets(session, from, to);
                await CollectionService.FollowAlbumAsync(from, to, CancellationToken.None);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or StorageException or BusinessException)
            {
                Log.Warning($"Albums: {from} could not go into another album ({ex.GetType().Name})");
                Failed.Add(new PhotoFailure(0, $"{LibraryLayout.NameOf(from)}: {ex.Message.TrimEnd('.', ' ')}"));
            }
        }
    }

    /// <summary>Passes the progress on at once, on the thread that reports it.</summary>
    private sealed class Report(Action<int> action) : IProgress<int>
    {
        void IProgress<int>.Report(int value) => action(value);
    }

    /// <summary>
    /// "Rückgängig": puts back what a step moved – albums to their name and place, each photo into the album it came from (in a folder library under its old name)
    /// –, makes the albums again it removed, and removes the one it made when nothing else is in it. What is not where the step put it any more stays there, and
    /// the answer names it; what could not go back now, an album or a photo, waits in <see cref="PhotoChange.Undo"/>.
    /// </summary>
    public static async Task<PhotoChange> UndoAsync(AlbumStep step, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        if (!session.TakeStep(step))
        {
            throw new BusinessException(T("Das lässt sich nicht mehr rückgängig machen.", "This can’t be undone any more."));
        }

        var failed = new List<PhotoFailure>();
        var albums = new List<(string From, string To)>();
        var files = new List<(string From, string To)>();
        var left = new List<MovedFile>();
        var leftAlbums = new List<(string From, string To)>();
        string? note = null;
        try
        {
            foreach (var folder in step.Emptied.Where(folder => folder.Length > 0).OrderBy(folder => folder.Length))
            {
                if (!await session.Source.HasFolderAsync(session.Store, folder, cancellationToken))
                {
                    await session.Source.CreateAlbumAsync(session.Store, folder, CancellationToken.None);
                }
            }

            foreach (var (from, to) in step.Albums.Reverse())
            {
                try
                {
                    EnsureAlbum(session, to);
                    await RelocateAsync(session, to, from, "", CancellationToken.None);
                    albums.Add((to, from));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or StorageException or BusinessException)
                {
                    failed.Add(new PhotoFailure(0, $"{LibraryLayout.NameOf(to)}: {ex.Message.TrimEnd('.', ' ')}"));
                    if (ex is not BusinessException)
                    {
                        leftAlbums.Insert(0, (from, to)); // a photo of it open in another program: the next try may do
                    }
                }
            }

            // an album that went meanwhile (another computer's trash) does not come back because of a photo
            var gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in step.Photos.Select(file => LibraryLayout.ParentOf(file.From)).Where(folder => folder.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!await session.Source.HasFolderAsync(session.Store, folder, cancellationToken))
                {
                    gone.Add(folder);
                    failed.Add(new PhotoFailure(0, F("das Album „{0}“ gibt es nicht mehr", "the album “{0}” no longer exists", LibraryLayout.NameOf(folder))));
                }
            }

            // only a photo that is still where the step put it goes back
            var back = new List<(PhotoRecord Photo, string Path)>();
            foreach (var file in step.Photos.Where(file => !gone.Contains(LibraryLayout.ParentOf(file.From))))
            {
                if (session.Store.FindByPath(file.To) is { } photo)
                {
                    back.Add((photo, file.From));
                }
                else if (file.IsAsked)
                {
                    failed.Add(new PhotoFailure(0, F("{0} liegt nicht mehr dort", "{0} is no longer there", LibraryLayout.NameOf(file.To))));
                }
            }

            if (back.Count > 0)
            {
                var change = await session.Source.PutBackAsync(session.Store, back, progress, cancellationToken);
                files.AddRange(change.Files);
                failed.AddRange(change.Failed);
                var tried = back.Select(item => item.Photo.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                tried.ExceptWith(files.Select(file => file.From));
                left.AddRange(step.Photos.Where(file => tried.Contains(file.To)));
                note = await CollectionService.FollowMovesAsync(session, change.Files);
            }

            LibraryService.EnsureOpen(session);
            if (step.Made is { } made && left.Count == 0)
            {
                await RemoveIfEmptyAsync(session, made);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or StorageException or OperationCanceledException)
        {
            // MatPhoto or the share does not answer: what did not go back yet can be asked for again
            session.KeepStep(step with { Albums = [.. step.Albums.Where(album => !albums.Contains((album.To, album.From)))] });
            throw;
        }

        LibraryService.RaiseChanged();
        var askedFiles = step.Photos.Where(file => file.IsAsked).Select(file => file.To).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new PhotoChange(files.Count(file => askedFiles.Contains(file.From)), failed)
        {
            Note = note,
            Albums = albums,
            IsStopped = cancellationToken.IsCancellationRequested && left.Count > 0,
            Undo = left.Count > 0 || leftAlbums.Count > 0 ? session.KeepStep(step with { Photos = left, Albums = leftAlbums, Emptied = [] }) : null,
        };
    }

    /// <summary>Removes an album that holds nothing any more, and the year folder it leaves empty; false when something is still in it.</summary>
    private static async Task<bool> RemoveIfEmptyAsync(LibrarySession session, string path)
    {
        try
        {
            if (session.Store.PhotoPathsIn(path).Count > 0)
            {
                return false;
            }

            await session.Source.RemoveEmptyAlbumAsync(session.Store, path, CancellationToken.None);
            if (session.Store.HasAnythingIn(path))
            {
                return false;
            }

            await RemoveIfEmptyYearAsync(session, LibraryLayout.ParentOf(path), CancellationToken.None);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or StorageException or BusinessException)
        {
            Log.Warning($"Albums: the empty album {path} stays ({ex.GetType().Name})");
            return false;
        }
    }
}

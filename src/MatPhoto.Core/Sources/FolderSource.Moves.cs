using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Sources;

/// <summary>
/// Moving photos within a folder library: into an album, into the trash and back out of it. A photo goes whole or not at all – its file, its sidecars, the video of
/// a Live Photo –, one that cannot go now stays and is named, the others go on; the journal has a line for everything that moved, whatever happens after it.
/// </summary>
internal sealed partial class FolderSource
{
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);

    /// <summary>A photo a person asked to move, where it lies on this computer.</summary>
    private sealed record Asked(long Id, string Local)
    {
        public string FileName => Path.GetFileName(Local);
    }

    public Task<SourceChange> MovePhotosAsync(CatalogStore store, IReadOnlyList<PhotoRecord> photos, string albumPath, IProgress<int>? progress, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        var folder = LibraryLayout.ToLocal(root, albumPath);
        if (!HasFolder(folder))
        {
            throw new BusinessException(F("Das Album „{0}“ gibt es nicht mehr.", "The album “{0}” no longer exists.", LibraryLayout.NameOf(albumPath)));
        }

        var placed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return MoveEach(
            [.. photos.Where(photo => !photo.AlbumPath.Equals(albumPath, StringComparison.OrdinalIgnoreCase)).Select(photo => new Asked(photo.Id, LibraryLayout.ToLocal(root, photo.Path)))],
            unit => unit,
            unit => FreePaths(folder, unit, placed),
            (from, to) => IndexMove(store, from, to),
            (from, to) => Entry(JournalChange.Moved, to, from),
            progress,
            cancellationToken);
    }, CancellationToken.None); // a cancel answers what moved (MoveEach), it never throws

    public Task<SourceChange> PutBackAsync(CatalogStore store, IReadOnlyList<(PhotoRecord Photo, string Path)> photos, IProgress<int>? progress, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        var old = photos.ToDictionary(item => LibraryLayout.ToLocal(root, item.Photo.Path), item => LibraryLayout.ToLocal(root, item.Path), StringComparer.OrdinalIgnoreCase);
        var placed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return MoveEach(
            [.. photos.Select(item => new Asked(item.Photo.Id, LibraryLayout.ToLocal(root, item.Photo.Path)))],
            unit => unit,
            unit =>
            {
                // the names they had – the other half of a Live Photo beside the one asked for –, else free ones for both
                var first = old[unit[0]];
                IReadOnlyList<string> before = [.. unit.Select(file => old.GetValueOrDefault(file) ?? Path.ChangeExtension(first, Path.GetExtension(file)))];
                return before.Any(Path.Exists) ? FreePaths(Path.GetDirectoryName(first)!, before, placed) : before;
            },
            (from, to) => IndexMove(store, from, to),
            (from, to) => Entry(JournalChange.Moved, to, from),
            progress,
            cancellationToken);
    }, CancellationToken.None);

    /// <summary>Whether a folder is there – asked of a library that can be seen: a share that dropped answers "not there" to everything.</summary>
    private bool HasFolder(string local) =>
        Directory.Exists(local) || (Directory.Exists(LibraryLayout.DataDirectory(RootOrThrow)) ? false : throw new LibraryAwayException());

    private void IndexMove(CatalogStore store, string from, string to)
    {
        var album = LibraryLayout.ParentOf(to);
        store.Move(from, to, album, LibraryLayout.NameOf(to));
        store.AddFolder(album);
        if (store.FindByPath(to) is null)
        {
            Reindex(store, [to]); // the video of a Live Photo the index did not know yet
        }
    }

    public Task RemoveEmptyAlbumAsync(CatalogStore store, string albumPath, CancellationToken cancellationToken) => RemoveEmptyFolderAsync(store, albumPath, cancellationToken);

    public Task<SourceChange> TrashPhotosAsync(CatalogStore store, IReadOnlyList<PhotoRecord> photos, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        var trash = NewTrashFolder(root);
        var change = MoveEach(
            [.. photos.Select(photo => new Asked(photo.Id, LibraryLayout.ToLocal(root, photo.Path)))],
            // a person who trashes only the video of a Live Photo keeps the photo
            unit => MediaFormats.Of(unit[0])?.Kind == MediaKind.Photo ? unit : [unit[0]],
            unit => [.. unit.Select(file => Path.Combine(trash, Path.GetRelativePath(root, file)))],
            (from, _) => store.Delete([from]),
            (from, _) => Entry(JournalChange.Trashed, from),
            progress: null,
            cancellationToken);
        if (change.Files.Count == 0)
        {
            RemoveEmptyFolders(LibraryLayout.TrashDirectory(root));
        }

        return change;
    }, cancellationToken);

    public Task<SourceChange> RestoreAsync(CatalogStore store, IReadOnlyList<TrashEntry> entries, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        var trash = LibraryLayout.TrashDirectory(root);
        var placed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var change = MoveEach(
            [.. entries.Select(entry => Path.GetFullPath(Path.Combine(trash, entry.Id.Replace('/', Path.DirectorySeparatorChar))))
                .Where(file => LibraryLayout.IsSameOrInsideLocal(file, trash)).Select(file => new Asked(0, file))],
            unit => unit,
            unit =>
            {
                // trash/<when>/<its path>: back where it was
                var path = Path.GetRelativePath(trash, unit[0]);
                return FreePaths(Path.GetDirectoryName(Path.Combine(root, path[(path.IndexOf(Path.DirectorySeparatorChar) + 1)..]))!, unit, placed);
            },
            (_, to) =>
            {
                // a file an import discarded goes back into the import folder, where it waits again: no photo of the library
                if (!LibraryLayout.IsImportsPath(to))
                {
                    store.AddFolder(LibraryLayout.ParentOf(to));
                    Reindex(store, [to]);
                }
            },
            (_, to) => LibraryLayout.IsImportsPath(to) ? null : Entry(JournalChange.Restored, to),
            progress: null,
            cancellationToken);
        RemoveEmptyFolders(trash);
        return change;
    }, cancellationToken);

    /// <summary>
    /// Moves the files one after the other, each with what belongs to it (<paramref name="unitOf"/>: the file asked for first, then the other half of its Live
    /// Photo). A file that fails stays with its reason, the rest goes on – unless the library itself went away: then the rest stays at once instead of waiting for
    /// a share that does not answer. What moved is in the journal also when the index no longer takes it (the library closed meanwhile: the next scan finds it).
    /// A cancelled move answers what it did until then: the collections have to follow that.
    /// </summary>
    private SourceChange MoveEach(IReadOnlyList<Asked> asked, Func<IReadOnlyList<string>, IReadOnlyList<string>> unitOf, Func<IReadOnlyList<string>, IReadOnlyList<string>> targetsOf,
        Action<string, string> index, Func<string, string, JournalEntry?> line, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        var root = RootOrThrow;
        var wanted = asked.GroupBy(item => item.Local, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<(string From, string To)>();
        var failed = new List<PhotoFailure>();
        var lines = new List<JournalEntry>();
        var done = 0;
        var isAway = false;
        try
        {
            foreach (var item in wanted.Values)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                if (seen.Contains(item.Local))
                {
                    continue; // it went with the other half of its Live Photo
                }

                IReadOnlyList<string> unit = [item.Local];
                try
                {
                    if (isAway)
                    {
                        throw new LibraryAwayException();
                    }

                    if (LivePhotos.PairOf(item.Local) is { } pair)
                    {
                        unit = unitOf(pair.Still.Equals(item.Local, StringComparison.OrdinalIgnoreCase) ? [item.Local, pair.Video] : [item.Local, pair.Still]);
                    }

                    var targets = targetsOf(unit);
                    MoveTogether([.. unit.Zip(targets)]);
                    var moved = unit.Zip(targets, (from, to) => (From: LibraryLayout.ToLibrary(root, from), To: LibraryLayout.ToLibrary(root, to))).ToList();
                    files.AddRange(moved);
                    lines.AddRange(moved.Select(file => line(file.From, file.To)).OfType<JournalEntry>());
                    done += unit.Count(wanted.ContainsKey);
                    foreach (var (from, to) in moved)
                    {
                        index(from, to);
                    }
                }
                catch (System.Data.Common.DbException ex)
                {
                    Log.Warning($"Library {Library.Id}: {LibraryLayout.ToLibrary(root, item.Local)} moved, the index did not take it ({ex.GetType().Name}); the next scan does");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    isAway = isAway || !Directory.Exists(LibraryLayout.DataDirectory(root));
                    Log.Warning($"Library {Library.Id}: {LibraryLayout.ToLibrary(root, item.Local)} stays ({ex.GetType().Name})");
                    failed.AddRange(unit.Where(wanted.ContainsKey).Select(file => new PhotoFailure(wanted[file].Id, isAway ? LibraryAwayException.Text : ReasonOf(ex, Path.GetFileName(file)))));
                }

                seen.UnionWith(unit);
                progress?.Report(done + failed.Count);
            }
        }
        catch (LibraryClosedException)
        {
            Log.Info($"Library {Library.Id}: closed while photos moved; the next scan brings the index up to date");
        }
        finally
        {
            Journal(lines);
        }

        return new SourceChange(done, files, failed);
    }

    /// <summary>The library went away while photos moved (a share that dropped): the rest is not tried any more.</summary>
    private sealed class LibraryAwayException() : IOException(Text)
    {
        public static string Text => T("Die Bibliothek ist gerade nicht erreichbar", "The library cannot be reached right now");
    }

    private static string ReasonOf(Exception exception, string fileName) => exception switch
    {
        FileNotFoundException or DirectoryNotFoundException => F("{0} gibt es nicht mehr", "{0} no longer exists", fileName),
        IOException { HResult: SharingViolation or LockViolation } => F("{0} ist in einem anderen Programm geöffnet", "{0} is open in another program", fileName),
        UnauthorizedAccessException => F("{0}: kein Zugriff", "{0}: no access", fileName),
        _ => $"{fileName}: {exception.Message}",
    };

    /// <summary>
    /// Free paths in a folder for files that keep one name: <c>IMG_0001.HEIC</c> + <c>IMG_0001.MOV</c>, else <c>IMG_0001 (2)</c> for both. A pair takes only a name no
    /// other photo or video there has, whatever its ending – else its video would become the Live Photo of a stranger's picture. Files of one name from one folder
    /// (a RAW and its JPEG, moved one after the other) get one name here too (<paramref name="placed"/>) – the RAW beside a Live Photo, when it goes first, one the
    /// pair can take. <paramref name="isLivePhoto"/>: the video follows in a step of its own (an import).
    /// </summary>
    private static IReadOnlyList<string> FreePaths(string folder, IReadOnlyList<string> files, Dictionary<string, string>? placed = null, bool isLivePhoto = false)
    {
        var stem = Path.GetFileNameWithoutExtension(files.FirstOrDefault(file => MediaFormats.Of(file)?.Kind == MediaKind.Photo) ?? files[0]);
        var source = Path.Combine(Path.GetDirectoryName(files[0])!, stem);
        List<string> Named(string name) => [.. files.Select(file => Path.Combine(folder, name + Path.GetExtension(file)))];
        bool AreFree(string name) => !Named(name).Any(Path.Exists);
        if (placed?.GetValueOrDefault(source) is { } known && AreFree(known))
        {
            return Named(known);
        }

        var free = stem;
        for (var number = 2; !AreFree(free) || (LivePhotos.NamesakesOf(Path.Combine(folder, free + ".x")).Count > 0 && (files.Count > 1 || isLivePhoto || LivePhotos.HasPair(files[0]))); number++)
        {
            free = $"{stem} ({number})";
        }

        placed?[source] = free;
        return Named(free);
    }

    /// <summary>Moves files with their sidecars – all of them or none: when one cannot go, those that went before it go back.</summary>
    private static void MoveTogether(IReadOnlyList<(string From, string To)> files)
    {
        // what goes is settled before anything moves: whose Adobe's sidecar is depends on the photos beside it
        var steps = files.SelectMany(file => StepsOf(file.From, file.To)).ToList();
        foreach (var folder in files.Select(file => Path.GetDirectoryName(file.To)!).Distinct())
        {
            Directory.CreateDirectory(folder);
        }

        var done = new Stack<Step>();
        try
        {
            foreach (var step in steps)
            {
                step.Run();
                done.Push(step);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            while (done.TryPop(out var step))
            {
                try
                {
                    step.Undo();
                }
                catch (Exception back) when (back is IOException or UnauthorizedAccessException)
                {
                    Log.Warning($"{Path.GetFileName(step.To)} could not go back ({back.GetType().Name})");
                }
            }

            throw;
        }
    }

    /// <summary>The file, its own sidecar and Adobe's (<c>IMG_0001.xmp</c>: a copy when another photo of that name reads it too).</summary>
    private static IEnumerable<Step> StepsOf(string from, string to)
    {
        yield return new Step(from, to, StepKind.Photo);
        var hasOwn = File.Exists(LibraryLayout.SidecarOf(from));
        if (hasOwn)
        {
            yield return new Step(LibraryLayout.SidecarOf(from), LibraryLayout.SidecarOf(to), StepKind.Sidecar);
        }

        var adobe = LibraryLayout.AdobeSidecarOf(from);
        if (!File.Exists(adobe) || !LibraryLayout.MayUseAdobeSidecar(from))
        {
            yield break;
        }

        var format = MediaFormats.Of(from);
        var isShared = LivePhotos.NamesakesOf(from).Any(file => !file.Equals(from, StringComparison.OrdinalIgnoreCase) && MediaFormats.Of(file)?.Kind == format?.Kind);
        if (isShared && hasOwn && format?.IsRaw != true)
        {
            yield break; // its own says everything
        }

        // where Adobe's name is taken it becomes the photo's own
        var target = LibraryLayout.AdobeSidecarOf(to);
        if (File.Exists(target))
        {
            if (hasOwn)
            {
                yield break;
            }

            target = LibraryLayout.SidecarOf(to);
        }

        yield return new Step(adobe, target, isShared ? StepKind.SharedSidecar : StepKind.Sidecar);
    }

    private enum StepKind
    {
        /// <summary>The photo or video itself: never over another file, and not waited for when a program holds it.</summary>
        Photo,

        Sidecar,

        /// <summary>Copied: the photo that shares it keeps it.</summary>
        SharedSidecar,
    }

    private sealed record Step(string From, string To, StepKind Kind)
    {
        public void Run()
        {
            switch (Kind)
            {
                case StepKind.Photo:
                    File.Move(From, To);
                    break;
                case StepKind.Sidecar:
                    FileSwap.Move(From, To, overwrite: true);
                    break;
                default:
                    File.Copy(From, To, overwrite: true);
                    File.SetLastWriteTimeUtc(To, File.GetLastWriteTimeUtc(From));
                    break;
            }
        }

        public void Undo()
        {
            if (Kind == StepKind.SharedSidecar)
            {
                File.Delete(To);
            }
            else
            {
                FileSwap.Move(To, From);
            }
        }
    }
}

using ImageMagick;
using MatPhoto.Core.Files;
using MatPhoto.Core.Imaging;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Platform;
using MatPhoto.Core.Sources;

namespace MatPhoto.Core.Business;

/// <summary>
/// "In MatPixel öffnen": a photo goes to MatPixel as an order – a folder on this computer with the photo as MatPhoto shows it (MatPixel's docs/EDIT.md, "On one
/// computer: an order file") – and what MatPixel saves comes back into the library as a copy beside the original, which never changes. The orders are watched as
/// long as MatPhoto runs, also those of a run before; a result waits until its library is open and can be reached.
/// </summary>
public static class MatPixelService
{
    /// <summary>So many photos open at once at most.</summary>
    public const int MostPhotos = 10;

    /// <summary>Orders older than this go.</summary>
    internal static readonly TimeSpan OrderAge = TimeSpan.FromDays(30);

    /// <summary>An order that got no further than its folder (MatPhoto ended while it was made).</summary>
    private static readonly TimeSpan UnfinishedAge = TimeSpan.FromDays(1);

    /// <summary>How often the orders are looked at: while somebody may be working on one, else rarely, and without any hardly ever.</summary>
    private static readonly TimeSpan LookOften = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LookRarely = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LookWithoutOrders = TimeSpan.FromHours(1);

    /// <summary>The pause after a result that could not be taken over: doubled every time, up to the second.</summary>
    private static readonly TimeSpan FirstPause = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LongestPause = TimeSpan.FromMinutes(10);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly SemaphoreSlim Signal = new(0, 1);

    /// <summary>What this run knows about the results it saw: the one it is done with, and when the next try of one is due (only used under the gate).</summary>
    private static readonly Dictionary<string, string> Done = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (string Key, DateTimeOffset Again, TimeSpan Pause)> Waiting = new(StringComparer.Ordinal);

    private static CancellationTokenSource? _stop;
    private static Task _watching = Task.CompletedTask;
    private static volatile bool _tryAgain;

    /// <summary>A picture saved in MatPixel lies in the library now (raised on the thread of the watching).</summary>
    public static event EventHandler<MatPixelCopy>? CopyTaken;

    /// <summary>A picture saved in MatPixel cannot come into the library; the sentence says why (once per picture).</summary>
    public static event EventHandler<string>? CopyRefused;

    public static MatPixelState State => MatPixelProgram.State;

    /// <summary>MatLauncher is on this computer: it installs and updates MatPixel.</summary>
    public static bool HasLauncher => MatPixelProgram.HasLauncher;

    /// <summary>Where MatPixel can be downloaded.</summary>
    public static string ReleasesAddress => MatPixelProgram.ReleasesAddress;

    /// <summary>Opens MatPixel's page in MatLauncher; false without MatLauncher.</summary>
    public static bool ShowInLauncher() => MatPixelProgram.ShowInLauncher();

    /// <summary>A photo (no video) of a library that can be changed: its copy has to find a place there.</summary>
    public static bool CanOpen(PhotoRecord? photo) => photo?.Kind == MediaKind.Photo && LibraryService.CanWrite;

    // ---- To MatPixel -----------------------------------------------------------------------------------------------

    /// <summary>Opens each of the photos in MatPixel, one after the other; videos among them are passed over.</summary>
    public static async Task OpenAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        LibraryService.BindTo(session);
        session.EnsureWritable();
        var photos = session.Store.FindMany(ids).Where(photo => photo.Kind == MediaKind.Photo).OrderBy(photo => photo.TakenDate).ToList();
        if (photos.Count == 0)
        {
            throw new BusinessException(T("Wähle ein Foto.", "Choose a photo."));
        }

        if (photos.Count > MostPhotos)
        {
            throw new BusinessException(F("Wähle höchstens {0} Fotos.", "Choose {0} photos at most.", MostPhotos));
        }

        if (State != MatPixelState.Ready)
        {
            throw new BusinessException(T("MatPixel ist nicht installiert oder zu alt.", "MatPixel is not installed or too old."));
        }

        foreach (var photo in photos)
        {
            await OpenAsync(session, photo, cancellationToken);
        }
    }

    private static async Task OpenAsync(LibrarySession session, PhotoRecord photo, CancellationToken cancellationToken)
    {
        string? folder = null;
        try
        {
            var original = await session.Source.GetOriginalAsync(photo, cancellationToken);
            var develop = await DevelopService.GetAsync(photo.Id, cancellationToken);
            folder = MatPixelOrders.NewFolder();
            var order = await Task.Run(() => Write(session.Library, photo, original, develop, folder), cancellationToken);
            MatPixelProgram.Start(order);
            Look();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ImageDecodeException or MagickException or StorageException
                                              or System.ComponentModel.Win32Exception or InvalidOperationException and not LibraryClosedException)
        {
            RemoveUnused(folder);
            throw new BusinessException(F("{0} konnte nicht in MatPixel geöffnet werden: {1}", "{0} could not be opened in MatPixel: {1}", photo.FileName, exception.Message));
        }
        catch
        {
            RemoveUnused(folder);
            throw;
        }
    }

    private static void RemoveUnused(string? folder)
    {
        if (folder is not null)
        {
            MatPixelOrders.Remove(folder);
        }
    }

    /// <summary>
    /// The files of an order: the photo developed at its full size, upright, in sRGB – out of the pipeline of the export; a JPEG or PNG nobody developed that already
    /// lies so in its file goes as it is –, what MatPhoto remembers, then the order. Answers the path of the order.
    /// </summary>
    private static string Write(Library library, PhotoRecord photo, string original, DevelopSettings develop, string folder)
    {
        string name;
        if (develop.IsDefault && PhotoFacts.EndingAsItIs(original) is { } ending)
        {
            name = "photo" + ending;
            File.Copy(original, Path.Combine(folder, name));
        }
        else
        {
            // nothing of a RAW or a lossless file is lost on the way; a JPEG or HEIC is not made better by a file ten times its size
            var preset = PhotoFacts.IsLossless(original, photo.IsRaw)
                ? new ExportPreset { Format = ExportFormat.Png, LongEdge = 0 }
                : new ExportPreset { Format = ExportFormat.Jpeg, Quality = 95, LongEdge = 0 };
            name = preset.Format == ExportFormat.Png ? "photo.png" : "photo.jpg";
            File.WriteAllBytes(Path.Combine(folder, name), ExportService.Render(original, develop, preset));
        }

        var title = $"{Path.GetFileNameWithoutExtension(photo.FileName)} {T("(bearbeitet)", "(edited)")}";
        MatPixelOrders.Write(folder, new MatPixelOrder
        {
            Library = library.Id,
            Photo = PhotoKey.Of(photo),
            AlbumPath = photo.AlbumPath,
            Title = title,
            Marks = TakenOver(photo.Marks),
            Facts = PhotoFacts.Read(original, photo),
            IsUndated = photo.Traits.HasFlag(PhotoTraits.Undated),
        });
        return MatPixelOrders.WriteOrder(folder, name, photo.FileName, title, PlaceOf(library, photo.AlbumPath));
    }

    /// <summary>What a copy says like its original; the stars, the colour, the flag, the faces and the development are the original's own.</summary>
    private static PhotoMarks TakenOver(PhotoMarks marks) =>
        new() { Title = marks.Title, Caption = marks.Caption, Keywords = marks.Keywords, Creator = marks.Creator, Copyright = marks.Copyright };

    /// <summary>The name of the album as MatPhoto shows it; the photos beside the albums are the library's.</summary>
    private static string PlaceOf(Library library, string albumPath) => LibraryLayout.NameOf(albumPath) is { Length: > 0 } name ? name : library.Name;

    // ---- Back from MatPixel ----------------------------------------------------------------------------------------

    /// <summary>Watches the orders until <see cref="Stop"/> (the start of the app).</summary>
    public static void Start()
    {
        if (_stop is not null)
        {
            return;
        }

        var stop = _stop = new CancellationTokenSource();
        LibraryService.CurrentChanged += OnLibrary;
        LibraryService.StatusChanged += OnStatus;
        _watching = Task.Run(() => WatchAsync(stop.Token));
    }

    /// <summary>Ends the watching; a copy that is being written is waited for (a moment only).</summary>
    public static void Stop()
    {
        if (_stop is not { } stop)
        {
            return;
        }

        _stop = null;
        LibraryService.CurrentChanged -= OnLibrary;
        LibraryService.StatusChanged -= OnStatus;
        stop.Cancel();
        _watching.Wait(TimeSpan.FromSeconds(5));
    }

    private static void OnLibrary(object? sender, EventArgs e) => TryAgain();

    private static void OnStatus(object? sender, LibraryStatus status)
    {
        if (status.State == LibraryState.Ready)
        {
            TryAgain();
        }
    }

    /// <summary>The library opened or is back: what waited for it is due now.</summary>
    private static void TryAgain()
    {
        _tryAgain = true;
        Look();
    }

    private static void Look()
    {
        try
        {
            Signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // the next look is due already
        }
    }

    private static async Task WatchAsync(CancellationToken cancellationToken)
    {
        LibraryService.Unbind();
        while (!cancellationToken.IsCancellationRequested)
        {
            var next = LookRarely;
            try
            {
                next = await LookAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                Log.Error("The orders for MatPixel could not be looked at", exception);
            }

            try
            {
                await Signal.WaitAsync(next, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Takes over every new result of the library that is open and removes the old orders; answers when to look again.</summary>
    internal static async Task<TimeSpan> LookAsync(CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            if (_tryAgain)
            {
                _tryAgain = false;
                Waiting.Clear();
            }

            var next = LookWithoutOrders;
            foreach (var folder in MatPixelOrders.Folders())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (RemoveOld(folder))
                {
                    continue;
                }

                var touched = Directory.GetLastWriteTimeUtc(folder);
                next = Min(next, DateTime.UtcNow - touched < TimeSpan.FromDays(1) ? LookOften : LookRarely);
                if (MatPixelOrders.ReadResult(folder) is { } result)
                {
                    await TakeAsync(folder, result, cancellationToken);
                }
            }

            return next;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static TimeSpan Min(TimeSpan left, TimeSpan right) => left < right ? left : right;

    /// <summary>An order older than thirty days goes – but never a picture that still waits for its library.</summary>
    private static bool RemoveOld(string folder)
    {
        var age = AppClock.UtcNow - Directory.GetCreationTimeUtc(folder);
        if (age < UnfinishedAge || (age < OrderAge && MatPixelOrders.IsComplete(folder)))
        {
            return false;
        }

        if (MatPixelOrders.ReadResult(folder) is { } result && MatPixelOrders.Read(folder) is { } order && order.Taken != result.Key && LibraryService.Find(order.Library) is not null)
        {
            return false;
        }

        Done.Remove(folder);
        Waiting.Remove(folder);
        return MatPixelOrders.Remove(folder);
    }

    private static async Task TakeAsync(string folder, MatPixelResult result, CancellationToken cancellationToken)
    {
        if (Done.GetValueOrDefault(folder) == result.Key || (Waiting.TryGetValue(folder, out var waiting) && waiting.Key == result.Key && waiting.Again > DateTimeOffset.UtcNow))
        {
            return;
        }

        if (MatPixelOrders.Read(folder) is not { } order || order.Taken == result.Key)
        {
            Done[folder] = result.Key;
            return;
        }

        if (LibraryService.Session is not { } session || session.Library.Id != order.Library || LibraryService.Status.State != LibraryState.Ready
            || !session.Source.CanWrite || session.Store.GetState("last-scan") is null)
        {
            // it waits until its library is open, can be reached and was read once
            return;
        }

        try
        {
            var copy = await TakeOverAsync(session, folder, order, result, cancellationToken);
            Done[folder] = result.Key;
            Waiting.Remove(folder);
            LibraryService.RaiseChanged();
            CopyTaken?.Invoke(null, copy);
        }
        catch (Exception exception) when (exception is LibraryClosedException || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // the library closed: at its next opening
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or StorageException)
        {
            var isFirst = !Waiting.TryGetValue(folder, out var last) || last.Key != result.Key;
            var pause = isFirst ? FirstPause : Min(last.Pause * 2, LongestPause);
            Waiting[folder] = (result.Key, DateTimeOffset.UtcNow + pause, pause);
            if (isFirst)
            {
                Log.Info($"A picture of MatPixel waits: {exception.Message}");
                if (exception is StorageException { Kind: not StorageErrorKind.Unreachable })
                {
                    // MatPhoto answered no (the storage is full, the sign-in is gone): a person may have to do something
                    Refuse(order, exception);
                }
            }
        }
        catch (BusinessException exception)
        {
            // the next save, or the next start of MatPhoto, tries again
            Done[folder] = result.Key;
            Log.Warning($"A picture of MatPixel cannot be taken over: {exception.Message}");
            Refuse(order, exception);
        }
    }

    private static void Refuse(MatPixelOrder order, Exception exception) =>
        CopyRefused?.Invoke(null, F("{0} kam nicht ins Album: {1}", "{0} did not get into the album: {1}", order.Title, exception.Message));

    /// <summary>One result into the library of its order.</summary>
    private static async Task<MatPixelCopy> TakeOverAsync(LibrarySession session, string folder, MatPixelOrder order, MatPixelResult result, CancellationToken cancellationToken)
    {
        LibraryService.BindTo(session);
        var bytes = await ReadAsync(result.File, cancellationToken);
        var (extension, width, height) = PhotoFacts.Look(bytes) ?? throw new BusinessException(T("Das Bild ist kein lesbares JPEG oder PNG.", "The picture is not a readable JPEG or PNG."));
        var original = Find(session.Store, order.Photo) ?? (order.Photo.RemoteId is null ? session.Store.FindByPath(order.Photo.Path) : null);
        var before = order.Copy is { } known ? Find(session.Store, known) : null;

        // what the original says now, not when it was opened
        var marks = original is null ? order.Marks : TakenOver((await session.FindToChangeAsync([original.Id], cancellationToken)).FirstOrDefault()?.Marks ?? original.Marks);
        var temporary = Path.Combine(LinuxFiles.TemporaryFolder("matphoto-copy"), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            var file = Path.Combine(temporary, order.Title + extension);
            await File.WriteAllBytesAsync(file, PhotoFacts.Put(bytes, order.Facts, width, height), cancellationToken);
            if (order.IsUndated)
            {
                // the time of the file is all an undated photo has: its copy stays beside it
                File.SetLastWriteTimeUtc(file, DateTimeOffset.FromUnixTimeMilliseconds(order.Photo.Modified).UtcDateTime.AddSeconds(2));
            }

            if (!marks.Equals(PhotoMarks.Empty))
            {
                XmpSidecar.Write(file, marks, DevelopSettings.Default);
            }

            // the sidecar of a copy on a disk may move with it: never while a change of marks writes it (an upload keeps nobody from their stars)
            var picture = new EditedPicture(file, bytes, original, before, original?.AlbumPath ?? order.AlbumPath, MayTrash: !AccessPolicy.IsDeleteDisabled);
            var saved = before is not null && session.Source.Root is not null
                ? await session.ChangeOneByOneAsync(() => session.Source.SaveEditedAsync(session.Store, picture, cancellationToken), cancellationToken)
                : await session.Source.SaveEditedAsync(session.Store, picture, cancellationToken);
            var copy = KeyOf(session, saved.Path);
            MatPixelOrders.Write(folder, order with { Taken = result.Key, Copy = copy });
            if (saved.MovedFrom is { } from)
            {
                await CollectionService.FollowMovesAsync(session, [(from, saved.Path)]);
            }

            var album = LibraryLayout.ParentOf(saved.Path);
            return new MatPixelCopy(session.Library.Id, copy.Id, original?.Id, album, PlaceOf(session.Library, album), LibraryLayout.NameOf(saved.Path), saved.IsNew);
        }
        finally
        {
            DeleteQuietly(temporary);
        }
    }

    /// <summary>The picture; MatPixel may put its next one in the place of the file meanwhile.</summary>
    private static async Task<byte[]> ReadAsync(string file, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[stream.Length];
        await stream.ReadExactlyAsync(bytes, cancellationToken);
        return bytes;
    }

    /// <summary>The photo an order remembers: by its id at the server, else the very file – at its row, or wherever it moved to.</summary>
    private static PhotoRecord? Find(CatalogStore store, PhotoKey key)
    {
        if (key.RemoteId is { } remote)
        {
            return store.FindByRemoteId(remote);
        }

        return store.Find(key.Id) is { } known && key.Fits(known) ? known
            : store.WithSizes([key.Size]).Where(key.Fits)
                .OrderByDescending(photo => photo.Path.Equals(key.Path, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(photo => photo.FileName.Equals(LibraryLayout.NameOf(key.Path), StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();
    }

    /// <summary>The copy as it lies in the library now – told by its file when the index closed meanwhile.</summary>
    private static PhotoKey KeyOf(LibrarySession session, string path)
    {
        try
        {
            if (session.Store.FindByPath(path) is { } photo)
            {
                return PhotoKey.Of(photo);
            }
        }
        catch (LibraryClosedException)
        {
        }

        var file = session.Source.Root is { } root ? new FileInfo(LibraryLayout.ToLocal(root, path)) : null;
        return file is { Exists: true } ? new PhotoKey(0, path, file.Length, new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds(), null) : new PhotoKey(0, path, 0, 0, null);
    }

    private static void DeleteQuietly(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // the system cleans its temporary folder
        }
    }

    /// <summary>Tests: what a run of MatPhoto remembers is gone, as after a restart.</summary>
    internal static void ForgetForTests()
    {
        Done.Clear();
        Waiting.Clear();
        _tryAgain = false;
    }
}

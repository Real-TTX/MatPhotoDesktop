using SkiaSharp;
using ThixPhoto.Core.Imaging;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Business;

/// <summary>
/// A picture of a photo as JPEG. <see cref="IsStandIn"/>: not the picture its version names – MatPhoto could not develop the photo now and sent it undeveloped –,
/// so it is shown but kept nowhere (no cache on disk, none in memory) and asked for again next time.
/// </summary>
public sealed record PhotoPicture(byte[] Jpeg, bool IsStandIn);

/// <summary>
/// Thumbnails for the grid and previews for the loupe: developed with the photo's settings, kept in the cache (the library's own for thumbnails, so other
/// computers find them; this computer's for the large previews). A MatPhoto library takes the pictures its server made, kept per version of the server's
/// pictures (<see cref="PhotoRecord.PictureVersion"/>: a mark keeps them) – but never an undeveloped picture the server sent in place of the developed one.
/// </summary>
public static class ThumbnailService
{
    private const int MaxPreviewFiles = 1500;

    /// <summary>
    /// Raised when the engine draws a development differently only at the size of a preview, so this computer's previews of developed photos (and of every RAW)
    /// are made again (2: sharpening on the padded blur leaves no light line at the edges; a thumbnail's radius never drew one. 3: a RAW whose camera put a JPEG
    /// smaller than its sensor into it is previewed from its sensor data, like its full size and its exports).
    /// </summary>
    private const string PreviewRevision = "p3";

    /// <summary>How many thumbnails and previews of photos are made at once (before <see cref="Gate"/>: static fields start in the order they are written).</summary>
    private static readonly int PhotoSlots = Math.Clamp(Environment.ProcessorCount - 2, 2, 6);

    private static readonly SemaphoreSlim Gate = new(PhotoSlots);

    /// <summary>
    /// The posters of videos are made one at a time in the background (FFmpeg is heavy, a share slow), apart from the photos' slots, so videos never starve the
    /// photos' thumbnails; the poster of the video being opened has a slot of its own and never waits behind the grid's tiles.
    /// </summary>
    private static readonly SemaphoreSlim VideoGate = new(1);

    private static readonly SemaphoreSlim VideoPreviewGate = new(1);

    /// <summary>Every slot of the thumbnails, previews and posters.</summary>
    internal static int SlotCount => PhotoSlots + 2;

    /// <summary>The slots free now: all of them while nothing is being made (the UI tests wait for it before a library closes, and check that none was lost).</summary>
    internal static int FreeSlots => Gate.CurrentCount + VideoGate.CurrentCount + VideoPreviewGate.CurrentCount;
    private static readonly Lock BaseGate = new();
    private static readonly LinkedList<(string Key, SKBitmap Bitmap)> Bases = new();
    private static (string Key, SKBitmap Bitmap)? _full;

    /// <summary>The thumbnail of a photo as JPEG (null: a video without a poster – no engine, broken, no picture –, or a file that cannot be read).</summary>
    public static async Task<byte[]?> GetThumbnailAsync(PhotoRecord photo, CancellationToken cancellationToken = default) =>
        (await GetThumbnailPictureAsync(photo, cancellationToken))?.Jpeg;

    /// <summary>The thumbnail of a photo and whether it is a stand-in nothing may keep (<see cref="PhotoPicture.IsStandIn"/>).</summary>
    public static Task<PhotoPicture?> GetThumbnailPictureAsync(PhotoRecord photo, CancellationToken cancellationToken = default) =>
        GetAsync(photo, ThumbnailCache.ThumbnailEdge, shared: true, cancellationToken);

    /// <summary>The developed preview of a photo for the loupe (long edge <see cref="ThumbnailCache.PreviewEdge"/>) as JPEG.</summary>
    public static async Task<byte[]?> GetPreviewAsync(PhotoRecord photo, CancellationToken cancellationToken = default) =>
        (await GetAsync(photo, ThumbnailCache.PreviewEdge, shared: false, cancellationToken))?.Jpeg;

    /// <summary>
    /// The photo as it is, without development, at the size of the develop view (kept in memory for the last few photos: moving a slider develops this
    /// again and again).
    /// </summary>
    public static async Task<SKBitmap> GetBaseAsync(PhotoRecord photo, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        var key = $"{session.Library.Id}|{photo.Path}|{photo.Size}|{photo.Modified.ToUnixTimeMilliseconds()}";
        lock (BaseGate)
        {
            if (Bases.FirstOrDefault(entry => entry.Key == key) is { Bitmap: not null } cached)
            {
                return cached.Bitmap;
            }
        }

        var path = await session.Source.GetOriginalAsync(photo, cancellationToken);
        var bitmap = await Task.Run(() => ImageDecoder.Decode(path, ThumbnailCache.PreviewEdge), cancellationToken);
        lock (BaseGate)
        {
            Bases.AddFirst((key, bitmap));
            while (Bases.Count > 4)
            {
                // the bitmap may still be on the screen: the garbage collector frees it
                Bases.RemoveLast();
            }
        }

        return bitmap;
    }

    /// <summary>The photo as it is at its full size (zooming to 100 % and more); only the last photo is kept in memory.</summary>
    public static async Task<SKBitmap> GetFullAsync(PhotoRecord photo, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        var key = $"{session.Library.Id}|{photo.Path}|{photo.Size}|{photo.Modified.ToUnixTimeMilliseconds()}";
        lock (BaseGate)
        {
            if (_full is { } cached && cached.Key == key)
            {
                return cached.Bitmap;
            }
        }

        var path = await session.Source.GetOriginalAsync(photo, cancellationToken);
        var bitmap = await Task.Run(() => ImageDecoder.Decode(path, 0), cancellationToken);
        lock (BaseGate)
        {
            // the one before may still be on the screen: the garbage collector frees it
            _full = (key, bitmap);
        }

        return bitmap;
    }

    /// <summary>
    /// The size of the photo at full resolution, upright (its orientation applied): what 100 % shows and what the ratio of a crop is measured in. Read from the
    /// file's header (a RAW: its sensor) and turned like the decoded picture; the index learns it when it did not know it (a WebP, a GIF, a scan without EXIF)
    /// or knew it wrongly (EXIF an editor left behind).
    /// </summary>
    public static async Task<(int Width, int Height)> GetPixelSizeAsync(PhotoRecord photo, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        var picture = await GetBaseAsync(photo, cancellationToken);
        var path = await session.Source.GetOriginalAsync(photo, cancellationToken);
        var stored = await Task.Run(() => ImageDecoder.ReadStoredSize(path), cancellationToken);
        (int Width, int Height) size = stored is not { } file ? (picture.Width, picture.Height)
            : file.Width < file.Height == picture.Width < picture.Height ? file
            : (file.Height, file.Width);
        if (size != (photo.Width, photo.Height))
        {
            session.Store.UpdateSize(photo.Id, size.Width, size.Height);
        }

        return size;
    }

    /// <summary>Forgets what is cached in memory (another library, tests).</summary>
    public static void ClearMemory()
    {
        lock (BaseGate)
        {
            _full = null;
        }

        lock (BaseGate)
        {
            Bases.Clear();
        }
    }

    private static async Task<PhotoPicture?> GetAsync(PhotoRecord photo, int edge, bool shared, CancellationToken cancellationToken)
    {
        var session = LibraryService.Session;
        if (session is null)
        {
            return null;
        }

        var cache = shared ? session.Source.CacheDirectory : Path.Combine(AppPaths.LibraryDirectory(session.Library.Id), "previews");
        var key = KeyOf(photo, edge, shared);
        if (ThumbnailCache.Read(cache, key) is { } cached)
        {
            return new PhotoPicture(cached, IsStandIn: false);
        }

        // the slot is taken, used and given back on the thread pool, never through the caller's thread: a continuation posted to a UI dispatcher that has ended
        // meanwhile (the end of a UI test) never runs, its finally neither, and the slot was gone for good – with every slot gone, every later preview waited forever
        if (photo.Kind == MediaKind.Video && session.Source.MakesVideoPosters)
        {
            // before the photos' gate: a video waits for its own slot without holding one of theirs
            return await Task.Run(() => MakePosterAsync(session, photo, edge, shared, cache, key, cancellationToken), cancellationToken);
        }

        return await Task.Run(() => MakeAsync(session, photo, edge, shared, cache, key, cancellationToken), cancellationToken);
    }

    /// <summary>The poster of a video of a folder library made (or read from the cache once its slot is free), on the thread pool.</summary>
    private static async Task<PhotoPicture?> MakePosterAsync(LibrarySession session, PhotoRecord photo, int edge, bool shared, string cache, string key,
        CancellationToken cancellationToken)
    {
        if (!VideoService.IsAvailable)
        {
            return null;
        }

        var gate = shared ? VideoGate : VideoPreviewGate;
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (ThumbnailCache.Read(cache, key) is { } made)
            {
                return new PhotoPicture(made, IsStandIn: false);
            }

            // the index may know newer than the record of the grid (a failure found by another tile, an edit): the poster is made AND kept for that record –
            // never a picture of one edit under the key of another
            var known = session.Store.Find(photo.Id) is { } fresh && fresh.Path == photo.Path ? fresh : photo;
            var knownKey = KeyOf(known, edge, shared);
            if (knownKey != key && ThumbnailCache.Read(cache, knownKey) is { } kept)
            {
                return new PhotoPicture(kept, IsStandIn: false);
            }

            if (await VideoService.PosterAsync(session, known, edge, cancellationToken) is not { } bytes)
            {
                return null;
            }

            ThumbnailCache.Write(cache, knownKey, bytes);
            if (!shared)
            {
                TrimPreviews(cache);
            }

            return new PhotoPicture(bytes, IsStandIn: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // whatever it was, a tile without a poster – never a slot lost or an error out of the grid
            Log.Warning($"Poster of {photo.Path}: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The thumbnail or preview made (or read from the cache once a slot is free), with one of the slots of <see cref="Gate"/> (on the thread pool).</summary>
    private static async Task<PhotoPicture?> MakeAsync(LibrarySession session, PhotoRecord photo, int edge, bool shared, string cache, string key, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            if (ThumbnailCache.Read(cache, key) is { } made)
            {
                return new PhotoPicture(made, IsStandIn: false);
            }

            byte[] bytes;
            if (await session.Source.GetServerPreviewAsync(photo, thumbnail: shared, cancellationToken) is { } server)
            {
                if (server.IsUndeveloped)
                {
                    // the server could not develop the photo now: its picture without the development is shown, not kept under the version of the developed one
                    return new PhotoPicture(server.Jpeg, IsStandIn: true);
                }

                bytes = server.Jpeg;
            }
            else
            {
                if (photo.Kind == MediaKind.Video)
                {
                    return null;
                }

                var path = await session.Source.GetOriginalAsync(photo, cancellationToken);
                var develop = session.Store.DevelopOf(photo.Id);
                bytes = Render(path, develop, edge);
            }

            ThumbnailCache.Write(cache, key, bytes);
            if (!shared)
            {
                TrimPreviews(cache);
            }

            return new PhotoPicture(bytes, IsStandIn: false);
        }
        catch (Exception ex) when (ex is ImageDecodeException or IOException or UnauthorizedAccessException or Platform.StorageException or Video.VideoDecodeException)
        {
            Log.Warning($"Thumbnail of {photo.Path}: {ex.Message}");
            return null;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Deletes the thumbnails in this computer's cache of the open library that no photo shows any more (an older development, an older picture of the server,
    /// a photo that left the library): a change makes a new one under a new key. The library's own cache on a share stays as it is – another computer may show
    /// another version of a photo from it. A thumbnail written while this runs stays (the index may have changed meanwhile).
    /// </summary>
    internal static int TrimThumbnails(LibrarySession session)
    {
        var cache = session.Source.CacheDirectory;
        var own = Path.GetFullPath(AppPaths.LibraryDirectory(session.Library.Id)).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(cache).StartsWith(own, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(cache))
        {
            return 0;
        }

        var started = DateTime.UtcNow.AddMinutes(-1);
        var shown = session.Store.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items
            .Select(photo => KeyOf(photo, ThumbnailCache.ThumbnailEdge, shared: true))
            .ToHashSet(StringComparer.Ordinal);
        var deleted = 0;
        try
        {
            foreach (var file in new DirectoryInfo(cache).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                var key = file.Name.EndsWith(".jpg", StringComparison.Ordinal) ? Path.GetFileNameWithoutExtension(file.Name) : null;
                if ((key is null || !shown.Contains(key)) && file.LastWriteTimeUtc < started)
                {
                    file.Delete();
                    deleted++;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // next time
        }

        return deleted;
    }

    /// <summary>
    /// The key of a photo's picture in the cache: per development (a preview of a RAW or a developed photo also per the engine's preview revision) and – the
    /// pictures of a server – per the version of the server's pictures: it renders a photo anew when its engine changed, whatever this ThixPhoto's stamp says.
    /// </summary>
    internal static string KeyOf(PhotoRecord photo, int edge, bool shared)
    {
        if (photo.Kind == MediaKind.Video && photo.PictureVersion == 0)
        {
            // the poster of a video of a folder library: per its turn, mirror, range and poster as stored – never per the sound or its length, so a second
            // computer finds the poster of the shared cache without reading the video (vp1: the revision of the poster's rendering)
            var edit = photo.VideoEdit;
            var poster = string.Join('|', "vp1", ((photo.VideoRotation % 4) + 4) % 4, photo.VideoFlip ? 1 : 0, edit.TrimStartMs, edit.TrimEndMs?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
                edit.PosterTimeMs?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "");
            return ThumbnailCache.Key(photo.Path, photo.Size, photo.Modified, poster, edge);
        }

        var stamp = shared || (photo.EditStamp.Length == 0 && !photo.IsRaw) ? photo.EditStamp : photo.EditStamp + "|" + PreviewRevision;
        if (photo.PictureVersion != 0)
        {
            stamp += "|" + photo.PictureVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return ThumbnailCache.Key(photo.Path, photo.Size, photo.Modified, stamp, edge);
    }

    /// <summary>Decodes, develops and encodes a picture of at most <paramref name="edge"/> pixels.</summary>
    internal static byte[] Render(string path, DevelopSettings develop, int edge)
    {
        // a crop needs more pixels of the original to fill the edge
        var cropShare = Math.Max(develop.CropRight - develop.CropLeft, develop.CropBottom - develop.CropTop);
        var decodeEdge = develop.HasCrop ? (int)Math.Min(edge / Math.Max(0.2, cropShare), edge * 3) : edge;
        using var original = ImageDecoder.Decode(path, decodeEdge);
        using var developed = develop.IsDefault ? original.Copy() : DevelopEngine.Render(original, develop);
        using var fitted = ImageDecoder.Fit(developed.Copy(), edge);
        return ImageEncoder.Jpeg(fitted, edge > 1000 ? 88 : 80);
    }

    private static void TrimPreviews(string cache)
    {
        if (Random.Shared.Next(50) != 0)
        {
            return;
        }

        try
        {
            var files = new DirectoryInfo(cache).EnumerateFiles("*.jpg", SearchOption.AllDirectories).OrderByDescending(file => file.LastAccessTimeUtc).ToList();
            foreach (var file in files.Skip(MaxPreviewFiles))
            {
                file.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // next time
        }
    }
}

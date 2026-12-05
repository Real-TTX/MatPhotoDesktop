using System.Globalization;
using SkiaSharp;
using ThixPhoto.Core.Imaging;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Video;
using ThixPhoto.Core.Video.Playback;

namespace ThixPhoto.Core.Business;

/// <summary>
/// The videos of the open library: their posters (the tiles of a folder library, the first picture of the player), what the engine read from them, and the
/// way to read one again after it failed. The edits (Kürzen, Drehen, Ton, Titelbild), the copy, the still and the export follow the same rules of the video
/// format (docs/FORMAT.md "Videos") and come in later steps.
/// </summary>
public static class VideoService
{
    /// <summary>The input a test reads in place of the library's file (a read that hangs).</summary>
    internal static Func<PhotoRecord, Func<VideoInput>?>? InputForTests { get; set; }

    /// <summary>The time the background gives one video.</summary>
    internal static TimeSpan Deadline { get; set; } = VideoWork.BackgroundDeadline;

    /// <summary>Makes the player in place of the usual one (UI tests: <see cref="FakeVideoPlayer"/>; the snapshots: the engine without a sound device).</summary>
    internal static Func<PhotoRecord, IVideoPlayer>? PlayerFactory { get; set; }

    /// <summary>Says the engine is there or not in place of <see cref="VideoSupport"/> (UI tests).</summary>
    internal static bool? AvailableForTests { get; set; }

    /// <summary>Whether ThixPhoto plays and shows videos on this computer.</summary>
    public static bool IsAvailable => AvailableForTests ?? VideoSupport.IsAvailable;

    /// <summary>Why not (for the page: "Die Videowiedergabe ist auf diesem Computer nicht verfügbar (&lt;Grund&gt;).").</summary>
    public static string UnavailableReason => AvailableForTests is false ? "die Video-Bibliotheken fehlen" : VideoSupport.Error ?? "";

    /// <summary>
    /// The player of a video of the open library: it reads the file where the library has it (a folder library: the file itself; MatPhoto: its original,
    /// downloaded first as today), plays the range of the edit, leaves out the sound the edit removes, and stands in the crash guard while it opens.
    /// </summary>
    public static async Task<IVideoPlayer> CreatePlayerAsync(PhotoRecord photo, IProgress<WorkProgress>? progress, CancellationToken cancellationToken)
    {
        if (PlayerFactory is { } fake)
        {
            return fake(photo);
        }

        VideoSupport.EnsureAvailable();
        var session = LibraryService.RequireSession();
        var open = InputForTests?.Invoke(photo) ?? await session.Source.OpenVideoAsync(photo, progress, cancellationToken);
        var libraryId = session.Library.Id;
        return new FfmpegVideoPlayer(open, photo.VideoEdit, guard: () => VideoCrashGuard.Enter(libraryId, photo.Path));
    }

    /// <summary>
    /// A file of the video the system's player can open ("Mit dem Player des Systems öffnen"): a folder library's file itself, MatPhoto's original downloaded
    /// (later its H.264 rendition).
    /// </summary>
    public static Task<string> SystemPlayerFileAsync(PhotoRecord photo, CancellationToken cancellationToken = default) =>
        LibraryService.RequireSession().Source.GetOriginalAsync(photo, cancellationToken);

    /// <summary>
    /// The seek strip of a video (60 frames over its range, 90 px high): made once on a thread of its own with the crash guard and kept on this computer
    /// (<c>libraries/&lt;id&gt;/strips</c>, never on the share – it is made quickly and only for the video shown). Null when it cannot be made.
    /// </summary>
    public static async Task<StripSheet?> StripAsync(PhotoRecord photo, int durationMs, CancellationToken cancellationToken = default)
    {
        if (!IsAvailable || PlayerFactory is not null || durationMs <= 0)
        {
            return null;
        }

        var session = LibraryService.RequireSession();
        if (VideoCrashGuard.IsCrashed(session.Library.Id, photo.Path))
        {
            return null;
        }

        var key = ThumbnailCache.Key(photo.Path, photo.Size, photo.Modified, "strip1", durationMs);
        var folder = Path.Combine(AppPaths.LibraryDirectory(session.Library.Id), "strips");
        var sheetFile = Path.Combine(folder, key + ".jpg");
        var timesFile = Path.Combine(folder, key + ".txt");
        try
        {
            if (File.Exists(sheetFile) && File.Exists(timesFile))
            {
                return await Task.Run(() => ReadStrip(sheetFile, timesFile), cancellationToken);
            }

            var open = InputForTests?.Invoke(photo) ?? await session.Source.OpenVideoAsync(photo, null, cancellationToken);
            var libraryId = session.Library.Id;
            var strip = await VideoWork.RunAsync(open, input =>
            {
                using var guard = VideoCrashGuard.Enter(libraryId, photo.Path);
                return VideoFrames.Strip(input, durationMs);
            }, TimeSpan.FromSeconds(60), cancellationToken);
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(sheetFile, ImageEncoder.Jpeg(strip.Sheet, 80), cancellationToken);
            await File.WriteAllTextAsync(timesFile, string.Join(' ', strip.TimesMs.Prepend(strip.Columns).Prepend(strip.TileHeight).Prepend(strip.TileWidth)
                .Select(value => value.ToString(CultureInfo.InvariantCulture))), cancellationToken);
            return strip;
        }
        catch (Exception exception) when (exception is VideoDecodeException or IOException or UnauthorizedAccessException or Platform.StorageException)
        {
            Log.Warning($"Strip of {photo.Path}: {exception.Message}");
            return null;
        }
    }

    private static StripSheet? ReadStrip(string sheetFile, string timesFile)
    {
        var numbers = File.ReadAllText(timesFile).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(text => int.Parse(text, CultureInfo.InvariantCulture)).ToList();
        if (numbers.Count < 4 || SKBitmap.Decode(sheetFile) is not { } sheet)
        {
            return null;
        }

        return new StripSheet(sheet, numbers[0], numbers[1], numbers[2], numbers[3..]);
    }

    /// <summary>The video crashed ThixPhoto twice while it was read: it is not decoded by itself again (the page offers "Erneut versuchen").</summary>
    public static bool HasCrashed(PhotoRecord photo) =>
        LibraryService.Session is { } session && VideoCrashGuard.IsCrashed(session.Library.Id, photo.Path);

    /// <summary>"Erneut versuchen": a video that failed or crashed ThixPhoto is read again (its tile too).</summary>
    public static void Retry(long id)
    {
        var session = LibraryService.RequireSession();
        if (session.Store.Find(id) is { Kind: MediaKind.Video } photo)
        {
            VideoCrashGuard.Forgive(session.Library.Id, photo.Path);
            session.Store.ForgetVideoFacts(id);
        }
    }

    /// <summary>
    /// The poster of a video as a JPEG of at most <paramref name="edge"/> pixels: the frame of the poster rule (§2.3, <see cref="VideoEdit.PosterMs"/>), upright,
    /// then the person's turn and mirror like a photo's (<see cref="DevelopEngine.ApplyGeometry"/>). The same read keeps the facts in the index (the duration badge
    /// comes with the tile). Null – the tile keeps its play icon – when the engine is missing, the file is broken (kept as failed: not read again until it
    /// changes), crashed ThixPhoto, did not answer in time (tried again next time) or has no picture. Runs on a thread of its own with the crash guard.
    /// </summary>
    internal static async Task<byte[]?> PosterAsync(LibrarySession session, PhotoRecord photo, int edge, CancellationToken cancellationToken)
    {
        if (!VideoSupport.IsAvailable || photo.Video is { Failed: true } || VideoCrashGuard.IsCrashed(session.Library.Id, photo.Path))
        {
            return null;
        }

        var open = InputForTests?.Invoke(photo) ?? await session.Source.OpenVideoAsync(photo, null, cancellationToken);
        var libraryId = session.Library.Id;
        var edit = photo.VideoEdit;
        SKBitmap? picture;
        VideoFacts facts;
        try
        {
            (picture, facts) = await VideoWork.RunAsync(open, input =>
            {
                using var guard = VideoCrashGuard.Enter(libraryId, photo.Path);
                return VideoFrames.Poster(input, read => edit.PosterMs(read.DurationMs), edge);
            }, Deadline, cancellationToken);
        }
        catch (VideoDecodeException exception) when (!exception.IsStopped)
        {
            Log.Warning($"Video {photo.Path}: {exception.Message}");
            KeepFacts(session, photo, VideoFacts.Failure(exception.Message));
            return null;
        }
        catch (VideoDecodeException exception)
        {
            Log.Warning($"Video {photo.Path}: {exception.Message} (tried again next time)");
            return null;
        }

        KeepFacts(session, photo, facts);
        if (picture is null)
        {
            return null;
        }

        using (picture)
        {
            using var turned = DevelopEngine.ApplyGeometry(picture, DevelopSettings.Default with { Rotation = photo.VideoRotation, FlipHorizontal = photo.VideoFlip });
            using var fitted = ImageDecoder.Fit(turned.Copy(), edge);
            return ImageEncoder.Jpeg(fitted, edge > 1000 ? 88 : 80);
        }
    }

    /// <summary>The facts into the index – of the file as it was read; a library closed meanwhile takes nothing (its next tile reads them again).</summary>
    private static void KeepFacts(LibrarySession session, PhotoRecord photo, VideoFacts facts)
    {
        try
        {
            session.Store.SetVideoFacts(photo.Id, facts, photo.Size, photo.Modified);
        }
        catch (LibraryClosedException)
        {
            // the library was closed or switched while the video was read
        }
    }
}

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
    /// The seek strip of a video over a range (60 frames, 90 px high): made once on a thread of its own with the crash guard and kept on this computer
    /// (<c>libraries/&lt;id&gt;/strips</c>, never on the share – it is made quickly and only for the video shown; written atomically, a file that cannot be read
    /// is made again). Null when it cannot be made.
    /// </summary>
    public static async Task<StripSheet?> StripAsync(PhotoRecord photo, int startMs, int endMs, CancellationToken cancellationToken = default)
    {
        if (!IsAvailable || PlayerFactory is not null || endMs <= startMs)
        {
            return null;
        }

        var session = LibraryService.RequireSession();
        if (VideoCrashGuard.IsCrashed(session.Library.Id, photo.Path))
        {
            return null;
        }

        var key = ThumbnailCache.Key(photo.Path, photo.Size, photo.Modified, string.Create(CultureInfo.InvariantCulture, $"strip2|{startMs}|{endMs}"), StripCount);
        var folder = Path.Combine(AppPaths.LibraryDirectory(session.Library.Id), "strips");
        var sheetFile = Path.Combine(folder, key + ".jpg");
        var timesFile = Path.Combine(folder, key + ".txt");
        try
        {
            if (await Task.Run(() => ReadStrip(sheetFile, timesFile), cancellationToken) is { } kept)
            {
                return kept;
            }

            var open = InputForTests?.Invoke(photo) ?? await session.Source.OpenVideoAsync(photo, null, cancellationToken);
            var libraryId = session.Library.Id;
            var strip = await VideoWork.RunAsync(open, input =>
            {
                using var guard = VideoCrashGuard.Enter(libraryId, photo.Path);
                return VideoFrames.Strip(input, startMs, endMs, StripCount);
            }, TimeSpan.FromSeconds(60), cancellationToken);
            await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                WriteAtomically(sheetFile, ImageEncoder.Jpeg(strip.Sheet, 80));
                WriteAtomically(timesFile, System.Text.Encoding.UTF8.GetBytes(string.Join(' ', new[] { strip.TileWidth, strip.TileHeight, strip.Columns }
                    .Concat(strip.TimesMs).Select(value => value.ToString(CultureInfo.InvariantCulture)))));
            }, CancellationToken.None);
            return strip;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Log.Warning($"Strip of {photo.Path}: {exception.Message}");
            return null;
        }
    }

    /// <summary>The frames of a strip.</summary>
    internal const int StripCount = 60;

    /// <summary>A strip kept on this computer – null when there is none or it cannot be read (then both files go and it is made again).</summary>
    private static StripSheet? ReadStrip(string sheetFile, string timesFile)
    {
        if (!File.Exists(sheetFile) || !File.Exists(timesFile))
        {
            return null;
        }

        try
        {
            var numbers = File.ReadAllText(timesFile).Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(text => int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture)).ToList();
            if (numbers.Count == 3 + StripCount && numbers[0] > 0 && numbers[1] > 0 && numbers[2] > 0 && SKBitmap.Decode(sheetFile) is { } sheet)
            {
                var rows = (StripCount + numbers[2] - 1) / numbers[2];
                if (sheet.Width == numbers[0] * Math.Min(numbers[2], StripCount) && sheet.Height == numbers[1] * rows)
                {
                    return new StripSheet(sheet, numbers[0], numbers[1], numbers[2], numbers[3..]);
                }

                sheet.Dispose();
            }
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Strip {timesFile}: {exception.Message}");
        }

        try
        {
            File.Delete(sheetFile);
            File.Delete(timesFile);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // made again over it
        }

        return null;
    }

    private static void WriteAtomically(string path, byte[] bytes)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>
    /// Saves what a person set on a video (the video view): only what the view changed since <see cref="VideoEditChange.FromEdit"/> goes onto what the library
    /// has – into the sidecar (and a journal line) or to MatPhoto –, then into the index. One save after the other per library (as the marks). Answers what the
    /// library has now.
    /// </summary>
    public static async Task<VideoEditWritten> SaveEditAsync(long id, VideoEditChange change, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var written = await session.ChangeOneByOneAsync(async () =>
        {
            var photo = session.Store.Find(id) ?? throw new BusinessException("Dieses Video gibt es nicht mehr.");
            if (photo.Kind != MediaKind.Video)
            {
                throw new BusinessException("Nur Videos werden so bearbeitet.", "video");
            }

            var result = await session.Source.WriteVideoEditAsync(session.Store, photo, change, cancellationToken);
            session.Store.UpdateMarks([(id, result.Marks, result.Develop, result.SidecarModified)]);
            session.Store.UpdateVideoEdits([(id, result.Edit)]);
            return result;
        }, cancellationToken);
        LibraryService.RaiseChanged();
        return written;
    }

    /// <summary>Why videos of the open library cannot be edited here although it can be changed (an older MatPhoto); null: they can.</summary>
    public static string? EditBlockedReason() =>
        LibraryService.Session is { Source.CanEditVideos: false } ? "Zum Bearbeiten von Videos braucht MatPhoto ein Update." : null;

    /// <summary>Where the edits of a video are kept, in words (the foot of the panel "Bearbeiten").</summary>
    public static string EditFooter(PhotoRecord video) => LibraryService.Session?.Source.MakesVideoPosters == false
        ? "Das Original bleibt unverändert. MatPhoto speichert die Änderungen."
        : $"Das Original bleibt unverändert. Die Änderungen stehen in {video.FileName}.xmp.";

    /// <summary>An edit a library takes (amendment 2): a range of at least 100 ms, no time below 0.</summary>
    public static void EnsureValid(VideoEdit edit)
    {
        if (edit.TrimStartMs < 0 || edit.TrimEndMs < 0 || edit.PosterTimeMs < 0)
        {
            throw new BusinessException("Eine Zeit kann nicht vor dem Anfang des Videos liegen.", "video");
        }

        if (edit.TrimEndMs is { } end && end < edit.TrimStartMs + VideoEdit.MinRangeMs)
        {
            throw new BusinessException("Der Ausschnitt muss mindestens 0,1 s lang sein.", "trimEndMs");
        }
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
            Timeouts.TryRemove(TimeoutKey(session, photo), out _);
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
        // a voice memo is known (its facts say so): no picture to read
        if (!VideoSupport.IsAvailable || photo.Video is { Failed: true } or { HasVideo: false } || VideoCrashGuard.IsCrashed(session.Library.Id, photo.Path)
            || TimedOutTooOften(session, photo))
        {
            return null;
        }

        var libraryId = session.Library.Id;
        var edit = photo.VideoEdit;
        SKBitmap? picture;
        VideoFacts facts;
        try
        {
            var open = InputForTests?.Invoke(photo) ?? await session.Source.OpenVideoAsync(photo, null, cancellationToken);
            (picture, facts) = await VideoWork.RunAsync(open, input =>
            {
                using var guard = VideoCrashGuard.Enter(libraryId, photo.Path);
                return VideoFrames.Poster(input, read => edit.PosterMs(read.DurationMs), edge);
            }, Deadline, cancellationToken);
        }
        catch (VideoDecodeException exception) when (exception.IsStopped)
        {
            // a share away, a read that did not answer: nothing about the file – tried again, a few times
            CountTimeout(session, photo);
            Log.Warning($"Video {photo.Path}: {exception.Message} (tried again next time)");
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Platform.StorageException or LibraryClosedException)
        {
            Log.Warning($"Video {photo.Path}: {exception.Message} (tried again next time)");
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // the engine could not read it: kept as broken until the file changes ("Erneut versuchen" reads it again)
            Log.Warning($"Video {photo.Path}: {exception.GetType().Name}: {exception.Message}");
            KeepFacts(session, photo, VideoFacts.Failure(exception.Message));
            return null;
        }

        Timeouts.TryRemove(TimeoutKey(session, photo), out _);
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

    /// <summary>A video whose reading did not answer this often is not read by itself again until its file changes or "Erneut versuchen".</summary>
    internal const int TimeoutsToGiveUp = 2;

    /// <summary>The reads that did not answer, per library, file, size and time (this run only).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Timeouts = new(StringComparer.Ordinal);

    private static string TimeoutKey(LibrarySession session, PhotoRecord photo) =>
        string.Create(CultureInfo.InvariantCulture, $"{session.Library.Id:N}|{photo.Path}|{photo.Size}|{photo.Modified.ToUnixTimeMilliseconds()}");

    private static bool TimedOutTooOften(LibrarySession session, PhotoRecord photo) => Timeouts.GetValueOrDefault(TimeoutKey(session, photo)) >= TimeoutsToGiveUp;

    private static void CountTimeout(LibrarySession session, PhotoRecord photo) => Timeouts.AddOrUpdate(TimeoutKey(session, photo), 1, (_, count) => count + 1);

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

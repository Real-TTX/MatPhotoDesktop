using System.Globalization;
using SkiaSharp;
using MatPhoto.Core.Files;
using MatPhoto.Core.Imaging;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Video;
using MatPhoto.Core.Video.Playback;

namespace MatPhoto.Core.Business;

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
    internal static Func<PhotoRecord, bool, IVideoPlayer>? PlayerFactory { get; set; }

    /// <summary>Says the engine is there or not in place of <see cref="VideoSupport"/> (UI tests).</summary>
    internal static bool? AvailableForTests { get; set; }

    /// <summary>Whether MatPhoto plays and shows videos on this computer.</summary>
    public static bool IsAvailable => AvailableForTests ?? VideoSupport.IsAvailable;

    /// <summary>Why not (for the page: "Die Videowiedergabe ist auf diesem Computer nicht verfügbar (&lt;Grund&gt;).").</summary>
    public static string UnavailableReason => AvailableForTests is false ? T("die Video-Bibliotheken fehlen", "the video libraries are missing") : VideoSupport.Error ?? "";

    /// <summary>
    /// The player of a video of the open library: it reads the file where the library has it (a folder library: the file itself; MatPhoto: its original,
    /// downloaded first as today), plays the range of the edit, leaves out the sound the edit removes, and stands in the crash guard while it opens.
    /// </summary>
    public static async Task<IVideoPlayer> CreatePlayerAsync(PhotoRecord photo, IProgress<WorkProgress>? progress, CancellationToken cancellationToken,
        bool rendition = false)
    {
        if (PlayerFactory is { } fake)
        {
            return fake(photo, rendition);
        }

        VideoSupport.EnsureAvailable();
        var session = LibraryService.RequireSession();
        Func<VideoInput> open;
        if (rendition)
        {
            // MatPhoto's rendition (play), after the engine could not play the original
            var file = await session.Source.GetPlayableAsync(photo, progress, cancellationToken);
            open = () => VideoInput.FromFile(file);
        }
        else
        {
            open = InputForTests?.Invoke(photo) ?? await session.Source.OpenVideoAsync(photo, progress, cancellationToken);
        }

        var libraryId = session.Library.Id;
        return new FfmpegVideoPlayer(open, photo.VideoEdit, guard: () => VideoCrashGuard.Enter(libraryId, photo.Path));
    }

    /// <summary>
    /// A file of the video the system's player can open ("Mit dem Player des Systems öffnen"): a folder library's file itself, MatPhoto's <c>play</c> (an H.264
    /// MP4 of a 3GP every player knows; MatPhoto may prepare it first).
    /// </summary>
    public static Task<string> SystemPlayerFileAsync(PhotoRecord photo, CancellationToken cancellationToken = default) =>
        LibraryService.RequireSession().Source.GetPlayableAsync(photo, null, cancellationToken);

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
        FileSwap.Replace(temporary, path);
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
            var photo = session.Store.Find(id) ?? throw new BusinessException(T("Dieses Video gibt es nicht mehr.", "This video no longer exists."));
            if (photo.Kind != MediaKind.Video)
            {
                throw new BusinessException(T("Nur Videos werden so bearbeitet.", "Only videos are edited this way."), "video");
            }

            var result = await session.Source.WriteVideoEditAsync(session.Store, photo, change, cancellationToken);
            session.Store.UpdateMarks([(id, result.Marks, result.Develop, result.SidecarModified)]);
            session.Store.UpdateVideoEdits([(id, result.Edit)]);
            return result;
        }, cancellationToken);
        LibraryService.RaiseChanged();
        return written;
    }

    /// <summary>
    /// The open library has a rendition of its videos to play when the engine cannot play an original (MatPhoto with the video API: <c>play</c>, an H.264 MP4 of
    /// what browsers cannot play).
    /// </summary>
    public static bool HasRendition => LibraryService.Session is { Source: { MakesVideoPosters: false, CanEditVideos: true } };

    /// <summary>Why videos of the open library cannot be edited here although it can be changed (an older MatPhoto); null: they can.</summary>
    public static string? EditBlockedReason() =>
        LibraryService.Session is { Source.CanEditVideos: false } ? T("Zum Bearbeiten von Videos braucht MatPhoto ein Update.", "MatPhoto needs an update to edit videos.") : null;

    /// <summary>Where the edits of a video are kept, in words (the foot of the panel "Bearbeiten").</summary>
    public static string EditFooter(PhotoRecord video) => LibraryService.Session?.Source.MakesVideoPosters == false
        ? T("Das Original bleibt unverändert. MatPhoto speichert die Änderungen.", "The original stays unchanged. MatPhoto saves the changes.")
        : F("Das Original bleibt unverändert. Die Änderungen stehen in {0}.xmp.", "The original stays unchanged. The changes are kept in {0}.xmp.", video.FileName);

    /// <summary>
    /// A video into an export folder as <paramref name="name"/> + its extension: the original as it is, its edit kept losslessly (nothing edited: the original),
    /// or MatPhoto's frame-exact MP4 (MatPhoto libraries).
    /// </summary>
    internal static async Task<string> ExportAsync(PhotoRecord video, VideoExportMode mode, string folder, string name, CancellationToken cancellationToken)
    {
        var session = LibraryService.RequireSession();
        if (mode == VideoExportMode.ServerMp4)
        {
            if (await session.Source.RenderVideoAsync(video, null, cancellationToken) is not { } rendered)
            {
                throw new BusinessException(T("Als MP4 umwandeln kann nur MatPhoto – hier wird das Original exportiert.", "Only MatPhoto can convert to MP4 – here the original is exported."));
            }

            var mp4 = Sources.FolderSource.UniquePath(Path.Combine(folder, name + ".mp4"));
            await Task.Run(() => File.Copy(rendered, mp4), cancellationToken);
            return mp4;
        }

        var original = await session.Source.GetOriginalAsync(video, cancellationToken);
        var edited = !video.VideoEdit.IsDefault || video.VideoRotation != 0 || video.VideoFlip;
        if (mode == VideoExportMode.Original || !edited)
        {
            var target = Sources.FolderSource.UniquePath(Path.Combine(folder, name + Path.GetExtension(video.FileName)));
            await Task.Run(() => File.Copy(original, target), cancellationToken);
            return target;
        }

        var copy = Sources.FolderSource.UniquePath(Path.Combine(folder, name + VideoRemux.OutputExtension(video.FileName)));
        await CopyLosslessAsync(video, original, copy, cancellationToken);
        return copy;
    }

    /// <summary>The lossless copy of a video with its edit into <paramref name="target"/> (a thread of its own; a failed copy leaves no file).</summary>
    private static async Task<VideoCut> CopyLosslessAsync(PhotoRecord video, string original, string target, CancellationToken cancellationToken)
    {
        var edit = video.VideoEdit;
        var duration = video.DurationMs ?? 0;
        try
        {
            return await VideoWork.RunAsync(() => VideoInput.FromFile(original),
                input => VideoRemux.Write(input, target, edit, video.VideoRotation, video.VideoFlip, duration), TimeSpan.FromMinutes(30), cancellationToken);
        }
        catch
        {
            try
            {
                File.Delete(target);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // the half copy stays
            }

            throw;
        }
    }

    /// <summary>
    /// "Kopie speichern": the video with its edit as a lossless copy beside the original in its album (<c>CLIP0001 (bearbeitet).3gp</c>) – a new video of the
    /// library with the marks of the original but its flag. Answers the copy and where it really starts (the keyframe at or before the range's start: the page
    /// says so when that is not the start).
    /// </summary>
    public static async Task<(PhotoRecord Copy, VideoCut Cut)> SaveCopyAsync(long id, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var video = session.Store.Find(id) is { Kind: MediaKind.Video } found ? found : throw new BusinessException(T("Dieses Video gibt es nicht mehr.", "This video no longer exists."));
        var original = await session.Source.GetOriginalAsync(video, cancellationToken);
        var folder = Path.Combine(LinuxFiles.TemporaryFolder("matphoto-copy"), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(video.FileName)} (bearbeitet){VideoRemux.OutputExtension(video.FileName)}");
            var cut = await CopyLosslessAsync(video, original, file, cancellationToken);
            File.SetLastWriteTimeUtc(file, File.GetLastWriteTimeUtc(original));
            var copy = await ImportBesideAsync(session, file, video, cancellationToken);
            return (copy, cut);
        }
        finally
        {
            DeleteQuietly(folder);
        }
    }

    /// <summary>
    /// "Standbild speichern": the frame at <paramref name="atMs"/> as a JPEG (quality 92) at the video's size, turned and mirrored as it is shown, into the
    /// album as a new photo (<c>CLIP0001 (Standbild 00-12).jpg</c>) with the video's date plus the time and its place, and the marks of the video but its flag.
    /// <paramref name="rotation"/> and <paramref name="flip"/>: the turn and mirror the view shows (an edit not saved yet); null: what the library has.
    /// </summary>
    public static async Task<PhotoRecord> SaveFrameAsync(long id, int atMs, int? rotation = null, bool? flip = null, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        VideoSupport.EnsureAvailable();
        var video = session.Store.Find(id) is { Kind: MediaKind.Video } found ? found : throw new BusinessException(T("Dieses Video gibt es nicht mehr.", "This video no longer exists."));
        var original = await session.Source.GetOriginalAsync(video, cancellationToken);
        var jpeg = await VideoWork.RunAsync(() => VideoInput.FromFile(original), input =>
        {
            using var frame = VideoFrames.Read(input, atMs, 0);
            using var turned = DevelopEngine.ApplyGeometry(frame, DevelopSettings.Default with
            {
                Rotation = (((rotation ?? video.VideoRotation) % 4) + 4) % 4,
                FlipHorizontal = flip ?? video.VideoFlip,
            });
            return ImageEncoder.Jpeg(turned, 92);
        }, TimeSpan.FromMinutes(2), cancellationToken);
        var taken = video.TakenDate.AddMilliseconds(atMs);
        jpeg = Imaging.StillMetadata.WithDateAndPlace(jpeg, taken, video.Latitude, video.Longitude);
        var seconds = Math.Max(0, atMs / 1000);
        var at = seconds >= 3600 ? $"{seconds / 3600}-{seconds / 60 % 60:00}-{seconds % 60:00}" : $"{seconds / 60:00}-{seconds % 60:00}";
        var folder = Path.Combine(LinuxFiles.TemporaryFolder("matphoto-still"), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(video.FileName)} (Standbild {at}).jpg");
            await File.WriteAllBytesAsync(file, jpeg, cancellationToken);
            File.SetLastWriteTime(file, taken);
            return await ImportBesideAsync(session, file, video, cancellationToken);
        }
        finally
        {
            DeleteQuietly(folder);
        }
    }

    /// <summary>A file made from a video into the video's album (a name taken: <c>(2)</c>), with the video's marks but its flag.</summary>
    private static async Task<PhotoRecord> ImportBesideAsync(LibrarySession session, string file, PhotoRecord video, CancellationToken cancellationToken)
    {
        LibraryService.BindTo(session);
        var path = (await session.Source.ImportFileAsync(session.Store, file, video.AlbumPath, move: true, keepDuplicate: true, cancellationToken)).Path;
        LibraryService.RaiseChanged();
        var made = session.Store.FindByPath(path) ?? throw new BusinessException(T("Die Datei ist gespeichert, aber noch nicht im Verzeichnis – lies die Bibliothek neu ein.", "The file is saved but not in the index yet – rescan the library."));
        await CatalogService.ChangeMarksAsync([made.Id], _ => video.Marks with { Flag = PhotoFlag.None, Faces = [] }, cancellationToken);
        return session.Store.Find(made.Id) ?? made;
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

    /// <summary>An edit a library takes (amendment 2): a range of at least 100 ms, no time below 0.</summary>
    public static void EnsureValid(VideoEdit edit)
    {
        if (edit.TrimStartMs < 0 || edit.TrimEndMs < 0 || edit.PosterTimeMs < 0)
        {
            throw new BusinessException(T("Eine Zeit kann nicht vor dem Anfang des Videos liegen.", "A time can’t be before the start of the video."), "video");
        }

        if (edit.TrimEndMs is { } end && end < edit.TrimStartMs + VideoEdit.MinRangeMs)
        {
            throw new BusinessException(T("Der Ausschnitt muss mindestens 0,1 s lang sein.", "The range must be at least 0.1 s long."), "trimEndMs");
        }
    }

    /// <summary>The video crashed MatPhoto twice while it was read: it is not decoded by itself again (the page offers "Erneut versuchen").</summary>
    public static bool HasCrashed(PhotoRecord photo) =>
        LibraryService.Session is { } session && VideoCrashGuard.IsCrashed(session.Library.Id, photo.Path);

    /// <summary>"Erneut versuchen": a video that failed or crashed MatPhoto is read again (its tile too).</summary>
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
    /// changes), crashed MatPhoto, did not answer in time (tried again next time) or has no picture. Runs on a thread of its own with the crash guard.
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

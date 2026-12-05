using SkiaSharp;
using ThixPhoto.Core.Imaging;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Video;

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

    /// <summary>Whether ThixPhoto plays and shows videos on this computer, and if not, why (for the page: "… nicht verfügbar (&lt;Grund&gt;)").</summary>
    public static bool IsAvailable => VideoSupport.IsAvailable;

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

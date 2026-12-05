using ThixPhoto.Core.Video;

namespace ThixPhoto.Tests;

/// <summary>
/// A test that needs the video engine (FFmpeg + OpenAL): skipped where the natives are missing (a local build without <c>natives/feed</c> and without
/// <c>THIXPHOTO_VIDEO_LIBS</c>) – unless <c>THIXPHOTO_REQUIRE_VIDEO=1</c> (CI), then it runs and fails without them.
/// </summary>
public sealed class VideoFactAttribute : FactAttribute
{
    public VideoFactAttribute()
    {
        if (!VideoSupport.IsAvailable && Environment.GetEnvironmentVariable("THIXPHOTO_REQUIRE_VIDEO") != "1")
        {
            Skip = $"No video engine on this computer ({VideoSupport.Error}); THIXPHOTO_VIDEO_LIBS=<folder> or scripts/video-natives.sh";
        }
    }
}

/// <summary>The shared video fixtures (<c>Fixtures/Video</c>, the same bytes in MatPhoto – SHA256SUMS).</summary>
internal static class VideoFixtures
{
    public static string Folder => System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "Video");

    public static string Path(string name) => System.IO.Path.Combine(Folder, name);

    public static VideoInput Open(string name) => VideoInput.FromFile(Path(name));
}

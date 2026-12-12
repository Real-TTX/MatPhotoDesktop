using MatPhoto.Core.Video;

namespace MatPhoto.Tests;

/// <summary>
/// A test that needs the video engine (FFmpeg + OpenAL): skipped where the natives are missing (a local build without <c>natives/feed</c> and without
/// <c>MATPHOTO_VIDEO_LIBS</c>) – unless <c>MATPHOTO_REQUIRE_VIDEO=1</c> (CI), then it runs and fails without them.
/// </summary>
public sealed class VideoFactAttribute : FactAttribute
{
    public VideoFactAttribute()
    {
        if (!VideoSupport.IsAvailable && Environment.GetEnvironmentVariable("MATPHOTO_REQUIRE_VIDEO") != "1")
        {
            Skip = $"No video engine on this computer ({VideoSupport.Error}); MATPHOTO_VIDEO_LIBS=<folder> or scripts/video-natives.sh";
        }
    }
}

/// <summary>A theory that needs the video engine: skipped like <see cref="VideoFactAttribute"/>.</summary>
public sealed class VideoTheoryAttribute : TheoryAttribute
{
    public VideoTheoryAttribute()
    {
        if (!VideoSupport.IsAvailable && Environment.GetEnvironmentVariable("MATPHOTO_REQUIRE_VIDEO") != "1")
        {
            Skip = $"No video engine on this computer ({VideoSupport.Error}); MATPHOTO_VIDEO_LIBS=<folder> or scripts/video-natives.sh";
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

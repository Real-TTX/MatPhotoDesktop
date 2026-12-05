using ThixPhoto.Core.Video;
using Xunit.Sdk;

namespace ThixPhoto.UiTests;

/// <summary>
/// A UI test with the real video engine, run on Avalonia's headless dispatcher like <c>[AvaloniaFact]</c>: skipped without the natives, unless
/// <c>THIXPHOTO_REQUIRE_VIDEO=1</c> (CI). It never opens a sound device.
/// </summary>
[XunitTestCaseDiscoverer("Avalonia.Headless.XUnit.AvaloniaUIFactDiscoverer", "Avalonia.Headless.XUnit")]
[AttributeUsage(AttributeTargets.Method)]
public sealed class VideoFactAttribute : FactAttribute
{
    public VideoFactAttribute()
    {
        if (!VideoSupport.IsAvailable && Environment.GetEnvironmentVariable("THIXPHOTO_REQUIRE_VIDEO") != "1")
        {
            Skip = $"No video engine on this computer ({VideoSupport.Error})";
        }
    }
}

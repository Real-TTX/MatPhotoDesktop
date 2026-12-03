using ThixPhoto.Core.Business;

namespace ThixPhoto.Tests;

/// <summary>What the app remembers by itself: the place, size and mode of the main window.</summary>
public sealed class SettingsTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public void The_window_place_and_mode_are_remembered_and_a_strange_mode_is_normal()
    {
        Assert.Equal((null, null, "Normal"), (SettingsService.Get().WindowX, SettingsService.Get().WindowY, SettingsService.Get().WindowMode));

        SettingsService.Remember(settings => settings with { WindowX = -1800, WindowY = 120, WindowWidth = 10, WindowMode = "Maximized" });
        Assert.Equal((-1800, 120, "Maximized"), (SettingsService.Get().WindowX, SettingsService.Get().WindowY, SettingsService.Get().WindowMode));
        Assert.Equal(720, SettingsService.Get().WindowWidth); // clamped

        SettingsService.Remember(settings => settings with { WindowMode = "Minimized" });
        Assert.Equal("Normal", SettingsService.Get().WindowMode);
        Assert.Equal((-1800, 120), (SettingsService.Get().WindowX, SettingsService.Get().WindowY));
    }
}

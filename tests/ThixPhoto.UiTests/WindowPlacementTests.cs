using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using MatDesktop;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Models;

namespace ThixPhoto.UiTests;

/// <summary>The main window starts where it was (MatDesktop's MatWindowPlacement): on the screens connected now, else centred in its default size.</summary>
public sealed class WindowPlacementTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public async Task The_window_starts_where_it_was_and_centred_in_its_default_size_when_that_is_off_the_screens()
    {
        var probe = new MainWindow();
        var screen = probe.ScreenAreas().Single(area => area.IsPrimary);
        Close(probe);

        // on the screen: where it was, and a move, a resize and maximising are remembered
        SettingsService.Remember(settings => settings with { WindowX = screen.X + 30, WindowY = screen.Y + 20, WindowWidth = 1000, WindowHeight = 700 });
        var window = new MainWindow();
        window.Show();
        await TestData.SettleAsync();
        Assert.Equal(new PixelPoint(screen.X + 30, screen.Y + 20), window.Position);
        Assert.Equal((1000d, 700d), (window.Width, window.Height));

        window.Position = new PixelPoint(screen.X + 50, screen.Y + 40);
        window.Width = 1100;
        await TestData.SettleAsync();
        window.CapturePlacement();
        window.WindowState = WindowState.Maximized;
        await TestData.SettleAsync();
        window.CapturePlacement();
        var saved = SettingsService.Get();
        Assert.Equal((screen.X + 50, screen.Y + 40, 1100d, 700d, "Maximized"), (saved.WindowX, saved.WindowY, saved.WindowWidth, saved.WindowHeight, saved.WindowMode));
        Close(window);

        // on a screen that is gone: maximised again, its normal bounds the default size centred on the primary screen
        SettingsService.Remember(settings => settings with { WindowX = screen.Right + 4000, WindowY = screen.Y, WindowWidth = 2400, WindowHeight = 1500 });
        var again = new MainWindow();
        var defaults = new AppSettings();
        var width = Math.Min(defaults.WindowWidth, screen.Width / screen.Scaling);
        var height = Math.Min(defaults.WindowHeight, screen.Height / screen.Scaling);
        Assert.Equal(WindowState.Maximized, again.WindowState);
        Assert.Equal((width, height), (again.Width, again.Height));
        Assert.True(MatWindowPlacement.IsVisible(again.Position.X, again.Position.Y, again.Width, again.Height, [screen]));

        // normal and off the screens: centred in the default size
        SettingsService.Remember(settings => settings with { WindowMode = "Normal" });
        var normal = new MainWindow();
        Assert.Equal(WindowState.Normal, normal.WindowState);
        Assert.Equal((width, height), (normal.Width, normal.Height));
        Assert.Equal(screen.X + ((screen.Width - (int)Math.Round(width * screen.Scaling)) / 2), normal.Position.X);
        Close(again);
        Close(normal);
    }

    private static void Close(MainWindow window)
    {
        window.IsExiting = true;
        window.Close();
    }
}

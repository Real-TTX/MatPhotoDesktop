using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Models;

namespace ThixPhoto.UiTests;

/// <summary>The word mark ThixPhoto in the title bar stays visible through everything the window goes through (theme, fold, maximise, hide and show, pages).</summary>
public sealed class TitleBarTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public async Task The_word_mark_stays_through_theme_fold_window_state_and_pages()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var steps = new List<string>();
        void Check(string step)
        {
            var mark = WordMark(window);
            steps.Add($"{step}: {(mark is null ? "missing" : mark.IsEffectivelyVisible ? "visible" : "hidden")}");
        }

        Check("start");
        App.ApplyTheme(ThemeChoice.Dark);
        await TestData.SettleAsync();
        Check("dark");
        App.ApplyTheme(ThemeChoice.Light);
        await TestData.SettleAsync();
        Check("light");
        window.ToggleSidebar();
        await TestData.SettleAsync();
        window.ToggleSidebar();
        await TestData.SettleAsync();
        Check("fold and open");
        window.WindowState = WindowState.Maximized;
        await TestData.SettleAsync();
        Check("maximised");
        window.WindowState = WindowState.Normal;
        await TestData.SettleAsync();
        Check("normal");
        window.Hide();
        await TestData.SettleAsync();
        window.ShowFromTray();
        await TestData.SettleAsync();
        Check("hidden and shown");
        window.ShowSettings();
        window.ShowPhotos(PhotoScope.All);
        await TestData.SettleAsync();
        Check("pages");
        await LibraryService.ScanAsync();
        await TestData.SettleAsync();
        Check("scan");
        App.ApplyTheme(ThemeChoice.System);
        await TestData.SettleAsync();
        Check("system");

        Assert.All(steps, step => Assert.EndsWith(": visible", step));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_word_mark_comes_back_when_a_menu_that_started_folded_is_opened()
    {
        SettingsService.Remember(settings => settings with { IsSidebarCollapsed = true });
        var window = await TestData.WindowAsync();
        // folded the title bar keeps only the logo – on macOS the name stays beside the traffic lights
        Assert.Equal(OperatingSystem.IsMacOS(), WordMark(window)!.IsEffectivelyVisible);
        window.ToggleSidebar();
        await TestData.SettleAsync();
        Assert.False(window.IsSidebarCollapsed);
        Assert.True(WordMark(window)!.IsEffectivelyVisible);
        window.IsExiting = true;
        window.Close();
    }

    private static TextBlock? WordMark(Window window) => window.GetVisualDescendants().OfType<TextBlock>()
        .FirstOrDefault(block => block.Inlines?.OfType<Run>().Any(run => run.Text == "Photo") == true);
}

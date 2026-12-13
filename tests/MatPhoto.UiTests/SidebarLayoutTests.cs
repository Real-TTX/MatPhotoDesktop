using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;

namespace MatPhoto.UiTests;

/// <summary>
/// The menu without collections or without a library: Importieren follows right below Sammlungen – no empty stretch between them (it looked broken on a
/// Mac); with a long album tree the views scroll and Importieren … Einstellungen stay on screen below them.
/// </summary>
public sealed class SidebarLayoutTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public async Task Without_a_library_Importieren_follows_right_below_Sammlungen()
    {
        var window = await TestData.WindowAsync();
        Keep(window, "sidebar-no-library.png");
        Assert.InRange(Gap(window), 0, 40);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_library_without_collections_has_no_empty_stretch_above_Importieren()
    {
        var folder = Path.Combine(_data.Folder, "Leer");
        Directory.CreateDirectory(Path.Combine(folder, "2026", "2026.06.01 Sommer"));
        var library = LibraryService.Save(new LibraryInput { Name = "Leer", Kind = LibraryKind.Folder, FolderPath = folder });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        var window = await TestData.WindowAsync();
        Assert.Empty(CollectionService.List());
        Keep(window, "sidebar-no-collections.png");
        Assert.InRange(Gap(window), 0, 40);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_long_album_tree_scrolls_and_keeps_Importieren_to_Einstellungen_on_screen()
    {
        var folder = await _data.OpenSamplesAsync();
        for (var day = 1; day <= 28; day++)
        {
            Directory.CreateDirectory(Path.Combine(folder, "2026", $"2026.02.{day:00} Tag {day}"));
        }

        await LibraryService.ScanAsync();
        var window = await TestData.WindowAsync();
        window.Sidebar.Reveal("2026/2026.02.01 Tag 1");
        await TestData.SettleAsync();
        Keep(window, "sidebar-long-tree.png");
        var settings = Bounds(window, PhotoSidebar.SettingsKey);
        var import = Bounds(window, PhotoSidebar.ImportKey);
        Assert.True(settings.Bottom <= window.Sidebar.Bounds.Height, $"Einstellungen ends at {settings.Bottom}, the menu at {window.Sidebar.Bounds.Height}");
        // the scrolled part ends above Importieren: Sammlungen is pushed out of view, never drawn under Importieren
        var collections = Bounds(window, PhotoSidebar.CollectionsKey);
        Assert.True(collections.Top >= import.Top || collections.Bottom <= import.Top, $"Sammlungen {collections} overlaps Importieren {import}");
        window.IsExiting = true;
        window.Close();
    }

    /// <summary>The room between the bottom of Sammlungen and the top of Importieren in the menu.</summary>
    private static double Gap(MainWindow window) => Bounds(window, PhotoSidebar.ImportKey).Top - Bounds(window, PhotoSidebar.CollectionsKey).Bottom;

    private static Rect Bounds(MainWindow window, string key)
    {
        var item = window.Sidebar.ItemOf(key) ?? throw new InvalidOperationException(key);
        var origin = item.TranslatePoint(default, window.Sidebar) ?? throw new InvalidOperationException(key);
        return new Rect(origin, item.Bounds.Size);
    }

    /// <summary>MATPHOTO_SCREENSHOTS=&lt;folder&gt; keeps the picture of the window.</summary>
    private static void Keep(MainWindow window, string name)
    {
        var folder = Environment.GetEnvironmentVariable("MATPHOTO_SCREENSHOTS");
        if (string.IsNullOrEmpty(folder))
        {
            return;
        }

        Directory.CreateDirectory(folder);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        window.CaptureRenderedFrame()?.Save(Path.Combine(folder, name));
    }
}

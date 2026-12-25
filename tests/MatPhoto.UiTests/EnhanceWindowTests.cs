using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;
using MatPhoto.Pages;
using MatPhoto.Tests;

namespace MatPhoto.UiTests;

/// <summary>
/// "Verbessern", the first tab of the photo view: its few sliders are those of "Bearbeiten" on the same settings, the looks below the photo take the place of the
/// filmstrip, and what they set is in the XMP file.
/// </summary>
public sealed class EnhanceWindowTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
        _data.Dispose();
    }

    [AvaloniaFact]
    public async Task The_first_tab_sets_its_sliders_and_a_look_and_writes_both_into_the_xmp_file()
    {
        var folder = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        DevelopSettings File() => XmpSidecar.Read(Path.Combine(folder, page.Photo!.Path.Replace('/', Path.DirectorySeparatorChar)))!.Develop;

        // the first tab, open at the start, with the few sliders in their order
        Assert.Equal(0, page.Tabs.SelectedIndex);
        Assert.Same(page.EnhanceTab, page.Tabs.SelectedItem);
        Assert.Equal(["Verstärken", "Himmel", "Goldene Stunde", "Dunst entfernen", "Laub und Grün", "Belichtung", "Vignette"],
            page.Enhance.GetVisualDescendants().OfType<Slider>().Select(AutomationProperties.GetName));

        // each slider sets its value: the view, "Bearbeiten" and the file have it; what the photo had besides stays
        var set = page.Settings with { Enhance = 55, Sky = 25, GoldenHour = 85, Dehaze = 40, Foliage = 45, Exposure = 0.5, Vignette = -25 };
        Assert.NotEqual(0, set.Contrast);
        foreach (var (name, value) in new[] { ("Verstärken", 55.0), ("Himmel", 25), ("Goldene Stunde", 85), ("Dunst entfernen", 40), ("Laub und Grün", 45), ("Belichtung", 0.5), ("Vignette", -25) })
        {
            page.Enhance.SliderOf(name).Value = value;
            Assert.Equal(value, page.Panel.SliderOf(name).Value);
        }

        await page.FlushAsync();
        Assert.Equal(set, DevelopService.Validate(File()));

        // and back: a slider of "Bearbeiten" moves the one here
        page.Panel.SliderOf("Himmel").Value = 10;
        Assert.Equal(10, page.Enhance.SliderOf("Himmel").Value);

        // a look by the mouse: its tone in place of the sliders', marked in the row, in the file
        await page.LooksShown;
        Assert.DoesNotContain(page.LookStrip.Tiles, tile => tile.IsActive);
        ClickOn(window, Tile(page, "Goldene Stunde"));
        await page.FlushAsync();
        var look = LookService.Find("golden-hour")!.Settings;
        Assert.Equal(look, DevelopService.Validate(File()).ToneOnly());
        Assert.Equal((60.0, 0.0), (page.Enhance.SliderOf("Goldene Stunde").Value, page.Enhance.SliderOf("Himmel").Value));
        Assert.Equal("Goldene Stunde", Assert.Single(page.LookStrip.Tiles, tile => tile.IsActive).Choice.Name);

        // the look stays marked after another photo and back; a slider makes it the person's own; "Zurücksetzen" leaves the photo as it was, crop and turn stay
        page.RotateRightButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await page.FlushAsync();
        page = await OpenPhotoAsync(window, "IMG_2041.JPG");
        page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        Assert.Equal("Goldene Stunde", Assert.Single(page.LookStrip.Tiles, tile => tile.IsActive).Choice.Name);
        page.Enhance.SliderOf("Vignette").Value = -30;
        Assert.DoesNotContain(page.LookStrip.Tiles, tile => tile.IsActive);
        page.ResetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await page.FlushAsync();
        Assert.Equal(DevelopSettings.Default with { Rotation = 1 }, DevelopService.Validate(File()));
        Assert.Equal(LookStrip.OriginalKey, Assert.Single(page.LookStrip.Tiles, tile => tile.IsActive).Choice.Key);
        Assert.Equal(0, page.Enhance.SliderOf("Goldene Stunde").Value);

        // undo brings the development back
        page.UndoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await page.FlushAsync();
        Assert.Equal(look with { Vignette = -30, Rotation = 1 }, DevelopService.Validate(File()));
        Assert.Equal(-30, page.Enhance.SliderOf("Vignette").Value);
    }

    [AvaloniaFact]
    public async Task A_double_click_on_a_name_sets_its_slider_back()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        page.Enhance.SliderOf("Himmel").Value = 40;
        var name = page.Enhance.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == "Himmel");
        ClickOn(window, name, 8);
        ClickOn(window, name, 8);
        Assert.Equal(0, page.Settings.Sky);
        Assert.Equal((0.0, 0.0), (page.Enhance.SliderOf("Himmel").Value, page.Panel.SliderOf("Himmel").Value));
        await page.FlushAsync();
    }

    [AvaloniaFact]
    public async Task The_looks_stand_where_the_filmstrip_is_and_follow_the_photo()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        await page.LooksShown;
        PixelSize Picture() => ((Bitmap)page.LookStrip.Tiles[1].Picture!).PixelSize;
        Assert.All(page.LookStrip.Tiles, tile => Assert.NotNull(tile.Picture));
        Assert.True(Picture().Width > Picture().Height);
        Assert.True(page.LookStrip.IsEffectivelyVisible);
        Assert.False(page.Filmstrip.IsEffectivelyVisible);

        // turned, the looks turn too
        page.RotateRightButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => Picture().Height > Picture().Width, "the looks turned with the photo");

        // while cropping they rest; all tools have the filmstrip, with the photo shown in it; without the panel it is there too
        page.StartCrop();
        Assert.False(page.LookStrip.IsEffectivelyEnabled);
        page.EndCrop(apply: false);
        page.Tabs.SelectedItem = page.EditTab;
        Assert.False(page.LookStrip.IsEffectivelyVisible);
        Assert.True(page.Filmstrip.IsEffectivelyVisible);
        Assert.Equal(page.Photo!.Id, (page.Filmstrip.SelectedItem as PhotoRecord)?.Id);
        await TestData.SettleAsync();
        var plain = page.ExportButton.Background;
        page.Tabs.SelectedItem = page.EnhanceTab;
        await TestData.SettleAsync();
        Assert.True(page.LookStrip.IsEffectivelyVisible);

        // Exportieren is the main action here only
        Assert.NotEqual(plain, page.ExportButton.Background);
        page.Tabs.SelectedItem = page.EditTab;
        await TestData.SettleAsync();
        Assert.Equal(plain, page.ExportButton.Background);
        page.Tabs.SelectedItem = page.EnhanceTab;
        page.ShowPanels(panel: false, filmstrip: true);
        Assert.False(page.LookStrip.IsEffectivelyVisible);
        Assert.True(page.Filmstrip.IsEffectivelyVisible);
        page.ShowPanels(panel: true, filmstrip: true);

        // light and dark: the mark of the look has the accent of the theme
        await TestData.SettleAsync();
        ClickOn(window, Tile(page, "Kino"));
        await page.FlushAsync();
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            await TestData.SettleAsync();
            var active = Assert.Single(page.LookStrip.Tiles, tile => tile.IsActive);
            Assert.True(Application.Current.TryGetResource("Mat.Accent", theme, out var accent));
            Assert.Equal(((ISolidColorBrush)accent!).Color, ((ISolidColorBrush)active.GetVisualDescendants().OfType<Border>().First(border => border.Child is Image).BorderBrush!).Color);
            if (Environment.GetEnvironmentVariable("MATPHOTO_SCREENSHOTS") is { Length: > 0 } pictures)
            {
                Directory.CreateDirectory(pictures);
                window.CaptureRenderedFrame()!.Save(Path.Combine(pictures, $"enhance-{theme}.png"));
            }
        }
    }

    [AvaloniaFact]
    public async Task In_a_library_only_read_the_sliders_and_the_looks_rest()
    {
        var folder = await _data.OpenSamplesAsync();
        var library = LibraryService.Current!;
        LibraryFiles.WriteManifest(folder, LibraryFiles.ReadManifest(folder)! with { FormatVersion = LibraryLayout.FormatVersion + 1 });
        LibraryService.Close();
        await LibraryService.OpenAsync(library.Id);
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        Assert.False(page.Enhance.IsEffectivelyEnabled);
        Assert.False(page.LookStrip.IsEffectivelyEnabled);
        Assert.False(page.ResetButton.IsEffectivelyEnabled);
    }

    private static async Task<DevelopPage> OpenPhotoAsync(MainWindow window, string fileName)
    {
        if (window.CurrentPage is DevelopPage)
        {
            window.GoBack();
        }

        var grid = window.PhotosPage.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count == 16, "16 photos in the grid (the rejected one is no memory)");
        var photo = grid.Photos.First(each => each.FileName == fileName);
        window.ShowDevelop(photo.Id, grid.Photos);
        var page = window.DevelopPage;
        await page.Showing;
        await page.Rendering;
        await TestData.SettleAsync();
        Assert.Equal(photo.Id, page.Photo?.Id);
        return page;
    }

    private static LookTile Tile(DevelopPage page, string name) => page.LookStrip.Tiles.First(tile => tile.Choice.Name == name);

    /// <summary>A click of the mouse in the middle of a control (or <paramref name="x"/> from its left: a text is hit on its letters), where the window has it.</summary>
    private static void ClickOn(Window window, Visual control, double? x = null)
    {
        var point = control.TranslatePoint(new Point(x ?? control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}

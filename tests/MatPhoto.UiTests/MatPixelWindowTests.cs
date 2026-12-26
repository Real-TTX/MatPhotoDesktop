using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;
using MatPhoto.Dialogs;
using MatPhoto.Pages;
using MatPhoto.Tests;
using SkiaSharp;

namespace MatPhoto.UiTests;

/// <summary>
/// "In MatPixel öffnen" in the menu of the grid and in the bar of the photo view, the hint when MatPixel is missing or too old, and the copy that comes back: the message, the
/// photo chosen in its album, the filmstrip (<c>MATPHOTO_SCREENSHOTS=&lt;folder&gt;</c> keeps the pictures).
/// </summary>
public sealed class MatPixelWindowTests : IDisposable
{
    private const string Lake = "2024/2024.07.14 Sommer am See";
    private readonly TestData _data = new();
    private int _saves;

    public void Dispose()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
        _data.Dispose();
    }

    [AvaloniaFact]
    public async Task The_menu_of_the_grid_opens_the_photo_and_the_copy_is_chosen_in_its_album()
    {
        await _data.OpenSamplesAsync(withVideo: true);
        var window = await TestData.WindowAsync();
        var photos = window.PhotosPage;
        photos.Show(PhotoScope.Album, Lake);
        await TestData.UntilAsync(() => photos.Grid.Photos.Any(photo => photo.FileName == "IMG_2041.JPG"), "the album");
        var photo = photos.Grid.Photos.First(each => each.FileName == "IMG_2041.JPG");
        photos.Grid.Select(photo.Id);

        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            Assert.True(OpenMenu(photos).IsVisible);
            await TestData.SettleAsync();
            Keep(window, $"matpixel-menu-{theme}");
            photos.Grid.ContextMenu!.Close();
        }

        Click(OpenMenu(photos));
        await window.OpeningInMatPixel;
        await TestData.SettleAsync();
        Assert.Equal("In MatPixel geöffnet.", photos.Message);
        var order = Assert.Single(_data.Orders);

        // the picture comes back while the album is on the screen: said, there, chosen
        await SaveAsync(order, SKColors.Firebrick);
        await TestData.UntilAsync(() => photos.Grid.Current?.FileName == "IMG_2041 (bearbeitet).jpg", "the copy chosen in the grid");
        Assert.Equal("Kopie liegt in „2024.07.14 Sommer am See“.", photos.Message);
        await TestData.SettleAsync();
        Keep(window, "matpixel-copy");

        await SaveAsync(order, SKColors.SeaGreen);
        await TestData.UntilAsync(() => photos.Message == "Kopie in „2024.07.14 Sommer am See“ aktualisiert.", "the message of the second picture");

        // a video goes nowhere; with a photo beside it the photo does
        photos.Show(PhotoScope.Album, "2025/2025.05.03 Wanderung im Harz");
        await TestData.UntilAsync(() => photos.Grid.Photos.Any(each => each.Kind == MediaKind.Video), "the hike");
        photos.Grid.Select(photos.Grid.Photos.First(each => each.Kind == MediaKind.Video).Id);
        Assert.False(OpenMenu(photos).IsVisible);
        photos.Grid.ContextMenu!.Close();

        // elsewhere: the message, and the grid stays where it is
        var there = photos.Grid.Current!.Id;
        await SaveAsync(order, SKColors.Firebrick);
        await TestData.UntilAsync(() => photos.Message == "Kopie in „2024.07.14 Sommer am See“ aktualisiert.", "the message in another album");
        await TestData.SettleAsync();
        Assert.Equal(there, photos.Grid.Current!.Id);
    }

    [AvaloniaFact]
    public async Task Without_a_matpixel_that_takes_orders_one_question_leads_to_it()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var photos = window.PhotosPage;
        await TestData.UntilAsync(() => photos.Grid.Photos.Count == 16, "the photos");
        photos.Grid.Select(photos.Grid.Photos[0].Id);

        async Task<(string? Title, string Message)> AskedAsync(bool answer, string? picture = null)
        {
            Click(OpenMenu(photos));
            await TestData.UntilAsync(() => ConfirmDialog.Current is not null, "the question");
            var dialog = ConfirmDialog.Current!;
            var asked = (dialog.Title, dialog.Message);
            foreach (var theme in picture is null ? [] : new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current!.RequestedThemeVariant = theme;
                await TestData.SettleAsync();
                Keep(dialog, $"{picture}-{theme}");
            }

            dialog.Answer(answer);
            await window.OpeningInMatPixel;
            return asked;
        }

        // not installed, no MatLauncher: the download
        _data.MatPixel = null;
        Assert.Equal(("MatPixel fehlt auf diesem Computer", "Lade MatPixel herunter und installiere es."), await AskedAsync(answer: false, "matpixel-missing"));
        Assert.Empty(_data.Opened);
        await AskedAsync(answer: true);
        Assert.Equal(["https://github.com/Real-TTX/MatPixelDesktop/releases/latest"], _data.Opened);

        // too old, with MatLauncher: its page of MatPixel
        _data.MatPixel = new Version(0, 1, 8);
        _data.MatLauncher = Path.Combine(_data.Folder, "MatLauncher.exe");
        Assert.Equal(("MatPixel ist zu alt", "Aktualisiere MatPixel mit MatLauncher."), await AskedAsync(answer: true, "matpixel-old"));
        Assert.Equal(["--show-app matpixel"], _data.AskedLauncher);
        Assert.Single(_data.Opened);
        Assert.Empty(_data.Orders);
    }

    [AvaloniaFact]
    public async Task The_photo_view_sends_the_photo_as_it_shows_it_and_takes_the_copy_into_its_filmstrip()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var grid = window.PhotosPage.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count == 16, "the photos");
        var photo = grid.Photos.First(each => each.FileName == "IMG_2041.JPG");
        window.ShowDevelop(photo.Id, grid.Photos);
        var page = window.DevelopPage;
        await page.Showing;
        await TestData.SettleAsync();
        Assert.Equal("In MatPixel öffnen", AutomationProperties.GetName(page.OpenInMatPixelButton));
        Assert.True(page.OpenInMatPixelButton.IsEffectivelyVisible);
        Assert.False(page.IsOpenInMatPhotoShown);
        Keep(window, "matpixel-photo");

        // the change of this very moment goes along
        page.Panel.SliderOf("Belichtung").Value = -3;
        Click(page.OpenInMatPixelButton);
        await TestData.UntilAsync(() => _data.Orders.Count == 1, "the order");
        await window.OpeningInMatPixel;
        Assert.Equal(-3, DevelopService.Get(photo.Id).Exposure);
        using (var sent = SKBitmap.Decode(Path.Combine(Path.GetDirectoryName(_data.Orders[0])!, "photo.jpg")))
        {
            Assert.InRange(sent.GetPixel(20, 20).Green, 0, 100);
        }

        await SaveAsync(_data.Orders[0], SKColors.Firebrick);
        await TestData.UntilAsync(() => page.Filmstrip.Items.OfType<PhotoRecord>().Any(each => each.FileName == "IMG_2041 (bearbeitet).jpg"), "the copy in the filmstrip");
        var strip = page.Filmstrip.Items.OfType<PhotoRecord>().ToList();
        Assert.Equal(strip.FindIndex(each => each.Id == photo.Id) + 1, strip.FindIndex(each => each.FileName == "IMG_2041 (bearbeitet).jpg"));
        Assert.Equal(photo.Id, page.Photo!.Id);

        // the copy on the screen: the next picture shows at once
        var copy = strip.First(each => each.FileName == "IMG_2041 (bearbeitet).jpg");
        page.Filmstrip.SelectedItem = copy;
        await TestData.UntilAsync(() => page.Photo?.Id == copy.Id, "the copy shown");
        await page.Showing;
        await SaveAsync(_data.Orders[0], SKColors.SeaGreen);
        await TestData.UntilAsync(() => page.Photo is { } now && now.Id == copy.Id && now.Modified > copy.Modified, "the new picture of the copy");
        await page.Showing;
        await page.Rendering;

        // while cropping it rests
        page.StartCrop();
        Assert.False(page.OpenInMatPixelButton.IsEffectivelyEnabled);
        await page.FlushAsync();
    }

    [AvaloniaFact]
    public async Task In_a_library_only_read_it_is_not_offered()
    {
        var folder = await _data.OpenSamplesAsync();
        var library = LibraryService.Current!;
        LibraryFiles.WriteManifest(folder, LibraryFiles.ReadManifest(folder)! with { FormatVersion = LibraryLayout.FormatVersion + 1 });
        LibraryService.Close();
        await LibraryService.OpenAsync(library.Id);
        var window = await TestData.WindowAsync();
        var grid = window.PhotosPage.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count == 16, "the photos");
        grid.Select(grid.Photos[0].Id);
        Assert.False(OpenMenu(window.PhotosPage).IsVisible);
        grid.ContextMenu!.Close();
        window.ShowDevelop(grid.Photos[0].Id, grid.Photos);
        await window.DevelopPage.Showing;
        Assert.False(window.DevelopPage.OpenInMatPixelButton.IsEffectivelyVisible);
    }

    /// <summary>The menu of the grid open; answers its item "In MatPixel öffnen".</summary>
    private static MenuItem OpenMenu(PhotosPage photos)
    {
        photos.Grid.RaiseEvent(new ContextRequestedEventArgs());
        Assert.True(photos.Grid.ContextMenu!.IsOpen);
        return photos.Grid.ContextMenu.Items.OfType<MenuItem>().Single(item => item.Header as string == "In MatPixel öffnen");
    }

    private static void Click(MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        item.FindLogicalAncestorOfType<ContextMenu>()?.Close();
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>MatPixel saves a picture into an order, and MatPhoto looks.</summary>
    private async Task SaveAsync(string order, SKColor color)
    {
        var folder = Path.GetDirectoryName(order)!;
        using (var bitmap = new SKBitmap(600, 400))
        {
            bitmap.Erase(color);
            using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95);
            File.WriteAllBytes(Path.Combine(folder, "result.jpg"), data.ToArray());
        }

        File.WriteAllText(Path.Combine(folder, "result.json"), JsonSerializer.Serialize(new { file = "result.jpg", at = $"2026-12-26T10:00:{_saves++:00}Z" }));
        await Task.Run(() => MatPixelService.LookAsync());
    }

    private static void Keep(TopLevel window, string name)
    {
        if (Environment.GetEnvironmentVariable("MATPHOTO_SCREENSHOTS") is { Length: > 0 } pictures)
        {
            Directory.CreateDirectory(pictures);
            window.CaptureRenderedFrame()!.Save(Path.Combine(pictures, $"{name}.png"));
        }
    }
}

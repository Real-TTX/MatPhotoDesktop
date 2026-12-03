using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using ThixPhoto.Controls;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Models;
using ThixPhoto.Pages;
using ThixPhoto.Tests;

namespace ThixPhoto.UiTests;

/// <summary>The main window as a person uses it: the first start, the grid with its keys and panel, the menu with albums and collections, the develop view, the forms.</summary>
public sealed class WindowTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public async Task The_first_start_invites_to_create_a_library_and_the_form_shows_errors_at_their_field()
    {
        var window = await TestData.WindowAsync();
        Assert.Equal("Willkommen bei ThixPhoto", window.PhotosPage.TitleText);

        window.ShowLibraryForm(null);
        await TestData.SettleAsync();
        window.LibraryForm.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.SettleAsync();
        Assert.Empty(LibraryService.List());

        _data.PickedFolder = Path.Combine(_data.Folder, "Fotos");
        Directory.CreateDirectory(_data.PickedFolder);
        window.LibraryForm.NameBox.Text = "Fotos";
        window.LibraryForm.Tabs.SelectedIndex = 1;
        window.LibraryForm.FolderBox.Text = _data.PickedFolder;
        window.LibraryForm.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => LibraryService.Current?.Name == "Fotos", "the new library is open");
        Assert.True(File.Exists(LibraryLayout.ManifestFile(_data.PickedFolder)));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_grid_shows_the_library_and_the_keys_mark_the_chosen_photos()
    {
        var folder = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        window.ShowPhotos(PhotoScope.All);
        var grid = window.PhotosPage.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count == 17, "17 photos in the grid");

        var photo = grid.Photos.First(each => each.FileName == "DSC_0822.JPG");
        grid.Select(photo.Id);
        await TestData.SettleAsync();
        Press(grid, Key.D3);
        Press(grid, Key.P);
        Press(grid, Key.D9);
        await TestData.UntilAsync(() => CatalogService.Find(photo.Id)!.Marks is { Rating: 3, Flag: PhotoFlag.Pick, Label: ColorLabel.Blue }, "the marks are set");

        var sidecar = XmpSidecar.Read(Path.Combine(folder, photo.Path.Replace('/', Path.DirectorySeparatorChar)))!;
        Assert.Equal((3, PhotoFlag.Pick, ColorLabel.Blue), (sidecar.Marks.Rating, sidecar.Marks.Flag, sidecar.Marks.Label));
        Assert.Equal(3, window.PhotosPage.Panel.Rating.Rating);

        // the filter shows only the favourites, Ctrl+A chooses all of them
        window.ShowPhotos(PhotoScope.Favorites);
        await TestData.UntilAsync(() => grid.Photos.Count == 5, "five favourites");
        Press(grid, Key.A, Ui.CommandKey.Modifier);
        Assert.Equal(5, grid.SelectedIds.Count);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_panel_adds_keywords_and_a_title_to_every_chosen_photo()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var grid = window.PhotosPage.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count == 17, "17 photos in the grid");
        window.ShowPhotos(PhotoScope.Album, "2025/2025.09.20 Hochzeit Lena und Tom");
        await TestData.UntilAsync(() => grid.Photos.Count == 3, "the album");
        grid.SelectAll();
        await TestData.SettleAsync();

        await window.PhotosPage.ChangeMarksAsync(ids => CatalogService.AddKeywordAsync(ids, "Familie|Lena"));
        Assert.All(grid.SelectedIds, id => Assert.Contains("Familie|Lena", CatalogService.Find(id)!.Marks.Keywords));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_menu_shows_the_albums_as_a_tree_and_opens_them()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var menu = window.Menu;
        await TestData.UntilAsync(() => menu.ItemOf("album:2026") is not null, "the years in the menu");
        Assert.NotNull(menu.ItemOf("album:2026/2026.03.08 Städtetrip Lissabon"));
        Assert.Null(menu.ItemOf("album:2024/2024.07.14 Sommer am See"));

        window.ShowPhotos(PhotoScope.Album, "2024/2024.07.14 Sommer am See");
        await TestData.UntilAsync(() => window.PhotosPage.Grid.Photos.Count == 4, "the album in the grid");
        Assert.True(menu.ItemOf("album:2024/2024.07.14 Sommer am See")!.IsCurrent);
        Assert.Equal("2024.07.14 Sommer am See", window.PhotosPage.TitleText);

        window.ToggleSidebar();
        await TestData.SettleAsync();
        Assert.True(window.IsSidebarCollapsed);
        Assert.True(SettingsService.Get().IsSidebarCollapsed);
        window.ToggleSidebar();
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_develop_view_writes_the_sliders_into_the_xmp_file_and_esc_goes_back()
    {
        var folder = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var grid = window.PhotosPage.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count == 17, "17 photos in the grid");
        var photo = grid.Photos.First(each => each.FileName == "IMG_2041.JPG");

        window.ShowDevelop(photo.Id, grid.Photos);
        await TestData.UntilAsync(() => window.DevelopPage.Photo?.Id == photo.Id, "the photo in the develop view");
        await window.DevelopPage.Rendering;
        window.DevelopPage.Panel.SliderOf("Belichtung").Value = 0.8;
        window.DevelopPage.Panel.SliderOf("Kontrast").Value = 25;
        await window.DevelopPage.FlushAsync();

        var sidecar = XmpSidecar.Read(Path.Combine(folder, photo.Path.Replace('/', Path.DirectorySeparatorChar)))!;
        Assert.Equal((0.8, 25.0), (sidecar.Develop.Exposure, sidecar.Develop.Contrast));

        window.DevelopPage.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        await TestData.SettleAsync();
        Assert.IsType<PhotosPage>(window.CurrentPage);
        Assert.True(CatalogService.Find(photo.Id)!.IsEdited);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_photo_view_puts_on_looks_crops_on_the_photo_compares_zooms_and_says_where_it_saved()
    {
        var folder = await _data.OpenSamplesAsync();
        var ai = new FakeAi
        {
            Answer = prompt => prompt.Contains("You edit this photo", StringComparison.Ordinal) ? "{\"changes\": {\"Temperature\": 30}, \"note\": \"Wärmer.\"}" : null,
        };
        Core.Infrastructure.AiClient.HandlerFactory = () => ai;
        AiService.Save(new Core.Models.AiSettings { IsEnabled = true, VisionModel = "gemma3" });
        var window = await TestData.WindowAsync();
        var grid = window.PhotosPage.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count == 17, "17 photos in the grid");
        var photo = grid.Photos.First(each => each.FileName == "IMG_2047.JPG");
        var sidecarPath = Path.Combine(folder, photo.Path.Replace('/', Path.DirectorySeparatorChar));
        window.ShowDevelop(photo.Id, grid.Photos);
        var page = window.DevelopPage;
        await TestData.UntilAsync(() => page.Photo?.Id == photo.Id, "the photo in the view");
        await page.Rendering;
        Assert.Equal("Gespeichert", page.SaveState);

        // a look of the gallery (the lake: a dramatic sky is among the ones for this photo), then at half its strength
        page.Tabs.SelectedItem = page.LooksTab;
        await TestData.UntilAsync(() => page.Looks.Choices.Count > 0, "the looks drawn on the photo");
        Assert.Contains("look:dramatic-sky", page.Looks.Recommended);
        var tile = page.Looks.GetVisualDescendants().OfType<Button>().First(button => AutomationProperties.GetName(button) == "Look Goldene Stunde");
        tile.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(60, page.Settings.GoldenHour);
        page.Looks.Strength.Value = 50;
        Assert.Equal(30, page.Settings.GoldenHour);
        await page.FlushAsync();
        Assert.Equal(30, XmpSidecar.Read(sidecarPath)!.Develop.GoldenHour);
        Assert.Equal("Gespeichert", page.SaveState);

        // the crop frame on the whole photo: Esc leaves it as it was, Fertig takes it
        page.StartCrop();
        Assert.True(page.IsCropping);
        page.Stage.Crop.Frame = new Rect(0.3, 0.3, 0.2, 0.2);
        page.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Assert.False(page.IsCropping);
        Assert.Same(page, window.CurrentPage);
        Assert.Equal(1, page.Settings.CropRight);
        page.StartCrop();
        page.Stage.Crop.Frame = new Rect(0.1, 0.1, 0.5, 0.6);
        page.EndCrop(apply: true);
        await page.FlushAsync();
        var cropped = XmpSidecar.Read(sidecarPath)!.Develop;
        Assert.Equal((0.1, 0.6, 0.7), (Math.Round(cropped.CropLeft, 3), Math.Round(cropped.CropRight, 3), Math.Round(cropped.CropBottom, 3)));
        Assert.Equal(30, cropped.GoldenHour);

        // before | after, zoom, the photo only
        page.CompareToggle.IsChecked = true;
        await TestData.UntilAsync(() => page.Stage.BeforeSource is not null, "the photo before its development");
        page.CompareToggle.IsChecked = false;
        page.Stage.ZoomTo(page.Stage.Scale * 2);
        Assert.False(page.Stage.IsFitted);
        Press(page, Key.Z);
        Assert.True(page.Stage.IsFitted);
        Press(page, Key.E);
        Assert.False(page.PanelToggle.IsChecked == true);
        Press(page, Key.E);
        Assert.True(page.PanelToggle.IsChecked == true);

        // the assistant: a wish in words, the sliders move, undo takes it back
        Assert.True(page.AssistantTab.IsVisible);
        page.Tabs.SelectedItem = page.AssistantTab;
        page.Wish.Text = "wärmer";
        page.Ask.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await page.Asking;
        Assert.Equal(30, page.Settings.Temperature);
        Assert.Equal(0.1, Math.Round(page.Settings.CropLeft, 3));
        Press(page, Key.Z, Ui.CommandKey.Modifier);
        Assert.Equal(0, page.Settings.Temperature);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_album_is_made_in_its_form_and_named_as_the_library_names_albums()
    {
        var folder = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        window.ShowAlbums();
        await TestData.SettleAsync();
        Assert.Equal(6, window.AlbumsPage.Table.ItemCount);

        window.ShowAlbumForm(null);
        window.AlbumForm.DateBox.SelectedDate = new DateTime(2026, 8, 1);
        window.AlbumForm.TitleBox.Text = "Ostsee";
        window.AlbumForm.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => window.CurrentPage is AlbumsPage, "back on the albums");

        Assert.True(Directory.Exists(Path.Combine(folder, "2026", "2026.08.01 Ostsee")));
        await TestData.UntilAsync(() => window.AlbumsPage.Table.ItemCount == 7, "the new album listed");
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_smart_collection_shows_its_rules_and_a_plain_one_does_not()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        window.ShowCollectionForm(null);
        await TestData.SettleAsync();
        Assert.Equal("manual", window.CollectionForm.KindCards.SelectedKey);
        Assert.False(window.CollectionForm.RulesPanel.IsVisible);

        window.CollectionForm.KindCards.SelectedKey = "smart";
        await TestData.SettleAsync();
        Assert.True(window.CollectionForm.RulesPanel.IsVisible);
        window.CollectionForm.NameBox.Text = "Fünf Sterne";
        window.CollectionForm.RatingBox.SelectedIndex = 5;
        window.CollectionForm.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => CollectionService.List().Count == 1, "the collection saved");

        var smart = CollectionService.List()[0];
        Assert.Equal(5, smart.SmartFilter!.MinRating);
        window.ShowPhotos(PhotoScope.Collection, collectionId: smart.Id);
        await TestData.UntilAsync(() => window.PhotosPage.Grid.Photos.Count == 3, "the three photos with five stars");
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_ai_tab_finds_the_models_and_the_photos_are_described_and_found_by_meaning()
    {
        await _data.OpenSamplesAsync();
        var ai = new FakeAi();
        Core.Infrastructure.AiClient.HandlerFactory = () => ai;
        var window = await TestData.WindowAsync();
        var photos = window.PhotosPage;
        await TestData.UntilAsync(() => photos.Grid.Photos.Count == 17, "17 photos in the grid");
        Assert.False(photos.DescribeButton.IsVisible || photos.AiSearch.IsVisible); // the AI is off

        // Einstellungen › KI: Ollama needs no key; the check suggests the models of the service
        window.ShowSettings(SettingsPage.AiTab);
        await TestData.SettleAsync();
        var page = window.SettingsPage;
        Assert.False(page.AiKeyField.IsVisible || page.AiPrivacyNote.IsVisible);
        page.AiEnabledSwitch.IsChecked = true;
        page.AiCheckButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => page.AiVisionModelChoice.Text == "gemma3:12b", "the vision model suggested");
        Assert.Equal("embeddinggemma:latest", page.AiEmbeddingModelChoice.Text);
        page.AiSaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(AiService.CanDescribe && AiService.CanSearch);

        // another service: its address, a key, and the note that the photos leave this computer
        page.AiProviderChoice.SelectedIndex = 2;
        Assert.Equal(Core.Models.AiSettings.DefaultEndpoint(Core.Models.AiProvider.OpenAiCompatible), page.AiEndpointBox.Text);
        Assert.True(page.AiKeyField.IsVisible && page.AiPrivacyNote.IsVisible);

        // the lake described with one click, then found by meaning: no photo has the word "baden"
        window.ShowPhotos(PhotoScope.Album, "2024/2024.07.14 Sommer am See");
        var grid = photos.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count == 4, "the album");
        grid.SelectAll();
        await TestData.SettleAsync();
        Assert.True(photos.DescribeButton.IsVisible && photos.DescribeButton.IsEnabled);
        photos.DescribeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => grid.Photos.All(photo => CatalogService.Find(photo.Id)!.Marks.Caption.Length > 0), "the lake described");

        window.ShowPhotos(PhotoScope.All);
        await TestData.UntilAsync(() => grid.Photos.Count == 17, "all photos");
        Assert.True(photos.AiSearch.IsVisible);
        photos.AiSearch.IsChecked = true;
        photos.Toolbar.SearchBox.Text = "baden";
        await TestData.UntilAsync(() => grid.Photos.Count == 4, "the lake found by meaning");
        Assert.All(grid.Photos, photo => Assert.Equal("2024/2024.07.14 Sommer am See", photo.AlbumPath));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Every_page_opens_in_light_and_dark()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Avalonia.Application.Current!.RequestedThemeVariant = theme;
            window.ShowPhotos(PhotoScope.All);
            await TestData.SettleAsync();
            window.ShowAlbums();
            window.ShowCollections();
            window.ShowImport();
            window.ShowLibraries();
            window.ShowPresets(PresetsPage.ExportTab);
            window.ShowTrash();
            foreach (var tab in new[] { SettingsPage.GeneralTab, SettingsPage.LibraryTab, SettingsPage.ImportTab, SettingsPage.AiTab, SettingsPage.CloudTab, SettingsPage.UpdatesTab, SettingsPage.AdvancedTab })
            {
                window.ShowSettings(tab);
                await TestData.SettleAsync(2);
            }

            window.ShowAbout();
            await TestData.SettleAsync();
            Assert.NotNull(window.CaptureRenderedFrame());
        }

        Avalonia.Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_version_at_the_foot_of_the_menu_opens_about()
    {
        var window = await TestData.WindowAsync();
        window.VersionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.SettleAsync();
        Assert.IsType<AboutPage>(window.CurrentPage);
        window.IsExiting = true;
        window.Close();
    }

    private static void Press(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = target });
}

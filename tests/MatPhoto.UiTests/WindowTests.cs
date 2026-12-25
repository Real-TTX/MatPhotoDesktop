using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;
using MatPhoto.Pages;
using MatPhoto.Tests;

namespace MatPhoto.UiTests;

/// <summary>The main window as a person uses it: the first start, the grid with its keys and panel, the menu with albums and collections, the develop view, the forms.</summary>
public sealed class WindowTests : IDisposable
{
    /// <summary>What the chip of the photo view says when the development is in the XMP file.</summary>
    private const string Saved = "Gespeichert · Original unverändert";

    /// <summary>Albums of the samples.</summary>
    private const string Summer = "2024/2024.07.14 Sommer am See";
    private const string Christmas = "2024/2024.12.24 Weihnachten";
    private const string Harz = "2025/2025.05.03 Wanderung im Harz";
    private const string Wedding = "2025/2025.09.20 Hochzeit Lena und Tom";

    /// <summary>The assistant's answer in the tests: warmer.</summary>
    private const string Warmer = "{\"changes\": {\"Temperature\": 30}, \"note\": \"Wärmer.\"}";

    /// <summary>What Lightroom keeps in a sidecar of MatPhoto beyond the reading of an older MatPhoto (<see cref="OlderReading"/>).</summary>
    private static readonly DevelopSettings Lightroom = new() { Exposure = 0.5, Texture = 30, ShadowHue = 210, ShadowSaturation = 25, NoiseReduction = 20 };

    private static readonly DevelopSettings OlderReading = new() { Exposure = 0.5 };

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public async Task Anwendung_ins_Tray_minimieren_turned_off_takes_the_tray_icon_away_and_closing_ends_MatPhoto()
    {
        var icon = new Avalonia.Controls.TrayIcon();
        Avalonia.Controls.TrayIcon.SetIcons(Application.Current!, [icon]);
        var window = await TestData.WindowAsync();
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        try
        {
            // off by default (a photo program, closed after the work): no icon, the X ends MatPhoto instead of hiding into a tray that is not there
            Assert.False(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.False(icon.IsVisible);
            window.Close();
            await TestData.SettleAsync();
            Assert.Equal(1, exits);
            Assert.True(window.IsVisible);

            // turned on in Einstellungen › Allgemein: the icon is there, the X only hides
            window.ShowSettings(SettingsPage.GeneralTab);
            await TestData.SettleAsync();
            var page = window.SettingsPage;
            Assert.False(page.TraySwitch.IsChecked);
            Assert.Contains("Schließen beendet MatPhoto", page.TrayRow.Description);
            page.TraySwitch.IsChecked = true;
            await TestData.SettleAsync();
            Assert.True(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.True(icon.IsVisible);
            window.CloseToTrayOrExit();
            await TestData.SettleAsync();
            Assert.False(window.IsVisible);
            Assert.Equal(1, exits);

            // off again: the icon goes, the X ends MatPhoto
            window.ShowFromTray();
            await TestData.SettleAsync();
            page.TraySwitch.IsChecked = false;
            await TestData.SettleAsync();
            Assert.False(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.False(icon.IsVisible);
            window.Close();
            await TestData.SettleAsync();
            Assert.Equal(2, exits);
            Assert.True(window.IsVisible);
        }
        finally
        {
            Avalonia.Controls.TrayIcon.SetIcons(Application.Current!, []);
            icon.Dispose();
        }
    }

    [AvaloniaFact]
    public void The_setup_assistant_asks_what_installer_json_offers_with_its_defaults()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var options = Setup.MatPhotoSetup.Options().ToDictionary(option => option.Key, option => option.IsOn);
        Assert.Equal(new Dictionary<string, bool> { ["autostart"] = false, ["tray"] = false, ["shortcut"] = true, ["updates"] = true }, options);
        Assert.Equal(new Core.Models.InstallChoices(true, false, true, MinimizeToTray: false), Setup.MatPhotoSetup.Choices(options));
    }

    [AvaloniaFact]
    public async Task The_first_start_invites_to_create_a_library_and_the_form_shows_errors_at_their_field()
    {
        var window = await TestData.WindowAsync();
        Assert.Equal("Willkommen bei MatPhoto", window.PhotosPage.TitleText);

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

        // the end of the save: the library is "current" before it finished opening, and the form goes only after it
        await TestData.UntilAsync(() => LibraryService.Current?.Name == "Fotos" && LibraryService.Status.State == LibraryState.Ready && window.CurrentPage is not LibraryForm,
            "the new library is open and the form left");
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
        await TestData.UntilAsync(() => grid.Photos.Count == 16, "16 photos in the grid (the rejected one is no memory)");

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
        if (Core.Imaging.MagickSupport.IsAvailable)
        {
            // the panel names the town of the position in German (the index keeps GeoNames' Lisbon)
            grid.Select(grid.Photos.First(each => each.FileName == "PXL_20260308_101500.jpg").Id);
            await TestData.UntilAsync(() => window.PhotosPage.Panel.FactsText.Contains("Städtetrip Lissabon", StringComparison.Ordinal), "the facts of the photo of Lisbon");
            Assert.Contains("Ort Lissabon, Portugal (38,7100, -9,1400)", window.PhotosPage.Panel.FactsText, StringComparison.Ordinal);
        }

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
        await TestData.UntilAsync(() => grid.Photos.Count == 16, "16 photos in the grid (the rejected one is no memory)");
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
        await TestData.UntilAsync(() => grid.Photos.Count == 16, "16 photos in the grid (the rejected one is no memory)");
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
        await TestData.UntilAsync(() => grid.Photos.Count == 16, "16 photos in the grid (the rejected one is no memory)");
        var photo = grid.Photos.First(each => each.FileName == "IMG_2047.JPG");
        var sidecarPath = Path.Combine(folder, photo.Path.Replace('/', Path.DirectorySeparatorChar));
        window.ShowDevelop(photo.Id, grid.Photos);
        var page = window.DevelopPage;
        await TestData.UntilAsync(() => page.Photo?.Id == photo.Id, "the photo in the view");
        await page.Rendering;
        Assert.Equal(Saved, page.SaveState);

        // a look of the gallery (the lake: a dramatic sky is among the ones for this photo), then at half its strength
        page.Tabs.SelectedItem = page.LooksTab;
        await TestData.UntilAsync(() => page.Looks.GetVisualDescendants().OfType<Button>().Any(button => AutomationProperties.GetName(button) is { } name && name.StartsWith("Look ", StringComparison.Ordinal)), "the looks drawn on the photo");
        Assert.Contains("look:dramatic-sky", page.Looks.Recommended);
        var tile = page.Looks.GetVisualDescendants().OfType<Button>().First(button => AutomationProperties.GetName(button) == "Look Goldene Stunde");
        tile.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(60, page.Settings.GoldenHour);
        page.Looks.Strength.Value = 50;
        Assert.Equal(30, page.Settings.GoldenHour);
        await page.FlushAsync();
        Assert.Equal(30, XmpSidecar.Read(sidecarPath)!.Develop.GoldenHour);
        Assert.Equal(Saved, page.SaveState);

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
    public async Task Liegt_in_of_the_album_form_puts_an_album_into_another_one_and_a_new_one_where_it_was_asked_for()
    {
        var folder = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var form = window.AlbumForm;
        window.ShowAlbumForm(Summer);
        await TestData.SettleAsync();
        Assert.Equal("Liegt in", AutomationProperties.GetName(form.PlaceBox));
        var places = form.PlaceBox.Items.OfType<AlbumPlace>().ToList();
        Assert.Equal(("", "Oberste Ebene (Jahresordner)"), (places[0].Path, places[0].Name));
        Assert.Same(places[0], form.PlaceBox.SelectedItem);
        Assert.DoesNotContain(places, place => place.Path == Summer);
        Assert.Equal($"Ordner: {Summer}", form.FolderText.Text);

        // into the hike: the folder below says where it goes, saving moves it there
        form.PlaceBox.SelectedItem = places.Single(place => place.Path == Harz);
        await TestData.SettleAsync();
        Assert.Equal($"Ordner: {Harz}/2024.07.14 Sommer am See", form.FolderText.Text);
        form.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => window.CurrentPage is not AlbumForm, "back from the form");
        Assert.True(Directory.Exists(Path.Combine(folder, "2025", "2025.05.03 Wanderung im Harz", "2024.07.14 Sommer am See")));
        Assert.False(Directory.Exists(Path.Combine(folder, "2024", "2024.07.14 Sommer am See")));

        // opened again it lies in the hike; a new album asked for inside the wedding starts there
        window.ShowAlbumForm($"{Harz}/2024.07.14 Sommer am See");
        await TestData.SettleAsync();
        Assert.Equal(Harz, ((AlbumPlace)form.PlaceBox.SelectedItem!).Path);
        window.GoBack();
        window.ShowAlbumForm(null, Wedding);
        await TestData.SettleAsync();
        Assert.Equal(Wedding, ((AlbumPlace)form.PlaceBox.SelectedItem!).Path);
        form.DateBox.SelectedDate = new DateTime(2025, 9, 20);
        form.TitleBox.Text = "Tanz";
        await TestData.SettleAsync();
        Assert.Equal($"Ordner: {Wedding}/2025.09.20 Tanz", form.FolderText.Text);
        form.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        // the save is done when the form is left (a window closed before would close the library under it)
        await TestData.UntilAsync(() => window.CurrentPage is not AlbumForm, "back from the form");
        Assert.True(Directory.Exists(Path.Combine(folder, "2025", "2025.09.20 Hochzeit Lena und Tom", "2025.09.20 Tanz")));
        Assert.NotNull(AlbumService.Find($"{Wedding}/2025.09.20 Tanz"));
        await TestData.SettleAsync();
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_album_dragged_onto_another_in_the_menu_moves_there_but_never_into_itself()
    {
        var folder = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var menu = window.Menu;
        menu.Reveal($"{Summer}/x");
        menu.Reveal($"{Harz}/x");
        await TestData.UntilAsync(() => menu.ItemOf("album:" + Summer) is not null && menu.ItemOf("album:" + Harz) is not null, "both albums in the menu");
        var summer = new DataTransfer();
        summer.Add(DataTransferItem.Create(PhotoSidebar.AlbumPathFormat, Summer));

        // only where it can go: not onto itself, not onto "Alben" where it lies already
        Assert.Equal(DragDropEffects.None, menu.DropEffect(summer, null, Summer));
        Assert.Equal(DragDropEffects.None, menu.DropEffect(summer, null, ""));
        Assert.Equal(DragDropEffects.Move, menu.DropEffect(summer, null, Harz));
        await DropOnAsync(window, "album:" + Summer, summer);
        await TestData.SettleAsync();
        Assert.True(Directory.Exists(Path.Combine(folder, "2024", "2024.07.14 Sommer am See")));
        Assert.Null(window.PhotosPage.Message);

        // onto the hike: it moves there and the page says so
        await DropOnAsync(window, "album:" + Harz, summer);
        var moved = $"{Harz}/2024.07.14 Sommer am See";
        await TestData.UntilAsync(() => window.PhotosPage.Message == "„2024.07.14 Sommer am See“ liegt jetzt in „2025.05.03 Wanderung im Harz“.", "the message");
        Assert.NotNull(AlbumService.Find(moved));
        Assert.True(Directory.Exists(Path.Combine(folder, "2025", "2025.05.03 Wanderung im Harz", "2024.07.14 Sommer am See")));
        await TestData.UntilAsync(() => menu.ItemOf("album:" + moved) is not null && menu.ItemOf("album:" + Summer) is null, "the menu shows the new tree");

        // and back onto "Alben": the year folder of its date
        var back = new DataTransfer();
        back.Add(DataTransferItem.Create(PhotoSidebar.AlbumPathFormat, moved));
        Assert.Equal(DragDropEffects.Move, menu.DropEffect(back, null, ""));
        await DropOnAsync(window, PhotoSidebar.AlbumsKey, back);
        await TestData.UntilAsync(() => window.PhotosPage.Message == "„2024.07.14 Sommer am See“ liegt jetzt in „2024“.", "back at the top");
        Assert.NotNull(AlbumService.Find(Summer));
        await TestData.UntilAsync(() => menu.ItemOf("album:" + Summer) is not null && menu.ItemOf("album:" + moved) is null, "the menu shows the tree again");

        // photos dropped on an album move there as before ("Alben" takes none)
        var lake = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.Single(photo => photo.FileName == "IMG_2041.JPG");
        var photos = new DataTransfer();
        photos.Add(DataTransferItem.Create(PhotoSidebar.PhotoIdsFormat, lake.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal(DragDropEffects.None, menu.DropEffect(photos, null, ""));
        await DropOnAsync(window, "album:" + Christmas, photos);
        await TestData.UntilAsync(() => window.PhotosPage.Message == "1 Foto nach „2024.12.24 Weihnachten“ verschoben.", "the photo moved");
        Assert.Equal(Christmas, CatalogService.Find(lake.Id)?.AlbumPath);
        await TestData.SettleAsync();

        // a library that is only read takes no album
        var library = LibraryService.Current!;
        LibraryFiles.WriteManifest(folder, LibraryFiles.ReadManifest(folder)! with { FormatVersion = LibraryLayout.FormatVersion + 1 });
        LibraryService.Close();
        await LibraryService.OpenAsync(library.Id);
        await TestData.UntilAsync(() => menu.CanMoveAlbum is null, "the menu knows it");
        Assert.Equal(DragDropEffects.None, menu.DropEffect(summer, null, Harz));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Verschieben_on_the_albums_page_chooses_the_place_and_the_table_says_where_an_album_lies()
    {
        var folder = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        window.ShowAlbums();
        await TestData.SettleAsync();
        var page = window.AlbumsPage;
        page.Table.SelectedItem = AlbumService.Find(Summer);
        await TestData.SettleAsync();
        Assert.True(page.MoveButton.IsEnabled);

        page.MoveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => Dialogs.ChooseDialog.Current is not null, "the chooser");
        var chooser = Dialogs.ChooseDialog.Current!;
        Assert.Equal(("", "Oberste Ebene (Jahresordner)", "Hier liegt es jetzt"), (chooser.Entries[0].Key, chooser.Entries[0].Title, chooser.Entries[0].Detail));
        Assert.Contains(chooser.Entries, entry => entry.Key == Harz && entry.Depth == 1 && entry.Detail == "in 2025");
        Assert.DoesNotContain(chooser.Entries, entry => entry.Key == Summer);
        chooser.Answer(Harz);

        var moved = $"{Harz}/2024.07.14 Sommer am See";
        await TestData.UntilAsync(() => Directory.Exists(Path.Combine(folder, "2025", "2025.05.03 Wanderung im Harz", "2024.07.14 Sommer am See")), "the album moved");
        await TestData.UntilAsync(() => page.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == $"in „2025.05.03 Wanderung im Harz“ · {moved}"), "where it lies");
        Assert.Equal(moved, AlbumService.Find(moved)?.Path);

        // the moved album stays chosen – the next action is for it
        await TestData.SettleAsync();
        Assert.Equal(moved, page.Table.SelectedItem?.Path);

        // also when it is dragged in the menu while the page is shown, and when its form moves it
        var menu = window.Menu;
        menu.Reveal($"{moved}/x");
        await TestData.UntilAsync(() => menu.ItemOf("album:" + moved) is not null, "the album in the menu");
        var drag = new DataTransfer();
        drag.Add(DataTransferItem.Create(PhotoSidebar.AlbumPathFormat, moved));
        await DropOnAsync(window, PhotoSidebar.AlbumsKey, drag);
        await TestData.UntilAsync(() => AlbumService.Find(Summer) is not null, "back at the top");
        await TestData.SettleAsync();
        Assert.Equal(Summer, page.Table.SelectedItem?.Path);

        page.EditButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => window.CurrentPage is AlbumForm, "the form");
        window.AlbumForm.PlaceBox.SelectedItem = window.AlbumForm.PlaceBox.Items.OfType<AlbumPlace>().Single(place => place.Path == Wedding);
        window.AlbumForm.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => window.CurrentPage is AlbumsPage, "back on the albums");
        await TestData.SettleAsync();
        Assert.Equal($"{Wedding}/2024.07.14 Sommer am See", page.Table.SelectedItem?.Path);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_album_at_the_top_of_the_library_keeps_its_place_in_the_form_and_the_chooser_says_where_it_lies()
    {
        var folder = await _data.OpenSamplesAsync();
        var top = await AlbumService.MoveAsync(Christmas, AlbumPlace.LibraryTopPath);
        Assert.Equal("2024.12.24 Weihnachten", top);
        var window = await TestData.WindowAsync();
        var form = window.AlbumForm;

        // the form shows where it lies: the top of the library, not "Oberste Ebene" (the year folder 2024)
        window.ShowAlbumForm(top);
        await TestData.SettleAsync();
        var chosen = (AlbumPlace)form.PlaceBox.SelectedItem!;
        Assert.Equal((AlbumPlace.LibraryTopPath, "Bibliothek (ganz oben)"), (chosen.Path, chosen.Name));
        Assert.Equal($"Ordner: {top}", form.FolderText.Text);

        // a new title only: it stays where it is
        form.TitleBox.Text = "Weihnachten daheim";
        await TestData.SettleAsync();
        Assert.Equal("Ordner: 2024.12.24 Weihnachten daheim", form.FolderText.Text);
        form.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => window.CurrentPage is not AlbumForm, "back from the form");
        Assert.True(Directory.Exists(Path.Combine(folder, "2024.12.24 Weihnachten daheim")));
        Assert.False(Directory.Exists(Path.Combine(folder, "2024", "2024.12.24 Weihnachten daheim")));

        // "Verschieben …": here is the top of the library, "Oberste Ebene" is its year folder – chosen, it goes there
        window.ShowAlbums();
        await TestData.SettleAsync();
        var page = window.AlbumsPage;
        page.Table.SelectedItem = AlbumService.Find("2024.12.24 Weihnachten daheim");
        await TestData.SettleAsync();
        page.MoveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => Dialogs.ChooseDialog.Current is not null, "the chooser");
        var chooser = Dialogs.ChooseDialog.Current!;
        Assert.Equal(("", "Oberste Ebene (Jahresordner)", "Im Jahresordner 2024"), (chooser.Entries[0].Key, chooser.Entries[0].Title, chooser.Entries[0].Detail));
        Assert.Equal((AlbumPlace.LibraryTopPath, "Bibliothek (ganz oben)", "Hier liegt es jetzt"), (chooser.Entries[1].Key, chooser.Entries[1].Title, chooser.Entries[1].Detail));
        chooser.Answer("");
        // the move is done when the page follows the album (a window closed before would close the library under it)
        await TestData.UntilAsync(() => page.Table.SelectedItem?.Path == "2024/2024.12.24 Weihnachten daheim", "into its year folder");
        Assert.True(Directory.Exists(Path.Combine(folder, "2024", "2024.12.24 Weihnachten daheim")));
        await TestData.SettleAsync();
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Deleting_an_album_that_holds_albums_says_what_goes_into_the_trash_with_it()
    {
        await _data.OpenSamplesAsync();
        var empty = await AlbumService.CreateAsync(new DateOnly(2024, 8, 1), "Leer");
        var window = await TestData.WindowAsync();
        window.ShowAlbums();
        await TestData.SettleAsync();
        var page = window.AlbumsPage;

        async Task<string> AskedAsync(Button delete)
        {
            delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await TestData.UntilAsync(() => Dialogs.ConfirmDialog.Current is not null, "the question");
            var question = Dialogs.ConfirmDialog.Current!;
            var message = question.Message;
            question.Answer(false);
            await TestData.UntilAsync(() => Dialogs.ConfirmDialog.Current is null, "the question answered");
            return message;
        }

        page.Table.SelectedItem = AlbumService.Find(empty);
        await TestData.SettleAsync();
        Assert.Equal("Der leere Ordner wird entfernt.", await AskedAsync(page.DeleteButton));

        // the summer moved into it: the question names it and counts its photos – on the page and in the form
        await AlbumService.MoveAsync(Summer, empty);
        await TestData.SettleAsync();
        page.Table.SelectedItem = AlbumService.Find(empty);
        await TestData.SettleAsync();
        const string Asked = "Mit ihm kommen das Album „2024.07.14 Sommer am See“ darin und 4 Fotos in den Papierkorb der Bibliothek – von dort holst du alles zurück.";
        Assert.Equal(Asked, await AskedAsync(page.DeleteButton));
        window.ShowAlbumForm(empty);
        await TestData.SettleAsync();
        Assert.Equal(Asked, await AskedAsync(window.AlbumForm.DeleteButton));
        Assert.NotNull(AlbumService.Find($"{empty}/2024.07.14 Sommer am See"));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_album_dragged_in_the_menu_while_one_of_its_photos_is_open_shows_its_photos_at_the_new_place_after_going_back()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var menu = window.Menu;
        window.ShowPhotos(PhotoScope.Album, Summer);
        await TestData.UntilAsync(() => window.PhotosPage.Grid.Photos.Count == 4, "the summer in the grid");
        var photo = window.PhotosPage.Grid.Photos[0];
        window.ShowDevelop(photo.Id, window.PhotosPage.Grid.Photos);
        await TestData.UntilAsync(() => window.DevelopPage.Photo?.Id == photo.Id, "the photo view");
        menu.Reveal($"{Harz}/x");
        await TestData.UntilAsync(() => menu.ItemOf("album:" + Summer) is not null && menu.ItemOf("album:" + Harz) is not null, "both albums in the menu");

        var summer = new DataTransfer();
        summer.Add(DataTransferItem.Create(PhotoSidebar.AlbumPathFormat, Summer));
        await DropOnAsync(window, "album:" + Harz, summer);
        var moved = $"{Harz}/2024.07.14 Sommer am See";

        // the photo view says it over the photo – no notification of the desktop for what the person just did
        await TestData.UntilAsync(() => window.DevelopPage.Feedback == "„2024.07.14 Sommer am See“ liegt jetzt in „2025.05.03 Wanderung im Harz“.", "the message over the photo");
        Assert.NotNull(AlbumService.Find(moved));
        await TestData.SettleAsync();

        // back from the photo view: the album at its new place with its photos, marked in the menu
        window.GoBack();
        await TestData.UntilAsync(() => window.CurrentPage is PhotosPage && window.PhotosPage.Grid.Photos.Count == 4, "its photos after going back");
        Assert.Equal(moved, window.PhotosPage.Query.AlbumPath);
        Assert.Equal("2024.07.14 Sommer am See", window.PhotosPage.TitleText);
        Assert.Equal("album:" + moved, menu.Current);
        await TestData.UntilAsync(() => menu.ItemOf("album:" + moved)?.IsCurrent == true, "the album marked in the menu");
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_album_dragged_beside_the_settings_or_about_says_so_there_and_every_page_has_a_place_for_what_the_window_says()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        window.Menu.Reveal($"{Summer}/x");
        window.Menu.Reveal($"{Harz}/x");

        // dragged while Einstellungen are shown: the message stands above their tabs; while Über is shown: under its title – never on the desktop
        window.ShowSettings();
        var summer = new DataTransfer();
        summer.Add(DataTransferItem.Create(PhotoSidebar.AlbumPathFormat, Summer));
        await DropOnAsync(window, "album:" + Harz, summer);
        await TestData.UntilAsync(() => window.CurrentPage is SettingsPage settings && Shows(settings, "„2024.07.14 Sommer am See“ liegt jetzt in „2025.05.03 Wanderung im Harz“."),
            "the message on the settings");
        window.ShowAbout();
        var back = new DataTransfer();
        back.Add(DataTransferItem.Create(PhotoSidebar.AlbumPathFormat, $"{Harz}/2024.07.14 Sommer am See"));
        await DropOnAsync(window, PhotoSidebar.AlbumsKey, back);
        await TestData.UntilAsync(() => window.CurrentPage is AboutPage about && Shows(about, "„2024.07.14 Sommer am See“ liegt jetzt in „2024“."), "the message on about");

        // every page the window shows has its place for it
        var photo = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items[0];
        var pages = new (string Name, Action Show)[]
        {
            ("Alle Fotos", () => window.ShowPhotos(PhotoScope.All)),
            ("Fotoansicht", () => window.ShowDevelop(photo.Id, [photo])),
            ("Alben", () => window.ShowAlbums()),
            ("Album", () => window.ShowAlbumForm(Summer)),
            ("Entdecken", () => window.ShowExplore()),
            ("Sammlungen", () => window.ShowCollections()),
            ("Sammlung", () => window.ShowCollectionForm(null)),
            ("Importieren", () => window.ShowImport()),
            ("Bibliotheken", () => window.ShowLibraries()),
            ("Bibliothek", () => window.ShowLibraryForm(null)),
            ("Vorgaben", () => window.ShowPresets()),
            ("Entwicklungsvorgabe", () => window.ShowDevelopPresetForm(null, null)),
            ("Exportvorgabe", () => window.ShowExportPresetForm(null)),
            ("Papierkorb", () => window.ShowTrash()),
            ("Einstellungen", () => window.ShowSettings()),
            ("Über", () => window.ShowAbout()),
        };
        foreach (var (name, show) in pages)
        {
            show();
            await TestData.SettleAsync(2);
            var text = $"Eine Nachricht auf „{name}“.";
            window.ShowInfo(text, InfoSeverity.Success);
            await TestData.SettleAsync(1);
            Assert.True(Shows((Control)window.CurrentPage!, text), name);
        }

        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_list_keeps_the_row_chosen_on_screen_when_a_search_goes_and_a_moved_entry_until_the_page_names_its_new_key()
    {
        var entries = new List<string> { "Familienfotos", "Archiv auf der NAS", "Urlaub" };
        var list = new EntryList<string>("Suchen", "Liste", () => [.. entries], (entry, search) => EntryList<string>.Has(entry, search), entry => entry);
        var window = new Window { Width = 800, Height = 600, Content = new DockPanel { Children = { Ui.Docked(list.Toolbar, Dock.Top), list.Table } } };
        window.Show();
        list.Refresh();
        await TestData.SettleAsync(1);
        Assert.Equal("Familienfotos", list.Table.SelectedItem);

        // the person chooses one; a search that hides it chooses another – the row on screen, which stays chosen when the search goes (and the actions are for it)
        list.Table.SelectedItem = "Urlaub";
        list.Toolbar.SearchBox.Text = "NAS";
        await TestData.SettleAsync(1);
        Assert.Equal("Archiv auf der NAS", list.Table.SelectedItem);
        list.Toolbar.SearchBox.Text = "";
        await TestData.SettleAsync(1);
        Assert.Equal(("Archiv auf der NAS", "Archiv auf der NAS"), (list.Table.SelectedItem, list.ChosenKey));

        // an entry that left the list itself (an album moved) stays the chosen one until the page names its new key
        list.Table.SelectedItem = "Urlaub";
        entries[2] = "Urlaub 2024";
        list.Refresh();
        Assert.Equal("Urlaub", list.ChosenKey);
        list.ChosenKey = "Urlaub 2024";
        list.Refresh();
        Assert.Equal(("Urlaub 2024", "Urlaub 2024"), (list.Table.SelectedItem, list.ChosenKey));
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_photos_directly_in_the_library_folder_open_but_are_no_album_to_edit_move_or_delete()
    {
        var folder = await _data.OpenSamplesAsync();
        File.Copy(Path.Combine(folder, "2024", "2024.07.14 Sommer am See", "IMG_2041.JPG"), Path.Combine(folder, "IMG_9999.JPG"));
        await LibraryService.ScanAsync();
        var window = await TestData.WindowAsync();
        window.ShowAlbums();
        await TestData.SettleAsync();
        var page = window.AlbumsPage;

        page.Table.SelectedItem = AlbumService.List().Single(album => album.Path.Length == 0);
        await TestData.SettleAsync();
        Assert.Equal((false, false, false), (page.EditButton.IsEnabled, page.MoveButton.IsEnabled, page.DeleteButton.IsEnabled));
        page.Table.SelectedItem = AlbumService.Find(Summer);
        await TestData.SettleAsync();
        Assert.Equal((true, true, true), (page.EditButton.IsEnabled, page.MoveButton.IsEnabled, page.DeleteButton.IsEnabled));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Photos_go_on_no_year_folder_a_closed_one_opens_under_the_drag_and_what_stays_is_named()
    {
        var folder = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var menu = window.Menu;
        await TestData.UntilAsync(() => menu.ItemOf("album:2025") is not null, "the year in the menu");
        var all = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items;
        var (first, second) = (all.Single(photo => photo.FileName == "IMG_2041.JPG"), all.Single(photo => photo.FileName == "IMG_2047.JPG"));
        var photos = new DataTransfer();
        photos.Add(DataTransferItem.Create(PhotoSidebar.PhotoIdsFormat, FormattableString.Invariant($"{first.Id},{second.Id}")));

        // no album: the drop does nothing
        Assert.Equal(DragDropEffects.None, menu.DropEffect(photos, "2025", "2025"));
        await DropOnAsync(window, "album:2025", photos);
        await TestData.SettleAsync();
        Assert.Equal(Summer, CatalogService.Find(first.Id)!.AlbumPath);
        Assert.Null(menu.ItemOf("album:" + Harz));

        // resting on the closed year opens it, the album under the mouse is marked
        var year = menu.ItemOf("album:2025")!;
        window.DragDrop(year.TranslatePoint(new Point(20, 10), window)!.Value, Avalonia.Input.Raw.RawDragEventType.DragEnter, photos, DragDropEffects.Move, RawInputModifiers.None);
        await TestData.UntilAsync(() =>
        {
            menu.OpenDraggedOver();
            return menu.ItemOf("album:" + Harz) is { Bounds.Height: > 0 };
        }, "the year is open");
        var album = menu.ItemOf("album:" + Harz)!;
        var plain = album.Background;
        var over = album.TranslatePoint(new Point(20, 10), window)!.Value;
        window.DragDrop(over, Avalonia.Input.Raw.RawDragEventType.DragOver, photos, DragDropEffects.Move, RawInputModifiers.None);
        Assert.NotEqual(plain, album.Background);
        window.DragDrop(over, Avalonia.Input.Raw.RawDragEventType.DragLeave, photos, DragDropEffects.Move, RawInputModifiers.None);
        Assert.Equal(plain, album.Background);

        // one of them is gone from the disk meanwhile: the other moves, the page says which stayed
        File.Delete(Path.Combine(folder, second.Path.Replace('/', Path.DirectorySeparatorChar)));
        await DropOnAsync(window, "album:" + Harz, photos);
        await TestData.UntilAsync(() => window.PhotosPage.Message == "1 Foto nach „2025.05.03 Wanderung im Harz“ verschoben, 1 nicht: IMG_2047.JPG gibt es nicht mehr.", "what stayed");
        Assert.Equal(Harz, CatalogService.Find(first.Id)!.AlbumPath);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_year_folder_with_photos_of_its_own_is_no_album_to_edit_move_or_drag()
    {
        var folder = await _data.OpenSamplesAsync();
        File.Copy(Path.Combine(folder, "2024", "2024.12.24 Weihnachten", "DSC_0815.JPG"), Path.Combine(folder, "2024", "DSC_0815.JPG"));
        await LibraryService.ScanAsync();
        var window = await TestData.WindowAsync();
        window.ShowAlbums();
        await TestData.SettleAsync();
        var page = window.AlbumsPage;

        // the albums page lists it (photos lie in it) – it can be opened and deleted, not edited or moved
        page.Table.SelectedItem = AlbumService.Find("2024");
        await TestData.SettleAsync();
        Assert.Equal((false, false, true), (page.EditButton.IsEnabled, page.MoveButton.IsEnabled, page.DeleteButton.IsEnabled));

        // the menu drags it nowhere – its albums as ever
        var menu = window.Menu;
        await TestData.UntilAsync(() => menu.ItemOf("album:2024") is not null, "the year in the menu");
        Assert.False(menu.CanDrag("2024"));
        Assert.True(menu.CanDrag(Summer));
        var year = new DataTransfer();
        year.Add(DataTransferItem.Create(PhotoSidebar.AlbumPathFormat, "2024"));
        Assert.Equal(DragDropEffects.None, menu.DropEffect(year, null, Harz));
        Assert.Equal(DragDropEffects.None, menu.DropEffect(year, null, ""));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_album_form_beside_the_menu_goes_on_with_its_album_when_that_one_or_the_album_it_lies_in_is_dragged_elsewhere()
    {
        var folder = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var menu = window.Menu;
        var form = window.AlbumForm;
        menu.Reveal($"{Summer}/x");
        menu.Reveal($"{Harz}/x");
        await TestData.UntilAsync(() => menu.ItemOf("album:" + Summer) is not null && menu.ItemOf("album:" + Harz)?.Bounds.Width > 0, "both albums in the menu");

        // a new title typed, then the album dragged onto the hike: the form shows it there and saves it there with the title
        window.ShowAlbumForm(Summer);
        await TestData.SettleAsync();
        form.TitleBox.Text = "Sommer am Badesee";
        var summer = new DataTransfer();
        summer.Add(DataTransferItem.Create(PhotoSidebar.AlbumPathFormat, Summer));
        await DropOnAsync(window, "album:" + Harz, summer);
        await TestData.UntilAsync(() => AlbumService.Find($"{Harz}/2024.07.14 Sommer am See") is not null, "the album moved");
        await TestData.UntilAsync(() => form.PlaceBox.SelectedItem is AlbumPlace place && place.Path == Harz, "the form at the new place");
        Assert.Same(form, window.CurrentPage);
        Assert.Equal("Sommer am Badesee", form.TitleBox.Text);
        Assert.Equal($"Ordner: {Harz}/2024.07.14 Sommer am Badesee", form.FolderText.Text);
        form.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => window.CurrentPage is not AlbumForm, "back from the form");
        Assert.True(Directory.Exists(Path.Combine(folder, "2025", "2025.05.03 Wanderung im Harz", "2024.07.14 Sommer am Badesee")));

        // the form of an album inside one that is dragged: at the new place too, and "In den Papierkorb" asks about it
        var boat = await AlbumService.CreateAsync(new DateOnly(2024, 12, 25), "Schlittenfahrt", Christmas);
        menu.Reveal($"{Wedding}/x");
        await TestData.UntilAsync(() => menu.ItemOf("album:" + Wedding)?.Bounds.Width > 0, "the wedding in the menu");
        window.ShowAlbumForm(boat);
        await TestData.SettleAsync();
        var christmas = new DataTransfer();
        christmas.Add(DataTransferItem.Create(PhotoSidebar.AlbumPathFormat, Christmas));
        await DropOnAsync(window, "album:" + Wedding, christmas);
        var inside = $"{Wedding}/2024.12.24 Weihnachten";
        await TestData.UntilAsync(() => AlbumService.Find($"{inside}/2024.12.25 Schlittenfahrt") is not null, "the album it lies in moved");
        await TestData.UntilAsync(() => form.PlaceBox.SelectedItem is AlbumPlace place && place.Path == inside, "the form at the new place");
        Assert.Equal($"Ordner: {inside}/2024.12.25 Schlittenfahrt", form.FolderText.Text);
        form.DeleteButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => Dialogs.ConfirmDialog.Current is not null, "the question");
        Assert.Equal("„2024.12.25 Schlittenfahrt“ in den Papierkorb?", Dialogs.ConfirmDialog.Current!.Title);
        Dialogs.ConfirmDialog.Current!.Answer(false);
        await TestData.UntilAsync(() => Dialogs.ConfirmDialog.Current is null, "the question answered");
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Typing_in_Liegt_in_looks_for_a_place_by_its_name()
    {
        await _data.OpenSamplesAsync();
        var moved = await AlbumService.MoveAsync(Summer, Harz);
        var window = await TestData.WindowAsync();
        var form = window.AlbumForm;
        window.ShowAlbumForm(moved);
        await TestData.SettleAsync();
        AlbumPlace Chosen() => (AlbumPlace)form.PlaceBox.SelectedItem!;
        Assert.Equal(Harz, Chosen().Path);

        void Type(string text) => form.PlaceBox.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = text, Source = form.PlaceBox });

        // a letter no place starts with changes nothing (it never jumps to "Oberste Ebene")
        Type("a");
        await TestData.SettleAsync();
        Assert.Equal(Harz, Chosen().Path);

        // the beginning of a name finds it
        await Task.Delay(1500);
        Type("2025.09");
        await TestData.SettleAsync();
        Assert.Equal(Wedding, Chosen().Path);
        Assert.Equal($"Ordner: {Wedding}/2024.07.14 Sommer am See", form.FolderText.Text);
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
        await TestData.UntilAsync(() => photos.Grid.Photos.Count == 16, "16 photos in the grid (the rejected one is no memory)");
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
        await TestData.UntilAsync(() => grid.Photos.Count == 16, "all photos but the rejected one");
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
            window.ShowExplore();
            await TestData.SettleAsync(2);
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

    [AvaloniaFact]
    public async Task Cropping_is_a_mode_of_its_own_and_nothing_is_saved_before_fertig()
    {
        var folder = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        var photo = page.Photo!;
        var sidecar = LibraryLayout.SidecarOf(PathOf(folder, photo));
        var before = TextOf(sidecar);
        var settings = page.Settings;

        // while the frame is on the photo only the crop bar works: no slider, no look, no turn, no other photo
        page.Tabs.SelectedItem = page.EditTab;
        await TestData.SettleAsync();
        page.StartCrop();
        await page.Rendering;
        await TestData.SettleAsync();
        Assert.False(page.Panel.IsEffectivelyEnabled);
        Assert.False(page.Tabs.IsEffectivelyEnabled);
        Assert.False(page.RotateRightButton.IsEnabled);
        Assert.False(page.CompareToggle.IsEnabled);
        Assert.False(page.Filmstrip.IsEffectivelyEnabled);
        Assert.True(page.Stage.Crop.IsVisible);
        Press(page, Key.Right, Ui.CommandKey.Modifier);
        Press(page, Key.Right);
        Assert.Equal((photo.Id, settings), (page.Photo!.Id, page.Settings));

        // the straightening of the crop bar is kept apart until Fertig: the save timer writes nothing
        page.CropAngle.Value = 5;
        page.Stage.Crop.Frame = new Rect(0.2, 0.2, 0.5, 0.5);
        await page.Rendering;
        Assert.Equal(settings, page.Settings);
        await WaitAsync(800);
        Assert.Equal(before, TextOf(sidecar));

        // leaving the view drops it: nothing is written, now or when the next photo opens
        window.GoBack();
        await TestData.SettleAsync();
        Assert.False(page.IsCropping);
        Assert.Equal(before, TextOf(sidecar));
        Assert.Equal(settings, DevelopService.Get(photo.Id));
        var next = await OpenPhotoAsync(window, "IMG_2041.JPG");
        await WaitAsync(800);
        Assert.Equal(before, TextOf(sidecar));
        Assert.Equal(settings, DevelopService.Get(photo.Id));

        // Fertig takes the frame and the straightening together; the panel and the stage follow (the stage in the shape of the crop)
        next.StartCrop();
        var photoAspect = next.Stage.Crop.PhotoAspect;
        next.CropAngle.Value = 3;
        next.Stage.Crop.Frame = new Rect(0.1, 0.1, 0.5, 0.6);
        next.EndCrop(apply: true);
        await next.FlushAsync();
        await next.Rendering;
        var saved = XmpSidecar.Read(PathOf(folder, next.Photo!))!.Develop;
        Assert.Equal((3.0, 0.1, 0.6, 0.7), (saved.Angle, Math.Round(saved.CropLeft, 3), Math.Round(saved.CropRight, 3), Math.Round(saved.CropBottom, 3)));
        Assert.Equal(3, next.Panel.SliderOf("Ausrichten").Value);
        Assert.Equal(photoAspect * 0.5 / 0.6, next.Stage.PhotoSize.Width / next.Stage.PhotoSize.Height, 2);
        Assert.True(next.Panel.IsEffectivelyEnabled);
        Assert.False(next.Stage.Crop.IsVisible);

        // Abbrechen after a change of the frame: the view, the panel and the file agree
        next.StartCrop();
        next.CropAngle.Value = -2;
        next.Stage.Crop.Frame = new Rect(0, 0, 1, 1);
        next.EndCrop(apply: false);
        await next.FlushAsync();
        Assert.Equal(3, next.Settings.Angle);
        Assert.Equal(next.Settings, next.Panel.Settings);
        Assert.Equal(next.Settings, DevelopService.Validate(XmpSidecar.Read(PathOf(folder, next.Photo!))!.Develop));
        Assert.Equal(Saved, next.SaveState);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_library_switch_while_cropping_writes_nothing_into_the_other_library()
    {
        var other = Path.Combine(_data.Folder, "Zweite");
        SamplePhotos.Write(other, 480);
        var second = LibraryService.Save(new LibraryInput { Name = "Zweite", Kind = LibraryKind.Folder, FolderPath = other });
        await LibraryService.OpenAsync(second.Id);
        await LibraryService.ScanAsync();
        var folder = await _data.OpenSamplesAsync();
        var first = LibraryService.Current!;
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        var photo = page.Photo!;
        var untouched = Sidecars(other);

        // a slider moved a moment ago and a crop on the photo – then the other library opens without the photo view being asked (as from outside)
        page.Panel.SliderOf("Belichtung").Value = 1.2;
        page.StartCrop();
        page.CropAngle.Value = 4;
        page.Stage.Crop.Frame = new Rect(0.2, 0.2, 0.4, 0.4);
        await LibraryService.OpenAsync(second.Id);
        window.ShowPhotos(PhotoScope.All);
        await WaitAsync(800);
        Assert.Equal(untouched, Sidecars(other));

        // the photo of the same id in the other library opens as it is and stays so
        await TestData.UntilAsync(() => window.PhotosPage.Grid.Photos.Count == 16, "the other library in the grid");
        var same = window.PhotosPage.Grid.Photos.Single(each => each.Id == photo.Id);
        window.ShowDevelop(same.Id, window.PhotosPage.Grid.Photos);
        await page.Showing;
        await page.Rendering;
        await WaitAsync(800);
        Assert.Equal(untouched, Sidecars(other));
        Assert.False(page.IsCropping);

        // through the title bar: what is pending goes into its own library first, a crop not taken is dropped
        page.Panel.SliderOf("Kontrast").Value = 40;
        page.StartCrop();
        page.Stage.Crop.Frame = new Rect(0.3, 0.3, 0.3, 0.3);
        await window.OpenLibraryAsync(first.Id);
        window.ShowPhotos(PhotoScope.All);
        await TestData.SettleAsync();
        var kept = XmpSidecar.Read(PathOf(other, same))!.Develop;
        Assert.Equal((40.0, 1.0), (kept.Contrast, kept.CropRight));
        Assert.NotEqual(40, XmpSidecar.Read(PathOf(folder, CatalogService.Find(same.Id)!))?.Develop.Contrast);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Marks_and_texts_of_the_grid_never_go_into_a_library_opened_meanwhile()
    {
        var other = Path.Combine(_data.Folder, "Zweite");
        SamplePhotos.Write(other, 480);
        var second = LibraryService.Save(new LibraryInput { Name = "Zweite", Kind = LibraryKind.Folder, FolderPath = other });
        await LibraryService.OpenAsync(second.Id);
        await LibraryService.ScanAsync();
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var photos = window.PhotosPage;
        await TestData.UntilAsync(() => photos.Grid.Photos.Count == 16, "the first library in the grid");
        var lake = photos.Grid.Photos.Single(each => each.FileName == "IMG_2047.JPG");
        photos.Grid.Select(lake.Id);
        await TestData.SettleAsync();
        var untouched = Sidecars(other);

        // the other library opens from outside (the tray, the cloud) – the grid and the panel still show the photos of the first one: a star, a keyword and a
        // title typed then change nothing there (the same ids are other photos in the other library)
        await LibraryService.OpenAsync(second.Id);
        Press(photos.Grid, Key.D5);
        await photos.ChangeMarksAsync(ids => CatalogService.AddKeywordAsync(ids, "Falsch"));
        photos.Panel.TitleBox.Text = "Falscher Titel";
        Press(photos.Panel.TitleBox, Key.Enter);
        await WaitAsync(400);
        Assert.Equal(untouched, Sidecars(other));

        // once the grid shows the other library, a change goes into it
        await TestData.UntilAsync(() => photos.Grid.Photos.Count == 16 && LibraryService.Current?.Id == second.Id, "the other library in the grid");
        photos.Grid.Select(photos.Grid.Photos.Single(each => each.FileName == "IMG_2047.JPG").Id);
        await TestData.SettleAsync();
        await photos.ChangeMarksAsync(ids => CatalogService.AddKeywordAsync(ids, "Richtig"));
        Assert.Contains("Richtig", XmpSidecar.Read(Path.Combine(other, "2024", "2024.07.14 Sommer am See", "IMG_2047.JPG"))!.Marks.Keywords);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_assistant_answers_on_the_settings_of_now_and_an_answer_after_leaving_is_dropped()
    {
        var folder = await _data.OpenSamplesAsync();
        var gate = new TaskCompletionSource();
        var ai = new FakeAi { Gate = gate.Task, Answer = prompt => prompt.Contains("You edit this photo", StringComparison.Ordinal) ? Warmer : null };
        Core.Infrastructure.AiClient.HandlerFactory = () => ai;
        AiService.Save(new Core.Models.AiSettings { IsEnabled = true, VisionModel = "gemma3" });
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        var photo = page.Photo!;
        page.Tabs.SelectedItem = page.AssistantTab;
        page.Wish.Text = "wärmer";
        page.Ask.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        // what is changed while it thinks stays: a slider, a star
        page.Panel.SliderOf("Belichtung").Value = 1;
        Press(page, Key.D3);
        await TestData.UntilAsync(() => CatalogService.Find(photo.Id)!.Marks.Rating == 3, "the star");
        Assert.False(page.Asking.IsCompleted);
        gate.SetResult();
        await page.Asking;
        Assert.Equal((30.0, 1.0), (page.Settings.Temperature, page.Settings.Exposure));
        Assert.Equal(3, CatalogService.Find(photo.Id)!.Marks.Rating);

        // asked again, then the view is left and the photo turned in the grid: the late answer changes nothing
        var slow = new TaskCompletionSource();
        ai.Gate = slow.Task;
        ai.Answer = prompt => prompt.Contains("You edit this photo", StringComparison.Ordinal) ? "{\"changes\": {\"Temperature\": 70}}" : null;
        page.Wish.Text = "noch wärmer";
        page.Ask.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.SettleAsync(2);
        window.GoBack();
        await TestData.SettleAsync();
        await DevelopService.RotateAsync([photo.Id], 1);
        slow.SetResult();
        await page.Asking;
        await WaitAsync(300);
        var developed = DevelopService.Get(photo.Id);
        Assert.Equal((1, 30.0, 1.0), (developed.Rotation, developed.Temperature, developed.Exposure));
        Assert.Equal(developed, DevelopService.Validate(XmpSidecar.Read(PathOf(folder, photo))!.Develop));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Enter_in_the_wish_asks_and_shift_enter_makes_a_new_line()
    {
        await _data.OpenSamplesAsync();
        var ai = new FakeAi { Answer = prompt => prompt.Contains("You edit this photo", StringComparison.Ordinal) ? Warmer : null };
        Core.Infrastructure.AiClient.HandlerFactory = () => ai;
        AiService.Save(new Core.Models.AiSettings { IsEnabled = true, VisionModel = "gemma3" });
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        page.Tabs.SelectedItem = page.AssistantTab;
        await TestData.SettleAsync();
        page.Wish.Focus();
        page.Wish.Text = "wärmer";
        page.Wish.CaretIndex = page.Wish.Text.Length;

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Shift);
        Assert.Contains("\n", page.Wish.Text, StringComparison.Ordinal);
        Assert.True(page.Asking.IsCompleted);

        page.Wish.Text = "wärmer";
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await page.Asking;
        Assert.Equal("wärmer", page.Wish.Text);
        Assert.Equal(30, page.Settings.Temperature);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_crop_frame_is_grabbed_at_its_edges_moved_from_inside_and_keeps_its_ratio()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        page.StartCrop();
        await page.Rendering;
        await TestData.SettleAsync();
        var crop = page.Stage.Crop;
        var (width, height) = (crop.Bounds.Width, crop.Bounds.Height);
        Point At(double x, double y) => crop.TranslatePoint(new Point(x, y), window)!.Value;
        void Drag(Point from, Point to)
        {
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left);
        }

        // the left edge of a frame over the whole photo, a few pixels inside the photo
        Drag(At(5, height / 2), At(55, height / 2));
        Assert.InRange(crop.Frame.Left, 50 / width, 60 / width);

        // moved from inside, away from the lines of the thirds
        crop.Frame = new Rect(0.2, 0.2, 0.4, 0.4);
        var inside = At(width * (0.2 + 0.4 * 0.45), height * (0.2 + 0.4 * 0.55));
        Drag(inside, inside + new Point(40, 30));
        Assert.Equal((0.4, 0.4), (Math.Round(crop.Frame.Width, 6), Math.Round(crop.Frame.Height, 6)));
        Assert.InRange(crop.Frame.Left, 0.2 + 35 / width, 0.2 + 45 / width);

        // a release elsewhere (another window took the mouse): the frame no longer follows a pointer without a button
        var corner = At(width * crop.Frame.Right, height * crop.Frame.Bottom);
        window.MouseDown(corner, MouseButton.Left);
        window.MouseMove(corner + new Point(-20, -20), RawInputModifiers.LeftMouseButton);
        var dragged = crop.Frame;
        window.MouseMove(corner + new Point(-80, -80), RawInputModifiers.None);
        Assert.Equal(dragged, crop.Frame);
        window.MouseUp(corner, MouseButton.Left);

        // 3 : 2 – the top edge works and the bottom stays; at the border the frame stops instead of sliding
        page.CropRatio.SelectedIndex = 4;
        var framed = crop.Frame;
        Drag(At(width * (framed.Left + framed.Width / 2), height * framed.Top + 2), At(width * (framed.Left + framed.Width / 2), height * framed.Top + 42));
        Assert.True(crop.Frame.Height < framed.Height - 0.05);
        Assert.Equal(framed.Bottom, crop.Frame.Bottom, 3);
        Assert.Equal(1.5, crop.Frame.Width / crop.Frame.Height * crop.PhotoAspect, 2);
        var shrunk = crop.Frame;
        Drag(At(width * shrunk.Right - 2, height * (shrunk.Top + shrunk.Height / 2)), At(width * shrunk.Right + 60, height * (shrunk.Top + shrunk.Height / 2)));
        Assert.Equal((Math.Round(shrunk.Left, 6), Math.Round(shrunk.Top, 6)), (Math.Round(crop.Frame.Left, 6), Math.Round(crop.Frame.Top, 6)));
        Assert.True(crop.Frame.Bottom <= 1.000001);

        // Hoch/Quer: the same ratio upright on a photo that lies across
        page.SwapRatio.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(2.0 / 3, crop.Frame.Width / crop.Frame.Height * crop.PhotoAspect, 2);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Enter_on_a_button_of_the_crop_bar_reached_with_tab_does_that_button()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        page.StartCrop();
        await TestData.SettleAsync();
        page.Stage.Crop.Frame = new Rect(0.2, 0.2, 0.5, 0.5);
        var cancel = page.CropBar.GetVisualDescendants().OfType<Button>().First(button => button.Content is IconLabel { Text: "Abbrechen" });
        cancel.Focus(NavigationMethod.Tab);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.False(page.IsCropping);
        Assert.Equal(1, page.Settings.CropRight);

        // anywhere else Enter is Fertig
        page.StartCrop();
        await TestData.SettleAsync();
        page.Stage.Crop.Frame = new Rect(0.2, 0.2, 0.5, 0.5);
        page.Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.False(page.IsCropping);
        Assert.Equal(0.7, Math.Round(page.Settings.CropRight, 3));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Undo_takes_back_one_slider_or_click_at_a_time_and_turning_keeps_the_crop()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        var start = page.Settings;
        Assert.False(page.UndoButton.IsEnabled);

        // two sliders right after each other are two steps
        page.Panel.SliderOf("Belichtung").Value = 0.5;
        page.Panel.SliderOf("Kontrast").Value = 20;
        Assert.True(page.UndoButton.IsEnabled);
        page.UndoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal((0.5, start.Contrast), (page.Settings.Exposure, page.Settings.Contrast));
        Press(page, Key.Z, Ui.CommandKey.Modifier);
        Assert.Equal(start, page.Settings);

        // two quick clicks on "Rechts" are two steps; a turn keeps the crop on the same part of the photo
        page.StartCrop();
        page.Stage.Crop.Frame = new Rect(0, 0, 0.5, 1);
        page.EndCrop(apply: true);
        var cropped = page.Settings;
        var right = page.Panel.GetLogicalDescendants().OfType<Button>().First(button => button.Content is IconLabel { Text: "Rechts" });
        right.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        right.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(DevelopService.Validate(cropped.Turned(2)), page.Settings);
        Press(page, Key.Z, Ui.CommandKey.Modifier);
        Assert.Equal(DevelopService.Validate(cropped.Turned(1)), page.Settings);
        Press(page, Key.Z, Ui.CommandKey.Modifier);
        Assert.Equal(cropped, page.Settings);

        // Ctrl+← turns as on a German keyboard; AltGr (Ctrl+Alt) never does – AltGr+ß is a backslash
        Press(page, Key.OemOpenBrackets, KeyModifiers.Control | KeyModifiers.Alt);
        Assert.Equal(cropped, page.Settings);
        Press(page, Key.Left, Ui.CommandKey.Modifier);
        Assert.Equal(DevelopService.Validate(cropped.Turned(-1)), page.Settings);
        page.RotateRightButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(cropped, page.Settings);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Zoomed_in_a_change_keeps_the_sharp_picture_and_the_before_view_is_never_replaced()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        page.Stage.ZoomTo(page.Stage.Scale * 2.5);
        await TestData.UntilAsync(() => page.ShowsFullSize, "the full size");
        var sharp = page.Stage.Source;

        page.Panel.SliderOf("Belichtung").Value = 0.6;
        await page.Rendering;
        Assert.Same(sharp, page.Stage.Source);
        Assert.True(page.IsLoadingFullSize);
        await TestData.UntilAsync(() => page.ShowsFullSize, "the full size of the new settings");
        Assert.False(page.IsLoadingFullSize);

        // V held: the photo before its development – no full size takes its place
        page.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.V, Source = page });
        await page.Rendering;
        var before = page.Stage.Source;
        Assert.False(page.ShowsFullSize);
        await WaitAsync(600);
        await page.FullRendering;
        Assert.Same(before, page.Stage.Source);
        page.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.V, Source = page });
        await TestData.UntilAsync(() => page.ShowsFullSize, "after again, sharp at once");
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_wheel_zooms_in_proportion_and_the_zoom_stays_between_fitted_and_its_limit()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        var stage = page.Stage;
        var fit = stage.Scale;
        var middle = stage.TranslatePoint(new Point(stage.Bounds.Width / 2, stage.Bounds.Height / 2), window)!.Value;

        // a touchpad's small step zooms a little; a sideways swipe never zooms
        window.MouseMove(middle);
        window.MouseWheel(middle, new Vector(0, 0.1));
        Assert.False(stage.IsFitted);
        Assert.InRange(stage.Scale / fit, 1.001, 1.05);
        var zoomed = stage.Scale;
        window.MouseWheel(middle, new Vector(1, 0));
        Assert.Equal(zoomed, stage.Scale);

        // at most four pixels of the screen per pixel (or twice the fitted size)
        stage.ZoomTo(1000);
        Assert.Equal(Math.Max(4, fit * 2), stage.Scale, 3);

        // the window grows past that zoom: the photo is fitted again; fitted larger than four, + still zooms in
        window.Width = 3600;
        window.Height = 2600;
        await TestData.SettleAsync();
        Assert.True(stage.IsFitted);
        var large = stage.Scale;
        Assert.True(large > 4);
        stage.ZoomBy(1.25);
        Assert.True(stage.Scale > large);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_looks_are_drawn_again_after_a_turn_and_a_new_preset_shows_among_them()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        page.Tabs.SelectedItem = page.LooksTab;
        await TestData.UntilAsync(() => page.Looks.GetVisualDescendants().OfType<Button>().Any(button => AutomationProperties.GetName(button) is { } name && name.StartsWith("Look ", StringComparison.Ordinal)), "the looks drawn on the photo");
        await page.LooksShown;
        Assert.True(page.Looks.Strength.IsVisible);
        Assert.False(page.Looks.Strength.IsEnabled);
        PixelSize Tile() => page.Looks.GetLogicalDescendants().OfType<Image>().Select(image => image.Source).OfType<Bitmap>().First().PixelSize;
        Assert.True(Tile().Width > Tile().Height);

        Press(page, Key.Right, Ui.CommandKey.Modifier);
        await TestData.UntilAsync(() => Tile().Height > Tile().Width, "the looks turned with the photo");

        PresetService.SaveDevelop(null, "Mein Look", "", new DevelopSettings { Contrast = 30 });
        await TestData.UntilAsync(() => page.Looks.Choices.Any(choice => choice.Group == LookGallery.OwnGroup && choice.Name == "Mein Look"), "the new preset");
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task In_a_read_only_library_every_control_that_would_change_something_rests()
    {
        var folder = await _data.OpenSamplesAsync();
        var library = LibraryService.Current!;
        LibraryFiles.WriteManifest(folder, LibraryFiles.ReadManifest(folder)! with { FormatVersion = LibraryLayout.FormatVersion + 1 });
        LibraryService.Close();
        await LibraryService.OpenAsync(library.Id);
        Assert.False(LibraryService.CanWrite);
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        Assert.All(new Control[] { page.RotateRightButton, page.CopyButton, page.UndoButton, page.Panel }, control => Assert.False(control.IsEnabled));
        Assert.False(page.Looks.CanApply);
        Assert.Equal("Nur lesen", page.SaveState);
        page.StartCrop();
        Assert.False(page.IsCropping);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Photo_only_folds_the_menu_for_the_moment_and_says_over_the_photo_what_happened()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        Assert.False(window.IsSidebarCollapsed);
        Press(page, Key.F);
        Assert.True(window.IsSidebarCollapsed);
        Assert.False(SettingsService.Get().IsSidebarCollapsed);
        Press(page, Key.F);
        Assert.False(window.IsSidebarCollapsed);

        // "Kopie speichern" sits with Exportieren, not beside the chip that says the development is saved (Verbessern has only Exportieren); a copy says where it
        // is, over the photo, and shows in the filmstrip
        Assert.False(page.CopyButton.IsEffectivelyVisible);
        page.Tabs.SelectedItem = page.EditTab;
        var chip = page.GetVisualDescendants().OfType<Border>().First(border => AutomationProperties.GetName(border) == "Gespeichert");
        Assert.DoesNotContain(page.CopyButton, ((Panel)chip.Parent!).Children);
        Assert.Equal("Kopie speichern", Assert.IsType<IconLabel>(page.CopyButton.Content).Text);
        Assert.True(page.CopyButton.IsEffectivelyVisible);
        page.CopyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => page.Feedback?.Contains("liegt jetzt im Album", StringComparison.Ordinal) == true, "the copy saved");
        Assert.Contains(page.Filmstrip.Items.OfType<PhotoRecord>(), photo => photo.FileName == "IMG_2047 (bearbeitet).jpg");

        Press(page, Key.F);
        window.GoBack();
        await TestData.SettleAsync();
        Assert.False(window.IsSidebarCollapsed);
        Assert.False(SettingsService.Get().IsSidebarCollapsed);
        page.ShowPanels(panel: true, filmstrip: true);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Stepping_quickly_through_the_photos_develops_the_one_shown_last_and_compares_with_its_own_before()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        page.CompareToggle.IsChecked = true;
        await page.Rendering;
        var first = page.Stage.BeforeSource;
        Assert.NotNull(first);

        Press(page, Key.Right);
        Press(page, Key.Right);
        Press(page, Key.Right);
        await TestData.UntilAsync(() => page.DevelopedId == page.Photo!.Id && page.Rendering.IsCompleted && page.Showing.IsCompleted, "the last photo developed");
        Assert.NotEqual("IMG_2047.JPG", page.Photo!.FileName);
        Assert.NotNull(page.Stage.BeforeSource);
        Assert.NotSame(first, page.Stage.BeforeSource);

        // zoomed in, the divider stays at the edge of the stage – it is grabbed there and moves, the photo does not
        var stage = page.Stage;
        stage.ZoomTo(stage.Scale * 2.5, new Point(stage.Bounds.Width - 10, stage.Bounds.Height / 2));
        await TestData.SettleAsync();
        var picture = stage.PictureRect;
        Assert.True(picture.X + picture.Width / 2 < 0, "the middle of the photo is left of the stage");
        var grip = stage.TranslatePoint(new Point(3, stage.Bounds.Height / 2), window)!.Value;
        window.MouseDown(grip, MouseButton.Left);
        window.MouseMove(grip + new Point(120, 0), RawInputModifiers.LeftMouseButton);
        window.MouseUp(grip + new Point(120, 0), MouseButton.Left);
        Assert.Equal(picture, stage.PictureRect);
        page.CompareToggle.IsChecked = false;
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_photo_whose_size_the_index_does_not_know_keeps_its_shape_and_its_crop_ratio()
    {
        var folder = await _data.OpenSamplesAsync();
        var square = Path.Combine(folder, "2024", "2024.07.14 Sommer am See", "Quadrat.webp");
        using (var bitmap = new SkiaSharp.SKBitmap(300, 300))
        {
            bitmap.Erase(new SkiaSharp.SKColor(200, 120, 60));
            using var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Webp, 90);
            File.WriteAllBytes(square, data.ToArray());
        }

        await LibraryService.ScanAsync();
        var window = await TestData.WindowAsync();
        var grid = window.PhotosPage.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count == 17, "the square photo in the grid (16 samples: the rejected one is no memory)");
        var photo = grid.Photos.Single(each => each.FileName == "Quadrat.webp");
        window.ShowDevelop(photo.Id, grid.Photos);
        var page = window.DevelopPage;
        await page.Showing;
        await page.Rendering;
        Assert.Equal(1, page.Stage.PhotoSize.Width / page.Stage.PhotoSize.Height, 3);
        Assert.Equal((300, 300), (CatalogService.Find(photo.Id)!.Width, CatalogService.Find(photo.Id)!.Height));

        // 4 : 3 in pixels of the photo, not in shares of a photo of 3 : 2
        page.StartCrop();
        page.CropRatio.SelectedIndex = 3;
        var frame = page.Stage.Crop.Frame;
        Assert.Equal(4.0 / 3, frame.Width / frame.Height, 3);
        page.EndCrop(apply: true);
        await page.Rendering;
        Assert.Equal(4.0 / 3, page.Stage.PhotoSize.Width / page.Stage.PhotoSize.Height, 2);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_mark_given_while_the_next_photo_loads_stays_with_its_photo_and_the_view_goes_on_with_the_next()
    {
        var folder = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        var first = page.Photo!;
        var firstDevelop = page.Settings;
        var stars = (CatalogService.Find(first.Id)!.Marks.Rating + 1) % 6;
        var ratings = window.PhotosPage.Grid.Photos.ToDictionary(photo => photo.Id, photo => CatalogService.Find(photo.Id)!.Marks.Rating);

        // the index still holds what an older MatPhoto read: the development of the next photo is read from its sidecar, which takes a moment; the writes of
        // the marks wait meanwhile
        var session = LibraryService.Session!;
        session.Store.SetState("develop-outdated", "1");
        var writes = new TaskCompletionSource();
        var held = session.ChangeOneByOneAsync(async () =>
        {
            await writes.Task;
            return true;
        }, CancellationToken.None);

        // → and at once a star and R – on the photo still shown
        Press(page, Key.Right);
        Press(page, Key.D0 + stars);
        Press(page, Key.R);
        await page.Showing;
        var next = page.Photo!;
        Assert.NotEqual(first.Id, next.Id);
        writes.SetResult();
        await held;
        await TestData.UntilAsync(() => CatalogService.Find(first.Id)!.Marks.Rating == stars, "the star of the first photo");
        await TestData.SettleAsync();
        await page.Rendering;
        Assert.Equal((next.Id, next.Id), (page.Photo!.Id, page.DevelopedId));
        Assert.Equal(ratings[next.Id], CatalogService.Find(next.Id)!.Marks.Rating);
        Assert.False(page.IsCropping);

        // a change now is the next photo's; the first one keeps its own development
        page.Panel.SliderOf("Belichtung").Value = 0.7;
        await page.FlushAsync();
        Assert.Equal(0.7, XmpSidecar.Read(PathOf(folder, next))!.Develop.Exposure);
        Assert.Equal(firstDevelop, DevelopService.Validate(XmpSidecar.Read(PathOf(folder, first))!.Develop));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_photo_that_cannot_be_read_does_not_stop_the_develop_of_the_next_one()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        var first = page.Photo!;

        // the develop of the first photo takes long and then fails (a truncated RAW on the NAS); → is pressed meanwhile
        var gate = new TaskCompletionSource();
        Pages.DevelopPage.DevelopForTests = async (photo, settings) =>
        {
            if (photo.Id == first.Id)
            {
                await gate.Task;
                throw new Core.Imaging.ImageDecodeException($"{photo.FileName} ist abgeschnitten.");
            }

            return await DevelopService.RenderAsync(photo, settings);
        };
        page.Panel.SliderOf("Belichtung").Value = 0.4;
        Press(page, Key.Right);
        await page.Showing;
        Assert.NotEqual(first.Id, page.Photo!.Id);
        Assert.False(page.Rendering.IsCompleted);

        // the next photo is developed all the same, and the error of the first one is not said over it
        gate.SetResult();
        await TestData.UntilAsync(() => page.Rendering.IsCompleted, "the develops done");
        Assert.Equal(page.Photo!.Id, page.DevelopedId);
        Assert.Null(page.Status);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Zoomed_out_before_the_full_size_of_a_change_arrives_the_stage_shows_the_change()
    {
        var folder = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        page.Stage.ZoomTo(page.Stage.Scale * 2.5);
        await TestData.UntilAsync(() => page.ShowsFullSize, "the full size");
        var sharp = page.Stage.Source;

        // zoomed in, a change keeps the sharp picture; fitted at once, the change shows – and stays when the full size of it arrives
        page.Panel.SliderOf("Belichtung").Value = 0.6;
        await page.Rendering;
        Assert.Same(sharp, page.Stage.Source);
        page.Stage.Fit();
        Assert.NotSame(sharp, page.Stage.Source);
        Assert.False(page.IsLoadingFullSize);
        await WaitAsync(500);
        await page.FullRendering;
        Assert.NotSame(sharp, page.Stage.Source);

        // zoomed in again, the full size of another change cannot be developed (the original is broken meanwhile): its preview shows, nothing is tried again
        page.Stage.ZoomTo(page.Stage.Scale * 2.5);
        await TestData.UntilAsync(() => page.ShowsFullSize, "the full size of the change");
        sharp = page.Stage.Source;
        ThumbnailService.ClearMemory();
        page.Panel.SliderOf("Kontrast").Value = 30;
        await page.Rendering;
        Assert.Same(sharp, page.Stage.Source);
        await File.WriteAllBytesAsync(PathOf(folder, page.Photo!), [1, 2, 3, 4, 5, 6, 7, 8]);
        await TestData.UntilAsync(() => !page.IsLoadingFullSize && page.FullRendering.IsCompleted, "the full size given up");
        await TestData.SettleAsync();
        Assert.NotSame(sharp, page.Stage.Source);
        Assert.False(page.Stage.IsFitted);
        var failed = page.FullRendering;
        await WaitAsync(800);
        Assert.Same(failed, page.FullRendering);
        Assert.False(page.IsLoadingFullSize);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Back_from_a_form_opened_while_cropping_the_photo_shows_as_it_is_saved()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        page.StartCrop();
        page.Stage.Crop.Frame = new Rect(0.1, 0.1, 0.4, 0.8);
        page.EndCrop(apply: true);
        await page.Rendering;
        var cropped = page.Stage.PhotoSize.Width / page.Stage.PhotoSize.Height;

        // cropping again and tilting, then "+" for a new album over it, and back: the crop is dropped, the photo shows cropped as saved
        page.StartCrop();
        page.CropAngle.Value = 3;
        await page.Rendering;
        Assert.NotEqual(cropped, page.Stage.PhotoSize.Width / page.Stage.PhotoSize.Height, 2);
        window.ShowAlbumForm(null);
        await TestData.SettleAsync();
        window.GoBack();
        await TestData.SettleAsync();
        await page.Rendering;
        Assert.Same(page, window.CurrentPage);
        Assert.False(page.IsCropping);
        Assert.Equal(cropped, page.Stage.PhotoSize.Width / page.Stage.PhotoSize.Height, 3);
        Assert.False(page.Stage.Crop.IsVisible);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_library_opened_from_the_tray_or_from_its_form_takes_the_photo_view_with_it()
    {
        var other = Path.Combine(_data.Folder, "Zweite");
        SamplePhotos.Write(other, 480);
        var second = LibraryService.Save(new LibraryInput { Name = "Zweite", Kind = LibraryKind.Folder, FolderPath = other });
        await LibraryService.OpenAsync(second.Id);
        await LibraryService.ScanAsync();
        await _data.OpenSamplesAsync();
        var first = LibraryService.Current!;
        var window = await TestData.WindowAsync();
        await OpenPhotoAsync(window, "IMG_2047.JPG");

        // the tray opens through the window: the grid of the other library takes the place of the photo view
        await window.OpenLibraryAsync(second.Id);
        await TestData.SettleAsync();
        Assert.IsType<PhotosPage>(window.CurrentPage);

        // a library opened without the window: the photo view of the library before never steps into the photos of the other one
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        var shown = page.Photo!.Id;
        await LibraryService.OpenAsync(first.Id);
        Press(page, Key.Right);
        page.Filmstrip.SelectedIndex = page.Filmstrip.SelectedIndex + 1;
        await TestData.SettleAsync();
        Assert.Equal(shown, page.Photo!.Id);

        // a new library from the form opened over the photo view: back leads to the grid, not to the photo view of the library before
        await window.OpenLibraryAsync(first.Id);
        await OpenPhotoAsync(window, "IMG_2047.JPG");
        window.ShowLibraryForm(null);
        await TestData.SettleAsync();
        var third = Path.Combine(_data.Folder, "Dritte");
        Directory.CreateDirectory(third);
        window.LibraryForm.NameBox.Text = "Dritte";
        window.LibraryForm.Tabs.SelectedIndex = 1;
        window.LibraryForm.FolderBox.Text = third;
        window.LibraryForm.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        // the end of the save, not its start: the library is "current" before it finished opening, the grid comes back only after it
        await TestData.UntilAsync(() => LibraryService.Current?.Name == "Dritte" && window.CurrentPage is PhotosPage, "the new library is open and back leads to the grid");
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_crop_started_before_the_size_of_the_photo_is_known_measures_its_ratio_in_the_true_shape()
    {
        var folder = await _data.OpenSamplesAsync();
        var square = Path.Combine(folder, "2024", "2024.07.14 Sommer am See", "Quadrat.webp");
        using (var bitmap = new SkiaSharp.SKBitmap(300, 300))
        {
            bitmap.Erase(new SkiaSharp.SKColor(90, 140, 200));
            using var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Webp, 90);
            File.WriteAllBytes(square, data.ToArray());
        }

        await LibraryService.ScanAsync();
        var window = await TestData.WindowAsync();
        var grid = window.PhotosPage.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count == 17, "the square photo in the grid (16 samples: the rejected one is no memory)");
        var photo = grid.Photos.Single(each => each.FileName == "Quadrat.webp");
        Assert.Equal(0, photo.Width);

        // R and 1 : 1 at once, while it still says "Lädt …" (the index does not know the size): the frame is square in pixels of the photo
        window.ShowDevelop(photo.Id, grid.Photos);
        var page = window.DevelopPage;
        Assert.Equal(photo.Id, page.Photo?.Id);
        page.StartCrop();
        page.CropRatio.SelectedIndex = 2;
        await page.Showing;
        await page.Rendering;
        Assert.Equal(1, page.Stage.Crop.PhotoAspect, 3);
        var frame = page.Stage.Crop.Frame;
        Assert.Equal(1, frame.Width / frame.Height, 3);
        page.EndCrop(apply: true);
        await page.Rendering;
        Assert.Equal(1, page.Stage.PhotoSize.Width / page.Stage.PhotoSize.Height, 2);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Holding_v_while_the_crop_starts_lays_the_frame_on_the_whole_photo()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        page.StartCrop();
        var whole = page.Stage.Crop.PhotoAspect;
        page.Stage.Crop.Frame = new Rect(0.2, 0.2, 0.6, 0.3);
        page.EndCrop(apply: true);
        await page.Rendering;

        page.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.V, Source = page });
        await page.Rendering;
        page.StartCrop();
        await page.Rendering;
        Assert.Equal(whole, page.Stage.PhotoSize.Width / page.Stage.PhotoSize.Height, 2);
        Assert.Equal(whole, page.Stage.Crop.PhotoAspect, 2);
        Assert.True(page.Stage.Crop.IsVisible);

        // V does nothing while cropping, also when it is let go
        page.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.V, Source = page });
        Press(page, Key.V);
        await page.Rendering;
        Assert.Equal(whole, page.Stage.PhotoSize.Width / page.Stage.PhotoSize.Height, 2);
        page.EndCrop(apply: false);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_before_picture_never_stands_beside_another_crop_turn_or_mirror()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        page.Panel.SliderOf("Belichtung").Value = 0.5;
        page.CompareToggle.IsChecked = true;
        await TestData.UntilAsync(() => page.Stage.ShowsBefore && page.Rendering.IsCompleted, "the photo before its development");
        var unmirrored = page.Stage.BeforeSource;

        // mirrored: the picture before it of the photo not mirrored goes at once, the one of the mirrored photo follows
        var asked = new TaskCompletionSource();
        var gate = new TaskCompletionSource();
        Pages.DevelopPage.DevelopForTests = async (photo, settings) =>
        {
            if (!settings.HasTone)
            {
                asked.TrySetResult();
                await gate.Task;
            }

            return await DevelopService.RenderAsync(photo, settings);
        };
        page.MirrorToggle.IsChecked = true;
        await TestData.UntilAsync(() => asked.Task.IsCompleted, "the photo before its development asked for");
        Assert.True(page.Settings.FlipHorizontal);
        Assert.False(page.Stage.ShowsBefore);
        Assert.NotSame(unmirrored, page.Stage.BeforeSource);
        gate.SetResult();
        await TestData.UntilAsync(() => page.Rendering.IsCompleted && page.Stage.ShowsBefore, "the mirrored photo before its development");
        Assert.NotSame(unmirrored, page.Stage.BeforeSource);

        // the toggles say what they do: mirroring and comparing have icons of their own (none is the one of copying or of another button)
        var icons = page.GetVisualDescendants().OfType<MatDesktop.MatIcon>().Select(icon => icon.Icon).ToList();
        var mirror = Assert.IsType<MatDesktop.MatIcon>(page.MirrorToggle.Content).Icon;
        var compare = Assert.IsType<MatDesktop.MatIcon>(page.CompareToggle.Content).Icon;
        Assert.NotEqual("orientation", mirror);
        Assert.Single(icons, icon => icon == mirror);
        Assert.Single(icons, icon => icon == compare);
        page.CompareToggle.IsChecked = false;
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_stage_keeps_the_zoom_within_the_rounding_of_a_preview_and_never_stretches_the_before_picture()
    {
        var stage = new PhotoStage();
        var window = new Window { Width = 900, Height = 700, Content = stage };
        window.Show();
        await TestData.SettleAsync();

        // a strong crop of a 6000 × 4000 photo (301.2 × 200.32 px): the preview rounds it to 129 × 85, the full size to 301 × 200 – the same photo, the zoom stays
        var size = new Size(301.2, 200.32);
        stage.Show(Picture(129, 85), size, fit: true);
        Assert.Equal(size, stage.PhotoSize);
        stage.ZoomTo(stage.Scale * 1.5);
        var zoom = stage.Scale;
        stage.Show(Picture(301, 200), size);
        Assert.False(stage.IsFitted);
        Assert.Equal(zoom, stage.Scale);

        // a picture of another shape than the index said keeps its own shape
        stage.Show(Picture(300, 300), new Size(3000, 2000), fit: true);
        Assert.Equal(1, stage.PhotoSize.Width / stage.PhotoSize.Height, 3);

        // the picture before the development shows only in the shape of the photo on the stage
        stage.Show(Picture(300, 200), new Size(3000, 2000), fit: true);
        stage.IsComparing = true;
        stage.ShowBefore(Picture(300, 200));
        Assert.True(stage.ShowsBefore);
        stage.Show(Picture(200, 200), new Size(2000, 2000));
        Assert.False(stage.ShowsBefore);
        stage.ShowBefore(Picture(200, 200));
        Assert.True(stage.ShowsBefore);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_change_of_the_display_scaling_brings_the_zoom_back_within_its_limit()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        var stage = page.Stage;
        var fit = stage.Scale;
        Assert.True(fit * 2 < 4, "the photo is fitted smaller than its largest zoom");
        stage.ZoomTo(1000);
        Assert.Equal(4, stage.Scale, 3);

        // to a screen of 150 %: at most four pixels of the screen per pixel (or twice fitted) – and + never makes the photo smaller
        SetScaling(window, 1.5);
        await TestData.SettleAsync();
        var largest = Math.Max(4 / 1.5, fit * 2);
        Assert.True(stage.Scale <= largest + 0.001, $"{stage.Scale} > {largest}");
        var before = stage.Scale;
        stage.ZoomBy(1.25);
        Assert.True(stage.Scale >= before - 0.001);
        SetScaling(window, 1);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_upright_ratio_on_a_panorama_keeps_its_ratio_and_stays_inside_the_photo()
    {
        // a panorama of 24 000 × 2 000 px and 16 : 9 standing upright: narrower than the smallest frame dragged by hand
        var crop = new CropOverlay { PhotoAspect = 12, Width = 960, Height = 80 };
        var window = new Window { Width = 1100, Height = 300, Content = new Panel { Children = { crop } } };
        window.Show();
        await TestData.SettleAsync();
        void Inside(Rect frame) => Assert.True(frame.Left >= -1e-9 && frame.Top >= -1e-9 && frame.Right <= 1 + 1e-9 && frame.Bottom <= 1 + 1e-9, $"{frame} leaves the photo");

        crop.CentreRatio(9.0 / 16);
        Assert.Equal(9.0 / 16, crop.Frame.Width / crop.Frame.Height * crop.PhotoAspect, 3);
        Inside(crop.Frame);

        // its right edge dragged outwards: the ratio stays, and so does the frame inside the photo
        var frame = crop.Frame;
        var from = crop.TranslatePoint(new Point(frame.Right * crop.Bounds.Width + 2, crop.Bounds.Height / 2), window)!.Value;
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from + new Point(50, 0), RawInputModifiers.LeftMouseButton);
        window.MouseUp(from + new Point(50, 0), MouseButton.Left);
        Assert.Equal(9.0 / 16, crop.Frame.Width / crop.Frame.Height * crop.PhotoAspect, 3);
        Inside(crop.Frame);
        window.Close();
    }

    [AvaloniaFact]
    public async Task In_the_grid_ctrl_and_the_arrows_turn_the_chosen_photos_as_in_the_photo_view()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        window.ShowPhotos(PhotoScope.All);
        var grid = window.PhotosPage.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count == 16, "16 photos in the grid (the rejected one is no memory)");
        var photo = grid.Photos.First(each => each.FileName == "DSC_0822.JPG");
        grid.Select(photo.Id);
        await TestData.SettleAsync();

        Press(grid, Key.Right, Ui.CommandKey.Modifier);
        await TestData.UntilAsync(() => DevelopService.Get(photo.Id).Rotation == 1, "turned right");
        Assert.Equal(photo.Id, grid.Current!.Id);
        Press(grid, Key.Left, Ui.CommandKey.Modifier);
        await TestData.UntilAsync(() => DevelopService.Get(photo.Id).Rotation == 0, "turned back");
        Assert.Equal(photo.Id, grid.Current!.Id);

        // AltGr (Ctrl+Alt) never turns; the arrows alone move; the menu names the keys that turn
        Press(grid, Key.OemOpenBrackets, KeyModifiers.Control | KeyModifiers.Alt);
        await TestData.SettleAsync();
        Assert.Equal(0, DevelopService.Get(photo.Id).Rotation);
        var isLast = grid.Photos[^1].Id == photo.Id;
        Press(grid, isLast ? Key.Left : Key.Right);
        Assert.NotEqual(photo.Id, grid.Current!.Id);
        Assert.Equal(0, DevelopService.Get(photo.Id).Rotation);
        var menu = grid.ContextMenu!.Items.OfType<MenuItem>().ToList();
        Assert.Equal(Key.Left, menu.Single(item => item.Header as string == "Nach links drehen").InputGesture!.Key);
        Assert.Equal(Key.Right, menu.Single(item => item.Header as string == "Nach rechts drehen").InputGesture!.Key);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Saves_of_the_photo_view_run_one_after_the_other_and_the_file_ends_as_the_view_shows_it()
    {
        var folder = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        var path = PathOf(folder, page.Photo!);
        page.Tabs.SelectedItem = page.LooksTab;
        await TestData.UntilAsync(() => page.Looks.GetVisualDescendants().OfType<Button>().Any(button => AutomationProperties.GetName(button) is { } name && name.StartsWith("Look ", StringComparison.Ordinal)), "the looks drawn on the photo");
        Button Tile(string name) => page.Looks.GetVisualDescendants().OfType<Button>().First(button => AutomationProperties.GetName(button) == $"Look {name}");

        // a NAS: the first look is still being written when the second one is clicked – the second save starts from what the first one wrote
        var (writes, held) = HoldWrites();
        Tile("Klassisch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(page.Settings.Grayscale);
        Tile("Warmer Abend").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(page.Settings.Grayscale);
        writes.SetResult();
        await held;
        await page.FlushAsync();
        Assert.Equal(page.Settings, DevelopService.Validate(XmpSidecar.Read(path)!.Develop));
        Assert.Equal(Saved, page.SaveState);

        // turned, and the turn undone while it is being written: the undo is written after it
        (writes, held) = HoldWrites();
        Press(page, Key.Right, Ui.CommandKey.Modifier);
        Press(page, Key.Z, Ui.CommandKey.Modifier);
        var flush = page.FlushAsync();
        writes.SetResult();
        await held;
        await flush;
        await TestData.UntilAsync(() => page.SaveState == Saved, "the undo written");
        Assert.Equal(page.Settings, DevelopService.Validate(XmpSidecar.Read(path)!.Develop));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_undo_while_a_turn_is_written_reaches_the_file_before_the_next_photo_and_that_one_keeps_its_own_saves()
    {
        var folder = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        var first = page.Photo!;
        var firstDevelop = page.Settings;

        // turned right, undone while the turn is still being written, and on to the next photo at once
        var (writes, held) = HoldWrites();
        Press(page, Key.Right, Ui.CommandKey.Modifier);
        Press(page, Key.Z, Ui.CommandKey.Modifier);
        Press(page, Key.Right);
        writes.SetResult();
        await held;
        await page.Showing;
        var next = page.Photo!;
        Assert.NotEqual(first.Id, next.Id);
        await TestData.UntilAsync(() => page.SaveState == Saved, "the next photo saved as it is");
        Assert.Equal(firstDevelop, DevelopService.Validate(XmpSidecar.Read(PathOf(folder, first))!.Develop));

        // the next photo saves from what it has itself, not from the photo before (turned as that one was)
        Press(page, Key.Right, Ui.CommandKey.Modifier);
        await page.FlushAsync();
        Assert.Equal(1, page.Settings.Rotation);
        Assert.Equal(page.Settings, DevelopService.Validate(XmpSidecar.Read(PathOf(folder, next))!.Develop));
        Assert.Equal(firstDevelop, DevelopService.Validate(XmpSidecar.Read(PathOf(folder, first))!.Develop));
        Assert.Equal(Saved, page.SaveState);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_full_size_that_fails_while_a_newer_one_is_asked_for_develops_the_newer_one()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        page.Stage.ZoomTo(page.Stage.Scale * 2.5);
        await TestData.UntilAsync(() => page.ShowsFullSize, "the full size");

        // the full size of a change runs long and then runs out of memory; a newer change is asked for meanwhile
        var asked = new TaskCompletionSource();
        var gate = new TaskCompletionSource();
        var calls = 0;
        Pages.DevelopPage.DevelopFullForTests = async (photo, settings, cancellationToken) =>
        {
            if (++calls == 1)
            {
                asked.TrySetResult();
                await gate.Task;
                throw new OutOfMemoryException();
            }

            return await DevelopService.RenderFullAsync(photo, settings, cancellationToken);
        };
        page.Panel.SliderOf("Belichtung").Value = 0.4;
        await TestData.UntilAsync(() => asked.Task.IsCompleted, "the full size of the change asked for");
        page.Panel.SliderOf("Kontrast").Value = 25;
        await page.Rendering;
        await WaitAsync(500);
        Assert.True(page.IsLoadingFullSize);

        // the failure drops only the older settings: the full size of the newest ones follows
        gate.SetResult();
        await TestData.UntilAsync(() => page.ShowsFullSize, "the full size of the newest change");
        Assert.Equal(25, page.Settings.Contrast);
        Assert.False(page.IsLoadingFullSize);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_saved_narrow_strip_of_a_panorama_is_taken_again_as_it_was()
    {
        var folder = await _data.OpenSamplesAsync();
        var panorama = Path.Combine(folder, "2024", "2024.07.14 Sommer am See", "Panorama.webp");
        using (var bitmap = new SkiaSharp.SKBitmap(2400, 200))
        {
            bitmap.Erase(new SkiaSharp.SKColor(60, 130, 190));
            using var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Webp, 90);
            File.WriteAllBytes(panorama, data.ToArray());
        }

        await LibraryService.ScanAsync();
        var window = await TestData.WindowAsync();
        var grid = window.PhotosPage.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count == 17, "the panorama in the grid (16 samples: the rejected one is no memory)");
        var photo = grid.Photos.Single(each => each.FileName == "Panorama.webp");
        window.ShowDevelop(photo.Id, grid.Photos);
        var page = window.DevelopPage;
        await page.Showing;
        await page.Rendering;

        // 16 : 9 standing upright: a strip narrower than the smallest frame dragged by hand
        page.StartCrop();
        page.CropRatio.SelectedIndex = 5;
        page.SwapRatio.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        page.EndCrop(apply: true);
        await page.FlushAsync();
        var strip = page.Settings;
        Assert.InRange(strip.CropRight - strip.CropLeft, 0.01, 0.05);

        // the crop opened again and taken without a change keeps the strip, and nothing is written
        var sidecar = TextOf(PathOf(folder, photo));
        page.StartCrop();
        Assert.Equal(strip.CropRight - strip.CropLeft, page.Stage.Crop.Frame.Width, 5);
        page.EndCrop(apply: true);
        Assert.Equal(strip, page.Settings);
        await page.FlushAsync();
        Assert.Equal(sidecar, TextOf(PathOf(folder, photo)));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Choosing_the_library_that_is_open_keeps_the_photo_view_as_it_is()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        var library = LibraryService.Current!;
        page.Panel.SliderOf("Belichtung").Value = 0.8;
        page.Stage.ZoomTo(page.Stage.Scale * 2);

        // the tray or the title bar on the library with the ✓: nothing changes – the zoom and the undo stay, and so does a crop under way
        Assert.False(await window.OpenLibraryAsync(library.Id));
        await TestData.SettleAsync();
        Assert.Same(page, window.CurrentPage);
        Assert.False(page.Stage.IsFitted);
        Assert.True(page.UndoButton.IsEnabled);
        Assert.Equal(0.8, page.Settings.Exposure);
        page.StartCrop();
        Assert.False(await window.OpenLibraryAsync(library.Id));
        await TestData.SettleAsync();
        Assert.Same(page, window.CurrentPage);
        Assert.True(page.IsCropping);
        page.EndCrop(apply: false);
        Assert.Same(library, LibraryService.Current);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_paste_right_after_a_copy_takes_the_development_copied_last()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        window.ShowPhotos(PhotoScope.All);
        var photos = window.PhotosPage;
        var grid = photos.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count == 16, "16 photos in the grid (the rejected one is no memory)");
        PhotoRecord Photo(string fileName) => grid.Photos.First(each => each.FileName == fileName);
        var (warm, lake, grey) = (Photo("IMG_2060.JPG"), Photo("IMG_2047.JPG"), Photo("DSC_0830.JPG"));
        grid.Select(warm.Id);
        photos.CopyDevelop();
        await TestData.UntilAsync(() => photos.HasCopiedDevelop, "the warm development copied");

        // the file of the lake is read slowly (a share): a paste asked for meanwhile waits for it and takes the lake's development, not the warm one
        var reads = new Dictionary<long, TaskCompletionSource>();
        Pages.PhotosPage.ReadDevelopForTests = async id =>
        {
            if (reads.TryGetValue(id, out var gate))
            {
                await gate.Task;
            }

            return await DevelopService.GetAsync(id);
        };
        reads[lake.Id] = new TaskCompletionSource();
        grid.Select(lake.Id);
        photos.CopyDevelop();
        var target = Photo("IMG_2041.JPG");
        grid.Select(target.Id);
        var paste = photos.PasteDevelopAsync();
        Assert.False(paste.IsCompleted);
        Assert.Contains("wird noch gelesen", photos.Message);
        reads[lake.Id].SetResult();
        await paste;
        Assert.Equal(DevelopService.Get(lake.Id).ToneOnly(), DevelopService.Get(target.Id).ToneOnly());

        // two copies finishing the other way round: the one asked for last counts
        reads[lake.Id] = new TaskCompletionSource();
        grid.Select(lake.Id);
        photos.CopyDevelop();
        grid.Select(grey.Id);
        photos.CopyDevelop();
        await TestData.SettleAsync();
        reads[lake.Id].SetResult();
        await TestData.SettleAsync();
        var other = Photo("IMG_2052.JPG");
        grid.Select(other.Id);
        await photos.PasteDevelopAsync();
        Assert.Equal(DevelopService.Get(grey.Id).ToneOnly(), DevelopService.Get(other.Id).ToneOnly());
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_paste_after_a_copy_that_could_not_read_the_development_pastes_nothing_and_says_so()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        window.ShowPhotos(PhotoScope.All);
        var photos = window.PhotosPage;
        var grid = photos.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count == 16, "16 photos in the grid (the rejected one is no memory)");
        PhotoRecord Photo(string fileName) => grid.Photos.First(each => each.FileName == fileName);
        var (warm, held, target) = (Photo("IMG_2060.JPG"), Photo("IMG_2047.JPG"), Photo("IMG_2041.JPG"));
        var before = DevelopService.Get(target.Id);
        Assert.NotEqual(DevelopService.Get(warm.Id).ToneOnly(), before.ToneOnly());
        grid.Select(warm.Id);
        photos.CopyDevelop();
        await TestData.UntilAsync(() => photos.HasCopiedDevelop, "the warm development copied");

        // another program holds the sidecar of the next photo: its copy fails and leaves nothing copied – a paste afterwards says so, not the warm development
        var gate = new TaskCompletionSource();
        Pages.PhotosPage.ReadDevelopForTests = async id =>
        {
            if (id == held.Id)
            {
                await gate.Task;
                throw new IOException("Eine andere Anwendung verwendet die Datei.");
            }

            return await DevelopService.GetAsync(id);
        };
        grid.Select(held.Id);
        photos.CopyDevelop();
        gate.SetResult();
        await TestData.UntilAsync(() => !photos.HasCopiedDevelop, "nothing copied after the failed copy");
        grid.Select(target.Id);
        await photos.PasteDevelopAsync();
        Assert.Contains("Nichts eingefügt", photos.Message);
        Assert.Equal(before, DevelopService.Get(target.Id));

        // a paste while that copy still reads, which then fails: nothing either, and it says so
        gate = new TaskCompletionSource();
        grid.Select(held.Id);
        photos.CopyDevelop();
        grid.Select(target.Id);
        var paste = photos.PasteDevelopAsync();
        Assert.Contains("wird noch gelesen", photos.Message);
        gate.SetResult();
        await paste;
        Assert.Contains("Nichts eingefügt", photos.Message);
        Assert.Equal(before, DevelopService.Get(target.Id));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_copy_in_matphoto_of_a_development_it_cannot_read_copies_nothing_and_the_paste_says_so()
    {
        var server = await OpenMatPhotoAsync();
        server.Stale("1", Lightroom, OlderReading);
        server.Stale("2", Lightroom, OlderReading);
        await LibraryService.ScanAsync();
        var window = await TestData.WindowAsync();
        window.ShowPhotos(PhotoScope.All);
        var photos = window.PhotosPage;
        var grid = photos.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count == 3, "3 photos in the grid");
        var (source, target) = (grid.Photos.First(each => each.RemoteId == "1"), grid.Photos.First(each => each.RemoteId == "2"));

        // the index of photo 2 knows Lightroom's values (a star read its sidecar); MatPhoto cannot read photo 1's sidecar now
        await CatalogService.SetRatingAsync([target.Id], 3);
        server.CannotRead("1");
        grid.Select(source.Id);
        photos.CopyDevelop();
        await TestData.UntilAsync(() => photos.Message?.Contains("kann MatPhoto gerade nicht lesen", StringComparison.Ordinal) == true, "the copy refused");
        Assert.False(photos.HasCopiedDevelop);

        grid.Select(target.Id);
        await photos.PasteDevelopAsync();
        Assert.Contains("Nichts eingefügt", photos.Message);
        Assert.Equal((30.0, 210.0), (server.Sidecar("2").Texture, server.Sidecar("2").ShadowHue));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_photo_view_opens_a_development_matphoto_cannot_read_says_so_and_makes_no_preset_of_it_until_matphoto_reads_it()
    {
        var server = await OpenMatPhotoAsync();
        server.Stale("1", Lightroom, OlderReading);
        server.CannotRead("1");
        await LibraryService.ScanAsync();
        var window = await TestData.WindowAsync();
        window.ShowPhotos(PhotoScope.All);
        var grid = window.PhotosPage.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count == 3, "3 photos in the grid");
        var photo = grid.Photos.First(each => each.RemoteId == "1");
        window.ShowDevelop(photo.Id, grid.Photos);
        var page = window.DevelopPage;
        await page.Showing;
        await page.Rendering;
        await TestData.SettleAsync();

        // the photo shows what MatPhoto has; the view says it may be incomplete and makes no preset of it
        Assert.Equal(photo.Id, page.Photo?.Id);
        Assert.Equal(OlderReading, page.Settings);
        Assert.Contains("unvollständig", page.Feedback);
        Assert.False(page.SavePresetButton.IsEnabled);

        // MatPhoto reads it again: the view takes the whole development (nothing was changed yet) and the preset works again
        server.CannotRead("1", cannot: false);
        await LibraryService.ScanAsync();
        await TestData.UntilAsync(() => page.SavePresetButton.IsEnabled, "the preset possible again");
        Assert.Equal(Lightroom, page.Settings);
        Assert.Null(page.Feedback);

        // another photo opened from the index while MatPhoto cannot be reached: the same
        server.IsDown = true;
        await Assert.ThrowsAsync<BusinessException>(() => LibraryService.ScanAsync());
        var other = grid.Photos.First(each => each.RemoteId == "3");
        window.ShowDevelop(other.Id, grid.Photos);
        await TestData.UntilAsync(() => page.Photo?.Id == other.Id, "the other photo in the view");
        await page.Showing;
        Assert.Contains("nicht erreichbar", page.Feedback);
        Assert.False(page.SavePresetButton.IsEnabled);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task In_MatPhoto_oeffnen_opens_the_library_of_the_list_and_the_form_and_the_photo_of_the_photo_view_in_matphoto()
    {
        // a photo of a folder library: nothing to open in MatPhoto
        await _data.OpenSamplesAsync();
        var folderLibrary = LibraryService.Current!;
        var window = await TestData.WindowAsync();
        window.ShowPhotos(PhotoScope.All);
        var view = await OpenPhotoAsync(window, "IMG_2047.JPG");
        Assert.False(view.IsOpenInMatPhotoShown);

        // the list: only a library of MatPhoto has a page there – its albums
        await OpenMatPhotoAsync();
        window.ShowLibraries();
        var list = window.LibrariesPage;
        list.Refresh();
        await TestData.SettleAsync();
        LibrarySummary Row(string name) => list.Table.List.Items.OfType<LibrarySummary>().Single(row => row.Library.Name == name);
        list.Table.SelectedItem = Row(folderLibrary.Name);
        Assert.False(list.OpenInMatPhotoButton.IsEnabled);
        list.Table.SelectedItem = Row("Familie");
        Assert.True(list.OpenInMatPhotoButton.IsEnabled);
        list.OpenInMatPhotoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("https://photo.example.com/Albums?storage=7", _data.Opened.Last());

        // the form of the library: beside "Im Browser anmelden"
        window.ShowLibraryForm(LibraryService.Current!.Id);
        var form = window.LibraryForm;
        Assert.True(form.OpenInMatPhotoButton.IsVisible);
        form.OpenInMatPhotoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("https://photo.example.com/Albums?storage=7", _data.Opened.Last());

        // a new one: once an address is typed (before the sign-in: the albums of the server)
        window.ShowLibraryForm(null);
        Assert.False(form.OpenInMatPhotoButton.IsVisible);
        form.KindCards.SelectedKey = "matphoto";
        Assert.False(form.OpenInMatPhotoButton.IsVisible);
        form.ServerUrlBox.Text = "https://other.example.com/";
        Assert.True(form.OpenInMatPhotoButton.IsVisible);
        form.OpenInMatPhotoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("https://other.example.com/Albums", _data.Opened.Last());
        form.ServerUrlBox.Text = "other.example.com";
        Assert.False(form.OpenInMatPhotoButton.IsVisible);

        // the photo view of a photo of MatPhoto: the photo in MatPhoto's viewer
        window.ShowPhotos(PhotoScope.All);
        var grid = window.PhotosPage.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count == 3, "3 photos in the grid");
        var photo = grid.Photos.First(each => each.RemoteId == "1");
        window.ShowDevelop(photo.Id, grid.Photos);
        var page = window.DevelopPage;
        await page.Showing;
        await TestData.UntilAsync(() => page.Photo?.Id == photo.Id && page.IsOpenInMatPhotoShown, "the photo of MatPhoto in the view");
        page.OpenInMatPhotoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("https://photo.example.com/Photos#m1", _data.Opened.Last());
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Turning_shows_arrows_of_its_own_and_never_the_arrow_of_resetting()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var page = await OpenPhotoAsync(window, "IMG_2047.JPG");
        const string Reset = "restore";
        static bool IsMirrored(Visual icon) => icon.RenderTransform is Avalonia.Media.ScaleTransform { ScaleX: -1 };

        // the bar above: the arrows round to the right, mirrored to the left; Zurücksetzen keeps its own arrow
        var turnLeft = page.GetLogicalDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button)?.StartsWith("Nach links drehen", StringComparison.Ordinal) == true);
        var left = Assert.IsType<MatDesktop.MatIcon>(turnLeft.Content);
        var right = Assert.IsType<MatDesktop.MatIcon>(page.RotateRightButton.Content);
        Assert.NotEqual(Reset, right.Icon);
        Assert.Equal((right.Icon, true, false), (left.Icon, IsMirrored(left), IsMirrored(right)));
        var footer = page.GetLogicalDescendants().OfType<Button>().First(button => button.Content is IconLabel { Text: "Zurücksetzen" });
        Assert.Equal(Reset, ((IconLabel)footer.Content!).Icon);

        // the group Geometrie: the same arrows beside its own reset
        IconLabel Turn(string text) => (IconLabel)page.Panel.GetLogicalDescendants().OfType<Button>().First(button => button.Content is IconLabel label && label.Text == text).Content!;
        Assert.Equal((right.Icon, true), (Turn("Links").Icon, Turn("Links").IsIconMirrored));
        Assert.Equal((right.Icon, false), (Turn("Rechts").Icon, Turn("Rechts").IsIconMirrored));
        var groupReset = page.Panel.GetLogicalDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Geometrie zurücksetzen");
        Assert.Equal(Reset, Assert.IsType<MatDesktop.MatIcon>(groupReset.Content).Icon);

        // the menu of the grid: the same arrows, and "Entwicklung zurücksetzen" its own
        var menu = window.PhotosPage.Grid.ContextMenu!.Items.OfType<MenuItem>().Where(item => item.Header is string)
            .ToDictionary(item => (string)item.Header!, item => Assert.IsType<MatDesktop.MatIcon>(item.Icon));
        Assert.Equal((right.Icon, true), (menu["Nach links drehen"].Icon, IsMirrored(menu["Nach links drehen"])));
        Assert.Equal((right.Icon, false), (menu["Nach rechts drehen"].Icon, IsMirrored(menu["Nach rechts drehen"])));
        Assert.Equal(Reset, menu["Entwicklung zurücksetzen"].Icon);
        window.IsExiting = true;
        window.Close();
    }

    /// <summary>Holds the writes of the open library (a slow NAS): every change waits until <c>Release</c> is set; <c>Held</c> ends after that.</summary>
    [AvaloniaFact]
    public async Task The_import_review_shows_thumbnails_and_places_and_puts_albums_where_the_person_chose()
    {
        if (!Core.Imaging.MagickSupport.IsAvailable)
        {
            // without ImageMagick the samples have no EXIF: no dates, no places to suggest albums by (the core's [MagickFact] tests skip alike)
            return;
        }

        var library = Path.Combine(_data.Folder, "Neu");
        Directory.CreateDirectory(library);
        var created = LibraryService.Save(new LibraryInput { Name = "Neu", Kind = LibraryKind.Folder, FolderPath = library });
        await LibraryService.OpenAsync(created.Id);
        await LibraryService.ScanAsync();
        var trips = await AlbumService.CreateAsync(null, "Reisen");

        // a card as a camera writes it: every sample photo in DCIM/100CANON
        var samples = Path.Combine(_data.Folder, "Fotos");
        SamplePhotos.Write(samples, 480);
        var card = Path.Combine(_data.Folder, "Karte");
        Directory.CreateDirectory(Path.Combine(card, "DCIM", "100CANON"));
        foreach (var file in Directory.EnumerateFiles(samples, "*.*", SearchOption.AllDirectories).Where(file => MediaFormats.IsMedia(Path.GetFileName(file))))
        {
            File.Copy(file, Path.Combine(card, "DCIM", "100CANON", Path.GetFileName(file)));
        }

        var window = await TestData.WindowAsync();
        window.ShowImport();
        var page = window.ImportPage;
        await page.AnalyzeAsync(card);
        await page.PicturesLoaded;
        await TestData.SettleAsync();

        // an album per day of the samples, each with its thumbnails – the first ones loaded –, its places and its fields
        Assert.Equal(5, page.Cards.Count);
        var firstStrip = page.Cards[0].Strip;
        Assert.All(firstStrip.Children.Take(4).Select(tile => tile.GetVisualDescendants().OfType<Image>().Single()), image => Assert.NotNull(image.Source));
        Assert.Equal(("Hamburg", "Hamburg"), (page.Cards[0].Title.Text, page.Cards[0].Heading.Text));
        Assert.True(Shows(page, "Hamburg"));
        Assert.True(Shows(page, "Kein Ort"));

        // the new albums into "Reisen"; Christmas into "Reisen" itself (its name follows); the wedding not
        page.IntoBox.SelectedItem = page.IntoBox.Items.OfType<AlbumPlace>().Single(place => place.Path == trips);
        page.Cards[1].Album.SelectedItem = trips;
        await TestData.SettleAsync();
        Assert.Equal(("Reisen", false, "Reisen"), (page.Cards[1].Title.Text, page.Cards[1].Title.IsEnabled, page.Cards[1].Heading.Text));
        page.Cards[3].Action.SelectedIndex = (int)ImportFate.Skip;
        await TestData.SettleAsync();
        Assert.Equal(trips, page.Groups[1].ExistingAlbumPath);
        Assert.Equal(0, page.Groups[3].ImportCount);

        page.ImportButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => CatalogService.Count(PhotoScope.All) == 14, "14 photos imported");
        await TestData.SettleAsync();
        Assert.True(File.Exists(Path.Combine(library, "Reisen", "DSC_0815.JPG")));
        Assert.Equal(4, Directory.GetDirectories(Path.Combine(library, "Reisen")).Length + 1); // three new albums in "Reisen", Christmas in it
        Assert.False(Directory.Exists(Path.Combine(library, "2025")));

        // the history of this computer; the same card again leaves out what the library has, with the reason
        page.ShowSources();
        await TestData.SettleAsync();
        Assert.True(Shows(page, "Zuletzt importiert"));
        await page.AnalyzeAsync(card);
        await TestData.SettleAsync();
        Assert.Equal(14, page.Plan!.Duplicates.Count);
        Assert.Single(page.Cards);
        Assert.Contains(page.GetVisualDescendants().OfType<Expander>(), expander => AutomationProperties.GetName(expander) == "14 schon vorhanden");
        window.IsExiting = true;
        window.Close();
    }

    private static (TaskCompletionSource Release, Task Held) HoldWrites()
    {
        var release = new TaskCompletionSource();
        var held = LibraryService.Session!.ChangeOneByOneAsync(async () =>
        {
            await release.Task;
            return true;
        }, CancellationToken.None);
        return (release, held);
    }

    /// <summary>A picture of that many pixels (its content does not matter).</summary>
    private static WriteableBitmap Picture(int width, int height) =>
        new(new PixelSize(width, height), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);

    /// <summary>The window moves to a screen of another display scaling (the headless window has no such screen: its scaling is set as the platform would).</summary>
    private static void SetScaling(Window window, double scaling)
    {
        var platform = window.PlatformImpl!;
        platform.GetType().GetField("<RenderScaling>k__BackingField", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(platform, scaling);
        ((Action<double>?)platform.GetType().GetProperty("ScalingChanged")!.GetValue(platform))?.Invoke(scaling);
    }

    /// <summary>Opens a photo of the grid in the photo view and waits until it is developed.</summary>
    /// <summary>The library "Familie" of a MatPhoto (<see cref="FakeMatPhoto"/>: three photos), open and read.</summary>
    private static async Task<FakeMatPhoto> OpenMatPhotoAsync()
    {
        var server = new FakeMatPhoto();
        Core.Sources.MatPhotoClient.HandlerFactory = () => server;
        var library = LibraryService.Save(new LibraryInput
        {
            Name = "Familie",
            Kind = LibraryKind.MatPhoto,
            ServerUrl = "https://photo.example.com",
            RemoteLibraryId = FakeMatPhoto.LibraryId,
            AccountName = "anna@example.com",
            Token = FakeMatPhoto.Token,
        });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        return server;
    }

    private static async Task<DevelopPage> OpenPhotoAsync(MainWindow window, string fileName)
    {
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

    private static string PathOf(string folder, PhotoRecord photo) => Path.Combine(folder, photo.Path.Replace('/', Path.DirectorySeparatorChar));

    private static string TextOf(string path) => File.Exists(path) ? File.ReadAllText(path) : "";

    /// <summary>Every sidecar of a library folder with its text.</summary>
    private static SortedDictionary<string, string> Sidecars(string folder) =>
        new(Directory.EnumerateFiles(folder, "*.xmp", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllText), StringComparer.Ordinal);

    /// <summary>Lets time pass (the save timer, a full-size develop) with the dispatcher running.</summary>
    private static async Task WaitAsync(int milliseconds)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < until)
        {
            await TestData.SettleAsync(1);
        }
    }

    /// <summary>Whether a page shows this text where a person sees it (a message bar, the note over the photo).</summary>
    private static bool Shows(Control page, string text) => page.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == text && block.IsEffectivelyVisible);

    private static void Press(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = target });

    /// <summary>
    /// A drag (an album of the menu, photos of the grid) comes over the item of the menu with this key and is dropped on it, as the system delivers it – once the
    /// item is laid out where the drop hits it (the menu is built again after a move: until then an item may have no size or stand where another one goes).
    /// </summary>
    private static async Task DropOnAsync(MainWindow window, string key, IDataTransfer data)
    {
        Point? Target() => window.Menu.ItemOf(key) is { Bounds: { Width: > 0, Height: > 0 } } item
                           && item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window) is { } center
                           && window.InputHitTest(center) is Visual hit && (hit == item || item.IsVisualAncestorOf(hit))
            ? center
            : null;
        // the menu scrolls to it as a person would (a long tree of albums does not fit the window)
        await TestData.UntilAsync(() =>
        {
            window.Menu.ItemOf(key)?.BringIntoView();
            return Target() is not null;
        }, $"{key} laid out in the menu where a drop hits it");
        var point = Target()!.Value;
        window.DragDrop(point, Avalonia.Input.Raw.RawDragEventType.DragEnter, data, DragDropEffects.Move, RawInputModifiers.None);
        window.DragDrop(point, Avalonia.Input.Raw.RawDragEventType.DragOver, data, DragDropEffects.Move, RawInputModifiers.None);
        window.DragDrop(point, Avalonia.Input.Raw.RawDragEventType.Drop, data, DragDropEffects.Move, RawInputModifiers.None);
    }

}

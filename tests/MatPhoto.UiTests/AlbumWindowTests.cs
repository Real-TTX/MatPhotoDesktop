using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Imaging;
using MatPhoto.Core.Models;
using MatPhoto.Dialogs;
using MatPhoto.Pages;

namespace MatPhoto.UiTests;

/// <summary>
/// Photos into albums in the window: all chosen photos dragged at once and said how many, "Rückgängig" after a move, "Verschieben nach …" with the albums that fit,
/// a new album of chosen photos, an album renamed, merged and put into the trash from its menu, the progress with "Abbrechen", what waits for sorting.
/// </summary>
public sealed class AlbumWindowTests : IDisposable
{
    private const string Summer = "2024/2024.07.14 Sommer am See";
    private const string Christmas = "2024/2024.12.24 Weihnachten";
    private const string Harz = "2025/2025.05.03 Wanderung im Harz";

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public async Task A_drag_takes_every_chosen_photo_and_a_click_chooses_only_one()
    {
        await _data.OpenSamplesAsync();
        var (window, photos) = await AlbumAsync(Summer, 4);
        photos.Grid.SelectAll();
        await TestData.UntilAsync(() => photos.Grid.TilesShown.Count == 4 && photos.Grid.TilesShown.All(tile => tile.Bounds.Width > 0), "the tiles");
        var tile = photos.Grid.TilesShown.First(tile => tile.Photo.FileName == "IMG_2047.JPG");
        var at = tile.TranslatePoint(new Point(40, 40), window)!.Value;

        window.MouseDown(at, MouseButton.Left);
        Assert.Equal(4, photos.Grid.SelectedIds.Count);
        window.MouseMove(at + new Point(30, 20), RawInputModifiers.LeftMouseButton);
        await TestData.UntilAsync(() => photos.LastDrag is not null, "the drag");
        Assert.Equal((4, "4 Fotos"), (photos.LastDrag!.Value.Ids.Count, photos.LastDrag.Value.Text));
        window.MouseUp(at + new Point(30, 20), MouseButton.Left);
        await TestData.SettleAsync();
        Assert.Equal(4, photos.Grid.SelectedIds.Count);

        // a click without a drag: only this one (another photo, the same one again would be a double click)
        // (by its photo: the grid may have built its tiles anew meanwhile)
        var other = photos.Grid.TilesShown.First(shown => shown.Photo.Id != tile.Photo.Id);
        at = other.TranslatePoint(new Point(40, 40), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Assert.Equal([other.Photo.Id], photos.Grid.SelectedIds);
        Close(window);
    }

    [AvaloniaFact]
    public async Task A_click_chooses_its_photo_even_when_the_grid_is_built_anew_under_it()
    {
        await _data.OpenSamplesAsync();
        var (window, photos) = await AlbumAsync(Summer, 4);
        photos.Grid.SelectAll();
        await TestData.UntilAsync(() => photos.Grid.TilesShown.Count == 4 && photos.Grid.TilesShown.All(tile => tile.Bounds.Width > 0), "the tiles");
        var tile = photos.Grid.TilesShown.First();
        var at = tile.TranslatePoint(new Point(40, 40), window)!.Value;

        window.MouseDown(at, MouseButton.Left);
        photos.Grid.SetPhotos(photos.Grid.Photos);
        window.MouseUp(at, MouseButton.Left);
        Assert.DoesNotContain(tile, photos.Grid.TilesShown);
        Assert.Equal([tile.Photo.Id], photos.Grid.SelectedIds);
        Close(window);
    }

    [AvaloniaFact]
    public async Task A_move_says_where_the_photos_are_and_Rueckgaengig_brings_them_back()
    {
        await _data.OpenSamplesAsync();
        var (window, photos) = await AlbumAsync(Summer, 4);
        var ids = photos.Grid.Photos.Select(photo => photo.Id).Take(2).ToList();

        await photos.MoveToAsync(ids, Harz);
        Assert.Equal("2 Fotos nach „2025.05.03 Wanderung im Harz“ verschoben.", photos.Message);
        Assert.Equal("Rückgängig", TextOf(photos.MessageLine.ActionButton));
        await TestData.UntilAsync(() => photos.Grid.Photos.Count == 2, "two left");

        Click(photos.MessageLine.ActionButton);
        await TestData.UntilAsync(() => photos.Message == "2 Fotos sind wieder in ihrem Album.", "back");
        Assert.All(ids, id => Assert.Equal(Summer, CatalogService.Find(id)!.AlbumPath));
        Assert.False(photos.MessageLine.ActionButton.IsVisible);

        // Strg+Z does the same; photos that lie there already are no move
        await photos.MoveToAsync(ids, Harz);
        await photos.MoveToAsync(ids, Harz);
        Assert.Equal("Die Fotos liegen schon in „2025.05.03 Wanderung im Harz“.", photos.Message);
        Press(photos.Grid, Key.Z, Ui.CommandKey.Modifier);
        await TestData.UntilAsync(() => ids.All(id => CatalogService.Find(id)!.AlbumPath == Summer), "back by the key");
        await TestData.UntilAsync(() => photos.Grid.Photos.Count == 4, "all four again");
        Close(window);
    }

    [AvaloniaFact]
    public async Task Verschieben_nach_offers_the_albums_that_fit_first_and_a_new_one_named_by_what_is_typed()
    {
        await _data.OpenSamplesAsync();
        var (window, photos) = await AlbumAsync(Summer, 4);
        await photos.MoveToAsync([photos.Grid.Photos[0].Id], Harz);
        await TestData.UntilAsync(() => photos.Grid.Photos.Count == 3, "three left");
        photos.Grid.SelectAll();

        var chooser = await ChooserAsync(ButtonOf(photos, "Verschieben nach …"));
        Assert.Equal(["Zuletzt verwendet", "Alle Alben"], chooser.Headings);
        Assert.Equal(Harz, chooser.Selected?.Key);
        Assert.DoesNotContain(chooser.Entries, entry => entry.Key == Summer);

        // a search takes the first match, never the new album above it – and the new album when nothing matches
        chooser.SearchBox.Text = "Weih";
        await TestData.SettleAsync();
        Assert.Equal(Christmas, chooser.Selected?.Key);
        Assert.Empty(chooser.Headings);
        chooser.SearchBox.Text = "Badetag";
        await TestData.SettleAsync();
        Assert.Equal(("Neues Album „Badetag“", "2024/2024.07.14 Badetag"), (chooser.Selected?.Title, chooser.Selected?.Detail));
        chooser.Answer(chooser.Selected!.Key);
        await TestData.UntilAsync(() => photos.Message == "3 Fotos liegen im neuen Album „2024.07.14 Badetag“.", "the new album");
        Assert.Equal(3, AlbumService.Find("2024/2024.07.14 Badetag")!.PhotoCount);

        Click(photos.MessageLine.ActionButton);
        await TestData.UntilAsync(() => photos.Message == "3 Fotos sind wieder in ihrem Album.", "back");
        Assert.Null(AlbumService.Find("2024/2024.07.14 Badetag"));
        Close(window);
    }

    [AvaloniaFact]
    public async Task Photos_dropped_on_Alben_go_into_a_new_album_named_after_them()
    {
        await _data.OpenSamplesAsync();
        var (window, photos) = await AlbumAsync(Summer, 4);
        var ids = photos.Grid.Photos.Select(photo => photo.Id).Take(2).ToList();
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(PhotoSidebar.PhotoIdsFormat, string.Join(',', ids)));
        var albums = window.Menu.ItemOf(PhotoSidebar.AlbumsKey)!;
        var at = albums.TranslatePoint(new Point(20, 10), window)!.Value;
        window.DragDrop(at, Avalonia.Input.Raw.RawDragEventType.DragEnter, data, DragDropEffects.Move, RawInputModifiers.None);
        window.DragDrop(at, Avalonia.Input.Raw.RawDragEventType.Drop, data, DragDropEffects.Move, RawInputModifiers.None);

        await TestData.UntilAsync(() => window.CurrentPage is AlbumForm, "the form");
        var form = window.AlbumForm;
        // (an Intel Mac writes the samples without their position: no town there)
        Assert.Equal((new DateTime(2024, 7, 14), MagickSupport.IsAvailable ? "Hamburg" : ""), (form.DateBox.SelectedDate, form.TitleBox.Text ?? ""));
        form.TitleBox.Text = "Hamburg";
        Click(form.SaveButton);
        await TestData.UntilAsync(() => photos.Message == "2 Fotos liegen im neuen Album „2024.07.14 Hamburg“.", "the new album");
        Assert.Same(photos, window.CurrentPage);
        Assert.Equal(2, AlbumService.Find("2024/2024.07.14 Hamburg")!.PhotoCount);

        // the next new album of the menu starts empty again
        window.ShowAlbumForm(null);
        Assert.Equal("", form.TitleBox.Text);
        Close(window);
    }

    [AvaloniaFact]
    public async Task An_album_is_renamed_merged_and_trashed_from_its_menu()
    {
        await _data.OpenSamplesAsync();
        var (window, photos) = await AlbumAsync(Summer, 4);
        Assert.Equal(["Umbenennen", "Verschieben nach …", "Zusammenführen mit …", "Neues Album", "In den Papierkorb"], photos.MoreMenu().Items.OfType<MenuItem>().Select(item => item.Header));
        Assert.Empty(window.AlbumMenu("2024"));

        Choose(photos, "Umbenennen");
        await TestData.UntilAsync(() => window.CurrentPage is AlbumForm, "the form");
        window.AlbumForm.TitleBox.Text = "Badesee";
        Click(window.AlbumForm.SaveButton);
        await TestData.UntilAsync(() => photos.TitleText == "2024.07.14 Badesee", "the album under its new name");
        await TestData.UntilAsync(() => photos.Grid.Photos.Count == 4, "its photos");

        Choose(photos, "Zusammenführen mit …");
        var chooser = await CurrentChooserAsync();
        Assert.Null(chooser.Selected);
        chooser.Answer(Harz);
        await TestData.UntilAsync(() => photos.Message == "„2024.07.14 Badesee“ ist mit „2025.05.03 Wanderung im Harz“ zusammengeführt.", "merged");
        Assert.Equal(Harz, photos.Query.AlbumPath);
        await TestData.UntilAsync(() => photos.Grid.Photos.Count == 8, "the photos of both");

        Click(photos.MessageLine.ActionButton);
        await TestData.UntilAsync(() => AlbumService.Find("2024/2024.07.14 Badesee") is { PhotoCount: 4 }, "apart again");
        await TestData.UntilAsync(() => photos.Message == "4 Fotos sind wieder in ihrem Album.", "the message");

        Choose(photos, "In den Papierkorb");
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null, "the question");
        Assert.Equal("„2025.05.03 Wanderung im Harz“ in den Papierkorb?", ConfirmDialog.Current!.Title);
        ConfirmDialog.Current!.Answer(true);
        await TestData.UntilAsync(() => photos.Message == "„2025.05.03 Wanderung im Harz“ ist im Papierkorb.", "in the trash");
        Assert.Equal(PhotoScope.All, photos.Query.Scope);
        Close(window);
    }

    [AvaloniaFact]
    public async Task A_long_move_shows_how_far_it_is_and_can_be_stopped()
    {
        await _data.OpenSamplesAsync();
        var (window, photos) = await AlbumAsync(Summer, 4);
        var library = LibraryService.Current!.Id;
        var stopped = new TaskCompletionSource();
        var running = window.ChangeAlbumsAsync(library, 800, async (progress, stop) =>
        {
            progress.Report(150);
            stop.Register(() => stopped.TrySetResult());
            await stopped.Task;
        });
        await TestData.UntilAsync(() => photos.Message == "150 von 800 Fotos verschoben …", "the progress");
        Assert.Equal("Abbrechen", TextOf(photos.MessageLine.ActionButton));

        // nothing else moves meanwhile
        await photos.MoveToAsync([photos.Grid.Photos[0].Id], Harz);
        Assert.Equal(Summer, CatalogService.Find(photos.Grid.Photos[0].Id)!.AlbumPath);
        photos.Grid.SelectAll();
        Assert.False(ButtonOf(photos, "Verschieben nach …").IsEnabled);

        await TestData.UntilAsync(() => photos.Message == "150 von 800 Fotos verschoben …", "the progress again");
        Click(photos.MessageLine.ActionButton);
        await running;
        Assert.Null(photos.Message);
        Assert.True(ButtonOf(photos, "Verschieben nach …").IsEnabled);
        Close(window);
    }

    [AvaloniaFact]
    public async Task The_end_of_MatPhoto_waits_for_the_move_under_way()
    {
        await _data.OpenSamplesAsync();
        var (window, photos) = await AlbumAsync(Summer, 4);
        var isWhole = false;
        var running = window.ChangeAlbumsAsync(LibraryService.Current!.Id, 800, async (_, stop) =>
        {
            var stopped = new TaskCompletionSource();
            stop.Register(() => stopped.TrySetResult());
            await stopped.Task;
            await Task.Delay(100); // the journal and the collections
            isWhole = true;
        });
        Assert.True(window.IsAtWork);

        // "Beenden" of the tray, a restart for another language, an update: all of them ask here
        Assert.True(await window.MayEndAsync(ask: false));
        Assert.True(isWhole);
        await running;
        Assert.False(window.IsAtWork);
        Close(window);
    }

    [AvaloniaFact]
    public async Task What_waits_for_sorting_shows_above_Alle_Fotos_and_leads_there()
    {
        var folder = await _data.OpenSamplesAsync();
        var phone = Directory.CreateDirectory(Path.Combine(folder, "Imports", "Backup Anna iPhone")).FullName;
        File.Copy(Path.Combine(folder, "2024", "2024.07.14 Sommer am See", "IMG_2041.JPG"), Path.Combine(phone, "IMG_0001.JPG"));
        File.Copy(Path.Combine(folder, "2024", "2024.07.14 Sommer am See", "IMG_2047.JPG"), Path.Combine(phone, "IMG_0002.JPG"));
        var window = await TestData.WindowAsync();
        var photos = window.PhotosPage;
        await ImportService.WaitingAsync();
        await TestData.UntilAsync(() => photos.WaitingLine is { IsVisible: true, Text: "2 Fotos warten auf dich." }, "the line");

        window.ShowPhotos(PhotoScope.Favorites);
        Assert.False(photos.WaitingLine.IsVisible);
        window.ShowPhotos(PhotoScope.All);
        Assert.Equal("Einsortieren", TextOf(photos.WaitingLine.ActionButton));
        Click(photos.WaitingLine.ActionButton);
        Assert.IsType<ImportPage>(window.CurrentPage);
        await window.ImportPage.WaitingLoaded;
        Close(window);
    }

    private static async Task<(MainWindow Window, PhotosPage Photos)> AlbumAsync(string album, int count)
    {
        var window = await TestData.WindowAsync();
        window.ShowPhotos(PhotoScope.Album, album);
        await TestData.UntilAsync(() => window.PhotosPage.Grid.Photos.Count == count, "the photos of the album");
        return (window, window.PhotosPage);
    }

    private static async Task<ChooseDialog> ChooserAsync(Button button)
    {
        Click(button);
        return await CurrentChooserAsync();
    }

    private static async Task<ChooseDialog> CurrentChooserAsync()
    {
        await TestData.UntilAsync(() => ChooseDialog.Current is not null, "the chooser");
        return ChooseDialog.Current!;
    }

    private static void Choose(PhotosPage photos, string entry) =>
        photos.MoreMenu().Items.OfType<MenuItem>().Single(item => (string?)item.Header == entry).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static Button ButtonOf(Control page, string text) => Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(page).OfType<Button>().Single(button => TextOf(button) == text);

    private static string? TextOf(Button button) => (button.Content as IconLabel)?.Text;

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Press(Control target, Key key, KeyModifiers modifiers) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = target });

    private static void Close(MainWindow window)
    {
        window.IsExiting = true;
        window.Close();
    }
}

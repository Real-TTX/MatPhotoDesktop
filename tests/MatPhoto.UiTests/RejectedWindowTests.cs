using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;
using MatPhoto.Dialogs;
using MatPhoto.Pages;
using MatPhoto.Tests;

namespace MatPhoto.UiTests;

/// <summary>
/// "Abgelehnt" in the window: "…" of Alle Fotos opening every rejected photo (not dimmed there) and "Alle in den Papierkorb" (asked first), X
/// and U in the grid and the photo view writing the flag and its moment into the XMP file, the rejected photo leaving Alle Fotos and staying dimmed in its album
/// with "Abgelehnte ausblenden" (remembered), and the library form with the timer of a folder library and MatPhoto's own, only shown.
/// </summary>
public sealed class RejectedWindowTests : IDisposable
{
    private const string Summer = "2024/2024.07.14 Sommer am See";

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public async Task The_page_Abgelehnt_the_keys_X_and_U_and_the_switch_of_an_album()
    {
        var folder = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var menu = window.Menu;
        var photos = window.PhotosPage;
        var grid = photos.Grid;

        // Abgelehnt is in "…" beside the title of Alle Fotos (no item of the menu) and shows the reject of the samples as it is (not dimmed), with "Alle in den
        // Papierkorb"; Alle Fotos stays the item of the menu
        Assert.Null(menu.ItemOf("rejected"));
        await TestData.UntilAsync(() => photos.Query.Scope == PhotoScope.All && grid.Photos.Count == 16, "Alle Fotos");
        Assert.True(photos.MoreButton.IsVisible);
        photos.MoreMenu().Items.OfType<MenuItem>().First(item => (string?)item.Header == "Abgelehnt").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await TestData.UntilAsync(() => photos.Query.Scope == PhotoScope.Rejected && grid.Photos.Count == 1, "the rejected photo");
        Assert.Equal(("Abgelehnt", PhotoSidebar.AllKey), (photos.TitleText, menu.Current));
        Assert.False(photos.MoreButton.IsVisible || photos.ImportButton.IsVisible);
        Assert.True(photos.BackButton.IsVisible);
        Assert.Equal("P1050101.JPG", grid.Photos[0].FileName);
        await TestData.UntilAsync(() => grid.TilesShown.Count == 1, "its tile");
        Assert.Equal(1, grid.TilesShown.Single().PictureOpacity);
        Assert.True(photos.TrashRejectedButton.IsVisible && photos.TrashRejectedButton.IsEnabled);
        Assert.False(photos.HideRejectedSwitch.IsVisible);

        // the link back above the title leads to Alle Fotos; X in its grid: the photo is rejected from now on and leaves it
        photos.BackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => photos.Query.Scope == PhotoScope.All && grid.Photos.Count == 16, "16 photos (the rejected one is no memory)");
        Assert.False(photos.TrashRejectedButton.IsVisible);
        Assert.False(photos.BackButton.IsVisible);
        var lake = grid.Photos.First(each => each.FileName == "IMG_2041.JPG");
        var local = Path.Combine(folder, lake.Path.Replace('/', Path.DirectorySeparatorChar));
        grid.Select(lake.Id);
        await TestData.SettleAsync();
        Press(grid, Key.X);
        await TestData.UntilAsync(() => grid.Photos.Count == 15, "the photo left Alle Fotos");
        Assert.Equal(PhotoFlag.Reject, XmpSidecar.Read(local)!.Marks.Flag);
        Assert.NotNull(XmpSidecar.Read(local)!.Marks.RejectedAt);

        // its album shows it dimmed; "Abgelehnte ausblenden" leaves it out and is remembered
        window.ShowPhotos(PhotoScope.Album, Summer);
        await TestData.UntilAsync(() => grid.Photos.Count == 4 && grid.TilesShown.Count == 4, "the album with the rejected photo");
        Assert.Equal(0.4, grid.TilesShown.Single(tile => tile.Photo.Id == lake.Id).PictureOpacity);
        Assert.All(grid.TilesShown.Where(tile => tile.Photo.Id != lake.Id), tile => Assert.Equal(1, tile.PictureOpacity));
        Assert.True(photos.HideRejectedSwitch.IsVisible);
        photos.HideRejectedSwitch.IsChecked = true;
        await TestData.UntilAsync(() => grid.Photos.Count == 3, "the album without it");
        Assert.True(SettingsService.Get().HideRejected);
        photos.HideRejectedSwitch.IsChecked = false;
        await TestData.UntilAsync(() => grid.Photos.Count == 4, "the album with it again");
        Assert.False(SettingsService.Get().HideRejected);

        // the photo view: U takes the flag and its moment away, X rejects again
        window.ShowDevelop(lake.Id, grid.Photos);
        var page = window.DevelopPage;
        await page.Showing;
        await page.Rendering;
        await TestData.SettleAsync();
        Press(page, Key.U);
        await TestData.UntilAsync(() => CatalogService.Find(lake.Id)!.Marks.Flag == PhotoFlag.None, "the flag taken away");
        Assert.DoesNotContain("RejectedAt", File.ReadAllText(LibraryLayout.SidecarOf(local)), StringComparison.Ordinal);
        Press(page, Key.X);
        await TestData.UntilAsync(() => CatalogService.Find(lake.Id)!.Marks is { Flag: PhotoFlag.Reject, RejectedAt: not null }, "rejected again");
        Assert.NotNull(XmpSidecar.Read(local)!.Marks.RejectedAt);
        window.GoBack();

        // "Alle in den Papierkorb" asks first – cancelled nothing happens, confirmed both go into the trash of the library
        window.ShowPhotos(PhotoScope.Rejected);
        await TestData.UntilAsync(() => photos.Query.Scope == PhotoScope.Rejected && grid.Photos.Count == 2, "both rejected photos");
        Assert.Equal(["IMG_2041.JPG", "P1050101.JPG"], grid.Photos.Select(each => each.FileName).Order(StringComparer.Ordinal));
        photos.TrashRejectedButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null, "the question");
        Assert.Contains("2", ConfirmDialog.Current!.Title, StringComparison.Ordinal);
        ConfirmDialog.Current.Answer(false);
        await TestData.UntilAsync(() => ConfirmDialog.Current is null, "the question answered");
        Assert.Equal(2, CatalogService.Count(PhotoScope.Rejected));
        photos.TrashRejectedButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null, "the question again");
        ConfirmDialog.Current!.Answer(true);
        await TestData.UntilAsync(() => grid.Photos.Count == 0 && CatalogService.Count(PhotoScope.Rejected) == 0, "nothing rejected any more");
        Assert.Equal(2, (await TrashService.ListAsync()).Count);
        Assert.False(photos.TrashRejectedButton.IsEnabled);
        Assert.Equal("2 Fotos sind im Papierkorb.", photos.Message);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_library_form_changes_the_timer_of_a_folder_library_and_shows_matphotos()
    {
        var folder = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var library = LibraryService.Current!;
        window.ShowLibraryForm(library.Id);
        var form = window.LibraryForm;
        await form.RejectedTrashLoaded;
        Assert.True(form.RejectedTrashField.IsVisible && form.RejectedTrashBox.IsEnabled);
        Assert.Equal(0, form.RejectedTrashBox.SelectedIndex);

        form.RejectedTrashBox.SelectedIndex = 2;
        form.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => window.CurrentPage is not LibraryForm, "the form left");
        Assert.Equal(30, LibraryFiles.ReadManifest(folder)!.RejectedTrashDays);
        window.ShowLibraryForm(library.Id);
        await window.LibraryForm.RejectedTrashLoaded;
        Assert.Equal("Nach 30 Tagen in den Papierkorb", window.LibraryForm.RejectedTrashBox.SelectedItem);
        window.GoBack();
        await TestData.SettleAsync();

        // MatPhoto: its own setting, only shown
        var server = new FakeMatPhoto { RejectedTrashDays = 90 };
        Core.Sources.MatPhotoClient.HandlerFactory = () => server;
        var matPhoto = LibraryService.Save(new LibraryInput
        {
            Name = "Familie",
            Kind = LibraryKind.MatPhoto,
            ServerUrl = "https://photo.example.com",
            RemoteLibraryId = FakeMatPhoto.LibraryId,
            AccountName = "anna@example.com",
            Token = FakeMatPhoto.Token,
        });
        await window.OpenLibraryAsync(matPhoto.Id);
        await TestData.UntilAsync(() => LibraryService.Status.State == LibraryState.Ready, "MatPhoto open");
        window.ShowLibraryForm(matPhoto.Id);
        await window.LibraryForm.RejectedTrashLoaded;
        Assert.True(window.LibraryForm.RejectedTrashField.IsVisible);
        Assert.False(window.LibraryForm.RejectedTrashBox.IsEnabled);
        Assert.Equal("Nach 90 Tagen in den Papierkorb", window.LibraryForm.RejectedTrashBox.SelectedItem);
        Assert.StartsWith("In MatPhoto eingestellt", window.LibraryForm.RejectedTrashField.Hint, StringComparison.Ordinal);
        window.GoBack();
        await TestData.SettleAsync();
        window.IsExiting = true;
        window.Close();
    }

    private static void Press(Control target, Key key) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = target });
}

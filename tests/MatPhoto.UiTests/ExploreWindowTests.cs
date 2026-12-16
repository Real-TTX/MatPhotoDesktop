using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Imaging;
using MatPhoto.Core.Models;
using MatPhoto.Pages;

namespace MatPhoto.UiTests;

/// <summary>
/// The page Entdecken: opened from the menu (above Personen), the people of the sidecars in the row on top, the automatic albums as cards with their covers,
/// a card opening the grid of its photos (with its title, the menu still on Entdecken) and back to the page; a library without photos says there is nothing yet.
/// </summary>
public sealed class ExploreWindowTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public async Task The_page_shows_people_and_automatic_albums_and_a_card_opens_its_photos()
    {
        await _data.OpenSamplesAsync(withPeople: true);
        await FaceService.WaitForBackgroundAsync();
        var window = await TestData.WindowAsync();

        // Entdecken sits above Personen in the menu
        var menu = window.Menu;
        var entries = ((Panel)menu.ItemOf(PhotoSidebar.ExploreKey)!.Parent!).Children;
        Assert.Equal(entries.IndexOf(menu.ItemOf(PhotoSidebar.PeopleKey)!) - 1, entries.IndexOf(menu.ItemOf(PhotoSidebar.ExploreKey)!));
        Click(menu.ItemOf(PhotoSidebar.ExploreKey)!);
        var page = Assert.IsType<ExplorePage>(window.CurrentPage);
        await TestData.UntilAsync(() => page.Shown is not null, "the automatic albums");
        Assert.Equal(["Lena", "Oma Hilde", "Tom"], page.People.Select(person => person.Name));
        Assert.Equal(["2026", "2025", "2024"], page.Shown!.Years.Select(card => card.Title));
        if (MagickSupport.IsAvailable)
        {
            // the positions of the EXIF (an Intel Mac writes the samples without)
            Assert.Equal(["Hamburg", "Bad Harzburg", "Lissabon"], page.Shown.Places.Select(card => card.Title)); // the rejected photo of the Harz is no memory; the German name of Lisbon
            Assert.NotNull(page.CardOf(ExploreScope.ForPlace("DE", "Hamburg")));

            // the card of the town the index keeps as Lisbon opens its grid, headed in German
            Click(page.CardOf(ExploreScope.ForPlace("PT", "Lisbon"))!);
            var lisbon = Assert.IsType<PhotosPage>(window.CurrentPage);
            await TestData.UntilAsync(() => lisbon.Grid.Photos.Count == 3, "the photos of Lisbon");
            Assert.Equal("Lissabon", lisbon.TitleText);
            window.GoBack();
            page = Assert.IsType<ExplorePage>(window.CurrentPage);
            await TestData.UntilAsync(() => page.Shown is not null, "the automatic albums again");
        }

        // the covers: the newest photo of each album
        await page.Covers;
        var year = page.CardOf(ExploreScope.ForYear(2024))!;
        Assert.IsType<Image>(Assert.IsType<Border>(((StackPanel)year.Content!).Children[0]).Child);

        // a card opens its photos; back leads to Entdecken
        Click(year);
        var photos = Assert.IsType<PhotosPage>(window.CurrentPage);
        await TestData.UntilAsync(() => photos.Grid.Photos.Count == 7, "the photos of 2024");
        Assert.All(photos.Grid.Photos, photo => Assert.Equal(2024, photo.TakenDate.Year));
        Assert.Equal(("2024", PhotoSidebar.ExploreKey), (photos.TitleText, menu.Current));
        Assert.Equal((PhotoScope.Explore, ExploreScope.ForYear(2024)), (photos.Query.Scope, photos.Query.Explore));
        window.GoBack();
        Assert.IsType<ExplorePage>(window.CurrentPage);

        // the people: "Alle Personen" and a person open their pages
        window.ShowPerson(page.People[0].Id);
        Assert.IsType<PersonPage>(window.CurrentPage);
        window.GoBack();
        Assert.IsType<ExplorePage>(window.CurrentPage);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_library_without_photos_has_nothing_to_explore_yet()
    {
        var folder = Path.Combine(_data.Folder, "Leer");
        Directory.CreateDirectory(folder);
        var library = LibraryService.Save(new LibraryInput { Name = "Leer", Kind = LibraryKind.Folder, FolderPath = folder });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        var window = await TestData.WindowAsync();
        window.ShowExplore();
        var page = Assert.IsType<ExplorePage>(window.CurrentPage);
        await TestData.UntilAsync(() => page.Shown is not null, "the automatic albums");
        Assert.True(page.Shown!.IsEmpty);
        await TestData.UntilAsync(() => page.GetVisualDescendants().OfType<EmptyState>().Any(state => state.Title == "Noch nichts zu entdecken"), "the empty page");
        window.IsExiting = true;
        window.Close();
    }
}

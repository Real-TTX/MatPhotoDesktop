using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Imaging;
using MatPhoto.Core.Models;
using MatPhoto.Pages;

namespace MatPhoto.UiTests;

/// <summary>
/// The page Entdecken: opened from the menu, the people of the sidecars in the row on top (Personen a part of it: "Alle anzeigen" and the way back), the automatic albums as cards with their covers,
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

        // Personen is a part of Entdecken, no item of the menu of its own
        var menu = window.Menu;
        Assert.Null(menu.ItemOf("people"));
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

        // the people: a person and "Alle anzeigen" open their pages on top of Entdecken – the menu stays on Entdecken, back (the link above the title) leads here
        window.ShowPerson(page.People[0].Id);
        Assert.IsType<PersonPage>(window.CurrentPage);
        window.GoBack();
        Assert.IsType<ExplorePage>(window.CurrentPage);
        await TestData.UntilAsync(() => page.AllPeopleButton is not null, "the people again");
        Click(page.AllPeopleButton!);
        var people = Assert.IsType<PeoplePage>(window.CurrentPage);
        await TestData.UntilAsync(() => people.Shown.Count >= 3, "every person");
        Assert.Equal(PhotoSidebar.ExploreKey, menu.Current);
        var back = people.GetLogicalDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Zurück zu Entdecken");
        Assert.True(back.IsVisible);
        Click(back);
        Assert.IsType<ExplorePage>(window.CurrentPage);
        Assert.Equal(PhotoSidebar.ExploreKey, menu.Current);

        // opened from elsewhere, Personen still belongs to Entdecken: Esc leads there
        window.ShowPhotos(PhotoScope.All);
        window.ShowPeople();
        Assert.IsType<PeoplePage>(window.CurrentPage);
        Assert.Equal(PhotoSidebar.ExploreKey, menu.Current);
        window.GoBack();
        Assert.IsType<ExplorePage>(window.CurrentPage);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_library_without_people_shows_no_people_on_Entdecken()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        window.ShowExplore();
        var page = Assert.IsType<ExplorePage>(window.CurrentPage);
        await TestData.UntilAsync(() => page.Shown is { IsEmpty: false }, "the automatic albums");
        Assert.Empty(page.People);
        Assert.Null(page.AllPeopleButton);
        Assert.DoesNotContain(page.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == "Personen");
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

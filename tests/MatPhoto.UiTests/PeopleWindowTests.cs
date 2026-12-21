using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;
using MatPhoto.Pages;

namespace MatPhoto.UiTests;

/// <summary>
/// The pages Personen: the people the sidecars name as cards (named first, the most photos first), a person renamed into the XMP files, a face that is not
/// the person, "Dieselbe Person wie", the photos of a person through the person filter of the grid, and the info panel naming the faces of a photo.
/// </summary>
public sealed class PeopleWindowTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static IReadOnlyList<FaceRegion> RegionsOf(string folder, string path) =>
        XmpSidecar.Read(Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar)))?.Marks.Faces ?? [];

    [AvaloniaFact]
    public async Task The_people_of_the_sidecars_are_listed_renamed_and_their_photos_shown()
    {
        var folder = await _data.OpenSamplesAsync(withPeople: true);
        await FaceService.WaitForBackgroundAsync();
        var window = await TestData.WindowAsync();
        window.ShowPeople();
        var people = Assert.IsType<PeoplePage>(window.CurrentPage);
        await TestData.UntilAsync(() => people.Shown.Count == 3, "three people");
        Assert.Equal(["Lena", "Oma Hilde", "Tom"], people.Shown.Select(person => person.Name));
        Assert.Equal([6, 3, 3], people.Shown.Select(person => person.Photos));

        // Lena gets her surname: every sidecar of her photos says it
        window.ShowPerson(people.Shown[0].Id);
        var person = Assert.IsType<PersonPage>(window.CurrentPage);
        person.NameBox.Text = "Lena Berg";
        Click(person.SaveNameButton);
        var lisbon = "2026/2026.03.08 Städtetrip Lissabon/PXL_20260308_143000.jpg";
        await TestData.UntilAsync(() => RegionsOf(folder, lisbon).Any(region => region.Name == "Lena Berg"), "the new name in the sidecar");
        Assert.Equal(6, CatalogService.Query(new PhotoQuery { Filter = new PhotoFilter { Person = "Lena Berg" } }).TotalCount);

        // a face that is not her: ticked, "Nicht diese Person"
        var face = PeopleService.FacesOf(person.PersonId).Single(each => CatalogService.Find(each.PhotoId)!.Path == lisbon);
        person.Tick(face.Id);
        Assert.True(person.RejectButton.IsEnabled);
        Click(person.RejectButton);
        await TestData.UntilAsync(() => RegionsOf(folder, lisbon).Single().NotNames.Contains("Lena Berg"), "the face is not Lena");
        Assert.Equal(5, PeopleService.Get(person.PersonId)!.Photos);

        // the grid with the person filter: Tom's three wedding photos
        window.ShowPhotosOf("Tom");
        await TestData.UntilAsync(() => window.PhotosPage.Grid.Photos.Count == 3, "Tom's photos");
        Assert.All(window.PhotosPage.Grid.Photos, photo => Assert.StartsWith("2025/2025.09.20", photo.Path));
        window.GoBack();
        Assert.IsType<PersonPage>(window.CurrentPage);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_name_typed_for_a_person_another_has_joins_them()
    {
        var folder = await _data.OpenSamplesAsync(withPeople: true);
        await FaceService.WaitForBackgroundAsync();
        var window = await TestData.WindowAsync();
        var tom = PeopleService.List().Single(each => each.Name == "Tom");
        window.ShowPerson(tom.Id);
        var person = Assert.IsType<PersonPage>(window.CurrentPage);
        person.NameBox.Text = "oma hilde";
        Click(person.SaveNameButton);
        // the page first: polling the sidecar while it is written would keep Windows from replacing it
        await TestData.UntilAsync(() => person.PersonId != tom.Id, "the page shows the person that stays");
        await TestData.UntilAsync(() => RegionsOf(folder, "2025/2025.09.20 Hochzeit Lena und Tom/IMG_5310.JPG").Any(region => region.Name == "Oma Hilde"),
            "Tom joined Oma Hilde in the sidecar");
        Assert.Equal(2, PeopleService.List().Count);
        Assert.Equal(6, PeopleService.List().Single(each => each.Name == "Oma Hilde").Photos);
        window.IsExiting = true;
        window.Close();
    }
}

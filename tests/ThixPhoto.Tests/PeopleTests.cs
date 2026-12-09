using System.Xml.Linq;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Faces;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Tests;

/// <summary>
/// People: faces found on this computer (a stand-in for the models: <see cref="FaceService.FindForTests"/>) are grouped, a name goes into the sidecars as MWG
/// face regions – which another computer, Lightroom, digiKam and MatPhoto read –, and "Dieselbe Person wie", moving faces, "Nicht diese Person" and forgetting
/// change the sidecars so every computer ends with the same people.
/// </summary>
public sealed class PeopleTests : IDisposable
{
    private static readonly string[] Wedding = ["IMG_5310.JPG", "IMG_5322.JPG", "IMG_5371.JPG"];
    private static readonly string[] Lisbon = ["PXL_20260308_101500.jpg", "PXL_20260308_143000.jpg", "PXL_20260308_191200.jpg"];

    private readonly TestData _data = new();
    private readonly Random _random = new(11);
    private readonly float[] _lena;
    private readonly float[] _tom;

    public PeopleTests()
    {
        _lena = Somebody();
        _tom = Somebody();
    }

    public void Dispose() => _data.Dispose();

    private float[] Somebody() => FaceEngine.Normalize(Enumerable.Range(0, 128).Select(_ => (float)(_random.NextDouble() - 0.5)).ToArray());

    private float[] Near(float[] centre) => FaceEngine.Normalize(centre.Select(v => v + (float)(_random.NextDouble() - 0.5) * 0.04f).ToArray());

    /// <summary>Lena on the left of the wedding and Lisbon photos, Tom on the right of the wedding photos.</summary>
    private IReadOnlyList<FoundFace> Faces(PhotoRecord photo)
    {
        var faces = new List<FoundFace>();
        if (Wedding.Contains(photo.FileName) || Lisbon.Contains(photo.FileName))
        {
            faces.Add(new FoundFace(0.2f, 0.3f, 0.12f, 0.16f, 0.95f, Near(_lena)));
        }

        if (Wedding.Contains(photo.FileName))
        {
            faces.Add(new FoundFace(0.6f, 0.28f, 0.11f, 0.15f, 0.93f, Near(_tom)));
        }

        return faces;
    }

    private async Task RecognizeAsync(Func<PhotoRecord, IReadOnlyList<FoundFace>>? find = null)
    {
        FaceService.FindForTests = find ?? Faces;
        FaceService.AnalyzerForTests = new AvailableAnalyzer();
        await FaceService.SetEnabledAsync(true);
        await FaceService.WaitForBackgroundAsync();
    }

    private static string LocalOf(string folder, PhotoRecord photo) => Path.Combine(folder, photo.Path.Replace('/', Path.DirectorySeparatorChar));

    private static IReadOnlyList<FaceRegion> RegionsOf(string folder, string fileName) => XmpSidecar.Read(LocalOf(folder, TestData.Photo(fileName)))?.Marks.Faces ?? [];

    private static int PhotosOf(string name) => CatalogService.Query(new PhotoQuery { Filter = new PhotoFilter { Person = name } }).TotalCount;

    [Fact]
    public async Task Faces_are_grouped_named_into_the_sidecars_and_seen_by_another_computer()
    {
        var nas = _data.Samples("NAS");
        await TestData.OpenFolderAsync(nas);
        await RecognizeAsync();

        // two people without a name: Lena on six photos, Tom on three
        var people = PeopleService.List();
        Assert.Equal([6, 3], people.Select(person => person.Photos));
        Assert.All(people, person => Assert.Null(person.Name));
        Assert.Empty(RegionsOf(nas, "IMG_5310.JPG")); // nobody named: nothing in the files
        var lena = people[0].Id;
        Assert.Equal(6, PhotosOf($"#{lena}"));

        // a name goes into every sidecar of her photos, with the region of her face
        await PeopleService.RenameAsync(lena, "  Lena  Berg ");
        Assert.Equal("Lena Berg", PeopleService.Get(lena)!.Name);
        var region = Assert.Single(RegionsOf(nas, "PXL_20260308_143000.jpg"));
        Assert.Equal("Lena Berg", region.Name);
        Assert.Equal(0.2, region.X, 3);
        Assert.Equal(0.16, region.Height, 3);
        var xmp = File.ReadAllText(LibraryLayout.SidecarOf(LocalOf(nas, TestData.Photo("IMG_5310.JPG"))));
        Assert.Contains("mwg-rs:Name=\"Lena Berg\"", xmp);
        Assert.Contains("stArea:x=\"0.26\"", xmp); // MWG: the centre of the region
        Assert.Contains("stDim:w=\"480\"", xmp);
        Assert.Contains("\"c\":\"Photo\"", File.ReadAllText(LibraryJournal.FileOf(nas, SettingsService.DeviceId())));
        Assert.Equal(6, PhotosOf("lena berg"));

        // Ben's computer has no recognition: it reads the names from the sidecars
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(nas);
        await FaceService.WaitForBackgroundAsync();
        Assert.False(FaceService.IsEnabled);
        var seen = Assert.Single(PeopleService.List());
        Assert.Equal(("Lena Berg", 6), (seen.Name, seen.Photos));
        Assert.Equal(6, PhotosOf("Lena Berg"));
        Assert.Equal(["Lena Berg"], PeopleService.OnPhoto(TestData.Photo("IMG_5322.JPG").Id).Select(person => person.Name));
        Assert.NotNull(await PeopleService.FacePictureAsync(seen.CoverFaceId));

        // Ben says one photo is not Lena: on Anna's computer the face leaves her and stays away
        var lisbonFace = PeopleService.FacesOf(seen.Id).Single(face => face.PhotoId == TestData.Photo("PXL_20260308_191200.jpg").Id);
        Assert.Equal(1, await PeopleService.RejectAsync(seen.Id, [lisbonFace.Id]));
        var rejected = Assert.Single(RegionsOf(nas, "PXL_20260308_191200.jpg"));
        Assert.Equal("", rejected.Name);
        Assert.Equal(["Lena Berg"], rejected.NotNames);
        Assert.Equal(5, PhotosOf("Lena Berg"));

        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        Assert.True(await LibraryService.PollAsync());
        await FaceService.WaitForBackgroundAsync();
        Assert.Equal(5, PhotosOf("Lena Berg"));

        // forgotten and found again (the file changed): the grouping never puts the face back to Lena
        File.SetLastWriteTimeUtc(LocalOf(nas, TestData.Photo("PXL_20260308_191200.jpg")), DateTime.UtcNow);
        await LibraryService.ScanAsync();
        await FaceService.WaitForBackgroundAsync();
        Assert.Equal(5, PhotosOf("Lena Berg"));
        Assert.Equal("", Assert.Single(RegionsOf(nas, "PXL_20260308_191200.jpg")).Name);
    }

    [Fact]
    public async Task A_new_photo_of_a_named_person_is_named_in_its_sidecar_by_itself()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        await RecognizeAsync();
        var tom = PeopleService.List().Single(person => person.Photos == 3).Id;
        await PeopleService.RenameAsync(tom, "Tom");

        // a fourth wedding photo comes in: Tom's face goes to Tom, and his name into its sidecar
        var album = Path.Combine(folder, "2025", "2025.09.20 Hochzeit Lena und Tom");
        File.Copy(Path.Combine(album, "IMG_5310.JPG"), Path.Combine(album, "IMG_5400.JPG"));
        var wedding = Wedding.Append("IMG_5400.JPG").ToArray();
        FaceService.FindForTests = photo => photo.FileName == "IMG_5400.JPG" ? [new FoundFace(0.5f, 0.3f, 0.1f, 0.14f, 0.9f, Near(_tom))] : Faces(photo);
        await LibraryService.ScanAsync();
        await FaceService.WaitForBackgroundAsync();

        Assert.Equal(4, PhotosOf("Tom"));
        Assert.Equal("Tom", Assert.Single(RegionsOf(folder, "IMG_5400.JPG")).Name);
        Assert.All(wedding, name => Assert.Contains(RegionsOf(folder, name), region => region.Name == "Tom"));
    }

    [Fact]
    public async Task The_same_person_in_two_groups_is_joined_by_a_name_or_by_choosing_them()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);

        // Lena as a child (Lisbon) and as a grown-up (wedding) are not alike enough to be one group
        var child = Somebody();
        await RecognizeAsync(photo => Lisbon.Contains(photo.FileName) ? [new FoundFace(0.4f, 0.4f, 0.1f, 0.1f, 0.9f, Near(child))] : Faces(photo));
        Assert.Equal(3, PeopleService.List().Count);

        var grownUp = PeopleService.List().First(person => PeopleService.FacesOf(person.Id).Any(face => face.PhotoId == TestData.Photo("IMG_5310.JPG").Id)
            && PeopleService.OnPhoto(TestData.Photo("IMG_5310.JPG").Id).First().PersonId == person.Id).Id;
        var young = PeopleService.List().Single(person => PeopleService.FacesOf(person.Id).Any(face => face.PhotoId == TestData.Photo("PXL_20260308_101500.jpg").Id)).Id;
        await PeopleService.RenameAsync(grownUp, "Lena");

        // "Dieselbe Person wie": the child's group joins Lena – six photos, every sidecar says Lena
        Assert.Equal(grownUp, await PeopleService.MergeAsync(young, grownUp));
        Assert.Equal(6, PhotosOf("Lena"));
        Assert.All(Lisbon, name => Assert.Equal("Lena", Assert.Single(RegionsOf(folder, name)).Name));
        await Assert.ThrowsAsync<BusinessException>(() => PeopleService.MergeAsync(grownUp, grownUp));

        // a name another person has joins them too: Tom's group named "lena" becomes Lena
        var tom = PeopleService.List().Single(person => person.Name is null).Id;
        Assert.Equal(grownUp, await PeopleService.RenameAsync(tom, "lena"));
        Assert.Single(PeopleService.List());

        // a face moved to a new name leaves Lena for good; forgetting a person takes the name out of the files
        var moved = PeopleService.FacesOf(grownUp).First(face => face.PhotoId == TestData.Photo("IMG_5322.JPG").Id && PeopleService.OnPhoto(face.PhotoId).Count > 0);
        var tomAgain = await PeopleService.AssignAsync([moved.Id], "Tom");
        Assert.Contains(RegionsOf(folder, "IMG_5322.JPG"), region => region.Name == "Tom" && region.NotNames.Contains("Lena"));
        await PeopleService.ForgetAsync(tomAgain);
        Assert.DoesNotContain(RegionsOf(folder, "IMG_5322.JPG"), region => region.Name == "Tom");
        Assert.Equal(0, PhotosOf("Tom"));
        await Assert.ThrowsAsync<BusinessException>(() => PeopleService.AssignAsync([moved.Id], "   "));
    }

    [Fact]
    public async Task Regions_of_lightroom_are_read_and_kept_beside_other_regions()
    {
        var folder = _data.Samples();
        var photo = Path.Combine(folder, "2024", "2024.07.14 Sommer am See", "IMG_2041.JPG");

        // Lightroom writes the regions as elements, a pet region beside them
        File.WriteAllText(LibraryLayout.SidecarOf(photo), """
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
             <rdf:Description rdf:about="" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:mwg-rs="http://www.metadataworkinggroup.com/schemas/regions/"
               xmlns:stDim="http://ns.adobe.com/xap/1.0/sType/Dimensions#" xmlns:stArea="http://ns.adobe.com/xmp/sType/Area#" xmp:Rating="2">
              <mwg-rs:Regions rdf:parseType="Resource">
               <mwg-rs:AppliedToDimensions stDim:w="480" stDim:h="320" stDim:unit="pixel"/>
               <mwg-rs:RegionList><rdf:Bag>
                <rdf:li rdf:parseType="Resource"><mwg-rs:Type>Face</mwg-rs:Type><mwg-rs:Name>Oma Hilde</mwg-rs:Name>
                 <mwg-rs:Area rdf:parseType="Resource"><stArea:x>0.5</stArea:x><stArea:y>0.4</stArea:y><stArea:w>0.1</stArea:w><stArea:h>0.2</stArea:h><stArea:unit>normalized</stArea:unit></mwg-rs:Area></rdf:li>
                <rdf:li><rdf:Description mwg-rs:Type="Pet" mwg-rs:Name="Bello"><mwg-rs:Area stArea:x="0.8" stArea:y="0.8" stArea:w="0.1" stArea:h="0.1" stArea:unit="normalized"/></rdf:Description></rdf:li>
               </rdf:Bag></mwg-rs:RegionList>
              </mwg-rs:Regions>
             </rdf:Description></rdf:RDF></x:xmpmeta>
            """);
        await TestData.OpenFolderAsync(folder);
        await FaceService.WaitForBackgroundAsync();

        var region = Assert.Single(TestData.Photo("IMG_2041.JPG").Marks.Faces);
        Assert.Equal(("Oma Hilde", 0.45, 0.3, 0.1, 0.2), (region.Name, region.X, region.Y, region.Width, region.Height));
        var oma = Assert.Single(PeopleService.List());
        Assert.Equal("Oma Hilde", oma.Name);
        Assert.Equal(1, PhotosOf("Oma Hilde"));

        // a star changes nothing of the regions; a new name rewrites the faces and keeps the pet
        var id = TestData.Photo("IMG_2041.JPG").Id;
        await CatalogService.SetRatingAsync([id], 4);
        Assert.Contains("<mwg-rs:Name>Oma Hilde</mwg-rs:Name>", File.ReadAllText(LibraryLayout.SidecarOf(photo)));
        await PeopleService.RenameAsync(oma.Id, "Hilde");
        var document = XDocument.Parse(File.ReadAllText(LibraryLayout.SidecarOf(photo)));
        var marks = XmpSidecar.ReadMarks(document);
        Assert.Equal((4, "Hilde"), (marks.Rating, Assert.Single(marks.Faces).Name));
        Assert.Contains(document.Descendants(), element => element.Attribute(XmpSidecar.MwgRs + "Name")?.Value == "Bello");
    }

    [Fact]
    public async Task Switched_off_the_recognition_looks_at_nothing_and_names_are_cleaned()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        FaceService.FindForTests = photo => throw new InvalidOperationException("never looked at");
        FaceService.AnalyzerForTests = new AvailableAnalyzer();
        LibraryService.RaiseChanged();
        await FaceService.WaitForBackgroundAsync();
        Assert.Empty(PeopleService.List());
        Assert.Equal(new FaceStatus(false, false, 17, 0, 0, 0, 0), FaceService.Status());

        Assert.Equal("Ab Juni", PeopleService.Clean(" Ab   Juni "));
        Assert.Null(PeopleService.Clean("  "));
        Assert.Equal(PeopleService.MaxNameLength, PeopleService.Clean(new string('x', 300))!.Length);
    }

    private sealed class AvailableAnalyzer : IFaceAnalyzer
    {
        public bool IsAvailable => true;

        public IReadOnlyList<FoundFace> Analyze(SkiaSharp.SKBitmap picture) => throw new InvalidOperationException("the tests give the faces themselves");
    }
}

/// <summary>A MatPhoto library: the names MatPhoto's sidecars have come with the photos (read only) – the people page and the person filter show them, a star keeps them.</summary>
public sealed class MatPhotoPeopleTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task The_names_matphoto_keeps_are_people_here_and_are_named_in_matphoto()
    {
        var server = new FakeMatPhoto();
        Core.Sources.MatPhotoClient.HandlerFactory = () => server;
        var library = LibraryService.Save(new LibraryInput
        {
            Name = "Familie", Kind = LibraryKind.MatPhoto, ServerUrl = "https://photo.example.com", RemoteLibraryId = FakeMatPhoto.LibraryId,
            AccountName = "anna@example.com", Token = FakeMatPhoto.Token,
        });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        var photo = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.First();

        server.NameFromElsewhere(photo.RemoteId!, [new FaceRegion { Name = "Lena", X = 0.2, Y = 0.3, Width = 0.1, Height = 0.12 }]);
        Assert.True(await LibraryService.PollAsync());
        await FaceService.WaitForBackgroundAsync();
        var lena = Assert.Single(PeopleService.List());
        Assert.Equal(("Lena", 1), (lena.Name, lena.Photos));
        Assert.Equal(1, CatalogService.Query(new PhotoQuery { Filter = new PhotoFilter { Person = "Lena" } }).TotalCount);

        // a star keeps the name; naming happens in MatPhoto
        await CatalogService.SetRatingAsync([photo.Id], 4);
        Assert.Equal("Lena", Assert.Single(server.Media(photo.RemoteId!).Marks!.Faces!).Name);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => PeopleService.RenameAsync(lena.Id, "Lena Berg"));
        Assert.Contains("MatPhoto", refused.Message);
    }
}

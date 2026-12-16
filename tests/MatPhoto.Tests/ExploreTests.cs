using ImageMagick;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using MatPhoto.Core.Business;
using MatPhoto.Core.Imaging;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Tests;

/// <summary>
/// Entdecken from the index (MatPhoto's Explore): the towns, countries, cameras and years of the samples with their numbers and the newest photo as the cover,
/// every card's scope giving exactly its photos; the types from what the files tell (a screenshot, an animated GIF, a file without a date, a panorama, a Live
/// Photo, a RAW, a selfie); an index of before schema 8 getting its places at once and its types from one more read of the files without a camera; a MatPhoto
/// library from its answers.
/// </summary>
public sealed class ExploreTests : IDisposable
{
    private const string Summer = "2024/2024.07.14 Sommer am See";
    private const string Trip = "2024/2024.05.01 Ausflug";

    /// <summary>A GIF of two frames of one pixel (what MatPhoto counts as an animation).</summary>
    private static readonly byte[] TwoFrameGif =
    [
        .. "GIF89a"u8, 0x01, 0x00, 0x01, 0x00, 0x80, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00,
        0x21, 0xF9, 0x04, 0x00, 0x0A, 0x00, 0x00, 0x00, 0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x02, 0x02, 0x44, 0x01, 0x00,
        0x21, 0xF9, 0x04, 0x00, 0x0A, 0x00, 0x00, 0x00, 0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x02, 0x02, 0x4C, 0x01, 0x00,
        0x3B,
    ];

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [MagickFact]
    public async Task The_samples_make_towns_countries_cameras_and_years_and_every_card_shows_its_photos()
    {
        await TestData.OpenFolderAsync(_data.Samples());
        var explore = ExploreService.Explore();

        // Hamburg of four photos, then two towns of three (by name) – the rejected photo of the Harz is no memory; the newest photo of each is its cover
        Assert.Equal([("Hamburg", "Deutschland", 4), ("Bad Harzburg", "Deutschland", 3), ("Lissabon", "Portugal", 3)],
            explore.Places.Select(card => (card.Title, card.Subtitle, card.Count)));
        Assert.Equal(TestData.Photo("IMG_2060.JPG").Id, explore.Places[0].CoverPhotoId);
        Assert.Equal(TestData.Photo("PXL_20260308_191200.jpg").Id, explore.Places[2].CoverPhotoId);
        Assert.Equal(["place:DE/Hamburg", "place:DE/Bad Harzburg", "place:PT/Lisbon"], explore.Places.Select(card => card.Scope.ToString()));
        Assert.Equal([("Deutschland", 7), ("Portugal", 3)], explore.Countries.Select(card => (card.Title, card.Count)));

        // the cameras: the model with its make, the most photos first; the years newest first
        Assert.Equal([("Canon EOS R6", "Canon", 4), ("Canon EOS R5", "Canon", 3), ("FUJIFILM X-T5", "FUJIFILM", 3), ("NIKON Z 6", "NIKON", 3), ("Pixel 9 Pro", "Google", 3)],
            explore.Cameras.Select(card => (card.Title, card.Subtitle, card.Count)));
        Assert.Equal([("2026", 3), ("2025", 6), ("2024", 7)], explore.Years.Select(card => (card.Title, card.Count)));
        Assert.Equal(TestData.Photo("IMG_5371.JPG").Id, explore.Years[1].CoverPhotoId);

        // of the types only "Ohne Ort": the wedding and Christmas have no position
        var type = Assert.Single(explore.Types);
        Assert.Equal(("noplace", "Ohne Ort", 6), (type.Scope.Kind, type.Title, type.Count));

        // every card opens exactly its photos
        foreach (var card in explore.Places.Concat(explore.Countries).Concat(explore.Types).Concat(explore.Cameras).Concat(explore.Years))
        {
            var photos = Photos(card.Scope);
            Assert.True(card.Count == photos.Count, card.Scope.ToString());
            Assert.Contains(photos, photo => photo.Id == card.CoverPhotoId);
            Assert.Equal(photos.Max(photo => photo.TakenDate), photos.Single(photo => photo.Id == card.CoverPhotoId).TakenDate);
        }

        Assert.All(Photos(ExploreScope.ForPlace("DE", "Hamburg")), photo => Assert.Equal(Summer, photo.AlbumPath));
        Assert.Equal(["IMG_5310.JPG", "IMG_5322.JPG", "IMG_5371.JPG"], Photos(ExploreScope.ForCamera("Canon EOS R5")).Select(photo => photo.FileName).Order());
        Assert.Equal(("Lissabon", "Entdecken · Portugal"), (ExploreService.TitleOf(explore.Places[2].Scope), ExploreService.SubtitleOf(explore.Places[2].Scope)));
        Assert.Equal(("Deutschland", "2025", "Ohne Ort"),
            (ExploreService.TitleOf(ExploreScope.ForPlace("DE")), ExploreService.TitleOf(ExploreScope.ForYear(2025)), ExploreService.TitleOf(new ExploreScope("noplace"))));

        // an English program shows the names as GeoNames gives them; the scopes are the same
        using (GermanTexts.English())
        {
            var english = ExploreService.Explore();
            Assert.Equal([("Hamburg", "Germany"), ("Bad Harzburg", "Germany"), ("Lisbon", "Portugal")], english.Places.Select(card => (card.Title, card.Subtitle)));
            Assert.Equal(explore.Places.Select(card => card.Scope), english.Places.Select(card => card.Scope));
            Assert.Equal(["Germany", "Portugal"], english.Countries.Select(card => card.Title));
            Assert.Equal(("Lisbon", "Explore · Portugal", "Germany"),
                (ExploreService.TitleOf(english.Places[2].Scope), ExploreService.SubtitleOf(english.Places[2].Scope), ExploreService.TitleOf(ExploreScope.ForPlace("DE"))));
        }

        // the filters of the toolbar narrow it further
        Assert.Equal(2, CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Explore, Explore = ExploreScope.ForPlace("DE", "Hamburg"), Filter = new PhotoFilter { MinRating = 5 } }).TotalCount);
    }

    [Fact]
    public async Task The_types_come_from_what_the_files_tell()
    {
        var root = Path.Combine(_data.Folder, "Bibliothek");
        WritePicture(Path.Combine(root, Trip, "IMG_0001.JPG"), 300, 200, SKEncodedImageFormat.Jpeg);
        SamplePhotos.WriteVideo(Path.Combine(root, Trip, "IMG_0001.MOV"));
        WritePicture(Path.Combine(root, Trip, "Panorama.jpg"), 900, 300, SKEncodedImageFormat.Jpeg);
        File.WriteAllBytes(Path.Combine(root, Trip, "DSC_0001.NEF"), [0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00]);
        WritePicture(Path.Combine(root, "Downloads", "Screenshot_20240302-101500.png"), 300, 600, SKEncodedImageFormat.Png);
        WritePicture(Path.Combine(root, "Downloads", "scan.png"), 200, 200, SKEncodedImageFormat.Png);
        File.WriteAllBytes(Path.Combine(root, "Downloads", "winken.gif"), TwoFrameGif);
        await TestData.OpenFolderAsync(root);

        var types = ExploreService.Explore().Types;
        Assert.Equal([("videos", 1), ("screenshots", 1), ("panoramas", 1), ("live", 1), ("animated", 1), ("raw", 1), ("nodate", 2), ("noplace", 5)],
            types.Select(card => (card.Scope.Kind, card.Count)));
        Assert.Equal(["Videos", "Bildschirmfotos", "Panoramen", "Live Photos", "Animationen", "RAW-Fotos", "Ohne Datum", "Ohne Ort"], types.Select(card => card.Title));
        Assert.Equal(["IMG_0001.JPG"], Names(new ExploreScope("live")));
        Assert.Equal(["Screenshot_20240302-101500.png"], Names(new ExploreScope("screenshots")));
        Assert.Equal(["winken.gif"], Names(new ExploreScope("animated")));
        Assert.Equal(["scan.png", "winken.gif"], Names(new ExploreScope("nodate")));
        Assert.Equal(["Panorama.jpg"], Names(new ExploreScope("panoramas")));
        Assert.Equal(["DSC_0001.NEF", "IMG_0001.JPG", "Panorama.jpg", "scan.png", "winken.gif"], Names(new ExploreScope("noplace")));
        Assert.Equal(PhotoTraits.Screenshot, TestData.Photo("Screenshot_20240302-101500.png").Traits);
        Assert.Equal(PhotoTraits.Animated | PhotoTraits.Undated, TestData.Photo("winken.gif").Traits);
    }

    [MagickFact]
    public async Task A_selfie_is_a_photo_of_the_front_camera()
    {
        var root = _data.Samples();
        using (var image = new MagickImage(ImageEncoder.Jpeg(new SKBitmap(300, 400), 88)))
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Make, "Apple");
            exif.SetValue(ExifTag.Model, "iPhone 15 Pro");
            exif.SetValue(ExifTag.LensModel, "iPhone 15 Pro front camera 2.69mm f/1.9");
            exif.SetValue(ExifTag.DateTimeOriginal, "2026:03:08 12:00:00");
            image.SetProfile(exif);
            image.Write(Path.Combine(root, "2026", "2026.03.08 Städtetrip Lissabon", "IMG_9001.JPG"), MagickFormat.Jpeg);
        }

        await TestData.OpenFolderAsync(root);
        var selfies = Assert.Single(ExploreService.Explore().Types, card => card.Scope.Kind == "selfies");
        Assert.Equal((1, TestData.Photo("IMG_9001.JPG").Id), (selfies.Count, selfies.CoverPhotoId));
        Assert.Contains(ExploreService.Explore().Cameras, card => card.Title == "iPhone 15 Pro" && card.Subtitle == "Apple");
    }

    [MagickFact]
    public async Task An_index_of_before_explore_gets_its_places_at_once_and_its_types_from_one_more_read()
    {
        var root = _data.Samples();
        File.WriteAllBytes(Path.Combine(root, Summer.Replace('/', Path.DirectorySeparatorChar), "winken.gif"), TwoFrameGif);
        var library = await TestData.OpenFolderAsync(root);
        Assert.Equal(1, ExploreService.Explore().Types.Single(card => card.Scope.Kind == "animated").Count);

        // the index as a MatPhoto of schema 7 left it: no places, no types
        LibraryService.Close();
        Execute(Path.Combine(AppPaths.LibraryDirectory(library.Id), "index.db"), """
            DROP INDEX IX_Photo_Place; ALTER TABLE Photo DROP COLUMN Traits; ALTER TABLE Photo DROP COLUMN City; ALTER TABLE Photo DROP COLUMN CountryCode;
            PRAGMA user_version = 7;
            """);

        await LibraryService.OpenAsync(library.Id);
        Assert.Equal(["Hamburg", "Bad Harzburg", "Lissabon"], ExploreService.Explore().Places.Select(card => card.Title));

        // the opening reads the file without a camera again (the index wants a scan): the GIF moves again
        await WaitUntilAsync(() => ExploreService.Explore().Types.Any(card => card.Scope.Kind == "animated"));
        Assert.Equal(PhotoTraits.Animated, TestData.Photo("winken.gif").Traits); // the album names its day
        Assert.Equal(["Hamburg", "Bad Harzburg", "Lissabon"], ExploreService.Explore().Places.Select(card => card.Title));
    }

    [Fact]
    public async Task A_matphoto_library_is_explored_from_its_answers()
    {
        var server = new FakeMatPhoto();
        server.AddPhoto("4", "2024/2024.07.14 Sommer am See", "IMG_2052.JPG", new DateTime(2024, 7, 14, 16, 5, 12), media => media with { Latitude = 53.55, Longitude = 10.0 });
        server.AddPhoto("5", "2024/2024.07.14 Sommer am See", "IMG_2060.JPG", new DateTime(2024, 7, 14, 20, 48, 2), media => media with { Latitude = 53.55, Longitude = 10.0 });
        server.AddPhoto("6", "Bildschirmfotos", "Screenshot_20250101-090000.png", new DateTime(2025, 1, 1, 9, 0, 0),
            media => media with { CameraMake = null, CameraModel = null, Width = 1170, Height = 2532 });
        server.AddPhoto("7", "2025/2025.05.03 Wanderung im Harz", "PANO_0001.JPG", new DateTime(2025, 5, 3, 12, 0, 0), media => media with { Width = 9000, Height = 3000 });
        Core.Sources.MatPhotoClient.HandlerFactory = () => server;
        var library = LibraryService.Save(new LibraryInput
        {
            Name = "Familie", Kind = LibraryKind.MatPhoto, ServerUrl = "https://photo.example.com", RemoteLibraryId = FakeMatPhoto.LibraryId,
            AccountName = "anna@example.com", Token = FakeMatPhoto.Token,
        });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();

        var explore = ExploreService.Explore();
        var hamburg = Assert.Single(explore.Places);
        Assert.Equal(("Hamburg", 2, TestData.Photo("IMG_2060.JPG").Id), (hamburg.Title, hamburg.Count, hamburg.CoverPhotoId));
        Assert.Equal([("screenshots", 1), ("panoramas", 1), ("noplace", 4)], explore.Types.Select(card => (card.Scope.Kind, card.Count)));
        Assert.Equal([("Canon EOS R6", 6)], explore.Cameras.Select(card => (card.Title, card.Count)));
        Assert.Equal([("2025", 3), ("2024", 4)], explore.Years.Select(card => (card.Title, card.Count)));
        Assert.Equal(["Screenshot_20250101-090000.png"], Names(new ExploreScope("screenshots")));
    }

    [Fact]
    public void A_scope_reads_and_writes_matphotos_texts()
    {
        Assert.Equal(new ExploreScope("place", "DE/Hamburg"), ExploreScope.Parse("place:DE/Hamburg"));
        Assert.Equal(("DE", "Hamburg"), ExploreScope.Parse("place:de/Hamburg")!.PlaceParts);
        Assert.Equal(("PT", (string?)null), ExploreScope.Parse("place:PT")!.PlaceParts);
        Assert.Equal(ExploreScope.ForCamera("Canon EOS R6"), ExploreScope.Parse("camera:Canon EOS R6"));
        Assert.Equal(2024, ExploreScope.Parse("year:2024")!.YearValue);
        Assert.Equal(new ExploreScope("nodate"), ExploreScope.Parse("nodate"));
        Assert.Equal(["place:DE/Hamburg", "camera:Canon EOS R6", "year:2024", "live"],
            new[] { ExploreScope.ForPlace("DE", "Hamburg"), ExploreScope.ForCamera("Canon EOS R6"), ExploreScope.ForYear(2024), new ExploreScope("live") }.Select(scope => scope.ToString()));
        Assert.Null(ExploreScope.Parse("year:12"));
        Assert.Null(ExploreScope.Parse("album:4"));
        Assert.Null(ExploreScope.Parse("live:1"));
        Assert.Null(ExploreScope.Parse("place:1"));
    }

    private static IReadOnlyList<PhotoRecord> Photos(ExploreScope scope) =>
        CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Explore, Explore = scope }).Items;

    private static List<string> Names(ExploreScope scope) => [.. Photos(scope).Select(photo => photo.FileName).Order(StringComparer.Ordinal)];

    private static void WritePicture(string path, int width, int height, SKEncodedImageFormat format)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(new SKColor(0x3A, 0x86, 0xD8));
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        File.WriteAllBytes(path, data.ToArray());
    }

    private static void Execute(string database, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "waited too long");
            await Task.Delay(50);
        }
    }
}

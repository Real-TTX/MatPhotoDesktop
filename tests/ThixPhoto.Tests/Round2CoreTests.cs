using Microsoft.Data.Sqlite;
using SkiaSharp;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Imaging;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Sources;

namespace ThixPhoto.Tests;

/// <summary>
/// The second round of the update's checks: a sidecar that cannot be read keeps the index, reading the sidecars again is no change of the photos, MatPhoto keeps
/// what the index does not know and is not asked to update for a development that develops nothing, the noise reduction of a crop, one picture per RAW for what
/// is edited and exported, and Lightroom's colour noise reduction of 25 as the zero line.
/// </summary>
public sealed class Round2CoreTests : IDisposable
{
    private const string Album = "2024/2024.07.14 Sommer am See";

    /// <summary>What Lightroom keeps in a sidecar beyond its basic panel (and a property ThixPhoto does not know).</summary>
    private const string LightroomValues = """crs:Exposure2012="+0.50" crs:Texture="+30" crs:SplitToningShadowHue="210" crs:SplitToningShadowSaturation="25" crs:LuminanceSmoothing="20" crs:ToneCurveName2012="Linear" """;

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task A_sidecar_that_cannot_be_read_while_the_sidecars_are_read_again_keeps_the_index_and_is_read_at_the_next_scan()
    {
        var root = LightroomLibrary();
        var library = await TestData.OpenFolderAsync(root);
        var developed = DevelopService.Get(TestData.Photo("IMG_0001.JPG").Id);
        LibraryService.Close();
        Execute(Index(library), "UPDATE Photo SET Develop = '{\"exposure\":0.5}' WHERE FileName = 'IMG_0001.JPG'; PRAGMA user_version = 1;");

        // another program holds the sidecar (Lightroom, a sync client, a virus scanner)
        var sidecar = SidecarOf(root, "IMG_0001.JPG");
        using (new FileStream(sidecar, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await LibraryService.OpenAsync(library.Id);
            await LibraryService.ScanAsync();

            var photo = TestData.Photo("IMG_0001.JPG");
            Assert.Equal((3, "Familie"), (photo.Marks.Rating, photo.Marks.Keywords.Single()));
            Assert.Equal(new DevelopSettings { Exposure = 0.5 }, DevelopService.Get(photo.Id));

            // read again at the next scan by itself, not with every other sidecar of the library
            Assert.True(photo.SidecarUnread);
            Assert.False(LibraryService.Session!.Store.DevelopOutdated);

            // the photo view does not start from nothing
            await Assert.ThrowsAsync<IOException>(() => DevelopService.GetAsync(photo.Id));
        }

        await LibraryService.ScanAsync();
        var read = TestData.Photo("IMG_0001.JPG");
        Assert.Equal((3, "Familie"), (read.Marks.Rating, read.Marks.Keywords.Single()));
        Assert.Equal(developed, DevelopService.Get(read.Id));
        Assert.False(read.SidecarUnread);
    }

    [Fact]
    public async Task A_sidecar_changed_by_another_program_that_cannot_be_read_yet_keeps_the_index_until_it_can()
    {
        var root = LightroomLibrary();
        await TestData.OpenFolderAsync(root);
        var sidecar = SidecarOf(root, "IMG_0001.JPG");
        WriteSidecar(sidecar, """xmp:Rating="5" """ + LightroomValues, keyword: "Urlaub");
        File.SetLastWriteTimeUtc(sidecar, DateTime.UtcNow.AddMinutes(1));

        using (new FileStream(sidecar, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = await LibraryService.ScanAsync();
            Assert.Equal(1, result.Failed);
            var photo = TestData.Photo("IMG_0001.JPG");
            Assert.Equal((3, "Familie", 30.0), (photo.Marks.Rating, photo.Marks.Keywords.Single(), DevelopService.Get(photo.Id).Texture));
        }

        await LibraryService.ScanAsync();
        var read = TestData.Photo("IMG_0001.JPG");
        Assert.Equal((5, "Urlaub", 30.0), (read.Marks.Rating, read.Marks.Keywords.Single(), DevelopService.Get(read.Id).Texture));
    }

    [Fact]
    public async Task Reading_the_sidecars_again_after_the_update_is_no_change_of_the_photos()
    {
        var root = LightroomLibrary();
        var library = await TestData.OpenFolderAsync(root);
        var developed = DevelopService.Get(TestData.Photo("IMG_0001.JPG").Id);
        LibraryService.Close();
        Execute(Index(library), "UPDATE Photo SET Develop = '{\"exposure\":0.5}', ChangeDate = 1000 WHERE FileName = 'IMG_0001.JPG'; PRAGMA user_version = 1;");

        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();

        Assert.False(LibraryService.Session!.Store.DevelopOutdated);
        Assert.Equal(developed, DevelopService.Get(TestData.Photo("IMG_0001.JPG").Id));
        Assert.Equal(1000L, Scalar(Index(library), "SELECT ChangeDate FROM Photo WHERE FileName = 'IMG_0001.JPG'"));
    }

    [Fact]
    public async Task A_change_sent_to_matphoto_keeps_what_the_index_does_not_know_yet()
    {
        var server = await OpenMatPhotoAsync();
        var lightroom = new DevelopSettings { Exposure = 0.5, Sharpness = 40, Texture = 30, ShadowHue = 210, ShadowSaturation = 25, ColorNoiseReduction = 25 };
        var record = new DevelopSettings { Exposure = 0.5, Sharpness = 40 };
        server.Stale("1", lightroom, record);
        server.Stale("2", lightroom, record);
        await LibraryService.ScanAsync();
        var first = TestData.Photo("IMG_2041.JPG");
        Assert.Equal(record, DevelopService.Get(first.Id));

        // from the grid: the turn goes onto what MatPhoto has, and the index learns it
        await DevelopService.RotateAsync([first.Id], 1);
        Assert.Equal(lightroom with { Rotation = 1 }, server.Sidecar("1"));
        Assert.Equal(lightroom with { Rotation = 1 }, DevelopService.Get(first.Id));

        // from the photo view of a MatPhoto older than the call for one photo: it shows what the index had; every save puts only what was changed there on what
        // MatPhoto has
        server.WithoutOnePhoto = System.Net.HttpStatusCode.NotFound;
        var second = TestData.Photo("IMG_2047.JPG");
        var shown = await DevelopService.GetAsync(second.Id);
        Assert.Equal(record, shown);
        await DevelopService.SaveAsync(second.Id, shown with { Exposure = 0.8 }, shown);
        await DevelopService.SaveAsync(second.Id, shown with { Exposure = 0.8, Contrast = 10 }, shown with { Exposure = 0.8 });
        Assert.Equal(lightroom with { Exposure = 0.8, Contrast = 10 }, server.Sidecar("2"));
        Assert.Equal(lightroom with { Exposure = 0.8, Contrast = 10 }, DevelopService.Get(second.Id));

        // what is at its default and was not changed is not sent
        Assert.All(server.DevelopBodies, body => Assert.False(body.ContainsKey("grain") || body.ContainsKey("glow") || body.ContainsKey("cropLeft")));
        Assert.Equal(["colorNoiseReduction", "contrast", "exposure", "shadowHue", "shadowSaturation", "sharpness", "texture"],
            server.DevelopBodies[^1].Select(property => property.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task An_older_matphoto_that_takes_the_body_as_the_whole_development_loses_nothing()
    {
        var server = await OpenMatPhotoAsync();
        server.Merges = false;
        var photo = TestData.Photo("IMG_2041.JPG");

        await DevelopService.SaveAsync(photo.Id, new DevelopSettings { Exposure = 0.5, Contrast = 10, CropLeft = 0.1, Rotation = 1 });
        await DevelopService.SaveAsync(photo.Id, new DevelopSettings { Exposure = 0.5, Contrast = 20, CropLeft = 0.1, Rotation = 1 });

        Assert.Equal(new DevelopSettings { Exposure = 0.5, Contrast = 20, CropLeft = 0.1, Rotation = 1 }, server.Sidecar("1"));
    }

    [Fact]
    public async Task A_development_that_develops_nothing_yet_is_no_reason_to_update_matphoto()
    {
        var server = await OpenMatPhotoAsync();
        var photo = TestData.Photo("IMG_2041.JPG");

        // the hue of a split toning before its colour, a straightening of half a thousandth of a degree: MatPhoto keeps them in the sidecar and answers none
        await DevelopService.SaveAsync(photo.Id, new DevelopSettings { ShadowHue = 200 });
        await DevelopService.SaveAsync(photo.Id, new DevelopSettings { ShadowHue = 200, Angle = 0.0005 });

        Assert.Null(server.Media("1").Develop);
        Assert.Equal(new DevelopSettings { ShadowHue = 200, Angle = 0.0005 }, server.Sidecar("1"));

        // a MatPhoto that does not know a tool still says so
        server.KnowsEveryTool = false;
        var error = await Assert.ThrowsAsync<BusinessException>(() => DevelopService.SaveAsync(photo.Id, new DevelopSettings { Exposure = 0.3, GoldenHour = 60 }));
        Assert.Contains("MatPhoto aktualisieren", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_noise_reduction_of_a_cropped_photo_is_as_strong_as_of_the_whole_photo()
    {
        using var noisy = Noise(2000, 1500);
        var smoothing = new DevelopSettings { NoiseReduction = 60, ColorNoiseReduction = 70 };

        using var whole = DevelopEngine.Render(noisy, smoothing);
        using var cropped = DevelopEngine.Render(noisy, smoothing with { CropLeft = 0.25, CropTop = 0.25, CropRight = 0.75, CropBottom = 0.75 });

        // away from the edges the crop cut (there the blur has other neighbours) the pixels are the same
        Assert.Equal((1000, 750), (cropped.Width, cropped.Height));
        var worst = 0;
        for (var y = 40; y < cropped.Height - 40; y += 3)
        {
            for (var x = 40; x < cropped.Width - 40; x += 3)
            {
                var part = cropped.GetPixel(x, y);
                var all = whole.GetPixel(x + 500, y + 375);
                worst = Math.Max(worst, Math.Max(Math.Abs(part.Red - all.Red), Math.Max(Math.Abs(part.Green - all.Green), Math.Abs(part.Blue - all.Blue))));
            }
        }

        Assert.True(worst <= 1, $"the crop is smoothed differently (up to {worst} steps)");
    }

    [Fact]
    public void A_raw_is_edited_and_exported_from_one_picture_only_thumbnails_take_a_smaller_jpeg()
    {
        // a Sony ARW: a JPEG of 1616 pixels in a 6000 pixel RAW – the preview is developed from the sensor data like the full size
        Assert.False(ImageDecoder.EmbeddedIsEnough(1616, ThumbnailCache.PreviewEdge, 6000));
        Assert.False(ImageDecoder.EmbeddedIsEnough(1616, 0, 6000));
        Assert.False(ImageDecoder.EmbeddedIsEnough(3000, ThumbnailCache.PreviewEdge, 6000), "large enough for the preview, not for the full size: one picture");
        Assert.False(ImageDecoder.EmbeddedIsEnough(3000, 3 * ThumbnailCache.PreviewEdge, 6000), "the preview of a crop");

        // a Canon CR2 carries its full size: the camera's JPEG for all
        Assert.True(ImageDecoder.EmbeddedIsEnough(5472, ThumbnailCache.PreviewEdge, 5496));
        Assert.True(ImageDecoder.EmbeddedIsEnough(5472, 0, 5496));

        // thumbnails, also of a crop, keep the camera's colours
        Assert.True(ImageDecoder.EmbeddedIsEnough(1616, ThumbnailCache.ThumbnailEdge, 6000));
        Assert.True(ImageDecoder.EmbeddedIsEnough(1616, 3 * ThumbnailCache.ThumbnailEdge, 6000));
    }

    [Fact]
    public void Lightrooms_colour_noise_reduction_of_25_is_the_zero_line_of_the_engine_and_the_stamp()
    {
        using var noisy = Noise(1600, 1200);
        var exposure = new DevelopSettings { Exposure = 0.5 };
        using var plain = DevelopEngine.Render(noisy, exposure);
        foreach (var below in new[] { 10.0, 25.0 })
        {
            var settings = exposure with { ColorNoiseReduction = below };
            using var developed = DevelopEngine.Render(noisy, settings);
            Assert.Equal(plain.Bytes, developed.Bytes);
            Assert.Equal(exposure.Stamp(), settings.Stamp());
            Assert.False(settings.HasCreativeTone);
        }

        // above it: removed, and a thumbnail of 25 is not the one of 26
        using var reduced = DevelopEngine.Render(noisy, exposure with { ColorNoiseReduction = 30 });
        Assert.NotEqual(plain.Bytes, reduced.Bytes);
        var above = exposure with { ColorNoiseReduction = 26 };
        Assert.NotEqual(exposure.Stamp(), above.Stamp());
        Assert.True(above.HasCreativeTone);
        Assert.Equal(1.0, (exposure with { ColorNoiseReduction = 100 }).ColorNoiseAmount);

        // alone it develops nothing (a Lightroom RAW with its sharpening set to 0)
        var lightroom = new DevelopSettings { ColorNoiseReduction = 25 };
        Assert.True(lightroom.IsDefault);
        Assert.Equal("", lightroom.Stamp());
    }

    [Fact]
    public async Task A_colour_noise_reduction_of_25_alone_develops_nothing_but_stays_in_the_index_and_in_the_sidecar()
    {
        var root = Path.Combine(_data.Folder, "Lightroom");
        var album = Path.Combine(root, Album.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(album);
        WriteJpeg(Path.Combine(album, "IMG_0003.JPG"));
        var sidecar = SidecarOf(root, "IMG_0003.JPG");
        WriteSidecar(sidecar, """crs:ColorNoiseReduction="25" crs:ColorNoiseReductionDetail="50" """);
        await TestData.OpenFolderAsync(root);

        var photo = TestData.Photo("IMG_0003.JPG");
        Assert.Equal(("", false, 0), (photo.EditStamp, photo.IsEdited, CatalogService.Count(PhotoScope.Edited)));
        Assert.Equal(25.0, DevelopService.Get(photo.Id).ColorNoiseReduction);

        await DevelopService.SaveAsync(photo.Id, DevelopService.Get(photo.Id) with { Exposure = 0.3 });

        var text = File.ReadAllText(sidecar);
        Assert.Contains("crs:ColorNoiseReduction=\"25\"", text, StringComparison.Ordinal);
        Assert.Contains("crs:ColorNoiseReductionDetail=\"50\"", text, StringComparison.Ordinal);
        Assert.Equal(1, CatalogService.Count(PhotoScope.Edited));
    }

    /// <summary>An album with a photo an older ThixPhoto rated (its sidecar keeps Lightroom's values) and one without a sidecar.</summary>
    private string LightroomLibrary()
    {
        var root = Path.Combine(_data.Folder, "Lightroom");
        var album = Path.Combine(root, Album.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(album);
        WriteJpeg(Path.Combine(album, "IMG_0001.JPG"));
        WriteJpeg(Path.Combine(album, "IMG_0002.JPG"));
        WriteSidecar(LibraryLayout.SidecarOf(Path.Combine(album, "IMG_0001.JPG")), """xmp:Rating="3" """ + LightroomValues, keyword: "Familie");
        return root;
    }

    private static string SidecarOf(string root, string fileName) =>
        LibraryLayout.SidecarOf(Path.Combine(root, Album.Replace('/', Path.DirectorySeparatorChar), fileName));

    private static string Index(Library library) => Path.Combine(AppPaths.LibraryDirectory(library.Id), "index.db");

    private static async Task<FakeMatPhoto> OpenMatPhotoAsync()
    {
        var server = new FakeMatPhoto();
        MatPhotoClient.HandlerFactory = () => server;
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

    private static SqliteConnection Connect(string database)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private static void Execute(string database, string sql)
    {
        using var connection = Connect(database);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static long Scalar(string database, string sql)
    {
        using var connection = Connect(database);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void WriteSidecar(string path, string attributes, string? keyword = null) => File.WriteAllText(path, $"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="Adobe XMP Core 7.0">
         <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
          <rdf:Description rdf:about="" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {attributes}>
           {(keyword is null ? "" : $"<dc:subject><rdf:Bag><rdf:li>{keyword}</rdf:li></rdf:Bag></dc:subject>")}
          </rdf:Description>
         </rdf:RDF>
        </x:xmpmeta>
        """);

    private static void WriteJpeg(string path)
    {
        using var bitmap = new SKBitmap(90, 60);
        bitmap.Erase(new SKColor(90, 140, 200));
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 85);
        File.WriteAllBytes(path, data.ToArray());
    }

    private static SKBitmap Noise(int width, int height)
    {
        var random = new Random(7);
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, new SKColor((byte)random.Next(60, 200), (byte)random.Next(60, 200), (byte)random.Next(60, 200)));
            }
        }

        return bitmap;
    }
}

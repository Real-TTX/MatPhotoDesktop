using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Imaging;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Sources;

namespace MatPhoto.Tests;

/// <summary>
/// What an index, a sidecar and a thumbnail of an older MatPhoto become: every sidecar is read again once (Lightroom's texture, split toning and noise
/// reduction were other programs' then), a star never writes the index's development over the file's, the stamps of developments change only where the
/// picture changed, MatPhoto keeps what it says it keeps, the crop is kept as the file keeps it, a copy is found like its original, a RAW at full size is the
/// sensor's and the size of a photo comes from its pixels.
/// </summary>
public sealed class UpgradeTests : IDisposable
{
    private const string Album = "2024/2024.07.14 Sommer am See";

    /// <summary>What Lightroom keeps in a sidecar beyond its basic panel (and a property MatPhoto does not know).</summary>
    private const string LightroomValues = """crs:Exposure2012="+0.50" crs:Texture="+30" crs:SplitToningShadowHue="210" crs:SplitToningShadowSaturation="25" crs:LuminanceSmoothing="20" crs:ToneCurveName2012="Linear" """;

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task An_index_of_an_older_matphoto_reads_every_sidecar_again_once_at_the_start()
    {
        var root = LightroomLibrary();
        var library = await TestData.OpenFolderAsync(root);
        var developed = DevelopService.Get(TestData.Photo("IMG_0001.JPG").Id);
        Assert.Equal((30.0, 210.0, 25.0, 20.0), (developed.Texture, developed.ShadowHue, developed.ShadowSaturation, developed.NoiseReduction));
        var plain = TestData.Photo("IMG_0002.JPG");

        // the index as the MatPhoto before read it: Lightroom's values were not its own then
        LibraryService.Close();
        Execute(Path.Combine(AppPaths.LibraryDirectory(library.Id), "index.db"),
            "UPDATE Photo SET Develop = '{\"exposure\":0.5}', EditStamp = 'stale' WHERE FileName = 'IMG_0001.JPG'; PRAGMA user_version = 1;");

        await LibraryService.OpenAsync(library.Id);

        // without "scan on start": the watch scans at once
        await WaitUntilAsync(() => LibraryService.Session?.Store.DevelopOutdated == false);
        var photo = TestData.Photo("IMG_0001.JPG");
        Assert.Equal(developed, DevelopService.Get(photo.Id));
        Assert.Equal(developed.Stamp(), photo.EditStamp);
        Assert.Equal(plain.EditStamp, TestData.Photo("IMG_0002.JPG").EditStamp);

        LibraryService.Close();
        await LibraryService.OpenAsync(library.Id);
        Assert.False(LibraryService.Session!.Store.DevelopOutdated, "once");
    }

    [Fact]
    public void The_upgraded_index_makes_the_stamps_again_and_asks_for_the_sidecars_once()
    {
        var path = Path.Combine(_data.Folder, "index.db");
        var clarity = new DevelopSettings { Clarity = 30 };
        var exposure = new DevelopSettings { Exposure = 0.5 };
        using (var store = new CatalogStore(path))
        {
            store.Upsert([(Record("IMG_1.JPG"), clarity, 5), (Record("IMG_2.JPG"), exposure, 5), (Record("IMG_3.JPG"), DevelopSettings.Default, 0)]);
            Assert.False(store.DevelopOutdated, "a new index reads everything anyway");
        }

        Execute(path, $"UPDATE Photo SET EditStamp = '{OldStamp(clarity)}' WHERE FileName = 'IMG_1.JPG'; PRAGMA user_version = 1;");

        using (var store = new CatalogStore(path))
        {
            Assert.True(store.DevelopOutdated);
            Assert.Equal(clarity.Stamp(), store.FindByPath($"{Album}/IMG_1.JPG")!.EditStamp);
            Assert.NotEqual(OldStamp(clarity), clarity.Stamp());
            Assert.Equal(OldStamp(exposure), store.FindByPath($"{Album}/IMG_2.JPG")!.EditStamp);
            Assert.Equal("", store.FindByPath($"{Album}/IMG_3.JPG")!.EditStamp);
            store.DevelopRead();
        }

        using (var store = new CatalogStore(path))
        {
            Assert.False(store.DevelopOutdated);
        }
    }

    [Fact]
    public void The_towns_of_the_photos_are_found_again_when_the_data_of_the_towns_changed()
    {
        var path = Path.Combine(_data.Folder, "index.db");
        using (var store = new CatalogStore(path))
        {
            store.Upsert(
            [
                (Record("IMG_1.JPG") with { Latitude = 47.4268, Longitude = 12.8480 }, DevelopSettings.Default, 0),
                (Record("IMG_2.JPG") with { Latitude = 38.71, Longitude = -9.14 }, DevelopSettings.Default, 0),
                (Record("IMG_3.JPG"), DevelopSettings.Default, 0),
            ]);
        }

        (string?, string?)[] found = [("AT", "Saalfelden am Steinernen Meer"), ("PT", "Lisbon"), (null, null)];
        Assert.Equal(found, Places(path));
        Assert.Equal(GeoPlaces.DataStamp, State(path, "geo-data"));

        // the index as other data left it – a town these data do not have (Saalfelden's photo under Bad Reichenhall, as GeoNames' dump of 16.12.2026 had it), a
        // town of a name they do not know: the towns are found again once, with these data
        Execute(path, "UPDATE Photo SET City = 'Bad Reichenhall', CountryCode = 'DE' WHERE FileName = 'IMG_1.JPG'; UPDATE Photo SET City = 'Lisboa' WHERE FileName = 'IMG_2.JPG'; UPDATE State SET Value = 'other' WHERE Key = 'geo-data';");
        using (new CatalogStore(path))
        {
        }

        Assert.Equal(found, Places(path));
        Assert.Equal(GeoPlaces.DataStamp, State(path, "geo-data"));

        // the same data: nothing is found again
        Execute(path, "UPDATE Photo SET City = 'Lisboa' WHERE FileName = 'IMG_2.JPG'");
        using (new CatalogStore(path))
        {
        }

        Assert.Equal("Lisboa", Places(path)[1].City);

        // an index of before the stamp was made with the towns of 4.12.2026 – the towns of these data: tools/geonames.js keeps them (with --renew this stamp changes,
        // and every index finds its towns again)
        Assert.Equal("220805f4f81aa7bc", GeoPlaces.DataStamp);
        Execute(path, "DELETE FROM State WHERE Key = 'geo-data'");
        using (new CatalogStore(path))
        {
        }

        Assert.Equal(("Lisboa", GeoPlaces.DataStamp), (Places(path)[1].City, State(path, "geo-data")));
    }

    [Fact]
    public async Task A_star_keeps_the_development_of_the_sidecar_that_the_index_does_not_know()
    {
        var root = LightroomLibrary();
        await TestData.OpenFolderAsync(root);
        var photo = TestData.Photo("IMG_0001.JPG");
        var store = LibraryService.Session!.Store;
        store.UpdateMarks([(photo.Id, photo.Marks, new DevelopSettings { Exposure = 0.5 }, store.FileStates()[photo.Path].SidecarModified)]);

        await CatalogService.SetRatingAsync([photo.Id], 4);

        var sidecar = LibraryLayout.SidecarOf(Path.Combine(root, photo.Path.Replace('/', Path.DirectorySeparatorChar)));
        var text = File.ReadAllText(sidecar);
        foreach (var expected in new[] { "xmp:Rating=\"4\"", "crs:Texture=\"+30\"", "crs:SplitToningShadowHue=\"210\"", "crs:LuminanceSmoothing=\"20\"", "crs:ToneCurveName2012=\"Linear\"" })
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }

        Assert.Equal(30, DevelopService.Get(photo.Id).Texture);
    }

    [Fact]
    public async Task While_the_index_is_outdated_the_development_is_read_from_the_sidecar_and_a_change_keeps_lightrooms_values()
    {
        var root = LightroomLibrary();
        await TestData.OpenFolderAsync(root);
        var photo = TestData.Photo("IMG_0001.JPG");
        var store = LibraryService.Session!.Store;

        // the index as an older MatPhoto read it, until the first scan reads the sidecars again
        store.UpdateMarks([(photo.Id, photo.Marks, new DevelopSettings { Exposure = 0.5 }, store.FileStates()[photo.Path].SidecarModified)]);
        store.SetState("develop-outdated", "1");
        Assert.True(store.DevelopOutdated);

        // the photo view opens with what the file has; a slider moved there keeps the rest of it
        var shown = await DevelopService.GetAsync(photo.Id);
        Assert.Equal((0.5, 30.0, 210.0, 20.0), (shown.Exposure, shown.Texture, shown.ShadowHue, shown.NoiseReduction));
        await DevelopService.SaveAsync(photo.Id, shown with { Exposure = 0.8 });
        var file = XmpSidecar.Read(Path.Combine(root, photo.Path.Replace('/', Path.DirectorySeparatorChar)))!.Develop;
        Assert.Equal((0.8, 30.0, 210.0, 20.0), (file.Exposure, file.Texture, file.ShadowHue, file.NoiseReduction));

        // a change from the grid starts from the file too
        store.UpdateMarks([(photo.Id, photo.Marks, new DevelopSettings { Exposure = 0.8 }, store.FileStates()[photo.Path].SidecarModified)]);
        await DevelopService.RotateAsync([photo.Id], 1);
        file = XmpSidecar.Read(Path.Combine(root, photo.Path.Replace('/', Path.DirectorySeparatorChar)))!.Develop;
        Assert.Equal((1, 30.0, 20.0), (file.Rotation, file.Texture, file.NoiseReduction));
    }

    [Fact]
    public async Task Matphoto_gets_the_development_only_when_it_changed_and_never_with_a_star()
    {
        var server = await OpenMatPhotoAsync();
        var photo = TestData.Photo("IMG_2041.JPG");
        var develop = new DevelopSettings { Exposure = 0.7, Texture = 20 };
        await DevelopService.SaveAsync(photo.Id, develop);
        Assert.Equal(1, DevelopPuts(server));

        // the index knows less than MatPhoto (as an older MatPhoto read it)
        Forget(photo);
        await CatalogService.SetRatingAsync([photo.Id], 2);
        Assert.Equal(1, DevelopPuts(server));
        Assert.Equal((2, 20.0), (server.Media("1").Marks!.Rating, server.Media("1").Develop!.Texture));
        Assert.Equal(develop, DevelopService.Get(photo.Id));

        Forget(photo);
        await DevelopService.SaveAsync(photo.Id, develop);
        Assert.Equal(1, DevelopPuts(server));
        Assert.Equal(develop, DevelopService.Get(photo.Id));
    }

    [Fact]
    public async Task A_matphoto_that_does_not_know_a_tool_yet_says_so_and_the_index_keeps_what_it_stored()
    {
        var server = await OpenMatPhotoAsync();
        server.KnowsEveryTool = false;
        var photo = TestData.Photo("IMG_2047.JPG");

        var error = await Assert.ThrowsAsync<BusinessException>(() => DevelopService.SaveAsync(photo.Id, new DevelopSettings { Exposure = 0.3, GoldenHour = 60 }));

        Assert.Contains("MatPhoto aktualisieren", error.Message, StringComparison.Ordinal);
        Assert.Equal(new DevelopSettings { Exposure = 0.3 }, DevelopService.Get(photo.Id));
        Assert.Equal(new DevelopSettings { Exposure = 0.3 }, server.Media("2").Develop);

        // what it knows is saved without a word
        await DevelopService.SaveAsync(photo.Id, new DevelopSettings { Exposure = 0.5, Contrast = 10 });
        Assert.Equal(new DevelopSettings { Exposure = 0.5, Contrast = 10 }, DevelopService.Get(photo.Id));
    }

    [Fact]
    public async Task The_crop_and_the_straightening_are_kept_as_the_sidecar_and_matphoto_keep_them()
    {
        var valid = DevelopService.Validate(new DevelopSettings { Angle = 1.234567891, CropLeft = 0.1234567891, CropTop = 0.05, CropRight = 0.9000000000000001, CropBottom = 0.95 });
        Assert.Equal((1.23457, 0.12346, 0.9), (valid.Angle, valid.CropLeft, valid.CropRight));
        Assert.Equal(valid, DevelopService.Validate(valid));

        var root = LightroomLibrary();
        await TestData.OpenFolderAsync(root);
        var photo = TestData.Photo("IMG_0002.JPG");
        await DevelopService.SaveAsync(photo.Id, new DevelopSettings { Angle = 1.234567891, CropLeft = 0.1234567891, CropRight = 0.8765432109 });

        var file = XmpSidecar.Read(Path.Combine(root, photo.Path.Replace('/', Path.DirectorySeparatorChar)))!.Develop;
        Assert.Equal(file, DevelopService.Get(photo.Id));
        Assert.Equal(file.Stamp(), TestData.Photo("IMG_0002.JPG").EditStamp);
    }

    [Fact]
    public void Lightrooms_colour_noise_reduction_of_a_raw_is_the_zero_line_it_is_read_as_it_is_and_keeps_the_stamp()
    {
        var folder = Path.Combine(_data.Folder, "raw");
        Directory.CreateDirectory(folder);
        var raw = Path.Combine(folder, "IMG_0001.CR2");
        WriteSidecar(LibraryLayout.AdobeSidecarOf(raw),
            """crs:Exposure2012="+0.35" crs:Sharpness="40" crs:ColorNoiseReduction="25" crs:ColorNoiseReductionDetail="50" crs:LuminanceSmoothing="0" """);

        var develop = XmpSidecar.Read(raw)!.Develop;

        Assert.Equal(DevelopSettings.AdobeRawColorNoiseReduction, develop.ColorNoiseReduction);
        var before = develop with { ColorNoiseReduction = 0 };
        Assert.Equal(OldStamp(before), develop.Stamp());
        Assert.Equal(before.Stamp(), develop.Stamp());
        Assert.NotEqual(develop.Stamp(), (develop with { ColorNoiseReduction = 30 }).Stamp());
        Assert.Equal((develop with { Grain = 10 }).Stamp(), (before with { Grain = 10 }).Stamp());

        // big enough for the radius of the colour noise reduction (it scales with the size of the picture): 25 develops like 0, above it removes colour noise
        using var noisy = Noise(800, 600);
        using var lightroom = DevelopEngine.Render(noisy, develop);
        using var none = DevelopEngine.Render(noisy, before);
        using var more = DevelopEngine.Render(noisy, develop with { ColorNoiseReduction = 60 });
        Assert.Equal(none.Bytes, lightroom.Bytes);
        Assert.NotEqual(none.Bytes, more.Bytes);
    }

    [Fact]
    public void The_stamps_change_once_where_the_padded_blur_changed_the_picture()
    {
        // sharpening too: its radius at the size of a thumbnail drew no frame (the previews of this computer are made again)
        DevelopSettings[] unchanged =
        [
            new() { Exposure = 0.5 }, new() { Sharpness = 40 }, new() { Rotation = 1, CropLeft = 0.1 }, new() { Vignette = -20, Grayscale = true },
            new() { ShadowHue = 220, ShadowSaturation = 30 }, new() { Sky = 40, GoldenHour = 20 },
        ];
        foreach (var develop in unchanged)
        {
            Assert.Equal(OldStamp(develop), develop.Stamp());
        }

        DevelopSettings[] changed =
        [
            new() { Clarity = 30 }, new() { Dehaze = 20 }, new() { Texture = 20 }, new() { Glow = 10 }, new() { NoiseReduction = 20 },
            new() { ColorNoiseReduction = 30 }, new() { Sharpness = 40, Clarity = 10 },

            // and where the engine's grain and foliage changed
            new() { Grain = 20, Sky = 40 }, new() { Foliage = 30 },
        ];
        foreach (var develop in changed)
        {
            Assert.NotEqual(OldStamp(develop), develop.Stamp());
        }
    }

    [Fact]
    public async Task A_copy_is_found_like_its_original_but_is_no_favourite()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var id = TestData.Photo("IMG_2052.JPG").Id;
        await CatalogService.SetRatingAsync([id], 4);
        await CatalogService.SetLabelAsync([id], ColorLabel.Blue);
        await CatalogService.AddKeywordAsync([id], "Familie|Julius");
        await CatalogService.SetDescriptionAsync([id], "Am Steg", "Julius springt in den See.", "Anna", "© Anna", onlyFilled: false);
        await CatalogService.SetFlagAsync([id], PhotoFlag.Pick);
        var marks = TestData.Photo("IMG_2052.JPG").Marks;
        var favourites = CatalogService.Count(PhotoScope.Favorites);

        var copy = await ExportService.SaveCopyAsync(id);

        Assert.Equal(marks with { Flag = PhotoFlag.None }, copy.Marks);
        Assert.Equal(marks with { Flag = PhotoFlag.None }, XmpSidecar.Read(Path.Combine(folder, copy.Path.Replace('/', Path.DirectorySeparatorChar)))!.Marks);
        Assert.True(DevelopService.Get(copy.Id).IsDefault);
        Assert.Equal(favourites, CatalogService.Count(PhotoScope.Favorites));
    }

    [Fact]
    public void A_raw_at_full_size_takes_the_cameras_jpeg_only_when_it_is_about_as_large_as_the_sensor()
    {
        Assert.False(ImageDecoder.EmbeddedIsEnough(1616, 0, 6000), "a Sony ARW: 1616 pixels of 6000");
        Assert.False(ImageDecoder.EmbeddedIsEnough(1920, 0, 6240), "a Fujifilm RAF");
        Assert.True(ImageDecoder.EmbeddedIsEnough(5472, 0, 5496), "a Canon CR2 carries its full size");
        Assert.True(ImageDecoder.EmbeddedIsEnough(1616, 0, 0), "the sensor not known: as before");
        Assert.False(ImageDecoder.EmbeddedIsEnough(1200, 0, 0));
        Assert.True(ImageDecoder.EmbeddedIsEnough(1616, ThumbnailCache.PreviewEdge, 0), "a preview takes the camera's colours");
        Assert.True(ImageDecoder.EmbeddedIsEnough(500, ThumbnailCache.ThumbnailEdge, 0));
        Assert.False(ImageDecoder.EmbeddedIsEnough(160, ThumbnailCache.ThumbnailEdge, 0));
    }

    [Fact]
    public async Task The_size_of_a_photo_comes_from_its_pixels_upright_and_corrects_the_index()
    {
        var root = Path.Combine(_data.Folder, "Größen");
        var album = Path.Combine(root, "2024", "2024.07.14 Sommer am See");
        Directory.CreateDirectory(album);
        using (var square = new SKBitmap(120, 120))
        {
            square.Erase(new SKColor(200, 120, 60));
            using var data = square.Encode(SKEncodedImageFormat.Webp, 90);
            File.WriteAllBytes(Path.Combine(album, "square.webp"), data.ToArray());
        }

        WriteJpeg(Path.Combine(album, "turned.jpg"), 90, 60, orientation: 6);
        await TestData.OpenFolderAsync(root);

        var webp = TestData.Photo("square.webp");
        Assert.Equal((0, 0), (webp.Width, webp.Height));
        Assert.Equal((120, 120), await ThumbnailService.GetPixelSizeAsync(webp));
        Assert.Equal((120, 120), (TestData.Photo("square.webp").Width, TestData.Photo("square.webp").Height));

        var turned = TestData.Photo("turned.jpg");
        Assert.Equal((60, 90), await ThumbnailService.GetPixelSizeAsync(turned));

        // EXIF an editor left behind
        LibraryService.Session!.Store.UpdateSize(turned.Id, 3000, 2000);
        Assert.Equal((60, 90), await ThumbnailService.GetPixelSizeAsync(TestData.Photo("turned.jpg")));
        Assert.Equal((60, 90), (TestData.Photo("turned.jpg").Width, TestData.Photo("turned.jpg").Height));
    }

    /// <summary>The stamp as MatPhoto made it before the blur revision (the tools beyond the basic panel only when one is used).</summary>
    private static string OldStamp(DevelopSettings s)
    {
        if (s.IsDefault)
        {
            return "";
        }

        var text = string.Join('|', s.Exposure, s.Contrast, s.Highlights, s.Shadows, s.Whites, s.Blacks, s.Temperature, s.Tint, s.Vibrance, s.Saturation, s.Clarity,
            s.Dehaze, s.Sharpness, s.Vignette, s.Grayscale, s.Rotation, s.FlipHorizontal, s.Angle, s.CropLeft, s.CropTop, s.CropRight, s.CropBottom);
        if (s.HasCreativeTone || s.ShadowHue != 0 || s.HighlightHue != 0 || s.ToningBalance != 0)
        {
            text += "|" + string.Join('|', s.Enhance, s.Texture, s.Sky, s.GoldenHour, s.Foliage, s.Glow, s.ShadowHue, s.ShadowSaturation, s.HighlightHue,
                s.HighlightSaturation, s.ToningBalance, s.Grain, s.NoiseReduction, s.ColorNoiseReduction);
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 6).ToLowerInvariant();
    }

    /// <summary>An album with a photo an older MatPhoto rated (its sidecar keeps Lightroom's values) and one without a sidecar.</summary>
    private string LightroomLibrary()
    {
        var root = Path.Combine(_data.Folder, "Lightroom");
        var album = Path.Combine(root, Album.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(album);
        WriteJpeg(Path.Combine(album, "IMG_0001.JPG"), 90, 60);
        WriteJpeg(Path.Combine(album, "IMG_0002.JPG"), 90, 60);
        WriteSidecar(LibraryLayout.SidecarOf(Path.Combine(album, "IMG_0001.JPG")), """xmp:Rating="3" """ + LightroomValues);
        return root;
    }

    private async Task<FakeMatPhoto> OpenMatPhotoAsync()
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

    private static int DevelopPuts(FakeMatPhoto server) => server.Requests.Count(request => request.StartsWith("PUT ", StringComparison.Ordinal) && request.EndsWith("/develop", StringComparison.Ordinal));

    /// <summary>The index forgets the development of a photo (keeping its sidecar time, so nothing reads it again).</summary>
    private static void Forget(PhotoRecord photo)
    {
        var store = LibraryService.Session!.Store;
        store.UpdateMarks([(photo.Id, store.Find(photo.Id)!.Marks, DevelopSettings.Default, store.FileStates()[photo.Path].SidecarModified)]);
    }

    private static PhotoRecord Record(string fileName) => new()
    {
        Path = $"{Album}/{fileName}",
        AlbumPath = Album,
        FileName = fileName,
        TakenDate = new DateTime(2024, 7, 14, 10, 0, 0),
    };

    /// <summary>The country and town the index keeps of each photo, by its name.</summary>
    private static (string? Country, string? City)[] Places(string database)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT CountryCode, City FROM Photo ORDER BY FileName";
        using var reader = command.ExecuteReader();
        var places = new List<(string?, string?)>();
        while (reader.Read())
        {
            places.Add((reader.IsDBNull(0) ? null : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
        }

        return [.. places];
    }

    private static string? State(string database, string key)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM State WHERE Key = $key";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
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

    private static void WriteSidecar(string path, string attributes) => File.WriteAllText(path, $"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="Adobe XMP Core 7.0">
         <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
          <rdf:Description rdf:about="" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {attributes}/>
         </rdf:RDF>
        </x:xmpmeta>
        """);

    /// <summary>A JPEG of one colour; <paramref name="orientation"/>: the EXIF orientation it carries (6: the camera was turned to the right).</summary>
    private static void WriteJpeg(string path, int width, int height, int orientation = 1)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(new SKColor(90, 140, 200));
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 85);
        var jpeg = data.ToArray();
        if (orientation != 1)
        {
            // an APP1 segment with a TIFF header (little endian) and one entry: Orientation (0x0112), SHORT, 1
            byte[] tiff = [0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00, 0x01, 0x00, 0x12, 0x01, 0x03, 0x00, 0x01, 0x00, 0x00, 0x00, (byte)orientation, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00];
            byte[] payload = [.. "Exif\0\0"u8, .. tiff];
            var length = payload.Length + 2;
            jpeg = [.. jpeg[..2], 0xFF, 0xE1, (byte)(length >> 8), (byte)(length & 0xFF), .. payload, .. jpeg[2..]];
        }

        File.WriteAllBytes(path, jpeg);
    }

    /// <summary>Coloured noise (the same every time).</summary>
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

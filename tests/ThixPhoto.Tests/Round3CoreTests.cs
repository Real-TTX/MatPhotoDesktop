using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Sources;

namespace ThixPhoto.Tests;

/// <summary>
/// The third round of the update's checks: one sidecar that stays unreadable is read again by itself and does not keep every sidecar of the library read
/// again, a photo whose sidecar cannot be read is indexed (and a change reads its sidecar first), MatPhoto gets the whole development when it keeps none,
/// the stamps know the engine's revision of grain, foliage and noise reduction, and the pictures of MatPhoto are kept per version of the server.
/// </summary>
public sealed class Round3CoreTests : IDisposable
{
    private const string Album = "2024/2024.07.14 Sommer am See";

    /// <summary>What Lightroom keeps in a sidecar beyond its basic panel (and a property ThixPhoto does not know).</summary>
    private const string LightroomValues = """crs:Exposure2012="+0.50" crs:Texture="+30" crs:SplitToningShadowHue="210" crs:SplitToningShadowSaturation="25" crs:LuminanceSmoothing="20" crs:ToneCurveName2012="Linear" """;

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    // ---- M6: one sidecar that stays unreadable -------------------------------------------------------------------------

    [Fact]
    public async Task One_sidecar_that_stays_unreadable_after_the_update_is_read_again_by_itself_not_with_every_other()
    {
        var root = LightroomLibrary();
        var library = await TestData.OpenFolderAsync(root);
        var developed = DevelopService.Get(TestData.Photo("IMG_0001.JPG").Id);
        LibraryService.Close();
        Execute(Index(library), """
            UPDATE Photo SET Develop = '{"exposure":0.5}' WHERE FileName IN ('IMG_0001.JPG', 'IMG_0003.JPG');
            UPDATE Photo SET ChangeDate = 1000 WHERE FileName = 'IMG_0001.JPG';
            PRAGMA user_version = 1;
            """);

        // denied for good (another account's file, an offline placeholder): every other sidecar is read, the update's re-read is done
        var sidecar = SidecarOf(root, "IMG_0001.JPG");
        using (new FileStream(sidecar, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await LibraryService.OpenAsync(library.Id);
            var first = await LibraryService.ScanAsync();
            var store = LibraryService.Session!.Store;
            Assert.Equal(1, first.Failed);
            Assert.False(store.DevelopOutdated);
            Assert.Equal(developed, DevelopService.Get(TestData.Photo("IMG_0003.JPG").Id));
            var waiting = TestData.Photo("IMG_0001.JPG");
            Assert.True(waiting.SidecarUnread);
            Assert.Equal((3, "Familie", new DevelopSettings { Exposure = 0.5 }), (waiting.Marks.Rating, waiting.Marks.Keywords.Single(), DevelopService.Get(waiting.Id)));

            // the next scans read only that one: an index row of another photo that did not change is not read again
            var other = TestData.Photo("IMG_0003.JPG");
            store.UpdateReadAgain([(other.Id, other.Marks, new DevelopSettings { Exposure = 0.5 }, store.FileStates()[other.Path].SidecarModified)]);
            var second = await LibraryService.ScanAsync();
            Assert.Equal(1, second.Failed);
            Assert.Equal(new DevelopSettings { Exposure = 0.5 }, DevelopService.Get(other.Id));
            Assert.True(TestData.Photo("IMG_0001.JPG").SidecarUnread);
        }

        // as soon as it can be read: its whole development, and nobody changed the photo
        var third = await LibraryService.ScanAsync();
        Assert.Equal(0, third.Failed);
        var read = TestData.Photo("IMG_0001.JPG");
        Assert.False(read.SidecarUnread);
        Assert.Equal(developed, DevelopService.Get(read.Id));
        Assert.Equal(developed.Stamp(), read.EditStamp);
        Assert.Equal(1000L, Scalar(Index(library), "SELECT ChangeDate FROM Photo WHERE FileName = 'IMG_0001.JPG'"));
    }

    // ---- M7: a photo whose sidecar cannot be read ----------------------------------------------------------------------

    [Fact]
    public async Task A_new_photo_whose_sidecar_cannot_be_read_is_indexed_refuses_changes_and_gets_its_marks_once_it_can()
    {
        var root = LightroomLibrary();
        var sidecar = SidecarOf(root, "IMG_0001.JPG");
        var text = File.ReadAllText(sidecar);
        using (new FileStream(sidecar, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await TestData.OpenFolderAsync(root);
            var photo = TestData.Photo("IMG_0001.JPG");
            Assert.True(photo.SidecarUnread);
            Assert.Equal(PhotoMarks.Empty, photo.Marks);
            Assert.Equal(3, CatalogService.Count(PhotoScope.All));

            // nothing is written over what it says
            var marks = await Assert.ThrowsAsync<IOException>(() => CatalogService.SetRatingAsync([photo.Id], 5));
            Assert.Contains("kann gerade nicht gelesen werden", marks.Message, StringComparison.Ordinal);
            await Assert.ThrowsAsync<IOException>(() => DevelopService.SaveAsync(photo.Id, new DevelopSettings { Exposure = 1 }, DevelopSettings.Default));
            await Assert.ThrowsAsync<IOException>(() => DevelopService.RotateAsync([photo.Id], 1));

            // every scan tries it again; it stays in the library
            var again = await LibraryService.ScanAsync();
            Assert.Equal(1, again.Failed);
            Assert.True(TestData.Photo("IMG_0001.JPG").SidecarUnread);
        }

        Assert.Equal(text, File.ReadAllText(sidecar));
        await LibraryService.ScanAsync();
        var read = TestData.Photo("IMG_0001.JPG");
        Assert.False(read.SidecarUnread);
        Assert.Equal((3, "Familie"), (read.Marks.Rating, read.Marks.Keywords.Single()));
        Assert.Equal(30.0, DevelopService.Get(read.Id).Texture);
    }

    [Fact]
    public async Task A_change_of_a_photo_whose_sidecar_was_not_read_yet_starts_from_what_the_sidecar_says()
    {
        var root = LightroomLibrary();
        var rated = SidecarOf(root, "IMG_0001.JPG");
        var developed = SidecarOf(root, "IMG_0003.JPG");
        using (new FileStream(rated, FileMode.Open, FileAccess.Read, FileShare.None))
        using (new FileStream(developed, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await TestData.OpenFolderAsync(root);
        }

        // the sidecars can be read again, the next scan did not come yet
        await CatalogService.SetRatingAsync([TestData.Photo("IMG_0001.JPG").Id], 5);
        var file = XmpSidecar.Read(PhotoOf(root, "IMG_0001.JPG"))!;
        Assert.Equal((5, "Familie", 30.0), (file.Marks.Rating, file.Marks.Keywords.Single(), file.Develop.Texture));
        var photo = TestData.Photo("IMG_0001.JPG");
        Assert.Equal((5, "Familie", false), (photo.Marks.Rating, photo.Marks.Keywords.Single(), photo.SidecarUnread));

        // the photo view shows what the file says, and its change keeps the marks
        var other = TestData.Photo("IMG_0003.JPG");
        var shown = await DevelopService.GetAsync(other.Id);
        Assert.Equal(30.0, shown.Texture);
        await DevelopService.SaveAsync(other.Id, shown with { Exposure = 0.8 }, shown);
        file = XmpSidecar.Read(PhotoOf(root, "IMG_0003.JPG"))!;
        Assert.Equal((3, "Familie", 0.8, 30.0), (file.Marks.Rating, file.Marks.Keywords.Single(), file.Develop.Exposure, file.Develop.Texture));
        Assert.Equal((3, "Familie"), (TestData.Photo("IMG_0003.JPG").Marks.Rating, TestData.Photo("IMG_0003.JPG").Marks.Keywords.Single()));
    }

    [Fact]
    public async Task A_known_photo_whose_file_changed_while_its_sidecar_cannot_be_read_keeps_what_the_index_knows()
    {
        var root = LightroomLibrary();
        await TestData.OpenFolderAsync(root);
        var path = PhotoOf(root, "IMG_0001.JPG");
        WriteJpeg(path, 120, 80);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

        using (new FileStream(SidecarOf(root, "IMG_0001.JPG"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = await LibraryService.ScanAsync();
            Assert.Equal(1, result.Failed);
            var kept = TestData.Photo("IMG_0001.JPG");
            Assert.Equal((3, "Familie", 30.0), (kept.Marks.Rating, kept.Marks.Keywords.Single(), DevelopService.Get(kept.Id).Texture));
        }

        await LibraryService.ScanAsync();
        var read = TestData.Photo("IMG_0001.JPG");
        Assert.Equal((3, "Familie", 120), (read.Marks.Rating, read.Marks.Keywords.Single(), read.Width));
    }

    [Fact]
    public async Task A_change_of_another_computer_whose_sidecar_cannot_be_read_here_keeps_what_the_index_knows()
    {
        var root = LightroomLibrary();
        await TestData.OpenFolderAsync(root);

        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(root);
        await CatalogService.SetRatingAsync([TestData.Photo("IMG_0001.JPG").Id], 5);

        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        using (new FileStream(SidecarOf(root, "IMG_0001.JPG"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.True(await LibraryService.PollAsync());
            var kept = TestData.Photo("IMG_0001.JPG");
            Assert.Equal((3, "Familie"), (kept.Marks.Rating, kept.Marks.Keywords.Single()));
        }

        await LibraryService.ScanAsync();
        var read = TestData.Photo("IMG_0001.JPG");
        Assert.Equal((5, "Familie"), (read.Marks.Rating, read.Marks.Keywords.Single()));
    }

    // ---- N12: MatPhoto keeps no development that develops nothing ------------------------------------------------------

    [Fact]
    public async Task A_hue_matphoto_keeps_without_its_colour_is_overwritten_with_what_the_view_shows()
    {
        var server = await OpenMatPhotoAsync();
        var photo = TestData.Photo("IMG_2041.JPG");

        // the hue alone develops nothing: MatPhoto keeps it in the sidecar and answers none, the view opens again with 0
        await DevelopService.SaveAsync(photo.Id, new DevelopSettings { ShadowHue = 200 }, DevelopSettings.Default);
        Assert.Equal(200.0, server.Sidecar("1").ShadowHue);
        var shown = await DevelopService.GetAsync(photo.Id);
        Assert.Equal(DevelopSettings.Default, shown);

        // the colour brings the hue the view shows, not the one hidden in the sidecar
        await DevelopService.SaveAsync(photo.Id, shown with { ShadowSaturation = 30 }, shown);
        Assert.Equal(new DevelopSettings { ShadowSaturation = 30 }, server.Sidecar("1"));
        Assert.Equal(new DevelopSettings { ShadowSaturation = 30 }, DevelopService.Get(photo.Id));
    }

    [Fact]
    public async Task A_hue_set_back_to_0_in_matphoto_is_0_once_its_colour_comes()
    {
        var server = await OpenMatPhotoAsync();
        var photo = TestData.Photo("IMG_2047.JPG");
        var hue = new DevelopSettings { ShadowHue = 200 };
        await DevelopService.SaveAsync(photo.Id, hue, DevelopSettings.Default);
        await DevelopService.SaveAsync(photo.Id, DevelopSettings.Default, hue);
        await DevelopService.SaveAsync(photo.Id, new DevelopSettings { ShadowSaturation = 30 }, DevelopSettings.Default);

        Assert.Equal(new DevelopSettings { ShadowSaturation = 30 }, server.Sidecar("2"));
    }

    [Fact]
    public async Task Lightrooms_colour_noise_reduction_stays_when_matphoto_gets_the_whole_development()
    {
        var server = await OpenMatPhotoAsync();
        server.Stale("1", new DevelopSettings { ColorNoiseReduction = 25, ToningBalance = 40, Angle = 0.0005 }, DevelopSettings.Default);
        await LibraryService.ScanAsync();
        var photo = TestData.Photo("IMG_2041.JPG");
        Assert.Equal(DevelopSettings.Default, DevelopService.Get(photo.Id));

        await DevelopService.SaveAsync(photo.Id, new DevelopSettings { Exposure = 0.3 }, DevelopSettings.Default);

        Assert.Equal(new DevelopSettings { Exposure = 0.3, ColorNoiseReduction = 25 }, server.Sidecar("1"));
        Assert.False(server.DevelopBodies[^1].ContainsKey("colorNoiseReduction"));

        // a colour noise reduction the view changed goes, also down to 0
        await DevelopService.SaveAsync(photo.Id, new DevelopSettings { Exposure = 0.3, ColorNoiseReduction = 60 }, new DevelopSettings { Exposure = 0.3 });
        await DevelopService.SaveAsync(photo.Id, new DevelopSettings { Exposure = 0.3 }, new DevelopSettings { Exposure = 0.3, ColorNoiseReduction = 60 });
        Assert.Equal(new DevelopSettings { Exposure = 0.3 }, server.Sidecar("1"));
    }

    // ---- N19: the engine's revision, the server's version --------------------------------------------------------------

    [Fact]
    public void The_stamps_change_where_the_engine_changed_grain_foliage_and_noise_reduction()
    {
        DevelopSettings[] changed =
        [
            new() { Grain = 20 }, new() { Foliage = 30 }, new() { NoiseReduction = 20 }, new() { ColorNoiseReduction = 60 },
            new() { Exposure = 0.5, Grain = 10, Sky = 40 },
        ];
        foreach (var develop in changed)
        {
            Assert.NotEqual(StampBefore(develop), develop.Stamp());
        }

        DevelopSettings[] unchanged =
        [
            new() { Exposure = 0.5 }, new() { Clarity = 30 }, new() { Sky = 40, GoldenHour = 20 }, new() { ShadowHue = 220, ShadowSaturation = 30 },
            new() { Exposure = 0.5, ColorNoiseReduction = 25 }, DevelopSettings.Default,
        ];
        foreach (var develop in unchanged)
        {
            Assert.Equal(StampBefore(develop), develop.Stamp());
        }
    }

    [Fact]
    public void An_index_of_schema_2_makes_its_stamps_again_without_reading_every_sidecar_again()
    {
        var path = Path.Combine(_data.Folder, "index.db");
        var grain = new DevelopSettings { Grain = 20 };
        var exposure = new DevelopSettings { Exposure = 0.5 };
        using (var store = new CatalogStore(path))
        {
            store.Upsert([(Record("IMG_1.JPG"), grain, 5), (Record("IMG_2.JPG"), exposure, 5)]);
        }

        Execute(path, $"UPDATE Photo SET EditStamp = '{StampBefore(grain)}' WHERE FileName = 'IMG_1.JPG'; PRAGMA user_version = 2;");

        using (var store = new CatalogStore(path))
        {
            Assert.Equal(grain.Stamp(), store.FindByPath($"{Album}/IMG_1.JPG")!.EditStamp);
            Assert.Equal(exposure.Stamp(), store.FindByPath($"{Album}/IMG_2.JPG")!.EditStamp);
            Assert.False(store.DevelopOutdated);
        }

        Assert.Equal(3L, Scalar(path, "PRAGMA user_version"));
    }

    [Fact]
    public async Task A_picture_matphoto_renders_anew_is_fetched_again()
    {
        var server = await OpenMatPhotoAsync();
        var photo = TestData.Photo("IMG_2047.JPG");
        Assert.NotEqual(0L, photo.ServerVersion);
        int Fetched() => server.Requests.Count(request => request == "GET libraries/7/media/2/thumb");

        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(photo));
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(TestData.Photo("IMG_2047.JPG")));
        Assert.Equal(1, Fetched());

        // its engine changed: a new version through the change feed, the development (and so the stamp) as it was
        server.Rerender("2");
        Assert.True(await LibraryService.PollAsync());
        var rendered = TestData.Photo("IMG_2047.JPG");
        Assert.Equal(photo.EditStamp, rendered.EditStamp);
        Assert.NotEqual(photo.ServerVersion, rendered.ServerVersion);
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(rendered));
        Assert.Equal(2, Fetched());
    }

    [Fact]
    public async Task A_photo_of_a_folder_library_has_no_server_version()
    {
        await TestData.OpenFolderAsync(LightroomLibrary());
        Assert.All(CatalogService.Query(new PhotoQuery()).Items, photo => Assert.Equal(0L, photo.ServerVersion));
    }

    // ---- Plumbing ------------------------------------------------------------------------------------------------------

    /// <summary>The stamp as ThixPhoto made it before the engine revision of grain, foliage and noise reduction.</summary>
    private static string StampBefore(DevelopSettings s)
    {
        if (s.IsDefault)
        {
            return "";
        }

        var text = string.Join('|', s.Exposure, s.Contrast, s.Highlights, s.Shadows, s.Whites, s.Blacks, s.Temperature, s.Tint, s.Vibrance, s.Saturation, s.Clarity,
            s.Dehaze, s.Sharpness, s.Vignette, s.Grayscale, s.Rotation, s.FlipHorizontal, s.Angle, s.CropLeft, s.CropTop, s.CropRight, s.CropBottom);
        var colourNoise = Math.Max(0, s.ColorNoiseReduction - DevelopSettings.AdobeRawColorNoiseReduction);
        if (s.HasCreativeTone || s.ShadowHue != 0 || s.HighlightHue != 0 || s.ToningBalance != 0)
        {
            text += "|" + string.Join('|', s.Enhance, s.Texture, s.Sky, s.GoldenHour, s.Foliage, s.Glow, s.ShadowHue, s.ShadowSaturation, s.HighlightHue,
                s.HighlightSaturation, s.ToningBalance, s.Grain, s.NoiseReduction, colourNoise);
        }

        if (s.Clarity != 0 || s.Dehaze != 0 || s.Texture != 0 || s.Glow != 0 || s.NoiseReduction != 0 || colourNoise > 0)
        {
            text += "|blur2";
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 6).ToLowerInvariant();
    }

    /// <summary>An album with two photos an older ThixPhoto rated (their sidecars keep Lightroom's values) and one without a sidecar.</summary>
    private string LightroomLibrary()
    {
        var root = Path.Combine(_data.Folder, "Lightroom");
        var album = Path.Combine(root, Album.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(album);
        foreach (var name in new[] { "IMG_0001.JPG", "IMG_0002.JPG", "IMG_0003.JPG" })
        {
            WriteJpeg(Path.Combine(album, name), 90, 60);
        }

        WriteSidecar(LibraryLayout.SidecarOf(Path.Combine(album, "IMG_0001.JPG")), """xmp:Rating="3" """ + LightroomValues, keyword: "Familie");
        WriteSidecar(LibraryLayout.SidecarOf(Path.Combine(album, "IMG_0003.JPG")), """xmp:Rating="3" """ + LightroomValues, keyword: "Familie");
        return root;
    }

    private static string PhotoOf(string root, string fileName) => Path.Combine(root, Album.Replace('/', Path.DirectorySeparatorChar), fileName);

    private static string SidecarOf(string root, string fileName) => LibraryLayout.SidecarOf(PhotoOf(root, fileName));

    private static string Index(Library library) => Path.Combine(AppPaths.LibraryDirectory(library.Id), "index.db");

    private static PhotoRecord Record(string name) => new()
    {
        Path = $"{Album}/{name}",
        AlbumPath = Album,
        FileName = name,
        Size = 100,
        Modified = DateTimeOffset.FromUnixTimeMilliseconds(1_000),
        TakenDate = new DateTime(2024, 7, 14, 10, 0, 0),
    };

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

    private static void WriteJpeg(string path, int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(new SKColor(90, 140, 200));
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 85);
        File.WriteAllBytes(path, data.ToArray());
    }
}

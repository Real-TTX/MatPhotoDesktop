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
/// the stamps know the engine's revision of grain, foliage and noise reduction, and the pictures of MatPhoto are kept per version of the server. And the
/// fourth: a changed sidecar the update's scan cannot read waits as unread, MatPhoto gets what the view shows when it keeps no development, a mark keeps
/// MatPhoto's pictures (and the old ones leave the cache), a copy in MatPhoto asks for the photo first.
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
    public void An_index_of_schema_2_makes_its_stamps_again_and_reads_the_sidecars_again_for_their_faces()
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

            // schema 5: the sidecars are read again once – the face regions they name come into the index
            Assert.True(store.DevelopOutdated);
            Assert.Empty(store.FacesOf(store.FindByPath($"{Album}/IMG_1.JPG")!.Id));
        }

        Assert.Equal(9L, Scalar(path, "PRAGMA user_version"));
        Assert.Equal(3L, Scalar(path, "SELECT COUNT(*) FROM pragma_table_info('Photo') WHERE name IN ('Traits', 'City', 'CountryCode')"));
        Assert.Equal(1L, Scalar(path, "SELECT COUNT(*) FROM pragma_table_info('Photo') WHERE name = 'VideoFacts'"));
        Assert.Equal(1L, Scalar(path, "SELECT COUNT(*) FROM pragma_table_info('Photo') WHERE name = 'Faces'"));
    }

    [Fact]
    public async Task A_picture_matphoto_renders_anew_is_fetched_again()
    {
        var server = await OpenMatPhotoAsync();
        var photo = TestData.Photo("IMG_2047.JPG");
        Assert.NotEqual(0L, photo.PictureVersion);
        int Fetched() => server.Requests.Count(request => request == "GET libraries/7/media/2/thumb");

        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(photo));
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(TestData.Photo("IMG_2047.JPG")));
        Assert.Equal(1, Fetched());

        // its engine changed: a new version through the change feed, the development (and so the stamp) as it was
        server.Rerender("2");
        Assert.True(await LibraryService.PollAsync());
        var rendered = TestData.Photo("IMG_2047.JPG");
        Assert.Equal(photo.EditStamp, rendered.EditStamp);
        Assert.NotEqual(photo.PictureVersion, rendered.PictureVersion);
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(rendered));
        Assert.Equal(2, Fetched());
    }

    [Fact]
    public async Task A_photo_of_a_folder_library_has_no_version_of_server_pictures()
    {
        await TestData.OpenFolderAsync(LightroomLibrary());
        Assert.All(CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items, photo => Assert.Equal(0L, photo.PictureVersion));
    }

    // ---- P4: a changed sidecar the update's scan cannot read -----------------------------------------------------------

    [Fact]
    public async Task A_changed_sidecar_the_update_scan_cannot_read_waits_as_unread_and_a_change_keeps_lightrooms_values()
    {
        var root = LightroomLibrary();
        var library = await TestData.OpenFolderAsync(root);
        LibraryService.Close();
        Execute(Index(library), """
            UPDATE Photo SET Develop = '{"exposure":0.5}' WHERE FileName IN ('IMG_0001.JPG', 'IMG_0003.JPG');
            PRAGMA user_version = 1;
            """);

        // while ThixPhoto was updated, Lightroom wrote the sidecar of IMG_0001 and the file of IMG_0003; another program holds both sidecars at the first scan
        File.SetLastWriteTimeUtc(SidecarOf(root, "IMG_0001.JPG"), DateTime.UtcNow.AddMinutes(2));
        WriteJpeg(PhotoOf(root, "IMG_0003.JPG"), 120, 80);
        File.SetLastWriteTimeUtc(PhotoOf(root, "IMG_0003.JPG"), DateTime.UtcNow.AddMinutes(2));
        using (new FileStream(SidecarOf(root, "IMG_0001.JPG"), FileMode.Open, FileAccess.Read, FileShare.None))
        using (new FileStream(SidecarOf(root, "IMG_0003.JPG"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await LibraryService.OpenAsync(library.Id);
            await LibraryService.ScanAsync();
            Assert.False(LibraryService.Session!.Store.DevelopOutdated);
            Assert.True(TestData.Photo("IMG_0001.JPG").SidecarUnread);
            Assert.True(TestData.Photo("IMG_0003.JPG").SidecarUnread);

            // nothing is written over the file meanwhile
            await Assert.ThrowsAsync<IOException>(() => DevelopService.SaveAsync(TestData.Photo("IMG_0001.JPG").Id, new DevelopSettings { Exposure = 0.8 },
                new DevelopSettings { Exposure = 0.5 }));
        }

        // before the next scan: the photo view shows what the files say, and its change keeps Lightroom's texture, split toning and noise reduction
        foreach (var name in new[] { "IMG_0001.JPG", "IMG_0003.JPG" })
        {
            var photo = TestData.Photo(name);
            var shown = await DevelopService.GetAsync(photo.Id);
            Assert.Equal(30.0, shown.Texture);
            await DevelopService.SaveAsync(photo.Id, shown with { Exposure = 0.8 }, shown);
            var file = XmpSidecar.Read(PhotoOf(root, name))!.Develop;
            Assert.Equal((0.8, 30.0, 210.0, 25.0, 20.0), (file.Exposure, file.Texture, file.ShadowHue, file.ShadowSaturation, file.NoiseReduction));
        }
    }

    // ---- P3: MatPhoto keeps no development, the view set values it does not answer ------------------------------------

    [Fact]
    public async Task Values_the_view_set_before_that_matphoto_does_not_answer_go_with_the_next_change()
    {
        var server = await OpenMatPhotoAsync();
        (string Id, string Name, DevelopSettings First, DevelopSettings Then)[] cases =
        [
            ("1", "IMG_2041.JPG", new DevelopSettings { ShadowHue = 200 }, new DevelopSettings { ShadowHue = 200, ShadowSaturation = 30 }),
            ("2", "IMG_2047.JPG", new DevelopSettings { ToningBalance = 40 }, new DevelopSettings { ToningBalance = 40, HighlightSaturation = 20 }),
            ("3", "P1050101.JPG", new DevelopSettings { Angle = 0.0005 }, new DevelopSettings { Angle = 0.0005, Exposure = 0.3 }),
        ];
        foreach (var (id, name, first, then) in cases)
        {
            // the first develops nothing: MatPhoto keeps it in the sidecar and answers none; the view keeps showing it, and the next change starts from it
            var photo = TestData.Photo(name);
            await DevelopService.SaveAsync(photo.Id, first, DevelopSettings.Default);
            Assert.Equal(first, server.Sidecar(id));
            Assert.Equal(DevelopSettings.Default, DevelopService.Get(photo.Id));
            await DevelopService.SaveAsync(photo.Id, then, first);

            Assert.Equal(then, server.Sidecar(id));
            Assert.Equal(then, DevelopService.Get(photo.Id));
        }
    }

    // ---- P1, P5: a mark keeps MatPhoto's pictures ---------------------------------------------------------------------

    [Fact]
    public async Task A_mark_keeps_the_pictures_of_matphoto_and_a_new_picture_is_fetched_again()
    {
        var server = await OpenMatPhotoAsync();
        int Fetched(string kind) => server.Requests.Count(request => request == $"GET libraries/7/media/2/{kind}");
        var photo = TestData.Photo("IMG_2047.JPG");
        Assert.NotEqual(0L, photo.PictureVersion);
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(photo));
        Assert.NotNull(await ThumbnailService.GetPreviewAsync(photo));

        // stars, a heart, a title here, a rating from another device: the same pictures
        await CatalogService.SetRatingAsync([photo.Id], 2);
        await CatalogService.SetFlagAsync([photo.Id], PhotoFlag.Pick);
        await CatalogService.ChangeMarksAsync([photo.Id], marks => marks with { Title = "Am See" });
        server.ChangeFromElsewhere("2", 4);
        Assert.True(await LibraryService.PollAsync());
        var marked = TestData.Photo("IMG_2047.JPG");
        Assert.Equal((4, PhotoFlag.Pick, "Am See"), (marked.Marks.Rating, marked.Marks.Flag, marked.Marks.Title));
        Assert.Equal(photo.PictureVersion, marked.PictureVersion);
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(marked));
        Assert.NotNull(await ThumbnailService.GetPreviewAsync(marked));
        Assert.Equal((1, 1), (Fetched("thumb"), Fetched("preview")));

        // a development makes new pictures
        await DevelopService.SaveAsync(marked.Id, new DevelopSettings { Exposure = 0.4 }, DevelopSettings.Default);
        var developed = TestData.Photo("IMG_2047.JPG");
        Assert.NotEqual(photo.PictureVersion, developed.PictureVersion);
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(developed));
        Assert.Equal(2, Fetched("thumb"));
    }

    [Fact]
    public async Task A_matphoto_that_does_not_tell_the_version_of_its_pictures_keeps_them_per_development()
    {
        var server = new FakeMatPhoto(tellsPictureVersion: false);
        await OpenMatPhotoAsync(server);
        var photo = TestData.Photo("IMG_2047.JPG");
        Assert.Equal(0L, photo.PictureVersion);
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(photo));

        await CatalogService.SetRatingAsync([photo.Id], 2);
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(TestData.Photo("IMG_2047.JPG")));
        Assert.Equal(1, server.Requests.Count(request => request == "GET libraries/7/media/2/thumb"));
    }

    [Fact]
    public async Task The_thumbnails_no_photo_shows_any_more_leave_this_computers_cache_but_never_the_librarys_own()
    {
        var server = await OpenMatPhotoAsync();
        foreach (var photo in CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items)
        {
            Assert.NotNull(await ThumbnailService.GetThumbnailAsync(photo));
        }

        // a development of photo 2 leaves its older thumbnail behind; a stray file of an older ThixPhoto too
        var developed = TestData.Photo("IMG_2047.JPG");
        await DevelopService.SaveAsync(developed.Id, new DevelopSettings { Exposure = 0.4 }, DevelopSettings.Default);
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(TestData.Photo("IMG_2047.JPG")));
        var cache = Path.Combine(AppPaths.LibraryDirectory(LibraryService.Current!.Id), "cache");
        var stray = Path.Combine(cache, "ab", "ab0123456789abcdef012345.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(stray)!);
        File.WriteAllBytes(stray, [1, 2, 3]);
        string[] Files() => Directory.GetFiles(cache, "*", SearchOption.AllDirectories);
        Assert.Equal(5, Files().Length);

        // the next scan: a thumbnail written just now stays (the index may be newer than what the scan saw), an older one no photo shows goes
        await LibraryService.ScanAsync();
        Assert.Equal(5, Files().Length);
        foreach (var file in Files())
        {
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-1));
        }

        await LibraryService.ScanAsync();
        Assert.Equal(3, Files().Length);
        Assert.False(File.Exists(stray));
        foreach (var photo in CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items)
        {
            Assert.NotNull(await ThumbnailService.GetThumbnailAsync(photo));
        }

        Assert.Equal(4, server.Requests.Count(request => request.EndsWith("/thumb", StringComparison.Ordinal)));

        // a folder library keeps its thumbnails in its own folder, which other computers share: nothing leaves it
        LibraryService.Close();
        var root = LightroomLibrary();
        await TestData.OpenFolderAsync(root);
        var shared = Path.Combine(LibraryLayout.CacheDirectory(root), "ab", "ab0123456789abcdef012345.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(shared)!);
        File.WriteAllBytes(shared, [1, 2, 3]);
        File.SetLastWriteTimeUtc(shared, DateTime.UtcNow.AddHours(-1));
        await LibraryService.ScanAsync();
        Assert.True(File.Exists(shared));
    }

    // ---- #23: a copy in MatPhoto asks for the photo first --------------------------------------------------------------

    [Fact]
    public async Task A_copy_in_matphoto_asks_for_the_photo_so_a_paste_keeps_lightrooms_values()
    {
        var server = await OpenMatPhotoAsync();
        var lightroom = new DevelopSettings { Exposure = 0.5, Texture = 30, ShadowHue = 210, ShadowSaturation = 25, NoiseReduction = 20 };
        var older = new DevelopSettings { Exposure = 0.5 };
        server.Stale("1", lightroom, older);
        server.Stale("2", lightroom, older);
        await LibraryService.ScanAsync();
        var source = TestData.Photo("IMG_2041.JPG");
        Assert.Equal(older, DevelopService.Get(source.Id));

        // a star on photo 2: MatPhoto's answer tells the index the whole development of its sidecar
        var target = TestData.Photo("IMG_2047.JPG");
        await CatalogService.SetRatingAsync([target.Id], 3);
        Assert.Equal(lightroom, DevelopService.Get(target.Id));

        // "Entwicklung kopieren" on photo 1 asks MatPhoto for it (and the index keeps the answer), "Entwicklung einfügen" onto photo 2
        var copied = await DevelopService.GetAsync(source.Id);
        Assert.Equal(lightroom, copied);
        Assert.Equal(lightroom, DevelopService.Get(source.Id));
        Assert.Contains("GET libraries/7/media/1", server.Requests);
        await DevelopService.PasteAsync([target.Id], copied);

        Assert.Equal((30.0, 210.0), (server.Sidecar("2").Texture, server.Sidecar("2").ShadowHue));
        Assert.Equal(lightroom, server.Sidecar("2"));
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.NotFound)]
    [InlineData(System.Net.HttpStatusCode.Unauthorized)]
    public async Task A_matphoto_without_the_call_for_one_photo_leaves_the_development_to_the_index(System.Net.HttpStatusCode answer)
    {
        var server = await OpenMatPhotoAsync();
        server.WithoutOnePhoto = answer;
        server.Stale("1", new DevelopSettings { Exposure = 0.5, Texture = 30 }, new DevelopSettings { Exposure = 0.5 });
        await LibraryService.ScanAsync();
        var photo = TestData.Photo("IMG_2041.JPG");

        Assert.Equal(new DevelopSettings { Exposure = 0.5 }, await DevelopService.GetAsync(photo.Id));
        Assert.Contains("GET libraries/7/media/1", server.Requests);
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

    private static async Task<FakeMatPhoto> OpenMatPhotoAsync(FakeMatPhoto? server = null)
    {
        server ??= new FakeMatPhoto();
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

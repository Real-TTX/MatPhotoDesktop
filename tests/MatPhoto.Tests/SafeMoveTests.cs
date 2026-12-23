using System.Text.Json;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;

namespace MatPhoto.Tests;

/// <summary>
/// Moving photos never loses or separates anything: a move, a trash or a restore that fails for one photo goes on with the others, says which stayed and why, and
/// writes the journal and the collections for what moved; a Live Photo (a photo and its short video of the same name) goes as a pair with one name; photos go
/// into no year folder and into no album that is gone; Adobe's sidecar goes with its photo.
/// </summary>
public sealed class SafeMoveTests : IDisposable
{
    private const string Summer = "2024/2024.07.14 Sommer am See";
    private const string Christmas = "2024/2024.12.24 Weihnachten";
    private const string Harz = "2025/2025.05.03 Wanderung im Harz";

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task A_move_that_fails_for_one_photo_goes_on_and_keeps_collections_and_the_other_computers_right()
    {
        var nas = _data.Samples("NAS");
        await TestData.OpenFolderAsync(nas);
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(nas);
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        string[] names = ["IMG_2041.JPG", "IMG_2047.JPG", "IMG_2052.JPG", "IMG_2060.JPG"];
        var ids = names.Select(name => TestData.Photo(name).Id).ToList();
        var book = await CollectionService.SaveAsync(null, "Fotobuch", "", null);
        await CollectionService.AddAsync(book.Id, ids);

        var change = PhotoChange.None;

        // one of them cannot be moved: open in another program (Windows), elsewhere gone from the disk
        using (Blocked(nas, $"{Summer}/IMG_2047.JPG"))
        {
            await Quietly(async () => change = await AlbumService.MovePhotosAsync(ids, Harz));
        }

        // which one stayed, and why
        Assert.Equal((3, ids[1]), (change.Done, Assert.Single(change.Failed).Id));
        Assert.Equal(OperatingSystem.IsWindows() ? "IMG_2047.JPG ist in einem anderen Programm geöffnet" : "IMG_2047.JPG gibt es nicht mehr", change.Reasons);

        foreach (var name in names.Where(name => name != "IMG_2047.JPG"))
        {
            Assert.True(File.Exists(Local(nas, $"{Harz}/{name}")), name);
            Assert.Equal(Harz, TestData.Photo(name).AlbumPath);
            Assert.Contains($"{Harz}/{name}", CollectionService.Find(book.Id)!.Items);
        }

        Assert.Contains($"{Summer}/IMG_2047.JPG", CollectionService.Find(book.Id)!.Items);
        Assert.Equal(4, CollectionService.Find(book.Id)!.Items.Count);

        // the other computer learns it from the journal, without a scan
        _data.UseComputer("ben-pc");
        await LibraryService.OpenAsync();
        await LibraryService.PollAsync();
        Assert.Equal(Harz, TestData.Photo("IMG_2060.JPG").AlbumPath);
        Assert.Contains($"{Harz}/IMG_2060.JPG", CollectionService.Find(book.Id)!.Items);
    }

    [Fact]
    public async Task A_trash_that_fails_for_one_photo_goes_on_with_the_others()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        string[] names = ["DSC_0815.JPG", "DSC_0822.JPG", "DSC_0830.JPG"];
        var ids = names.Select(name => TestData.Photo(name).Id).ToList();
        var book = await CollectionService.SaveAsync(null, "Fotobuch", "", null);
        await CollectionService.AddAsync(book.Id, ids);

        using (Blocked(folder, $"{Christmas}/DSC_0822.JPG"))
        {
            await Quietly(() => TrashService.TrashPhotosAsync(ids));
        }

        Assert.Equal([$"{Christmas}/DSC_0815.JPG", $"{Christmas}/DSC_0830.JPG"], (await TrashService.ListAsync()).Select(entry => entry.OriginalPath).Order(StringComparer.Ordinal));
        Assert.Equal([$"{Christmas}/DSC_0815.JPG", $"{Christmas}/DSC_0830.JPG"], Lines(folder, "Trashed").Order(StringComparer.Ordinal));
        Assert.Equal(["DSC_0822.JPG"], Names(Christmas));
        Assert.Equal([$"{Christmas}/DSC_0822.JPG"], CollectionService.Find(book.Id)!.Items);
    }

    [Fact]
    public async Task A_live_photo_moves_with_its_video_under_one_name_and_back_out_of_the_trash()
    {
        var folder = _data.Samples();
        WriteLivePhoto(folder, Summer, "IMG_0412");
        XmpSidecar.Write(Local(folder, $"{Summer}/IMG_0412.JPG"), new PhotoMarks { Rating = 4 }, DevelopSettings.Default);
        File.Copy(Local(folder, $"{Christmas}/DSC_0815.JPG"), Local(folder, $"{Harz}/IMG_0412.JPG")); // another photo of that name
        await TestData.OpenFolderAsync(folder);

        await AlbumService.MovePhotosAsync([InAlbum(Summer, "IMG_0412.JPG").Id], Harz);

        // both, and still a pair: the video is never the other photo's
        Assert.DoesNotContain(Names(Summer), name => name.StartsWith("IMG_0412", StringComparison.Ordinal));
        Assert.Equal(["IMG_0412 (2).JPG", "IMG_0412 (2).MOV", "IMG_0412.JPG"], Names(Harz).Where(name => name.StartsWith("IMG_0412", StringComparison.Ordinal)));
        Assert.True(File.Exists(Local(folder, $"{Harz}/IMG_0412 (2).MOV")));
        Assert.Equal(4, InAlbum(Harz, "IMG_0412 (2).JPG").Marks.Rating);
        Assert.Equal(2, Lines(folder, "Moved").Count);

        await TrashService.TrashPhotosAsync([InAlbum(Harz, "IMG_0412 (2).JPG").Id]);
        Assert.Equal(["IMG_0412.JPG"], Names(Harz).Where(name => name.StartsWith("IMG_0412", StringComparison.Ordinal)));
        var trash = await TrashService.ListAsync();
        Assert.Equal(2, trash.Count);

        await TrashService.RestoreAsync([trash.Single(entry => entry.Kind == MediaKind.Photo)]);
        Assert.Equal(["IMG_0412 (2).JPG", "IMG_0412 (2).MOV", "IMG_0412.JPG"], Names(Harz).Where(name => name.StartsWith("IMG_0412", StringComparison.Ordinal)));
        Assert.Empty(await TrashService.ListAsync());
        Assert.Equal(1, CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Explore, Explore = new ExploreScope("live") }).TotalCount);
    }

    [Fact]
    public async Task A_raw_moved_before_its_live_photo_takes_the_pair_beside_no_strangers_photo()
    {
        var folder = _data.Samples();
        WriteLivePhoto(folder, Summer, "IMG_0412");
        File.WriteAllBytes(Local(folder, $"{Summer}/IMG_0412.DNG"), new byte[5000]);
        File.Copy(Local(folder, $"{Christmas}/DSC_0815.JPG"), Local(folder, $"{Harz}/IMG_0412.JPEG")); // the partner's
        await TestData.OpenFolderAsync(folder);

        // the RAW is asked for first: its name there is free, the pair's is not
        var photos = LibraryService.RequireSession().Store.FindMany([InAlbum(Summer, "IMG_0412.DNG").Id, InAlbum(Summer, "IMG_0412.JPG").Id])
            .OrderBy(photo => photo.FileName, StringComparer.Ordinal).ToList();
        var session = LibraryService.RequireSession();
        await session.Source.MovePhotosAsync(session.Store, photos, Harz, progress: null, CancellationToken.None);

        Assert.Equal(["IMG_0412 (2).DNG", "IMG_0412 (2).JPG", "IMG_0412 (2).MOV", "IMG_0412.JPEG"], Names(Harz).Where(name => name.StartsWith("IMG_0412", StringComparison.Ordinal)));
        Assert.Null(LivePhotos.PairOf(Local(folder, $"{Harz}/IMG_0412.JPEG")));
    }

    [Fact]
    public async Task A_live_photo_whose_video_cannot_move_stays_whole()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // an open file moves there
        }

        var folder = _data.Samples();
        WriteLivePhoto(folder, Summer, "IMG_0412");
        XmpSidecar.Write(Local(folder, $"{Summer}/IMG_0412.JPG"), new PhotoMarks { Rating = 4 }, DevelopSettings.Default);
        await TestData.OpenFolderAsync(folder);
        var ids = new[] { InAlbum(Summer, "IMG_0412.JPG").Id, TestData.Photo("IMG_2060.JPG").Id };

        using (Blocked(folder, $"{Summer}/IMG_0412.MOV"))
        {
            await Quietly(() => AlbumService.MovePhotosAsync(ids, Harz));
        }

        Assert.Equal(["IMG_0412.JPG", "IMG_0412.MOV", "IMG_2041.JPG", "IMG_2047.JPG", "IMG_2052.JPG"], Names(Summer));
        Assert.Equal(4, XmpSidecar.Read(Local(folder, $"{Summer}/IMG_0412.JPG"))!.Marks.Rating);
        Assert.Contains("IMG_2060.JPG", Names(Harz));
    }

    [Fact]
    public async Task Photos_go_into_no_year_folder_and_into_no_album_that_is_gone()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var photo = TestData.Photo("IMG_2041.JPG");

        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MovePhotosAsync([photo.Id], "2025"));
        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MovePhotosAsync([photo.Id], "1999"));
        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MovePhotosAsync([photo.Id], ".thixphoto/trash"));

        // another computer put the album into the trash: it is not made again
        Directory.Delete(Local(folder, Christmas), recursive: true);
        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MovePhotosAsync([photo.Id], Christmas));

        Assert.False(Directory.Exists(Local(folder, Christmas)));
        Assert.False(Directory.Exists(Local(folder, "1999")));
        Assert.Equal(Summer, TestData.Photo("IMG_2041.JPG").AlbumPath);
        Assert.True(File.Exists(Local(folder, $"{Summer}/IMG_2041.JPG")));
    }

    [Fact]
    public async Task Adobes_sidecar_goes_with_its_photo_and_stays_for_the_one_that_shares_it()
    {
        // IMG_7001.xmp holds the marks of both (Lightroom's, a library that came from there)
        var folder = _data.Samples();
        foreach (var extension in new[] { ".JPG", ".PNG" })
        {
            File.Copy(Local(folder, $"{Christmas}/DSC_0815.JPG"), Local(folder, $"{Summer}/IMG_7001{extension}"));
        }

        XmpSidecar.Write(Local(folder, $"{Summer}/IMG_7001.JPG"), new PhotoMarks { Rating = 3 }, DevelopSettings.Default);
        File.Move(Local(folder, $"{Summer}/IMG_7001.JPG.xmp"), Local(folder, $"{Summer}/IMG_7001.xmp"));
        await TestData.OpenFolderAsync(folder);
        Assert.Equal(3, TestData.Photo("IMG_7001.PNG").Marks.Rating);

        await AlbumService.MovePhotosAsync([TestData.Photo("IMG_7001.JPG").Id], Harz);
        Assert.Equal(3, XmpSidecar.Read(Local(folder, $"{Harz}/IMG_7001.JPG"))!.Marks.Rating);
        Assert.Equal(3, XmpSidecar.Read(Local(folder, $"{Summer}/IMG_7001.PNG"))!.Marks.Rating);

        await AlbumService.MovePhotosAsync([TestData.Photo("IMG_7001.PNG").Id], Harz);
        Assert.Equal(3, XmpSidecar.Read(Local(folder, $"{Harz}/IMG_7001.PNG"))!.Marks.Rating);
        Assert.False(File.Exists(Local(folder, $"{Summer}/IMG_7001.xmp")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_import_gives_a_live_photo_one_free_name_and_its_raw_the_same(bool inPlace)
    {
        // the partner's iPhone has an IMG_0412, too: its photo in the album must not get this one's video
        var folder = _data.Samples();
        File.Copy(Local(folder, $"{Christmas}/DSC_0815.JPG"), Local(folder, $"{Harz}/IMG_0412.JPEG"));
        var source = inPlace ? Local(folder, "Imports/Backup Anna iPhone") : Path.Combine(_data.Folder, "Karte");
        Directory.CreateDirectory(source);
        File.Copy(Local(folder, $"{Summer}/IMG_2041.JPG"), Path.Combine(source, "IMG_0412.JPG"));
        File.AppendAllText(Path.Combine(source, "IMG_0412.JPG"), "another photo than the one of the library");
        File.WriteAllBytes(Path.Combine(source, "IMG_0412.DNG"), new byte[5000]);
        SamplePhotos.WriteVideo(Path.Combine(source, "IMG_0412.MOV"));
        await TestData.OpenFolderAsync(folder);

        var plan = await ImportService.AnalyzeAsync(source);

        // the review shows the pair as one file
        var items = plan.Groups.SelectMany(group => group.Items).OrderBy(item => item.FileName, StringComparer.Ordinal).ToList();
        Assert.Equal(["IMG_0412.DNG", "IMG_0412.JPG"], items.Select(item => item.FileName));
        Assert.Equal((null, "IMG_0412.MOV"), (items[0].Live?.FileName, items[1].Live?.FileName));
        plan = plan with { Groups = [plan.Groups[0] with { ExistingAlbumPath = Harz, Items = [.. plan.Groups.SelectMany(group => group.Items)] }] };
        var result = await ImportService.RunAsync(plan, move: true);

        Assert.Equal(0, result.Failed);
        Assert.Equal(["IMG_0412 (2).DNG", "IMG_0412 (2).JPG", "IMG_0412 (2).MOV", "IMG_0412.JPEG"], Names(Harz).Where(name => name.StartsWith("IMG_0412", StringComparison.Ordinal)));
        Assert.Empty(Directory.Exists(source) ? Directory.GetFiles(source) : []);
    }

    [Fact]
    public async Task The_video_of_a_live_photo_that_cannot_come_is_named_and_waits_for_the_next_run()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // no lock of another program there
        }

        var folder = _data.Samples();
        var source = Directory.CreateDirectory(Path.Combine(_data.Folder, "Karte")).FullName;
        File.Copy(Local(folder, $"{Summer}/IMG_2041.JPG"), Path.Combine(source, "IMG_0412.JPG"));
        File.AppendAllText(Path.Combine(source, "IMG_0412.JPG"), "another photo than the one of the library");
        SamplePhotos.WriteVideo(Path.Combine(source, "IMG_0412.MOV"));
        await TestData.OpenFolderAsync(folder);
        var plan = await ImportService.AnalyzeAsync(source);
        plan = plan with { Groups = [Assert.Single(plan.Groups) with { ExistingAlbumPath = Harz }] };
        var handled = new HashSet<string>(StringComparer.Ordinal);

        ImportResult result;
        using (new FileStream(Path.Combine(source, "IMG_0412.MOV"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = await ImportService.RunAsync(plan, move: true, handled: handled);
        }

        Assert.Equal((1, 1, 0), (result.Imported, result.Failed, result.Skipped));
        Assert.StartsWith("IMG_0412.MOV: ", Assert.Single(result.Errors), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(source, "IMG_0412.MOV")));
        Assert.Equal("IMG_0412.MOV", Assert.Single(Assert.Single(ImportService.Remaining(plan, handled).Groups).Items).FileName);
    }

    /// <summary>A photo and its video of three seconds, as an iPhone writes them.</summary>
    private static void WriteLivePhoto(string folder, string album, string name)
    {
        File.Copy(Local(folder, $"{Summer}/IMG_2041.JPG"), Local(folder, $"{album}/{name}.JPG"));
        SamplePhotos.WriteVideo(Local(folder, $"{album}/{name}.MOV"));
    }

    /// <summary>A file that cannot be moved now: open in another program on Windows (a scan of it all the same), elsewhere deleted behind the back of the index.</summary>
    private static IDisposable Blocked(string folder, string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(Local(folder, path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }

        File.Delete(Local(folder, path));
        return new MemoryStream();
    }

    private static async Task Quietly(Func<Task> change)
    {
        try
        {
            await change();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // what it left behind is what counts
        }
    }

    private static PhotoRecord InAlbum(string album, string name) =>
        CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Album, AlbumPath = album }).Items.Single(photo => photo.FileName == name);

    private static IEnumerable<string> Names(string album) =>
        CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Album, AlbumPath = album }).Items.Select(photo => photo.FileName).Order(StringComparer.Ordinal);

    /// <summary>The paths of the lines of one kind in the journal of this computer.</summary>
    private static List<string> Lines(string folder, string change) =>
        [.. File.ReadAllLines(LibraryJournal.FileOf(folder, SettingsService.DeviceId())).Where(line => line.Length > 0).Select(line => JsonDocument.Parse(line).RootElement)
            .Where(line => line.GetProperty("c").GetString() == change).Select(line => line.GetProperty("p").GetString()!)];

    private static string Local(string folder, string path) => Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));
}

using ThixPhoto.Core.Business;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Tests;

/// <summary>
/// A library in a folder (as on a NAS): read with its marks, changed by two computers at once, albums, collections, the trash, import and export – and what the
/// files say afterwards, because the files are the truth.
/// </summary>
public sealed class LibraryTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [MagickFact]
    public async Task A_folder_library_is_read_with_its_albums_marks_and_metadata()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);

        Assert.Equal(17, CatalogService.Count(PhotoScope.All));
        Assert.Equal(4, CatalogService.Count(PhotoScope.Favorites));
        Assert.Equal(4, CatalogService.Count(PhotoScope.Edited));
        var lisbon = TestData.Photo("PXL_20260308_101500.jpg");
        Assert.Equal("2026/2026.03.08 Städtetrip Lissabon", lisbon.AlbumPath);
        Assert.Equal(new DateTime(2026, 3, 8, 10, 15, 0), lisbon.TakenDate);
        Assert.Equal("Google Pixel 9 Pro", lisbon.Camera);
        Assert.Equal(38.71, lisbon.Latitude!.Value, 2);
        Assert.Equal(["Reise|Portugal|Lissabon"], lisbon.Marks.Keywords);
        Assert.Contains(AlbumService.List(), album => album.Path == "2026/2026.06.01 Neues Album" && album.PhotoCount == 0);

        // the data of the library is human readable and hidden from the albums
        Assert.True(File.Exists(LibraryLayout.ManifestFile(folder)));
        Assert.DoesNotContain(AlbumService.List(), album => album.Path.Contains(LibraryLayout.DataFolder, StringComparison.Ordinal));
    }

    [MagickFact]
    public async Task Search_and_filters_find_photos_by_name_album_keyword_camera_and_marks()
    {
        await TestData.OpenFolderAsync(_data.Samples());
        Assert.Equal(3, CatalogService.Query(new PhotoQuery { Filter = new PhotoFilter { Search = "Lissabon" } }).TotalCount);
        Assert.Equal(4, CatalogService.Query(new PhotoQuery { Filter = new PhotoFilter { Search = "FUJIFILM" } }).TotalCount);
        Assert.Equal(3, CatalogService.Query(new PhotoQuery { Filter = new PhotoFilter { MinRating = 5 } }).TotalCount);
        Assert.Single(CatalogService.Query(new PhotoQuery { Filter = new PhotoFilter { Flag = PhotoFlag.Reject } }).Items);
        Assert.Equal(2, CatalogService.Query(new PhotoQuery { Filter = new PhotoFilter { Keyword = "Sonnenuntergang" } }).TotalCount);
        var album = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Album, AlbumPath = "2024/2024.07.14 Sommer am See", Sort = PhotoSort.OldestFirst }).Items;
        Assert.Equal(["IMG_2041.JPG", "IMG_2047.JPG", "IMG_2052.JPG", "IMG_2060.JPG"], album.Select(photo => photo.FileName));
        Assert.Equal(7, CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Album, AlbumPath = "2024", IncludeSubAlbums = true }).TotalCount);
    }

    [Fact]
    public async Task A_rating_is_written_to_the_xmp_file_and_the_journal_of_this_computer()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var photo = TestData.Photo("DSC_0822.JPG");

        await CatalogService.SetRatingAsync([photo.Id], 4);
        await CatalogService.SetLabelAsync([photo.Id], ColorLabel.Purple);
        await CatalogService.AddKeywordAsync([photo.Id], "Familie|Julius");

        var sidecar = XmpSidecar.Read(Path.Combine(folder, photo.Path.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Equal(new PhotoMarks { Rating = 4, Label = ColorLabel.Purple, Keywords = ["Familie|Julius"] }, sidecar!.Marks);
        var journal = File.ReadAllText(LibraryJournal.FileOf(folder, SettingsService.DeviceId()));
        Assert.Contains("\"c\":\"Photo\"", journal);
        Assert.Contains("DSC_0822.JPG", journal);
        Assert.Equal(4, TestData.Photo("DSC_0822.JPG").Marks.Rating);
    }

    [Fact]
    public async Task Two_computers_on_the_same_share_see_each_others_changes()
    {
        var nas = _data.Samples("NAS");

        // Anna's computer opens the library first
        await TestData.OpenFolderAsync(nas);
        var annaPhoto = TestData.Photo("IMG_5310.JPG");

        // Ben's computer: its own data folder, the same share
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(nas);
        var benPhoto = TestData.Photo("IMG_5310.JPG");
        Assert.Equal(annaPhoto.Marks, benPhoto.Marks);
        await CatalogService.SetFlagAsync([benPhoto.Id], PhotoFlag.Pick);
        await DevelopService.SaveAsync(benPhoto.Id, new DevelopSettings { Exposure = 0.4, Vibrance = 20 });
        await AlbumService.MovePhotosAsync([TestData.Photo("IMG_5322.JPG").Id], "2024/2024.07.14 Sommer am See");

        // back on Anna's computer: one look into the journals and the index knows it, without a scan
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        Assert.True(await LibraryService.PollAsync());
        var seen = TestData.Photo("IMG_5310.JPG");
        Assert.Equal(PhotoFlag.Pick, seen.Marks.Flag);
        Assert.Equal(0.4, DevelopService.Get(seen.Id).Exposure);
        Assert.True(seen.IsEdited);
        Assert.Equal("2024/2024.07.14 Sommer am See", TestData.Photo("IMG_5322.JPG").AlbumPath);
        Assert.False(await LibraryService.PollAsync());
    }

    [Fact]
    public async Task A_change_made_without_thixphoto_is_found_by_the_scan()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var album = Path.Combine(folder, "2026", "2026.06.01 Neues Album");
        File.Copy(Path.Combine(folder, "2024", "2024.07.14 Sommer am See", "IMG_2041.JPG"), Path.Combine(album, "kopie.jpg"));
        File.Delete(Path.Combine(folder, "2024", "2024.12.24 Weihnachten", "DSC_0815.JPG"));
        XmpSidecar.Write(Path.Combine(folder, "2025", "2025.05.03 Wanderung im Harz", "P1050117.JPG"), new PhotoMarks { Rating = 2 }, DevelopSettings.Default);

        // the scan of the watch loop may find the changes first: what counts is what the index knows afterwards
        await LibraryService.ScanAsync();

        var photos = CatalogService.Query(new PhotoQuery()).Items;
        Assert.Contains(photos, photo => photo.Path == "2026/2026.06.01 Neues Album/kopie.jpg");
        Assert.DoesNotContain(photos, photo => photo.FileName == "DSC_0815.JPG");
        Assert.Equal(17, CatalogService.Count(PhotoScope.All));
        Assert.Equal(2, TestData.Photo("P1050117.JPG").Marks.Rating);
    }

    [Fact]
    public async Task Albums_are_folders_named_by_date_and_title()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);

        var path = await AlbumService.CreateAsync(new DateOnly(2026, 8, 1), "Ostsee");
        Assert.Equal("2026/2026.08.01 Ostsee", path);
        Assert.True(Directory.Exists(Path.Combine(folder, "2026", "2026.08.01 Ostsee")));
        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.CreateAsync(new DateOnly(2026, 8, 1), "Ostsee"));

        var photos = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Album, AlbumPath = "2024/2024.12.24 Weihnachten" }).Items;
        await AlbumService.MovePhotosAsync([.. photos.Select(photo => photo.Id)], path);
        Assert.True(File.Exists(Path.Combine(folder, "2026", "2026.08.01 Ostsee", "DSC_0830.JPG.xmp")), "the sidecar moves with its photo");

        var renamed = await AlbumService.RenameAsync(path, new DateOnly(2026, 8, 2), "Ostsee mit Oma");
        Assert.Equal("2026/2026.08.02 Ostsee mit Oma", renamed);
        Assert.Equal(3, AlbumService.Find(renamed)!.PhotoCount);
        Assert.Equal(3, TestData.Photo("DSC_0830.JPG").Marks.Rating);
    }

    [Fact]
    public async Task The_trash_keeps_photos_with_their_sidecars_until_it_is_emptied()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var photo = TestData.Photo("IMG_2047.JPG");

        await TrashService.TrashPhotosAsync([photo.Id]);
        Assert.False(File.Exists(Path.Combine(folder, "2024", "2024.07.14 Sommer am See", "IMG_2047.JPG")));
        Assert.Equal(16, CatalogService.Count(PhotoScope.All));
        var trash = await TrashService.ListAsync();
        var entry = Assert.Single(trash);
        Assert.Equal("2024/2024.07.14 Sommer am See/IMG_2047.JPG", entry.OriginalPath);

        await TrashService.RestoreAsync(trash);
        var back = TestData.Photo("IMG_2047.JPG");
        Assert.Equal(5, back.Marks.Rating);
        Assert.True(back.IsEdited);

        await TrashService.TrashPhotosAsync([back.Id]);
        await TrashService.EmptyAsync();
        Assert.Empty(await TrashService.ListAsync());
        Assert.Empty(Directory.GetFiles(LibraryLayout.TrashDirectory(folder), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Collections_are_files_of_the_library_and_follow_their_photos()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var best = await CollectionService.SaveAsync(null, "Fotobuch", "Für Oma", null);
        var photo = TestData.Photo("P1050140.JPG");
        await CollectionService.AddAsync(best.Id, [photo.Id, TestData.Photo("IMG_2060.JPG").Id]);
        var smart = await CollectionService.SaveAsync(null, "Fünf Sterne", "", new PhotoFilter { MinRating = 5 });

        Assert.True(File.Exists(LibraryFiles.CollectionFile(folder, best.Id)));
        Assert.Equal(2, CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Collection, CollectionId = best.Id }).TotalCount);
        Assert.Equal(3, CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Collection, CollectionId = smart.Id }).TotalCount);

        // a photo that moves stays in its collection
        await AlbumService.MovePhotosAsync([photo.Id], "2026/2026.06.01 Neues Album");
        Assert.Contains("2026/2026.06.01 Neues Album/P1050140.JPG", CollectionService.Find(best.Id)!.Items);

        // another computer sees the collection
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(folder);
        Assert.Equal(2, CollectionService.List().Count);
        Assert.Equal(2, CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Collection, CollectionId = best.Id }).TotalCount);
    }

    [MagickFact]
    public async Task The_import_suggests_albums_by_named_folder_and_by_day_and_skips_what_the_library_has()
    {
        var library = _data.Samples();
        var card = _data.Samples("Karte");
        await TestData.OpenFolderAsync(library);
        var lisbon = Path.Combine(_data.Folder, "Telefon");
        Directory.CreateDirectory(lisbon);
        File.Copy(Path.Combine(card, "2026", "2026.03.08 Städtetrip Lissabon", "PXL_20260308_101500.jpg"), Path.Combine(lisbon, "PXL_20260308_101500.jpg"));
        File.Copy(Path.Combine(card, "2025", "2025.09.20 Hochzeit Lena und Tom", "IMG_5310.JPG"), Path.Combine(lisbon, "IMG_9999.JPG"));

        var plan = await ImportService.AnalyzeAsync(lisbon);
        Assert.Equal(2, plan.FileCount);
        Assert.Equal(1, plan.DuplicateCount);
        var lisbonDay = plan.Groups.Single(group => group.Date == new DateOnly(2026, 3, 8));
        Assert.Equal("2026/2026.03.08 Städtetrip Lissabon", lisbonDay.ExistingAlbumPath);
        Assert.False(lisbonDay.Items.Single().IsSelected);

        var wedding = plan.Groups.Single(group => group.Date == new DateOnly(2025, 9, 20));
        var renamed = plan with { Groups = [.. plan.Groups.Select(group => group == wedding ? group with { Title = "Hochzeit Nachzügler", ExistingAlbumPath = "" } : group)] };
        var result = await ImportService.RunAsync(renamed, move: false);

        Assert.Equal(1, result.Imported);
        Assert.Equal(["2025/2025.09.20 Hochzeit Nachzügler"], result.Albums.Where(album => album.Contains("Nachzügler", StringComparison.Ordinal)));
        Assert.True(File.Exists(Path.Combine(library, "2025", "2025.09.20 Hochzeit Nachzügler", "IMG_9999.JPG")));
        Assert.True(File.Exists(Path.Combine(lisbon, "IMG_9999.JPG")), "copying leaves the card as it is");
        Assert.Equal(18, CatalogService.Count(PhotoScope.All));
    }

    [Fact]
    public void A_named_folder_is_one_album_the_rest_goes_by_day()
    {
        ImportItem Item(string folder, DateTime taken) => new() { SourceFolder = folder, FileName = $"{taken:HHmmss}.jpg", TakenDate = taken };
        var groups = ImportService.Suggest(
        [
            Item("2010 Urlaub Berlin/20100127", new DateTime(2010, 1, 27, 10, 0, 0)),
            Item("2010 Urlaub Berlin/20100128", new DateTime(2010, 1, 28, 10, 0, 0)),
            Item("DCIM/100CANON", new DateTime(2026, 5, 1, 9, 0, 0)),
            Item("DCIM/100CANON", new DateTime(2026, 5, 1, 18, 0, 0)),
            Item("DCIM/100CANON", new DateTime(2026, 5, 2, 9, 0, 0)),
        ], []);

        Assert.Equal(3, groups.Count);
        var berlin = groups[0];
        Assert.Equal(("Urlaub Berlin", new DateOnly(2010, 1, 1), 2), (berlin.Title, berlin.Date!.Value, berlin.Items.Count));
        Assert.Equal([new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 2)], groups.Skip(1).Select(group => group.Date!.Value));
    }

    [MagickFact]
    public async Task An_export_is_developed_resized_named_and_keeps_the_date_and_camera()
    {
        await TestData.OpenFolderAsync(_data.Samples(width: 1200));
        var photo = TestData.Photo("P1050140.JPG");
        var preset = new ExportPreset { Name = "Web", Format = ExportFormat.Jpeg, Quality = 85, LongEdge = 600, FileNamePattern = "{album} {n}", Watermark = "© Anna" };
        var folder = Path.Combine(_data.Folder, "Export");

        var result = await ExportService.ExportAsync([photo.Id], preset, folder);

        Assert.Equal(1, result.Exported);
        var file = Assert.Single(Directory.GetFiles(folder));
        Assert.Equal("2025.05.03 Wanderung im Harz 001.jpg", Path.GetFileName(file));
        using var stream = File.OpenRead(file);
        var metadata = Core.Imaging.MetadataReader.Read(stream, MediaFormats.Of(file)!);
        Assert.Equal(600, Math.Max(metadata.Width, metadata.Height));
        Assert.Equal(photo.TakenDate, metadata.TakenDate);
        Assert.Equal("FUJIFILM X-T5", metadata.CameraModel);
    }

    [Fact]
    public async Task The_policy_stops_deleting_and_a_locked_configuration_stops_new_libraries()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        AccessPolicy.UsePolicyReaderForTests(name => name is "DisableDelete" or "LockConfiguration");

        await Assert.ThrowsAsync<BusinessException>(() => TrashService.TrashPhotosAsync([TestData.Photo("IMG_2041.JPG").Id]));
        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.DeleteAsync("2024/2024.12.24 Weihnachten"));
        Assert.Throws<BusinessException>(() => LibraryService.Save(new LibraryInput { Name = "Zweite", Kind = LibraryKind.Folder, FolderPath = folder }));
        Assert.Equal(17, CatalogService.Count(PhotoScope.All));
    }

    [Fact]
    public void A_library_needs_a_name_and_a_place_that_exists()
    {
        var missing = Assert.Throws<BusinessException>(() => LibraryService.Save(new LibraryInput { Name = "Fotos", Kind = LibraryKind.Folder, FolderPath = Path.Combine(_data.Folder, "gibt-es-nicht") }));
        Assert.Equal(nameof(LibraryInput.FolderPath), missing.Field);
        Assert.Equal(nameof(LibraryInput.Name), Assert.Throws<BusinessException>(() => LibraryService.Save(new LibraryInput { Kind = LibraryKind.Folder, FolderPath = _data.Folder })).Field);
        Assert.Equal(nameof(LibraryInput.ShareAddress), Assert.Throws<BusinessException>(() => LibraryService.Save(new LibraryInput { Name = "NAS", Kind = LibraryKind.NetworkShare, ShareAddress = "nas" })).Field);
        Assert.Equal(nameof(LibraryInput.RemoteLibraryId), Assert.Throws<BusinessException>(() => LibraryService.Save(new LibraryInput { Name = "MP", Kind = LibraryKind.MatPhoto, ServerUrl = "https://photo.example.com" })).Field);
    }
}

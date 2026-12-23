using MatPhoto.Core.Business;
using MatPhoto.Core.Models;
using MatPhoto.Core.Sources;

namespace MatPhoto.Tests;

/// <summary>MatPhoto as a library: the sign-in with a code, the photos and their marks from the server, changes both ways, the trash – against <see cref="FakeMatPhoto"/>.</summary>
public sealed class MatPhotoTests : IDisposable
{
    private const string Server = "https://photo.example.com";
    private readonly TestData _data = new();
    private readonly FakeMatPhoto _server = new();

    public MatPhotoTests()
    {
        MatPhotoClient.HandlerFactory = () => _server;
    }

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task The_sign_in_waits_for_the_code_and_lists_the_libraries_of_the_account()
    {
        var start = await LibraryService.StartMatPhotoSignInAsync(Server);
        Assert.Equal("WXYZ-1234", start.UserCode);
        var waiting = LibraryService.WaitForMatPhotoSignInAsync(Server, start);
        await Task.Delay(300);
        Assert.False(waiting.IsCompleted);

        _server.Approve();
        var token = await waiting;
        Assert.Equal(("anna@example.com", FakeMatPhoto.Token), (token.AccountName, token.Token));
        var libraries = await LibraryService.ListMatPhotoLibrariesAsync(Server, token.Token);
        Assert.Equal("Familie", Assert.Single(libraries).Name);
    }

    [Fact]
    public async Task A_library_of_matphoto_shows_its_photos_and_writes_marks_to_the_server()
    {
        await OpenAsync();
        Assert.Equal(3, CatalogService.Count(PhotoScope.All));
        var photo = TestData.Photo("IMG_2041.JPG");
        Assert.Equal(("1", 4, "2024/2024.07.14 Sommer am See"), (photo.RemoteId, photo.Marks.Rating, photo.AlbumPath));
        Assert.Null(LibraryService.CurrentRoot);

        await CatalogService.SetRatingAsync([photo.Id], 2);
        await CatalogService.SetFlagAsync([photo.Id], PhotoFlag.Pick);
        await DevelopService.SaveAsync(photo.Id, new DevelopSettings { Exposure = 0.7 });

        Assert.Equal((2, "pick"), (_server.Media("1").Marks!.Rating, _server.Media("1").Marks!.Flag));
        Assert.Equal(0.7, _server.Media("1").Develop!.Exposure);
        Assert.Contains("PUT libraries/7/media/1/marks", _server.Requests);
        Assert.True(TestData.Photo("IMG_2041.JPG").IsEdited);
    }

    [Fact]
    public async Task Changes_of_other_devices_arrive_through_the_change_feed()
    {
        await OpenAsync();
        Assert.False(await LibraryService.PollAsync());

        _server.ChangeFromElsewhere("3", 5);

        Assert.True(await LibraryService.PollAsync());
        Assert.Equal(5, TestData.Photo("P1050101.JPG").Marks.Rating);
    }

    [Fact]
    public async Task A_photo_changed_or_moved_elsewhere_keeps_its_id_in_the_index()
    {
        // the photo view and the grid hold the ids: a change that comes through the change feed must not give the photo a new one
        await OpenAsync();
        var rated = TestData.Photo("P1050101.JPG");
        var moved = TestData.Photo("IMG_2047.JPG");

        _server.ChangeFromElsewhere("3", 5);
        _server.MoveFromElsewhere("2", "2025/2025.05.03 Wanderung im Harz");
        Assert.True(await LibraryService.PollAsync());

        Assert.Equal((rated.Id, 5), (TestData.Photo("P1050101.JPG").Id, TestData.Photo("P1050101.JPG").Marks.Rating));
        var after = TestData.Photo("IMG_2047.JPG");
        Assert.Equal((moved.Id, "2025/2025.05.03 Wanderung im Harz"), (after.Id, after.AlbumPath));
        Assert.Equal(3, CatalogService.Count(PhotoScope.All));
        await CatalogService.SetRatingAsync([rated.Id], 1);
        Assert.Equal(1, _server.Media("3").Marks!.Rating);
    }

    [Fact]
    public async Task A_photo_that_takes_the_path_another_one_leaves_in_the_same_feed_keeps_its_id_and_leaves_no_second_row()
    {
        // photo 2 sorts before photo 1 (taken later): it takes photo 1's path, which photo 1 leaves in the same feed
        await OpenAsync();
        var (leaving, taking) = (TestData.Photo("IMG_2041.JPG"), TestData.Photo("IMG_2047.JPG"));
        _server.MoveFromElsewhere("1", "2025/2025.05.03 Wanderung im Harz");
        _server.MoveFromElsewhere("2", "2024/2024.07.14 Sommer am See", "IMG_2041.JPG");
        Assert.True(await LibraryService.PollAsync());

        var photos = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items;
        Assert.Equal(3, photos.Count);
        Assert.Equal(["1", "2", "3"], photos.Select(photo => photo.RemoteId).Order());
        Assert.Equal(("1", "2025/2025.05.03 Wanderung im Harz/IMG_2041.JPG"), (CatalogService.Find(leaving.Id)?.RemoteId, CatalogService.Find(leaving.Id)?.Path));
        Assert.Equal(("2", "2024/2024.07.14 Sommer am See/IMG_2041.JPG"), (CatalogService.Find(taking.Id)?.RemoteId, CatalogService.Find(taking.Id)?.Path));
        Assert.DoesNotContain(photos, photo => photo.FileName == "IMG_2047.JPG");
    }

    [Fact]
    public async Task Photos_that_swap_their_paths_keep_their_ids()
    {
        // the photo view holds a local id: after the swap it still means the same photo, and a change goes to that photo on the server
        await OpenAsync();
        var (first, second) = (TestData.Photo("IMG_2041.JPG"), TestData.Photo("IMG_2047.JPG"));
        _server.MoveFromElsewhere("1", "2024/2024.07.14 Sommer am See", "IMG_2047.JPG");
        _server.MoveFromElsewhere("2", "2024/2024.07.14 Sommer am See", "IMG_2041.JPG");
        Assert.True(await LibraryService.PollAsync());

        Assert.Equal(("1", "IMG_2047.JPG", 4), (CatalogService.Find(first.Id)?.RemoteId, CatalogService.Find(first.Id)?.FileName, CatalogService.Find(first.Id)?.Marks.Rating));
        Assert.Equal(("2", "IMG_2041.JPG", 5), (CatalogService.Find(second.Id)?.RemoteId, CatalogService.Find(second.Id)?.FileName, CatalogService.Find(second.Id)?.Marks.Rating));
        Assert.Equal(3, CatalogService.Count(PhotoScope.All));
        await CatalogService.SetRatingAsync([first.Id], 1);
        Assert.Equal((1, 5), (_server.Media("1").Marks!.Rating, _server.Media("2").Marks!.Rating));
    }

    [Fact]
    public async Task Two_photos_moved_onto_names_that_differ_only_in_case_do_not_stop_the_watching()
    {
        // the index compares paths without case; a server on a case-sensitive disk may have both
        await OpenAsync();
        _server.MoveFromElsewhere("1", "2026/2026.06.01 Neu", "img_9.jpg");
        _server.MoveFromElsewhere("3", "2026/2026.06.01 Neu", "IMG_9.JPG");

        Assert.True(await LibraryService.PollAsync());

        Assert.Single(CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items, photo => photo.Path.Equals("2026/2026.06.01 Neu/IMG_9.JPG", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, CatalogService.Count(PhotoScope.All));
    }

    [Fact]
    public async Task Thumbnails_come_from_the_server_and_photos_move_and_go_to_its_trash()
    {
        await OpenAsync();
        var photo = TestData.Photo("IMG_2047.JPG");
        var thumbnail = await ThumbnailService.GetThumbnailAsync(photo);
        Assert.NotNull(thumbnail);
        Assert.Contains("GET libraries/7/media/2/thumb", _server.Requests);

        await AlbumService.MovePhotosAsync([photo.Id], "2025/2025.05.03 Wanderung im Harz");
        Assert.Equal("2025/2025.05.03 Wanderung im Harz", _server.Media("2").AlbumPath);
        Assert.Equal("2025/2025.05.03 Wanderung im Harz", TestData.Photo("IMG_2047.JPG").AlbumPath);

        await TrashService.TrashPhotosAsync([TestData.Photo("IMG_2047.JPG").Id]);
        Assert.Equal(2, CatalogService.Count(PhotoScope.All));
        var trash = await TrashService.ListAsync();
        await TrashService.RestoreAsync(trash);
        Assert.Equal(3, CatalogService.Count(PhotoScope.All));
    }

    [Fact]
    public async Task A_photo_matphoto_cannot_move_stays_and_the_others_keep_their_ids_at_the_new_place()
    {
        await OpenAsync();
        var (stays, goes) = (TestData.Photo("IMG_2041.JPG"), TestData.Photo("IMG_2047.JPG"));
        _server.Stuck.Add("1");

        var change = await AlbumService.MovePhotosAsync([stays.Id, goes.Id], "2025/2025.05.03 Wanderung im Harz");

        // MatPhoto answers only the error: its change feed says what moved
        Assert.Equal((1, stays.Id, "IMG_2041.JPG: Die Datei ist gesperrt"), (change.Done, Assert.Single(change.Failed).Id, change.Failed[0].Text));
        Assert.Equal(stays.AlbumPath, CatalogService.Find(stays.Id)!.AlbumPath);
        Assert.Equal("2025/2025.05.03 Wanderung im Harz", CatalogService.Find(goes.Id)!.AlbumPath);

        change = await TrashService.TrashPhotosAsync([stays.Id, goes.Id]);
        Assert.Equal((1, stays.Id), (change.Done, Assert.Single(change.Failed).Id));
        Assert.NotNull(CatalogService.Find(stays.Id));
        Assert.Null(CatalogService.Find(goes.Id));

        // and nothing goes into an album another device put into the trash
        _server.Stuck.Clear();
        _server.TrashAlbumFromElsewhere("2025/2025.05.03 Wanderung im Harz");
        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MovePhotosAsync([stays.Id], "2025/2025.05.03 Wanderung im Harz"));
    }

    [Fact]
    public async Task A_move_into_matphoto_that_is_stopped_tells_what_moved_until_then()
    {
        await OpenAsync();
        var (first, second) = (TestData.Photo("IMG_2041.JPG"), TestData.Photo("IMG_2047.JPG"));
        using var stop = new CancellationTokenSource();
        _server.MediaMoved = stop.Cancel;

        var change = await AlbumService.MovePhotosAsync([first.Id, second.Id], "2025/2025.05.03 Wanderung im Harz", cancellationToken: stop.Token);

        // MatPhoto has moved them: the index knows it, and so does the person
        Assert.Equal((2, 0), (change.Done, change.Failed.Count));
        Assert.Equal("2025/2025.05.03 Wanderung im Harz", CatalogService.Find(first.Id)!.AlbumPath);
        Assert.Equal("2025/2025.05.03 Wanderung im Harz", CatalogService.Find(second.Id)!.AlbumPath);
    }

    [Fact]
    public async Task A_big_move_goes_to_matphoto_in_blocks_can_be_stopped_between_them_and_is_taken_back()
    {
        await OpenAsync();
        var before = MatPhotoSource.MoveBlock;
        MatPhotoSource.MoveBlock = 1;
        try
        {
            var photos = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Album, AlbumPath = "2024/2024.07.14 Sommer am See" }).Items;
            Assert.True(photos.Count >= 2);
            using var stop = new CancellationTokenSource();
            _server.MediaMoved = stop.Cancel;

            var change = await AlbumService.MovePhotosAsync([.. photos.Select(photo => photo.Id)], "2025/2025.05.03 Wanderung im Harz", cancellationToken: stop.Token);

            // the block under way counts, the next ones never leave
            Assert.Equal((1, 0, true), (change.Done, change.Failed.Count, change.IsStopped));
            Assert.Equal(photos.Count - 1, photos.Count(photo => CatalogService.Find(photo.Id)!.AlbumPath == photo.AlbumPath));

            _server.MediaMoved = null;
            var back = await AlbumService.UndoAsync(change.Undo!);
            Assert.Equal((1, 0), (back.Done, back.Failed.Count));
            Assert.All(photos, photo => Assert.Equal(photo.Path, CatalogService.Find(photo.Id)!.Path));
        }
        finally
        {
            MatPhotoSource.MoveBlock = before;
        }
    }

    [Fact]
    public async Task A_live_photo_is_uploaded_under_a_name_no_photo_of_the_album_has()
    {
        await OpenAsync();
        var card = Directory.CreateDirectory(Path.Combine(_data.Folder, "Karte")).FullName;
        SamplePhotos.Write(Path.Combine(_data.Folder, "Muster"), 320);
        File.Copy(Path.Combine(_data.Folder, "Muster", "2024", "2024.07.14 Sommer am See", "IMG_2041.JPG"), Path.Combine(card, "IMG_2041.JPG"));
        SamplePhotos.WriteVideo(Path.Combine(card, "IMG_2041.MOV"));

        var plan = await ImportService.AnalyzeAsync(card);
        var result = await ImportService.RunAsync(plan with { Groups = [Assert.Single(plan.Groups) with { ExistingAlbumPath = "2024/2024.07.14 Sommer am See" }] }, move: false);

        Assert.Equal((1, 0), (result.Imported, result.Failed));
        Assert.Equal(["IMG_2041 (2).JPG", "IMG_2041 (2).MOV"], _server.Uploads.Select(upload => upload.FileName));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_empty_album_gone_elsewhere_goes_here_too_when_the_feed_says_albums_changed(bool tells)
    {
        _server.TellsAlbumsChanged = tells;
        _server.AlbumFoundByScan("2024/2024.09.01 Leer");
        await OpenAsync();
        Assert.Contains(AlbumService.List(), album => album.Path == "2024/2024.09.01 Leer");

        // no name tells of an album that is gone, and the changed photo is the only news
        _server.TrashAlbumFromElsewhere("2024/2024.09.01 Leer");
        _server.ChangeFromElsewhere("3", 5);
        Assert.True(await LibraryService.PollAsync());

        // an older MatPhoto does not say it: the album stays until the next scan
        Assert.Equal(!tells, AlbumService.List().Any(album => album.Path == "2024/2024.09.01 Leer"));
    }

    [Fact]
    public async Task A_library_that_may_only_be_read_refuses_changes()
    {
        _server.CanWrite = false;
        await OpenAsync();
        Assert.False(LibraryService.CanWrite);
        await Assert.ThrowsAsync<BusinessException>(() => CatalogService.SetRatingAsync([TestData.Photo("IMG_2041.JPG").Id], 1));
    }

    [Fact]
    public void The_policy_can_switch_matphoto_off()
    {
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableMatPhoto");
        Assert.Throws<BusinessException>(() => LibraryService.Save(new LibraryInput
        {
            Name = "Familie",
            Kind = LibraryKind.MatPhoto,
            ServerUrl = Server,
            RemoteLibraryId = FakeMatPhoto.LibraryId,
            Token = FakeMatPhoto.Token,
        }));
    }

    [Fact]
    public async Task In_matphoto_oeffnen_goes_to_the_albums_of_the_library_and_to_the_photo_in_the_viewer_of_matphotos_web_pages()
    {
        // the library: MatPhoto's albums of its storage (Pages/Albums/Index, ?storage=), also from an address with a slash or a path in front of the app
        var library = new Library { Name = "Familie", Kind = LibraryKind.MatPhoto, ServerUrl = Server, RemoteLibraryId = FakeMatPhoto.LibraryId };
        Assert.Equal("https://photo.example.com/Albums?storage=7", LibraryService.WebUrl(library));
        Assert.Equal("https://nas.local:8443/matphoto/Albums?storage=7", LibraryService.WebUrl(library with { ServerUrl = " https://nas.local:8443/matphoto/ " }));

        // the form before a library is chosen: the albums of the server; no address yet, or none of the web: nothing to open
        Assert.Equal("https://photo.example.com/Albums", LibraryService.MatPhotoWebUrl(Server + "/", null));
        Assert.Equal("https://photo.example.com/Albums?storage=a%20b", LibraryService.MatPhotoWebUrl(Server, "a b"));
        Assert.Null(LibraryService.MatPhotoWebUrl("", "7"));
        Assert.Null(LibraryService.MatPhotoWebUrl("photo.example.com", "7"));
        Assert.Null(LibraryService.MatPhotoWebUrl("ftp://photo.example.com", "7"));

        // a library of a folder or a share has no page in MatPhoto
        Assert.Null(LibraryService.WebUrl(library with { Kind = LibraryKind.Folder, ServerUrl = "", FolderPath = _data.Folder }));
        Assert.Null(LibraryService.WebUrl(library with { Kind = LibraryKind.NetworkShare, ServerUrl = "", ShareAddress = @"\\nas\fotos" }));

        // a photo: the timeline with the photo open in the viewer (Pages/Photos/Index; wwwroot/js/photos.js opens #m<media id>) – the id of the app API
        await OpenAsync();
        var photo = TestData.Photo("IMG_2041.JPG");
        Assert.Equal("https://photo.example.com/Photos#m1", CatalogService.WebUrl(photo));
        Assert.Equal("https://photo.example.com/Albums?storage=7", CatalogService.WebUrl(photo with { RemoteId = "x-1" }));
        Assert.Null(CatalogService.WebUrl(photo with { RemoteId = null }));
        Assert.Null(CatalogService.WebUrl(library with { Kind = LibraryKind.Folder, ServerUrl = "", FolderPath = _data.Folder }, photo));

        // with MatPhoto switched off by the policy there is nothing to open
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableMatPhoto");
        Assert.Null(LibraryService.WebUrl(library));
        Assert.Null(CatalogService.WebUrl(photo));
    }

    private static async Task OpenAsync()
    {
        var library = LibraryService.Save(new LibraryInput
        {
            Name = "Familie",
            Kind = LibraryKind.MatPhoto,
            ServerUrl = Server,
            RemoteLibraryId = FakeMatPhoto.LibraryId,
            AccountName = "anna@example.com",
            Token = FakeMatPhoto.Token,
        });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
    }
}

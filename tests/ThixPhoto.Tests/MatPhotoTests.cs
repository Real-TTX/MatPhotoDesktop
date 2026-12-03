using ThixPhoto.Core.Business;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Sources;

namespace ThixPhoto.Tests;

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

using ThixPhoto.Core.Business;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Sources;

namespace ThixPhoto.Tests;

/// <summary>
/// The fifth round of the update's checks, in a MatPhoto library: a development MatPhoto says it could not read (<c>developRead</c> false), or one asked for
/// while MatPhoto cannot be reached, is never copied (a paste of it would write 0 over Lightroom's values) and the photo view opens it with a doubt; the
/// answer for one photo moves a photo MatPhoto moved and never brings back one that moved or left while it was under way; a picture MatPhoto could not
/// develop is shown but never kept.
/// </summary>
public sealed class Round4CoreTests : IDisposable
{
    private const string Summer = "2024/2024.07.14 Sommer am See";
    private const string Harz = "2025/2025.05.03 Wanderung im Harz";

    /// <summary>What Lightroom keeps in a sidecar beyond ThixPhoto's older reading.</summary>
    private static readonly DevelopSettings Lightroom = new() { Exposure = 0.5, Texture = 30, ShadowHue = 210, ShadowSaturation = 25, NoiseReduction = 20 };

    /// <summary>What MatPhoto's record has from before its update.</summary>
    private static readonly DevelopSettings Older = new() { Exposure = 0.5 };

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    // ---- #23, E4: a development MatPhoto cannot read is not copied ---------------------------------------------------------

    [Fact]
    public async Task A_copy_of_a_development_matphoto_cannot_read_copies_nothing_so_no_paste_erases_lightrooms_values()
    {
        var server = await OpenMatPhotoAsync();
        server.Stale("1", Lightroom, Older);
        server.Stale("2", Lightroom, Older);
        await LibraryService.ScanAsync();

        // a star on photo 2: MatPhoto's answer tells the index the whole development of its sidecar
        var (source, target) = (TestData.Photo("IMG_2041.JPG"), TestData.Photo("IMG_2047.JPG"));
        await CatalogService.SetRatingAsync([target.Id], 3);
        Assert.Equal(Lightroom, DevelopService.Get(target.Id));

        // photo 1's sidecar cannot be read now (another program holds it): MatPhoto answers its older reading and says so – nothing is copied
        server.CannotRead("1");
        var refused = await Assert.ThrowsAsync<BusinessException>(() => DevelopService.GetToCopyAsync(source.Id));
        Assert.Equal("Die Entwicklung dieses Fotos kann MatPhoto gerade nicht lesen – Kopieren geht, sobald MatPhoto sie wieder gelesen hat.", refused.Message);
        Assert.Contains("GET libraries/7/media/1", server.Requests);
        Assert.Equal(Lightroom, server.Sidecar("2"));

        // the photo view opens it with what MatPhoto has, but says it may be incomplete
        var shown = await DevelopService.ReadAsync(source.Id);
        Assert.Equal((Older, false), (shown.Settings, shown.IsConfirmed));
        Assert.Contains("unvollständig", shown.Doubt);

        // once MatPhoto reads it again, the copy takes the whole development and a paste keeps Lightroom's values
        server.CannotRead("1", cannot: false);
        var copied = await DevelopService.GetToCopyAsync(source.Id);
        Assert.Equal(Lightroom, copied);
        Assert.True((await DevelopService.ReadAsync(source.Id)).IsConfirmed);
        await DevelopService.PasteAsync([target.Id], copied);
        Assert.Equal(Lightroom, server.Sidecar("2"));
    }

    [Fact]
    public async Task A_copy_while_matphoto_cannot_be_reached_copies_nothing_and_the_view_opens_the_photo_from_the_index()
    {
        var server = await OpenMatPhotoAsync();
        server.Stale("1", Lightroom, Older);
        await LibraryService.ScanAsync();
        var source = TestData.Photo("IMG_2041.JPG");

        server.IsDown = true;
        await Assert.ThrowsAsync<BusinessException>(() => LibraryService.ScanAsync());
        Assert.Equal(LibraryState.Offline, LibraryService.Status.State);
        var asked = server.Requests.Count;

        var refused = await Assert.ThrowsAsync<BusinessException>(() => DevelopService.GetToCopyAsync(source.Id));
        Assert.Equal("MatPhoto ist gerade nicht erreichbar – Kopieren geht, sobald die Verbindung wieder steht.", refused.Message);
        var shown = await DevelopService.ReadAsync(source.Id);
        Assert.Equal(Older, shown.Settings);
        Assert.Contains("nicht erreichbar", shown.Doubt);
        Assert.Equal(asked, server.Requests.Count);

        // back: the copy asks MatPhoto again
        server.IsDown = false;
        await LibraryService.ScanAsync();
        Assert.Equal(LibraryState.Ready, LibraryService.Status.State);
        Assert.Equal(Lightroom, await DevelopService.GetToCopyAsync(source.Id));
    }

    [Fact]
    public async Task A_matphoto_that_does_not_tell_whether_it_read_a_development_is_taken_as_read()
    {
        var server = await OpenMatPhotoAsync(new FakeMatPhoto(tellsDevelopRead: false));
        server.Stale("1", Lightroom, Older);
        Assert.Null(server.Media("1").DevelopRead);
        var source = TestData.Photo("IMG_2041.JPG");

        Assert.Equal(Lightroom, await DevelopService.GetToCopyAsync(source.Id));
        Assert.True((await DevelopService.ReadAsync(source.Id)).IsConfirmed);
    }

    // ---- #23: a photo MatPhoto moved before the index learned it ------------------------------------------------------------

    [Fact]
    public async Task A_photo_matphoto_moved_before_the_index_learned_it_is_copied_from_its_answer_and_moves_with_its_id()
    {
        var server = await OpenMatPhotoAsync();
        server.Stale("1", Lightroom, Older);
        server.MoveFromElsewhere("1", Harz);
        var source = TestData.Photo("IMG_2041.JPG");
        Assert.Equal(Summer, source.AlbumPath);

        // no poll yet: the answer for the photo says where it is now, and its development counts
        Assert.Equal(Lightroom, await DevelopService.GetToCopyAsync(source.Id));
        var moved = CatalogService.Find(source.Id);
        Assert.Equal((Harz, Lightroom), (moved?.AlbumPath, DevelopService.Get(source.Id)));
        Assert.Equal(3, CatalogService.Count(PhotoScope.All));

        // the change feed brings the move again: nothing changes
        Assert.True(await LibraryService.PollAsync());
        Assert.Equal((Harz, 3), (CatalogService.Find(source.Id)?.AlbumPath, CatalogService.Count(PhotoScope.All)));
    }

    // ---- Q2: the answer for one photo never brings back a photo that moved or left meanwhile ---------------------------------

    [Fact]
    public async Task An_answer_for_one_photo_never_brings_back_a_photo_moved_or_trashed_while_it_was_under_way()
    {
        var server = await OpenMatPhotoAsync();
        var photo = TestData.Photo("IMG_2041.JPG");

        // the copy asks for the photo; while MatPhoto answers, the photo is moved into another album here
        var copying = HeldCopy(server, photo.Id);
        await server.OnePhotoTaken!.Task;
        await AlbumService.MovePhotosAsync([photo.Id], Harz);
        server.HoldOnePhoto!.SetResult();
        await copying;

        var photos = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items;
        Assert.Equal(3, photos.Count);
        Assert.Equal(Harz, Assert.Single(photos, each => each.RemoteId == "1").AlbumPath);

        // and while it is trashed
        var moved = TestData.Photo("IMG_2041.JPG");
        copying = HeldCopy(server, moved.Id);
        await server.OnePhotoTaken!.Task;
        await TrashService.TrashPhotosAsync([moved.Id]);
        server.HoldOnePhoto!.SetResult();
        await copying;

        Assert.Equal(2, CatalogService.Count(PhotoScope.All));
        Assert.DoesNotContain(CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items, each => each.RemoteId == "1");
    }

    // ---- E3: a picture MatPhoto could not develop -----------------------------------------------------------------------

    [Fact]
    public async Task A_picture_matphoto_could_not_develop_is_shown_but_never_kept_and_the_developed_one_is_kept_once_it_comes()
    {
        var server = await OpenMatPhotoAsync();
        await DevelopService.SaveAsync(TestData.Photo("IMG_2047.JPG").Id, new DevelopSettings { Exposure = 0.4 }, DevelopSettings.Default);
        var photo = TestData.Photo("IMG_2047.JPG");
        int Fetched(string kind) => server.Requests.Count(request => request == $"GET libraries/7/media/2/{kind}");
        var cache = Path.Combine(AppPaths.LibraryDirectory(LibraryService.Current!.Id), "cache");
        var previews = Path.Combine(AppPaths.LibraryDirectory(LibraryService.Current!.Id), "previews");
        int Kept(string folder) => Directory.Exists(folder) ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length : 0;

        // the server cannot develop the photo now (its original is on a NAS that sleeps): it sends the undeveloped picture, marked so
        server.CannotDevelop("2");
        var standIn = await ThumbnailService.GetThumbnailPictureAsync(photo);
        Assert.True(standIn is { IsStandIn: true, Jpeg.Length: > 0 });
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(photo));
        Assert.NotNull(await ThumbnailService.GetPreviewAsync(photo));
        Assert.NotNull(await ThumbnailService.GetPreviewAsync(photo));
        Assert.Equal((2, 2), (Fetched("thumb"), Fetched("preview")));
        Assert.Equal((0, 0), (Kept(cache), Kept(previews)));

        // it can again: the developed pictures are kept per their version
        server.CannotDevelop("2", cannot: false);
        Assert.False((await ThumbnailService.GetThumbnailPictureAsync(photo))!.IsStandIn);
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(photo));
        Assert.NotNull(await ThumbnailService.GetPreviewAsync(photo));
        Assert.NotNull(await ThumbnailService.GetPreviewAsync(photo));
        Assert.Equal((3, 3), (Fetched("thumb"), Fetched("preview")));
        Assert.Equal((1, 1), (Kept(cache), Kept(previews)));
    }

    // ---- Plumbing ------------------------------------------------------------------------------------------------------

    /// <summary>"Entwicklung kopieren" of a photo whose answer MatPhoto takes now and sends once the test lets it (<see cref="FakeMatPhoto.HoldOnePhoto"/>).</summary>
    private static Task HeldCopy(FakeMatPhoto server, long id)
    {
        server.OnePhotoTaken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.HoldOnePhoto = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return Task.Run(() => DevelopService.GetToCopyAsync(id));
    }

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
}

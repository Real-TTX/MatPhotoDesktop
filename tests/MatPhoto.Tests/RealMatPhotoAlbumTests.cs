using MatPhoto.Core.Business;
using MatPhoto.Core.Models;
using MatPhoto.Core.Sources;

namespace MatPhoto.Tests;

/// <summary>
/// Moving photos between the albums of a MatPhoto library against a REAL MatPhoto – only when asked for: <c>MATPHOTO_REAL_SERVER</c>, <c>MATPHOTO_REAL_TOKEN</c>
/// and <c>MATPHOTO_REAL_ALBUM</c> (the path of an album with at least six photos, Live Photos among them): photos into a new album, back with "Rückgängig", into
/// an album that is there, two albums merged. Every photo is in one album at the end, as at the beginning. Never against a MatPhoto in use; CI never runs it.
/// </summary>
public sealed class RealMatPhotoAlbumTests : IDisposable
{
    private static readonly string? Server = Environment.GetEnvironmentVariable("MATPHOTO_REAL_SERVER");
    private static readonly string? Token = Environment.GetEnvironmentVariable("MATPHOTO_REAL_TOKEN");
    private static readonly string? Album = Environment.GetEnvironmentVariable("MATPHOTO_REAL_ALBUM");

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    private static IReadOnlyList<long> In(string album) => CatalogService.Ids(new PhotoQuery { Scope = PhotoScope.Album, AlbumPath = album });

    [RealMatPhotoFact]
    public async Task Photos_move_go_back_and_two_albums_become_one_on_the_real_matphoto()
    {
        using (var client = MatPhotoClient.Create(Server!, Token))
        {
            var remote = (await client.GetLibrariesAsync(CancellationToken.None))[0];
            var library = LibraryService.Save(new LibraryInput
            {
                Name = remote.Name, Kind = LibraryKind.MatPhoto, ServerUrl = Server!, RemoteLibraryId = remote.Id, AccountName = "real-server test", Token = Token,
                AlbumDateFormat = remote.AlbumDateFormat,
            });
            await LibraryService.OpenAsync(library.Id);
        }

        await LibraryService.ScanAsync();
        var before = In(Album!).Order().ToList();
        Assert.True(before.Count >= 6, $"{Album}: {before.Count}");
        var all = CatalogService.Ids(new PhotoQuery()).Count;

        // into a new album, and back
        var chosen = before.Take(4).ToList();
        var (made, change) = await AlbumService.CreateWithPhotosAsync(chosen, new DateOnly(2026, 1, 2), "Probe Desktop");
        Assert.NotNull(made);
        Assert.Equal((4, 0), (change.Done, change.Failed.Count));
        await LibraryService.ScanAsync();
        Assert.Equal((4, before.Count - 4), (In(made).Count, In(Album!).Count));
        var back = await AlbumService.UndoAsync(AlbumService.LastStep!);
        Assert.Empty(back.Failed);
        await LibraryService.ScanAsync();
        Assert.Equal((0, before.Count), (In(made).Count, In(Album!).Count));

        // again, two more after them, then the new album into the old one
        (made, change) = await AlbumService.CreateWithPhotosAsync(In(Album!).Take(3).ToList(), new DateOnly(2026, 1, 3), "Probe Desktop 2");
        Assert.Equal((3, 0), (change.Done, change.Failed.Count));
        change = await AlbumService.MovePhotosAsync(In(Album!).Take(2).ToList(), made!);
        Assert.Equal((2, 0), (change.Done, change.Failed.Count));
        await LibraryService.ScanAsync();
        Assert.Equal((5, before.Count - 5), (In(made!).Count, In(Album!).Count));
        change = await AlbumService.MergeAsync(made!, Album!);
        Assert.Empty(change.Failed);
        await LibraryService.ScanAsync();
        Assert.Equal((0, before.Count, all), (In(made!).Count, In(Album!).Count, CatalogService.Ids(new PhotoQuery()).Count));
    }

    [AttributeUsage(AttributeTargets.Method)]
    private sealed class RealMatPhotoFactAttribute : FactAttribute
    {
        public RealMatPhotoFactAttribute()
        {
            if (string.IsNullOrEmpty(Server) || string.IsNullOrEmpty(Token) || string.IsNullOrEmpty(Album))
            {
                Skip = "no real MatPhoto (MATPHOTO_REAL_SERVER, MATPHOTO_REAL_TOKEN, MATPHOTO_REAL_ALBUM)";
            }
        }
    }
}

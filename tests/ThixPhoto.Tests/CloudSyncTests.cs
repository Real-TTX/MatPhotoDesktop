using ThixPhoto.Core.Business;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Tests;

/// <summary>
/// ThixCloud (MatCloud, app "photo"): the libraries and presets of one computer appear on the other – never a password or token – and a deletion is a tombstone.
/// Against <see cref="FakeCloud"/>.
/// </summary>
public sealed class CloudSyncTests : IDisposable
{
    private const string Server = "https://cloud.example.com";
    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();

    public CloudSyncTests()
    {
        CloudClient.HandlerForTests = () => _cloud;
    }

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task Libraries_and_presets_reach_the_other_computer_without_their_secrets()
    {
        var nas = _data.Samples("NAS");
        await CloudSyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "Anna-PC");
        var library = LibraryService.Save(new LibraryInput { Name = "Familienfotos", Kind = LibraryKind.Folder, FolderPath = nas });
        LibraryService.Save(new LibraryInput { Name = "Archiv", Kind = LibraryKind.NetworkShare, ShareAddress = @"\\nas\archiv", UserName = "anna", Password = "nas-geheim" });
        PresetService.EnsureDefaults();
        var mine = PresetService.SaveDevelop(null, "Mein Look", "Eigene", new DevelopSettings { Contrast = 30, Vibrance = 15 });
        await CloudSyncService.SyncOnceAsync();

        Assert.DoesNotContain(_cloud.Live("libraries"), item => item.Data!.Contains("nas-geheim", StringComparison.Ordinal));
        Assert.Equal(2, _cloud.Live("libraries").Count);

        _data.UseComputer("ben-pc");
        CloudSyncService.ResetForTests();
        await CloudSyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "Ben-Laptop");
        await CloudSyncService.SyncOnceAsync();

        Assert.Equal(["Archiv", "Familienfotos"], LibraryService.List().Select(each => each.Name).Order());
        Assert.False(LibraryService.List().Single(each => each.Name == "Archiv").HasSecret, "the password stays on Anna's computer");
        Assert.Equal(nas, LibraryService.Find(library.Id)!.FolderPath);
        Assert.Equal(30, PresetService.FindDevelop(mine.Id)!.Settings.Contrast);
    }

    [Fact]
    public async Task A_removed_library_goes_on_every_computer_but_its_photos_stay()
    {
        var nas = _data.Samples("NAS");
        await CloudSyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "Anna-PC");
        var library = LibraryService.Save(new LibraryInput { Name = "Familienfotos", Kind = LibraryKind.Folder, FolderPath = nas });
        await CloudSyncService.SyncOnceAsync();

        _data.UseComputer("ben-pc");
        CloudSyncService.ResetForTests();
        await CloudSyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "Ben-Laptop");
        await CloudSyncService.SyncOnceAsync();
        LibraryService.Delete(library.Id);
        await CloudSyncService.SyncOnceAsync();

        _data.UseComputer("anna-pc");
        CloudSyncService.ResetForTests();
        await CloudSyncService.SyncOnceAsync();
        Assert.Empty(LibraryService.List());
        Assert.Equal(17, Directory.GetFiles(nas, "*.*", SearchOption.AllDirectories).Count(file => !file.EndsWith(".xmp", StringComparison.Ordinal) && !file.Contains(".thixphoto", StringComparison.Ordinal)));
    }
}

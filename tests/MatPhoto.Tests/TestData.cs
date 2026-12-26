using MatCloud.Contract;
using MatPhoto.Core.Business;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Platform;
using MatPhoto.Core.Sources;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace MatPhoto.Tests;

/// <summary>
/// Every test gets its own data folder (one per "computer"), no libraries, a token store in memory and no machine policies. Nothing a test does touches the real
/// data, settings, Keychain or registry, and no file is opened, shown or moved to the trash by the system.
/// </summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        Folder = Path.Combine(Path.GetTempPath(), "matphoto-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        Database.Close();
        TokenStore.UseMemoryForTests(true);
        CloudHandoff.Folder = Path.Combine(Folder, "handoff"); // never the sign-in a real MatLauncher left
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        CloudClient.HandlerForTests = null;
        MatPhotoClient.HandlerFactory = () => null;
        ImportService.ServerPollInterval = TimeSpan.FromMilliseconds(10);
        ImportService.ServerArrivalPatience = TimeSpan.FromSeconds(10);
        MatPhotoClient.IdleTimeout = TimeSpan.FromSeconds(60);
        MatPhotoClient.PreparationPatience = TimeSpan.FromMinutes(2);
        MatPhotoSource.StreamAbove = 64L * 1024 * 1024;
        MatPhotoSource.DownloadLimit = 2L * 1024 * 1024 * 1024;
        AiClient.HandlerFactory = () => null;
        AiService.ResetForTests();
        FaceService.WaitForBackgroundAsync().GetAwaiter().GetResult();
        FaceService.AnalyzerForTests = null;
        FaceService.FindForTests = null;
        FaceService.ResetForTests();
        FileSystemActions.ForTests = (action, path) => Actions.Add((action, path));
        CloudSyncService.ResetForTests();
        UseMatPixel();
        UseComputer("anna-pc");
    }

    public string Folder { get; }

    /// <summary>What the system would have done (open, reveal, trash) with which path.</summary>
    public List<(string Action, string Path)> Actions { get; } = [];

    /// <summary>The MatPixel and the MatLauncher of this computer – never those of the person –; null: not installed.</summary>
    public Version? MatPixel { get; set; } = MatPixelProgram.FirstVersion;

    public string? MatLauncher { get; set; }

    /// <summary>The orders MatPixel was started with (their files), and what MatLauncher was asked for.</summary>
    public List<string> Orders { get; } = [];

    public List<string> AskedLauncher { get; } = [];

    private void UseMatPixel()
    {
        MatPixelService.ForgetForTests();
        MatPixelProgram.FindForTests = () => MatPixel is { } version ? new MatPixelProgram.Installed(Path.Combine(Folder, "MatPixel.exe"), version) : null;
        MatPixelProgram.StartForTests = Orders.Add;
        MatPixelProgram.FindLauncherForTests = () => MatLauncher;
        MatPixelProgram.StartLauncherForTests = (_, arguments) => AskedLauncher.Add(string.Join(' ', arguments));
    }

    /// <summary>What still ends after the test finds no MatPixel and no MatLauncher, never those of the person.</summary>
    private static void ForgetMatPixel()
    {
        MatPixelService.ForgetForTests();
        MatPixelProgram.FindForTests = () => null;
        MatPixelProgram.StartForTests = _ => { };
        MatPixelProgram.FindLauncherForTests = () => null;
        MatPixelProgram.StartLauncherForTests = (_, _) => { };
    }

    /// <summary>
    /// Switches to another computer: its own data folder (settings, device id, the list of libraries, the indexes), the open library closed. Libraries in
    /// <see cref="Folder"/> stay where they are – as a NAS would.
    /// </summary>
    public void UseComputer(string name)
    {
        // the sync of the computer before ends first, while its own settings are still the current ones: a round of it after the switch would write into
        // the settings and libraries of the next computer
        CloudSyncService.ResetForTests();
        Database.Close();
        ThumbnailService.ClearMemory();
        AppPaths.UseDirectoryForTests(Path.Combine(Folder, "computers", name));
        SettingsStore.Reset();
        SettingsService.Update(settings => settings with { WatchIntervalSeconds = 3600, ScanOnStart = false });
    }

    /// <summary>The drawn sample photos in a folder of the test (17 photos in five albums, some marked and developed).</summary>
    public string Samples(string name = "Bibliothek", int width = 480)
    {
        var folder = Path.Combine(Folder, name);
        SamplePhotos.Write(folder, width);
        return folder;
    }

    /// <summary>Creates a folder library on <paramref name="folder"/> on this computer, opens it and reads it.</summary>
    public static async Task<Library> OpenFolderAsync(string folder, string name = "Familienfotos")
    {
        var library = LibraryService.Save(new LibraryInput { Name = name, Kind = LibraryKind.Folder, FolderPath = folder });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        return library;
    }

    /// <summary>Photos moved by a person on the NAS itself (with their sidecars), read by a scan – into a folder MatPhoto itself puts no photos in.</summary>
    public static async Task PlaceAsync(string library, string folder, params string[] names)
    {
        Directory.CreateDirectory(Path.Combine(library, folder));
        foreach (var file in names.SelectMany(name => new[] { Photo(name).Path, Photo(name).Path + ".xmp" }).Select(path => Path.Combine(library, path)).Where(File.Exists))
        {
            File.Move(file, Path.Combine(library, folder, Path.GetFileName(file)));
        }

        await LibraryService.ScanAsync();
    }

    /// <summary>The photo of a file name in the open library.</summary>
    public static PhotoRecord Photo(string fileName) =>
        CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.Single(photo => photo.FileName == fileName);

    public string MakeTree(string name, IReadOnlyDictionary<string, string> files)
    {
        var root = Path.Combine(Folder, name);
        Directory.CreateDirectory(root);
        foreach (var (file, content) in files)
        {
            var path = Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        return root;
    }

    public void Dispose()
    {
        FaceService.WaitForBackgroundAsync().GetAwaiter().GetResult();
        FaceService.AnalyzerForTests = null;
        FaceService.FindForTests = null;
        CloudSyncService.Stop();
        Database.Close();
        ThumbnailService.ClearMemory();
        CloudClient.HandlerForTests = null;
        MatPhotoClient.HandlerFactory = () => null;
        AiClient.HandlerFactory = () => null;
        AiService.ResetForTests();
        FileSystemActions.ForTests = null;
        ForgetMatPixel();
        AccessPolicy.UsePolicyReaderForTests(null);
        // what still ends after the test finds a token store in memory and a data folder of the tests, never the Keychain or the real data
        TokenStore.UseMemoryForTests(true);
        CloudHandoff.Folder = CloudHandoff.DefaultFolder();
        SettingsStore.Reset();
        AppPaths.UseDirectoryForTests(Path.Combine(Path.GetTempPath(), "matphoto-tests", "after-the-tests"));
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}

using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using MatCloud.Contract;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;
using ThixPhoto.Dialogs;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
[assembly: AvaloniaTestApplication(typeof(ThixPhoto.UiTests.TestApp))]

namespace ThixPhoto.UiTests;

/// <summary>The app of the tests: ThixPhoto's App (theme, resources) headless with Skia, so the pages render real pixels.</summary>
public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// Every test gets its own data folder, no libraries, a token store in memory, no machine policies and nothing running. Nothing a test does touches the real data,
/// settings, Keychain or registry, and no browser, folder dialog or folder is opened by the system.
/// </summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        Folder = Path.Combine(Path.GetTempPath(), "thixphoto-uitests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        Database.Close();
        AppPaths.UseDirectoryForTests(Path.Combine(Folder, "data"));
        SettingsStore.Reset();
        SettingsService.Update(settings => settings with { WatchIntervalSeconds = 3600, ScanOnStart = false });
        TokenStore.UseMemoryForTests(true);
        CloudHandoff.Folder = Path.Combine(Folder, "handoff");
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        Core.Infrastructure.AiClient.HandlerFactory = () => null;
        AiService.ResetForTests();
        AutostartService.UseInMemoryEntry(false);
        CloudClient.HandlerForTests = null;
        CloudSyncService.ResetForTests();
        Ui.OpenExternalForTests = Opened.Add;
        FolderPicker.AnswerForTests = _ => PickedFolder;
        PresetService.EnsureDefaults();
    }

    public string Folder { get; }

    /// <summary>What would have been opened in the browser or file manager.</summary>
    public List<string> Opened { get; } = [];

    /// <summary>What the folder dialog answers (null: cancelled).</summary>
    public string? PickedFolder { get; set; }

    /// <summary>The sample photos as the open library "Familienfotos".</summary>
    public async Task<string> OpenSamplesAsync()
    {
        var folder = Path.Combine(Folder, "Familienfotos");
        SamplePhotos.Write(folder, 480);
        var library = LibraryService.Save(new LibraryInput { Name = "Familienfotos", Kind = LibraryKind.Folder, FolderPath = folder });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        return folder;
    }

    /// <summary>A shown main window, laid out.</summary>
    public static async Task<MainWindow> WindowAsync()
    {
        var window = new MainWindow { Width = 1320, Height = 860 };
        window.Show();
        await SettleAsync();
        return window;
    }

    /// <summary>Lets the dispatcher, the layout and the background work run a moment.</summary>
    public static async Task SettleAsync(int rounds = 8)
    {
        for (var round = 0; round < rounds; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(20);
        }
    }

    /// <summary>Waits (pumping the dispatcher) until the condition holds, at most a few seconds.</summary>
    public static async Task UntilAsync(Func<bool> condition, string what)
    {
        for (var round = 0; round < 250; round++)
        {
            if (condition())
            {
                return;
            }

            await SettleAsync(1);
        }

        Assert.Fail($"Waited in vain: {what}");
    }

    public void Dispose()
    {
        Ui.OpenExternalForTests = null;
        FolderPicker.AnswerForTests = null;
        Pages.DevelopPage.DevelopForTests = null;
        Pages.DevelopPage.DevelopFullForTests = null;
        Pages.PhotosPage.ReadDevelopForTests = null;
        CloudSyncService.Stop();
        Database.Close();
        ThumbnailService.ClearMemory();
        Controls.PhotoImages.Clear();
        CloudClient.HandlerForTests = null;
        Core.Sources.MatPhotoClient.HandlerFactory = () => null;
        AccessPolicy.UsePolicyReaderForTests(null);
        AutostartService.UseInMemoryEntry(null);
        TokenStore.UseMemoryForTests(false);
        CloudHandoff.Folder = CloudHandoff.DefaultFolder();
        SettingsStore.Reset();
        AppPaths.UseDirectoryForTests(null);
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Where the sources are, for the tests that read them: the folder of ThixPhoto.slnx above the test run.</summary>
internal static class Repository
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "ThixPhoto.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("ThixPhoto.slnx was not found above " + AppContext.BaseDirectory);
    }
}

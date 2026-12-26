using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using MatCloud.Contract;
using MatPhoto.Core.Business;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Platform;
using MatPhoto.Dialogs;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
[assembly: AvaloniaTestApplication(typeof(MatPhoto.UiTests.TestApp))]

namespace MatPhoto.UiTests;

/// <summary>
/// The app of the tests: MatPhoto's App (theme, resources) headless with Skia, so the pages render real pixels. Avalonia.Headless gives every test a dispatcher of
/// its own and shuts it down after the test; the two hooks keep the end of one test from breaking the next one.
/// </summary>
public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        // Avalonia keeps an AvaloniaSynchronizationContext it finds on the thread – also the one of a test whose end went wrong, whose dispatcher runs nothing
        // any more – and every await of the next test went there and never came back (the hours-long hangs on the macOS runner). Each test starts without one,
        // so Avalonia installs its own dispatcher's.
        .AfterPlatformServicesSetup(_ => SynchronizationContext.SetSynchronizationContext(null))
        // An error on the dispatcher is collected, not thrown out of it: thrown while Avalonia shuts the dispatcher of a test down, it stopped the shutdown halfway
        // and left that dead dispatcher's context on the thread. TestData reports what was collected.
        .AfterSetup(_ => Dispatcher.UIThread.UnhandledException += TestData.OnUnhandled);
}

/// <summary>
/// Every test gets its own data folder, no libraries, a token store in memory, no machine policies and nothing running. Nothing a test does touches the real data,
/// settings, Keychain or registry, and no browser, folder dialog or folder is opened by the system. At its end the windows it showed are closed – also when it
/// failed – and the work they started (saves, previews) ends before the library closes; an error on the dispatcher fails the test it belongs to.
/// </summary>
internal sealed class TestData : IDisposable
{
    /// <summary>How long the end of a test waits for the work its windows started (a save, previews being made) – far longer than that work takes.</summary>
    private static readonly TimeSpan WorkLimit = TimeSpan.FromSeconds(30);

    /// <summary>Errors on the dispatcher since they were last reported (Avalonia raises them on the test's thread; the queue is for the drain after a test too).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentQueue<Exception> DispatcherErrors = new();

    /// <summary>The windows <see cref="WindowAsync"/> showed in this test.</summary>
    private static readonly List<Window> Windows = [];

    /// <summary>Slots of the previews that were lost (reported once, by the test that noticed it; the tests after it count without them).</summary>
    private static int _slotsLost;

    public TestData()
    {
        // what the test before left behind: an error of work that ended after it, a slot of the previews it never gave back
        var late = TakeErrors();
        Windows.Clear();
        if (!WaitForWork(SlotsBack))
        {
            late.Add(new TimeoutException($"{LoseSlots()} slot(s) of the previews never came back from the tests before: with none left every preview waits forever"));
        }

        if (late.Count > 0)
        {
            throw new AggregateException("Work of the test before ended with an error after that test (it belongs to it, not to this one)", late);
        }

        Pages.DevelopPage.DevelopForTests = null;
        Pages.DevelopPage.DevelopFullForTests = null;
        Pages.PhotosPage.ReadDevelopForTests = null;
        VideoService.PlayerFactory = null;
        VideoService.AvailableForTests = null;
        Pages.VideoPage.ResetSessionForTests();
        Core.Sources.MatPhotoClient.HandlerFactory = () => null;
        Core.Business.ImportService.ServerPollInterval = TimeSpan.FromMilliseconds(20);
        Core.Business.ImportService.ServerArrivalPatience = TimeSpan.FromSeconds(10);
        ThumbnailService.ClearMemory();
        Controls.PhotoImages.Clear();

        Folder = Path.Combine(Path.GetTempPath(), "matphoto-uitests", Guid.NewGuid().ToString("N"));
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
        UseMatPixel();
        Ui.OpenExternalForTests = Opened.Add;
        FolderPicker.AnswerForTests = _ => PickedFolder;
        PresetService.EnsureDefaults();
    }

    public string Folder { get; }

    /// <summary>What would have been opened in the browser or file manager.</summary>
    public List<string> Opened { get; } = [];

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

    /// <summary>What the folder dialog answers (null: cancelled).</summary>
    public string? PickedFolder { get; set; }

    /// <summary>
    /// The sample photos as the open library "Familienfotos" (<paramref name="withPeople"/>: Lena, Tom and Oma Hilde named in the sidecars; <paramref name="withVideo"/>:
    /// the sample video CLIP0001.3GP in the hike).
    /// </summary>
    public async Task<string> OpenSamplesAsync(bool withPeople = false, bool withVideo = false)
    {
        var folder = Path.Combine(Folder, "Familienfotos");
        SamplePhotos.Write(folder, 480, withPeople, withVideo);
        var library = LibraryService.Save(new LibraryInput { Name = "Familienfotos", Kind = LibraryKind.Folder, FolderPath = folder });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        return folder;
    }

    /// <summary>A shown main window, laid out.</summary>
    public static async Task<MainWindow> WindowAsync()
    {
        var window = new MainWindow { Width = 1320, Height = 860 };
        Windows.Add(window);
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
        // the windows first – also those of a failed test, whose handlers would otherwise go on working in the tests after it – then the work they started
        // (the save of the photo view when it leaves, previews being made) ends while the library is still open
        foreach (var window in Windows)
        {
            if (window is MainWindow main)
            {
                main.IsExiting = true;
            }

            if (window.IsVisible)
            {
                window.Close();
            }
        }

        var unfinished = new List<Exception>();
        if (!WaitForWork(() => SlotsBack() && !Windows.OfType<MainWindow>().Any(window => window.IsSavingForTests) && Controls.VideoController.OpenForTests == 0))
        {
            var lost = SlotsBack() ? 0 : LoseSlots();
            unfinished.Add(new TimeoutException($"The work the windows of the test started still ran {WorkLimit.TotalSeconds:0} s after it (slots of the previews not back: {lost}, players open: {Controls.VideoController.OpenForTests})"));
        }

        Windows.Clear();

        // the faces of the library in the background end while it is still open – waited for on the thread pool, never on the dispatcher this runs on
        if (!Task.Run(FaceService.WaitForBackgroundAsync).Wait(WorkLimit))
        {
            unfinished.Add(new TimeoutException($"The faces in the background still ran {WorkLimit.TotalSeconds:0} s after the test"));
        }
        Ui.OpenExternalForTests = null;
        FolderPicker.AnswerForTests = null;
        ForgetMatPixel();
        Pages.DevelopPage.DevelopForTests = null;
        Pages.DevelopPage.DevelopFullForTests = null;
        Pages.PhotosPage.ReadDevelopForTests = null;
        VideoService.PlayerFactory = null;
        VideoService.AvailableForTests = null;
        CloudSyncService.Stop();
        Database.Close();
        ThumbnailService.ClearMemory();
        Controls.PhotoImages.Clear();
        CloudClient.HandlerForTests = null;
        Core.Sources.MatPhotoClient.HandlerFactory = () => null;
        AccessPolicy.UsePolicyReaderForTests(null);
        AutostartService.UseInMemoryEntry(null);

        // what still ends after the test finds a token store in memory and a data folder of the tests, never the Keychain or the real data
        TokenStore.UseMemoryForTests(true);
        CloudHandoff.Folder = CloudHandoff.DefaultFolder();
        SettingsStore.Reset();
        AppPaths.UseDirectoryForTests(Path.Combine(Path.GetTempPath(), "matphoto-uitests", "after-the-tests"));
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        var errors = TakeErrors();
        errors.AddRange(unfinished);
        if (errors.Count > 0)
        {
            throw new AggregateException("The test left errors on the dispatcher or work that did not end", errors);
        }
    }

    /// <summary>
    /// Avalonia's dispatcher of a test met an error (an async handler, a posted job): collected and marked handled – thrown on, it ended the test's frame or the
    /// shutdown of its dispatcher halfway. Work on a library that was closed meanwhile just ends, as in the app (App.OnUnhandledException).
    /// </summary>
    internal static void OnUnhandled(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        if (!LibraryClosedException.IsIn(e.Exception))
        {
            DispatcherErrors.Enqueue(e.Exception);
        }
    }

    /// <summary>Every slot of the previews is free again, but those already reported as lost.</summary>
    private static bool SlotsBack() => ThumbnailService.FreeSlots + _slotsLost >= ThumbnailService.SlotCount;

    /// <summary>Counts the slots that are not back as lost (so they fail one test, not every test after it); how many.</summary>
    private static int LoseSlots()
    {
        var lost = ThumbnailService.SlotCount - ThumbnailService.FreeSlots - _slotsLost;
        _slotsLost += Math.Max(0, lost);
        return lost;
    }

    private static List<Exception> TakeErrors()
    {
        var errors = new List<Exception>();
        while (DispatcherErrors.TryDequeue(out var error))
        {
            errors.Add(error);
        }

        return errors;
    }

    /// <summary>Runs the dispatcher until the condition holds (true) or <see cref="WorkLimit"/> passed (false): work posted to it can end meanwhile.</summary>
    private static bool WaitForWork(Func<bool> done)
    {
        var until = DateTime.UtcNow + WorkLimit;
        while (true)
        {
            Dispatcher.UIThread.RunJobs();
            if (done())
            {
                return true;
            }

            if (DateTime.UtcNow > until)
            {
                return false;
            }

            Thread.Sleep(10);
        }
    }
}

/// <summary>Where the sources are, for the tests that read them: the folder of MatPhoto.slnx above the test run.</summary>
internal static class Repository
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "MatPhoto.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("MatPhoto.slnx was not found above " + AppContext.BaseDirectory);
    }
}

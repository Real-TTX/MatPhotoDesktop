using System.Net.NetworkInformation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using MatDesktop;
using MatPhoto.Core.Business;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using TrayIcon = MatPhoto.Tray.TrayIcon;

namespace MatPhoto;

/// <summary>
/// Start-up and end of MatPhoto.
///  - Windows: the published MatPhoto.exe is also its setup (RunSetupIfRequested).
///  - The look is MatDesktop's theme with MatPhoto's accent (DESK-02).
///  - One instance per user and data folder (MatSingleInstance, DESK-05): a second start opens the window of the first one.
///  - "--autostart" (sign-in) and "--tray" (after an update) start hidden in the tray / menu bar when "Anwendung ins Tray minimieren" is on
///    (TrayBehavior); the library is kept up to date there. Off, every start shows the window, and closing it ends MatPhoto.
///  - Start: the presets of MatPhoto, the library of last time (read in the background), the cloud sync; the end closes them.
/// </summary>
public partial class App : Application
{
    public const string TrayArgument = "--tray";

    /// <summary>MatPhoto's accent (IDENT-01): MatDesktop derives every accent token of light and dark from it.</summary>
    public const string Accent = "#B81F8A";

    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private MatSingleInstance? _instance;
    private TrayIcon? _trayIcon;
    private MainWindow? _mainWindow;
    private bool _isExiting;

    /// <summary>The program file; the autostart entry points to it.</summary>
    public static string ExecutablePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MatPhoto");

    public static App Instance => (App)Current!;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // German or English (the system, or the setting Language): MatDesktop's texts, the windows and the core library follow this one choice.
        ApplyLanguage(LanguageForTests ?? SettingsService.Get().Language);
        // the icon of every window (MatWindow.DefaultIcon): the main window, the dialogs, the setup
        MatTheme.Install(this, new MatThemeOptions(Accent) { Icon = Ui.AppIcon });
        // the menu of the program on macOS: Info and Einstellungen of the main window (shown again when it was hidden); ⌘Q ends MatPhoto as
        // "Beenden" of the menu bar icon does (the window only hides on closing)
        MatAppMenu.Install(this, "MatPhoto",
            about: () => ShowMainWindow(window => window.ShowAbout()),
            settings: () => ShowMainWindow(window => window.ShowSettings()),
            quit: () => _ = QuitAsync());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }

        _desktop = desktop;

        // every way the app ends cleanly – Beenden, Cmd+Q, logging off, shutting down – says so to the video crash guard: a video read meanwhile did not crash it
        desktop.ShutdownRequested += (_, _) => Core.Video.VideoCrashGuard.CleanExit();
        desktop.Exit += (_, _) => Core.Video.VideoCrashGuard.CleanExit();
        var args = desktop.Args ?? [];

        var selfTest = Array.IndexOf(args, SelfTest.Argument);
        if (selfTest >= 0)
        {
            var report = selfTest + 1 < args.Length ? args[selfTest + 1] : Path.Combine(AppPaths.DataDirectory, "self-test.txt");
            Dispatcher.UIThread.Post(async () => EndProcess(await SelfTest.RunAsync(report)));
            return;
        }

        if (RunSetupIfRequested(args))
        {
            return;
        }

        if (!TakeSingleInstance())
        {
            EndProcess(0);
            return;
        }

        // the program of the old name (Thix*) leaves its data, autostart and installation: taken over before anything reads the data folder
        if (!LegacyInstallation.TakeOver(ExecutablePath))
        {
            EndProcess(0);
            return;
        }

        Start(args);
    }

    /// <summary>The main window (null during setup).</summary>
    public MainWindow? MainWindow => _mainWindow;

    /// <summary>
    /// Ends the process through the main loop. Shutting down straight from OnFrameworkInitializationCompleted (update,
    /// quiet uninstall, second instance) throws "Dispatcher shut down" because the loop has not started yet.
    /// </summary>
    private void EndProcess(int exitCode) => Dispatcher.UIThread.Post(() => _desktop?.Shutdown(exitCode));

    /// <summary>Installed by MatLauncher: its sign-in at MatCloud goes along (in the background; a cloud that does not answer changes nothing).</summary>
    private async Task ConnectFromLauncherAsync()
    {
        if (await Task.Run(() => CloudSyncService.ConnectFromLauncherAsync()) is { } account)
        {
            Ui.Post(() => _trayIcon?.ShowNotification(T("Mit der MatCloud verbunden", "Connected to MatCloud"),
                F("MatPhoto gleicht deine Bibliotheken und Vorgaben jetzt mit der MatCloud ab (Konto {0}, angemeldet von MatLauncher).",
                    "MatPhoto now syncs your libraries and presets with MatCloud (account {0}, signed in by MatLauncher).", account)));
        }
    }

    private void Start(string[] args)
    {
        Dispatcher.UIThread.UnhandledException += OnUnhandledException;
        ReleaseAtExitOf(_desktop!);
        UiWatchdog.Start();
        Log.Info($"MatPhoto {AppInfo.Version} starting on {UpdateService.PlatformKey} ({string.Join(' ', args)})");

        PresetService.EnsureDefaults();
        if (!SettingsService.Get().FirstStartDone)
        {
            SettingsService.Remember(settings => settings with { FirstStartDone = true });
        }

        ApplyTheme(SettingsService.Get().Theme);
        SettingsService.Changed += (_, settings) => Ui.Post(() => ApplyTheme(settings.Theme));

        _mainWindow = new MainWindow();
        _mainWindow.ExitRequested += (_, _) => Dispatcher.UIThread.Post(() => ExitApplication());
        _trayIcon = new TrayIcon(this);
        // "Anwendung ins Tray minimieren": the icon only while it is on (Einstellungen › Allgemein changes it at once)
        TrayBehavior.ApplyTrayIcon();
        SettingsService.Changed += (_, _) => Ui.Post(TrayBehavior.ApplyTrayIcon);

        CloudSyncService.Start();
        MatPixelService.Start();
        _ = OpenLibraryAsync();
        _ = ConnectFromLauncherAsync();

        // Without the tray a start in the background would leave nothing to see: then the window shows.
        var startHidden = (args.Contains(TrayArgument) || args.Contains(AutostartService.StartupArgument)) && TrayBehavior.MinimizeToTray;
        if (!startHidden)
        {
            _mainWindow.ShowFromTray();
        }

        // Crashed or hung last time: say so, with the report.
        Dispatcher.UIThread.Post(() => Dialogs.ProblemReportDialog.ShowUnseen(), DispatcherPriority.Background);

        // macOS: opening the app again (Finder, Spotlight, Dock) shows the window.
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
        {
            activatable.Activated += (_, activation) =>
            {
                if (activation.Kind == ActivationKind.Reopen)
                {
                    ShowMainWindow();
                }
            };
        }

        UpdateCoordinator.Checked += (_, result) =>
        {
            _trayIcon?.SetUpdateAvailable(result.IsUpdateAvailable);
            if (result is { IsUpdateAvailable: true, Manifest: { } manifest } && (!SettingsService.Get().InstallUpdatesAutomatically || !UpdateService.MayInstallAutomatically(manifest)))
            {
                _trayIcon?.ShowNotification(T("Update verfügbar", "Update available"),
                    F("{0} {1} kann installiert werden (Einstellungen › Updates).", "{0} {1} can be installed (Settings › Updates).", AppInfo.DisplayName, manifest.Version));
            }
        };
        UpdateCoordinator.Start();

        // A library that cannot be reached (NAS off) is said once; it opens again by itself when it is back.
        // The status comes on any thread (the watch loop, a scan): the window is asked on the UI thread – asked on another one it threw, and the throw ended the
        // watching of the library, which then never opened again by itself.
        LibraryService.StatusChanged += (_, status) =>
        {
            if (status.State == LibraryState.Offline)
            {
                Ui.Post(() =>
                {
                    if (_mainWindow is not { IsVisible: true, IsActive: true })
                    {
                        _trayIcon?.ShowNotification(T("Bibliothek nicht erreichbar", "Library not reachable"), status.Message, isWarning: true);
                    }
                });
            }
        };

        // After sleep, a network change or a new Wi-Fi the cloud is asked at once.
        NetworkChange.NetworkAvailabilityChanged += (_, availability) =>
        {
            if (availability.IsAvailable)
            {
                CloudSyncService.Kick();
            }
        };
        NetworkChange.NetworkAddressChanged += (_, _) => CloudSyncService.Kick();

        CloudSyncService.StatusChanged += (_, status) =>
        {
            if (status.State == CloudState.SignedOut)
            {
                Ui.Post(() => _trayIcon?.ShowNotification("MatCloud", status.Message, isWarning: true));
            }
        };
    }

    /// <summary>Opens the library of last time; its scan runs in the background (a NAS that is off does not hold up the start).</summary>
    private static async Task OpenLibraryAsync()
    {
        try
        {
            await LibraryService.OpenAsync();
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            Log.Warning($"The library could not be opened: {exception.Message}");
        }
    }

    /// <summary>Opens the main window (tray, second start, Dock) and optionally navigates.</summary>
    public void ShowMainWindow(Action<MainWindow>? navigate = null)
    {
        if (_mainWindow is null || _isExiting)
        {
            return;
        }

        _mainWindow.ShowFromTray();
        navigate?.Invoke(_mainWindow);
    }

    /// <summary>The setting "Erscheinungsbild": Wie das System, Hell, Dunkel (DESK-02).</summary>
    public static void ApplyTheme(ThemeChoice theme) => MatTheme.SetAppearance(theme switch
    {
        ThemeChoice.Light => MatAppearance.Light,
        ThemeChoice.Dark => MatAppearance.Dark,
        _ => MatAppearance.System,
    });

    /// <summary>"Beenden": ends the application.</summary>
    /// <summary>The language the tests run in, whatever the system and the settings say (set before the test app starts; else an English runner of CI starts the app in English).</summary>
    internal static string? LanguageForTests { get; set; }

    /// <summary>Sets the language of the process (null = the system); at the start, and in the tests and the snapshots.</summary>
    public static string ApplyLanguage(string? setting) => MatLanguage.Apply(setting);

    /// <summary>"Jetzt neu starten" of the setting Language: a new process waits for this one, which ends as Beenden does.</summary>
    public async Task RestartAsync()
    {
        if ((_mainWindow is null || await _mainWindow.MayEndAsync()) && MatRestart.Start())
        {
            ExitApplication();
        }
    }

    /// <summary>
    /// "Beenden" (the tray, the menu bar) and the end for an update (<paramref name="ask"/> false): MatPhoto ends once nothing is lost or cut off
    /// (<see cref="MatPhoto.MainWindow.MayEndAsync"/>).
    /// </summary>
    internal async Task QuitAsync(bool ask = true)
    {
        if (_mainWindow is null || await _mainWindow.MayEndAsync(ask))
        {
            ExitApplication();
        }
    }

    public void ExitApplication()
    {
        if (_isExiting)
        {
            return;
        }

        Release();
        _desktop?.Shutdown(0);
    }

    /// <summary>Logging off, a restart of the computer and "Beenden" in the Dock end MatPhoto without <see cref="ExitApplication"/>: what it holds goes there too.</summary>
    internal void ReleaseAtExitOf(IControlledApplicationLifetime lifetime) => lifetime.Exit += (_, _) => Release();

    private void Release()
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        UiWatchdog.Stop();
        Log.Info("MatPhoto exiting");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        void Step(string name, Action action)
        {
            var started = watch.ElapsedMilliseconds;
            action();
            if (watch.ElapsedMilliseconds - started > 300)
            {
                Log.Warning($"Exit step {name} took {watch.ElapsedMilliseconds - started} ms");
            }
        }

        Step("cloud sync", CloudSyncService.Stop);
        Step("tray icon", () => _trayIcon?.Dispose());
        if (_mainWindow is not null)
        {
            _mainWindow.IsExiting = true;
            Step("main window", _mainWindow.Close);
        }

        Step("MatPixel", MatPixelService.Stop);
        Step("library", Database.Close);
        Core.Video.VideoCrashGuard.CleanExit();
        _instance?.Dispose();
        Log.Info($"MatPhoto ended after {watch.ElapsedMilliseconds} ms");
    }

    /// <summary>
    /// The command line of SETUP-05 with the install options of SETUP-08 (InstallerOptions; a wrong value: exit code 2).
    /// Windows: the published MatPhoto.exe is its own setup (InstallService):
    ///  - "--uninstall" (from "Installierte Apps"): the uninstall assistant, or silently with "--quiet".
    ///  - "--quiet [options]" (MatLauncher, ThixInstall, an administrator): installs without a window; "--start" starts it in the tray.
    ///  - "--update [options]" (downloaded by the update check): installs itself silently and starts the installed MatPhoto in the tray.
    ///    (With "Anwendung ins Tray minimieren" off both start it with its window.)
    ///  - started anywhere else than the program folder (e.g. from Downloads): the setup assistant.
    /// Both systems: "--configure [options]" applies the options to the installed MatPhoto and ends (macOS: MatLauncher calls
    /// it after it copied the bundle). A development build (not single-file) runs as the application otherwise.
    /// </summary>
    private bool RunSetupIfRequested(string[] args)
    {
        SetupRequest request;
        try
        {
            request = InstallerOptions.Parse(args);
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Setup arguments refused: {exception.Message}");
            Console.Error.WriteLine(exception.Message);
            EndProcess(2);
            return true;
        }

        if (request.Action == SetupAction.Configure)
        {
            var executable = OperatingSystem.IsWindows() && File.Exists(InstallService.InstalledExecutable) ? InstallService.InstalledExecutable : ExecutablePath;
            InstallerOptions.Apply(request.Choices, executable, Log.Info);
            EndProcess(0);
            return true;
        }

        return OperatingSystem.IsWindows() && RunWindowsSetup(request);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private bool RunWindowsSetup(SetupRequest request)
    {
        if (request.Action == SetupAction.Uninstall)
        {
            if (request.Quiet)
            {
                if (InstallService.Uninstall(deleteUserData: false, Log.Info))
                {
                    InstallService.ScheduleProgramFolderRemoval();
                }

                EndProcess(0);
                return true;
            }

            Setup.MatPhotoSetup.Run(isUninstall: true, removeProgramFolder =>
            {
                if (removeProgramFolder)
                {
                    InstallService.ScheduleProgramFolderRemoval();
                }

                EndProcess(0);
            });
            return true;
        }

        if (request.Action is SetupAction.Install or SetupAction.Update)
        {
            LegacyInstallation.AdoptBeforeFirstInstall();
            var exitCode = 0;
            try
            {
                InstallService.Install(ExecutablePath, LegacyInstallation.ChoicesForFirstInstall(request.Choices), Log.Info);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
                                                  or System.Runtime.InteropServices.COMException or System.Security.SecurityException)
            {
                Log.Error(request.Action == SetupAction.Update ? "Update failed" : "Quiet install failed", exception);
                Console.Error.WriteLine(exception.Message);
                exitCode = 1;
            }

            // an update starts MatPhoto again in the tray; a quiet install only with "--start"
            if ((request.Action == SetupAction.Update || request.Start) && File.Exists(InstallService.InstalledExecutable))
            {
                InstallService.StartInstalled(TrayArgument);
            }

            EndProcess(exitCode);
            return true;
        }

#if SINGLE_FILE
        const bool isPublishedBuild = true;
#else
        const bool isPublishedBuild = false;
#endif
        if (isPublishedBuild && !InstallService.IsInstalledExecutable(ExecutablePath))
        {
            LegacyInstallation.AdoptBeforeFirstInstall();
            Setup.MatPhotoSetup.Run(isUninstall: false, _ => EndProcess(0));
            return true;
        }

        return false;
    }

    /// <summary>
    /// One instance per user and data folder (MatSingleInstance, DESK-05: a named mutex and a pipe, on macOS a lock file
    /// and a socket): a second start hands its arguments to the first one, which shows its window, and ends. A development
    /// run with its own MATPHOTO_DATA_DIR does not meet the installed one. On Windows the setup may also ask the running
    /// instance to end (ListenForExitSignal).
    /// </summary>
    private bool TakeSingleInstance()
    {
        _instance = new MatSingleInstance(AppInfo.ProductName, AppPaths.HasOverride ? AppPaths.DataDirectory : null);
        _instance.SecondStart += (_, _) => Ui.Post(() => ShowMainWindow());
        if (!_instance.TryClaim(_desktop?.Args ?? []))
        {
            Log.Info("MatPhoto runs already: its window was asked to show");
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            ListenForExitSignal();
        }

        return true;
    }

    /// <summary>The setup asks a running MatPhoto to end (update, uninstall).</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void ListenForExitSignal()
    {
        if (AppPaths.HasOverride)
        {
            return; // a development run with its own data folder is none of the setup's business
        }

        var exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, InstallService.ExitSignalName);
        var listener = new Thread(() =>
        {
            exitSignal.WaitOne();
            Ui.Post(() =>
            {
                Log.Info("Setup asked MatPhoto to end");
                _ = QuitAsync(ask: false);
            });
        })
        {
            IsBackground = true,
            Name = "MatPhoto exit signal listener",
        };
        listener.Start();
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        if (LibraryClosedException.IsIn(e.Exception))
        {
            // work on a library that was closed or switched meanwhile ended: nothing to tell (the next scan brings its index up to date)
            Log.Info($"Work on a closed library ended: {e.Exception.Message}");
            return;
        }

        Log.Error("Unhandled error", e.Exception);
        if (e.Exception is BusinessException business)
        {
            _trayIcon?.ShowNotification(AppInfo.DisplayName, business.Message, isWarning: true);
            return;
        }

        _trayIcon?.ShowNotification(T("Unerwarteter Fehler", "Unexpected error"),
            F("{0} – Details im Protokoll ({1}).", "{0} – details in the log ({1}).", e.Exception.Message, AppPaths.LogDirectory), isWarning: true);
    }
}

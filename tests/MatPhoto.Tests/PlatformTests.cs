using Microsoft.Win32;
using MatPhoto.Core.Business;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Tests;

/// <summary>Setup, autostart and updates. Nothing here touches the real program folder, registry values or LaunchAgents.</summary>
public sealed class PlatformTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            InstallService.UseLocationsForTests(null);
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\MatPhotoTests", throwOnMissingSubKey: false);
        }

        AutostartService.UseLaunchAgentFolderForTests(null);
        AutostartService.UseInMemoryEntry(null);
        InstallerOptions.UseConfigForTests(null);
        _data.Dispose();
    }

    [Fact]
    public void The_setup_installs_into_the_program_folder_and_uninstalls_everything()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var program = Path.Combine(_data.Folder, "Programs", "MatPhoto");
        var shortcuts = Path.Combine(_data.Folder, "StartMenu");
        InstallService.UseLocationsForTests(program, shortcuts, @"Software\MatPhotoTests\Uninstall");
        var source = Path.Combine(_data.Folder, "Downloads", "MatPhotoSetup.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        File.WriteAllBytes(source, new byte[1024 * 8]);

        AutostartService.UseInMemoryEntry(false);
        var steps = new List<string>();
        InstallService.Install(source, new InstallChoices(DesktopShortcut: true, Autostart: false), steps.Add);

        Assert.True(File.Exists(InstallService.InstalledExecutable));
        Assert.True(File.Exists(InstallService.StartMenuShortcut));
        Assert.True(File.Exists(InstallService.DesktopShortcut));
        Assert.True(InstallService.IsInstalled);
        Assert.Equal(AppInfo.Version, InstallService.InstalledVersion);
        Assert.Contains("Installation abgeschlossen", steps);
        Assert.False(AutostartService.IsEnabled());
        Assert.True(SettingsService.Get().InstallUpdatesAutomatically, "not given: the default of installer.json");
        Assert.False(SettingsService.Get().MinimizeToTray, "not given: the default of installer.json");

        // An update keeps the shortcuts as they are; a given option changes it.
        InstallService.Install(source, null, _ => { });
        Assert.True(File.Exists(InstallService.DesktopShortcut));
        Assert.False(AutostartService.IsEnabled());
        InstallService.Install(source, new InstallChoices(Autostart: true, AutomaticUpdates: false, MinimizeToTray: true), _ => { });
        Assert.True(AutostartService.IsEnabled());
        Assert.False(SettingsService.Get().InstallUpdatesAutomatically);
        Assert.True(SettingsService.Get().MinimizeToTray);
        Assert.True(InstallerOptions.Current().MinimizeToTray);
        Assert.True(File.Exists(InstallService.DesktopShortcut));
        Assert.Equal((true, true, false), (InstallerOptions.Current().DesktopShortcut, InstallerOptions.Current().Autostart, InstallerOptions.Current().AutomaticUpdates));

        var removeLater = InstallService.Uninstall(deleteUserData: false, _ => { });
        Assert.False(removeLater);
        Assert.False(InstallService.IsInstalled);
        Assert.False(File.Exists(InstallService.StartMenuShortcut));
        Assert.False(Directory.Exists(program));
        Assert.True(Directory.Exists(AppPaths.DataDirectory), "the history stays unless the user deletes it");
        Assert.False(AutostartService.IsEnabled());
    }

    [Fact]
    public void The_command_line_carries_the_install_options_and_refuses_what_it_does_not_know()
    {
        var request = InstallerOptions.Parse(["--quiet", "--desktop-shortcut=yes", "--autostart=no", "--automatic-updates=Nein", "--start"]);
        Assert.Equal(SetupAction.Install, request.Action);
        Assert.True(request.Start);
        Assert.Equal((true, false, false), (request.Choices.DesktopShortcut, request.Choices.Autostart, request.Choices.AutomaticUpdates));
        Assert.Null(request.Choices.FileTypes);
        Assert.Equal(["--desktop-shortcut=yes", "--autostart=no", "--automatic-updates=no"], InstallerOptions.ToArguments(request.Choices));
        Assert.Equal(SetupAction.Update, InstallerOptions.Parse(["--update", "--autostart=yes"]).Action);
        Assert.False(InstallerOptions.Parse(["--configure", "--minimize-to-tray=no"]).Choices.MinimizeToTray);
        Assert.True(InstallerOptions.Parse(["--quiet", "--minimize-to-tray=yes"]).Choices.MinimizeToTray);
        Assert.Equal(["--minimize-to-tray=yes"], InstallerOptions.ToArguments(new InstallChoices(MinimizeToTray: true)));
        Assert.Empty(InstallerOptions.Parse(["--configure", "--file-types=none"]).Choices.FileTypes!);
        Assert.Empty(InstallerOptions.Parse(["--quiet", "--file-types=default"]).Choices.FileTypes!);
        Assert.Equal(SetupAction.Uninstall, InstallerOptions.Parse(["--uninstall", "--quiet"]).Action);

        // the start at sign-in ("--autostart" without a value) and the other arguments of the app are no setup
        Assert.Equal(SetupAction.None, InstallerOptions.Parse([AutostartService.StartupArgument]).Action);
        Assert.Equal(SetupAction.None, InstallerOptions.Parse(["--tray"]).Action);

        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--autostart=vielleicht"]));
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--minimize-to-tray=vielleicht"]));
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--file-types=.txt"]));
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--color=blue"]));
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--tray", "--autostart=yes"]));
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--uninstall", "--desktop-shortcut=no"]));

        InstallerOptions.UseConfigForTests(InstallerOptions.Config with { DesktopShortcut = null, MinimizeToTray = null });
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--desktop-shortcut=yes"]));
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--minimize-to-tray=yes"]));
    }

    [Fact]
    public void The_embedded_installer_json_is_what_the_manifest_publishes()
    {
        var config = InstallerOptions.Config;
        Assert.NotNull(config.Autostart);
        Assert.NotNull(config.DesktopShortcut);
        Assert.NotNull(config.AutomaticUpdates);
        Assert.NotNull(config.MinimizeToTray);
        Assert.Empty(config.FileTypes);
        // a photo program: opened to look at and edit photos, not started at sign-in, and closing it ends it
        Assert.Equal((true, false, true), (InstallerOptions.Defaults.DesktopShortcut, InstallerOptions.Defaults.Autostart, InstallerOptions.Defaults.AutomaticUpdates));
        Assert.False(InstallerOptions.Defaults.MinimizeToTray);
    }

    [Fact]
    public void The_launch_agent_starts_matphoto_hidden_at_sign_in()
    {
        var plist = AutostartService.LaunchAgent("/Applications/MatPhoto.app/Contents/MacOS/MatPhoto");
        Assert.Contains("<string>info.schmoldt.matphoto.desktop</string>", plist);
        Assert.Contains("<string>/Applications/MatPhoto.app/Contents/MacOS/MatPhoto</string>", plist);
        Assert.Contains($"<string>{AutostartService.StartupArgument}</string>", plist);
        Assert.Contains("<key>RunAtLoad</key>", plist);
    }

    [Fact]
    public void Autostart_on_macos_writes_and_removes_the_launch_agent()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        AutostartService.UseLaunchAgentFolderForTests(_data.Folder);
        AutostartService.Enable("/Applications/MatPhoto.app/Contents/MacOS/MatPhoto");
        Assert.True(AutostartService.IsEnabled());
        AutostartService.Disable();
        Assert.False(AutostartService.IsEnabled());
    }

    [Fact]
    public void Updates_only_come_from_the_own_channel_and_a_higher_build()
    {
        var manifest = new UpdateManifest("0.1.50-20261201", "release", 50, "MatPhotoSetup.exe", "AB", DateTimeOffset.UtcNow,
            new Dictionary<string, UpdatePackage> { ["osx-arm64"] = new("MatPhoto-macOS-arm64.zip", "CD") });

        Assert.True(UpdateService.IsNewer(manifest, "release", 49));
        Assert.False(UpdateService.IsNewer(manifest, "release", 50));
        Assert.False(UpdateService.IsNewer(manifest, "nightly", 1));
        Assert.Equal("MatPhotoSetup.exe", UpdateService.PackageFor(manifest, "win-x64")!.File);
        Assert.Equal("MatPhoto-macOS-arm64.zip", UpdateService.PackageFor(manifest, "osx-arm64")!.File);
        Assert.Null(UpdateService.PackageFor(manifest, "osx-x64"));
        Assert.True(UpdateService.IsSafeFileName("MatPhotoSetup.exe"));
        Assert.True(UpdateService.IsSafeFileName("MatPhoto-linux-x64.tar.gz"));
        Assert.False(UpdateService.IsSafeFileName("../evil.exe"));
        Assert.False(UpdateService.IsSafeFileName("setup.ps1"));
    }

    [Fact]
    public async Task A_local_build_or_the_policy_stops_updates()
    {
        // CI builds are release or nightly builds; a local build never updates itself.
        if (AppInfo.IsLocalBuild)
        {
            Assert.False(UpdateService.CanUpdate);
        }

        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableUpdates");
        Assert.False(UpdateService.CanUpdate);
        await Assert.ThrowsAsync<BusinessException>(() => UpdateService.CheckAsync());
    }

    [Fact]
    public void The_mac_update_script_swaps_the_bundle_and_restarts_in_the_menu_bar()
    {
        var script = MacAppBundle.ReplacementScript(42, "/Applications/MatPhoto.app", "/tmp/new/MatPhoto.app", "/tmp/update.log");
        Assert.Contains("while kill -0 42", script);
        Assert.Contains("BUNDLE='/Applications/MatPhoto.app'", script);
        Assert.Contains("--args --tray", script);
        Assert.EndsWith("Applications" + Path.DirectorySeparatorChar + "MatPhoto.app",
            MacAppBundle.BundleOf("/Applications/MatPhoto.app/Contents/MacOS/MatPhoto")!.Replace('/', Path.DirectorySeparatorChar));
        Assert.Null(MacAppBundle.BundleOf("/usr/local/bin/MatPhoto"));
    }
}

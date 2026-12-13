using MatDesktop;
using MatPhoto.Core.Business;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto;

/// <summary>
/// MatPhoto was called ThixPhoto until 0.1.105 (exe, setup, bundle info.schmoldt.thixphoto, folders, manifest thixphoto-update.json). An installed ThixPhoto still asks
/// thixphoto-update.json: the desktop workflow writes it as a copy of matphoto-update.json, so its updater installs MatPhoto (Windows: MatPhotoSetup.exe --update; macOS: MatPhoto.app
/// in the place of ThixPhoto.app). Here MatPhoto takes over what the old one leaves (MatDesktop's <see cref="MatLegacyInstall"/>):
///  - <see cref="ChoicesForFirstInstall"/>: the first install keeps ThixPhoto's autostart and desktop shortcut.
///  - <see cref="TakeOver"/> (every start of the installed MatPhoto): macOS moves ThixPhoto.app to MatPhoto.app first; then a running ThixPhoto ends, its data folder (libraries, presets,
///    settings, indexes, previews, models; thixphoto.db as matphoto.db) moves to MatPhoto's once, and its autostart, shortcuts, uninstall entry, program folder or bundle go.
/// The secrets (device token, AI key, share passwords) are read with ThixPhoto's DPAPI entropy or Keychain service when MatPhoto's do not open them (TokenStore).
/// </summary>
internal static class LegacyInstallation
{
    public static readonly MatLegacyNames Names = new("ThixPhoto", "MatPhoto", "info.schmoldt.thixphoto")
    {
        FileRenames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["thixphoto.db"] = Path.GetFileName(AppPaths.DatabaseFile) },
    };

    private static MatLegacyInstall Legacy => new(Names, AppPaths.DataDirectory, log: Log.Info);

    /// <summary>Only the installed MatPhoto (never a development run, one with its own data folder, the self test or a snapshot).</summary>
    public static bool AppliesTo(string executablePath) =>
        !AppPaths.HasOverride && !AppInfo.IsLocalBuild &&
        (OperatingSystem.IsWindows() ? InstallService.IsInstalledExecutable(executablePath) : OperatingSystem.IsMacOS() && MatLegacyInstall.BundleOf(executablePath) is not null);

    /// <summary>Windows: the install options of a first install, ThixPhoto's autostart, desktop shortcut and automatic updates where the command line says nothing.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static InstallChoices? ChoicesForFirstInstall(InstallChoices? choices)
    {
        if (InstallService.IsInstalled)
        {
            return choices;
        }

        var legacy = Legacy;
        var (desktopShortcut, autostart) = legacy.ChoicesOfOldInstallation();
        // the automatic updates as ThixPhoto had them (its settings were taken over just before)
        bool? updates = legacy.EarlierAdoption == MatLegacyAdoption.Adopted ? SettingsService.Get().InstallUpdatesAutomatically : null;
        return desktopShortcut is null && autostart is null && updates is null
            ? choices
            : (choices ?? new InstallChoices()).Over(new InstallChoices(desktopShortcut, autostart, updates));
    }

    /// <summary>
    /// Windows, the setup before a first install (quiet, "--update" from ThixPhoto's updater, or the assistant): the install writes settings.json (the automatic
    /// updates), which would count as data of MatPhoto's own, so ThixPhoto's data is taken over first.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static void AdoptBeforeFirstInstall()
    {
        if (AppPaths.HasOverride || AppInfo.IsLocalBuild || InstallService.IsInstalled)
        {
            return;
        }

        Adopt(Legacy);
    }

    /// <summary>
    /// At the start of the installed MatPhoto, before anything reads the data folder. Returns false when MatPhoto must end now (macOS: it moves its bundle and opens again).
    /// The removal runs in the background (a folder in use is tried a few times).
    /// </summary>
    public static bool TakeOver(string executablePath)
    {
        if (!AppliesTo(executablePath))
        {
            return true;
        }

        var legacy = Legacy;
        if (OperatingSystem.IsMacOS() && legacy.OldBundleToRename(executablePath) is { } oldBundle)
        {
            legacy.StartRename(oldBundle, Path.Combine(Path.GetTempPath(), "matphoto-rename"), Path.Combine(AppPaths.LogDirectory, "update.log"));
            return false;
        }

        Adopt(legacy);

        _ = Task.Run(() => legacy.RemoveOldInstallation(executablePath,
            enableAutostart: () =>
            {
                if (!AutostartService.IsEnabled())
                {
                    AutostartService.WriteEntry(executablePath);
                }
            },
            enableDesktopShortcut: () =>
            {
                if (OperatingSystem.IsWindows() && !InstallService.HasDesktopShortcut)
                {
                    InstallService.SetDesktopShortcut(true);
                }
            }));
        return true;
    }

    /// <summary>A running ThixPhoto ends, then its data folder moves here (once).</summary>
    private static void Adopt(MatLegacyInstall legacy)
    {
        legacy.StopOldProcesses();
        if (legacy.AdoptData(Path.GetFileName(AppPaths.SettingsFile), Path.GetFileName(AppPaths.DatabaseFile)) == MatLegacyAdoption.Adopted)
        {
            SettingsStore.Reset();
        }
    }
}

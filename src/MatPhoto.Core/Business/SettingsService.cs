using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Business;

/// <summary>
/// Reading and changing the settings of this computer. Every change is checked here (values, policy) before it is
/// saved; the UI only offers. <see cref="Changed"/> tells the app (theme, watcher, updates) what is new.
/// </summary>
public static class SettingsService
{
    /// <summary>Raised after every saved change (any thread).</summary>
    public static event EventHandler<AppSettings>? Changed;

    public static AppSettings Get() => SettingsStore.Read();

    /// <summary>Changes general settings (not the cloud connection: <see cref="CloudSyncService"/>).</summary>
    public static AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var current = SettingsStore.Read();
        var changed = change(current);
        var next = changed with
        {
            Cloud = current.Cloud,
            DeviceId = current.DeviceId,
            CurrentLibraryId = current.CurrentLibraryId,
            Ai = changed.Ai with { ProtectedApiKey = current.Ai.ProtectedApiKey },
        };
        Validate(next);
        return Save(_ => next);
    }

    /// <summary>The modes of the main window that are remembered (MatDesktop's MatWindowMode): never minimised.</summary>
    private static readonly HashSet<string> WindowModes = new(StringComparer.Ordinal) { "Normal", "Maximized", "FullScreen" };

    /// <summary>Things the app remembers by itself (window place, size and mode, folded menu, first start): no configuration lock.</summary>
    public static AppSettings Remember(Func<AppSettings, AppSettings> change)
    {
        var current = SettingsStore.Read();
        var next = change(current);
        return Save(_ => current with
        {
            WindowWidth = Math.Clamp(next.WindowWidth, 720, 4000),
            WindowHeight = Math.Clamp(next.WindowHeight, 480, 3000),
            WindowX = next.WindowX,
            WindowY = next.WindowY,
            WindowMode = WindowModes.Contains(next.WindowMode) ? next.WindowMode : "Normal",
            IsSidebarCollapsed = next.IsSidebarCollapsed,
            IsPanelOpen = next.IsPanelOpen,
            HideRejected = next.HideRejected,
            FirstStartDone = next.FirstStartDone,
            CurrentLibraryId = next.CurrentLibraryId,
            ThumbnailSize = Math.Clamp(next.ThumbnailSize, AppSettings.MinThumbnailSize, AppSettings.MaxThumbnailSize),
            ExportFolder = next.ExportFolder,
            ExportPresetId = next.ExportPresetId,
        });
    }

    /// <summary>The protected API key of the AI service (only <see cref="AiService"/>).</summary>
    internal static AppSettings UpdateAiKey(string protectedKey) =>
        Save(settings => settings with { Ai = settings.Ai with { ProtectedApiKey = protectedKey } });

    /// <summary>The cloud part (only <see cref="CloudSyncService"/>).</summary>
    internal static AppSettings UpdateCloud(Func<CloudSettings, CloudSettings> change) =>
        Save(settings => settings with { Cloud = change(settings.Cloud) });

    /// <summary>This computer in the journals of the libraries: made once, then always the same.</summary>
    public static Guid DeviceId()
    {
        var settings = SettingsStore.Read();
        if (settings.DeviceId != Guid.Empty)
        {
            return settings.DeviceId;
        }

        return Save(current => current.DeviceId == Guid.Empty ? current with { DeviceId = Guid.NewGuid() } : current).DeviceId;
    }

    private static AppSettings Save(Func<AppSettings, AppSettings> change)
    {
        var saved = SettingsStore.Update(change);
        Changed?.Invoke(null, saved);
        return saved;
    }

    private static void Validate(AppSettings settings)
    {
        if (settings.ThumbnailSize is < AppSettings.MinThumbnailSize or > AppSettings.MaxThumbnailSize)
        {
            throw new BusinessException(F("Die Größe der Vorschaubilder: {0} bis {1}.", "The thumbnail size: {0} to {1}.", AppSettings.MinThumbnailSize, AppSettings.MaxThumbnailSize), nameof(AppSettings.ThumbnailSize));
        }

        if (settings.WatchIntervalSeconds is < 5 or > 3600)
        {
            throw new BusinessException(T("Nach Änderungen sehen: alle 5 bis 3600 Sekunden.", "Check for changes: every 5 to 3600 seconds."), nameof(AppSettings.WatchIntervalSeconds));
        }

        if (!Enum.IsDefined(settings.Theme) || !Enum.IsDefined(settings.ImportMode))
        {
            throw new BusinessException(T("Diese Auswahl gibt es nicht.", "This choice doesn’t exist."));
        }

        AiService.Validate(settings.Ai);
    }
}

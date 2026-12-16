namespace MatPhoto.Core.Models;

public enum ThemeChoice
{
    System = 0,
    Light = 1,
    Dark = 2,
}

/// <summary>What the import does with the files it took.</summary>
public enum ImportMode
{
    /// <summary>Copies them into the library (the card or folder keeps them).</summary>
    Copy = 0,

    /// <summary>Moves them into the library.</summary>
    Move = 1,
}

/// <summary>The settings of this computer (settings.json). Only <see cref="Business.SettingsService"/> writes them.</summary>
public sealed record AppSettings
{
    public const int MinThumbnailSize = 100;
    public const int MaxThumbnailSize = 400;

    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>The language of the program: <c>de</c>, <c>en</c> or null (the system decides). It takes effect at the next start (MatDesktop's MatLanguage).</summary>
    public string? Language { get; init; }

    /// <summary>The library the window shows (null: the first one).</summary>
    public Guid? CurrentLibraryId { get; init; }

    // ---- Library ----

    /// <summary>The height of a tile in the grid (device-independent pixels).</summary>
    public int ThumbnailSize { get; init; } = 180;

    /// <summary>Look for changes of other computers and of the folders every so many seconds (journals, new files).</summary>
    public int WatchIntervalSeconds { get; init; } = 30;

    /// <summary>Check the whole library at start (new, changed and removed files).</summary>
    public bool ScanOnStart { get; init; } = true;

    /// <summary>Keep thumbnails in the library (<c>.thixphoto/cache</c>), so the other computers need not make them again.</summary>
    public bool ShareThumbnails { get; init; } = true;

    // ---- Import, export ----

    public ImportMode ImportMode { get; init; } = ImportMode.Copy;

    /// <summary>Files the library has already (the same content: <c>ContentHash</c>) are left out of an import; twins within one import always are.</summary>
    public bool ImportSkipsDuplicates { get; init; } = true;

    /// <summary>The folder the last export went to.</summary>
    public string ExportFolder { get; init; } = "";

    public Guid? ExportPresetId { get; init; }

    // ---- Updates ----

    public bool CheckForUpdates { get; init; } = true;

    /// <summary>Full auto update: install new versions without asking (on by default, the setup offers it).</summary>
    public bool InstallUpdatesAutomatically { get; init; } = true;

    // ---- Window ----

    /// <summary>
    /// "Anwendung ins Tray minimieren" (installer.json, Einstellungen › Allgemein): on, the icon in the tray (macOS: the menu bar, in the Dock
    /// only while the window is open) and closing the window only hides it; off, no tray icon, closing the window ends MatPhoto and a start in
    /// the background shows the window. Off by default: MatPhoto is a photo program that is opened to look at and edit photos and closed after
    /// it (it reads the library again when it starts: <see cref="ScanOnStart"/>).
    /// </summary>
    public bool MinimizeToTray { get; init; }

    // ---- Remembered by the app ----

    /// <summary>This computer in the journals of the libraries (made once, never changes).</summary>
    public Guid DeviceId { get; init; }

    /// <summary>The normal size of the main window (device-independent pixels; also while it is maximised: the size it goes back to).</summary>
    public double WindowWidth { get; init; } = 1320;

    public double WindowHeight { get; init; } = 860;

    /// <summary>
    /// Where the main window was: its top left corner in the units of the desktop (MatDesktop's MatWindowPlacement), null when it was never
    /// placed (it starts centred). At the start MatDesktop checks it against the screens connected now.
    /// </summary>
    public int? WindowX { get; init; }

    public int? WindowY { get; init; }

    /// <summary>How the main window was shown: Normal, Maximized or FullScreen (MatWindowMode; it starts so again).</summary>
    public string WindowMode { get; init; } = "Normal";

    /// <summary>The menu at the left of the main window is folded to its icons.</summary>
    public bool IsSidebarCollapsed { get; init; }

    /// <summary>The panel at the right of the grid (information, develop) is shown.</summary>
    public bool IsPanelOpen { get; init; } = true;

    /// <summary>"Abgelehnte ausblenden" of albums and collections: their rejected photos are left out (else they show dimmed). Per computer.</summary>
    public bool HideRejected { get; init; }

    public bool FirstStartDone { get; init; }

    public CloudSettings Cloud { get; init; } = new();

    /// <summary>The local AI (describe photos, search by meaning).</summary>
    public AiSettings Ai { get; init; } = new();

    /// <summary>
    /// The recognition of faces looks for faces on this computer and groups them into people (off until a person switches it on; the names a sidecar has show
    /// anyway).
    /// </summary>
    public bool FacesEnabled { get; init; }

    /// <summary>The image model of the rules of the inbox (step 4 of MatPhoto's INBOX-RULES.md) works on this computer; off by default (its files: about 215 MB).</summary>
    public bool ImageModelEnabled { get; init; }
}

/// <summary>The connection to MatCloud. The device token is stored protected (DPAPI / Keychain), not in here.</summary>
public sealed record CloudSettings
{
    /// <summary>The address of the cloud, e.g. https://cloud.example.com. Empty = not connected.</summary>
    public string ServerUrl { get; init; } = "";

    public string UserName { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string DeviceName { get; init; } = "";

    public long DeviceId { get; init; }

    /// <summary>The highest revision of the account this computer has applied.</summary>
    public long LastRevision { get; init; }

    /// <summary>The device token, protected for this user (Windows DPAPI); on macOS it lives in the Keychain.</summary>
    public string ProtectedToken { get; init; } = "";

    public bool IsConnected => ServerUrl.Length > 0 && DeviceId > 0;
}

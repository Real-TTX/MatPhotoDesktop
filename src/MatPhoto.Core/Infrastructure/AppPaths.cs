namespace MatPhoto.Core.Infrastructure;

/// <summary>
/// Where MatPhoto keeps its own files on this computer. The photos and everything a library says about them (sidecars, collections, journals) live in the
/// library itself; here are only the definitions of the libraries and presets, the index of each library (a cache that can always be made again), the
/// previews, the settings, updates and logs.
///   Windows: %LocalAppData%\MatPhoto
///   macOS:   ~/Library/Application Support/MatPhoto
/// </summary>
public static class AppPaths
{
    /// <summary>Developers can point MatPhoto to a separate folder (sample data, screenshots) with this variable.</summary>
    public const string DataDirectoryVariable = "MATPHOTO_DATA_DIR";

    private static string? _dataDirectoryOverride = NullIfEmpty(Environment.GetEnvironmentVariable(DataDirectoryVariable));

    public static string DataDirectory => _dataDirectoryOverride ?? Path.Combine(UserFolder(), AppInfo.ProductName);

    /// <summary>Libraries and presets with their cloud state (SQLite).</summary>
    public static string DatabaseFile => Path.Combine(DataDirectory, "matphoto.db");

    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    public static string UpdateDirectory => Path.Combine(DataDirectory, "updates");

    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>Where SMB shares are mounted on macOS when MatPhoto mounts them itself.</summary>
    public static string MountDirectory => Path.Combine(DataDirectory, "mounts");

    /// <summary>The index of a library (<c>libraries/&lt;id&gt;/index.db</c>) and its local caches.</summary>
    public static string LibraryDirectory(Guid libraryId) => Path.Combine(DataDirectory, "libraries", libraryId.ToString("N"));

    /// <summary>The photos opened in MatPixel: a folder per order (<see cref="MatPixelOrders"/>), never in the library.</summary>
    public static string MatPixelDirectory => Path.Combine(DataDirectory, "matpixel");

    /// <summary>True when a developer or a test pointed MatPhoto to its own folder: it is then its own instance.</summary>
    public static bool HasOverride => _dataDirectoryOverride is not null;

    /// <summary>Tests use a temporary folder.</summary>
    internal static void UseDirectoryForTests(string? directory) => _dataDirectoryOverride = directory;

    private static string UserFolder() => OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
        : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

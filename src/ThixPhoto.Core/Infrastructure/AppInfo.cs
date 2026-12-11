using System.Reflection;
using System.Runtime.InteropServices;

namespace ThixPhoto.Core.Infrastructure;

/// <summary>Version, channel and build number baked in at build time (Directory.Build.props).</summary>
public static class AppInfo
{
    private static readonly Assembly ThisAssembly = typeof(AppInfo).Assembly;

    private static readonly string BuiltVersion =
        ThisAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "local";

    private static readonly string BuiltChannel = ReadMetadata("ThixPhotoChannel") ?? "local";

    private static readonly int BuiltNumber = int.TryParse(ReadMetadata("ThixPhotoBuildNumber"), out var number) ? number : 0;

    private static Pinned? _pinned;

    /// <summary>
    /// The technical name: program and data folders, single instance, the shortcuts of old versions, user agent. It stays ThixPhoto
    /// (Matthix.Apps docs/NAMING.md §5), so installations, data and accounts carry on.
    /// </summary>
    public const string ProductName = "ThixPhoto";

    /// <summary>The name the person sees everywhere (window, menu bar, Start menu, tray, setup): the desktop client of MatPhoto carries its name.</summary>
    public const string DisplayName = "MatPhoto";

    /// <summary>The name with its variant: only under "Über" (NAMING.md §3).</summary>
    public const string AboutName = "MatPhoto Desktop";

    /// <summary>e.g. 0.1.42-20261114, nightly-43-20261114 or local-20261114.</summary>
    public static string Version => _pinned?.Version ?? BuiltVersion;

    /// <summary>release, nightly or local.</summary>
    public static string Channel => _pinned?.Channel ?? BuiltChannel;

    public static int BuildNumber => _pinned?.BuildNumber ?? BuiltNumber;

    /// <summary>owner/name of the GitHub repository that publishes the builds.</summary>
    public static string Repository { get; } = ReadMetadata("ThixPhotoRepository") ?? "Real-TTX/MatPhotoDesktop";

    public static bool IsLocalBuild => Channel == "local";

    /// <summary>"Windows" or "macOS" (sent to the cloud with the device).</summary>
    public static string PlatformName => OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : RuntimeInformation.OSDescription;

    /// <summary>The name of this computer, offered as the device name for the cloud.</summary>
    public static string MachineName
    {
        get
        {
            if (_pinned is not null)
            {
                return _pinned.MachineName;
            }

            try
            {
                return Environment.MachineName;
            }
            catch (InvalidOperationException)
            {
                return "Computer";
            }
        }
    }

    /// <summary>
    /// Shows a fixed version, channel and computer name instead of the built ones (the snapshots of "ThixPhoto --snapshot"
    /// look the same from every build and machine); null = the built values again.
    /// </summary>
    internal static void Pin(string? version, string channel = "release", int buildNumber = 0, string machineName = "Computer") =>
        _pinned = version is null ? null : new Pinned(version, channel, buildNumber, machineName);

    private static string? ReadMetadata(string key) =>
        ThisAssembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(attribute => attribute.Key == key)?.Value;

    private sealed record Pinned(string Version, string Channel, int BuildNumber, string MachineName);
}

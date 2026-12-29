using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using MatPhoto.Core.Business;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Platform;

/// <summary>
/// MatPixel Desktop on this computer (MatPixel's docs/EDIT.md, "On one computer: an order file"): where it is installed, whether it is new enough to take orders, and
/// starting it with one. Windows: <c>InstallLocation</c> of its entry in "Installierte Apps", there <c>MatPixel.exe</c>, with the order file as its only argument.
/// macOS: the app with its bundle id, opened with the file. Also MatLauncher, which installs and updates it.
/// </summary>
internal static class MatPixelProgram
{
    /// <summary>The first MatPixel that knows orders.</summary>
    public static readonly Version FirstVersion = new(0, 2, 0);

    public const string ReleasesAddress = "https://github.com/Real-TTX/MatPixelDesktop/releases/latest";

    private const string BundleId = "info.schmoldt.matpixel.desktop";
    private const string LauncherAppId = "matpixel";
    private const string UninstallKeys = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";

    /// <summary>The installed MatPixel: its exe or bundle and its version (null: it says none).</summary>
    internal sealed record Installed(string Path, Version? Version);

    /// <summary>Tests: the MatPixel of this computer (it answers null for none); no test looks into the registry or the programs of the person.</summary>
    internal static Func<Installed?>? FindForTests { get; set; }

    /// <summary>Tests: gets the order file instead of MatPixel.</summary>
    internal static Action<string>? StartForTests { get; set; }

    /// <summary>Tests: the MatLauncher of this computer (it answers null for none).</summary>
    internal static Func<string?>? FindLauncherForTests { get; set; }

    /// <summary>Tests: gets the program and its arguments instead of MatLauncher.</summary>
    internal static Action<string, IReadOnlyList<string>>? StartLauncherForTests { get; set; }

    public static MatPixelState State => StateOf(Find());

    internal static MatPixelState StateOf(Installed? installed) =>
        installed is null ? MatPixelState.Missing : installed.Version is { } version && version < FirstVersion ? MatPixelState.TooOld : MatPixelState.Ready;

    /// <summary>Starts MatPixel with an order; one that runs already takes it over.</summary>
    public static void Start(string orderFile)
    {
        if (StartForTests is { } test)
        {
            test(orderFile);
            return;
        }

        var start = OperatingSystem.IsMacOS()
            ? new ProcessStartInfo("/usr/bin/open") { ArgumentList = { "-b", BundleId, orderFile }, UseShellExecute = false }
            : new ProcessStartInfo((Find() ?? throw new FileNotFoundException("MatPixel is not installed.")).Path) { ArgumentList = { orderFile }, UseShellExecute = false };
        using var process = Process.Start(start);
    }

    /// <summary>The page of MatPixel in MatLauncher; false when there is no MatLauncher here or it did not start.</summary>
    public static bool ShowInLauncher()
    {
        if (FindLauncher() is not { } launcher)
        {
            return false;
        }

        if (StartLauncherForTests is { } test)
        {
            test(launcher, ["--show-app", LauncherAppId]);
            return true;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(launcher) { ArgumentList = { "--show-app", LauncherAppId }, UseShellExecute = false });
            return process is not null;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Log.Warning($"MatLauncher did not start: {exception.Message}");
            return false;
        }
    }

    public static bool HasLauncher => FindLauncher() is not null;

    private static Installed? Find()
    {
        if (FindForTests is { } test)
        {
            return test();
        }

        if (OperatingSystem.IsWindows())
        {
            return FromFolder(InstallLocation("MatPixel"));
        }

        return OperatingSystem.IsMacOS() ? FromBundle(FindBundle()) : OperatingSystem.IsLinux() ? FromLinux(LinuxProgram("MatPixel")) : null;
    }

    /// <summary>Windows: MatPixel.exe in the folder its setup wrote into the uninstall entry.</summary>
    internal static Installed? FromFolder(string? folder)
    {
        var program = folder is null ? null : Path.Combine(folder, "MatPixel.exe");
        if (program is null || !File.Exists(program))
        {
            return null;
        }

        var version = FileVersionInfo.GetVersionInfo(program);
        return new Installed(program, version.FileVersion is null ? null : new Version(version.FileMajorPart, version.FileMinorPart, version.FileBuildPart));
    }

    /// <summary>Linux: where the install script of every app puts it.</summary>
    private static string LinuxProgram(string name) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "opt", name, name);

    private static Installed? FromLinux(string program) => !File.Exists(program) ? null
        : new Installed(program, LinuxApp.ReadInfo(Path.GetDirectoryName(program)!) is { } info && Version.TryParse(info.Version.Split('-')[0], out var version) ? new Version(version.Major, version.Minor, Math.Max(0, version.Build)) : null);

    /// <summary>macOS: the bundle and the version of its Info.plist.</summary>
    internal static Installed? FromBundle(string? bundle)
    {
        if (bundle is null || !Directory.Exists(bundle))
        {
            return null;
        }

        try
        {
            using var reader = XmlReader.Create(Path.Combine(bundle, "Contents", "Info.plist"), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            var version = XDocument.Load(reader).Descendants("key").FirstOrDefault(key => key.Value == "CFBundleShortVersionString")?.ElementsAfterSelf().FirstOrDefault()?.Value;
            return new Installed(bundle, Version.TryParse(version, out var parsed) ? new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build)) : null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException)
        {
            return new Installed(bundle, null);
        }
    }

    [SupportedOSPlatform("windows")]
    private static string? InstallLocation(string product)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallKeys + product);
            return key?.GetValue("InstallLocation") is string { Length: > 0 } folder ? folder.Trim('"') : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("macos")]
    private static string? FindBundle()
    {
        var places = new[] { "/Applications/MatPixel.app", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications", "MatPixel.app") };
        return places.FirstOrDefault(Directory.Exists) ?? Ask("/usr/bin/mdfind", $"kMDItemCFBundleIdentifier == '{BundleId}'")?.Split('\n').FirstOrDefault(Directory.Exists);
    }

    /// <summary>
    /// MatLauncher: the one that keeps an app of this computer up to date (its files, see <see cref="LauncherLink"/>), else where its setup put it.
    /// </summary>
    private static string? FindLauncher()
    {
        if (FindLauncherForTests is { } test)
        {
            return test();
        }

        try
        {
            if (Directory.Exists(LauncherLink.Folder)
                && Directory.EnumerateFiles(LauncherLink.Folder, "*.json").Select(LauncherOf).FirstOrDefault(File.Exists) is { } launcher)
            {
                return launcher;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        if (OperatingSystem.IsWindows())
        {
            return InstallLocation("MatLauncher") is { } folder && Path.Combine(folder, "MatLauncher.exe") is var program && File.Exists(program) ? program : null;
        }

        const string onMac = "/Applications/MatLauncher.app/Contents/MacOS/MatLauncher";
        return OperatingSystem.IsMacOS() && File.Exists(onMac) ? onMac : OperatingSystem.IsLinux() && File.Exists(LinuxProgram("MatLauncher")) ? LinuxProgram("MatLauncher") : null;
    }

    private static string? LauncherOf(string file)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("launcher", out var launcher)
                   && launcher.ValueKind == JsonValueKind.String ? launcher.GetString() : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static string? Ask(string program, params string[] arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false, RedirectStandardOutput = true });
            var answer = process?.StandardOutput.ReadToEndAsync();
            return answer?.Wait(TimeSpan.FromSeconds(3)) == true ? answer.Result : null;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or AggregateException)
        {
            return null;
        }
    }
}

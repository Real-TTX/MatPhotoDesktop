using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Platform.Mac;

namespace MatPhoto.Core.Platform;

/// <summary>
/// What the system does with a file or folder: open it, show it in Explorer / Finder, move it to the trash (or delete it for
/// good where there is no trash: a share in the network). Only <see cref="Business.FileActionService"/> calls these; it checks
/// first whether it may.
/// </summary>
internal static partial class FileSystemActions
{
    /// <summary>Tests see what would happen instead of the system doing it.</summary>
    internal static Action<string, string>? ForTests { get; set; }

    public static void Open(string path)
    {
        if (ForTests is { } test)
        {
            test("open", path);
            return;
        }

        var startInfo = OperatingSystem.IsMacOS()
            ? new ProcessStartInfo("/usr/bin/open") { ArgumentList = { path }, UseShellExecute = false }
            : OperatingSystem.IsLinux()
                ? new ProcessStartInfo("xdg-open") { ArgumentList = { path }, UseShellExecute = false }
                : new ProcessStartInfo(path) { UseShellExecute = true };
        Process.Start(startInfo)?.Dispose();
    }

    /// <summary>Opens the folder around the path with the path chosen.</summary>
    public static void Reveal(string path)
    {
        if (ForTests is { } test)
        {
            test("reveal", path);
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo("explorer.exe") { Arguments = $"/select,\"{path}\"", UseShellExecute = false })?.Dispose();
        }
        else if (OperatingSystem.IsMacOS())
        {
            Process.Start(new ProcessStartInfo("/usr/bin/open") { ArgumentList = { "-R", path }, UseShellExecute = false })?.Dispose();
        }
        else
        {
            Open(Path.GetDirectoryName(path) ?? path);
        }
    }

    /// <summary>Moves the path to the trash; true when it is there. False: the system has no trash for it (deleted for good).</summary>
    public static bool Delete(string path, bool useTrash)
    {
        if (ForTests is { } test)
        {
            test(useTrash ? "trash" : "delete", path);
            DeleteForGood(path);
            return useTrash;
        }

        if (useTrash && OperatingSystem.IsWindows())
        {
            DeleteWindows(path, toRecycleBin: true);
            return !File.Exists(path) && !Directory.Exists(path);
        }

        if (useTrash && ((OperatingSystem.IsMacOS() && MacTrash.MoveToTrash(path)) || (OperatingSystem.IsLinux() && MatPhoto.Core.Business.LinuxApp.MoveToTrash(path))))
        {
            return true;
        }

        if (OperatingSystem.IsWindows())
        {
            DeleteWindows(path, toRecycleBin: false);
            return false;
        }

        DeleteForGood(path);
        return false;
    }

    /// <summary>
    /// Moves the path into the system's trash only where there surely is one – Windows: a local fixed drive (a share and a memory card have none, a delete there
    /// is for good) whose recycle bin takes it (not set to delete at once, the file not larger than the bin; else Windows would delete it for good without a
    /// word – what it decides only itself, it asks first: FOF_WANTNUKEWARNING, declined it stays); macOS: Finder's trash. False leaves it as it is, never
    /// deleted for good.
    /// </summary>
    public static bool TryTrash(string path)
    {
        if (ForTests is { } test)
        {
            test("trash", path);
            DeleteForGood(path);
            return true;
        }

        if (OperatingSystem.IsWindows())
        {
            if (!HasRecycleBin(path) || !RecycleBinTakes(path))
            {
                return false;
            }

            return RecycleWindows(path) && !File.Exists(path) && !Directory.Exists(path);
        }

        return ((OperatingSystem.IsMacOS() && MacTrash.MoveToTrash(path)) || (OperatingSystem.IsLinux() && MatPhoto.Core.Business.LinuxApp.MoveToTrash(path)));
    }

    /// <summary>
    /// Whether the recycle bin of the path's drive takes a file of its size, as far as its settings tell (Explorer's per drive, the policies): not when it
    /// deletes at once (NukeOnDelete) or the file is larger than the bin. A drive whose bin was never set has Windows' default – there Windows asks before it
    /// would delete for good (<see cref="RecycleWindows"/>).
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static bool RecycleBinTakes(string path)
    {
        try
        {
            var size = File.Exists(path) ? new FileInfo(path).Length : 0;
            var root = Path.GetPathRoot(Path.GetFullPath(path))!;
            using (var policy = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer"))
            using (var machine = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer"))
            {
                if (policy?.GetValue("NukeOnDelete") is 1 || machine?.GetValue("NukeOnDelete") is 1)
                {
                    return false;
                }

                if ((policy?.GetValue("RecycleBinSize") ?? machine?.GetValue("RecycleBinSize")) is int percent && size > new DriveInfo(root).TotalSize / 100 * percent)
                {
                    return false;
                }
            }

            var volume = new char[64];
            if (!GetVolumeNameForVolumeMountPoint(root.EndsWith('\\') ? root : root + "\\", volume, (uint)volume.Length))
            {
                return true;
            }

            // \\?\Volume{guid}\ → Explorer's settings of the bin of that drive
            var name = new string(volume).TrimEnd('\0');
            var guid = name[(name.IndexOf('{', StringComparison.Ordinal) is var start and >= 0 ? start : 0)..].TrimEnd('\\');
            using var bin = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + guid);
            return bin is null || (bin.GetValue("NukeOnDelete") is not 1 && !(bin.GetValue("MaxCapacity") is int megabytes && size > megabytes * 1024L * 1024L));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            // what cannot be read leaves it to Windows' question
            return true;
        }
    }

    /// <summary>
    /// Into the recycle bin through SHFileOperation, never for good: FOF_WANTNUKEWARNING makes Windows ask before it would delete instead (a file too large for
    /// the bin); declined or stopped, false and the file stays. An error throws.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static bool RecycleWindows(string path)
    {
        var operation = new ShFileOperation
        {
            Function = FoDelete,
            From = path + "\0\0",
            Flags = (ushort)(FofNoConfirmation | FofNoErrorUi | FofSilent | FofAllowUndo | FofWantNukeWarning),
        };
        var result = SHFileOperation(ref operation);
        if (operation.AnyOperationsAborted || result is ErrorCancelled or DeOpCancelled)
        {
            Log.Info($"Trash: {Path.GetFileName(path)} stays where it is (the recycle bin would not take it)");
            return false;
        }

        if (result != 0)
        {
            throw new IOException(F("Löschen ist fehlgeschlagen (Fehler {0}). Ist die Datei geöffnet oder schreibgeschützt?", "Deleting failed (error {0}). Is the file open or read-only?", result));
        }

        return true;
    }

    /// <summary>A path on a local fixed drive of Windows: its recycle bin takes it.</summary>
    private static bool HasRecycleBin(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\", StringComparison.Ordinal) || Path.GetPathRoot(full) is not { Length: > 0 } drive)
        {
            return false;
        }

        try
        {
            return new DriveInfo(drive).DriveType == DriveType.Fixed;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void DeleteForGood(string path)
    {
        if (Directory.Exists(path))
        {
            var info = new DirectoryInfo(path);
            if (info.LinkTarget is not null)
            {
                info.Delete(); // the link, never what it points to
            }
            else
            {
                info.Delete(recursive: true);
            }
        }
        else if (File.Exists(path))
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }

    /// <summary>SHFileOperation: the recycle bin with FOF_ALLOWUNDO (network paths have none: there it deletes for good).</summary>
    [SupportedOSPlatform("windows")]
    private static void DeleteWindows(string path, bool toRecycleBin)
    {
        var operation = new ShFileOperation
        {
            Function = FoDelete,
            From = path + "\0\0",
            Flags = (ushort)(FofNoConfirmation | FofNoErrorUi | FofSilent | (toRecycleBin ? FofAllowUndo : 0)),
        };
        var result = SHFileOperation(ref operation);
        if (result != 0 || operation.AnyOperationsAborted)
        {
            throw new IOException(F("Löschen ist fehlgeschlagen (Fehler {0}). Ist die Datei geöffnet oder schreibgeschützt?", "Deleting failed (error {0}). Is the file open or read-only?", result));
        }
    }

    private const uint FoDelete = 3;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoErrorUi = 0x0400;
    private const ushort FofWantNukeWarning = 0x4000;
    private const int ErrorCancelled = 1223;
    private const int DeOpCancelled = 0x75;

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeNameForVolumeMountPoint(string mountPoint, [Out] char[] volumeName, uint length);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOperation
    {
        public IntPtr Window;
        public uint Function;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool AnyOperationsAborted;
        public IntPtr NameMappings;
        public string? ProgressTitle;
    }

#pragma warning disable SYSLIB1054 // a struct with strings: the classic marshaller is simpler here
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShFileOperation operation);
#pragma warning restore SYSLIB1054
}

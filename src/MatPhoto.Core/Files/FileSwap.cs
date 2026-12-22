using System.Text;

namespace MatPhoto.Core.Files;

/// <summary>
/// Puts a finished file in the place of another one, also while somebody reads that one. Windows refuses to replace or move a file that is open without
/// <see cref="FileShare.Delete"/> ("Access to the path is denied"): a scan, another program (Lightroom, a virus scanner, a backup) or another computer on
/// the share holds it for a moment. So it is tried again for up to <see cref="Patience"/>; only then does the error reach the caller. The app's own readers
/// use <see cref="ReadAllText"/>, which stands in nobody's way.
/// </summary>
public static class FileSwap
{
    private const int AccessDenied = unchecked((int)0x80070005);
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);

    /// <summary>How long a file held by somebody else is waited for.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    /// <summary>Replaces <paramref name="path"/> by <paramref name="temporary"/> (same folder: atomic). When it fails the temporary file is gone and the old one untouched.</summary>
    public static void Replace(string temporary, string path)
    {
        try
        {
            Move(temporary, path, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the first error counts
            }

            throw;
        }
    }

    /// <summary><see cref="File.Move(string, string, bool)"/> that waits for whoever holds one of the two files right now.</summary>
    public static void Move(string source, string target, bool overwrite = false) =>
        Patiently(() =>
        {
            File.Move(source, target, overwrite);
            return true;
        }, target);

    /// <summary>Writes text (UTF-8 without BOM) to a temporary file beside <paramref name="path"/> and puts it in its place.</summary>
    public static void WriteAllText(string path, string text)
    {
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(temporary, text, new UTF8Encoding(false));
        Replace(temporary, path);
    }

    /// <summary>Reads a text file and lets others replace, move or delete it meanwhile.</summary>
    public static string ReadAllText(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary><see cref="ReadAllText"/> that waits for whoever writes the file right now: for a reader who is about to write it again.</summary>
    public static string ReadAllTextPatiently(string path) => Patiently(() => ReadAllText(path), path);

    private static T Patiently<T>(Func<T> action, string target)
    {
        var started = Environment.TickCount64;
        for (var pause = 10; ; pause = Math.Min(pause * 2, 200))
        {
            try
            {
                return action();
            }
            catch (Exception ex) when (IsHeld(ex, target) && Environment.TickCount64 - started < Patience.TotalMilliseconds)
            {
                Thread.Sleep(pause);
            }
        }
    }

    /// <summary>Somebody has the file open – not a target that is write-protected or a folder, which waiting does not change.</summary>
    private static bool IsHeld(Exception exception, string target) => OperatingSystem.IsWindows() && exception.HResult switch
    {
        SharingViolation or LockViolation => true,
        AccessDenied => !Directory.Exists(target) && !(File.Exists(target) && File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly)),
        _ => false,
    };
}

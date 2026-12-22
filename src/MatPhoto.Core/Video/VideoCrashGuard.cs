using System.Text;
using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;

namespace MatPhoto.Core.Video;

/// <summary>
/// Keeps a video that crashed MatPhoto from being decoded again by itself. While a video is decoded in the background (a poster, the strip, the opening of the
/// player) it stands in <c>&lt;data&gt;/video-guard.txt</c> (<c>libraryId\tpath</c> per line; the file is rewritten whole from memory, so two decodes at once never
/// mix their lines). A clean end of the app deletes the file (<see cref="CleanExit"/>). A file left over at the next start names the videos being decoded when
/// MatPhoto ended without that – a crash, but also a power cut or a kill –, so each is counted (<c>video-crashes.txt</c>) and only a video counted twice
/// is taken for one that crashes MatPhoto: <see cref="IsCrashed"/> (the page says "MatPhoto wurde beim Lesen dieses Videos beendet." with "Erneut versuchen" =
/// <see cref="Forgive"/>).
/// </summary>
public static class VideoCrashGuard
{
    /// <summary>Crashes of one file that make it one MatPhoto does not decode by itself any more.</summary>
    public const int CrashesToFail = 2;

    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, int> Active = new(StringComparer.Ordinal);
    private static Dictionary<string, int>? _crashes;
    private static string? _directory;

    /// <summary>The app is ending cleanly: nothing is written into the guard any more (a decode still running then ends with the app).</summary>
    private static bool _exited;

    private static string GuardFile => Path.Combine(AppPaths.DataDirectory, "video-guard.txt");

    private static string CrashFile => Path.Combine(AppPaths.DataDirectory, "video-crashes.txt");

    /// <summary>A decode of a video of a library begins; disposing the result ends it.</summary>
    public static IDisposable Enter(Guid libraryId, string path)
    {
        var key = Key(libraryId, path);
        lock (Gate)
        {
            if (_exited)
            {
                return new Entry(null);
            }

            EnsureLoaded();
            Active[key] = Active.GetValueOrDefault(key) + 1;
            WriteGuard();
        }

        return new Entry(key);
    }

    /// <summary>The video crashed MatPhoto <see cref="CrashesToFail"/> times while it was decoded: nothing decodes it by itself.</summary>
    public static bool IsCrashed(Guid libraryId, string path)
    {
        lock (Gate)
        {
            EnsureLoaded();
            return _crashes!.GetValueOrDefault(Key(libraryId, path)) >= CrashesToFail;
        }
    }

    /// <summary>"Erneut versuchen": the video is decoded again (its count starts anew).</summary>
    public static void Forgive(Guid libraryId, string path)
    {
        lock (Gate)
        {
            EnsureLoaded();
            if (_crashes!.Remove(Key(libraryId, path)))
            {
                WriteCrashes();
            }
        }
    }

    /// <summary>The app ends cleanly: what is decoded now did not crash it.</summary>
    public static void CleanExit()
    {
        lock (Gate)
        {
            _exited = true;
            Active.Clear();
            try
            {
                File.Delete(GuardFile);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // the next start counts these once – not enough to stop a video
            }
        }
    }

    /// <summary>Forgets what was read (tests switch the data folder).</summary>
    internal static void ResetForTests()
    {
        lock (Gate)
        {
            Active.Clear();
            _crashes = null;
            _directory = null;
            _exited = false;
        }
    }

    private static string Key(Guid libraryId, string path) => $"{libraryId:N}\t{path}";

    /// <summary>Once per data folder: a guard file left by the run before counts its videos as crashes.</summary>
    private static void EnsureLoaded()
    {
        if (_crashes is not null && _directory == AppPaths.DataDirectory)
        {
            return;
        }

        _directory = AppPaths.DataDirectory;
        Active.Clear();
        _crashes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in ReadLines(CrashFile))
        {
            var tab = line.LastIndexOf('\t');
            if (tab > 0 && int.TryParse(line[(tab + 1)..], out var count))
            {
                _crashes[line[..tab]] = count;
            }
        }

        var leftovers = ReadLines(GuardFile).Where(line => line.Contains('\t')).Distinct(StringComparer.Ordinal).ToList();
        if (leftovers.Count == 0)
        {
            return;
        }

        foreach (var key in leftovers)
        {
            _crashes[key] = _crashes.GetValueOrDefault(key) + 1;
            Log.Warning($"Video: MatPhoto ended while it read {key.Replace('\t', ' ')} ({_crashes[key]}×)");
        }

        WriteCrashes();
        try
        {
            File.Delete(GuardFile);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // counted again next time
        }
    }

    private static IEnumerable<string> ReadLines(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllLines(path, Encoding.UTF8) : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void WriteGuard() => WriteAtomically(GuardFile, Active.Keys);

    private static void WriteCrashes() => WriteAtomically(CrashFile, _crashes!.Select(pair => $"{pair.Key}\t{pair.Value}"));

    private static void WriteAtomically(string path, IEnumerable<string> lines)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.WriteAllLines(temporary, lines, Encoding.UTF8);
            FileSwap.Replace(temporary, path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Video: the crash guard could not be written: {exception.Message}");
        }
    }

    private sealed class Entry(string? key) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            lock (Gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                if (key is null || _exited)
                {
                    return;
                }

                if (Active.TryGetValue(key, out var count))
                {
                    if (count <= 1)
                    {
                        Active.Remove(key);
                    }
                    else
                    {
                        Active[key] = count - 1;
                    }
                }

                WriteGuard();
            }
        }
    }
}

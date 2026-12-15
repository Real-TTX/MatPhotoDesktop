using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Video;

/// <summary>
/// Whether videos can be decoded and played on this computer: the FFmpeg libraries (avcodec 63, LGPL) and OpenAL Soft, loaded on the first touch of a video –
/// never at start, so photos never wait for them and never break with them. The libraries are looked for in this order (the LGPL asks that they can be
/// replaced):
/// <list type="number">
/// <item><c>MATPHOTO_VIDEO_LIBS=&lt;folder&gt;</c> (a developer's own, a test run);</item>
/// <item><c>&lt;data&gt;/video-libs/</c> when it holds avcodec (a person's own build);</item>
/// <item>the shipped ones: the folder the single-file program extracted its natives to (<c>NATIVE_DLL_SEARCH_DIRECTORIES</c>), the program's folder
/// (MatPhoto.app/Contents/MacOS, a RID build), and <c>runtimes/&lt;rid&gt;/native</c> beside it (a build without a RID: the tests).</item>
/// </list>
/// Without them <see cref="IsAvailable"/> is false and <see cref="Error"/> says why; videos then show their icon and offer the system's player.
/// </summary>
public static class VideoSupport
{
    /// <summary>The major version of avformat/avcodec that FFmpeg.AutoGen 9.0 binds.</summary>
    public const int Major = 63;

    private static readonly Lazy<LoadResult> Loaded = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<bool> Deinterlace = new(ProbeDeinterlace);

    /// <summary>The engine loaded (FFmpeg of the right major, LGPL).</summary>
    public static bool IsAvailable => Loaded.Value.Error is null;

    /// <summary>Why the engine is not available (German, for the page); null when it is.</summary>
    public static string? Error => Loaded.Value.Error;

    /// <summary>FFmpeg's version text (<c>n9.1</c>); "" when not loaded.</summary>
    public static string Version => Loaded.Value.Version;

    /// <summary>avcodec's licence text (<c>LGPL version 2.1 or later</c>).</summary>
    public static string License => Loaded.Value.License;

    /// <summary>The folder the libraries were loaded from (OpenAL is looked for there too); null when none was found.</summary>
    public static string? LibraryFolder => Loaded.Value.Folder;

    /// <summary>avfilter with bwdif is there: interlaced pictures (AVCHD) are deinterlaced, else shown as they are.</summary>
    internal static bool CanDeinterlace => IsAvailable && Deinterlace.Value;

    /// <summary>The file name of a library in the native form of this system (<c>avcodec-63.dll</c>, <c>libavcodec.63.dylib</c>).</summary>
    public static string FileName(string name, int version) =>
        OperatingSystem.IsWindows() ? $"{name}-{version}.dll"
        : OperatingSystem.IsMacOS() ? $"lib{name}.{version}.dylib"
        : $"lib{name}.so.{version}";

    /// <summary>The file of OpenAL Soft in <see cref="LibraryFolder"/>.</summary>
    public static string OpenAlFileName => OperatingSystem.IsWindows() ? "OpenAL32.dll" : OperatingSystem.IsMacOS() ? "libopenal.1.dylib" : "libopenal.so.1";

    /// <summary>Throws the message the person sees when videos cannot be played here.</summary>
    public static void EnsureAvailable()
    {
        if (!IsAvailable)
        {
            throw new BusinessException(T("Die Videowiedergabe ist auf diesem Computer nicht verfügbar.", "Video playback is not available on this computer."));
        }
    }

    /// <summary>The folders looked in, in order (the first that holds avcodec wins).</summary>
    internal static IEnumerable<string> Candidates()
    {
        if (Environment.GetEnvironmentVariable("MATPHOTO_VIDEO_LIBS") is { Length: > 0 } own)
        {
            yield return own;
        }

        yield return Path.Combine(AppPaths.DataDirectory, "video-libs");
        if (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") is string searched)
        {
            foreach (var folder in searched.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                yield return folder;
            }
        }

        yield return AppContext.BaseDirectory;
        yield return Path.Combine(AppContext.BaseDirectory, "runtimes", RuntimeInformation.RuntimeIdentifier, "native");
        var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        var os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        yield return Path.Combine(AppContext.BaseDirectory, "runtimes", $"{os}-{arch}", "native");
    }

    private static LoadResult Load()
    {
        var avcodec = FileName("avcodec", Major);
        var folder = Candidates().FirstOrDefault(candidate => File.Exists(Path.Combine(candidate, avcodec)));
        if (folder is null)
        {
            return Fail(null, T("die Video-Bibliotheken fehlen", "the video libraries are missing"), $"no folder holds {avcodec} ({string.Join("; ", Candidates().Distinct())})");
        }

        try
        {
            ffmpeg.RootPath = folder;
            DynamicallyLoadedBindings.Initialize();
            var format = ffmpeg.avformat_version() >> 16;
            var codec = ffmpeg.avcodec_version() >> 16;
            if (format != Major || codec != Major)
            {
                return Fail(folder, T("die Video-Bibliotheken haben die falsche Version", "the video libraries have the wrong version"), $"avformat {format}, avcodec {codec}; {Major} expected");
            }

            var license = ffmpeg.avcodec_license() ?? "";
            if (!license.StartsWith("LGPL", StringComparison.Ordinal))
            {
                return Fail(folder, T("die Video-Bibliotheken haben eine andere Lizenz als LGPL", "the video libraries have a license other than LGPL"), $"licence {license}");
            }

            ffmpeg.av_log_set_level(ffmpeg.AV_LOG_ERROR);
            VideoLog.Attach();
            var version = ffmpeg.av_version_info() ?? "";
            Log.Info($"Video: FFmpeg {version} ({license}) from {folder}");
            return new LoadResult(folder, null, version, license);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or TypeInitializationException
                                              or NotSupportedException or InvalidOperationException)
        {
            return Fail(folder, T("die Video-Bibliotheken lassen sich nicht laden", "the video libraries cannot be loaded"), exception.GetBaseException().Message);
        }
    }

    private static LoadResult Fail(string? folder, string reason, string detail)
    {
        Log.Warning($"Video: not available on {RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture}): {detail}");
        return new LoadResult(folder, reason, "", "");
    }

    private static unsafe bool ProbeDeinterlace()
    {
        try
        {
            return ffmpeg.avfilter_get_by_name("bwdif") is not null && ffmpeg.avfilter_get_by_name("buffer") is not null
                   && ffmpeg.avfilter_get_by_name("buffersink") is not null;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or NotSupportedException or InvalidOperationException)
        {
            Log.Warning($"Video: no deinterlacing ({exception.GetBaseException().Message})");
            return false;
        }
    }

    private sealed record LoadResult(string? Folder, string? Error, string Version, string License);
}

using System.Text.Json;
using ThixPhoto.Core.Infrastructure;

namespace ThixPhoto.Core.Video;

/// <summary>
/// What ThixPhoto owes the video natives (LGPL): the licence texts shipped inside the program (natives/LICENSES, FFmpeg.AutoGen's MIT licence), the release
/// of our own build with its sources (natives/video-natives.json), and how a person replaces the libraries with their own.
/// </summary>
public static class VideoLicenses
{
    private const string Prefix = "ThixPhoto.Core.Licenses.";

    private static readonly Lazy<(string Tag, string Ffmpeg, string OpenAl)> Manifest = new(ReadManifest);

    /// <summary>The tag of the GitHub release the natives come from (<c>video-natives-n9.1-2</c>).</summary>
    public static string ReleaseTag => Manifest.Value.Tag;

    /// <summary>The release with the libraries, their build script and the unmodified sources it built them from.</summary>
    public static string ReleaseUrl => $"https://github.com/{AppInfo.Repository}/releases/tag/{ReleaseTag}";

    /// <summary>The versions of the build (FFmpeg <c>n9.1</c>, OpenAL Soft <c>1.25.2</c>).</summary>
    public static (string Ffmpeg, string OpenAl) Versions => (Manifest.Value.Ffmpeg, Manifest.Value.OpenAl);

    /// <summary>The line of Über.</summary>
    public static string Notice => NoticeFor(AppPaths.DataDirectory);

    /// <summary>The line of Über for a data folder (the snapshots show a typical one).</summary>
    public static string NoticeFor(string dataFolder) =>
        $"Videos: FFmpeg {Versions.Ffmpeg} (LGPL 2.1 oder später), OpenAL Soft {Versions.OpenAl} (LGPL 2.0 oder später), zlib (zlib-Lizenz) – unverändert aus "
        + $"ihren Quellen gebaut (GitHub-Release {ReleaseTag}, mit Quelltext und Build-Skript) – und FFmpeg.AutoGen (MIT). Die Bibliotheken lassen sich "
        + $"durch eigene derselben Version ersetzen: in den Ordner {Path.Combine(dataFolder, "video-libs")} legen oder THIXPHOTO_VIDEO_LIBS auf "
        + "ihren Ordner setzen.";

    /// <summary>What Über says of the libraries in use: their version and licence, shipped or replaced by the person's own (from where).</summary>
    public static string InUse()
    {
        if (!VideoSupport.IsAvailable)
        {
            return $"nicht verfügbar ({VideoSupport.Error})";
        }

        var folder = VideoSupport.LibraryFolder ?? "";
        static bool Same(string? one, string other) =>
            !string.IsNullOrEmpty(one) && Path.GetFullPath(one).TrimEnd(Path.DirectorySeparatorChar).Equals(Path.GetFullPath(other).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
        var own = Same(Environment.GetEnvironmentVariable("THIXPHOTO_VIDEO_LIBS"), folder) || Same(Path.Combine(AppPaths.DataDirectory, "video-libs"), folder);
        return $"FFmpeg {VideoSupport.Version} ({VideoSupport.License}) – {(own ? $"eigene Bibliotheken aus {folder}" : "mitgeliefert")}";
    }

    /// <summary>Every licence text, by file name (<c>FFmpeg-COPYING.LGPLv2.1</c>, <c>OpenAL-Soft-COPYING</c>, <c>zlib-LICENSE</c> …).</summary>
    public static IReadOnlyList<(string Name, string Text)> Texts()
    {
        var assembly = typeof(VideoLicenses).Assembly;
        return [.. assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(Prefix, StringComparison.Ordinal))
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(name =>
            {
                using var stream = assembly.GetManifestResourceStream(name)!;
                using var reader = new StreamReader(stream);
                return (name[Prefix.Length..], reader.ReadToEnd());
            })];
    }

    private static (string Tag, string Ffmpeg, string OpenAl) ReadManifest()
    {
        using var stream = typeof(VideoLicenses).Assembly.GetManifestResourceStream("ThixPhoto.Core.video-natives.json");
        if (stream is null)
        {
            return ("video-natives", "", "");
        }

        using var json = JsonDocument.Parse(stream);
        string Text(string name) => json.RootElement.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
        return (Text("tag"), Text("ffmpeg"), Text("openal"));
    }
}

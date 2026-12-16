using System.Text.Json;
using MatPhoto.Core.Infrastructure;

namespace MatPhoto.Core.Video;

/// <summary>
/// What MatPhoto owes the video natives (LGPL): the licence texts shipped inside the program (natives/LICENSES, FFmpeg.AutoGen's MIT licence), the release
/// of our own build with its sources (natives/video-natives.json), and how a person replaces the libraries with their own.
/// </summary>
public static class VideoLicenses
{
    private const string Prefix = "MatPhoto.Core.Licenses.";

    private static readonly Lazy<(string Tag, string Ffmpeg, string OpenAl)> Manifest = new(ReadManifest);

    /// <summary>The tag of the GitHub release the natives come from (<c>video-natives-n9.1-3</c>).</summary>
    public static string ReleaseTag => Manifest.Value.Tag;

    /// <summary>The release with the libraries, their build script and the unmodified sources it built them from.</summary>
    public static string ReleaseUrl => $"https://github.com/{AppInfo.Repository}/releases/tag/{ReleaseTag}";

    /// <summary>The versions of the build (FFmpeg <c>n9.1</c>, OpenAL Soft <c>1.25.2</c>).</summary>
    public static (string Ffmpeg, string OpenAl) Versions => (Manifest.Value.Ffmpeg, Manifest.Value.OpenAl);

    /// <summary>The line of Über.</summary>
    public static string Notice => NoticeFor(AppPaths.DataDirectory);

    /// <summary>The line of Über for a data folder (the snapshots show a typical one).</summary>
    public static string NoticeFor(string dataFolder) =>
        F("Videos: FFmpeg {0} (LGPL 2.1 oder später), OpenAL Soft {1} (LGPL 2.0 oder später), zlib (zlib-Lizenz) – unverändert aus "
          + "ihren Quellen gebaut (GitHub-Release {2}, mit Quelltext und Build-Skript) – und FFmpeg.AutoGen (MIT). Die Bibliotheken lassen sich "
          + "durch eigene derselben Version ersetzen: in den Ordner {3} legen oder MATPHOTO_VIDEO_LIBS auf "
          + "ihren Ordner setzen.",
          "Videos: FFmpeg {0} (LGPL 2.1 or later), OpenAL Soft {1} (LGPL 2.0 or later), zlib (zlib license) – built unmodified from "
          + "their sources (GitHub release {2}, with source code and build script) – and FFmpeg.AutoGen (MIT). You can replace the libraries "
          + "with your own of the same version: put them into the folder {3} or set MATPHOTO_VIDEO_LIBS to "
          + "their folder.",
          Versions.Ffmpeg, Versions.OpenAl, ReleaseTag, Path.Combine(dataFolder, "video-libs"));

    /// <summary>What Über says of the libraries in use: their version and licence, shipped or replaced by the person's own (from where).</summary>
    public static string InUse()
    {
        if (!VideoSupport.IsAvailable)
        {
            return F("nicht verfügbar ({0})", "not available ({0})", VideoSupport.Error);
        }

        var folder = VideoSupport.LibraryFolder ?? "";
        static bool Same(string? one, string other) =>
            !string.IsNullOrEmpty(one) && Path.GetFullPath(one).TrimEnd(Path.DirectorySeparatorChar).Equals(Path.GetFullPath(other).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
        var own = Same(Environment.GetEnvironmentVariable("MATPHOTO_VIDEO_LIBS"), folder) || Same(Path.Combine(AppPaths.DataDirectory, "video-libs"), folder);
        return $"FFmpeg {VideoSupport.Version} ({VideoSupport.License}) – {(own ? F("eigene Bibliotheken aus {0}", "own libraries from {0}", folder) : T("mitgeliefert", "included"))}";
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
        using var stream = typeof(VideoLicenses).Assembly.GetManifestResourceStream("MatPhoto.Core.video-natives.json");
        if (stream is null)
        {
            return ("video-natives", "", "");
        }

        using var json = JsonDocument.Parse(stream);
        string Text(string name) => json.RootElement.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
        return (Text("tag"), Text("ffmpeg"), Text("openal"));
    }
}

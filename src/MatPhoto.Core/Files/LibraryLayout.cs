using MatPhoto.Core.Models;

namespace MatPhoto.Core.Files;

/// <summary>
/// Where a library keeps what is not a photo (docs/FORMAT.md). Everything sits in one hidden folder at the top of the library, readable with any editor:
/// <code>
/// .thixphoto/library.json              the library: id, name, created, format version
/// .thixphoto/collections/&lt;id&gt;.json   a collection (name, the paths of its photos, or the filter of a smart collection)
/// .thixphoto/journal/&lt;device&gt;.jsonl  what each computer changed (one line per change; each computer writes only its own file)
/// .thixphoto/cache/&lt;xx&gt;/&lt;key&gt;.jpg     thumbnails and previews, shared by every computer
/// .thixphoto/trash/&lt;date&gt;/…           deleted photos (with their sidecars), until the trash is emptied
/// </code>
/// The marks and the development of each photo live beside it in its XMP sidecar (<c>IMG_0001.JPG.xmp</c>). <c>Imports/</c> at the top is the import folder
/// (<see cref="ImportsFolder"/>): what waits there to be sorted is no part of the library.
/// </summary>
public static class LibraryLayout
{
    /// <summary>The hidden folder of the library's own data (MatPhoto and every scan skip folders that start with a dot).</summary>
    public const string DataFolder = ".thixphoto";

    public const int FormatVersion = 1;

    public static string DataDirectory(string root) => Path.Combine(root, DataFolder);

    public static string ManifestFile(string root) => Path.Combine(root, DataFolder, "library.json");

    public static string CollectionsDirectory(string root) => Path.Combine(root, DataFolder, "collections");

    public static string JournalDirectory(string root) => Path.Combine(root, DataFolder, "journal");

    public static string CacheDirectory(string root) => Path.Combine(root, DataFolder, "cache");

    public static string TrashDirectory(string root) => Path.Combine(root, DataFolder, "trash");

    /// <summary>The sidecar of a photo: its whole name plus <c>.xmp</c> (<c>IMG_0001.CR2.xmp</c>), so a RAW and its JPEG never share one.</summary>
    public static string SidecarOf(string photoPath) => photoPath + ".xmp";

    /// <summary>The sidecar Adobe writes for a RAW (<c>IMG_0001.xmp</c>): read when MatPhoto's own is missing (a library that came from Lightroom).</summary>
    public static string AdobeSidecarOf(string photoPath) => Path.ChangeExtension(photoPath, ".xmp");

    /// <summary>
    /// Adobe's sidecar may be a file's: always for a photo; for a video only when no photo of the same name lies beside it – in a Live Photo pair
    /// <c>IMG_0001.HEIC</c> + <c>IMG_0001.MOV</c> the <c>IMG_0001.xmp</c> is the photo's (the format's reading rule 6). The folder is only looked at when there is
    /// an Adobe sidecar at all.
    /// </summary>
    public static bool MayUseAdobeSidecar(string localPath)
    {
        if (MediaFormats.Of(localPath)?.Kind != MediaKind.Video || !File.Exists(AdobeSidecarOf(localPath)))
        {
            return true;
        }

        try
        {
            var folder = Path.GetDirectoryName(localPath) ?? ".";
            var stem = Path.GetFileNameWithoutExtension(localPath);
            return !Directory.EnumerateFiles(folder, stem + ".*").Any(file =>
                Path.GetFileNameWithoutExtension(file).Equals(stem, StringComparison.OrdinalIgnoreCase) && MediaFormats.Of(file)?.Kind == MediaKind.Photo);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The sidecar to read of a file: its own, else Adobe's when <see cref="MayUseAdobeSidecar"/> (null: neither is there).</summary>
    public static string? ExistingSidecarOf(string localPath) =>
        File.Exists(SidecarOf(localPath)) ? SidecarOf(localPath)
        : File.Exists(AdobeSidecarOf(localPath)) && MayUseAdobeSidecar(localPath) ? AdobeSidecarOf(localPath)
        : null;

    /// <summary>A path of the library (<c>a/b/c.jpg</c>) on this computer.</summary>
    public static string ToLocal(string root, string libraryPath) =>
        libraryPath.Length == 0 ? root : Path.Combine(root, libraryPath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>A path on this computer as a path of the library (<c>/</c>, relative to the top).</summary>
    public static string ToLibrary(string root, string localPath) =>
        Path.GetRelativePath(root, localPath).Replace(Path.DirectorySeparatorChar, '/').Replace('\\', '/') is var relative && relative == "." ? "" : relative;

    /// <summary>The folder a file lies in (<c>a/b/c.jpg</c> → <c>a/b</c>).</summary>
    public static string ParentOf(string libraryPath)
    {
        var slash = libraryPath.LastIndexOf('/');
        return slash < 0 ? "" : libraryPath[..slash];
    }

    /// <summary>The last part of a path (<c>2023/2023.11.09 Hochzeit</c> → <c>2023.11.09 Hochzeit</c>).</summary>
    public static string NameOf(string libraryPath)
    {
        var trimmed = libraryPath.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        return slash < 0 ? trimmed : trimmed[(slash + 1)..];
    }

    /// <summary>Joins parts of a library path.</summary>
    public static string Join(string folder, string name) => folder.Length == 0 ? name : $"{folder}/{name}";

    /// <summary>Whether <paramref name="path"/> is <paramref name="folder"/> or lies inside it (without case, as the index compares; the top holds nothing this way).</summary>
    public static bool IsSameOrInside(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The import folder at the top of the library (MatPhoto's <c>Storage.ImportPath</c>, the NAS backup of the iPhone writes <c>Imports/Backup &lt;device&gt;/…</c>):
    /// what waits there to be sorted is no part of the library – never scanned, never an album, never a place albums or photos go to.
    /// </summary>
    public const string ImportsFolder = "Imports";

    /// <summary>Whether a path of the library is the import folder or lies in it (without case: SMB and Windows ignore it).</summary>
    public static bool IsImportsPath(string libraryPath) =>
        libraryPath.Equals(ImportsFolder, StringComparison.OrdinalIgnoreCase) || libraryPath.StartsWith(ImportsFolder + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a folder or file on this computer is <paramref name="folder"/> or lies inside it – by whole names (<c>D:\Fotos Handy</c> is not in <c>D:\Fotos</c>),
    /// without case.
    /// </summary>
    public static bool IsSameOrInsideLocal(string path, string folder)
    {
        var inner = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var outer = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return inner.Equals(outer, StringComparison.OrdinalIgnoreCase)
            || inner.StartsWith(outer.EndsWith(Path.DirectorySeparatorChar) ? outer : outer + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A year folder: a folder at the top of the library whose name is a year (<c>2024</c>), where the albums of that year lie – in every library. No album gets
    /// such a name at the top, and a year folder is no album to rename or move (the albums in it are).
    /// </summary>
    public static bool IsYearFolder(string libraryPath) => libraryPath.Length == 4 && libraryPath.All(char.IsAsciiDigit);
}

using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Files;

/// <summary>A file type ThixPhoto shows: photo or video, whether it is a camera RAW, whether SkiaSharp decodes it itself (else ImageMagick does).</summary>
public sealed record MediaFormat(MediaKind Kind, bool IsRaw = false, bool SkiaDecodes = false);

/// <summary>
/// Which files are photos and videos (by the extension) and which folders the scan never enters (the folders a NAS keeps for itself, the trash and the
/// data of ThixPhoto and MatPhoto). The same lists as MatPhoto, so both see the same library.
/// </summary>
public static class MediaFormats
{
    private static readonly Dictionary<string, MediaFormat> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = new(MediaKind.Photo, SkiaDecodes: true),
        [".jpeg"] = new(MediaKind.Photo, SkiaDecodes: true),
        [".jpe"] = new(MediaKind.Photo, SkiaDecodes: true),
        [".png"] = new(MediaKind.Photo, SkiaDecodes: true),
        [".gif"] = new(MediaKind.Photo, SkiaDecodes: true),
        [".webp"] = new(MediaKind.Photo, SkiaDecodes: true),
        [".bmp"] = new(MediaKind.Photo, SkiaDecodes: true),
        [".avif"] = new(MediaKind.Photo),
        [".heic"] = new(MediaKind.Photo),
        [".heif"] = new(MediaKind.Photo),
        [".tif"] = new(MediaKind.Photo),
        [".tiff"] = new(MediaKind.Photo),
        [".jxl"] = new(MediaKind.Photo),
        [".dng"] = new(MediaKind.Photo, IsRaw: true),
        [".cr2"] = new(MediaKind.Photo, IsRaw: true),
        [".cr3"] = new(MediaKind.Photo, IsRaw: true),
        [".nef"] = new(MediaKind.Photo, IsRaw: true),
        [".arw"] = new(MediaKind.Photo, IsRaw: true),
        [".orf"] = new(MediaKind.Photo, IsRaw: true),
        [".rw2"] = new(MediaKind.Photo, IsRaw: true),
        [".raf"] = new(MediaKind.Photo, IsRaw: true),
        [".pef"] = new(MediaKind.Photo, IsRaw: true),
        [".srw"] = new(MediaKind.Photo, IsRaw: true),
        [".crw"] = new(MediaKind.Photo, IsRaw: true),
        [".nrw"] = new(MediaKind.Photo, IsRaw: true),
        [".mrw"] = new(MediaKind.Photo, IsRaw: true),
        [".sr2"] = new(MediaKind.Photo, IsRaw: true),
        [".srf"] = new(MediaKind.Photo, IsRaw: true),
        [".rwl"] = new(MediaKind.Photo, IsRaw: true),
        [".raw"] = new(MediaKind.Photo, IsRaw: true),
        [".kdc"] = new(MediaKind.Photo, IsRaw: true),
        [".dcr"] = new(MediaKind.Photo, IsRaw: true),
        [".erf"] = new(MediaKind.Photo, IsRaw: true),
        [".3fr"] = new(MediaKind.Photo, IsRaw: true),
        [".iiq"] = new(MediaKind.Photo, IsRaw: true),
        [".mef"] = new(MediaKind.Photo, IsRaw: true),
        [".mos"] = new(MediaKind.Photo, IsRaw: true),
        [".x3f"] = new(MediaKind.Photo, IsRaw: true),
        [".mp4"] = new(MediaKind.Video),
        [".m4v"] = new(MediaKind.Video),
        [".mov"] = new(MediaKind.Video),
        [".webm"] = new(MediaKind.Video),
        [".mkv"] = new(MediaKind.Video),
        [".avi"] = new(MediaKind.Video),
        [".mts"] = new(MediaKind.Video),
        [".m2ts"] = new(MediaKind.Video),
        [".3gp"] = new(MediaKind.Video),
        [".wmv"] = new(MediaKind.Video),
    };

    /// <summary>Folders the scan never enters: the NAS's own (Synology, QNAP), the recycle bins, the systems', ThixPhoto's and MatPhoto's data.</summary>
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "@eaDir", "#recycle", "#snapshot", "@Recycle", "@Recently-Snapshot", ".@__thumb", "@__thumb", ".Trash", ".Trashes", ".Spotlight-V100", ".fseventsd",
        "$RECYCLE.BIN", "System Volume Information", ".thumbnails", ".picasaoriginals", ".AppleDouble", "lost+found", LibraryLayout.DataFolder,
        ".matphoto-trash", ".matphoto-cache",
    };

    /// <summary>
    /// What a system or a NAS leaves in a folder by itself – Finder's <c>.DS_Store</c> and <c>._</c> files, Windows' <c>Thumbs.db</c> and <c>desktop.ini</c>,
    /// the thumbnails of Synology (<c>@eaDir</c>), QNAP and netatalk: nothing a person put there.
    /// </summary>
    private static readonly HashSet<string> SystemLeftovers = new(StringComparer.OrdinalIgnoreCase)
    {
        ".DS_Store", "Thumbs.db", "ehthumbs.db", "desktop.ini", "@eaDir", ".@__thumb", "@__thumb", ".AppleDouble",
    };

    public static MediaFormat? Of(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        return extension.Length > 0 && Known.TryGetValue(extension, out var format) ? format : null;
    }

    public static bool IsMedia(string fileName) => Of(fileName) is not null && !IsHiddenFile(fileName);

    /// <summary>Files a system writes next to the photos (<c>._IMG_0001.JPG</c> of a Mac, <c>.DS_Store</c>) are not photos.</summary>
    public static bool IsHiddenFile(string fileName) => fileName.StartsWith('.');

    /// <summary>Whether a file or folder is one a system or a NAS leaves by itself (<see cref="SystemLeftovers"/>): a folder with nothing else in it is empty.</summary>
    public static bool IsSystemLeftover(string name) => SystemLeftovers.Contains(name) || name.StartsWith("._", StringComparison.Ordinal);

    /// <summary>Whether the scan enters a folder.</summary>
    public static bool IsScanned(string folderName) => !SkippedFolders.Contains(folderName) && !folderName.StartsWith('.');

    /// <summary>The extensions for a file picker (<c>*.jpg</c> …).</summary>
    public static IReadOnlyList<string> Patterns => [.. Known.Keys.Select(extension => "*" + extension)];
}

using MatPhoto.Core.Imaging;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Files;

/// <summary>
/// The rule of a Live Photo (MatPhoto's): a photo and a video of at most five seconds with the same name in the same folder (<c>IMG_0001.HEIC</c> +
/// <c>IMG_0001.MOV</c>); a video whose length nobody knows counts too. The two go everywhere together, under one name.
/// </summary>
internal static class LivePhotos
{
    /// <summary>The longest video of a Live Photo.</summary>
    public const int MaxVideoMs = 5000;

    /// <summary>
    /// The pair in files of one name (null: none). Of several photos of that name (HEIC and JPEG, a RAW) it is the first that is no RAW: the video goes with one of
    /// them only.
    /// </summary>
    public static (T Still, T Video)? PairOf<T>(IEnumerable<T> namesakes, Func<T, string> nameOf, Func<T, int?> durationMs)
        where T : class
    {
        var files = namesakes.Select(file => (File: file, Name: nameOf(file), Format: MediaFormats.Of(nameOf(file)))).Where(file => file.Format is not null)
            .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var still = files.Where(file => file.Format!.Kind == MediaKind.Photo).OrderBy(file => file.Format!.IsRaw).Select(file => file.File).FirstOrDefault();
        var video = still is null ? null
            : files.Where(file => file.Format!.Kind == MediaKind.Video).Select(file => file.File).FirstOrDefault(file => durationMs(file) is null or <= MaxVideoMs);
        return still is null || video is null ? null : (still, video);
    }

    /// <summary>The pair a file on this computer is part of (null: none), asked of the folder it lies in: the index may not know the video yet.</summary>
    public static (string Still, string Video)? PairOf(string localPath)
    {
        if (PairOf(NamesakesOf(localPath), Path.GetFileName, DurationOf) is not { } pair)
        {
            return null;
        }

        return pair.Still.Equals(localPath, StringComparison.OrdinalIgnoreCase) || pair.Video.Equals(localPath, StringComparison.OrdinalIgnoreCase) ? pair : null;
    }

    /// <summary>Whether a photo and a video of this name in its folder are a Live Photo – also for a file that is neither (the RAW beside them).</summary>
    public static bool HasPair(string localPath) => PairOf(NamesakesOf(localPath), Path.GetFileName, DurationOf) is not null;

    /// <summary>The photos and videos of the same name in a folder, whatever their ending – the file itself too.</summary>
    public static List<string> NamesakesOf(string localPath)
    {
        var (folder, stem) = (Path.GetDirectoryName(localPath)!, Path.GetFileNameWithoutExtension(localPath));
        return !Directory.Exists(folder) ? [] : [.. Directory.EnumerateFiles(folder, stem + ".*")
            .Where(file => Path.GetFileNameWithoutExtension(file).Equals(stem, StringComparison.OrdinalIgnoreCase) && MediaFormats.IsMedia(Path.GetFileName(file)))];
    }

    /// <summary>The length a video names in its header, or null.</summary>
    private static int? DurationOf(string localPath)
    {
        try
        {
            using var stream = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return MetadataReader.Read(stream, MediaFormats.Of(localPath)!).DurationMs;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

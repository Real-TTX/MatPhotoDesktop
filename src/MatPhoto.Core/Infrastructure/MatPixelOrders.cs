using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Infrastructure;

/// <summary>
/// A photo of a library an order remembers: its row, and what finds it again when the index was made anew or the photo moved – its id at the server, else its size
/// and time.
/// </summary>
internal sealed record PhotoKey(long Id, string Path, long Size, long Modified, string? RemoteId)
{
    public static PhotoKey Of(PhotoRecord photo) => new(photo.Id, photo.Path, photo.Size, photo.Modified.ToUnixTimeMilliseconds(), photo.RemoteId);

    /// <summary>The very file: nobody wrote it since.</summary>
    public bool Fits(PhotoRecord photo) => photo.Size == Size && photo.Modified.ToUnixTimeMilliseconds() == Modified;
}

/// <summary>
/// What MatPhoto remembers about a photo opened in MatPixel (<c>matphoto.json</c> beside the order): the photo and its album, what a copy takes over from it
/// (<see cref="Facts"/>: its EXIF, <see cref="Marks"/>: its title, caption, keywords, creator and copyright – so a result finds its place when the original is gone too),
/// the result that was taken last and the copy made of it.
/// </summary>
internal sealed record MatPixelOrder
{
    public Guid Library { get; init; }

    public PhotoKey Photo { get; init; } = new(0, "", 0, 0, null);

    public string AlbumPath { get; init; } = "";

    /// <summary>The name of the copy without its ending.</summary>
    public string Title { get; init; } = "";

    public PhotoMarks Marks { get; init; } = PhotoMarks.Empty;

    public byte[]? Facts { get; init; }

    /// <summary>The original has no date: its copy says none either and keeps its file's time beside it.</summary>
    public bool IsUndated { get; init; }

    /// <summary>The result the copy was made of (<see cref="MatPixelResult.Key"/>).</summary>
    public string? Taken { get; init; }

    public PhotoKey? Copy { get; init; }
}

/// <summary>A picture MatPixel saved; <see cref="Key"/> changes with every save.</summary>
internal sealed record MatPixelResult(string File, string Key);

/// <summary>
/// The orders for MatPixel on this computer (MatPixel's docs/EDIT.md, "On one computer: an order file"): a folder of its own per photo below
/// <see cref="AppPaths.MatPixelDirectory"/> with the photo, <c>order.mpedit</c>, what MatPixel answers (<c>result.jpg</c>/<c>.png</c>, then <c>result.json</c>) and
/// MatPhoto's own <c>matphoto.json</c>. Only files; what they mean for a library is <see cref="Business.MatPixelService"/>'s.
/// </summary>
internal static class MatPixelOrders
{
    public const string OrderFile = "order.mpedit";
    public const string ResultFile = "result.json";
    private const string StateFile = "matphoto.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The folder of every order.</summary>
    public static IReadOnlyList<string> Folders() => Directory.Exists(AppPaths.MatPixelDirectory) ? Directory.GetDirectories(AppPaths.MatPixelDirectory) : [];

    public static string NewFolder()
    {
        var folder = Path.Combine(AppPaths.MatPixelDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>
    /// The order itself, last of all: with it the order is there. Answers its path. <paramref name="photo"/>: the name of the photo in the folder;
    /// <paramref name="place"/>: the album as a person reads it.
    /// </summary>
    public static string WriteOrder(string folder, string photo, string fileName, string title, string place)
    {
        var path = Path.Combine(folder, OrderFile);
        FileSwap.WriteAllText(path, new JsonObject
        {
            ["version"] = 1,
            ["app"] = "MatPhoto",
            ["photo"] = photo,
            ["fileName"] = fileName,
            ["title"] = title,
            ["place"] = place,
            ["saves"] = new JsonArray("jpg", "png"),
        }.ToJsonString(Json));
        return path;
    }

    public static void Write(string folder, MatPixelOrder order) => FileSwap.WriteAllText(Path.Combine(folder, StateFile), JsonSerializer.Serialize(order, Json));

    /// <summary>MatPhoto wrote what it remembers: the order got further than its folder.</summary>
    public static bool IsComplete(string folder) => File.Exists(Path.Combine(folder, StateFile));

    /// <summary>What MatPhoto knows about the order; null when that is not there or cannot be understood.</summary>
    public static MatPixelOrder? Read(string folder)
    {
        try
        {
            return JsonSerializer.Deserialize<MatPixelOrder>(FileSwap.ReadAllTextPatiently(Path.Combine(folder, StateFile)), Json);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>What MatPixel saved last; null: nothing yet, or it is being written now. Its picture is a file of the folder, never a path.</summary>
    public static MatPixelResult? ReadResult(string folder)
    {
        var path = Path.Combine(folder, ResultFile);
        try
        {
            var written = new FileInfo(path);
            if (!written.Exists)
            {
                return null;
            }

            using var document = JsonDocument.Parse(FileSwap.ReadAllText(path));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("file", out var file) || file.ValueKind != JsonValueKind.String
                || file.GetString() is not { Length: > 0 } name || name is "." or ".." || name.IndexOfAny(['/', '\\', ':']) >= 0)
            {
                return null;
            }

            var picture = Path.Combine(folder, name);
            var at = root.TryGetProperty("at", out var moment) ? moment.ToString() : "";
            return File.Exists(picture) ? new MatPixelResult(picture, $"{at}|{written.LastWriteTimeUtc.Ticks}") : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Removes an order; one MatPixel still holds stays for the next time.</summary>
    public static bool Remove(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Info($"An order for MatPixel stays for now ({exception.GetType().Name})");
            return false;
        }
    }
}

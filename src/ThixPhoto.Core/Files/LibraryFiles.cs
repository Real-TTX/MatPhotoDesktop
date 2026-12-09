using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Files;

/// <summary>The description of a library in its own folder (<c>.thixphoto/library.json</c>): another computer that opens the folder knows it is the same library.</summary>
public sealed record LibraryManifest
{
    public Guid Id { get; init; }

    public string Name { get; init; } = "";

    public int FormatVersion { get; init; } = LibraryLayout.FormatVersion;

    public DateTimeOffset CreateDate { get; init; }

    /// <summary>The program that made it (<c>ThixPhoto 0.1.12-20261202</c>).</summary>
    public string CreatedBy { get; init; } = "";

    /// <summary>
    /// "Abgelehnte nach … Tagen in den Papierkorb": 0 (off, also when missing – a manifest of before), 7, 30 or 90 days after <c>thixphoto:RejectedAt</c>. The
    /// computer that has the library open trashes them, so every computer does the same.
    /// </summary>
    public int RejectedTrashDays { get; init; }
}

/// <summary>Reads and writes the JSON files of a library (manifest, collections): indented and readable, written atomically.</summary>
public static class LibraryFiles
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static LibraryManifest? ReadManifest(string root) => ReadJson<LibraryManifest>(LibraryLayout.ManifestFile(root));

    public static void WriteManifest(string root, LibraryManifest manifest)
    {
        Directory.CreateDirectory(LibraryLayout.DataDirectory(root));
        WriteJson(LibraryLayout.ManifestFile(root), manifest);
        HideDataFolder(root);
    }

    /// <summary>Every collection of the library (a broken file is left out).</summary>
    public static IReadOnlyList<PhotoCollection> ReadCollections(string root)
    {
        var directory = LibraryLayout.CollectionsDirectory(root);
        if (!Directory.Exists(directory))
        {
            return [];
        }

        return [.. Directory.EnumerateFiles(directory, "*.json")
            .Select(ReadJson<PhotoCollection>)
            .OfType<PhotoCollection>()
            .OrderBy(collection => collection.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public static void WriteCollection(string root, PhotoCollection collection)
    {
        Directory.CreateDirectory(LibraryLayout.CollectionsDirectory(root));
        WriteJson(CollectionFile(root, collection.Id), collection);
    }

    public static void DeleteCollection(string root, Guid id)
    {
        var path = CollectionFile(root, id);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public static string CollectionFile(string root, Guid id) => Path.Combine(LibraryLayout.CollectionsDirectory(root), id.ToString("N") + ".json");

    public static T? ReadJson<T>(string path)
        where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void WriteJson<T>(string path, T value)
    {
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, Options) + "\n", new UTF8Encoding(false));
        File.Move(temporary, path, overwrite: true);
    }

    public static string ToJson<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? FromJson<T>(string json)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The data folder is hidden on Windows too (a dot hides it on macOS and on the NAS).</summary>
    private static void HideDataFolder(string root)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var info = new DirectoryInfo(LibraryLayout.DataDirectory(root));
            info.Attributes |= FileAttributes.Hidden;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // only cosmetic
        }
    }
}

using System.Collections.Concurrent;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Imaging;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Business;

/// <summary>
/// The image model on this computer (MatPhoto's docs/INBOX-RULES.md, step 4): switched on in the library form (tab Import) – its files are downloaded then –,
/// off by default, stopped by <c>DisableAi</c>. It looks at the files of an import whose rules ask for it, and for "ähnlich wie abgelehnte Fotos" at the
/// rejected photos of a folder library (kept per file and its time while ThixPhoto runs). A MatPhoto library has no examples here (MatPhoto keeps them).
/// </summary>
public static class ImageModelService
{
    /// <summary>The most rejected photos a decision compares with (the newest).</summary>
    public const int MaxExamples = 200;

    /// <summary>The long edge of the picture the model is given (it takes the middle 224 × 224 of its shortest side).</summary>
    private const int Edge = 336;

    private static readonly Lock Gate = new();
    private static readonly ConcurrentDictionary<string, float[]> Seen = new(StringComparer.Ordinal);
    private static ImageModel? _model;

    /// <summary>A model of the tests (no download); null: the real one.</summary>
    internal static Func<byte[], float[]>? EmbedForTests { get; set; }

    internal static Func<string, float[]>? WordsForTests { get; set; }

    public static bool IsEnabled => SettingsService.Get().ImageModelEnabled && !AccessPolicy.IsAiDisabled;

    /// <summary>The files are on this computer.</summary>
    public static bool ModelsThere => EmbedForTests is not null || ImageModels.AreThere;

    /// <summary>Switches it on (downloading the files first, when they are missing) or off.</summary>
    public static async Task SetEnabledAsync(bool enabled, IProgress<WorkProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (enabled)
        {
            AccessPolicy.EnsureAiAllowed();
            if (!ModelsThere)
            {
                await ImageModels.DownloadAsync(progress, cancellationToken);
            }
        }

        SettingsService.Update(settings => settings with { ImageModelEnabled = enabled });
    }

    /// <summary>The embedding of a file (a photo), or null when the model is off, missing or the file cannot be read.</summary>
    public static float[]? EmbedFile(string path)
    {
        if (!IsEnabled || !ModelsThere)
        {
            return null;
        }

        try
        {
            var file = new FileInfo(path);
            var key = $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
            if (Seen.TryGetValue(key, out var known))
            {
                return known;
            }

            var picture = ThumbnailService.Render(path, DevelopSettings.Default, Edge);
            var embedding = EmbedForTests is { } fake ? fake(picture) : Model()?.Embed(picture);
            if (embedding is not null)
            {
                Seen[key] = embedding;
            }

            return embedding;
        }
        catch (Exception ex) when (ex is ImageDecodeException or IOException or UnauthorizedAccessException or ArgumentException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        {
            Log.Info($"The image model could not look at {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    /// <summary>What the rules compare the files of an import with: the rejected photos of a folder library (none of a MatPhoto library) and the words.</summary>
    internal static InboxContext? ContextFor(LibrarySession session)
    {
        if (!IsEnabled || !ModelsThere)
        {
            return null;
        }

        var examples = new List<float[]>();
        if (session.Source.Root is { } root)
        {
            var rejected = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Rejected }).Items.Where(photo => photo.Kind == MediaKind.Photo).Take(MaxExamples);
            foreach (var photo in rejected)
            {
                if (EmbedFile(LibraryLayout.ToLocal(root, photo.Path)) is { } embedding)
                {
                    examples.Add(embedding);
                }
            }
        }

        Func<string, float[]>? words = WordsForTests ?? (Model() is { } model ? model.EmbedText : null);
        return new InboxContext(examples, [], words);
    }

    private static ImageModel? Model()
    {
        lock (Gate)
        {
            if (_model is null && ImageModels.AreThere)
            {
                var model = new ImageModel(ImageModels.Folder);
                _model = model.IsAvailable ? model : null;
            }

            return _model;
        }
    }
}

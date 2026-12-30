using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MatPhoto.Core.Files;
using MatPhoto.Core.Imaging;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Business;

/// <summary>
/// The local AI of MatPhoto, like IMatch's AutoTagger: a model that sees pictures (in Ollama, LM Studio or any service that speaks the OpenAI API)
/// writes a title, a description and keywords for photos – into their XMP files, readable for people and every other program; and the search by
/// meaning: the texts of the photos become vectors (an embedding model), a search finds photos whose words differ from the ones searched for
/// ("Wasser" finds the photo described as "Badesee"). Nothing leaves the computer while the service runs on it; a cloud service is the person's
/// choice and the settings say so.
/// </summary>
public static partial class AiService
{
    /// <summary>The long edge of the picture the model sees: enough to recognise a scene, small enough for a mid-range graphics card.</summary>
    public const int PictureEdge = 1024;

    /// <summary>
    /// Below this a photo's text is never close enough to the search (cosine of the vectors). Above it the cut is relative: models differ a lot in how alike
    /// unrelated texts look (nomic-embed-text ~0.45, embeddinggemma with its task prefixes ~0.17, OpenAI ~0.15), so a match must stand out from the photos that are not one.
    /// </summary>
    public const double SimilarityFloor = 0.15;

    private const int EmbeddingBatch = 32;
    private const string KeyAccount = "ai-api-key";

    private static readonly Lock QueueGate = new();
    private static readonly List<long> Queue = [];
    private static LibrarySession? _queueSession;
    private static Task? _worker;

    /// <summary>Photos described in the background (after an import) – the result of each round.</summary>
    public static event EventHandler<AiDescribeResult>? DescribedInBackground;

    /// <summary>True while photos are described in the background.</summary>
    public static bool IsDescribingInBackground
    {
        get
        {
            lock (QueueGate)
            {
                return _worker is not null;
            }
        }
    }

    public static AiSettings Settings => SettingsService.Get().Ai;

    /// <summary>True when photos can be described now: the AI is switched on, allowed and has a model that sees pictures.</summary>
    public static bool CanDescribe => !AccessPolicy.IsAiDisabled && Settings is { IsEnabled: true, VisionModel.Length: > 0 };

    /// <summary>True when new photos are described right after their import.</summary>
    public static bool DescribesImports => CanDescribe && Settings.DescribesImports;

    /// <summary>True when the search by meaning is possible: the AI is on, allowed and has an embedding model.</summary>
    public static bool CanSearch => !AccessPolicy.IsAiDisabled && Settings is { IsEnabled: true, EmbeddingModel.Length: > 0 };

    /// <summary>Saves the settings of the AI; <paramref name="apiKey"/> null keeps the saved key, empty removes it.</summary>
    public static AiSettings Save(AiSettings settings, string? apiKey = null)
    {
        AccessPolicy.EnsureConfigurationEditable();
        if (settings.IsEnabled)
        {
            AccessPolicy.EnsureAiAllowed();
        }

        var clean = settings with
        {
            Endpoint = settings.Endpoint.Trim().TrimEnd('/'),
            VisionModel = settings.VisionModel.Trim(),
            EmbeddingModel = settings.EmbeddingModel.Trim(),
        };
        Validate(clean);
        SettingsService.Update(current => current with { Ai = clean });
        if (apiKey is not null)
        {
            SettingsService.UpdateAiKey(apiKey.Length == 0 ? "" : TokenStore.Save(KeyAccount, apiKey.Trim()));
            if (apiKey.Length == 0)
            {
                TokenStore.Delete(KeyAccount);
            }
        }

        return Settings;
    }

    /// <summary>Checks the settings of the AI (also every general change of the settings).</summary>
    public static void Validate(AiSettings settings)
    {
        if (!Enum.IsDefined(settings.Provider) || !Enum.IsDefined(settings.KeywordMode))
        {
            throw new BusinessException(T("Diese Auswahl gibt es nicht.", "This choice doesn’t exist."));
        }

        if (!Uri.TryCreate(settings.Endpoint.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new BusinessException(T("Gib die Adresse des KI-Dienstes an, z. B. http://localhost:11434/v1.", "Enter the address of the AI service, e.g. http://localhost:11434/v1."), nameof(AiSettings.Endpoint));
        }

        if (settings.VisionModel.Length > 200 || settings.EmbeddingModel.Length > 200)
        {
            throw new BusinessException(T("Der Name eines Modells hat höchstens 200 Zeichen.", "The name of a model has at most 200 characters."), nameof(AiSettings.VisionModel));
        }

        if (settings.Language is not ("de" or "en"))
        {
            throw new BusinessException(T("Die KI schreibt Deutsch oder Englisch.", "The AI writes German or English."), nameof(AiSettings.Language));
        }

        if (settings.IsEnabled && settings.VisionModel.Trim().Length == 0 && settings.EmbeddingModel.Trim().Length == 0)
        {
            throw new BusinessException(T("Wähle ein Bildmodell, ein Textmodell oder beide.", "Choose an image model, a text model or both."), nameof(AiSettings.VisionModel));
        }
    }

    /// <summary>Asks the service which models it has (Verbindung prüfen).</summary>
    public static async Task<AiCheck> CheckAsync(AiSettings settings, string? apiKey = null, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureAiAllowed();
        Validate(settings with { IsEnabled = false });
        using var client = AiClient.Create(settings.Endpoint, apiKey ?? await ApiKeyAsync(settings));
        var models = await client.ListModelsAsync(cancellationToken);
        return new AiCheck(models, Offers(models, settings.VisionModel.Trim()), Offers(models, settings.EmbeddingModel.Trim()));
    }

    /// <summary>True when the service has the model (Ollama also without its tag: "gemma3" is "gemma3:latest" or "gemma3:12b").</summary>
    public static bool Offers(IReadOnlyList<string> models, string model) => model.Length > 0 && models.Any(each =>
        each.Equals(model, StringComparison.OrdinalIgnoreCase) || each.StartsWith(model + ":", StringComparison.OrdinalIgnoreCase));

    /// <summary>A model of the service that sees pictures, the well-known families first; empty: none recognised.</summary>
    public static string SuggestVisionModel(IReadOnlyList<string> models) =>
        VisionFamilies.Select(family => models.FirstOrDefault(model => model.Contains(family, StringComparison.OrdinalIgnoreCase) && !IsEmbeddingModel(model)))
            .FirstOrDefault(model => model is not null) ?? "";

    /// <summary>An embedding model of the service; empty: none recognised.</summary>
    public static string SuggestEmbeddingModel(IReadOnlyList<string> models) => models.FirstOrDefault(IsEmbeddingModel) ?? "";

    /// <summary>True when the address is not this computer: the photos would leave it.</summary>
    public static bool LeavesComputer(string endpoint) =>
        Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri) && !uri.IsLoopback;

    private static readonly string[] VisionFamilies =
        ["qwen3-vl", "qwen2.5vl", "qwen2.5-vl", "gemma3", "gemma-3", "llama3.2-vision", "llama4", "mistral-small3", "pixtral", "minicpm-v", "granite3.2-vision", "llava", "moondream", "-vl", "vision"];

    private static bool IsEmbeddingModel(string model) =>
        model.Contains("embed", StringComparison.OrdinalIgnoreCase) || model.Contains("bge-", StringComparison.OrdinalIgnoreCase)
        || model.Contains("minilm", StringComparison.OrdinalIgnoreCase) || model.StartsWith("e5-", StringComparison.OrdinalIgnoreCase);

    // ---- Describe --------------------------------------------------------------------------------------------------

    /// <summary>
    /// Describes photos with the model that sees pictures and writes what it saw into them (title, description, keywords as the settings say). One photo after
    /// the other; a photo that fails is counted and the others go on. Videos are skipped.
    /// </summary>
    public static async Task<AiDescribeResult> DescribeAsync(IReadOnlyCollection<long> ids, IProgress<WorkProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureAiAllowed();
        var settings = Settings;
        if (!settings.IsEnabled || settings.VisionModel.Length == 0)
        {
            throw new BusinessException(T("Schalte die KI ein und wähle ein Bildmodell (Einstellungen › KI).", "Turn on the AI and choose an image model (Settings › AI)."));
        }

        var session = LibraryService.RequireSession();
        LibraryService.BindTo(session);
        session.EnsureWritable();
        var photos = session.Store.FindMany(ids).OrderBy(photo => photo.TakenDate).ToList();
        using var client = AiClient.Create(settings.Endpoint, await ApiKeyAsync(settings));
        var described = 0;
        var skipped = 0;
        var errors = new List<string>();
        for (var index = 0; index < photos.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var photo = photos[index];
            progress?.Report(new WorkProgress(index, photos.Count, photo.FileName));
            if (photo.Kind != MediaKind.Photo)
            {
                skipped++;
                continue;
            }

            if (!ReferenceEquals(LibraryService.Session, session))
            {
                // another library was opened meanwhile: its photos have other ids
                break;
            }

            try
            {
                var picture = await PictureAsync(photo, cancellationToken);
                var answer = await client.AskAboutPictureAsync(settings.VisionModel, Prompt(photo, settings), picture, cancellationToken);
                var description = Parse(answer);
                await CatalogService.ChangeMarksAsync([photo.Id], marks => Apply(marks, description, settings), cancellationToken);
                described++;
            }
            catch (LibraryClosedException)
            {
                // another library was opened while the model answered: the answer belongs to a photo of the library before (bound: never written elsewhere)
                break;
            }
            catch (BusinessException ex) when (errors.Count == 0 && described == 0 && ex.Message.StartsWith(T("Der KI-Dienst", "The AI service"), StringComparison.Ordinal))
            {
                // the service itself does not answer: the next photos would only fail the same way
                throw;
            }
            catch (Exception ex) when (ex is BusinessException or ImageDecodeException or IOException or UnauthorizedAccessException or Platform.StorageException or JsonException)
            {
                errors.Add($"{photo.FileName}: {ex.Message}");
            }
        }

        progress?.Report(new WorkProgress(photos.Count, photos.Count, ""));
        if (CanSearch && described > 0)
        {
            await IndexAsync(cancellationToken);
        }

        return new AiDescribeResult(described, skipped, errors.Count, errors);
    }

    /// <summary>
    /// Describes photos in the background, one round after the other (after an import: the import does not wait). Photos of a library that is no longer open are
    /// dropped; errors go into the log and <see cref="DescribedInBackground"/>.
    /// </summary>
    public static void DescribeInBackground(IReadOnlyCollection<long> ids)
    {
        var session = LibraryService.Session;
        if (session is null || ids.Count == 0)
        {
            return;
        }

        lock (QueueGate)
        {
            if (!ReferenceEquals(_queueSession, session))
            {
                Queue.Clear();
                _queueSession = session;
            }

            Queue.AddRange(ids.Where(id => !Queue.Contains(id)));
            _worker ??= Task.Run(DescribeQueueAsync);
        }
    }

    /// <summary>Forgets the background queue and the last search (tests).</summary>
    internal static void ResetForTests()
    {
        lock (QueueGate)
        {
            Queue.Clear();
            _queueSession = null;
        }

        _lastSearch = null;
    }

    /// <summary>Waits until the background has described every photo given to it (tests).</summary>
    internal static async Task WaitForBackgroundAsync()
    {
        while (true)
        {
            Task? worker;
            lock (QueueGate)
            {
                worker = _worker;
            }

            if (worker is null)
            {
                return;
            }

            await worker;
        }
    }

    private static async Task DescribeQueueAsync()
    {
        // started from an import, the worker takes the queue of every library after it: each round is bound to the library its ids are of
        while (true)
        {
            LibraryService.Unbind();
            long[] ids;
            LibrarySession session;
            lock (QueueGate)
            {
                if (Queue.Count == 0 || _queueSession is null || !ReferenceEquals(_queueSession, LibraryService.Session))
                {
                    Queue.Clear();
                    _worker = null;
                    return;
                }

                ids = [.. Queue];
                Queue.Clear();
                session = _queueSession;
            }

            try
            {
                LibraryService.BindTo(session);
                var result = await DescribeAsync(ids);
                Log.Info($"KI: {result.Described} Fotos im Hintergrund beschrieben, {result.Failed} nicht.");
                DescribedInBackground?.Invoke(null, result);
            }
            catch (Exception ex) when (ex is BusinessException or OperationCanceledException or IOException or LibraryClosedException)
            {
                Log.Warning($"KI: Beschreiben im Hintergrund ging nicht: {ex.Message}");
                DescribedInBackground?.Invoke(null, new AiDescribeResult(0, 0, ids.Length, [ex.Message]));
            }
            catch (Exception ex)
            {
                // the worker goes on (and ends through the check above): a fault here would leave _worker set, and nothing would be described in the background
                // any more until MatPhoto starts again
                Log.Error("KI: Beschreiben im Hintergrund", ex);
                DescribedInBackground?.Invoke(null, new AiDescribeResult(0, 0, ids.Length, [ex.Message]));
            }
        }
    }

    // ---- The assistant of the develop view ---------------------------------------------------------------------------

    /// <summary>The switch among <see cref="Controls"/>: black and white, true or false for the model (1 or 0 here).</summary>
    private const string GrayscaleControl = nameof(DevelopSettings.Grayscale);

    /// <summary>The sliders the assistant may move (and the black-and-white switch): the name the model sees, the German one, the range.</summary>
    internal static readonly (string Name, string Label, double Min, double Max, Func<DevelopSettings, double> Get, Func<DevelopSettings, double, DevelopSettings> Set)[] Controls =
    [
        ("Exposure", "Belichtung", -5, 5, s => s.Exposure, (s, v) => s with { Exposure = v }),
        ("Contrast", "Kontrast", -100, 100, s => s.Contrast, (s, v) => s with { Contrast = v }),
        ("Highlights", "Lichter", -100, 100, s => s.Highlights, (s, v) => s with { Highlights = v }),
        ("Shadows", "Tiefen", -100, 100, s => s.Shadows, (s, v) => s with { Shadows = v }),
        ("Whites", "Weiß", -100, 100, s => s.Whites, (s, v) => s with { Whites = v }),
        ("Blacks", "Schwarz", -100, 100, s => s.Blacks, (s, v) => s with { Blacks = v }),
        ("Temperature", "Temperatur", -100, 100, s => s.Temperature, (s, v) => s with { Temperature = v }),
        ("Tint", "Tönung", -100, 100, s => s.Tint, (s, v) => s with { Tint = v }),
        ("Vibrance", "Dynamik", -100, 100, s => s.Vibrance, (s, v) => s with { Vibrance = v }),
        ("Saturation", "Sättigung", -100, 100, s => s.Saturation, (s, v) => s with { Saturation = v }),
        (GrayscaleControl, "Schwarzweiß", 0, 1, s => s.Grayscale ? 1 : 0, (s, v) => s with { Grayscale = v >= 0.5 }),
        ("Enhance", "Verstärken", 0, 100, s => s.Enhance, (s, v) => s with { Enhance = v }),
        ("Texture", "Struktur", -100, 100, s => s.Texture, (s, v) => s with { Texture = v }),
        ("Clarity", "Klarheit", -100, 100, s => s.Clarity, (s, v) => s with { Clarity = v }),
        ("Dehaze", "Dunst entfernen", -100, 100, s => s.Dehaze, (s, v) => s with { Dehaze = v }),
        ("Sky", "Himmel", 0, 100, s => s.Sky, (s, v) => s with { Sky = v }),
        ("GoldenHour", "Goldene Stunde", 0, 100, s => s.GoldenHour, (s, v) => s with { GoldenHour = v }),
        ("Foliage", "Laub und Grün", 0, 100, s => s.Foliage, (s, v) => s with { Foliage = v }),
        ("Glow", "Leuchten", 0, 100, s => s.Glow, (s, v) => s with { Glow = v }),
        ("ShadowHue", "Farbton der Tiefen", 0, 360, s => s.ShadowHue, (s, v) => s with { ShadowHue = v }),
        ("ShadowSaturation", "Farbe der Tiefen", 0, 100, s => s.ShadowSaturation, (s, v) => s with { ShadowSaturation = v }),
        ("HighlightHue", "Farbton der Lichter", 0, 360, s => s.HighlightHue, (s, v) => s with { HighlightHue = v }),
        ("HighlightSaturation", "Farbe der Lichter", 0, 100, s => s.HighlightSaturation, (s, v) => s with { HighlightSaturation = v }),
        ("Vignette", "Vignette", -100, 100, s => s.Vignette, (s, v) => s with { Vignette = v }),
        ("Grain", "Filmkorn", 0, 100, s => s.Grain, (s, v) => s with { Grain = v }),
        ("Sharpness", "Schärfen", 0, 150, s => s.Sharpness, (s, v) => s with { Sharpness = v }),
        ("NoiseReduction", "Rauschen entfernen", 0, 100, s => s.NoiseReduction, (s, v) => s with { NoiseReduction = v }),
    ];

    /// <summary>
    /// The assistant of the develop view (like Luminar's): the person says in words what should change ("wärmer und etwas dramatischer"), the model that sees
    /// pictures looks at the photo as it is developed now and answers with new values for the sliders. Nothing is saved here. The answer can take a minute and
    /// the person may go on editing meanwhile: <see cref="ApplyAdjustment"/> puts only what the model changed on the settings of then. Crop and turn are never
    /// touched.
    /// </summary>
    public static async Task<AiAdjustment> AdjustAsync(PhotoRecord photo, DevelopSettings current, string wish, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureAiAllowed();
        var settings = Settings;
        if (!settings.IsEnabled || settings.VisionModel.Length == 0)
        {
            throw new BusinessException(T("Schalte die KI ein und wähle ein Bildmodell (Einstellungen › KI).", "Turn on the AI and choose an image model (Settings › AI)."));
        }

        wish = wish.Trim();
        if (wish.Length == 0)
        {
            throw new BusinessException(T("Schreib, was sich ändern soll – zum Beispiel „wärmer und etwas dramatischer“.", "Write what should change – for example “warmer and a bit more dramatic”."), "Wish");
        }

        if (wish.Length > 500)
        {
            throw new BusinessException(T("Der Wunsch ist zu lang (höchstens 500 Zeichen).", "The wish is too long (at most 500 characters)."), "Wish");
        }

        current = DevelopService.Validate(current);
        var result = await DevelopService.RenderAsync(photo, current, cancellationToken);
        var picture = await Task.Run(() =>
        {
            using var fitted = ImageDecoder.Fit(result.Image, 768);
            return ImageEncoder.Jpeg(fitted, 80);
        }, cancellationToken);
        using var client = AiClient.Create(settings.Endpoint, await ApiKeyAsync(settings));
        var answer = await client.AskAboutPictureAsync(settings.VisionModel, AdjustPrompt(current, wish, settings.Language), picture, cancellationToken);
        return ParseAdjustment(answer, current);
    }

    internal static string AdjustPrompt(DevelopSettings current, string wish, string language)
    {
        var sliders = string.Join("\n", Controls.Select(control => control.Name == GrayscaleControl
            ? $"- {control.Name} ({control.Label}): true or false, now {(current.Grayscale ? "true" : "false")}"
            : $"- {control.Name} ({control.Label}): {Number(control.Min)} … {Number(control.Max)}, now {Number(control.Get(current))}"));
        var noteLanguage = language == "en" ? "English" : "German";
        return "You edit this photo in a photo editor. The person wants: \"" + wish + "\".\n" +
               "The sliders (name, range, value now):\n" + sliders + "\n" +
               "Hue sliders are degrees: 0 red, 30 orange, 45 gold, 120 green, 190 teal, 220 blue, 300 magenta. Exposure is in stops; small steps look natural " +
               "(exposure 0.3 to 1 up or down, the others 10 to 40).\n" +
               "Grayscale true makes the photo black and white. While it is true, Temperature, Tint, Vibrance, Saturation and Foliage give no colour: tint a " +
               "black-and-white photo with ShadowHue, ShadowSaturation, HighlightHue and HighlightSaturation, and set Grayscale to false to bring the colour back.\n" +
               "Answer only with JSON in exactly this form: {\"changes\": {\"SliderName\": newValue}, \"note\": \"…\"}. " +
               "Give only the sliders that should change, with their new absolute value (a plain number; Grayscale true or false). " +
               "The note is one short sentence in " + noteLanguage + " about what you changed and why.";
    }

    /// <summary>
    /// Reads the answer of the assistant: the sliders it names (any case, inside a code block or with words around it, JSON that is a little off as
    /// <see cref="ReadJson"/> takes it, a number as text also with a decimal comma), within their ranges; Grayscale as true or false.
    /// </summary>
    internal static AiAdjustment ParseAdjustment(string answer, DevelopSettings current)
    {
        using var document = ReadJson(answer, T("Die KI hat keine Werte geschickt – versuch es mit anderen Worten.", "The AI sent no values – try other words."),
            T("Die KI hat keine lesbaren Werte geschickt – versuch es noch einmal.", "The AI sent no readable values – try again."));
        var root = document.RootElement;
        var changes = root.TryGetProperty("changes", out var named) && named.ValueKind == JsonValueKind.Object ? named : root;
        var settings = current;
        foreach (var property in changes.EnumerateObject())
        {
            var control = Controls.FirstOrDefault(each => each.Name.Equals(property.Name, StringComparison.OrdinalIgnoreCase)
                || each.Label.Equals(property.Name, StringComparison.OrdinalIgnoreCase));
            if (control.Name is null || ValueOf(property.Value, control.Name == GrayscaleControl) is not { } number || !double.IsFinite(number))
            {
                continue;
            }

            var clamped = Math.Clamp(number, control.Min, control.Max);
            if (Math.Abs(clamped - control.Get(settings)) < 0.005)
            {
                continue;
            }

            settings = control.Set(settings, clamped);
        }

        settings = DevelopService.Validate(settings);
        var described = new List<string>();
        var values = new Dictionary<string, double>();
        foreach (var control in Controls)
        {
            var before = control.Get(current);
            var after = control.Get(settings);
            if (Math.Abs(after - before) >= 0.005)
            {
                values[control.Name] = after;
                described.Add(control.Name == GrayscaleControl
                    ? $"{Shown(control.Name, control.Label)} {(after >= 0.5 ? T("an", "on") : T("aus", "off"))}"
                    : $"{Shown(control.Name, control.Label)} {Show(control.Name, control.Min, control.Max, before)} → {Show(control.Name, control.Min, control.Max, after)}");
            }
        }

        var note = root.TryGetProperty("note", out var text) && text.ValueKind == JsonValueKind.String ? Clean(text.GetString()) : "";
        return described.Count == 0
            ? throw new BusinessException(note.Length > 0 ? F("Die KI hat nichts geändert: {0}", "The AI changed nothing: {0}", note) : T("Die KI hat nichts geändert – versuch es mit anderen Worten.", "The AI changed nothing – try other words."))
            : new AiAdjustment(settings, described, Cut(note, 300), values);
    }

    /// <summary>
    /// The assistant's answer on the settings the photo has now – the person may have gone on editing while the model thought: only what the model changed
    /// (<see cref="AiAdjustment.Values"/>) takes its value; every other slider, the crop and the turn stay as they are now.
    /// </summary>
    public static DevelopSettings ApplyAdjustment(DevelopSettings current, AiAdjustment adjustment)
    {
        var settings = current;
        foreach (var control in Controls)
        {
            if (adjustment.Values.TryGetValue(control.Name, out var value))
            {
                settings = control.Set(settings, value);
            }
        }

        return DevelopService.Validate(settings);
    }

    /// <summary>A value of the model's answer: a number, a number as text ("+20", "0,5"); for a switch also true or false.</summary>
    private static double? ValueOf(JsonElement value, bool isSwitch) => value.ValueKind switch
    {
        JsonValueKind.True when isSwitch => 1,
        JsonValueKind.False when isSwitch => 0,
        JsonValueKind.Number when value.TryGetDouble(out var number) => number,
        JsonValueKind.String when isSwitch => (value.GetString() ?? "").Trim().ToLowerInvariant() switch
        {
            "true" or "ja" or "an" or "on" or "yes" or "1" => 1,
            "false" or "nein" or "aus" or "off" or "no" or "0" => 0,
            _ => null,
        },
        JsonValueKind.String => ReadNumber(value.GetString()),
        _ => null,
    };

    /// <summary>A number the model wrote as text: "20", "+20", "-0.5" or with a German decimal comma "0,5"; null when it is none.</summary>
    private static double? ReadNumber(string? text)
    {
        text = (text ?? "").Trim();
        if (text.Contains(',') && !text.Contains('.'))
        {
            text = text.Replace(',', '.');
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    /// <summary>The names of <see cref="Controls"/> as the develop panel shows them in English (the German ones are the labels the model sees).</summary>
    private static readonly Dictionary<string, string> EnglishLabels = new(StringComparer.Ordinal)
    {
        ["Exposure"] = "Exposure", ["Contrast"] = "Contrast", ["Highlights"] = "Highlights", ["Shadows"] = "Shadows", ["Whites"] = "Whites", ["Blacks"] = "Blacks",
        ["Temperature"] = "Temperature", ["Tint"] = "Tint", ["Vibrance"] = "Vibrance", ["Saturation"] = "Saturation", [GrayscaleControl] = "Black & white",
        ["Enhance"] = "Enhance", ["Texture"] = "Texture", ["Clarity"] = "Clarity", ["Dehaze"] = "Dehaze", ["Sky"] = "Sky", ["GoldenHour"] = "Golden hour",
        ["Foliage"] = "Foliage", ["Glow"] = "Glow", ["ShadowHue"] = "Shadow hue", ["ShadowSaturation"] = "Shadow color", ["HighlightHue"] = "Highlight hue",
        ["HighlightSaturation"] = "Highlight color", ["Vignette"] = "Vignette", ["Grain"] = "Grain", ["Sharpness"] = "Sharpening", ["NoiseReduction"] = "Noise reduction",
    };

    /// <summary>The name of a slider a person reads: the German label, or its English name.</summary>
    private static string Shown(string name, string label) => IsGerman ? label : EnglishLabels.GetValueOrDefault(name, label);

    /// <summary>A value as the develop panel shows it: exposure with two decimals and a sign, hues in degrees, a sign on the sliders that go below zero.</summary>
    private static string Show(string name, double min, double max, double value)
    {
        value = value == 0 ? 0 : value;
        return name == nameof(DevelopSettings.Exposure) ? (value > 0 ? "+" : "") + value.ToString("0.00", Culture)
            : max >= 360 ? value.ToString("0", Culture) + "°"
            : (value > 0 && min < 0 ? "+" : "") + value.ToString("0", Culture);
    }

    /// <summary>
    /// The first JSON object in a model's answer – inside a code block or with words around it, and also when it is a little off: a '+' before a number,
    /// comments, a comma before a closing bracket; what follows the object is left out. No object: <paramref name="missing"/>; not readable:
    /// <paramref name="unreadable"/> (both as a <see cref="BusinessException"/>).
    /// </summary>
    private static JsonDocument ReadJson(string answer, string missing, string unreadable)
    {
        var start = answer.IndexOf('{');
        if (start < 0)
        {
            throw new BusinessException(missing);
        }

        var json = PlusSignPattern().Replace(answer[start..], match => match.Value == "+" ? "" : match.Value);
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json), new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        try
        {
            // one value: a second object after it (another suggestion, an example) is left out
            return JsonDocument.ParseValue(ref reader);
        }
        catch (JsonException)
        {
            throw new BusinessException(unreadable);
        }
    }

    /// <summary>A '+' before a number – strings and comments are matched as a whole so that a '+' in them stays.</summary>
    [GeneratedRegex(@"""(?:[^""\\]|\\.)*""|//[^\n]*|/\*[\s\S]*?\*/|\+(?=[0-9.])")]
    private static partial Regex PlusSignPattern();

    private static CultureInfo Culture => IsGerman ? CultureInfo.GetCultureInfo("de-DE") : CultureInfo.CurrentCulture;

    private static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>What the model is asked: one picture, the album and the day as hints, an answer in JSON.</summary>
    internal static string Prompt(PhotoRecord photo, AiSettings settings)
    {
        var album = photo.AlbumPath.Length > 0 ? LibraryLayout.NameOf(photo.AlbumPath) : "";
        var day = photo.TakenDate.ToString(settings.Language == "de" ? "d. MMMM yyyy" : "MMMM d, yyyy", CultureInfo.GetCultureInfo(settings.Language == "de" ? "de-DE" : "en-US"));
        return settings.Language == "de"
            ? "Beschreibe dieses Foto für eine Bildverwaltung. Antworte nur mit JSON in genau dieser Form: " +
              "{\"title\": \"…\", \"description\": \"…\", \"keywords\": [\"…\", \"…\"]}. " +
              "title: höchstens sechs Wörter. description: ein bis zwei sachliche Sätze, was zu sehen ist – Motiv, Ort, Licht, Stimmung, Tageszeit. " +
              "keywords: 5 bis 12 einzelne Stichwörter auf Deutsch, Substantive im Singular, keine Namen von Personen. " +
              $"Hinweise: aufgenommen am {day}{(album.Length > 0 ? $", im Album „{album}“" : "")}. Die Hinweise helfen nur beim Verstehen – kein Datum und keinen Monat in Titel oder Stichwörter. " +
              "Erfinde nichts, was nicht zu sehen ist."
            : "Describe this photo for a photo library. Answer only with JSON in exactly this form: " +
              "{\"title\": \"…\", \"description\": \"…\", \"keywords\": [\"…\", \"…\"]}. " +
              "title: at most six words. description: one or two factual sentences about what is shown – subject, place, light, mood, time of day. " +
              "keywords: 5 to 12 single English keywords, nouns in the singular, no names of people. " +
              $"Hints: taken on {day}{(album.Length > 0 ? $", in the album \"{album}\"" : "")}. The hints only help to understand – no date and no month in the title or the keywords. " +
              "Do not invent what cannot be seen.";
    }

    /// <summary>Reads the model's answer: the JSON in it (also inside a code block or with words around it, also a little off as <see cref="ReadJson"/> takes it).</summary>
    internal static AiDescription Parse(string answer)
    {
        using var document = ReadJson(answer, T("Die Antwort der KI enthält keine Beschreibung (kein JSON) – sieht das Modell Bilder?", "The AI’s answer holds no description (no JSON) – does the model see pictures?"),
            T("Die Antwort der KI ist kein lesbares JSON – versuch es noch einmal.", "The AI’s answer is no readable JSON – try again."));
        var root = document.RootElement;
        string Text(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? Clean(value.GetString()) : "";
        var keywords = new List<string>();
        if (root.TryGetProperty("keywords", out var list))
        {
            var values = list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString() ?? "")
                : list.ValueKind == JsonValueKind.String ? (list.GetString() ?? "").Split(',') : [];
            foreach (var value in values)
            {
                var keyword = Clean(value).Replace("|", " ", StringComparison.Ordinal).Trim().TrimEnd('.');
                if (keyword.Length is > 0 and <= CatalogService.MaxKeywordLength && !keywords.Contains(keyword, StringComparer.CurrentCultureIgnoreCase) && keywords.Count < 20)
                {
                    keywords.Add(keyword);
                }
            }
        }

        var description = new AiDescription(Cut(Text("title"), 250), Cut(Text("description"), 4000), keywords);
        return description.Title.Length == 0 && description.Description.Length == 0 && keywords.Count == 0
            ? throw new BusinessException(T("Die Antwort der KI war leer.", "The AI’s answer was empty."))
            : description;
    }

    /// <summary>What the AI saw, merged into the marks of a photo as the settings say (what a person wrote stays where they want it to).</summary>
    internal static PhotoMarks Apply(PhotoMarks marks, AiDescription description, AiSettings settings)
    {
        var title = settings.WritesTitle && description.Title.Length > 0 && (!settings.OnlyEmptyFields || marks.Title.Length == 0) ? description.Title : marks.Title;
        var caption = settings.WritesDescription && description.Description.Length > 0 && (!settings.OnlyEmptyFields || marks.Caption.Length == 0)
            ? description.Description
            : marks.Caption;
        var keywords = marks.Keywords;
        if (settings.WritesKeywords && description.Keywords.Count > 0)
        {
            keywords = settings.KeywordMode == AiKeywordMode.Replace
                ? description.Keywords
                : [.. marks.Keywords, .. description.Keywords.Where(keyword => !marks.Keywords.Any(existing =>
                    existing.Equals(keyword, StringComparison.CurrentCultureIgnoreCase)
                    || existing.Split('|')[^1].Equals(keyword, StringComparison.CurrentCultureIgnoreCase)))];
        }

        return marks with { Title = title, Caption = caption, Keywords = keywords };
    }

    // ---- Search by meaning -----------------------------------------------------------------------------------------

    /// <summary>
    /// The photos of a view whose texts mean what <see cref="PhotoFilter.Search"/> says, the closest first: the filters of the query apply, the search text is
    /// compared by meaning (and a plain match of its words always counts).
    /// </summary>
    public static async Task<IReadOnlyList<PhotoRecord>> SearchAsync(PhotoQuery query, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureAiAllowed();
        var settings = Settings;
        if (!settings.IsEnabled || settings.EmbeddingModel.Length == 0)
        {
            throw new BusinessException(T("Für die Suche nach Bedeutung braucht die KI ein Textmodell (Einstellungen › KI).", "The search by meaning needs a text model (Settings › AI)."));
        }

        if (query.Filter.Search.Trim().Length == 0)
        {
            return CatalogService.Query(query with { Offset = 0, Limit = 0 }).Items;
        }

        var (ranked, cut) = await RankAsync(query, cancellationToken);
        return [.. ranked.Where(match => match.IsPlainMatch || match.Score >= cut).Take(1000).Select(match => match.Photo)];
    }

    /// <summary>Every photo of the view with how close its text is to the search, the closest first, and the cut a match needs.</summary>
    internal static async Task<(IReadOnlyList<(PhotoRecord Photo, double? Score, bool IsPlainMatch)> Ranked, double Cut)> RankAsync(PhotoQuery query, CancellationToken cancellationToken)
    {
        var settings = Settings;
        var text = query.Filter.Search.Trim();
        var candidates = CatalogService.Query(query with { Filter = query.Filter with { Search = "" }, Offset = 0, Limit = 0 }).Items;
        var session = LibraryService.RequireSession();
        await IndexAsync(cancellationToken);
        using var client = AiClient.Create(settings.Endpoint, await ApiKeyAsync(settings));
        var wanted = await QueryVectorAsync(client, settings.EmbeddingModel, EmbeddingPrefixes(settings.EmbeddingModel).Query + text, cancellationToken);
        var vectors = session.Store.Embeddings(settings.EmbeddingModel);
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var scored = candidates.Select(photo =>
        {
            var plain = TextOf(photo);
            return (Photo: photo,
                Score: vectors.TryGetValue(photo.Id, out var entry) ? Cosine(wanted, entry.Vector) : (double?)null,
                IsPlainMatch: words.All(word => plain.Contains(word, StringComparison.CurrentCultureIgnoreCase) || photo.FileName.Contains(word, StringComparison.CurrentCultureIgnoreCase)));
        }).ToList();
        var cut = Cut([.. scored.Where(match => match.Score is not null).Select(match => match.Score!.Value)]);
        return ([.. scored.OrderByDescending(match => (match.IsPlainMatch ? 1 : 0) + (match.Score ?? 0))], cut);
    }

    /// <summary>
    /// What an embedding model wants in front of a search and of a text found by it (they are trained so – without it the search finds less): embeddinggemma,
    /// nomic-embed-text, mxbai-embed-large and snowflake-arctic-embed; other models get the texts as they are.
    /// </summary>
    internal static (string Query, string Document) EmbeddingPrefixes(string model)
    {
        var name = model.ToLowerInvariant();
        return name switch
        {
            _ when name.Contains("embeddinggemma", StringComparison.Ordinal) => ("task: search result | query: ", "title: none | text: "),
            _ when name.Contains("nomic-embed", StringComparison.Ordinal) => ("search_query: ", "search_document: "),
            _ when name.Contains("mxbai-embed", StringComparison.Ordinal) || name.Contains("arctic-embed", StringComparison.Ordinal)
                => ("Represent this sentence for searching relevant passages: ", ""),
            _ => ("", ""),
        };
    }

    /// <summary>
    /// The similarity a match needs: 40 % of the way from the middle photo (most photos of a search are no match) to the best one, at least
    /// <see cref="SimilarityFloor"/>, and never above the best photo.
    /// </summary>
    internal static double Cut(IReadOnlyList<double> scores)
    {
        if (scores.Count == 0)
        {
            return double.MaxValue;
        }

        var sorted = scores.Order().ToList();
        var best = sorted[^1];
        var median = sorted[sorted.Count / 2];
        return Math.Max(SimilarityFloor, Math.Min(best - 0.02, median + (0.4 * (best - median))));
    }

    private static (string Model, string Text, float[] Vector)? _lastSearch;

    /// <summary>The vector of a search text (the last one is kept: a view reloads often, after every change of another computer).</summary>
    private static async Task<float[]> QueryVectorAsync(AiClient client, string model, string text, CancellationToken cancellationToken)
    {
        if (_lastSearch is { } last && last.Model == model && last.Text == text)
        {
            return last.Vector;
        }

        var vector = (await client.EmbedAsync(model, [text], cancellationToken))[0];
        _lastSearch = (model, text, vector);
        return vector;
    }

    /// <summary>Makes the vectors of every photo whose texts are new or changed since its vector was made (after describing, before a search).</summary>
    public static async Task<int> IndexAsync(CancellationToken cancellationToken = default)
    {
        var settings = Settings;
        var session = LibraryService.Session;
        if (session is null || !settings.IsEnabled || settings.EmbeddingModel.Length == 0 || AccessPolicy.IsAiDisabled)
        {
            return 0;
        }

        var known = session.Store.Embeddings(settings.EmbeddingModel);
        var prefix = EmbeddingPrefixes(settings.EmbeddingModel).Document;
        var missing = session.Store.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items
            .Select(photo => (Photo: photo, Text: TextOf(photo)))
            .Where(item => item.Text.Length > 0)
            .Select(item => (item.Photo.Id, Text: prefix + item.Text, Hash: Hash(prefix + item.Text)))
            .Where(item => !known.TryGetValue(item.Id, out var entry) || entry.TextHash != item.Hash)
            .ToList();
        if (missing.Count == 0)
        {
            return 0;
        }

        using var client = AiClient.Create(settings.Endpoint, await ApiKeyAsync(settings));
        foreach (var batch in missing.Chunk(EmbeddingBatch))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var vectors = await client.EmbedAsync(settings.EmbeddingModel, [.. batch.Select(item => item.Text)], cancellationToken);
            session.Store.SaveEmbeddings(settings.EmbeddingModel, batch.Select((item, index) => (item.Id, item.Hash, Normalize(vectors[index]))));
        }

        return missing.Count;
    }

    /// <summary>The text of a photo that its vector is made of: title, description, keywords, album.</summary>
    internal static string TextOf(PhotoRecord photo)
    {
        var marks = photo.Marks;
        var parts = new[] { marks.Title, marks.Caption, string.Join(", ", marks.Keywords.Select(keyword => keyword.Replace('|', ' '))) }.Where(part => part.Length > 0).ToList();
        if (parts.Count == 0)
        {
            return "";
        }

        if (photo.AlbumPath.Length > 0)
        {
            parts.Add(LibraryLayout.NameOf(photo.AlbumPath));
        }

        return string.Join(". ", parts);
    }

    // beside the thread of the window: on Linux a closed keyring asks for its password first
    private static async Task<string?> ApiKeyAsync(AiSettings settings) =>
        settings.HasApiKey ? await Task.Run(() => TokenStore.Read(KeyAccount, settings.ProtectedApiKey)) : null;

    private static async Task<byte[]> PictureAsync(PhotoRecord photo, CancellationToken cancellationToken)
    {
        // the photo as developed (a turned or cropped photo is described as it is shown)
        var preview = await ThumbnailService.GetPreviewAsync(photo, cancellationToken)
            ?? throw new BusinessException(T("Das Foto kann nicht gelesen werden.", "The photo can’t be read."));
        return await Task.Run(() =>
        {
            var decoded = ImageDecoder.DecodeBytes(preview) ?? throw new ImageDecodeException(T("Das Foto kann nicht gelesen werden.", "The photo can’t be read."));
            using var fitted = ImageDecoder.Fit(decoded, PictureEdge);
            return ImageEncoder.Jpeg(fitted, 82);
        }, cancellationToken);
    }

    private static float[] Normalize(float[] vector)
    {
        var length = Math.Sqrt(vector.Sum(value => (double)value * value));
        return length == 0 ? vector : [.. vector.Select(value => (float)(value / length))];
    }

    private static double Cosine(float[] a, float[] b)
    {
        if (a.Length == 0 || a.Length != b.Length)
        {
            return 0;
        }

        double dot = 0, lengthA = 0, lengthB = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            lengthA += a[i] * a[i];
            lengthB += b[i] * b[i];
        }

        return lengthA == 0 || lengthB == 0 ? 0 : dot / Math.Sqrt(lengthA * lengthB);
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 12);

    private static string Clean(string? text) => (text ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim();

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..length].TrimEnd();
}

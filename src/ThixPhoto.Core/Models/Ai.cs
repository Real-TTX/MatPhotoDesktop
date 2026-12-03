namespace ThixPhoto.Core.Models;

/// <summary>Where the AI runs: a local server (Ollama, LM Studio) or any other service that speaks the OpenAI API (a cloud, a server in the house).</summary>
public enum AiProvider
{
    Ollama = 0,
    LmStudio = 1,
    OpenAiCompatible = 2,
}

/// <summary>What the AI writes into the keywords: its words beside the ones a photo has, or instead of them.</summary>
public enum AiKeywordMode
{
    Add = 0,
    Replace = 1,
}

/// <summary>
/// The local AI of this computer (Einstellungen › KI): which service, which models, in which language it describes, and what it may write. The API key
/// of a service that needs one stays in the token store of this computer (<see cref="HasApiKey"/>), never in the settings file or the cloud.
/// </summary>
public sealed record AiSettings
{
    public bool IsEnabled { get; init; }

    public AiProvider Provider { get; init; } = AiProvider.Ollama;

    /// <summary>The address of the OpenAI-compatible API, e.g. http://localhost:11434/v1 (Ollama) or http://localhost:1234/v1 (LM Studio).</summary>
    public string Endpoint { get; init; } = DefaultEndpoint(AiProvider.Ollama);

    /// <summary>The model that sees pictures (e.g. gemma3, qwen2.5vl, llava): it writes title, description and keywords.</summary>
    public string VisionModel { get; init; } = "";

    /// <summary>The model that turns texts into vectors for the search by meaning (e.g. embeddinggemma, nomic-embed-text); empty: no search by meaning.</summary>
    public string EmbeddingModel { get; init; } = "";

    /// <summary>The language of the descriptions and keywords ("de", "en").</summary>
    public string Language { get; init; } = "de";

    public bool WritesTitle { get; init; } = true;

    public bool WritesDescription { get; init; } = true;

    public bool WritesKeywords { get; init; } = true;

    public AiKeywordMode KeywordMode { get; init; } = AiKeywordMode.Add;

    /// <summary>Title and description are written only where a photo has none yet (what a person wrote stays).</summary>
    public bool OnlyEmptyFields { get; init; } = true;

    /// <summary>Photos that come in through the import are described right after it.</summary>
    public bool DescribesImports { get; init; }

    /// <summary>The API key, protected for this computer (DPAPI / Keychain); empty: none. Only <see cref="Business.AiService"/> writes it.</summary>
    public string ProtectedApiKey { get; init; } = "";

    public bool HasApiKey => ProtectedApiKey.Length > 0;

    public static string DefaultEndpoint(AiProvider provider) => provider switch
    {
        AiProvider.LmStudio => "http://localhost:1234/v1",
        AiProvider.OpenAiCompatible => "https://api.openai.com/v1",
        _ => "http://localhost:11434/v1",
    };
}

/// <summary>What the AI saw in a photo.</summary>
public sealed record AiDescription(string Title, string Description, IReadOnlyList<string> Keywords);

/// <summary>The outcome of describing photos: how many got their texts, how many could not be read or answered, why.</summary>
public sealed record AiDescribeResult(int Described, int Skipped, int Failed, IReadOnlyList<string> Errors);

/// <summary>What a test of the connection found: the models the service offers.</summary>
public sealed record AiCheck(IReadOnlyList<string> Models, bool HasVisionModel, bool HasEmbeddingModel);

/// <summary>
/// What the AI assistant changed for a wish ("wärmer und dramatischer"): the settings it was asked about with its changes, the changes in words ("Kontrast +10 →
/// +20"), its note, and <see cref="Values"/>: only what it changed, by the name the model knows (Exposure, Contrast …; Grayscale 1 or 0) → the new value. The
/// answer comes late: <see cref="Business.AiService.ApplyAdjustment"/> puts <see cref="Values"/> on the settings the photo has by then.
/// </summary>
public sealed record AiAdjustment(DevelopSettings Settings, IReadOnlyList<string> Changes, string Note, IReadOnlyDictionary<string, double> Values);

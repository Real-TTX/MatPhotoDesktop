using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace ThixPhoto.Tests;

/// <summary>
/// A local AI service as Ollama and LM Studio offer it (the OpenAI API): its models, a chat that "sees" a picture and answers with the description of its album
/// (the album is in the prompt), and vectors of texts made of a handful of concepts with their synonyms – "Wasser", "See" and "Meer" point the same way, "Schnee"
/// another. Enough to test describing and the search by meaning without a model.
/// </summary>
internal sealed partial class FakeAi : HttpMessageHandler
{
    private static readonly string[][] Concepts =
    [
        ["wasser", "see", "meer", "ufer", "strand", "fluss", "baden", "lake", "sea", "water"],
        ["schnee", "winter", "kalt", "weihnacht", "eis", "snow"],
        ["wald", "berg", "wander", "hügel", "harz", "natur", "forest"],
        ["fest", "feier", "hochzeit", "garten", "party"],
        ["stadt", "häuser", "straße", "reise", "lissabon", "city"],
    ];

    private readonly Lock _gate = new();

    public List<string> Models { get; } = ["embeddinggemma:latest", "gemma3:12b", "llama3.2:3b"];

    /// <summary>The prompts of the pictures asked about.</summary>
    public List<string> Prompts { get; } = [];

    /// <summary>The long edge of every picture sent.</summary>
    public List<int> PictureEdges { get; } = [];

    /// <summary>The texts turned into vectors.</summary>
    public List<string> Embedded { get; } = [];

    /// <summary>The bearer token of the last request (null: none).</summary>
    public string? LastApiKey { get; private set; }

    /// <summary>Every request is answered with this status (a wrong key, a missing model).</summary>
    public HttpStatusCode? Failure { get; set; }

    /// <summary>The answer of the chat for a prompt (null: the description of the album).</summary>
    public Func<string, string?>? Answer { get; set; }

    /// <summary>The chat answers only when this is done – a slow model (null: at once).</summary>
    public Task? Gate { get; set; }

    public static float[] Vector(string text)
    {
        var lower = text.ToLowerInvariant();
        var vector = new float[Concepts.Length + 1];
        for (var i = 0; i < Concepts.Length; i++)
        {
            vector[i] = Concepts[i].Sum(word => Regex.Matches(lower, Regex.Escape(word)).Count);
        }

        vector[^1] = 0.05f; // every text a little alike
        return vector;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        LastApiKey = request.Headers.Authorization?.Parameter;
        if (Failure is { } status)
        {
            return new HttpResponseMessage(status) { Content = JsonContent.Create(new { error = new { message = "model \"gemma3\" not found, try pulling it first" } }) };
        }

        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Get && path.EndsWith("/models", StringComparison.Ordinal))
        {
            return Json(new { @object = "list", data = Models.Select(id => new { id, @object = "model", owned_by = "library" }) });
        }

        var body = await request.Content!.ReadFromJsonAsync<JsonNode>(cancellationToken) ?? throw new InvalidOperationException("no body");
        if (path.EndsWith("/chat/completions", StringComparison.Ordinal))
        {
            var parts = body["messages"]![0]!["content"]!.AsArray();
            var prompt = parts.First(part => part!["type"]!.GetValue<string>() == "text")!["text"]!.GetValue<string>();
            var url = parts.First(part => part!["type"]!.GetValue<string>() == "image_url")!["image_url"]!["url"]!.GetValue<string>();
            const string prefix = "data:image/jpeg;base64,";
            if (!url.StartsWith(prefix, StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            using var picture = SKBitmap.Decode(Convert.FromBase64String(url[prefix.Length..]));
            lock (_gate)
            {
                Prompts.Add(prompt);
                PictureEdges.Add(Math.Max(picture.Width, picture.Height));
            }

            if (Gate is { } gate)
            {
                await gate.WaitAsync(cancellationToken);
            }

            var answer = Answer?.Invoke(prompt) ?? Describe(prompt);
            return Json(new { id = "chatcmpl-1", choices = new[] { new { index = 0, message = new { role = "assistant", content = answer }, finish_reason = "stop" } } });
        }

        if (path.EndsWith("/embeddings", StringComparison.Ordinal))
        {
            var texts = body["input"]!.AsArray().Select(item => item!.GetValue<string>()).ToList();
            lock (_gate)
            {
                Embedded.AddRange(texts);
            }

            // in reverse order: the client sorts by index
            return Json(new { @object = "list", data = texts.Select((text, index) => new { @object = "embedding", index, embedding = Vector(text) }).Reverse() });
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    /// <summary>What a model would see in the photos of an album – as models answer: a little chatter around a JSON block.</summary>
    private static string Describe(string prompt)
    {
        var album = AlbumHint().Match(prompt).Groups[1].Value;
        var (title, description, keywords) = album switch
        {
            _ when album.Contains("See", StringComparison.Ordinal) => ("Badesee im Sommer", "Ein See mit klarem Wasser und grünem Ufer an einem sonnigen Tag.", new[] { "See", "Wasser", "Sommer", "Ufer" }),
            _ when album.Contains("Weihnachten", StringComparison.Ordinal) => ("Winterabend", "Ein verschneiter Abend mit kaltem Licht.", new[] { "Schnee", "Winter", "Abend" }),
            _ when album.Contains("Harz", StringComparison.Ordinal) => ("Wald im Harz", "Grüne Hügel und Wald unter blauem Himmel.", new[] { "Wald", "Berg", "Himmel" }),
            _ when album.Contains("Hochzeit", StringComparison.Ordinal) => ("Hochzeitsfeier", "Ein festlicher Tag im Garten.", new[] { "Fest", "Garten", "Feier" }),
            _ when album.Contains("Lissabon", StringComparison.Ordinal) => ("Altstadt am Meer", "Häuser am Ufer des Meeres, Boote auf dem Wasser.", new[] { "Meer", "Stadt", "Hafen" }),
            _ => ("Ein Foto", "Ein Foto ohne erkennbares Motiv.", new[] { "Foto" }),
        };
        var json = new JsonObject { ["title"] = title, ["description"] = description, ["keywords"] = new JsonArray([.. keywords.Select(keyword => (JsonNode?)keyword)]) };
        return $"Gern! Hier ist die Beschreibung:\n```json\n{json.ToJsonString()}\n```";
    }

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    [GeneratedRegex("Album „([^“]+)“")]
    private static partial Regex AlbumHint();
}

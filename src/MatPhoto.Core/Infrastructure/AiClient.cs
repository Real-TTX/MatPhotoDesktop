using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Infrastructure;

/// <summary>
/// The OpenAI API as Ollama, LM Studio and the clouds speak it: the models (<c>GET models</c>), a chat with a picture (<c>POST chat/completions</c>, the
/// picture as a data URL) and vectors of texts (<c>POST embeddings</c>). Errors become a <see cref="BusinessException"/> a person understands.
/// </summary>
internal sealed class AiClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _endpoint;

    public AiClient(string endpoint, string? apiKey, HttpMessageHandler? handler = null)
    {
        _endpoint = endpoint.Trim().TrimEnd('/');
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.BaseAddress = new Uri(_endpoint + "/");
        // a picture on a small graphics card may take its time; the first answer of a model also loads it
        _http.Timeout = TimeSpan.FromMinutes(5);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"MatPhoto/{AppInfo.BuildNumber}");
        if (!string.IsNullOrEmpty(apiKey))
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
    }

    /// <summary>Tests give a fake service.</summary>
    internal static Func<HttpMessageHandler?> HandlerFactory { get; set; } = () => null;

    public static AiClient Create(string endpoint, string? apiKey) => new(endpoint, apiKey, HandlerFactory());

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, "models"), cancellationToken);
        var document = await ReadAsync(response, cancellationToken);
        return document["data"] is JsonArray data
            ? [.. data.Select(model => model?["id"]?.GetValue<string>()).OfType<string>().Order(StringComparer.OrdinalIgnoreCase)]
            : [];
    }

    /// <summary>Asks the model about one picture (JPEG) and returns its answer as text.</summary>
    public async Task<string> AskAboutPictureAsync(string model, string prompt, byte[] jpeg, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["stream"] = false,
            ["temperature"] = 0.2,
            ["messages"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "text", ["text"] = prompt },
                        new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(jpeg) } },
                    },
                },
            },
        };
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, "chat/completions") { Content = Body(body) }, cancellationToken);
        var document = await ReadAsync(response, cancellationToken);
        return document["choices"]?[0]?["message"]?["content"]?.GetValue<string>()
            ?? throw new BusinessException(T("Der KI-Dienst hat keine Antwort geschickt.", "The AI service sent no answer."));
    }

    /// <summary>The vectors of texts, in their order.</summary>
    public async Task<IReadOnlyList<float[]>> EmbedAsync(string model, IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        var body = new JsonObject { ["model"] = model, ["input"] = new JsonArray([.. texts.Select(text => (JsonNode?)text)]) };
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, "embeddings") { Content = Body(body) }, cancellationToken);
        var document = await ReadAsync(response, cancellationToken);
        if (document["data"] is not JsonArray data || data.Count != texts.Count)
        {
            throw new BusinessException(T("Der KI-Dienst hat keine Vektoren geschickt – ist das Textmodell ein Embedding-Modell?", "The AI service sent no vectors – is the text model an embedding model?"));
        }

        return [.. data.OrderBy(item => item?["index"]?.GetValue<int>() ?? 0)
            .Select(item => item?["embedding"] is JsonArray values ? values.Select(value => value?.GetValue<float>() ?? 0).ToArray() : [])];
    }

    public void Dispose() => _http.Dispose();

    /// <summary>A JSON body written by JsonNode itself (no reflection: the published program is trimmed).</summary>
    private static StringContent Body(JsonNode body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            using var message = request();
            response = await _http.SendAsync(message, cancellationToken);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new BusinessException(F("Der KI-Dienst unter {0} hat nicht rechtzeitig geantwortet.", "The AI service at {0} did not answer in time.", _endpoint));
        }
        catch (HttpRequestException ex)
        {
            throw new BusinessException(F("Der KI-Dienst unter {0} ist nicht erreichbar – läuft Ollama bzw. LM Studio? ({1})", "The AI service at {0} cannot be reached – is Ollama or LM Studio running? ({1})", _endpoint, ex.Message));
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var detail = await ErrorOf(response, cancellationToken);
        var status = response.StatusCode;
        response.Dispose();
        throw status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new BusinessException(T("Der KI-Dienst lehnt die Anmeldung ab – stimmt der API-Schlüssel?", "The AI service refuses the sign-in – is the API key right?")),
            HttpStatusCode.NotFound => new BusinessException(T("Der KI-Dienst kennt das nicht", "The AI service doesn’t know that") + (detail.Length > 0 ? $": {detail}" : T(" – stimmt die Adresse (…/v1) und ist das Modell geladen?", " – is the address (…/v1) right and is the model loaded?"))),
            _ => new BusinessException(F("Der KI-Dienst meldet einen Fehler ({0})", "The AI service reports an error ({0})", (int)status) + (detail.Length > 0 ? $": {detail}" : ".")),
        };
    }

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken)) ?? throw new BusinessException(T("Der KI-Dienst hat eine leere Antwort geschickt.", "The AI service sent an empty answer."));
        }
        catch (JsonException)
        {
            throw new BusinessException(T("Der KI-Dienst hat keine lesbare Antwort geschickt – spricht er die OpenAI-API?", "The AI service sent no readable answer – does it speak the OpenAI API?"));
        }
    }

    private static async Task<string> ErrorOf(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            if (text.TrimStart().StartsWith('{') && JsonNode.Parse(text) is { } json)
            {
                text = json["error"]?["message"]?.GetValue<string>() ?? json["error"]?.ToString() ?? json["message"]?.GetValue<string>() ?? "";
            }

            return text.Length > 200 || text.TrimStart().StartsWith('<') ? "" : text.Trim();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or HttpRequestException)
        {
            return "";
        }
    }
}

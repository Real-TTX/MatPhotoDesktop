using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Platform;

namespace ThixPhoto.Core.Sources;

// The DTOs of MatPhoto's API for apps (docs/MATPHOTO-API.md, version 1). Names in camelCase on the wire.

public sealed record MatPhotoDeviceStart(string DeviceCode, string UserCode, string VerificationUrl, int Interval, int ExpiresIn);

public sealed record MatPhotoDeviceToken(string Token, string AccountName);

public sealed record MatPhotoLibraryDto(string Id, string Name, int PhotoCount, bool CanWrite, string AlbumDateFormat);

/// <summary>
/// The marks of a photo in MatPhoto. <paramref name="Faces"/>: the face regions its sidecar names (MatPhoto 2026-12 and later; read only – MatPhoto keeps them
/// when marks are sent, and a MatPhoto library is named in MatPhoto).
/// </summary>
public sealed record MatPhotoMarksDto(int Rating, string Flag, string Label, IReadOnlyList<string> Keywords, string Title, string Caption, string Creator, string Copyright,
    IReadOnlyList<FaceRegion>? Faces = null)
{
    public PhotoMarks ToMarks() => new()
    {
        Rating = Math.Clamp(Rating, 0, 5),
        Flag = Flag switch { "pick" => PhotoFlag.Pick, "reject" => PhotoFlag.Reject, _ => PhotoFlag.None },
        Label = Files.XmpSidecar.LabelOf(Label),
        Keywords = Keywords ?? [],
        Title = Title ?? "",
        Caption = Caption ?? "",
        Creator = Creator ?? "",
        Copyright = Copyright ?? "",
        Faces = Faces ?? [],
    };

    public static MatPhotoMarksDto Of(PhotoMarks marks) => new(marks.Rating, marks.Flag switch { PhotoFlag.Pick => "pick", PhotoFlag.Reject => "reject", _ => "none" },
        Files.XmpSidecar.LabelName(marks.Label), marks.Keywords, marks.Title, marks.Caption, marks.Creator, marks.Copyright);
}

public sealed record MatPhotoMediaDto
{
    public string Id { get; init; } = "";

    /// <summary>The folder of the album in the library (<c>2023/2023.11.09 Hochzeit</c>).</summary>
    public string AlbumPath { get; init; } = "";

    public string FileName { get; init; } = "";

    public string Kind { get; init; } = "photo";

    public bool IsRaw { get; init; }

    public long Size { get; init; }

    public DateTimeOffset Modified { get; init; }

    public DateTime TakenDate { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    public string? CameraMake { get; init; }

    public string? CameraModel { get; init; }

    public string? LensModel { get; init; }

    public double? FNumber { get; init; }

    public double? ExposureTime { get; init; }

    public int? Iso { get; init; }

    public double? FocalLength { get; init; }

    public double? Latitude { get; init; }

    public double? Longitude { get; init; }

    public MatPhotoMarksDto? Marks { get; init; }

    /// <summary>The development with the names of <see cref="DevelopSettings"/>; null: none.</summary>
    public DevelopSettings? Develop { get; init; }

    /// <summary>
    /// False: MatPhoto could not read the development of the photo – <see cref="Develop"/> is a reading of an older MatPhoto it could not refresh, or the sidecar
    /// cannot be read at all; nothing is copied from it. Null: a MatPhoto that does not tell it yet (taken as read).
    /// </summary>
    public bool? DevelopRead { get; init; }

    /// <summary>Changes with every change of the file, the marks or the development (If-Match of a change).</summary>
    public string Version { get; init; } = "";

    /// <summary>
    /// Changes only when the server's pictures of the photo change (its development, its engine, the file) – not with a mark; null: a MatPhoto that does not
    /// tell it yet.
    /// </summary>
    public string? PictureVersion { get; init; }

    /// <summary>
    /// The SHA-256 of the file (<see cref="Files.ContentHash"/>: the same rule on both sides), what the import compares; empty or null: a MatPhoto that does not
    /// tell it (the import then hashes the original of a photo of the same size).
    /// </summary>
    public string? ContentHash { get; init; }

    /// <summary>The length of a video (null: a photo, or not known yet).</summary>
    public int? DurationMs { get; init; }

    /// <summary>What MatPhoto knows of a video and what a person set on it; null for a photo – and for every video of a MatPhoto older than the video API.</summary>
    public MatPhotoVideoDto? Video { get; init; }
}

/// <summary>
/// The <c>video</c> of a Media (docs/MATPHOTO-API.md): the facts (width and height upright: SAR and the file's rotation applied, before the person's turn),
/// the edit of the video format, and how MatPhoto plays it (<c>direct|browser|ready|pending|failed|none</c>).
/// </summary>
public sealed record MatPhotoVideoDto
{
    public int? DurationMs { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    public double FrameRate { get; init; }

    public string? VideoCodec { get; init; }

    /// <summary>Null: no sound.</summary>
    public string? AudioCodec { get; init; }

    public int TrimStartMs { get; init; }

    public int? TrimEndMs { get; init; }

    public int? PosterTimeMs { get; init; }

    public bool Mute { get; init; }

    public int Rotation { get; init; }

    public bool FlipHorizontal { get; init; }

    public string Play { get; init; } = "none";
}

/// <summary>The answer of an upload: the photo, and whether MatPhoto had the file already and answered the photo that has it (<c>X-MatPhoto-Duplicate</c>).</summary>
public sealed record MatPhotoUpload(MatPhotoMediaDto Media, bool AlreadyThere);

public sealed record MatPhotoMediaPage(IReadOnlyList<MatPhotoMediaDto> Items, string? Next, long Revision);

public sealed record MatPhotoChanges(IReadOnlyList<MatPhotoMediaDto> Items, IReadOnlyList<string> Deleted, IReadOnlyList<string> Albums, long Revision, bool CollectionsChanged);

public sealed record MatPhotoAlbumDto(string Path, int PhotoCount);

public sealed record MatPhotoTrashDto(string Id, string OriginalPath, string FileName, long Size, DateTimeOffset DeletedDate, string Kind);

public sealed record MatPhotoCollectionDto(string Id, string Name, string Description, IReadOnlyList<string> MediaIds, PhotoFilter? SmartFilter, DateTimeOffset UpdateDate);

/// <summary>
/// MatPhoto's API for apps (<c>/api/apps/v1</c>, docs/MATPHOTO-API.md): a device signs in once in the browser (device link, like MatCloud) and gets a token;
/// every call sends it as a bearer token. Errors become <see cref="StorageException"/> with German messages.
/// </summary>
internal sealed class MatPhotoClient : IDisposable
{
    public const string ClientId = "thixphoto";

    /// <summary>The header of a picture that tells what it is (<c>undeveloped</c>: not the developed picture <c>pictureVersion</c> names).</summary>
    public const string PictureHeader = "X-MatPhoto-Picture";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly HttpClient _http;
    private readonly HttpClient _streaming;

    public MatPhotoClient(string serverUrl, string? token, HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _streaming = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.BaseAddress = _streaming.BaseAddress = new Uri(serverUrl.TrimEnd('/') + "/api/apps/v1/");
        _http.Timeout = TimeSpan.FromSeconds(100);
        _streaming.Timeout = Timeout.InfiniteTimeSpan;
        foreach (var client in new[] { _http, _streaming })
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"ThixPhoto/{Infrastructure.AppInfo.BuildNumber}");
            if (!string.IsNullOrEmpty(token))
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }
        }
    }

    /// <summary>Tests and the business layer give their own HTTP handler (a fake server).</summary>
    internal static Func<HttpMessageHandler?> HandlerFactory { get; set; } = () => null;

    public static MatPhotoClient Create(string serverUrl, string? token) => new(serverUrl, token, HandlerFactory());

    // ---- Sign-in ---------------------------------------------------------------------------------------------------

    public Task<MatPhotoDeviceStart> StartDeviceSignInAsync(string deviceName, CancellationToken cancellationToken) =>
        SendAsync<MatPhotoDeviceStart>(HttpMethod.Post, "device/start", new { client = ClientId, deviceName }, cancellationToken);

    /// <summary>The token once the person confirmed the code in the browser; null while it waits.</summary>
    public async Task<MatPhotoDeviceToken?> PollDeviceSignInAsync(string deviceCode, CancellationToken cancellationToken)
    {
        using var response = await _http.PostAsJsonAsync("device/poll", new { deviceCode }, Json, cancellationToken);
        if (response.StatusCode is HttpStatusCode.PreconditionRequired or HttpStatusCode.Accepted)
        {
            return null;
        }

        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<MatPhotoDeviceToken>(Json, cancellationToken);
    }

    // ---- Library ---------------------------------------------------------------------------------------------------

    public Task<IReadOnlyList<MatPhotoLibraryDto>> GetLibrariesAsync(CancellationToken cancellationToken) =>
        SendAsync<IReadOnlyList<MatPhotoLibraryDto>>(HttpMethod.Get, "libraries", null, cancellationToken);

    public Task<MatPhotoMediaPage> GetMediaAsync(string library, string? cursor, int limit, CancellationToken cancellationToken) =>
        SendAsync<MatPhotoMediaPage>(HttpMethod.Get, $"libraries/{Esc(library)}/media?limit={limit}" + (cursor is null ? "" : "&cursor=" + Esc(cursor)), null, cancellationToken);

    public Task<MatPhotoChanges> GetChangesAsync(string library, long since, CancellationToken cancellationToken) =>
        SendAsync<MatPhotoChanges>(HttpMethod.Get, $"libraries/{Esc(library)}/changes?since={since}", null, cancellationToken);

    /// <summary>
    /// One photo as MatPhoto has it now (it reads the photo's sidecar first when its record is older than its reading of sidecars); null when MatPhoto does not
    /// answer for one photo: a version older than that call (it answers 404, or 401 from the sign-in of its pages, without JSON) or a photo it does not know.
    /// </summary>
    public async Task<MatPhotoMediaDto?> GetOneMediaAsync(string library, string mediaId, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"libraries/{Esc(library)}/media/{Esc(mediaId)}");
        using var response = await SendRequestAsync(request, cancellationToken);
        var json = response.Content.Headers.ContentType?.MediaType?.EndsWith("json", StringComparison.OrdinalIgnoreCase) == true;
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed
            || (response.StatusCode == HttpStatusCode.Unauthorized && !json) || (response.IsSuccessStatusCode && !json))
        {
            return null;
        }

        await EnsureSuccessAsync(response, cancellationToken);
        try
        {
            return await response.Content.ReadFromJsonAsync<MatPhotoMediaDto>(Json, cancellationToken) is { Id.Length: > 0 } media ? media : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public Task<IReadOnlyList<MatPhotoAlbumDto>> GetAlbumsAsync(string library, CancellationToken cancellationToken) =>
        SendAsync<IReadOnlyList<MatPhotoAlbumDto>>(HttpMethod.Get, $"libraries/{Esc(library)}/albums", null, cancellationToken);

    /// <summary>The bytes of a photo: <c>thumb</c>, <c>preview</c> (both developed by the server, see <see cref="GetPictureAsync"/>) or <c>original</c>.</summary>
    public async Task<byte[]> GetFileAsync(string library, string mediaId, string kind, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"libraries/{Esc(library)}/media/{Esc(mediaId)}/{kind}");
        using var response = await SendRequestAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    /// <summary>
    /// The thumbnail (<c>thumb</c>) or preview (<c>preview</c>) the server developed – or the undeveloped picture it sent in its place because it could not
    /// develop the photo now (<c>X-MatPhoto-Picture: undeveloped</c>, or an answer it says not to keep: <c>Cache-Control: no-store</c>).
    /// </summary>
    public async Task<ServerPicture> GetPictureAsync(string library, string mediaId, string kind, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"libraries/{Esc(library)}/media/{Esc(mediaId)}/{kind}");
        using var response = await SendRequestAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var undeveloped = (response.Headers.TryGetValues(PictureHeader, out var values) && values.Any(value => value.Trim().Equals("undeveloped", StringComparison.OrdinalIgnoreCase)))
            || response.Headers.CacheControl?.NoStore == true;
        return new ServerPicture(await response.Content.ReadAsByteArrayAsync(cancellationToken), undeveloped);
    }

    public Task<MatPhotoMediaDto> PutMarksAsync(string library, string mediaId, PhotoMarks marks, CancellationToken cancellationToken) =>
        SendAsync<MatPhotoMediaDto>(HttpMethod.Put, $"libraries/{Esc(library)}/media/{Esc(mediaId)}/marks", MatPhotoMarksDto.Of(marks), cancellationToken);

    /// <summary>Changes the development of a photo: the settings <paramref name="develop"/> names (camelCase); MatPhoto keeps what it leaves out.</summary>
    public Task<MatPhotoMediaDto> PutDevelopAsync(string library, string mediaId, JsonObject develop, CancellationToken cancellationToken) =>
        SendAsync<MatPhotoMediaDto>(HttpMethod.Put, $"libraries/{Esc(library)}/media/{Esc(mediaId)}/develop", develop, cancellationToken);

    /// <summary><c>PUT …/media/{id}/video</c>: the fields <paramref name="body"/> names (null clears <c>trimEndMs</c> and <c>posterTimeMs</c>); MatPhoto keeps the rest.</summary>
    public Task<MatPhotoMediaDto> PutVideoAsync(string library, string mediaId, JsonObject body, CancellationToken cancellationToken) =>
        SendAsync<MatPhotoMediaDto>(HttpMethod.Put, $"libraries/{Esc(library)}/media/{Esc(mediaId)}/video", body, cancellationToken);

    /// <summary>The address of a file of a media (<c>original</c>, <c>play</c>, <c>render</c>) – for the range stream; the token goes in its header, never here.</summary>
    public Uri FileAddress(string library, string mediaId, string kind) => new(_http.BaseAddress!, $"libraries/{Esc(library)}/media/{Esc(mediaId)}/{kind}");

    /// <summary>The client of long downloads and range reads: no overall timeout (an idle one per read instead), the same token.</summary>
    public HttpClient Streaming => _streaming;

    /// <summary>
    /// Downloads a file of a media (<c>original</c>, <c>play</c>, <c>render</c>) to the file <paramref name="target"/> names for the media type of the answer
    /// (answered: that file), streamed to disk through a file of its own
    /// (<c>.part</c>, renamed at its end; two downloads of one file never meet). <c>play</c> and <c>render</c> may first answer 202 while MatPhoto prepares the
    /// file: then it asks again after <c>Retry-After</c>, reporting the progress, and gives up after 2 minutes without progress. 422: MatPhoto could not make
    /// it (a <see cref="BusinessException"/> with its message).
    /// </summary>
    public async Task<string> DownloadAsync(string library, string mediaId, string kind, Func<string?, string> target, IProgress<WorkProgress>? progress,
        CancellationToken cancellationToken)
    {
        var lastProgress = (Value: -1, At: DateTime.UtcNow);
        while (true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, FileAddress(library, mediaId, kind));
            HttpResponseMessage response;
            try
            {
                response = await _streaming.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                throw new StorageException(StorageErrorKind.Unreachable, $"MatPhoto ist nicht erreichbar ({ex.Message}).", ex);
            }

            using (response)
            {
                if (response.StatusCode == HttpStatusCode.Accepted)
                {
                    var state = await response.Content.ReadFromJsonAsync<JsonElement>(Json, cancellationToken);
                    var percent = state.ValueKind == JsonValueKind.Object && state.TryGetProperty("progress", out var value) && value.TryGetInt32(out var number) ? number : 0;
                    if (percent != lastProgress.Value)
                    {
                        lastProgress = (percent, DateTime.UtcNow);
                    }
                    else if (DateTime.UtcNow - lastProgress.At > TimeSpan.FromMinutes(2))
                    {
                        throw new StorageException(StorageErrorKind.Unknown, "MatPhoto wird mit dem Video nicht fertig – später noch einmal versuchen.");
                    }

                    progress?.Report(new WorkProgress(percent, 100, kind));
                    var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2);
                    await Task.Delay(wait < TimeSpan.Zero ? TimeSpan.Zero : wait, cancellationToken);
                    continue;
                }

                if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
                {
                    var message = "MatPhoto kann dieses Video nicht umwandeln.";
                    try
                    {
                        var error = await response.Content.ReadFromJsonAsync<JsonElement>(Json, cancellationToken);
                        if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var text) && text.GetString() is { Length: > 0 } said)
                        {
                            message = said;
                        }
                    }
                    catch (JsonException)
                    {
                        // the default message
                    }

                    throw new BusinessException(message, kind);
                }

                await EnsureSuccessAsync(response, cancellationToken);
                var file = target(response.Content.Headers.ContentType?.MediaType);
                var part = file + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
                try
                {
                    var length = response.Content.Headers.ContentLength;
                    await using (var body = await response.Content.ReadAsStreamAsync(cancellationToken))
                    await using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                    {
                        var buffer = new byte[1 << 16];
                        long done = 0;
                        while (true)
                        {
                            using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                            idle.CancelAfter(IdleTimeout);
                            int read;
                            try
                            {
                                read = await body.ReadAsync(buffer, idle.Token);
                            }
                            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                            {
                                throw new StorageException(StorageErrorKind.Unreachable, "MatPhoto sendet nicht weiter.");
                            }

                            if (read == 0)
                            {
                                break;
                            }

                            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                            done += read;
                            if (length is > 0)
                            {
                                progress?.Report(new WorkProgress((int)(done * 100 / length.Value), 100, kind));
                            }
                        }
                    }

                    File.Move(part, file, overwrite: true);
                    return file;
                }
                finally
                {
                    if (File.Exists(part))
                    {
                        File.Delete(part);
                    }
                }
            }
        }
    }

    /// <summary>How long a download or a range read may wait for its next bytes.</summary>
    internal static TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(60);

    public Task CreateAlbumAsync(string library, string path, CancellationToken cancellationToken) =>
        SendAsync<JsonElement>(HttpMethod.Post, $"libraries/{Esc(library)}/albums", new { path }, cancellationToken);

    public Task RenameAlbumAsync(string library, string path, string newPath, CancellationToken cancellationToken) =>
        SendAsync<JsonElement>(HttpMethod.Post, $"libraries/{Esc(library)}/albums/rename", new { path, newPath }, cancellationToken);

    public Task TrashAlbumAsync(string library, string path, CancellationToken cancellationToken) =>
        SendAsync<JsonElement>(HttpMethod.Post, $"libraries/{Esc(library)}/albums/trash", new { path }, cancellationToken);

    public Task<IReadOnlyList<MatPhotoMediaDto>> MoveMediaAsync(string library, IReadOnlyList<string> ids, string albumPath, CancellationToken cancellationToken) =>
        SendAsync<IReadOnlyList<MatPhotoMediaDto>>(HttpMethod.Post, $"libraries/{Esc(library)}/media/move", new { ids, albumPath }, cancellationToken);

    public Task TrashMediaAsync(string library, IReadOnlyList<string> ids, CancellationToken cancellationToken) =>
        SendAsync<JsonElement>(HttpMethod.Post, $"libraries/{Esc(library)}/media/trash", new { ids }, cancellationToken);

    public Task<IReadOnlyList<MatPhotoTrashDto>> GetTrashAsync(string library, CancellationToken cancellationToken) =>
        SendAsync<IReadOnlyList<MatPhotoTrashDto>>(HttpMethod.Get, $"libraries/{Esc(library)}/trash", null, cancellationToken);

    public Task<IReadOnlyList<MatPhotoMediaDto>> RestoreAsync(string library, IReadOnlyList<string> ids, CancellationToken cancellationToken) =>
        SendAsync<IReadOnlyList<MatPhotoMediaDto>>(HttpMethod.Post, $"libraries/{Esc(library)}/trash/restore", new { ids }, cancellationToken);

    public Task EmptyTrashAsync(string library, CancellationToken cancellationToken) =>
        SendAsync<JsonElement>(HttpMethod.Post, $"libraries/{Esc(library)}/trash/empty", new { }, cancellationToken);

    /// <summary>
    /// Uploads a file into an album with its time and – after the file, so a MatPhoto that knows no sidecar skips it as a second file – its XMP sidecar.
    /// <paramref name="keepDuplicate"/>: <c>duplicates=keep</c>, the file is written even when MatPhoto has its content already.
    /// </summary>
    public async Task<MatPhotoUpload> UploadAsync(string library, string albumPath, string filePath, string? sidecarPath, bool keepDuplicate, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(filePath);
        await using var sidecar = sidecarPath is null ? null : File.OpenRead(sidecarPath);
        using var content = new MultipartFormDataContent
        {
            { new StringContent(albumPath), "albumPath" },
            { new StringContent(File.GetLastWriteTimeUtc(filePath).ToString("O")), "modified" },
            { new StringContent(keepDuplicate ? "keep" : "skip"), "duplicates" },
            { new StreamContent(stream), "file", Path.GetFileName(filePath) },
        };
        if (sidecar is not null)
        {
            content.Add(new StreamContent(sidecar), "sidecar", Path.GetFileName(sidecarPath!));
        }

        using var response = await _http.PostAsync($"libraries/{Esc(library)}/media", content, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var duplicate = response.Headers.TryGetValues("X-MatPhoto-Duplicate", out var values) && values.Any(value => value.Equals("true", StringComparison.OrdinalIgnoreCase));
        return new MatPhotoUpload((await response.Content.ReadFromJsonAsync<MatPhotoMediaDto>(Json, cancellationToken))!, duplicate);
    }

    public Task<IReadOnlyList<MatPhotoCollectionDto>> GetCollectionsAsync(string library, CancellationToken cancellationToken) =>
        SendAsync<IReadOnlyList<MatPhotoCollectionDto>>(HttpMethod.Get, $"libraries/{Esc(library)}/collections", null, cancellationToken);

    public Task PutCollectionAsync(string library, MatPhotoCollectionDto collection, CancellationToken cancellationToken) =>
        SendAsync<JsonElement>(HttpMethod.Put, $"libraries/{Esc(library)}/collections/{Esc(collection.Id)}", collection, cancellationToken);

    public Task DeleteCollectionAsync(string library, string id, CancellationToken cancellationToken) =>
        SendAsync<JsonElement>(HttpMethod.Delete, $"libraries/{Esc(library)}/collections/{Esc(id)}", null, cancellationToken);

    public void Dispose()
    {
        _http.Dispose();
        _streaming.Dispose();
    }

    // ---- Plumbing --------------------------------------------------------------------------------------------------

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        }

        using var response = await SendRequestAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        if (typeof(T) == typeof(JsonElement) && response.Content.Headers.ContentLength is 0 or null && response.StatusCode == HttpStatusCode.NoContent)
        {
            return default!;
        }

        try
        {
            return (await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken))!;
        }
        catch (JsonException ex)
        {
            if (typeof(T) == typeof(JsonElement))
            {
                return default!;
            }

            throw new StorageException(StorageErrorKind.Unknown, "MatPhoto hat unerwartet geantwortet (ist es eine MatPhoto-Version mit der API für Apps?).", ex);
        }
    }

    /// <summary>Sends a request; a server that cannot be reached or does not answer is a <see cref="StorageException"/>.</summary>
    private async Task<HttpResponseMessage> SendRequestAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await _http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new StorageException(StorageErrorKind.Unreachable, $"MatPhoto ist nicht erreichbar ({ex.Message}).", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new StorageException(StorageErrorKind.Unreachable, "MatPhoto antwortet nicht.", ex);
        }
    }

    internal static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var detail = "";
        string? field = null;
        try
        {
            detail = await response.Content.ReadAsStringAsync(cancellationToken);
            if (detail.TrimStart().StartsWith('{') && JsonDocument.Parse(detail).RootElement is var root && root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("message", out var message))
            {
                field = root.TryGetProperty("field", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString() : null;
                detail = message.GetString() ?? "";
            }
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException)
        {
            detail = "";
        }

        detail = detail.Length > 200 || detail.TrimStart().StartsWith('<') ? "" : detail;
        throw response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => new StorageException(StorageErrorKind.Authentication, "Die Anmeldung bei MatPhoto ist abgelaufen. Bitte neu anmelden."),
            HttpStatusCode.Forbidden => new StorageException(StorageErrorKind.AccessDenied, "MatPhoto erlaubt das nicht" + (detail.Length > 0 ? $": {detail}" : ".")),
            HttpStatusCode.NotFound => new StorageException(StorageErrorKind.Unreachable,
                "MatPhoto kennt das nicht (oder hat noch keine API für Apps – MatPhoto aktualisieren).") { IsNotFound = true },
            HttpStatusCode.BadRequest when detail.Length > 0 => new BusinessException(detail, field),
            HttpStatusCode.RequestEntityTooLarge => new BusinessException("Die Datei ist größer, als MatPhoto annimmt (Einstellung von MatPhoto)."),
            HttpStatusCode.Conflict => new BusinessException(detail.Length > 0 ? detail : "Das wurde inzwischen in MatPhoto geändert."),
            _ => new StorageException(StorageErrorKind.Unknown, $"MatPhoto meldet einen Fehler ({(int)response.StatusCode})" + (detail.Length > 0 ? $": {detail}" : ".")),
        };
    }

    private static string Esc(string value) => Uri.EscapeDataString(value);
}

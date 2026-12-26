using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;
using MatPhoto.Core.Platform;

namespace MatPhoto.Core.Sources;

// The DTOs of MatPhoto's API for apps (docs/MATPHOTO-API.md, version 1). Names in camelCase on the wire.

public sealed record MatPhotoDeviceStart(string DeviceCode, string UserCode, string VerificationUrl, int Interval, int ExpiresIn);

public sealed record MatPhotoDeviceToken(string Token, string AccountName);

/// <summary>
/// A library of MatPhoto (<c>GET libraries</c>). <paramref name="RejectedTrashDays"/>: "Abgelehnte nach … Tagen in den Papierkorb" of the library (0 off, 7, 30,
/// 90) – MatPhoto trashes them itself; null from a MatPhoto older than it (off).
/// </summary>
public sealed record MatPhotoLibraryDto(string Id, string Name, int PhotoCount, bool CanWrite, string AlbumDateFormat, int? RejectedTrashDays = null);

/// <summary>
/// The marks of a photo in MatPhoto. <paramref name="Faces"/>: the face regions its sidecar names (MatPhoto 2026-12 and later; read only – MatPhoto keeps them
/// when marks are sent, and a MatPhoto library is named in MatPhoto). <paramref name="RejectedAt"/>: when the photo was rejected (ISO 8601 UTC; null: not
/// rejected, a reject without its moment, or a MatPhoto older than it) – read only: MatPhoto sets it when the flag becomes <c>reject</c>, MatPhoto never sends it.
/// </summary>
public sealed record MatPhotoMarksDto(int Rating, string Flag, string Label, IReadOnlyList<string> Keywords, string Title, string Caption, string Creator, string Copyright,
    IReadOnlyList<FaceRegion>? Faces = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RejectedAt = null)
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
        RejectedAt = Flag == "reject" ? Files.XmpSidecar.ParseMoment(RejectedAt) : null,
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
/// the edit of the video format, and how MatPhoto plays it (<c>direct|browser|ready|pending|failed|none</c>). Every field may be null: a video MatPhoto has not
/// read yet, one with sound alone, a MatPhoto without ffmpeg send <c>null</c> for what they do not know – null is "not known" (0, none), never an error.
/// </summary>
public sealed record MatPhotoVideoDto
{
    public int? DurationMs { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    public double? FrameRate { get; init; }

    public string? VideoCodec { get; init; }

    /// <summary>Null: no sound (or not known yet).</summary>
    public string? AudioCodec { get; init; }

    public int? TrimStartMs { get; init; }

    public int? TrimEndMs { get; init; }

    public int? PosterTimeMs { get; init; }

    public bool? Mute { get; init; }

    public int? Rotation { get; init; }

    public bool? FlipHorizontal { get; init; }

    public string? Play { get; init; }
}

/// <summary>What a download got: the media type of the file and what <c>X-MatPhoto-Play</c> says came (<c>original</c>, <c>rendition</c>; null: not said).</summary>
public sealed record DownloadAnswer(string? MediaType, string? Played);

/// <summary>The answer of an upload: the photo, and whether MatPhoto had the file already and answered the photo that has it (<c>X-MatPhoto-Duplicate</c>).</summary>
public sealed record MatPhotoUpload(MatPhotoMediaDto Media, bool AlreadyThere);

public sealed record MatPhotoMediaPage(IReadOnlyList<MatPhotoMediaDto> Items, string? Next, long Revision);

/// <summary>
/// What changed since a revision. <see cref="AlbumsChanged"/>: any album did – also one that is gone, which no name tells –, so the albums are read again; null from
/// an older MatPhoto, which does not say it.
/// </summary>
public sealed record MatPhotoChanges(IReadOnlyList<MatPhotoMediaDto> Items, IReadOnlyList<string> Deleted, IReadOnlyList<string> Albums, long Revision, bool CollectionsChanged,
    bool? AlbumsChanged = null);

public sealed record MatPhotoAlbumDto(string Path, int PhotoCount);

public sealed record MatPhotoTrashDto(string Id, string OriginalPath, string FileName, long Size, DateTimeOffset DeletedDate, string Kind);

public sealed record MatPhotoCollectionDto(string Id, string Name, string Description, IReadOnlyList<string> MediaIds, PhotoFilter? SmartFilter, DateTimeOffset UpdateDate);

// ---- The import MatPhoto runs (docs/MATPHOTO-API.md "The import of a MatPhoto library"); ids are strings, every field of 15.12.2026 may be missing ----------

/// <summary>
/// A folder of an import folder that waits for the account (<c>GET import/waiting</c>): its library, path and name, its files and – since 15.12.2026 – the open
/// review that holds files of it (<see cref="Review"/>, its token) and how many it holds.
/// </summary>
public sealed record MatPhotoWaitingDto
{
    public string Library { get; init; } = "";

    public string LibraryName { get; init; } = "";

    public string Path { get; init; } = "";

    public string Name { get; init; } = "";

    /// <summary><c>web</c>, <c>device</c> or <c>other</c>.</summary>
    public string Kind { get; init; } = "";

    public string? Device { get; init; }

    public string? DeviceName { get; init; }

    public int Count { get; init; }

    public long Bytes { get; init; }

    public bool Owned { get; init; }

    public string? Review { get; init; }

    public int Held { get; init; }
}

/// <summary>An import started (<c>POST import</c>), or the open review of the same files (<c>reopened</c>).</summary>
public sealed record MatPhotoImportStarted
{
    public string Token { get; init; } = "";

    public bool Reopened { get; init; }
}

/// <summary>Where an import reads: a folder of a storage or an upload of the web.</summary>
public sealed record MatPhotoImportSourceDto
{
    public string Kind { get; init; } = "storage";

    public string? Storage { get; init; }

    public string? Name { get; init; }

    public string? Path { get; init; }

    public bool Move { get; init; }
}

/// <summary>
/// Where the new albums of an import go: a library and a folder in it ("": its top), <c>yearFolders</c> there into a folder per year (null: a MatPhoto older
/// than 23.12.2026, which makes none).
/// </summary>
public sealed record MatPhotoImportTargetDto
{
    public string? Library { get; init; }

    public string Folder { get; init; } = "";

    public bool? YearFolders { get; init; }
}

/// <summary>An album the files of a done import went into (<c>albums</c>).</summary>
public sealed record MatPhotoImportedAlbumDto
{
    public string? Library { get; init; }

    public string Path { get; init; } = "";
}

/// <summary>An album that exists (the one a group goes into).</summary>
public sealed record MatPhotoAlbumRefDto
{
    public string Id { get; init; } = "";

    public string Library { get; init; } = "";

    public string Path { get; init; } = "";
}

/// <summary>Why a file is in "Aussortieren": the words of the rule, what it does (<c>suggest</c>, <c>reject</c>, <c>discard</c>), whether it was taken back out.</summary>
public sealed record MatPhotoImportRuleDto
{
    public string Reason { get; init; } = "";

    public string Then { get; init; } = "suggest";

    public bool Dismissed { get; init; }
}

/// <summary>A file of an import: <c>fate</c> its own (<c>import</c>, <c>reject</c>, <c>discard</c>, <c>skip</c>) or null (as its group).</summary>
public sealed record MatPhotoImportItemDto
{
    public string Id { get; init; } = "";

    public string FileName { get; init; } = "";

    public string Kind { get; init; } = "photo";

    public DateTime? TakenDate { get; init; }

    public string? City { get; init; }

    public bool Duplicate { get; init; }

    public string State { get; init; } = "";

    public string? Error { get; init; }

    public string? Fate { get; init; }

    public MatPhotoImportRuleDto? Rule { get; init; }

    /// <summary>Null: a MatPhoto older than it (the thumbnail is asked for).</summary>
    public bool? HasThumb { get; init; }
}

/// <summary>An album MatPhoto's import suggests (<c>include</c> false: skipped; <c>fate</c> of its files <c>import</c>, <c>reject</c>, <c>discard</c>).</summary>
public sealed record MatPhotoImportGroupDto
{
    public string Id { get; init; } = "";

    public int Position { get; init; }

    public string Name { get; init; } = "";

    public DateTime? StartDate { get; init; }

    public DateTime? EndDate { get; init; }

    public string? Place { get; init; }

    /// <summary><c>time</c>, <c>place</c>, <c>folder</c>, <c>screenshots</c>, <c>nodate</c>.</summary>
    public string Reason { get; init; } = "time";

    public bool Include { get; init; } = true;

    public MatPhotoAlbumRefDto? ExistingAlbum { get; init; }

    public IReadOnlyList<MatPhotoImportItemDto> Items { get; init; } = [];

    public string? Fate { get; init; }
}

/// <summary>An album a group may go into (of a library the account may change, near the dates of the import).</summary>
public sealed record MatPhotoAlbumChoiceDto
{
    public string Id { get; init; } = "";

    public string Library { get; init; } = "";

    public string Path { get; init; } = "";

    public string Name { get; init; } = "";

    public DateTime? StartDate { get; init; }
}

/// <summary>
/// An import as MatPhoto's review shows it (<c>GET import/{token}</c>). <see cref="Inbox"/>, <see cref="CanSkip"/> and <see cref="Waiting"/> are null from a
/// MatPhoto older than 15.12.2026.
/// </summary>
public sealed record MatPhotoImportDto
{
    public string Token { get; init; } = "";

    /// <summary><c>collecting</c>, <c>analyzing</c>, <c>review</c>, <c>importing</c>, <c>done</c>, <c>failed</c>, <c>cancelled</c>.</summary>
    public string State { get; init; } = "";

    public MatPhotoImportSourceDto Source { get; init; } = new();

    public int Total { get; init; }

    public int Done { get; init; }

    public int Imported { get; init; }

    public int Skipped { get; init; }

    public int Failed { get; init; }

    public string? Message { get; init; }

    public MatPhotoImportTargetDto Target { get; init; } = new();

    public IReadOnlyList<MatPhotoImportGroupDto> Groups { get; init; } = [];

    public IReadOnlyList<MatPhotoAlbumChoiceDto> AlbumChoices { get; init; } = [];

    public IReadOnlyList<MatPhotoImportItemDto> Duplicates { get; init; } = [];

    public IReadOnlyList<MatPhotoImportItemDto> Unreadable { get; init; } = [];

    public bool InPlace { get; init; }

    public int Rejected { get; init; }

    public int Discarded { get; init; }

    public bool? Inbox { get; init; }

    public bool? CanSkip { get; init; }

    public int? Waiting { get; init; }

    /// <summary>Where the files of a done import went (null: a MatPhoto older than 23.12.2026 does not say).</summary>
    public IReadOnlyList<MatPhotoImportedAlbumDto>? Albums { get; init; }
}

/// <summary>The decisions of the review (<c>POST import/{token}/decide</c>): what is left out (or null) stays as it is.</summary>
public sealed record MatPhotoImportDecision(MatPhotoDecisionTarget? Target, IReadOnlyList<MatPhotoDecisionGroup> Groups, IReadOnlyList<MatPhotoDecisionItem> Items, bool Start);

/// <summary>Where the new albums go; <c>yearFolders</c> is left out for a MatPhoto that knows none.</summary>
public sealed record MatPhotoDecisionTarget(string? Library, string? Folder,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? YearFolders = null);

/// <summary>
/// A group decided: <c>name</c> null keeps MatPhoto's; <c>existingAlbum</c> null is a new folder (always sent); <c>fate</c> null keeps it (a skipped group keeps
/// the fate it goes back to).
/// </summary>
public sealed record MatPhotoDecisionGroup(string Id, string? Name, bool Include, string? ExistingAlbum, string? Fate);

/// <summary>A file decided: <c>fate</c> null follows its group; <c>dismissed</c> null leaves "Aussortieren" as it is.</summary>
public sealed record MatPhotoDecisionItem(string Id, string? Fate, bool? Dismissed);

/// <summary>An import of the history (<c>GET import/history</c>).</summary>
public sealed record MatPhotoImportRowDto
{
    public string Token { get; init; } = "";

    /// <summary>The name of the storage the files came from (or the words for an upload of the web) – not the folder.</summary>
    public string Source { get; init; } = "";

    /// <summary>The folder the files came from (<c>Imports/Backup Anna iPhone</c>), when MatPhoto tells it; null from a MatPhoto that does not.</summary>
    public string? Path { get; init; }

    /// <summary>The library the files went into, when MatPhoto tells it; null from a MatPhoto that does not.</summary>
    public string? Library { get; init; }

    public string State { get; init; } = "";

    public int Total { get; init; }

    public int Imported { get; init; }

    public int Skipped { get; init; }

    public int Failed { get; init; }

    public DateTimeOffset CreateDate { get; init; }

    public DateTimeOffset? FinishedDate { get; init; }

    public bool Automatic { get; init; }
}

/// <summary>
/// MatPhoto's API for apps (<c>/api/apps/v1</c>, docs/MATPHOTO-API.md): a device signs in once in the browser (device link, like MatCloud) and gets a token;
/// every call sends it as a bearer token. Errors become <see cref="StorageException"/> with German messages.
/// </summary>
internal sealed class MatPhotoClient : IDisposable
{
    public const string ClientId = "thixphoto"; // the id the servers know this app by (MatPhoto, MatPaper, MatDo, MatBill, MatGate/MatDesk register it): it stays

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
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"MatPhoto/{Infrastructure.AppInfo.BuildNumber}");

            // the language of the program: MatPhoto answers in it when the account has none of its own (the names of places, of the import's albums, its errors)
            client.DefaultRequestHeaders.AcceptLanguage.ParseAdd(Infrastructure.CoreLanguage.IsGerman ? "de" : "en");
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
    /// Downloads a file of a media (<c>original</c>, <c>play</c>, <c>render</c>) to the file <paramref name="target"/> names for the answer (its media type and
    /// <c>X-MatPhoto-Play</c>: <c>original</c> or <c>rendition</c>), streamed to disk through a <c>.part</c> file of its own, renamed at its end (two downloads of
    /// one file never meet); answers that file. Waiting for the headers takes at most <see cref="IdleTimeout"/>, so does every read of the body.
    /// <c>play</c> and <c>render</c> may first answer 202 while MatPhoto prepares the file – and 503 <c>{ state: "unavailable" }</c> while its storage cannot be
    /// reached: then it asks again after <c>Retry-After</c>, reporting the progress, and gives up after 2 minutes in which neither the progress, the phase nor
    /// the place in the queue changed. 422: MatPhoto could not make it (a <see cref="BusinessException"/> with its message).
    /// </summary>
    public async Task<string> DownloadAsync(string library, string mediaId, string kind, Func<DownloadAnswer, string> target, IProgress<WorkProgress>? progress,
        CancellationToken cancellationToken)
    {
        var last = (State: "", At: DateTime.UtcNow);
        while (true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, FileAddress(library, mediaId, kind));
            using var response = await SendWithinIdleAsync(_streaming, request, cancellationToken);
            if (response.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.ServiceUnavailable)
            {
                // the state of the preparation: what counts as progress is any change of it
                var (state, percent) = await PreparationAsync(response, cancellationToken);
                if (state != last.State)
                {
                    last = (state, DateTime.UtcNow);
                }
                else if (DateTime.UtcNow - last.At > PreparationPatience)
                {
                    throw new StorageException(StorageErrorKind.Unknown, response.StatusCode == HttpStatusCode.ServiceUnavailable
                        ? T("MatPhoto kommt gerade nicht an das Video – später noch einmal versuchen.", "MatPhoto can’t get to the video right now – try again later.")
                        : T("MatPhoto wird mit dem Video nicht fertig – später noch einmal versuchen.", "MatPhoto can’t finish the video – try again later."));
                }

                progress?.Report(new WorkProgress(percent, 100, kind));
                var wait = response.Headers.RetryAfter?.Delta
                    ?? (response.Headers.RetryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : TimeSpan.FromSeconds(2));
                await Task.Delay(wait < TimeSpan.Zero ? TimeSpan.Zero : wait > TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : wait, cancellationToken);
                continue;
            }

            if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
            {
                var message = T("MatPhoto kann dieses Video nicht umwandeln.", "MatPhoto can’t convert this video.");
                try
                {
                    var error = await response.Content.ReadFromJsonAsync<JsonElement>(Json, cancellationToken);
                    if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var text) && text.ValueKind == JsonValueKind.String
                        && text.GetString() is { Length: > 0 } said)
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
            var played = response.Headers.TryGetValues(PlayHeader, out var values) ? values.FirstOrDefault()?.Trim().ToLowerInvariant() : null;
            var file = target(new DownloadAnswer(response.Content.Headers.ContentType?.MediaType, played));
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
                            throw new StorageException(StorageErrorKind.Unreachable, T("MatPhoto sendet nicht weiter.", "MatPhoto stopped sending."));
                        }
                        catch (Exception ex) when (ex is HttpRequestException or IOException)
                        {
                            throw new StorageException(StorageErrorKind.Unreachable, F("MatPhoto hat die Verbindung verloren ({0}).", "MatPhoto lost the connection ({0}).", ex.Message), ex);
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

                    if (length is { } expected && done != expected)
                    {
                        throw new StorageException(StorageErrorKind.Unreachable, F("MatPhoto hat das Video nach {0} von {1} Bytes abgebrochen.", "MatPhoto stopped the video after {0} of {1} bytes.", done, expected));
                    }
                }

                FileSwap.Replace(part, file);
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

    /// <summary>The header of an answer of <c>play</c> that says what came: <c>original</c> or <c>rendition</c>.</summary>
    public const string PlayHeader = "X-MatPhoto-Play";

    /// <summary>How long a preparation may stand still (neither its progress, its phase nor its place in the queue changing) before MatPhoto gives up.</summary>
    internal static TimeSpan PreparationPatience { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Sends a request and waits for the headers of its answer at most <see cref="IdleTimeout"/> (a server that hangs never holds the caller): a timeout and a
    /// connection that cannot be made become a <see cref="StorageException"/>.
    /// </summary>
    internal static async Task<HttpResponseMessage> SendWithinIdleAsync(HttpClient client, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        idle.CancelAfter(IdleTimeout);
        try
        {
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new StorageException(StorageErrorKind.Unreachable, T("MatPhoto antwortet nicht.", "MatPhoto does not answer."), ex);
        }
        catch (HttpRequestException ex)
        {
            throw new StorageException(StorageErrorKind.Unreachable, F("MatPhoto ist nicht erreichbar ({0}).", "MatPhoto cannot be reached ({0}).", ex.Message), ex);
        }
    }

    /// <summary>What a 202 or 503 says of the preparation: its state as text (phase, progress, queue, state) and its progress in percent.</summary>
    private static async Task<(string State, int Percent)> PreparationAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        idle.CancelAfter(IdleTimeout);
        try
        {
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json, idle.Token);
            if (body.ValueKind != JsonValueKind.Object)
            {
                return ("", 0);
            }

            string Text(string name) => body.TryGetProperty(name, out var value) ? value.ToString() : "";
            var percent = body.TryGetProperty("progress", out var progress) && progress.TryGetInt32(out var number) ? Math.Clamp(number, 0, 100) : 0;
            return ($"{Text("state")}|{Text("phase")}|{Text("progress")}|{Text("queue")}", percent);
        }
        catch (Exception ex) when (ex is JsonException or OperationCanceledException or HttpRequestException or IOException && !cancellationToken.IsCancellationRequested)
        {
            return ("", 0);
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
    /// <paramref name="keepDuplicate"/>: <c>duplicates=keep</c>, the file is written even when MatPhoto has its content already. <paramref name="name"/>: the name it
    /// gets there (null: its own).
    /// </summary>
    public async Task<MatPhotoUpload> UploadAsync(string library, string albumPath, string filePath, string? sidecarPath, bool keepDuplicate, CancellationToken cancellationToken, string? name = null)
    {
        await using var stream = File.OpenRead(filePath);
        await using var sidecar = sidecarPath is null ? null : File.OpenRead(sidecarPath);
        using var content = new MultipartFormDataContent
        {
            { new StringContent(albumPath), "albumPath" },
            { new StringContent(File.GetLastWriteTimeUtc(filePath).ToString("O")), "modified" },
            { new StringContent(keepDuplicate ? "keep" : "skip"), "duplicates" },
            { new StreamContent(stream), "file", name ?? Path.GetFileName(filePath) },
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

    /// <summary>How long MatPhoto may take for a picture another program made of a photo (a PNG of a full-size photo over a slow line).</summary>
    private static readonly TimeSpan EditedPatience = TimeSpan.FromMinutes(20);

    /// <summary>
    /// A finished picture of a photo (JPEG or PNG, the raw bytes as the body): MatPhoto names the copy, puts it beside the original and takes over its facts –
    /// or, with <paramref name="copy"/>, puts it in the place of that copy. Answers the copy; null from a MatPhoto older than the call (404 or 405, 401 without JSON). A photo that is
    /// gone is a <see cref="StorageException"/> with <see cref="StorageException.IsAnswered"/>.
    /// </summary>
    public async Task<MatPhotoMediaDto?> PostEditedAsync(string library, string mediaId, string? copy, byte[] picture, bool isPng, CancellationToken cancellationToken)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(EditedPatience);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"libraries/{Esc(library)}/media/{Esc(mediaId)}/edited{(copy is null ? "" : $"?copy={Esc(copy)}")}")
        {
            Content = new ByteArrayContent(picture) { Headers = { ContentType = new(isPng ? "image/png" : "image/jpeg") } },
        };
        try
        {
            using var response = await _streaming.SendAsync(request, patience.Token);
            var json = response.Content.Headers.ContentType?.MediaType?.EndsWith("json", StringComparison.OrdinalIgnoreCase) == true;
            if (!json && (response.IsSuccessStatusCode || response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.Unauthorized))
            {
                return null;
            }

            await EnsureSuccessAsync(response, patience.Token);
            return await response.Content.ReadFromJsonAsync<MatPhotoMediaDto>(Json, patience.Token) is { Id.Length: > 0 } media ? media : null;
        }
        catch (HttpRequestException exception)
        {
            throw new StorageException(StorageErrorKind.Unreachable, F("MatPhoto ist nicht erreichbar ({0}).", "MatPhoto cannot be reached ({0}).", exception.Message), exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new StorageException(StorageErrorKind.Unreachable, T("MatPhoto antwortet nicht.", "MatPhoto does not answer."), exception);
        }
    }

    public Task<IReadOnlyList<MatPhotoCollectionDto>> GetCollectionsAsync(string library, CancellationToken cancellationToken) =>
        SendAsync<IReadOnlyList<MatPhotoCollectionDto>>(HttpMethod.Get, $"libraries/{Esc(library)}/collections", null, cancellationToken);

    public Task PutCollectionAsync(string library, MatPhotoCollectionDto collection, CancellationToken cancellationToken) =>
        SendAsync<JsonElement>(HttpMethod.Put, $"libraries/{Esc(library)}/collections/{Esc(collection.Id)}", collection, cancellationToken);

    public Task DeleteCollectionAsync(string library, string id, CancellationToken cancellationToken) =>
        SendAsync<JsonElement>(HttpMethod.Delete, $"libraries/{Esc(library)}/collections/{Esc(id)}", null, cancellationToken);

    // ---- The import MatPhoto runs ------------------------------------------------------------------------------------

    /// <summary>What waits for the account in the import folders of the libraries it may import into (every library: the caller picks its own).</summary>
    public Task<IReadOnlyList<MatPhotoWaitingDto>> GetWaitingImportsAsync(CancellationToken cancellationToken) =>
        SendAsync<IReadOnlyList<MatPhotoWaitingDto>>(HttpMethod.Get, "import/waiting", null, cancellationToken);

    /// <summary>Starts the import of a folder of a storage (a folder of a library's import folder is sorted within it) – or answers the open review of it.</summary>
    public Task<MatPhotoImportStarted> StartImportAsync(string storage, string path, bool move, CancellationToken cancellationToken) =>
        SendAsync<MatPhotoImportStarted>(HttpMethod.Post, "import", new { storage, path, move }, cancellationToken);

    public Task<MatPhotoImportDto> GetImportAsync(string token, CancellationToken cancellationToken) =>
        SendAsync<MatPhotoImportDto>(HttpMethod.Get, $"import/{Esc(token)}", null, cancellationToken);

    /// <summary>
    /// The thumbnail (<c>thumb</c>) or the preview (<c>preview</c>) of a file of an import; null when MatPhoto has none (its own 404). A bare 404 (an older
    /// MatPhoto without the preview) is a <see cref="StorageException"/> with <see cref="StorageException.IsNotFound"/> and not <see cref="StorageException.IsAnswered"/>.
    /// </summary>
    public async Task<byte[]?> GetImportPictureAsync(string token, string item, string kind, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"import/{Esc(token)}/items/{Esc(item)}/{kind}");
        using var response = await SendRequestAsync(request, cancellationToken);
        try
        {
            await EnsureSuccessAsync(response, cancellationToken);
        }
        catch (StorageException ex) when (ex.IsNotFound && ex.IsAnswered)
        {
            return null;
        }

        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    /// <summary>The decisions of the review (<c>start</c>: the import runs); answers the import. A refusal on its field is a <see cref="BusinessException"/>; nothing is saved then.</summary>
    public Task<MatPhotoImportDto> DecideImportAsync(string token, MatPhotoImportDecision decision, CancellationToken cancellationToken) =>
        SendAsync<MatPhotoImportDto>(HttpMethod.Post, $"import/{Esc(token)}/decide", decision, cancellationToken);

    /// <summary>Files into a group – or (<paramref name="group"/> null) into a new group of them, named <paramref name="name"/> or as the analysis names them.</summary>
    public Task<MatPhotoImportDto> MoveImportItemsAsync(string token, IReadOnlyList<string> items, string? group, string? name, CancellationToken cancellationToken) =>
        SendAsync<MatPhotoImportDto>(HttpMethod.Post, $"import/{Esc(token)}/move", new { items, group, name }, cancellationToken);

    /// <summary>Every file of <paramref name="group"/> into <paramref name="into"/>; the first group is gone.</summary>
    public Task<MatPhotoImportDto> MergeImportGroupsAsync(string token, string group, string into, CancellationToken cancellationToken) =>
        SendAsync<MatPhotoImportDto>(HttpMethod.Post, $"import/{Esc(token)}/merge", new { group, into }, cancellationToken);

    /// <summary>Cancels an import that does not run (the files of an import folder wait again); a running or done one is a conflict.</summary>
    public Task CancelImportAsync(string token, CancellationToken cancellationToken) =>
        SendAsync<JsonElement>(HttpMethod.Post, $"import/{Esc(token)}/cancel", new { }, cancellationToken);

    /// <summary>The imports of the account, newest first.</summary>
    public Task<IReadOnlyList<MatPhotoImportRowDto>> GetImportHistoryAsync(CancellationToken cancellationToken) =>
        SendAsync<IReadOnlyList<MatPhotoImportRowDto>>(HttpMethod.Get, "import/history", null, cancellationToken);

    public void Dispose()
    {
        _http.Dispose();
        _streaming.Dispose();
    }

    // ---- Plumbing --------------------------------------------------------------------------------------------------

    /// <summary>The rules of the inbox of a library: <c>{ "version", "rules", "custom", "canChange" }</c> (MatPhoto's docs/APP-API.md).</summary>
    public Task<JsonElement> GetInboxRulesAsync(string library, CancellationToken cancellationToken) =>
        SendAsync<JsonElement>(HttpMethod.Get, $"libraries/{Esc(library)}/inbox-rules", null, cancellationToken);

    /// <summary>Saves them: <paramref name="body"/> is <c>{ "rules": [...] | null }</c>; a refusal is a <see cref="BusinessException"/> on its field.</summary>
    public Task<JsonElement> PutInboxRulesAsync(string library, string body, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(body);
        return SendAsync<JsonElement>(HttpMethod.Put, $"libraries/{Esc(library)}/inbox-rules", document.RootElement.Clone(), cancellationToken);
    }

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

            throw new StorageException(StorageErrorKind.Unknown, Infrastructure.CoreLanguage.T("MatPhoto hat unerwartet geantwortet (ist es eine MatPhoto-Version mit der API für Apps?).", "MatPhoto answered unexpectedly (is it a MatPhoto version with the API for apps?)."), ex);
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
            throw new StorageException(StorageErrorKind.Unreachable, F("MatPhoto ist nicht erreichbar ({0}).", "MatPhoto cannot be reached ({0}).", ex.Message), ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new StorageException(StorageErrorKind.Unreachable, T("MatPhoto antwortet nicht.", "MatPhoto does not answer."), ex);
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
        var answered = false;
        try
        {
            detail = await response.Content.ReadAsStringAsync(cancellationToken);
            if (detail.TrimStart().StartsWith('{') && JsonDocument.Parse(detail).RootElement is var root && root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("message", out var message))
            {
                field = root.TryGetProperty("field", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString() : null;
                answered = true;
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
            HttpStatusCode.Unauthorized => new StorageException(StorageErrorKind.Authentication, T("Die Anmeldung bei MatPhoto ist abgelaufen. Bitte neu anmelden.", "The sign-in to MatPhoto has expired. Please sign in again.")),
            HttpStatusCode.Forbidden => new StorageException(StorageErrorKind.AccessDenied, T("MatPhoto erlaubt das nicht", "MatPhoto does not allow that") + (detail.Length > 0 ? $": {detail}" : ".")),
            HttpStatusCode.NotFound => new StorageException(StorageErrorKind.Unreachable,
                T("MatPhoto kennt das nicht (oder hat noch keine API für Apps – MatPhoto aktualisieren).", "MatPhoto does not know that (or has no API for apps yet – update MatPhoto).")) { IsNotFound = true, IsAnswered = answered },
            HttpStatusCode.BadRequest when detail.Length > 0 => new BusinessException(detail, field),
            HttpStatusCode.RequestEntityTooLarge => new BusinessException(T("Die Datei ist größer, als MatPhoto annimmt (Einstellung von MatPhoto).", "The file is larger than MatPhoto accepts (a setting of MatPhoto).")),
            HttpStatusCode.Conflict => new BusinessException(detail.Length > 0 ? detail : T("Das wurde inzwischen in MatPhoto geändert.", "That was changed in MatPhoto meanwhile.")),
            _ => new StorageException(StorageErrorKind.Unknown, F("MatPhoto meldet einen Fehler ({0})", "MatPhoto reports an error ({0})", (int)response.StatusCode) + (detail.Length > 0 ? $": {detail}" : ".")),
        };
    }

    private static string Esc(string value) => Uri.EscapeDataString(value);
}

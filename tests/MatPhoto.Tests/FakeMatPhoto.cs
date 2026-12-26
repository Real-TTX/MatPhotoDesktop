using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SkiaSharp;
using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Sources;

namespace MatPhoto.Tests;

/// <summary>
/// MatPhoto as MatPhoto expects it (docs/MATPHOTO-API.md) in memory: the sign-in of a device with a code, one library with photos (one by one too), the
/// change feed, marks and development, whether it could read a development (<c>developRead</c>), the version of the pictures and a picture it could not
/// develop (<c>X-MatPhoto-Picture: undeveloped</c>), albums, moving, the trash and collections. A person "confirms" the code with <see cref="Approve"/>;
/// another device changes a photo with <see cref="ChangeFromElsewhere"/>. Videos (<see cref="AddVideo"/>): their original with single ranges and <c>HEAD</c>,
/// <c>video</c> in the answers (none from a MatPhoto older than the video API: <see cref="VideoApi"/>), <c>PUT …/video</c> with MatPhoto's rules, <c>play</c>
/// and <c>render</c> – 202 while they are prepared, 422 when they fail.
/// </summary>
internal sealed partial class FakeMatPhoto : HttpMessageHandler
{
    public const string Token = "matphoto-token";
    public const string LibraryId = "7";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly Lock _gate = new();
    private readonly Dictionary<string, MatPhotoMediaDto> _media = [];
    private readonly Dictionary<string, (MatPhotoMediaDto Media, DateTimeOffset Deleted)> _trash = [];
    private readonly Dictionary<string, MatPhotoCollectionDto> _collections = [];
    private readonly HashSet<string> _albums = ["2024/2024.07.14 Sommer am See", "2025/2025.05.03 Wanderung im Harz"];

    /// <summary>The revision of the last change of each album (made, renamed, moved, filled): the change feed names the albums changed since a revision.</summary>
    private readonly Dictionary<string, long> _albumChangedAt = [];
    private readonly Dictionary<string, long> _changedAt = [];

    /// <summary>The development in the sidecar of each photo – the truth; the record (<see cref="Media"/>) says none for one that develops nothing, as MatPhoto.</summary>
    private readonly Dictionary<string, DevelopSettings> _sidecars = [];

    /// <summary>How often the server rendered each photo anew (its engine changed): part of the version of its pictures.</summary>
    private readonly Dictionary<string, int> _rendered = [];
    /// <summary>The photos whose sidecar the server cannot read now: it answers what its record has, with <c>developRead</c> false.</summary>
    private readonly HashSet<string> _unreadable = [];

    /// <summary>The photos whose pictures the server cannot develop now: it sends them undeveloped, marked so.</summary>
    private readonly HashSet<string> _undeveloped = [];
    /// <summary>The bytes of the originals of videos.</summary>
    private readonly Dictionary<string, byte[]> _files = [];

    /// <summary>The <c>video</c> of each video as the server keeps it (answered only while <see cref="VideoApi"/>).</summary>
    private readonly Dictionary<string, MatPhotoVideoDto> _videos = [];

    /// <summary>How often <c>play</c> / <c>render</c> of a video still answer 202 before the file.</summary>
    private readonly Dictionary<string, int> _preparing = [];
    private readonly bool _tellsPictureVersion;
    private readonly bool _tellsDevelopRead;
    private bool _approved;
    private long _revision = 1;

    /// <param name="tellsPictureVersion">False: a MatPhoto older than <c>pictureVersion</c> in its answers.</param>
    /// <param name="tellsDevelopRead">False: a MatPhoto older than <c>developRead</c> in its answers.</param>
    public FakeMatPhoto(bool tellsPictureVersion = true, bool tellsDevelopRead = true)
    {
        _tellsPictureVersion = tellsPictureVersion;
        _tellsDevelopRead = tellsDevelopRead;
        Add("1", "2024/2024.07.14 Sommer am See", "IMG_2041.JPG", new DateTime(2024, 7, 14, 10, 12, 5), 4);
        Add("2", "2024/2024.07.14 Sommer am See", "IMG_2047.JPG", new DateTime(2024, 7, 14, 12, 40, 31), 5);
        Add("3", "2025/2025.05.03 Wanderung im Harz", "P1050101.JPG", new DateTime(2025, 5, 3, 9, 1, 0), 0);
    }

    /// <summary>The change feed says whether any album changed (<c>albumsChanged</c>); false: an older MatPhoto, which does not.</summary>
    public bool TellsAlbumsChanged { get; set; }

    private long _albumGoneAt;

    /// <summary>Photos MatPhoto cannot move or trash now: the others of a request go, then it answers only this error.</summary>
    public HashSet<string> Stuck { get; } = [];

    /// <summary>Photos moved, the answer is not out yet (a test stops the move here).</summary>
    public Action? MediaMoved { get; set; }

    private HttpResponseMessage? StuckAnswer(JsonElement request) =>
        request.GetProperty("ids").EnumerateArray().Select(id => id.GetString()!).FirstOrDefault(Stuck.Contains) is not { } stuck ? null
            : new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = JsonContent.Create(new { message = $"{_media[stuck].FileName}: Die Datei ist gesperrt.", field = (string?)null }, options: Json),
            };

    /// <summary>The requests MatPhoto made ("PUT .../media/1/marks").</summary>
    public List<string> Requests { get; } = [];

    /// <summary>The languages the requests asked for (<c>Accept-Language</c>; empty: none).</summary>
    public HashSet<string> Languages { get; } = [];

    /// <summary>The requests so far, read while others may still come in (a copy).</summary>
    public IReadOnlyList<string> RequestsNow
    {
        get
        {
            lock (_gate)
            {
                return [.. Requests];
            }
        }
    }

    /// <summary>The albums renamed or moved with <c>albums/rename</c> (path, new path), as asked.</summary>
    public List<(string Path, string NewPath)> Renames { get; } = [];

    /// <summary>The albums the server has now (also the empty ones).</summary>
    public IReadOnlyList<string> AlbumPaths
    {
        get
        {
            lock (_gate)
            {
                return [.. _albums.Order(StringComparer.Ordinal)];
            }
        }
    }

    public bool CanWrite { get; set; } = true;

    /// <summary>"Abgelehnte nach … Tagen in den Papierkorb" of the library (<c>rejectedTrashDays</c> of <c>GET libraries</c>; null: a MatPhoto older than it).</summary>
    public int? RejectedTrashDays { get; set; }

    /// <summary>False: a MatPhoto older than <c>marks.rejectedAt</c> – it keeps no moment of a rejection and sends none.</summary>
    public bool TellsRejectedAt { get; set; } = true;

    /// <summary>The bodies of <c>PUT …/marks</c> as MatPhoto sent them.</summary>
    public List<string> MarksBodies { get; } = [];

    /// <summary>False: a MatPhoto older than the tools beyond Lightroom's basic panel – it ignores what it does not know and keeps the rest.</summary>
    public bool KnowsEveryTool { get; set; } = true;

    /// <summary>False: a MatPhoto before its PUT develop merged – it takes the body as the whole development (what the body leaves out is 0).</summary>
    public bool Merges { get; set; } = true;

    /// <summary>The bodies of PUT develop, as sent.</summary>
    public List<JsonObject> DevelopBodies { get; } = [];

    /// <summary>
    /// Null: <c>GET …/media/{id}</c> answers the photo (its sidecar read first when its record is outdated). Else a MatPhoto older than that call, which answers
    /// this status without JSON (404, or 401 from the sign-in of its pages).
    /// </summary>
    public HttpStatusCode? WithoutOnePhoto { get; set; }

    /// <summary>
    /// Not null: <c>GET …/media/{id}</c> takes its answer, says so (<see cref="OnePhotoTaken"/>), then waits for this before it sends it (something happens
    /// while it is under way).
    /// </summary>
    public TaskCompletionSource? HoldOnePhoto { get; set; }

    /// <summary>Set when a held <c>GET …/media/{id}</c> took its answer.</summary>
    public TaskCompletionSource? OnePhotoTaken { get; set; }

    /// <summary>False: a MatPhoto that knows no <c>sidecar</c> in an upload (it skips it as a second file) and writes every file again (no duplicate check).</summary>
    public bool KnowsUploadExtras { get; set; } = true;

    /// <summary>
    /// Null: <c>POST …/media/{id}/edited</c> takes the picture of an editor. Else a MatPhoto older than that call, which answers this status without JSON (404, or
    /// 401 from the sign-in of its pages).
    /// </summary>
    public HttpStatusCode? WithoutEdited { get; set; }

    /// <summary>The pictures that came through <c>…/edited</c>: the photo, the copy that was named, the type and the bytes.</summary>
    public List<(string Id, string? Copy, string? Type, byte[] Picture)> Edited { get; } = [];

    /// <summary>The copies <c>…/edited</c> made (their original), for the next picture of the same photo.</summary>
    private readonly Dictionary<string, string> _copyOf = [];

    /// <summary>The rules of the inbox of the library as MatPhoto keeps them (null: none of its own – the default is answered).</summary>
    public IReadOnlyList<InboxRule>? InboxRules { get; set; }

    /// <summary>False: an older MatPhoto without <c>libraries/{id}/inbox-rules</c> (a bare 404).</summary>
    public bool KnowsInboxRules { get; set; } = true;

    /// <summary>The uploads as they came: file name, album path, <c>duplicates</c>, whether a sidecar came along.</summary>
    public List<(string FileName, string AlbumPath, string Duplicates, bool Sidecar)> Uploads { get; } = [];

    /// <summary>True: the server cannot be reached (every request fails as a connection that cannot be made).</summary>
    public bool IsDown { get; set; }

    /// <summary>False: a MatPhoto older than the video API – no <c>video</c> and no <c>durationMs</c> in its answers, <c>PUT …/video</c>, <c>play</c> and <c>render</c> 404.</summary>
    public bool VideoApi { get; set; } = true;

    /// <summary>The bodies of PUT video, as sent.</summary>
    public List<JsonObject> VideoBodies { get; } = [];

    /// <summary>The ranges asked of originals (<c>bytes=N-</c>: N, null without a range), HEAD not counted.</summary>
    public List<long?> Ranges { get; } = [];

    /// <summary>Requests that came without the token.</summary>
    public int WithoutToken { get; private set; }

    /// <summary>How many times <c>play</c> and <c>render</c> answer 202 before the file (per video, counted down).</summary>
    public int PrepareRounds { get; set; }

    /// <summary>True: the rendition fails (<c>play</c> and <c>render</c> answer 422).</summary>
    public bool RenditionFails { get; set; }

    /// <summary>How many times <c>play</c> and <c>render</c> first answer 503 <c>{ state: "unavailable" }</c> (the storage cannot be reached a moment).</summary>
    public int UnavailableRounds { get; set; }

    /// <summary>True: a 202 keeps its progress at 0 (a long queue); <see cref="QueueMoves"/> says whether its place in the queue changes.</summary>
    public bool ProgressStands { get; set; }

    /// <summary>With <see cref="ProgressStands"/>: the place in the queue goes down each time (else it stays).</summary>
    public bool QueueMoves { get; set; }

    /// <summary>How long a 202 or 503 takes to come.</summary>
    public TimeSpan PrepareDelay { get; set; }

    /// <summary>Not null: <c>original</c>, <c>play</c> and their HEAD wait for this before any header comes (a server that hangs).</summary>
    public TaskCompletionSource? HoldFiles { get; set; }

    /// <summary>Removes a media as another device does (no trace in the trash).</summary>
    public void RemoveFromElsewhere(string id)
    {
        lock (_gate)
        {
            _media.Remove(id);
            _changedAt[id] = ++_revision;
        }
    }

    /// <summary>A video with these bytes as its original and the facts of <paramref name="video"/>.</summary>
    public void AddVideo(string id, string album, string name, byte[] original, MatPhotoVideoDto video)
    {
        lock (_gate)
        {
            _files[id] = original;
            _videos[id] = video;
            _albums.Add(album);
            Store(new MatPhotoMediaDto
            {
                Id = id,
                AlbumPath = album,
                FileName = name,
                Kind = "video",
                Size = original.Length,
                Modified = new DateTimeOffset(2024, 6, 1, 10, 0, 0, TimeSpan.Zero),
                TakenDate = new DateTime(2024, 6, 1, 10, 0, 0),
                Width = video.Width ?? 0,
                Height = video.Height ?? 0,
                Marks = Marks(0),
                Version = "v1",
            });
        }
    }

    /// <summary>The <c>video</c> the server keeps for a video.</summary>
    public MatPhotoVideoDto Video(string id)
    {
        lock (_gate)
        {
            return _videos[id];
        }
    }

    /// <summary>Another device edits a video.</summary>
    public void EditFromElsewhere(string id, Func<MatPhotoVideoDto, MatPhotoVideoDto> change)
    {
        lock (_gate)
        {
            _videos[id] = change(_videos[id]);
            Store(_media[id] with { Version = Guid.NewGuid().ToString("N") });
        }
    }

    public MatPhotoMediaDto Media(string id)
    {
        lock (_gate)
        {
            return _media[id];
        }
    }

    /// <summary>The development the sidecar of a photo has.</summary>
    public DevelopSettings Sidecar(string id)
    {
        lock (_gate)
        {
            return _sidecars.GetValueOrDefault(id, DevelopSettings.Default);
        }
    }

    /// <summary>
    /// The sidecar of a photo has <paramref name="sidecar"/>, the record still <paramref name="record"/>: a MatPhoto updated to read more of a sidecar before its
    /// next scan read it again. Its answer to marks and to <c>GET …/media/{id}</c> reads the sidecar.
    /// </summary>
    public void Stale(string id, DevelopSettings sidecar, DevelopSettings record)
    {
        lock (_gate)
        {
            _sidecars[id] = sidecar;
            Store(_media[id] with { Develop = Answer(record), Version = Guid.NewGuid().ToString("N") });
        }
    }

    public void Approve() => _approved = true;

    /// <summary>
    /// The server cannot read the sidecar of a photo now (a lock, an I/O error, no permission) – or can again: meanwhile its answers carry what its record has,
    /// with <c>developRead</c> false, and a change of the photo fails.
    /// </summary>
    public void CannotRead(string id, bool cannot = true)
    {
        lock (_gate)
        {
            if (cannot)
            {
                _unreadable.Add(id);
            }
            else
            {
                _unreadable.Remove(id);
            }

            _media[id] = _media[id] with { DevelopRead = Told(id) };
        }
    }

    /// <summary>The server cannot develop the pictures of a photo now (the original cannot be read): it sends them undeveloped, marked so – or can again.</summary>
    public void CannotDevelop(string id, bool cannot = true)
    {
        lock (_gate)
        {
            if (cannot)
            {
                _undeveloped.Add(id);
            }
            else
            {
                _undeveloped.Remove(id);
            }
        }
    }

    /// <summary>Another device of the same account rates a photo.</summary>
    public void ChangeFromElsewhere(string id, int rating)
    {
        lock (_gate)
        {
            var media = _media[id];
            Store(media with { Marks = (media.Marks ?? Marks(0)) with { Rating = rating }, Version = Guid.NewGuid().ToString("N") });
        }
    }

    /// <summary>Another device rejects a photo (MatPhoto keeps the moment it says; null: a reject without it, as Lightroom's).</summary>
    public void RejectFromElsewhere(string id, string? rejectedAt)
    {
        lock (_gate)
        {
            var media = _media[id];
            Store(media with { Marks = (media.Marks ?? Marks(0)) with { Flag = "reject", RejectedAt = rejectedAt }, Version = Guid.NewGuid().ToString("N") });
        }
    }

    /// <summary>A person names faces in MatPhoto (or MatPhoto on the NAS): the sidecar of the photo has these regions now.</summary>
    public void NameFromElsewhere(string id, IReadOnlyList<FaceRegion> faces)
    {
        lock (_gate)
        {
            var media = _media[id];
            Store(media with { Marks = (media.Marks ?? Marks(0)) with { Faces = faces }, Version = Guid.NewGuid().ToString("N") });
        }
    }

    /// <summary>Another device moves a photo into another album, or renames it (it keeps its id on the server).</summary>
    public void MoveFromElsewhere(string id, string albumPath, string? fileName = null)
    {
        lock (_gate)
        {
            var media = _media[id];
            Store(media with { AlbumPath = albumPath, FileName = fileName ?? media.FileName, Version = Guid.NewGuid().ToString("N") });
        }
    }

    /// <summary>
    /// The server renders a photo anew (its engine changed): the photo gets a new version of its pictures and is in the change feed, its development stays.
    /// </summary>
    public void Rerender(string id)
    {
        lock (_gate)
        {
            _rendered[id] = _rendered.GetValueOrDefault(id) + 1;
            Store(_media[id] with { Version = Guid.NewGuid().ToString("N") });
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath["/api/apps/v1/".Length..];
        var parts = path.Split('/').Select(Uri.UnescapeDataString).ToArray();
        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
        lock (_gate)
        {
            Requests.Add($"{request.Method} {path}");
            Languages.Add(request.Headers.AcceptLanguage.ToString());
        }

        if (IsDown)
        {
            throw new HttpRequestException("Es konnte keine Verbindung hergestellt werden.");
        }

        if (parts[0] == "device")
        {
            return parts[1] == "start"
                ? Ok(new MatPhotoDeviceStart("device-code", "WXYZ-1234", "https://photo.example.com/apps/link?code=WXYZ-1234", 1, 120))
                : _approved ? Ok(new MatPhotoDeviceToken(Token, "anna@example.com")) : new HttpResponseMessage(HttpStatusCode.PreconditionRequired);
        }

        if (request.Headers.Authorization?.Parameter != Token)
        {
            lock (_gate)
            {
                WithoutToken++;
            }

            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        if (parts is ["libraries"])
        {
            return Ok(new[] { new MatPhotoLibraryDto(LibraryId, "Familie", _media.Count, CanWrite, "yyyy.MM.dd", RejectedTrashDays) });
        }

        if (parts[0] == "import")
        {
            var importBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            if (HoldImportEdit is { } held && parts is [_, _, "move" or "merge"])
            {
                // MatPhoto answers a move or a merge later (a slow connection): what the app does meanwhile is seen
                ImportEditTaken?.TrySetResult();
                await held.Task.WaitAsync(cancellationToken);
            }

            return ImportRequest(request.Method, parts[1..], importBody);
        }

        if (parts[2..] is ["inbox-rules"])
        {
            if (!KnowsInboxRules)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (request.Method == HttpMethod.Put)
            {
                if (!CanWrite)
                {
                    return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new { message = "Du darfst die Regeln dieser Bibliothek nicht ändern.", field = (string?)null }, options: Json) };
                }

                using var rulesBody = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                if (rulesBody.RootElement.GetProperty("rules").ValueKind == JsonValueKind.Null)
                {
                    InboxRules = null;
                }
                else
                {
                    var (rules, error, field) = Core.Files.InboxRules.Parse(rulesBody.RootElement);
                    if (rules is null)
                    {
                        return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { message = error, field }, options: Json) };
                    }

                    InboxRules = rules;
                }
            }

            using var answer = JsonDocument.Parse(Core.Files.InboxRules.ToJson(InboxRules ?? Core.Files.InboxRules.Default));
            return Ok(new { version = 1, rules = answer.RootElement.GetProperty("rules").Clone(), custom = InboxRules is not null, canChange = CanWrite });
        }

        if (parts[2..] is ["media"] && request.Method == HttpMethod.Post && request.Content is MultipartFormDataContent upload)
        {
            return await UploadAsync(upload, cancellationToken);
        }

        if (parts[2..] is ["media", var edited, "edited"] && request.Method == HttpMethod.Post)
        {
            return WithoutEdited is { } unknown
                ? new HttpResponseMessage(unknown) { Content = new StringContent("<html><body>Error</body></html>", System.Text.Encoding.UTF8, "text/html") }
                : TakeEdited(edited, query["copy"], request.Content!.Headers.ContentType?.MediaType, await request.Content.ReadAsByteArrayAsync(cancellationToken));
        }

        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        if (HoldFiles is { } holdFiles && parts.Length > 4 && parts[2] == "media" && parts[4] is "original" or "play" or "render")
        {
            await holdFiles.Task.WaitAsync(cancellationToken);
        }

        if (PrepareDelay > TimeSpan.Zero && parts.Length > 4 && parts[2] == "media" && parts[4] is "play" or "render")
        {
            await Task.Delay(PrepareDelay, cancellationToken);
        }

        if (parts[2..] is ["media", var one] && request.Method == HttpMethod.Get)
        {
            // the answer is taken now; a hold sends it later (the photo may be moved or trashed meanwhile)
            var answer = OnePhoto(one);
            if (HoldOnePhoto is { } hold)
            {
                OnePhotoTaken?.TrySetResult();
                await hold.Task.WaitAsync(cancellationToken);
            }

            return answer;
        }

        lock (_gate)
        {
            switch (parts[2..])
            {
                case ["media"] when request.Method == HttpMethod.Get:
                    return Ok(new MatPhotoMediaPage([.. _media.Values.OrderBy(media => media.Id)], null, _revision));
                case ["changes"]:
                {
                    ScanAfterRun(answered: true);
                    var since = long.Parse(query["since"]!);
                    var items = _media.Values.Where(media => _changedAt.GetValueOrDefault(media.Id) > since).ToList();
                    var deleted = _changedAt.Where(entry => entry.Value > since && !_media.ContainsKey(entry.Key)).Select(entry => entry.Key).ToList();
                    var albums = _albums.Where(album => _albumChangedAt.GetValueOrDefault(album) > since).Order(StringComparer.Ordinal).ToList();
                    return Ok(new MatPhotoChanges(items, deleted, albums, _revision, false, TellsAlbumsChanged ? albums.Count > 0 || _albumGoneAt > since : null));
                }

                case ["albums"] when request.Method == HttpMethod.Get:
                    return Ok(_albums.Select(album => new MatPhotoAlbumDto(album, _media.Values.Count(media => media.AlbumPath == album))).ToList());
                case ["albums"]:
                {
                    // CreateAtAsync: a path of names MatPhoto would give (CleanPath), its folder and the folders above it made
                    var album = JsonDocument.Parse(body!).RootElement.GetProperty("path").GetString()!;
                    if (!IsCleanPath(album))
                    {
                        return InvalidFolder("path");
                    }

                    TouchAlbum(album);
                    return Ok(new { });
                }

                case ["albums", "rename"]:
                {
                    var input = JsonDocument.Parse(body!).RootElement;
                    return RenameAlbum(input.GetProperty("path").GetString()!, input.GetProperty("newPath").GetString()!);
                }

                case ["albums", "trash"]:
                    TrashAlbum(JsonDocument.Parse(body!).RootElement.GetProperty("path").GetString()!);
                    return Ok(new { });

                case ["media", var id, "thumb" or "preview"] when _undeveloped.Contains(id):
                {
                    // the developed picture cannot be made now: the undeveloped one, which nobody may keep under the version of the developed one
                    var picture = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Jpeg(_media[id].Width, _media[id].Height)) };
                    picture.Headers.Add(MatPhotoClient.PictureHeader, "undeveloped");
                    picture.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoStore = true };
                    return picture;
                }

                case ["media", var id, "original"] when _files.TryGetValue(id, out var file):
                    return FileAnswer(request, file, "video/quicktime", null);
                case ["media", var id, "play" or "render" or "video"] when VideoApi && !_media.ContainsKey(id):
                    // MatPhoto's own 404, in its words: the video is gone
                    return new HttpResponseMessage(HttpStatusCode.NotFound)
                    {
                        Content = JsonContent.Create(new { message = "Nicht gefunden (oder du darfst es nicht sehen).", field = (string?)null }, options: Json),
                    };
                case ["media", var id, "render"] when VideoApi && _videos.TryGetValue(id, out var silent) && silent.Mute == true && silent.VideoCodec is null:
                    // nothing to render (sound alone, removed): MatPhoto's bare 404
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                case ["media", var id, "play" or "render"] when VideoApi && _files.TryGetValue(id, out var file):
                {
                    if (UnavailableRounds > 0)
                    {
                        UnavailableRounds--;
                        var unavailable = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                        {
                            Content = JsonContent.Create(new { state = "unavailable", retryAfter = 0 }, options: Json),
                        };
                        unavailable.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                        return unavailable;
                    }

                    if (RenditionFails)
                    {
                        return new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
                        {
                            Content = JsonContent.Create(new { message = "Das Video konnte nicht umgewandelt werden.", field = parts[4] }, options: Json),
                        };
                    }

                    var key = id + "|" + parts[4];
                    var rounds = _preparing.TryGetValue(key, out var left) ? left : PrepareRounds;
                    if (rounds > 0)
                    {
                        _preparing[key] = rounds - 1;
                        var pending = new HttpResponseMessage(HttpStatusCode.Accepted)
                        {
                            Content = JsonContent.Create(ProgressStands
                                ? new { state = "pending", phase = "queued", progress = 0, queue = QueueMoves ? rounds : 3 }
                                : new { state = "pending", phase = "convert", progress = (PrepareRounds - rounds + 1) * 100 / (PrepareRounds + 1), queue = 0 }, options: Json),
                        };
                        pending.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                        return pending;
                    }

                    // a video every browser plays: its original (served as video/mp4, as MatPhoto does), else the rendition – the original's bytes and the name of
                    // the request here (what counts is which file comes)
                    if (parts[4] == "play" && _videos[id].Play == "direct")
                    {
                        var original = FileAnswer(request, file, "video/mp4", null);
                        original.Headers.Add(MatPhotoClient.PlayHeader, "original");
                        return original;
                    }

                    var name = Path.GetFileNameWithoutExtension(_media[id].FileName) + " (bearbeitet).mp4";
                    var rendition = FileAnswer(request, [.. file, .. System.Text.Encoding.ASCII.GetBytes(parts[4])], "video/mp4", parts[4] == "render" ? name : null);
                    rendition.Headers.Add(MatPhotoClient.PlayHeader, "rendition");
                    return rendition;
                }

                case ["media", var id, "video"] when VideoApi && request.Method == HttpMethod.Put:
                    return PutVideo(id, body!);
                case ["media", var id, "develop"] when _files.ContainsKey(id) && VideoApi:
                    return new HttpResponseMessage(HttpStatusCode.BadRequest)
                    {
                        Content = JsonContent.Create(new { message = "Videos werden über …/video bearbeitet.", field = "develop" }, options: Json),
                    };
                case ["media", var id, "thumb" or "preview" or "original"]:
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Jpeg(_media[id].Width, _media[id].Height)) };
                case ["media", var id, "marks" or "develop"] when _unreadable.Contains(id):
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    {
                        Content = JsonContent.Create(new { message = "Die XMP-Datei kann gerade nicht gelesen werden." }, options: Json),
                    };
                case ["media", var id, "marks"]:
                {
                    // MatPhoto keeps the faces its sidecar names: an app sends none; it sets the moment of a rejection itself (thixphoto:RejectedAt): when the flag
                    // becomes reject, kept while it stays, gone when it leaves – whatever an app sends
                    MarksBodies.Add(body!);
                    var before = _media[id].Marks;
                    var marks = JsonSerializer.Deserialize<MatPhotoMarksDto>(body!, Json)! with { Faces = before?.Faces };
                    marks = marks with
                    {
                        RejectedAt = !TellsRejectedAt || marks.Flag != "reject" ? null
                            : before?.Flag == "reject" ? before.RejectedAt
                            : XmpSidecar.FormatMoment(AppClock.UtcNow),
                    };
                    return CanWrite
                        ? Ok(Store(_media[id] with { Marks = marks, Develop = Answer(_sidecars.GetValueOrDefault(id, DevelopSettings.Default)), Version = Guid.NewGuid().ToString("N") }))
                        : new HttpResponseMessage(HttpStatusCode.Forbidden);
                }

                case ["media", var id, "develop"]:
                {
                    var change = JsonNode.Parse(body!)!.AsObject();
                    DevelopBodies.Add(change);
                    DevelopSettings develop;
                    if (Merges)
                    {
                        // what the body names (in any case) on the development of the sidecar; the rest stays
                        var merged = JsonSerializer.SerializeToNode(_sidecars.GetValueOrDefault(id, DevelopSettings.Default), Json)!.AsObject();
                        foreach (var (name, value) in change)
                        {
                            if (value is not null)
                            {
                                var known = merged.Select(property => property.Key).FirstOrDefault(key => key.Equals(name, StringComparison.OrdinalIgnoreCase));
                                merged[known ?? name] = value.DeepClone();
                            }
                        }

                        develop = merged.Deserialize<DevelopSettings>(Json)!;
                    }
                    else
                    {
                        develop = JsonSerializer.Deserialize<DevelopSettings>(body!, Json)!;
                    }

                    if (!KnowsEveryTool)
                    {
                        develop = develop with
                        {
                            Enhance = 0, Texture = 0, Sky = 0, GoldenHour = 0, Foliage = 0, Glow = 0, ShadowHue = 0, ShadowSaturation = 0, HighlightHue = 0,
                            HighlightSaturation = 0, ToningBalance = 0, Grain = 0, NoiseReduction = 0, ColorNoiseReduction = 0,
                        };
                    }

                    _sidecars[id] = develop;
                    return Ok(Store(_media[id] with { Develop = Answer(develop), Version = Guid.NewGuid().ToString("N") }));
                }

                case ["media", "move"]:
                {
                    var move = JsonDocument.Parse(body!).RootElement;
                    var album = move.GetProperty("albumPath").GetString()!;
                    var moved = move.GetProperty("ids").EnumerateArray().Select(id => id.GetString()!).Where(id => !Stuck.Contains(id))
                        .Select(id => Store(_media[id] with { AlbumPath = album })).ToList();
                    TouchAlbum(album);
                    MediaMoved?.Invoke();
                    return StuckAnswer(move) ?? Ok(moved);
                }

                case ["media", "trash"]:
                    foreach (var id in JsonDocument.Parse(body!).RootElement.GetProperty("ids").EnumerateArray().Select(id => id.GetString()!).Where(id => !Stuck.Contains(id)))
                    {
                        _trash[id] = (_media[id], DateTimeOffset.UtcNow);
                        _media.Remove(id);
                        _changedAt[id] = ++_revision;
                    }

                    return StuckAnswer(JsonDocument.Parse(body!).RootElement) ?? Ok(new { });
                case ["trash"]:
                    return Ok(_trash.Select(entry => new MatPhotoTrashDto(entry.Key, $"{entry.Value.Media.AlbumPath}/{entry.Value.Media.FileName}", entry.Value.Media.FileName,
                        entry.Value.Media.Size, entry.Value.Deleted, "photo")).ToList());
                case ["trash", "restore"]:
                {
                    var restored = JsonDocument.Parse(body!).RootElement.GetProperty("ids").EnumerateArray().Select(id => id.GetString()!).ToList();
                    var media = restored.Select(id => Store(_trash[id].Media)).ToList();
                    restored.ForEach(id => _trash.Remove(id));
                    return Ok(media);
                }

                case ["collections"]:
                    return Ok(_collections.Values.ToList());
                case ["collections", var id] when request.Method == HttpMethod.Put:
                    _collections[id] = JsonSerializer.Deserialize<MatPhotoCollectionDto>(body!, Json)!;
                    return Ok(new { });
                case ["collections", var id]:
                    _collections.Remove(id);
                    return Ok(new { });
            }
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// <c>GET …/media/{id}</c>: a record older than its sidecar reads the sidecar first and keeps what it says at once – unless the sidecar cannot be read now,
    /// then the record as it is, with <c>developRead</c> false.
    /// </summary>
    private HttpResponseMessage OnePhoto(string id)
    {
        lock (_gate)
        {
            if (WithoutOnePhoto is { } status)
            {
                return new HttpResponseMessage(status) { Content = new StringContent("<html><body>Error</body></html>", System.Text.Encoding.UTF8, "text/html") };
            }

            if (!_media.TryGetValue(id, out var media))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (_unreadable.Contains(id))
            {
                return Ok(media);
            }

            var read = Answer(_sidecars.GetValueOrDefault(id, DevelopSettings.Default));
            return Ok(media.Develop == read ? media : Store(media with { Develop = read, Version = Guid.NewGuid().ToString("N") }));
        }
    }

    /// <summary>
    /// <c>POST …/albums/rename</c> as MatPhoto's <c>RenameAtAsync</c>: any new path in the storage – a new name, another folder (the folders above are made) –
    /// moves the album with everything in it: its photos (they keep their ids) and the albums inside it. Not into itself, not onto an album that is there.
    /// </summary>
    private HttpResponseMessage RenameAlbum(string from, string to)
    {
        Renames.Add((from, to));
        var inside = from + "/";
        bool IsMoved(string path) => path == from || path.StartsWith(inside, StringComparison.Ordinal);
        string Moved(string path) => to + path[from.Length..];
        if (!CanWrite)
        {
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }

        // FindByPathAsync cleans the path first (an album its scan found with two spaces is found by no app), then CleanPath(newPath)
        if (!IsCleanPath(from) || (!_albums.Contains(from) && !_media.Values.Any(media => IsMoved(media.AlbumPath))))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (!IsCleanPath(to))
        {
            return InvalidFolder("newPath");
        }

        if (to.Length == 0 || to.StartsWith(inside, StringComparison.Ordinal))
        {
            return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { message = "Dorthin geht es nicht.", field = "newPath" }, options: Json) };
        }

        if (!to.Equals(from, StringComparison.OrdinalIgnoreCase) && (_albums.Contains(to) || _media.Values.Any(media => media.AlbumPath == to)))
        {
            return new HttpResponseMessage(HttpStatusCode.Conflict) { Content = JsonContent.Create(new { message = "Ein Album dieses Namens gibt es schon.", field = "newPath" }, options: Json) };
        }

        foreach (var media in _media.Values.Where(media => IsMoved(media.AlbumPath)).ToList())
        {
            Store(media with { AlbumPath = Moved(media.AlbumPath) });
        }

        foreach (var album in _albums.Where(IsMoved).ToList())
        {
            _albums.Remove(album);
            _albumChangedAt.Remove(album);
            TouchAlbum(Moved(album));
        }

        return Ok(new MatPhotoAlbumDto(to, _media.Values.Count(media => media.AlbumPath == to)));
    }

    /// <summary>An album is made, renamed, moved or filled: it is in the change feed from now.</summary>
    private void TouchAlbum(string path)
    {
        _albums.Add(path);
        _albumChangedAt[path] = ++_revision;
    }

    /// <summary>
    /// <c>POST …/albums/trash</c> as MatPhoto's <c>TrashAtAsync</c>: the album's folder goes into the trash with its photos and the albums inside it. The feed
    /// names the photos as deleted – never the album (its record is deleted, which the feed's list of albums leaves out); the revision goes on.
    /// </summary>
    private void TrashAlbum(string path)
    {
        _albumGoneAt = _revision + 1;
        var inside = path + "/";
        bool IsInside(string album) => album == path || album.StartsWith(inside, StringComparison.Ordinal);
        foreach (var media in _media.Values.Where(media => IsInside(media.AlbumPath)).ToList())
        {
            _trash[media.Id] = (media, DateTimeOffset.UtcNow);
            _media.Remove(media.Id);
            _changedAt[media.Id] = ++_revision;
        }

        foreach (var album in _albums.Where(IsInside).ToList())
        {
            _albums.Remove(album);
            _albumChangedAt.Remove(album);
        }

        _revision++;
    }

    /// <summary>Another device puts an album into the trash.</summary>
    public void TrashAlbumFromElsewhere(string path)
    {
        lock (_gate)
        {
            TrashAlbum(path);
        }
    }

    /// <summary>MatPhoto's scan found a folder as an album – with its name as it is on the NAS (two spaces, a dot at the end …), which no app could give.</summary>
    public void AlbumFoundByScan(string path)
    {
        lock (_gate)
        {
            TouchAlbum(path);
        }
    }

    /// <summary>
    /// MatPhoto's <c>CleanPath</c>: every part a name MatPhoto would give (its <c>AlbumNames.Clean(p, int.MaxValue)</c>: no forbidden character, no two spaces in
    /// a row, no dot or space at the end – of any length: a date and a title of 110 characters make 121), the path at most 1000 characters.
    /// </summary>
    private static bool IsCleanPath(string path) => path.Length is > 0 and <= 1000 && path.Split('/').All(part =>
    {
        var clean = Regex.Replace(Regex.Replace(part, @"[\\/:*?""<>|\x00-\x1F]", " "), @"\s{2,}", " ").Trim().TrimEnd('.', ' ');
        return clean.Length > 0 && clean == part;
    });

    /// <summary>MatPhoto's 400 for a folder that is not valid (<c>Albums.Error.Folder</c>).</summary>
    private static HttpResponseMessage InvalidFolder(string field) =>
        new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { message = "Dieser Ordner ist nicht gültig.", field }, options: Json) };

    /// <summary>What the answers say of <c>developRead</c>: false while the sidecar cannot be read, nothing from a MatPhoto older than the field.</summary>
    private bool? Told(string id) => _tellsDevelopRead ? !_unreadable.Contains(id) : null;

    /// <summary>
    /// What MatPhoto keeps of a development in its record and answers: none for one that develops nothing – like MatPhoto, a colour noise reduction up to
    /// Lightroom's 25 develops nothing (MatPhoto since it counts the zero line too).
    /// </summary>
    private static DevelopSettings? Answer(DevelopSettings develop) => develop.IsDefault ? null : develop;

    private static MatPhotoMarksDto Marks(int rating) => new(rating, "none", "none", [], "", "", "", "");

    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(Math.Max(1, width / 10), Math.Max(1, height / 10));
        bitmap.Erase(new SKColor(80, 140, 200));
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 80);
        return data.ToArray();
    }

    private static HttpResponseMessage Ok<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: Json) };

    /// <summary>A file with a single range (<c>bytes=N-</c>, <c>bytes=N-M</c>) and <c>HEAD</c>, as MatPhoto serves its originals and renditions.</summary>
    private HttpResponseMessage FileAnswer(HttpRequestMessage request, byte[] file, string type, string? attachment)
    {
        HttpResponseMessage answer;
        if (request.Method == HttpMethod.Head)
        {
            answer = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
            answer.Content.Headers.ContentLength = file.Length;
        }
        else if (request.Headers.Range?.Ranges.SingleOrDefault() is { From: { } from } range)
        {
            Ranges.Add(from);
            var to = Math.Min(range.To ?? file.Length - 1, file.Length - 1);
            if (from >= file.Length)
            {
                return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
            }

            answer = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(file[(int)from..(int)(to + 1)]) };
            answer.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(from, to, file.Length);
        }
        else
        {
            Ranges.Add(null);
            answer = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file) };
        }

        answer.Headers.AcceptRanges.Add("bytes");
        answer.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(type);
        if (attachment is not null)
        {
            answer.Content.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment") { FileName = attachment };
        }

        return answer;
    }

    /// <summary>
    /// <c>PUT …/media/{id}/video</c> as MatPhoto: a field left out keeps its value, <c>null</c> clears only <c>trimEndMs</c> and <c>posterTimeMs</c>; 400 with the
    /// field for a wrong value, a wrong type, a name twice, a photo; the merged edit must keep at least 0.1 s; a Viewer 403.
    /// </summary>
    private HttpResponseMessage PutVideo(string id, string body)
    {
        static HttpResponseMessage Invalid(string field) =>
            new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { message = "Dieser Wert ist nicht gültig.", field }, options: Json) };

        if (!CanWrite)
        {
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }

        if (!_media.TryGetValue(id, out var media))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (!_videos.TryGetValue(id, out var video))
        {
            return Invalid("video");
        }

        JsonObject change;
        try
        {
            change = JsonNode.Parse(body, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false })!.AsObject();
        }
        catch (JsonException)
        {
            return Invalid("video");
        }

        VideoBodies.Add(change);
        foreach (var (name, value) in change)
        {
            switch (name)
            {
                case "trimStartMs" when value is JsonValue start && start.TryGetValue<int>(out var ms) && ms >= 0:
                    video = video with { TrimStartMs = ms };
                    break;
                case "trimEndMs" when value is null:
                    video = video with { TrimEndMs = null };
                    break;
                case "trimEndMs" when value is JsonValue end && end.TryGetValue<int>(out var ms):
                    video = video with { TrimEndMs = ms };
                    break;
                case "posterTimeMs" when value is null:
                    video = video with { PosterTimeMs = null };
                    break;
                case "posterTimeMs" when value is JsonValue poster && poster.TryGetValue<int>(out var ms) && ms >= 0:
                    video = video with { PosterTimeMs = ms };
                    break;
                case "mute" when value is JsonValue mute && mute.TryGetValue<bool>(out var on):
                    video = video with { Mute = on };
                    break;
                case "rotation" when value is JsonValue rotation && rotation.TryGetValue<int>(out var quarters) && quarters is >= 0 and <= 3:
                    video = video with { Rotation = quarters };
                    break;
                case "flipHorizontal" when value is JsonValue flip && flip.TryGetValue<bool>(out var on):
                    video = video with { FlipHorizontal = on };
                    break;
                default:
                    return Invalid(name);
            }
        }

        if (video.TrimEndMs is { } trimEnd && trimEnd < (video.TrimStartMs ?? 0) + 100)
        {
            return Invalid("trimEndMs");
        }

        _videos[id] = video;
        return Ok(Store(media with { Version = Guid.NewGuid().ToString("N") }));
    }

    /// <summary>
    /// <c>POST …/media</c> as MatPhoto's upload: a file whose content the library has (SHA-256 and size) is not written again – the answer is the photo that has
    /// it, with <c>X-MatPhoto-Duplicate: true</c> – unless <c>duplicates=keep</c>; a <c>sidecar</c> after the file gives the new photo its marks and development.
    /// </summary>
    private async Task<HttpResponseMessage> UploadAsync(MultipartFormDataContent content, CancellationToken cancellationToken)
    {
        string? album = null, duplicates = "skip", fileName = null;
        byte[]? file = null, sidecar = null;
        foreach (var part in content)
        {
            var name = part.Headers.ContentDisposition?.Name?.Trim('"');
            switch (name)
            {
                case "albumPath":
                    album = await part.ReadAsStringAsync(cancellationToken);
                    break;
                case "duplicates":
                    duplicates = await part.ReadAsStringAsync(cancellationToken);
                    break;
                case "file":
                    fileName = part.Headers.ContentDisposition!.FileName!.Trim('"');
                    file = await part.ReadAsByteArrayAsync(cancellationToken);
                    break;
                case "sidecar":
                    sidecar = await part.ReadAsByteArrayAsync(cancellationToken);
                    break;
            }
        }

        if (!CanWrite)
        {
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }

        if (album is null || file is null || fileName is null || !IsCleanPath(album))
        {
            return InvalidFolder("albumPath");
        }

        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(file));
        lock (_gate)
        {
            Uploads.Add((fileName, album, duplicates, sidecar is not null));
            if (KnowsUploadExtras && duplicates != "keep" && _media.Values.FirstOrDefault(media => media.ContentHash == hash && media.Size == file.Length) is { } there)
            {
                var answer = Ok(there);
                answer.Headers.Add("X-MatPhoto-Duplicate", "true");
                return answer;
            }

            var marks = Marks(0);
            var develop = DevelopSettings.Default;
            if (KnowsUploadExtras && sidecar is not null)
            {
                var folder = Directory.CreateTempSubdirectory("fake-matphoto-");
                var photo = Path.Combine(folder.FullName, fileName);
                File.WriteAllBytes(Core.Files.LibraryLayout.SidecarOf(photo), sidecar);
                if (Core.Files.XmpSidecar.Read(photo) is { } read)
                {
                    (marks, develop) = (MatPhotoMarksDto.Of(read.Marks) with { RejectedAt = read.Marks.RejectedAt is { } at && TellsRejectedAt ? XmpSidecar.FormatMoment(at) : null }, read.Develop);
                }

                folder.Delete(recursive: true);
            }

            var taken = new DateTime(2026, 11, 1, 12, 0, 0);
            var id = (_media.Keys.Concat(_trash.Keys).Select(int.Parse).DefaultIfEmpty(0).Max() + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var name = _media.Values.Any(media => media.AlbumPath == album && media.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase))
                ? $"{Path.GetFileNameWithoutExtension(fileName)} (2){Path.GetExtension(fileName)}" : fileName;
            _sidecars[id] = develop;
            TouchAlbum(album);
            return Ok(Store(new MatPhotoMediaDto
            {
                Id = id,
                AlbumPath = album,
                FileName = name,
                Size = file.Length,
                Modified = DateTimeOffset.UtcNow,
                TakenDate = taken,
                Width = 480,
                Height = 320,
                Marks = marks,
                Develop = Answer(develop),
                Version = Guid.NewGuid().ToString("N"),
                ContentHash = hash,
            }));
        }
    }

    /// <summary>
    /// <c>POST …/media/{id}/edited</c> as MatPhoto's <c>EditedCopies</c>: the picture becomes a photo beside the original, named "… (bearbeitet)" in the language asked for, with the title, the
    /// caption, the keywords, the creator and the copyright of the original – or the new file of the copy that is named, which keeps its marks. A copy that is gone is made anew; an
    /// original that is gone is a 404 in MatPhoto's words.
    /// </summary>
    private HttpResponseMessage TakeEdited(string id, string? copy, string? type, byte[] picture)
    {
        lock (_gate)
        {
            if (!CanWrite)
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new { message = "Du darfst diese Bibliothek nur ansehen.", field = (string?)null }, options: Json) };
            }

            if (!_media.TryGetValue(id, out var original))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = JsonContent.Create(new { message = "Nicht gefunden (oder du darfst es nicht sehen).", field = (string?)null }, options: Json),
                };
            }

            Edited.Add((id, copy, type, picture));
            using var bitmap = SKBitmap.Decode(picture);
            var extension = picture[0] == 0x89 ? ".png" : ".jpg";
            var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(picture));
            if (copy is not null && _copyOf.GetValueOrDefault(copy) == id && _media.TryGetValue(copy, out var before))
            {
                return Ok(Store(before with
                {
                    FileName = Path.ChangeExtension(before.FileName, extension), Size = picture.Length, Modified = DateTimeOffset.UtcNow, Width = bitmap.Width, Height = bitmap.Height,
                    Version = Guid.NewGuid().ToString("N"), ContentHash = hash,
                }));
            }

            var stem = Path.GetFileNameWithoutExtension(original.FileName) + (Languages.Any(language => language.StartsWith("en", StringComparison.Ordinal)) ? " (edited)" : " (bearbeitet)");
            var name = stem + extension;
            for (var number = 2; _media.Values.Any(media => media.AlbumPath == original.AlbumPath && media.FileName.Equals(name, StringComparison.OrdinalIgnoreCase)); number++)
            {
                name = $"{stem} ({number}){extension}";
            }

            var made = (_media.Keys.Concat(_trash.Keys).Select(int.Parse).Max() + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _copyOf[made] = id;
            return Ok(Store(original with
            {
                Id = made, FileName = name, Size = picture.Length, Modified = DateTimeOffset.UtcNow, Width = bitmap.Width, Height = bitmap.Height, Develop = null,
                Marks = (original.Marks ?? Marks(0)) with { Rating = 0, Flag = "none", Label = "none", Faces = null, RejectedAt = null }, Version = Guid.NewGuid().ToString("N"), ContentHash = hash,
            }));
        }
    }

    /// <summary>A photo more (a Canon of 3000 × 2000 like the others), changed by <paramref name="change"/> – a position, a name, a size.</summary>
    public void AddPhoto(string id, string album, string name, DateTime taken, Func<MatPhotoMediaDto, MatPhotoMediaDto> change)
    {
        Add(id, album, name, taken, 0);
        Store(change(_media[id]));
    }

    private void Add(string id, string album, string name, DateTime taken, int rating) => Store(new MatPhotoMediaDto
    {
        Id = id,
        AlbumPath = album,
        FileName = name,
        Size = 100_000 + int.Parse(id),
        Modified = new DateTimeOffset(taken),
        TakenDate = taken,
        Width = 3000,
        Height = 2000,
        CameraMake = "Canon",
        CameraModel = "Canon EOS R6",
        Marks = Marks(rating),
        Version = "v1",
    });

    /// <summary>Keeps a photo (it enters the change feed) with the version of its pictures: its development and how often its engine rendered it – not its marks.</summary>
    private MatPhotoMediaDto Store(MatPhotoMediaDto media)
    {
        var video = VideoApi ? _videos.GetValueOrDefault(media.Id) : null;

        // a video's tile changes with its turn, mirror, range and poster (never its sound)
        var picture = $"{media.Id}|{media.Size}|{(media.Develop is null ? "" : JsonSerializer.Serialize(media.Develop, Json))}|{_rendered.GetValueOrDefault(media.Id)}"
            + (video is null ? "" : $"|{video.Rotation}|{video.FlipHorizontal}|{video.TrimStartMs}|{video.TrimEndMs}|{video.PosterTimeMs}");
        media = media with
        {
            Video = video,
            DurationMs = video?.DurationMs,
            PictureVersion = _tellsPictureVersion ? Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(picture)))[..16] : null,
            DevelopRead = Told(media.Id),
        };
        _media[media.Id] = media;
        _changedAt[media.Id] = ++_revision;
        return media;
    }
}

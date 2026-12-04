using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SkiaSharp;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Sources;

namespace ThixPhoto.Tests;

/// <summary>
/// MatPhoto as ThixPhoto expects it (docs/MATPHOTO-API.md) in memory: the sign-in of a device with a code, one library with photos (one by one too), the
/// change feed, marks and development, whether it could read a development (<c>developRead</c>), the version of the pictures and a picture it could not
/// develop (<c>X-MatPhoto-Picture: undeveloped</c>), albums, moving, the trash and collections. A person "confirms" the code with <see cref="Approve"/>;
/// another device changes a photo with <see cref="ChangeFromElsewhere"/>.
/// </summary>
internal sealed class FakeMatPhoto : HttpMessageHandler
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

    /// <summary>The requests ThixPhoto made ("PUT .../media/1/marks").</summary>
    public List<string> Requests { get; } = [];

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

    /// <summary>The uploads as they came: file name, album path, <c>duplicates</c>, whether a sidecar came along.</summary>
    public List<(string FileName, string AlbumPath, string Duplicates, bool Sidecar)> Uploads { get; } = [];

    /// <summary>True: the server cannot be reached (every request fails as a connection that cannot be made).</summary>
    public bool IsDown { get; set; }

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

    /// <summary>A person names faces in MatPhoto (or ThixPhoto on the NAS): the sidecar of the photo has these regions now.</summary>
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
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        if (parts is ["libraries"])
        {
            return Ok(new[] { new MatPhotoLibraryDto(LibraryId, "Familie", _media.Count, CanWrite, "yyyy.MM.dd") });
        }

        if (parts[2..] is ["media"] && request.Method == HttpMethod.Post && request.Content is MultipartFormDataContent upload)
        {
            return await UploadAsync(upload, cancellationToken);
        }

        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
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
                    var since = long.Parse(query["since"]!);
                    var items = _media.Values.Where(media => _changedAt.GetValueOrDefault(media.Id) > since).ToList();
                    var deleted = _changedAt.Where(entry => entry.Value > since && !_media.ContainsKey(entry.Key)).Select(entry => entry.Key).ToList();
                    var albums = _albums.Where(album => _albumChangedAt.GetValueOrDefault(album) > since).Order(StringComparer.Ordinal).ToList();
                    return Ok(new MatPhotoChanges(items, deleted, albums, _revision, false));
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

                case ["media", var id, "thumb" or "preview" or "original"]:
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Jpeg(_media[id].Width, _media[id].Height)) };
                case ["media", var id, "marks" or "develop"] when _unreadable.Contains(id):
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    {
                        Content = JsonContent.Create(new { message = "Die XMP-Datei kann gerade nicht gelesen werden." }, options: Json),
                    };
                case ["media", var id, "marks"]:
                {
                    // MatPhoto keeps the faces its sidecar names: an app sends none
                    var marks = JsonSerializer.Deserialize<MatPhotoMarksDto>(body!, Json)! with { Faces = _media[id].Marks?.Faces };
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
                    var moved = move.GetProperty("ids").EnumerateArray().Select(id => Store(_media[id.GetString()!] with { AlbumPath = album })).ToList();
                    TouchAlbum(album);
                    return Ok(moved);
                }

                case ["media", "trash"]:
                    foreach (var id in JsonDocument.Parse(body!).RootElement.GetProperty("ids").EnumerateArray().Select(id => id.GetString()!))
                    {
                        _trash[id] = (_media[id], DateTimeOffset.UtcNow);
                        _media.Remove(id);
                        _changedAt[id] = ++_revision;
                    }

                    return Ok(new { });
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
    /// What MatPhoto keeps of a development in its record and answers: none for one that develops nothing – like ThixPhoto, a colour noise reduction up to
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
                    (marks, develop) = (MatPhotoMarksDto.Of(read.Marks), read.Develop);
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
        var picture = $"{media.Id}|{media.Size}|{(media.Develop is null ? "" : JsonSerializer.Serialize(media.Develop, Json))}|{_rendered.GetValueOrDefault(media.Id)}";
        media = media with
        {
            PictureVersion = _tellsPictureVersion ? Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(picture)))[..16] : null,
            DevelopRead = Told(media.Id),
        };
        _media[media.Id] = media;
        _changedAt[media.Id] = ++_revision;
        return media;
    }
}

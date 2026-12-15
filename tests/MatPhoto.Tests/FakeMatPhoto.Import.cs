using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatPhoto.Core.Files;
using MatPhoto.Core.Sources;

namespace MatPhoto.Tests;

/// <summary>
/// MatPhoto's import of its import folders (docs/MATPHOTO-API.md "The import of a MatPhoto library", MatPhoto's CONTRACT of 15.12.2026) in memory: what waits
/// (<see cref="AddWaiting"/>; <c>review</c>/<c>held</c> of an open import), <c>POST import</c> (the open review of a folder answered with <c>reopened</c>), an
/// analysis that takes <see cref="AnalyzeRounds"/> answers (albums by day, named after the date and the town, the album of the library of that day as
/// <c>existingAlbum</c>, a screenshot in "Aussortieren", a file the library has as a duplicate), the review (thumbnails, previews, <c>decide</c> with MatPhoto's
/// refusals – nothing saved –, <c>move</c> and <c>merge</c> with their rules: groups left empty gone, positions 1..n, a new group after the group of the first
/// file), the run (<see cref="ImportRounds"/> answers <c>importing</c>; the files go into their albums and the change feed, skipped ones wait), <c>cancel</c>
/// and the history. <see cref="KnowsImportEdits"/> false: a MatPhoto older than 15.12.2026; <see cref="KnowsImports"/> false: one without the import API.
/// </summary>
internal sealed partial class FakeMatPhoto
{
    private readonly List<FakeWaiting> _waiting = [];
    private readonly Dictionary<string, FakeImport> _imports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _albumIds = new(StringComparer.OrdinalIgnoreCase);
    private int _importItemId = 100;
    private int _importGroupId = 10;

    /// <summary>False: a MatPhoto without the import API for apps (every <c>import/…</c> a bare 404).</summary>
    public bool KnowsImports { get; set; } = true;

    /// <summary>
    /// False: a MatPhoto older than 15.12.2026 – no <c>inbox</c>, <c>canSkip</c>, <c>waiting</c>, <c>hasThumb</c>, <c>review</c>, <c>held</c>; <c>move</c>, <c>merge</c>
    /// and <c>preview</c> a bare 404; a file's fate <c>skip</c> refused.
    /// </summary>
    public bool KnowsImportEdits { get; set; } = true;

    /// <summary>False: a MatPhoto between the two – its answers have the fields of 15.12.2026, but <c>move</c> and <c>merge</c> are a bare 404.</summary>
    public bool KnowsMoveAndMerge { get; set; } = true;

    /// <summary>How many answers of a new import say <c>analyzing</c> before it waits for the review.</summary>
    public int AnalyzeRounds { get; set; } = 1;

    /// <summary>How many answers after <c>start</c> say <c>importing</c> before it is done.</summary>
    public int ImportRounds { get; set; } = 1;

    /// <summary>The bodies of <c>decide</c>, as sent.</summary>
    public List<JsonObject> Decisions { get; } = [];

    /// <summary>
    /// A folder of the import folder of a library (<paramref name="library"/>: another one than this library's too) with these files – a phone's backup.
    /// <paramref name="noThumb"/>: files MatPhoto has no thumbnail of.
    /// </summary>
    public void AddWaiting(string name, IReadOnlyList<(string FileName, DateTime Taken, string? City)> files, string library = LibraryId, IReadOnlyCollection<string>? noThumb = null)
    {
        lock (_gate)
        {
            _waiting.Add(new FakeWaiting(library, "Imports/" + name, name,
                [.. files.Select(file => new FakeFile(file.FileName, file.Taken, file.City, noThumb?.Contains(file.FileName) != true))]));
        }
    }

    /// <summary>The files that still wait in a folder of the import folder.</summary>
    public IReadOnlyList<string> WaitingFiles(string name)
    {
        lock (_gate)
        {
            return [.. _waiting.Single(folder => folder.Name == name).Files.Select(file => file.FileName)];
        }
    }

    /// <summary>An import as MatPhoto keeps it: its state and its albums (name, switched on, fate, files with their own fates).</summary>
    public (string State, IReadOnlyList<(string Id, string Name, bool Include, string Fate, string? Album, IReadOnlyList<(string File, string? Fate)> Items)> Groups) Import(string token)
    {
        lock (_gate)
        {
            var import = _imports[token];
            return (import.State, [.. import.Groups.Select(group => (group.Id, group.Name, group.Include, group.Fate, group.ExistingAlbum,
                (IReadOnlyList<(string, string?)>)[.. group.Items.Select(item => (item.FileName, item.Fate))]))]);
        }
    }

    /// <summary>The token of the import of a waiting folder (the last one started).</summary>
    public string? TokenOf(string name)
    {
        lock (_gate)
        {
            return _imports.Values.LastOrDefault(import => import.Folder.Name == name)?.Token;
        }
    }

    private HttpResponseMessage ImportRequest(HttpMethod method, string[] parts, string? body)
    {
        if (!KnowsImports)
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        lock (_gate)
        {
            switch (parts)
            {
                case ["waiting"] when method == HttpMethod.Get:
                    return JsonAnswer(new JsonArray([.. _waiting.Select(WaitingRow)]));
                case [] when method == HttpMethod.Post:
                    return StartImport(JsonNode.Parse(body!)!.AsObject());
                case ["history"]:
                    return JsonAnswer(new JsonArray([.. _imports.Values.Where(import => import.State is "done" or "cancelled" or "failed").Reverse().Select(import => (JsonNode)new JsonObject
                    {
                        ["token"] = import.Token,
                        ["source"] = import.Folder.Name,
                        ["state"] = import.State,
                        ["total"] = import.Total,
                        ["imported"] = import.Imported,
                        ["skipped"] = import.Skipped,
                        ["failed"] = 0,
                        ["createDate"] = "2026-12-15T10:00:00+00:00",
                        ["finishedDate"] = "2026-12-15T10:05:00+00:00",
                        ["automatic"] = false,
                    })]));
            }

            if (parts.Length == 0 || !_imports.TryGetValue(parts[0], out var found))
            {
                return Refused(HttpStatusCode.NotFound, "Nicht gefunden (oder du darfst es nicht sehen).", null);
            }

            switch (parts[1..])
            {
                case [] when method == HttpMethod.Get:
                    Advance(found);
                    return JsonAnswer(Answer(found));
                case ["items", var id, var kind] when kind is "thumb" or "preview":
                {
                    if (kind == "preview" && !KnowsImportEdits)
                    {
                        return new HttpResponseMessage(HttpStatusCode.NotFound);
                    }

                    var item = found.AllItems.FirstOrDefault(item => item.Id == id);
                    return item is null || !item.File.HasThumb
                        ? Refused(HttpStatusCode.NotFound, "Dazu gibt es (noch) kein Bild.", null)
                        : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(kind == "preview" ? Jpeg(4000, 3000) : Jpeg(2400, 1600)) };
                }

                case ["decide"]:
                    return Decide(found, JsonNode.Parse(body!)!.AsObject());
                case ["move" or "merge"] when !KnowsImportEdits || !KnowsMoveAndMerge:
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                case ["move"]:
                    return Move(found, JsonNode.Parse(body!)!.AsObject());
                case ["merge"]:
                    return Merge(found, JsonNode.Parse(body!)!.AsObject());
                case ["cancel"]:
                    if (found.State is "importing" or "done" or "cancelled" or "failed")
                    {
                        return Refused(HttpStatusCode.Conflict, "Der Import läuft oder ist fertig.", null);
                    }

                    found.State = "cancelled";
                    return JsonAnswer(new JsonObject { ["ok"] = true });
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private JsonObject WaitingRow(FakeWaiting folder)
    {
        var open = OpenImportOf(folder);
        var held = open is null ? 0 : open.State == "analyzing" ? folder.Files.Count : open.AllItems.Count;
        var row = new JsonObject
        {
            ["library"] = folder.Library,
            ["libraryName"] = folder.Library == LibraryId ? "Familie" : "Anderswo",
            ["path"] = folder.Path,
            ["name"] = folder.Name,
            ["kind"] = "device",
            ["device"] = "3",
            ["deviceName"] = "iPhone",
            ["count"] = folder.Files.Count - held,
            ["bytes"] = (folder.Files.Count - held) * 2_000_000L,
            ["owned"] = true,
        };
        if (KnowsImportEdits)
        {
            row["review"] = open?.Token;
            row["held"] = held;
        }

        return row;
    }

    /// <summary>The import of the account that is not done with the files of a folder (gathering, analysing, in review).</summary>
    private FakeImport? OpenImportOf(FakeWaiting folder) => _imports.Values.FirstOrDefault(import => import.Folder == folder && import.State is "analyzing" or "review");

    private HttpResponseMessage StartImport(JsonObject input)
    {
        var storage = input["storage"]?.GetValue<string>();
        var path = input["path"]?.GetValue<string>();
        if (storage != LibraryId)
        {
            return Refused(HttpStatusCode.BadRequest, "Bitte einen Speicher wählen.", "storage");
        }

        var folder = _waiting.FirstOrDefault(folder => folder.Library == storage && folder.Path == path);
        if (folder is null)
        {
            return Refused(HttpStatusCode.BadRequest, "Diesen Ordner gibt es nicht.", "path");
        }

        if (OpenImportOf(folder) is { } open)
        {
            return JsonAnswer(new JsonObject { ["token"] = open.Token, ["reopened"] = true });
        }

        var import = new FakeImport(Guid.NewGuid().ToString("n"), folder) { State = "analyzing", Rounds = AnalyzeRounds, Total = folder.Files.Count };
        _imports[import.Token] = import;
        return JsonAnswer(new JsonObject { ["token"] = import.Token, ["reopened"] = false });
    }

    /// <summary>An answer of an import that works brings it on: the analysis after <see cref="AnalyzeRounds"/>, the run after <see cref="ImportRounds"/>.</summary>
    private void Advance(FakeImport import)
    {
        if (import.State is not ("analyzing" or "importing"))
        {
            return;
        }

        if (import.Rounds-- > 0)
        {
            import.Done = Math.Min(import.Total, import.Done + 1);
            return;
        }

        if (import.State == "analyzing")
        {
            Analyze(import);
        }
        else
        {
            Run(import);
        }
    }

    /// <summary>The analysis: a file the library has (by its name) is a duplicate, the others albums by day – named after the date and the town most were taken in.</summary>
    private void Analyze(FakeImport import)
    {
        var items = import.Folder.Files.Select(file => new FakeItem((++_importItemId).ToString(CultureInfo.InvariantCulture), file)
        {
            Rule = file.FileName.StartsWith("Screenshot", StringComparison.OrdinalIgnoreCase) ? "Bildschirmfotos" : null,
        }).ToList();
        foreach (var item in items.Where(item => _media.Values.Any(media => media.FileName.Equals(item.FileName, StringComparison.OrdinalIgnoreCase))))
        {
            import.Duplicates.Add(item);
        }

        foreach (var day in items.Except(import.Duplicates).GroupBy(item => item.File.Taken.Date).OrderBy(day => day.Key))
        {
            var group = new FakeGroup((++_importGroupId).ToString(CultureInfo.InvariantCulture)) { Items = [.. day] };
            group.Name = SuggestedName(group.Items);
            group.ExistingAlbum = _albums.Where(album => album.Contains('/') && LibraryLayout.NameOf(album).StartsWith(day.Key.ToString("yyyy.MM.dd", CultureInfo.InvariantCulture), StringComparison.Ordinal))
                .Select(AlbumId).FirstOrDefault();
            import.Groups.Add(group);
        }

        import.State = "review";
        import.Done = import.Total;
    }

    private static string SuggestedName(IReadOnlyList<FakeItem> items)
    {
        var first = items.Min(item => item.File.Taken);
        var town = items.Select(item => item.File.City).OfType<string>().GroupBy(city => city).OrderByDescending(city => city.Count()).Select(city => city.Key).FirstOrDefault();
        return first.ToString("yyyy.MM.dd", CultureInfo.InvariantCulture) + (town is null ? "" : " " + town);
    }

    private string AlbumId(string path)
    {
        if (!_albumIds.TryGetValue(path, out var id))
        {
            _albumIds[path] = id = "a" + (_albumIds.Count + 1).ToString(CultureInfo.InvariantCulture);
        }

        return id;
    }

    private string? AlbumPathOf(string id) => _albumIds.FirstOrDefault(entry => entry.Value == id).Key;

    /// <summary>
    /// <c>decide</c> as MatPhoto's: in review only; every refusal before anything is saved – a group or file not of this import, a fate not known (<c>skip</c> of a
    /// group, of a file by an older MatPhoto), an album not known; with <c>start</c> a group switched on without a name, nothing to import.
    /// </summary>
    private HttpResponseMessage Decide(FakeImport import, JsonObject input)
    {
        Decisions.Add((JsonObject)input.DeepClone());
        if (import.State != "review")
        {
            return Refused(HttpStatusCode.Conflict, "Der Import wartet auf keine Entscheidung (mehr).", null);
        }

        var groups = new List<(FakeGroup Group, string? Name, bool? Include, string? Album, string? Fate)>();
        foreach (var node in input["groups"]?.AsArray() ?? [])
        {
            var id = node!["id"]?.GetValue<string>();
            if (import.Groups.FirstOrDefault(group => group.Id == id) is not { } group)
            {
                return Refused(HttpStatusCode.BadRequest, "Diese Gruppe gibt es nicht.", "groups");
            }

            var album = node["existingAlbum"]?.GetValue<string>();
            if (album is not null && AlbumPathOf(album) is null)
            {
                return Refused(HttpStatusCode.BadRequest, "Dieses Album kann keine Fotos aufnehmen.", "group:" + id);
            }

            var fate = node["fate"]?.GetValue<string>();
            if (fate is not null && fate is not ("import" or "reject" or "discard"))
            {
                return Refused(HttpStatusCode.BadRequest, "Diese Aktion gibt es nicht.", "group:" + id);
            }

            groups.Add((group, node["name"]?.GetValue<string>(), node["include"]?.GetValue<bool>(), album, fate));
        }

        var items = new List<(FakeItem Item, string? Fate, bool? Dismissed)>();
        foreach (var node in input["items"]?.AsArray() ?? [])
        {
            var id = node!["id"]?.GetValue<string>();
            if (import.Groups.SelectMany(group => group.Items).FirstOrDefault(item => item.Id == id) is not { } item)
            {
                return Refused(HttpStatusCode.BadRequest, "Diese Datei gehört zu keiner Gruppe dieses Imports.", "items");
            }

            var fate = node["fate"]?.GetValue<string>();
            if (fate is not (null or "import" or "reject" or "discard") && !(fate == "skip" && KnowsImportEdits))
            {
                return Refused(HttpStatusCode.BadRequest, "Diese Aktion gibt es nicht.", "item:" + id);
            }

            items.Add((item, fate, node["dismissed"]?.GetValue<bool>()));
        }

        var start = input["start"]?.GetValue<bool>() == true;
        if (start)
        {
            foreach (var (group, name, include, album, _) in groups)
            {
                if ((include ?? group.Include) && album is null && (name ?? group.Name).Trim().Length == 0)
                {
                    return Refused(HttpStatusCode.BadRequest, "Bitte das Album benennen.", "group:" + group.Id);
                }
            }

            // what each file would become with what was sent
            bool Comes(FakeGroup group, FakeItem item)
            {
                var sent = groups.FirstOrDefault(entry => entry.Group == group);
                var own = items.FirstOrDefault(entry => entry.Item == item) is { Item: not null } file ? file.Fate : item.Fate;
                return (own ?? ((sent.Include ?? group.Include) ? sent.Fate ?? group.Fate : "skip")) is "import" or "reject" or "discard";
            }

            if (!import.Groups.Any(group => group.Items.Any(item => Comes(group, item))) && import.Duplicates.Count == 0)
            {
                return Refused(HttpStatusCode.BadRequest, "Wähle mindestens ein Album oder Foto zum Importieren.", "groups");
            }
        }

        // nothing refused: saved
        foreach (var (group, name, include, album, fate) in groups)
        {
            group.Name = name ?? group.Name;
            group.Include = include ?? group.Include;
            group.ExistingAlbum = album;
            group.Fate = fate ?? group.Fate;
        }

        foreach (var (item, fate, dismissed) in items)
        {
            item.Fate = fate;
            item.Dismissed = dismissed ?? item.Dismissed;
        }

        import.Folder.TargetFolder = input["target"]?["folder"]?.GetValue<string>() ?? import.Folder.TargetFolder;
        if (start)
        {
            import.State = "importing";
            import.Rounds = ImportRounds;
            import.Done = 0;
        }

        return JsonAnswer(Answer(import));
    }

    /// <summary><c>move</c>: the files into a group, or a new group of them after the group of the first file (named as asked, else as the analysis names it).</summary>
    private HttpResponseMessage Move(FakeImport import, JsonObject input)
    {
        if (import.State != "review")
        {
            return Refused(HttpStatusCode.Conflict, "Der Import wartet auf keine Entscheidung (mehr).", null);
        }

        var ids = input["items"]?.AsArray().Select(node => node!.GetValue<string>()).ToList() ?? [];
        var moving = ids.Select(id => import.Groups.SelectMany(group => group.Items).FirstOrDefault(item => item.Id == id)).ToList();
        if (moving.Count == 0 || moving.Any(item => item is null))
        {
            return Refused(HttpStatusCode.BadRequest, "Wähle Dateien dieses Imports.", "items");
        }

        FakeGroup target;
        if (input["group"]?.GetValue<string>() is { } id)
        {
            if (import.Groups.FirstOrDefault(group => group.Id == id) is not { } existing)
            {
                return Refused(HttpStatusCode.BadRequest, "Diese Gruppe gibt es nicht.", "group");
            }

            target = existing;
        }
        else
        {
            var after = import.Groups.FindIndex(group => group.Items.Contains(moving[0]!));
            target = new FakeGroup((++_importGroupId).ToString(CultureInfo.InvariantCulture));
            target.Name = input["name"]?.GetValue<string>() ?? SuggestedName([.. moving!]);
            import.Groups.Insert(after + 1, target);
        }

        foreach (var item in moving)
        {
            import.Groups.Single(group => group.Items.Contains(item!)).Items.Remove(item!);
            target.Items.Add(item!);
        }

        import.Groups.RemoveAll(group => group.Items.Count == 0);
        return JsonAnswer(Answer(import));
    }

    private HttpResponseMessage Merge(FakeImport import, JsonObject input)
    {
        if (import.State != "review")
        {
            return Refused(HttpStatusCode.Conflict, "Der Import wartet auf keine Entscheidung (mehr).", null);
        }

        var from = import.Groups.FirstOrDefault(group => group.Id == input["group"]?.GetValue<string>());
        var into = import.Groups.FirstOrDefault(group => group.Id == input["into"]?.GetValue<string>());
        if (from is null || from == into)
        {
            return Refused(HttpStatusCode.BadRequest, "Diese Gruppe gibt es nicht.", "group");
        }

        if (into is null)
        {
            return Refused(HttpStatusCode.BadRequest, "Diese Gruppe gibt es nicht.", "into");
        }

        into.Items.AddRange(from.Items);
        import.Groups.Remove(from);
        return JsonAnswer(Answer(import));
    }

    /// <summary>The run: each file as its fate says – imported (rejected: with the flag) into its album, discarded, skipped (it waits on); the duplicates go.</summary>
    private void Run(FakeImport import)
    {
        foreach (var group in import.Groups)
        {
            var album = group.ExistingAlbum is { } id ? AlbumPathOf(id)! : LibraryLayout.Join(import.Folder.TargetFolder, AlbumNames.Clean(group.Name));
            foreach (var item in group.Items)
            {
                switch (FateOf(group, item))
                {
                    case var fate when fate is "import" or "reject":
                        var mediaId = (_media.Keys.Select(key => int.TryParse(key, out var number) ? number : 0).DefaultIfEmpty(0).Max() + 1).ToString(CultureInfo.InvariantCulture);
                        Add(mediaId, album, item.FileName, item.File.Taken, 0);
                        if (fate == "reject")
                        {
                            Store(_media[mediaId] with { Marks = _media[mediaId].Marks! with { Flag = "reject" } });
                            import.Rejected++;
                        }

                        TouchAlbum(album);
                        item.State = "imported";
                        import.Imported++;
                        import.Folder.Files.Remove(item.File);
                        break;
                    case "discard":
                        item.State = "skipped";
                        import.Discarded++;
                        import.Skipped++;
                        import.Folder.Files.Remove(item.File);
                        break;
                    default:
                        item.State = "ready";
                        import.Waiting++;
                        import.Skipped++;
                        break;
                }
            }
        }

        foreach (var duplicate in import.Duplicates)
        {
            import.Folder.Files.Remove(duplicate.File);
            import.Skipped++;
        }

        import.State = "done";
        import.Done = import.Total;
    }

    /// <summary>What becomes of a file: its own fate, else its group's (a group switched off: it waits).</summary>
    private static string FateOf(FakeGroup group, FakeItem item) => item.Fate ?? (group.Include ? group.Fate : "skip");

    private JsonObject Answer(FakeImport import)
    {
        JsonObject Item(FakeItem item)
        {
            var node = new JsonObject
            {
                ["id"] = item.Id,
                ["fileName"] = item.FileName,
                ["kind"] = "photo",
                ["takenDate"] = item.File.Taken.ToString("s", CultureInfo.InvariantCulture),
                ["city"] = item.File.City,
                ["duplicate"] = import.Duplicates.Contains(item),
                ["state"] = item.State,
                ["error"] = null,
                ["fate"] = item.Fate,
                ["rule"] = item.Rule is null ? null : new JsonObject { ["reason"] = item.Rule, ["then"] = "suggest", ["dismissed"] = item.Dismissed },
            };
            if (KnowsImportEdits)
            {
                node["hasThumb"] = item.File.HasThumb;
            }

            return node;
        }

        var position = 0;
        var answer = new JsonObject
        {
            ["token"] = import.Token,
            ["state"] = import.State,
            ["source"] = new JsonObject { ["kind"] = "storage", ["storage"] = import.Folder.Library, ["name"] = "Familie", ["path"] = import.Folder.Path, ["move"] = true },
            ["total"] = import.Total,
            ["done"] = import.Done,
            ["imported"] = import.Imported,
            ["skipped"] = import.Skipped,
            ["failed"] = 0,
            ["message"] = null,
            ["target"] = new JsonObject { ["library"] = LibraryId, ["folder"] = import.Folder.TargetFolder },
            ["groups"] = new JsonArray([.. import.Groups.Select(group => (JsonNode)new JsonObject
            {
                ["id"] = group.Id,
                ["position"] = ++position,
                ["name"] = group.Name,
                ["startDate"] = group.Items.Count == 0 ? null : group.Items.Min(item => item.File.Taken).ToString("s", CultureInfo.InvariantCulture),
                ["endDate"] = group.Items.Count == 0 ? null : group.Items.Max(item => item.File.Taken).ToString("s", CultureInfo.InvariantCulture),
                ["place"] = group.Items.Select(item => item.File.City).OfType<string>().FirstOrDefault(),
                ["reason"] = group.Items.Any(item => item.File.City is not null) ? "place" : "time",
                ["reasonText"] = "Zeit",
                ["include"] = group.Include,
                ["existingAlbum"] = group.ExistingAlbum is { } album ? new JsonObject { ["id"] = album, ["library"] = LibraryId, ["path"] = AlbumPathOf(album) } : null,
                ["itemCount"] = group.Items.Count,
                ["items"] = new JsonArray([.. group.Items.Select(item => (JsonNode)Item(item))]),
                ["fate"] = group.Fate,
            })]),
            ["albumChoices"] = new JsonArray([.. (import.State == "review"
                ? _albums.Where(album => album.Contains('/')).Order(StringComparer.Ordinal).Select(album => (JsonNode)new JsonObject
                {
                    ["id"] = AlbumId(album),
                    ["library"] = LibraryId,
                    ["path"] = album,
                    ["name"] = LibraryLayout.NameOf(album),
                    ["startDate"] = AlbumNames.Parse(LibraryLayout.NameOf(album)).Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00",
                }).Append(new JsonObject { ["id"] = "b1", ["library"] = "8", ["path"] = "2024/2024.07.14 Bei Oma", ["name"] = "2024.07.14 Bei Oma", ["startDate"] = "2024-07-14T00:00:00" })
                : [])]),
            ["duplicates"] = new JsonArray([.. import.Duplicates.Select(item => (JsonNode)Item(item))]),
            ["unreadable"] = new JsonArray(),
            ["inPlace"] = true,
            ["cleanup"] = new JsonArray([.. import.Groups.SelectMany(group => group.Items).Where(item => item.Rule is not null && !item.Dismissed).Select(item => (JsonNode)item.Id)]),
            ["rejected"] = import.Rejected,
            ["discarded"] = import.Discarded,
        };
        if (KnowsImportEdits)
        {
            answer["inbox"] = true;
            answer["canSkip"] = true;
            answer["waiting"] = import.Waiting;
        }

        return answer;
    }

    private static HttpResponseMessage JsonAnswer(JsonNode node) => new(HttpStatusCode.OK) { Content = JsonContent.Create(node, options: Json) };

    private static HttpResponseMessage Refused(HttpStatusCode status, string message, string? field) =>
        new(status) { Content = JsonContent.Create(new { message, field }, options: Json) };

    private sealed class FakeWaiting(string library, string path, string name, List<FakeFile> files)
    {
        public string Library { get; } = library;

        public string Path { get; } = path;

        public string Name { get; } = name;

        public List<FakeFile> Files { get; } = files;

        public string TargetFolder { get; set; } = "";
    }

    private sealed record FakeFile(string FileName, DateTime Taken, string? City, bool HasThumb);

    private sealed class FakeImport(string token, FakeWaiting folder)
    {
        public string Token { get; } = token;

        public FakeWaiting Folder { get; } = folder;

        public string State { get; set; } = "analyzing";

        public int Rounds { get; set; }

        public int Total { get; set; }

        public int Done { get; set; }

        public int Imported { get; set; }

        public int Skipped { get; set; }

        public int Rejected { get; set; }

        public int Discarded { get; set; }

        public int Waiting { get; set; }

        public List<FakeGroup> Groups { get; } = [];

        public List<FakeItem> Duplicates { get; } = [];

        public IReadOnlyList<FakeItem> AllItems => [.. Groups.SelectMany(group => group.Items), .. Duplicates];
    }

    private sealed class FakeGroup(string id)
    {
        public string Id { get; } = id;

        public string Name { get; set; } = "";

        public bool Include { get; set; } = true;

        public string Fate { get; set; } = "import";

        public string? ExistingAlbum { get; set; }

        public List<FakeItem> Items { get; init; } = [];
    }

    private sealed class FakeItem(string id, FakeFile file)
    {
        public string Id { get; } = id;

        public FakeFile File { get; } = file;

        public string FileName => File.FileName;

        public string? Fate { get; set; }

        public string? Rule { get; init; }

        public bool Dismissed { get; set; }

        public string State { get; set; } = "ready";
    }
}

using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatPhoto.Core.Files;
using MatPhoto.Core.Sources;

namespace MatPhoto.Tests;

/// <summary>
/// MatPhoto's import of its import folders (docs/MATPHOTO-API.md "The import of a MatPhoto library", MatPhoto's CONTRACT of 15.12.2026) in memory, as MatPhoto's
/// <c>AppLibrary.Import</c> and <c>ImportService</c> answer: what waits (<see cref="AddWaiting"/>; <c>review</c>/<c>held</c> of an open import – also an upload
/// still <c>collecting</c>, <see cref="AddUpload"/>), <c>POST import</c> (the open review of a folder answered with <c>reopened</c>), an analysis that takes
/// <see cref="AnalyzeRounds"/> answers (albums by day, named after the date and the town, the album of the library of that day as <c>existingAlbum</c>, the
/// <see cref="Rules"/> – a rule that rejects or discards gives the file that fate –, a file the library has as a duplicate), the review (thumbnails, previews,
/// <c>decide</c> with MatPhoto's refusals – nothing saved, an album without a name refused on every decide, a group id it does not have passed over –,
/// <c>move</c> and <c>merge</c> with their rules: groups left empty gone, positions 1..n, a new group after the group of the first file), the run
/// (<see cref="ImportRounds"/> answers <c>importing</c>; in an album switched off only a fate the person gave a file imports it, any discard holds; its photos in
/// <c>changes</c> once <see cref="ScanRoundsAfterRun"/> answers went by, as MatPhoto's scan after the run records them), <c>cancel</c>
/// (refused only while it imports or when it is done) and the history (the storage's name, the folder and the library). An import of an import folder is
/// <c>inbox</c>, never <c>inPlace</c>. A route MatPhoto does not have answers 401 without JSON (its sign-in of the pages), as the real one does:
/// <see cref="KnowsImportEdits"/> false is a MatPhoto older than 15.12.2026, <see cref="KnowsImports"/> false one without the import API.
/// </summary>
internal sealed partial class FakeMatPhoto
{
    /// <summary>An album of another library of the account (the web offers every library a person may change).</summary>
    public const string OtherLibraryAlbumId = "2001";

    public const string OtherLibraryId = "8";

    public const string OtherLibraryAlbumPath = "2024/2024.07.14 Bei Oma";

    private readonly List<FakeWaiting> _waiting = [];
    private readonly Dictionary<string, FakeImport> _imports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _albumIds = new(StringComparer.OrdinalIgnoreCase);
    private int _importItemId = 100;
    private int _importGroupId = 10;

    /// <summary>False: a MatPhoto without the import API for apps (every <c>import/…</c> is no route: 401 without JSON).</summary>
    public bool KnowsImports { get; set; } = true;

    /// <summary>
    /// False: a MatPhoto older than 15.12.2026 – no <c>inbox</c>, <c>canSkip</c>, <c>waiting</c>, <c>hasThumb</c>, <c>review</c>, <c>held</c>; <c>move</c>, <c>merge</c>
    /// and <c>preview</c> no routes (401 without JSON); a file's fate <c>skip</c> refused.
    /// </summary>
    public bool KnowsImportEdits { get; set; } = true;

    /// <summary>How many answers of a new import say <c>analyzing</c> before it waits for the review.</summary>
    public int AnalyzeRounds { get; set; } = 1;

    /// <summary>How many answers after <c>start</c> say <c>importing</c> before it is done.</summary>
    public int ImportRounds { get; set; } = 1;

    /// <summary>
    /// How many answers of <c>changes</c> after a run go by without the photos it imported (MatPhoto says done before the scan it asks for then has recorded
    /// them); 0: at once.
    /// </summary>
    public int ScanRoundsAfterRun { get; set; }

    private readonly List<Action> _scanAfterRun = [];
    private int _scanRoundsLeft;

    /// <summary>The rules of the inbox of the library: a file whose name starts with <c>Prefix</c> fits (<c>then</c>: suggest, reject or discard).</summary>
    public List<(string Prefix, string Reason, string Then)> Rules { get; } = [("Screenshot", "Bildschirmfotos", "suggest")];

    /// <summary>The folder new albums of an import go into (MatPhoto's import setting of the library, "Neu importiert"; empty: its top).</summary>
    public string DefaultTargetFolder { get; set; } = "";

    /// <summary>
    /// <c>import/history</c> also tells each import's folder (<c>path</c>) and the library it went into (<c>library</c>), as MatPhoto does since 16.12.2026; false:
    /// an older MatPhoto.
    /// </summary>
    public bool HistoryTellsFolder { get; set; } = true;

    /// <summary>The bodies of <c>decide</c>, as sent.</summary>
    public List<JsonObject> Decisions { get; } = [];

    /// <summary>Not null: a <c>move</c> or <c>merge</c> waits for this before MatPhoto answers it (<see cref="ImportEditTaken"/> says it arrived).</summary>
    public TaskCompletionSource? HoldImportEdit { get; set; }

    public TaskCompletionSource? ImportEditTaken { get; set; }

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

    /// <summary>A web upload into the import folder that is still under way (<c>collecting</c>): its folder waits with every file held by it.</summary>
    public string AddUpload(string name, IReadOnlyList<(string FileName, DateTime Taken, string? City)> files)
    {
        lock (_gate)
        {
            var folder = new FakeWaiting(LibraryId, "Imports/" + name, name, [.. files.Select(file => new FakeFile(file.FileName, file.Taken, file.City, true))]);
            _waiting.Add(folder);
            var import = new FakeImport(Guid.NewGuid().ToString("n"), folder) { State = "collecting", Total = files.Count };
            _imports[import.Token] = import;
            return import.Token;
        }
    }

    /// <summary>A done import of a folder of another library of the account (its history lists it too).</summary>
    public void AddDoneImport(string library, string name)
    {
        lock (_gate)
        {
            var import = new FakeImport(Guid.NewGuid().ToString("n"), new FakeWaiting(library, "Imports/" + name, name, [])) { State = "done", Total = 1, Done = 1, Imported = 1 };
            _imports[import.Token] = import;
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

    /// <summary>An import as MatPhoto keeps it: its state and its albums (name, switched on, fate, album, files with their own fates).</summary>
    public (string State, IReadOnlyList<(string Id, string Name, bool Include, string Fate, string? Album, IReadOnlyList<(string File, string? Fate)> Items)> Groups) Import(string token)
    {
        lock (_gate)
        {
            var import = _imports[token];
            return (import.State, [.. import.Groups.Select(group => (group.Id, group.Name, group.Include, group.Fate, group.ExistingAlbum,
                (IReadOnlyList<(string, string?)>)[.. group.Items.Select(item => (item.FileName, item.Fate))]))]);
        }
    }

    /// <summary>The web put a group of the review into an album (<see cref="OtherLibraryAlbumId"/>: one of another library).</summary>
    public void PutIntoAlbum(string token, int group, string albumId)
    {
        lock (_gate)
        {
            _imports[token].Groups[group].ExistingAlbum = albumId;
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

    /// <summary>What MatPhoto answers for a route it does not have: its sign-in of the pages, 401 without JSON (the fallback policy of every endpoint).</summary>
    private static HttpResponseMessage NoRoute() => new(HttpStatusCode.Unauthorized);

    private HttpResponseMessage ImportRequest(HttpMethod method, string[] parts, string? body)
    {
        if (!KnowsImports)
        {
            return NoRoute();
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
                    // as MatPhoto: source is the storage's name; path and library since 16.12.2026 (HistoryTellsFolder)
                    return JsonAnswer(new JsonArray([.. _imports.Values.Where(import => import.State is "done" or "cancelled" or "failed").Reverse().Select(import => (JsonNode)new JsonObject
                    {
                        ["token"] = import.Token,
                        ["source"] = import.Folder.Library == LibraryId ? "Familie" : "Anderswo",
                        ["path"] = HistoryTellsFolder ? import.Folder.Path : null,
                        ["library"] = HistoryTellsFolder ? import.Folder.Library : null,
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

            if (parts.Length == 0)
            {
                return NoRoute();
            }

            if (!_imports.TryGetValue(parts[0], out var found))
            {
                return parts.Length <= 2 || parts[1] == "items" ? Refused(HttpStatusCode.NotFound, "Nicht gefunden (oder du darfst es nicht sehen).", null) : NoRoute();
            }

            switch (parts[1..])
            {
                case [] when method == HttpMethod.Get:
                    Advance(found);
                    return JsonAnswer(Answer(found));
                case ["items", _, "preview"] when !KnowsImportEdits:
                    return NoRoute();
                case ["items", var id, var kind] when kind is "thumb" or "preview":
                {
                    var item = found.AllItems.FirstOrDefault(item => item.Id == id);
                    return item is null || !item.File.HasThumb
                        ? Refused(HttpStatusCode.NotFound, "Dazu gibt es (noch) kein Bild.", null)
                        : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(kind == "preview" ? Jpeg(4000, 3000) : Jpeg(2400, 1600)) };
                }

                case ["decide"]:
                    return Decide(found, JsonNode.Parse(body!)!.AsObject());
                case ["move" or "merge"] when !KnowsImportEdits:
                    return NoRoute();
                case ["move"]:
                    return Move(found, JsonNode.Parse(body!)!.AsObject());
                case ["merge"]:
                    return Merge(found, JsonNode.Parse(body!)!.AsObject());
                case ["cancel"]:
                    // MatPhoto cancels any import of the person that neither runs nor is done – also one cancelled or failed before
                    if (found.State is "importing" or "done")
                    {
                        return Refused(HttpStatusCode.Conflict, "Der Import läuft oder ist fertig.", null);
                    }

                    found.State = "cancelled";
                    return JsonAnswer(new JsonObject { ["ok"] = true });
            }

            return NoRoute();
        }
    }

    private JsonObject WaitingRow(FakeWaiting folder)
    {
        var open = OpenImportOf(folder);
        var held = open is null ? 0 : open.State is "analyzing" or "collecting" ? folder.Files.Count : open.AllItems.Count;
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
    private FakeImport? OpenImportOf(FakeWaiting folder) => _imports.Values.FirstOrDefault(import => import.Folder == folder && import.State is "collecting" or "analyzing" or "review");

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

    /// <summary>
    /// The analysis: a file the library has (by its name) is a duplicate, the others albums by day – named after the date and the town most were taken in; the
    /// first rule that fits a file gives it its reason and – rejecting or discarding – its fate.
    /// </summary>
    private void Analyze(FakeImport import)
    {
        var items = import.Folder.Files.Select(file => new FakeItem((++_importItemId).ToString(CultureInfo.InvariantCulture), file)).ToList();
        foreach (var item in items.Where(item => _media.Values.Any(media => media.FileName.Equals(item.FileName, StringComparison.OrdinalIgnoreCase))))
        {
            import.Duplicates.Add(item);
        }

        foreach (var item in items.Except(import.Duplicates))
        {
            if (Rules.FirstOrDefault(rule => item.FileName.StartsWith(rule.Prefix, StringComparison.OrdinalIgnoreCase)) is { Reason: not null } rule)
            {
                item.Rule = rule.Reason;
                item.RuleThen = rule.Then;
                item.Fate = rule.Then is "reject" or "discard" ? rule.Then : null;
            }
        }

        foreach (var day in items.Except(import.Duplicates).GroupBy(item => item.File.Taken.Date).OrderBy(day => day.Key))
        {
            var group = new FakeGroup((++_importGroupId).ToString(CultureInfo.InvariantCulture)) { Items = [.. day] };
            group.Name = SuggestedName(group.Items);
            group.ExistingAlbum = _albums.Where(album => album.Contains('/') && LibraryLayout.NameOf(album).StartsWith(day.Key.ToString("yyyy.MM.dd", CultureInfo.InvariantCulture), StringComparison.Ordinal))
                .Select(AlbumId).FirstOrDefault();
            import.Groups.Add(group);
        }

        import.Folder.TargetFolder = import.Folder.TargetFolder.Length == 0 ? DefaultTargetFolder : import.Folder.TargetFolder;
        import.State = "review";
        import.Done = import.Total;
    }

    private static string SuggestedName(IReadOnlyList<FakeItem> items)
    {
        var first = items.Min(item => item.File.Taken);
        var town = items.Select(item => item.File.City).OfType<string>().GroupBy(city => city).OrderByDescending(city => city.Count()).Select(city => city.Key).FirstOrDefault();
        return first.ToString("yyyy.MM.dd", CultureInfo.InvariantCulture) + (town is null ? "" : " " + town);
    }

    /// <summary>The id of an album of this library (a number, as MatPhoto's).</summary>
    private string AlbumId(string path)
    {
        if (!_albumIds.TryGetValue(path, out var id))
        {
            _albumIds[path] = id = (1000 + _albumIds.Count + 1).ToString(CultureInfo.InvariantCulture);
        }

        return id;
    }

    private string? AlbumPathOf(string id) => id == OtherLibraryAlbumId ? OtherLibraryAlbumPath : _albumIds.FirstOrDefault(entry => entry.Value == id).Key;

    /// <summary>
    /// <c>decide</c> as MatPhoto's: in review only; a group id that is no number is refused, one this import does not have passed over; what is sent is applied,
    /// checked and – refused – nothing of it saved: a file not of a group of this import, a fate not known (<c>skip</c> of a group, of a file by an older
    /// MatPhoto), an album not known or no number, and on EVERY decide an album that puts a file into a new folder without a name. With <c>start</c> an import
    /// that is not of an import folder must import or discard something.
    /// </summary>
    private HttpResponseMessage Decide(FakeImport import, JsonObject input)
    {
        Decisions.Add((JsonObject)input.DeepClone());
        if (import.State != "review")
        {
            return Refused(HttpStatusCode.Conflict, "Der Import wartet auf keine Entscheidung (mehr).", null);
        }

        var sent = new Dictionary<FakeGroup, (string? Name, bool? Include, string? Album, string? Fate)>();
        foreach (var node in input["groups"]?.AsArray() ?? [])
        {
            var id = node!["id"]?.GetValue<string>();
            if (!long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                return Refused(HttpStatusCode.BadRequest, "Diese Gruppe gibt es nicht.", "groups");
            }

            var album = node["existingAlbum"]?.GetValue<string>();
            if (album is not null && !long.TryParse(album, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                return Refused(HttpStatusCode.BadRequest, "Dieses Album kann keine Fotos aufnehmen.", "group:" + id);
            }

            var fate = node["fate"]?.GetValue<string>();
            if (fate is not null && fate is not ("import" or "reject" or "discard"))
            {
                return Refused(HttpStatusCode.BadRequest, "Diese Aktion gibt es nicht.", "group:" + id);
            }

            if (import.Groups.FirstOrDefault(group => group.Id == id) is { } group)
            {
                sent[group] = (node["name"]?.GetValue<string>(), node["include"]?.GetValue<bool>(), album, fate);
            }
        }

        var items = new Dictionary<FakeItem, (string? Fate, bool? Dismissed)>();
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

            items[item] = (fate, node["dismissed"]?.GetValue<bool>());
        }

        // what every group and file would be with this request (a group left out stays as it is; a group sent without an album goes into a new folder)
        (string? Fate, bool Dismissed) FileOf(FakeItem item) => items.TryGetValue(item, out var file) ? (file.Fate, file.Dismissed ?? item.Dismissed) : (item.Fate, item.Dismissed);
        (string Name, bool Include, string? Album, string Fate) GroupOf(FakeGroup group) => sent.TryGetValue(group, out var decided)
            ? (decided.Name ?? group.Name, decided.Include ?? group.Include, decided.Album, decided.Fate ?? group.Fate)
            : (group.Name, group.Include, group.ExistingAlbum, group.Fate);

        foreach (var group in import.Groups)
        {
            var (name, include, album, fate) = GroupOf(group);
            if (album is not null && AlbumPathOf(album) is null)
            {
                return Refused(HttpStatusCode.BadRequest, "Dieses Album kann keine Fotos aufnehmen.", "group:" + group.Id);
            }

            if (album is null && AlbumNames.Clean(name).Length == 0 && group.Items.Any(item => Imports(item, FileOf(item), include, fate)))
            {
                return Refused(HttpStatusCode.BadRequest, "Bitte das Album benennen.", "group:" + group.Id);
            }
        }

        var start = input["start"]?.GetValue<bool>() == true;
        if (start && !import.Inbox && import.Groups.Count > 0 && !import.Groups.Any(group =>
            {
                var (_, include, _, fate) = GroupOf(group);
                return group.Items.Any(item => Imports(item, FileOf(item), include, fate) || Discards(FileOf(item), include, fate));
            }))
        {
            return Refused(HttpStatusCode.BadRequest, "Wähle mindestens ein Album oder Foto zum Importieren.", "groups");
        }

        // nothing refused: saved (an empty name keeps the one the group has)
        foreach (var (item, (fate, dismissed)) in items)
        {
            item.Fate = fate;
            item.Dismissed = item.Rule is not null && dismissed is { } taken ? taken : item.Dismissed;
        }

        foreach (var group in sent.Keys)
        {
            var (name, include, album, fate) = GroupOf(group);
            group.Name = AlbumNames.Clean(name).Length == 0 ? group.Name : AlbumNames.Clean(name);
            group.Include = include;
            group.ExistingAlbum = album;
            group.Fate = fate;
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

    /// <summary>
    /// The run: each file as MatPhoto's <c>Imports</c>/<c>Discards</c> say – imported (rejected: with the flag) into its album (one of another library takes it
    /// out of this one), discarded, or it waits on; the duplicates go.
    /// </summary>
    private void Run(FakeImport import)
    {
        foreach (var group in import.Groups)
        {
            var other = group.ExistingAlbum == OtherLibraryAlbumId;
            var album = group.ExistingAlbum is { } id ? AlbumPathOf(id)! : LibraryLayout.Join(import.Folder.TargetFolder, AlbumNames.Clean(group.Name));
            foreach (var item in group.Items)
            {
                if (Imports(item, (item.Fate, item.Dismissed), group.Include, group.Fate))
                {
                    var rejected = (item.Fate ?? group.Fate) == "reject";
                    if (!other)
                    {
                        var (fileName, taken) = (item.FileName, item.File.Taken);
                        _scanAfterRun.Add(() =>
                        {
                            var mediaId = (_media.Keys.Select(key => int.TryParse(key, out var number) ? number : 0).DefaultIfEmpty(0).Max() + 1).ToString(CultureInfo.InvariantCulture);
                            Add(mediaId, album, fileName, taken, 0);
                            if (rejected)
                            {
                                Store(_media[mediaId] with { Marks = _media[mediaId].Marks! with { Flag = "reject" } });
                            }

                            TouchAlbum(album);
                        });
                    }

                    import.Rejected += rejected ? 1 : 0;
                    item.State = "imported";
                    import.Imported++;
                    import.Folder.Files.Remove(item.File);
                }
                else if (Discards((item.Fate, item.Dismissed), group.Include, group.Fate))
                {
                    item.State = "skipped";
                    import.Discarded++;
                    import.Skipped++;
                    import.Folder.Files.Remove(item.File);
                }
                else
                {
                    item.State = "ready";
                    import.Waiting++;
                    import.Skipped++;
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
        _scanRoundsLeft = ScanRoundsAfterRun;
        ScanAfterRun(answered: false);
    }

    /// <summary>The scan MatPhoto asks for after a run: the photos it imported are recorded once <see cref="ScanRoundsAfterRun"/> answers of <c>changes</c> went by.</summary>
    private void ScanAfterRun(bool answered)
    {
        if (answered && _scanRoundsLeft > 0)
        {
            _scanRoundsLeft--;
        }

        if (_scanRoundsLeft > 0)
        {
            return;
        }

        foreach (var record in _scanAfterRun)
        {
            record();
        }

        _scanAfterRun.Clear();
    }

    /// <summary>
    /// MatPhoto's <c>ImportService.Imports</c>: a file comes into an album by its own fate, else its group's, while the group is switched on; in a group switched
    /// off only by a fate the person gave it – never the one its rule gave (<see cref="RuleGave"/>).
    /// </summary>
    private static bool Imports(FakeItem item, (string? Fate, bool Dismissed) file, bool include, string groupFate) =>
        (include ? file.Fate ?? groupFate : RuleGave(item, file) ? null : file.Fate) is "import" or "reject";

    /// <summary>MatPhoto's <c>ImportService.Discards</c>: by its group's fate while it is switched on, by its own fate whether the group is on or not.</summary>
    private static bool Discards((string? Fate, bool Dismissed) file, bool include, string groupFate) => (include ? file.Fate ?? groupFate : file.Fate) == "discard";

    /// <summary>MatPhoto's <c>ImportService.RuleGave</c>: the file has the fate its rule gave it (a rule that rejects or discards, not taken out of "Aussortieren").</summary>
    private static bool RuleGave(FakeItem item, (string? Fate, bool Dismissed) file) =>
        file.Fate is not null && !file.Dismissed && item.Rule is not null && (item.RuleThen, file.Fate) is ("reject", "reject") or ("discard", "discard");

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
                ["rule"] = item.Rule is null ? null : new JsonObject { ["reason"] = item.Rule, ["then"] = item.RuleThen, ["dismissed"] = item.Dismissed },
            };
            if (KnowsImportEdits)
            {
                node["hasThumb"] = item.File.HasThumb;
            }

            return node;
        }

        JsonObject? AlbumRef(string? id) => id is null ? null : new JsonObject
        {
            ["id"] = id,
            ["library"] = id == OtherLibraryAlbumId ? OtherLibraryId : LibraryId,
            ["path"] = AlbumPathOf(id),
        };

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
                ["existingAlbum"] = AlbumRef(group.ExistingAlbum),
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
                }).Append(new JsonObject
                {
                    ["id"] = OtherLibraryAlbumId,
                    ["library"] = OtherLibraryId,
                    ["path"] = OtherLibraryAlbumPath,
                    ["name"] = LibraryLayout.NameOf(OtherLibraryAlbumPath),
                    ["startDate"] = "2024-07-14T00:00:00",
                })
                : [])]),
            ["duplicates"] = new JsonArray([.. import.Duplicates.Select(item => (JsonNode)Item(item))]),
            ["unreadable"] = new JsonArray(),
            ["inPlace"] = false, // an import of an import folder is no import in place (MatPhoto's IsInPlace leaves out Inbox)
            ["cleanup"] = new JsonArray([.. import.Groups.SelectMany(group => group.Items).Where(item => item.Rule is not null && !item.Dismissed).Select(item => (JsonNode)item.Id)]),
            ["rejected"] = import.Rejected,
            ["discarded"] = import.Discarded,
        };
        if (KnowsImportEdits)
        {
            answer["inbox"] = import.Inbox;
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

        /// <summary>The files lie in an import folder (every import of this fake).</summary>
        public bool Inbox { get; } = true;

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

        public string? Rule { get; set; }

        /// <summary>What its rule does: suggest, reject or discard.</summary>
        public string RuleThen { get; set; } = "suggest";

        public bool Dismissed { get; set; }

        public string State { get; set; } = "ready";
    }
}

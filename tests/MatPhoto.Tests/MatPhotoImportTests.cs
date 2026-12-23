using System.Text.Json;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;
using MatPhoto.Core.Sources;

namespace MatPhoto.Tests;

/// <summary>
/// The import MatPhoto runs for a MatPhoto library, against <see cref="FakeMatPhoto"/>: "Wartet auf dich" from <c>import/waiting</c> (the rows of this library,
/// an open review "Weiter prüfen"), the adapter of MatPhoto's review both ways (<see cref="MatPhotoImports"/>), a waiting folder sorted end to end (asked while
/// it analyses, edits sent before a move, a new album, a merge, a file skipped, the run with what still waits), a review reopened and cancelled, a refused
/// decision, and an older MatPhoto (no edits, no import API).
/// </summary>
public sealed class MatPhotoImportTests : IDisposable
{
    private static readonly DateTime Harbour = new(2025, 5, 3, 10, 0, 0);
    private static readonly DateTime Trip = new(2025, 5, 10, 9, 0, 0);

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task What_waits_is_the_rows_of_this_library_and_an_open_review_is_one_to_continue()
    {
        var server = await OpenAsync();
        server.AddWaiting("Backup Lisa iPhone", [("IMG_1.JPG", Harbour, null)], library: "8"); // another library of the account

        var row = Assert.Single(await ImportService.WaitingAsync());
        Assert.Equal(("Backup Anna iPhone", 7, "Imports/Backup Anna iPhone", FakeMatPhoto.LibraryId), (row.Name, row.Count, row.Path, row.Storage));
        Assert.Null(row.LocalPath); // sorted by MatPhoto
        Assert.Null(row.Review);
        Assert.True(ImportService.SortsOnServer);

        var import = await ImportService.SortOnServerAsync(row);
        Assert.Equal(ServerImportState.Analyzing, import.State);
        Assert.Contains("POST import", server.Requests);
        Assert.Equal(["de"], server.Languages); // MatPhoto answers in the language of the program when the account has none (names of places and albums)

        // the folder is held by the open review: listed with nothing left, "Weiter prüfen" opens that review (no second import)
        var held = Assert.Single(await ImportService.WaitingAsync());
        Assert.Equal((0, 7, import.Token), (held.Count, held.Held, held.Review));
        var again = await ImportService.SortOnServerAsync(held);
        Assert.Equal(import.Token, again.Token);
        Assert.Single(server.Requests, request => request == "POST import");

        // asked again while it analyses, then the review – a row without the token is answered the open review too (reopened)
        var review = await ImportService.WaitForServerAsync(import.Token);
        Assert.Equal(ServerImportState.Review, review.State);
        Assert.Equal(import.Token, (await ImportService.SortOnServerAsync(row)).Token);

        // a web upload still under way: its row opens it as it is – nothing waits for it, nothing cancels it
        var upload = server.AddUpload("2026.12.16 Anna Web", [("IMG_W1.JPG", Trip, null), ("IMG_W2.JPG", Trip, null)]);
        var uploading = (await ImportService.WaitingAsync()).Single(waiting => waiting.Name == "2026.12.16 Anna Web");
        Assert.Equal((0, 2, upload), (uploading.Count, uploading.Held, uploading.Review));
        var collecting = await ImportService.SortOnServerAsync(uploading);
        Assert.Equal((ServerImportState.Collecting, false), (collecting.State, collecting.IsWorking));
        Assert.Equal(ServerImportState.Collecting, (await ImportService.WaitForServerAsync(upload)).State);
        Assert.Equal("collecting", server.Import(upload).State);
    }

    [Fact]
    public void The_adapter_reads_matphotos_review_and_sends_only_what_changed()
    {
        var library = new Library { Name = "Familie", Kind = LibraryKind.MatPhoto, RemoteLibraryId = "7", UsesYearFolders = true };
        var dto = JsonSerializer.Deserialize<MatPhotoImportDto>("""
            {
              "token": "abc", "state": "review", "source": { "kind": "storage", "storage": "7", "name": "Familie", "path": "Imports/Backup Anna iPhone", "move": true },
              "total": 6, "done": 6, "imported": 0, "skipped": 1, "failed": 0, "message": null, "target": { "library": "7", "folder": "" },
              "groups": [
                { "id": "5", "position": 2, "name": "2025.05.10 Berlin", "startDate": "2025-05-10T09:00:00", "endDate": null, "place": "Berlin", "reason": "place",
                  "reasonText": "Zeit und Ort", "include": false, "existingAlbum": null, "itemCount": 2, "fate": "reject", "items": [
                    { "id": "21", "fileName": "IMG_B1.JPG", "kind": "photo", "takenDate": "2025-05-10T09:00:00", "city": "Berlin", "duplicate": false, "state": "ready" },
                    { "id": "22", "fileName": "Screenshot_1.png", "kind": "photo", "takenDate": null, "city": null, "duplicate": false, "state": "ready", "fate": "discard",
                      "rule": { "reason": "Bildschirmfotos", "then": "discard", "dismissed": false }, "hasThumb": false } ] },
                { "id": "4", "position": 1, "name": "2025.05.03 Hamburg", "startDate": "2025-05-03T10:00:00", "place": "Hamburg", "reason": "time", "include": true,
                  "existingAlbum": { "id": "a2", "library": "7", "path": "2025/2025.05.03 Wanderung im Harz" }, "itemCount": 2, "fate": "import", "items": [
                    { "id": "11", "fileName": "IMG_A1.JPG", "kind": "photo", "takenDate": "2025-05-03T10:00:00", "duplicate": false, "state": "ready", "fate": "skip" },
                    { "id": "12", "fileName": "CLIP.MOV", "kind": "video", "takenDate": "2025-05-03T11:00:00", "duplicate": false, "state": "ready" } ] }
              ],
              "albumChoices": [ { "id": "a1", "library": "7", "path": "2024/2024.07.14 Sommer am See", "name": "2024.07.14 Sommer am See", "startDate": "2024-07-14T00:00:00" },
                                { "id": "b1", "library": "8", "path": "2024/2024.07.14 Bei Oma", "name": "2024.07.14 Bei Oma" } ],
              "duplicates": [ { "id": "30", "fileName": "IMG_2041.JPG", "kind": "photo", "duplicate": true, "state": "ready" } ],
              "unreadable": [ { "id": "31", "fileName": "kaputt.jpg", "kind": "photo", "duplicate": false, "state": "failed", "error": null } ],
              "inPlace": false, "inbox": true, "canSkip": true, "waiting": 0
            }
            """, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        var plan = MatPhotoImports.ToImport(dto, library).Plan;

        // the albums in MatPhoto's order, a group switched off is skipped (its fate kept for later), names as date + title
        Assert.Equal(["4", "5"], plan.Groups.Select(group => group.Key));
        var (harbour, berlin) = (plan.Groups[0], plan.Groups[1]);
        Assert.Equal((new DateOnly(2025, 5, 3), "Wanderung im Harz", ImportReason.Time, "2025/2025.05.03 Wanderung im Harz"), (harbour.Date, harbour.Title, harbour.Reason, harbour.ExistingAlbumPath));
        Assert.Equal((ImportFate.Skip, ImportReason.Place, "Berlin"), (berlin.Fate, berlin.Reason, berlin.Place));

        // a file's own fate: skip is the person's; a discard holds in a skipped album as MatPhoto runs it, also the one its rule gave; its rule in "Aussortieren"
        var skipped = harbour.Items[0];
        Assert.Equal(("11", ImportFate.Skip, true), (skipped.SourcePath, skipped.Fate, skipped.FateChosen));
        Assert.Equal(MediaKind.Video, harbour.Items[1].Kind);
        var screenshot = berlin.Items[1];
        Assert.Equal((ImportFate.Discard, true, InboxRuleAction.Discard, "Bildschirmfotos", true, false), (screenshot.Fate, screenshot.FateChosen, screenshot.RuleAction, screenshot.RuleReason, screenshot.IsCleanup, screenshot.HasThumbnail));
        Assert.Equal(ImportFate.Discard, berlin.FateOf(screenshot));
        Assert.Equal(berlin.Items[0].TakenDate, berlin.Items.Min(item => item.TakenDate)); // a file without a date takes its album's
        Assert.Equal(new DateTime(2025, 5, 10, 9, 0, 0), screenshot.TakenDate);

        // the target, what is left out, the albums of THIS library (with their ids), what the review may do
        Assert.Equal((AlbumPlace.LibraryTopPath, "Imports/Backup Anna iPhone", true, "abc", true, true), (plan.Into, plan.SourceFolder, plan.InPlace, plan.Token, plan.SkipsFiles, plan.MovesFiles));
        Assert.True(Assert.Single(plan.Duplicates).IsDuplicate);
        Assert.Equal("nicht lesbar", Assert.Single(plan.Unreadable).Error);
        Assert.Equal(["a1", "a2"], plan.ServerAlbums.Select(album => album.Id).Order());
        Assert.Equal(["2024/2024.07.14 Sommer am See", "2025/2025.05.03 Wanderung im Harz"], ImportService.AlbumChoicePaths(plan, new DateOnly(2024, 7, 1)));

        // nothing changed: every album as it is (no name), no file
        var unchanged = MatPhotoImports.ToDecision(plan, plan, library, start: false);
        Assert.Equal(("7", ""), (unchanged.Target!.Library, unchanged.Target.Folder));
        Assert.Equal([new MatPhotoDecisionGroup("4", null, true, "a2", "import"), new MatPhotoDecisionGroup("5", null, false, null, null)], unchanged.Groups);
        Assert.Empty(unchanged.Items);

        // the person's edits: Berlin switched on as a new album named anew, Hamburg into another album, a file taken out of "Aussortieren", one following its album
        var edited = plan with
        {
            Into = "2024",
            Groups =
            [
                harbour with { ExistingAlbumPath = "2024/2024.07.14 Sommer am See", Items = [harbour.Items[0] with { Fate = null, FateChosen = false }, harbour.Items[1]] },
                berlin with { Fate = ImportFate.Discard, Title = "Ausflug", TitleEdited = true, Items = [berlin.Items[0], screenshot with { Fate = null, RuleDismissed = true }] },
            ],
        };
        var decision = MatPhotoImports.ToDecision(edited, plan, library, start: true);
        Assert.True(decision.Start);
        Assert.Equal("2024", decision.Target!.Folder);
        Assert.Equal([new MatPhotoDecisionGroup("4", null, true, "a1", "import"), new MatPhotoDecisionGroup("5", "2025.05.10 Ausflug", true, null, "discard")], decision.Groups);
        Assert.Equal([new MatPhotoDecisionItem("11", null, null), new MatPhotoDecisionItem("22", null, true)], decision.Items);

        // on the wire: camelCase, the nulls sent (existingAlbum null is a new folder)
        var json = JsonSerializer.Serialize(decision, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"groups\":[{\"id\":\"4\",\"name\":null,\"include\":true,\"existingAlbum\":\"a1\",\"fate\":\"import\"}", json, StringComparison.Ordinal);
        Assert.Contains("{\"id\":\"22\",\"fate\":null,\"dismissed\":true}", json, StringComparison.Ordinal);
        Assert.Contains("\"start\":true", json, StringComparison.Ordinal);

        // an album MatPhoto does not offer is refused here, before anything is sent
        var unknown = edited with { Groups = [harbour with { ExistingAlbumPath = "2024/2024.07.14 Bei Oma" }] };
        Assert.Equal("Album", Assert.Throws<BusinessException>(() => MatPhotoImports.ToDecision(unknown, plan, library, start: false)).Field);

        // an older MatPhoto (no canSkip): no move, no skip of a file; its import of an import folder is not in place (no inbox)
        var older = MatPhotoImports.ToImport(dto with { CanSkip = null, Inbox = null, Waiting = null }, library).Plan;
        Assert.Equal((false, false, false, true, false), (older.ServerEdits, older.SkipsFiles, older.MovesFiles, older.CanSkip, older.InPlace));
        Assert.Equal(("", "2024"), (MatPhotoImports.ServerFolder(AlbumPlace.LibraryTopPath), MatPhotoImports.ServerFolder("2024")));
        Assert.Equal("", MatPhotoImports.PlaceOf("", usesYearFolders: false));
    }

    [Fact]
    public void A_folder_per_year_stays_with_the_target_of_matphotos_review()
    {
        var library = new Library { Name = "Familie", Kind = LibraryKind.MatPhoto, RemoteLibraryId = "7", UsesYearFolders = true };
        MatPhotoImportDto Import(string folder, bool? years, string more = "") => JsonSerializer.Deserialize<MatPhotoImportDto>($$"""
            { "token": "abc", "state": "review", "target": { "library": "7", "folder": "{{folder}}"{{(years is { } on ? $", \"yearFolders\": {(on ? "true" : "false")}" : "")}} }, "canSkip": true{{more}},
              "groups": [ { "id": "5", "position": 1, "name": "2025.05.10 Berlin", "include": true, "items": [ { "id": "21", "fileName": "A.JPG", "state": "imported" } ] } ] }
            """, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        // the place of "Neue Alben in" as MatPhoto writes it, and what goes back to it
        foreach (var (folder, years, into) in new[] { ("", true, "{year}"), ("Fotos", true, "Fotos/{year}"), ("", false, AlbumPlace.LibraryTopPath), ("Fotos", false, "Fotos") })
        {
            var plan = MatPhotoImports.ToImport(Import(folder, years), library).Plan;
            Assert.Equal((into, true), (plan.Into, plan.ServerYears));
            var target = MatPhotoImports.ToDecision(plan, plan, library, start: false).Target!;
            Assert.Equal((folder, years), (target.Folder, target.YearFolders));
        }

        // an older MatPhoto makes none and is sent none
        var older = MatPhotoImports.ToImport(Import("", null), library).Plan;
        Assert.Equal((AlbumPlace.LibraryTopPath, false), (older.Into, older.ServerYears));
        Assert.DoesNotContain("yearFolders", JsonSerializer.Serialize(MatPhotoImports.ToDecision(older, older, library, start: false), new JsonSerializerOptions(JsonSerializerDefaults.Web)), StringComparison.Ordinal);

        // the path of a new album, as MatPhoto makes it: the year of its date, else the one its name begins with, else none
        var berlin = older.Groups[0];
        Assert.Equal("2025/2025.05.10 Berlin", ImportService.ServerAlbumPath(berlin, "{year}"));
        Assert.Equal("Fotos/2025/2025.05.10 Berlin", ImportService.ServerAlbumPath(berlin, "Fotos/{year}"));
        Assert.Equal("2025.05.10 Berlin", ImportService.ServerAlbumPath(berlin, AlbumPlace.LibraryTopPath));
        Assert.Equal("2024/2024 Bildschirmfotos", ImportService.ServerAlbumPath(berlin with { Date = null, Title = "2024 Bildschirmfotos" }, "{year}"));
        Assert.Equal("Ohne Datum", ImportService.ServerAlbumPath(berlin with { Date = null, Title = "Ohne Datum" }, "{year}"));

        // where the files went: as MatPhoto says it (of this library), an older one says nothing
        var made = Import("", true, """, "albums": [ { "library": "7", "path": "2025/2025.05.10 Berlin", "name": "2025.05.10 Berlin", "count": 1, "cover": "9" }, { "library": "8", "path": "2025/Bei Oma" } ]""");
        Assert.Equal(["2025/2025.05.10 Berlin"], MatPhotoImports.ToImport(made with { State = "done" }, library).Albums);
        Assert.Equal(["2025.05.10 Berlin"], MatPhotoImports.ToImport(Import("", null) with { State = "done" }, library).Albums);
    }

    [Fact]
    public async Task A_waiting_folder_is_sorted_by_matphoto_with_moves_a_new_album_a_merge_and_a_skipped_file_that_waits_on()
    {
        var server = await OpenAsync();
        var row = Assert.Single(await ImportService.WaitingAsync());
        var progress = new List<WorkProgress>();
        var import = await ImportService.WaitForServerAsync((await ImportService.SortOnServerAsync(row)).Token, new SyncProgress(progress.Add));
        Assert.Contains(progress, work => work.Total == 7);
        var plan = import.Plan;
        Assert.Equal(ServerImportState.Review, import.State);
        Assert.Equal((LibraryService.Current!.Id, true), (plan.LibraryId, plan.InPlace));

        // the day of the hike goes into the hike's album, the trip is a new album; the screenshot in "Aussortieren"; IMG_2041 is in the library
        Assert.Equal(2, plan.Groups.Count);
        var (harbour, trip) = (plan.Groups[0], plan.Groups[1]);
        Assert.Equal("2025/2025.05.03 Wanderung im Harz", harbour.ExistingAlbumPath);
        Assert.Equal((new DateOnly(2025, 5, 10), "Berlin", ""), (trip.Date, trip.Title, trip.ExistingAlbumPath));
        Assert.Equal("Screenshot_1.png", Assert.Single(plan.Cleanup).FileName);
        Assert.Equal("IMG_2041.JPG", Assert.Single(plan.Duplicates).FileName);
        string Id(ImportPlan of, string name) => of.Groups.SelectMany(group => group.Items).Single(item => item.FileName == name).SourcePath;

        // the pictures come from MatPhoto (none asked of a file it has none of)
        Assert.NotNull(await ImportService.ThumbnailAsync(plan, harbour.Items[0]));
        Assert.NotNull(await ImportService.PreviewAsync(plan, harbour.Items[0]));
        var noThumb = trip.Items.Single(item => item.FileName == "IMG_B2.JPG");
        Assert.False(noThumb.HasThumbnail);
        Assert.Null(await ImportService.ThumbnailAsync(plan, noThumb));
        Assert.DoesNotContain(server.Requests, request => request.EndsWith($"/items/{noThumb.SourcePath}/thumb", StringComparison.Ordinal));

        // edits not sent yet (the trip renamed, a photo skipped) go with the move: decide (start false) before it
        plan = plan with
        {
            Groups =
            [
                harbour with { Items = [.. harbour.Items.Select(item => item.FileName == "IMG_A3.JPG" ? item with { Fate = ImportFate.Skip, FateChosen = true } : item)] },
                trip with { Title = "Ausflug", TitleEdited = true },
            ],
        };
        var moved = await ImportService.MoveOnServerAsync(plan, [Id(plan, "IMG_B2.JPG")], harbour.Key);
        Assert.Equal(["POST import/" + import.Token + "/decide", "POST import/" + import.Token + "/move"], server.Requests.Where(request => request.StartsWith("POST import/", StringComparison.Ordinal)).TakeLast(2));
        var sent = server.Decisions[^1];
        Assert.False(sent["start"]!.GetValue<bool>());
        Assert.Equal("2025.05.10 Ausflug", sent["groups"]![1]!["name"]!.GetValue<string>());
        Assert.Equal("skip", Assert.Single(sent["items"]!.AsArray())!["fate"]!.GetValue<string>());
        Assert.Equal([4, 2], moved.Plan.Groups.Select(group => group.Items.Count));
        Assert.Equal(("Ausflug", ImportFate.Skip), (moved.Plan.Groups[1].Title, moved.Plan.Groups[0].FateOf(moved.Plan.Groups[0].Items.Single(item => item.FileName == "IMG_A3.JPG"))));

        // a new album of a photo right after its album, named; merged back
        var created = await ImportService.MoveOnServerAsync(moved.Plan, [Id(moved.Plan, "IMG_A1.JPG")], null, "Hafen");
        Assert.Equal([harbour.Key, created.Plan.Groups[1].Key, trip.Key], created.Plan.Groups.Select(group => group.Key));
        Assert.Equal(("Hafen", 1), (created.Plan.Groups[1].Title, created.Plan.Groups[1].Items.Count));
        var merged = await ImportService.MergeOnServerAsync(created.Plan, created.Plan.Groups[1].Key, harbour.Key);
        Assert.Equal([harbour.Key, trip.Key], merged.Plan.Groups.Select(group => group.Key));
        Assert.Equal(["IMG_A1.JPG", "IMG_A2.JPG", "IMG_A3.JPG", "IMG_B2.JPG"], merged.Plan.Groups[0].Items.Select(item => item.FileName).Order());

        // "Importieren": the run, asked until it is done; the photos into their albums and the index – also when MatPhoto's scan records them only some looks
        // at its change feed after it said done –, the skipped one waits, the duplicate is gone
        server.ScanRoundsAfterRun = 3;
        var result = await ImportService.RunOnServerAsync(merged.Plan);
        Assert.Equal((5, 1, 0), (result.Imported, result.Waiting, result.Failed));
        Assert.Equal(["2025/2025.05.03 Wanderung im Harz", "2025.05.10 Ausflug"], result.Albums);
        Assert.Equal("2025.05.10 Ausflug", TestData.Photo("IMG_B1.JPG").Path.Split('/')[0]);
        Assert.Equal("2025/2025.05.03 Wanderung im Harz", TestData.Photo("IMG_B2.JPG").Path[..^"/IMG_B2.JPG".Length]);
        Assert.Equal(["IMG_A3.JPG"], server.WaitingFiles("Backup Anna iPhone"));
        var waits = Assert.Single(await ImportService.WaitingAsync());
        Assert.Equal((1, (string?)null), (waits.Count, waits.Review));

        // "Zuletzt importiert" has it, named after its folder – only the imports of this library (MatPhoto's path and library, since 16.12.2026)
        server.AddDoneImport(FakeMatPhoto.OtherLibraryId, "Backup Lisa iPhone");
        var run = Assert.Single(await ImportService.HistoryAsync(8));
        Assert.Equal((import.Token, 5, "Backup Anna iPhone"), (run.Token, run.Imported, run.Source));

        // an older MatPhoto names it after its storage and lists the imports of every library of the account
        server.HistoryTellsFolder = false;
        Assert.Equal(["Anderswo", "Familie"], (await ImportService.HistoryAsync(8)).Select(row => row.Source).Order());
        Assert.Equal("Backup Anna iPhone", MatPhotoImports.ToRun(new MatPhotoImportRowDto { Source = "Familie", Path = "Imports/Backup Anna iPhone/" }, Guid.Empty).Source);
        var elsewhere = MatPhotoImports.ToRun(new MatPhotoImportRowDto { Source = "Anderswo" }, Guid.Empty);
        Assert.Equal("Anderswo", elsewhere.Source);
    }

    [Fact]
    public async Task In_a_skipped_album_a_discard_of_a_rule_and_a_photo_the_person_imports_act_as_matphoto_runs_them_and_a_rejection_of_a_rule_waits()
    {
        var server = await OpenAsync();
        server.Rules.Clear();
        server.Rules.Add(("Screenshot", "Bildschirmfotos", "discard"));
        server.Rules.Add(("IMG_B2", "Kassenzettel", "reject"));
        var row = Assert.Single(await ImportService.WaitingAsync());
        var plan = (await ImportService.WaitForServerAsync((await ImportService.SortOnServerAsync(row)).Token)).Plan;

        // the trip skipped, one of its photos imported by the person: the review shows what MatPhoto will do, also after its answer
        var trip = plan.Groups[1];
        var skipped = trip with { Fate = ImportFate.Skip, Items = [.. trip.Items.Select(item => item.FileName == "IMG_B1.JPG" ? item with { Fate = ImportFate.Import, FateChosen = true } : item)] };
        (string, ImportFate)[] shown = [("IMG_B1.JPG", ImportFate.Import), ("IMG_B2.JPG", ImportFate.Skip), ("Screenshot_1.png", ImportFate.Discard)];
        Assert.Equal(shown, skipped.Items.Select(item => (item.FileName, skipped.FateOf(item))));
        var saved = (await ImportService.SaveOnServerAsync(plan with { Groups = [plan.Groups[0], skipped] })).Plan.Groups[1];
        Assert.Equal(shown, saved.Items.Select(item => (item.FileName, saved.FateOf(item))));

        // a scan of MatPhoto that does not come: the result after the patience, the photos come with a later look
        ImportService.ServerArrivalPatience = TimeSpan.FromMilliseconds(100);
        server.ScanRoundsAfterRun = 1_000_000;
        var result = await ImportService.RunOnServerAsync(plan with { Groups = [plan.Groups[0], skipped] });
        Assert.Equal((4, 1, 1), (result.Imported, result.Discarded, result.Waiting));
        Assert.Equal(["IMG_B2.JPG"], server.WaitingFiles("Backup Anna iPhone"));
        Assert.Equal(3, CatalogService.Count(PhotoScope.Everything));
    }

    [Fact]
    public async Task An_album_of_another_library_the_web_chose_is_kept_through_every_decision_and_named_nowhere_in_this_library()
    {
        var server = await OpenAsync();
        var row = Assert.Single(await ImportService.WaitingAsync());
        var import = await ImportService.WaitForServerAsync((await ImportService.SortOnServerAsync(row)).Token);
        server.PutIntoAlbum(import.Token, 1, FakeMatPhoto.OtherLibraryAlbumId);
        var plan = (await ImportService.ServerImportAsync(import.Token)).Plan;
        var trip = plan.Groups[1];
        Assert.Equal((FakeMatPhoto.OtherLibraryAlbumId, FakeMatPhoto.OtherLibraryAlbumPath, ""), (trip.OtherLibraryAlbum?.Id, trip.OtherLibraryAlbum?.Path, trip.ExistingAlbumPath));
        Assert.DoesNotContain(plan.ServerAlbums, album => album.Id == FakeMatPhoto.OtherLibraryAlbumId);

        // a file skipped and saved, a photo moved in: the album stays the other library's
        var saved = await ImportService.SaveOnServerAsync(plan with { Groups = [plan.Groups[0], trip with { Items = [trip.Items[0] with { Fate = ImportFate.Skip, FateChosen = true }, .. trip.Items.Skip(1)] }] });
        Assert.Equal(FakeMatPhoto.OtherLibraryAlbumId, server.Import(import.Token).Groups[1].Album);
        var moved = await ImportService.MoveOnServerAsync(saved.Plan, [saved.Plan.Groups[0].Items[0].SourcePath], trip.Key);
        Assert.Equal((FakeMatPhoto.OtherLibraryAlbumId, FakeMatPhoto.OtherLibraryAlbumId), (server.Import(import.Token).Groups[1].Album, moved.Plan.Groups[1].OtherLibraryAlbum?.Id));

        // imported: its files went into the other library – the result names only the album of this library
        var result = await ImportService.RunOnServerAsync(moved.Plan);
        Assert.Equal(["2025/2025.05.03 Wanderung im Harz"], result.Albums);
        Assert.Equal(5, result.Imported);
        Assert.Equal(5, CatalogService.Count(PhotoScope.Everything)); // the hike's two photos came into this library, the trip's went to the other

        // "Neues Album" instead: nothing of the other library sent
        Assert.Null(MatPhotoImports.ToDecision(plan with { Groups = [plan.Groups[0], trip with { OtherLibraryAlbum = null }] }, plan, LibraryService.Current!, start: false).Groups[1].ExistingAlbum);
    }

    [Fact]
    public async Task Matphotos_target_folder_where_no_album_lies_yet_stays_the_target()
    {
        var server = await OpenAsync();
        server.DefaultTargetFolder = "Neu importiert";
        var row = Assert.Single(await ImportService.WaitingAsync());
        var plan = (await ImportService.WaitForServerAsync((await ImportService.SortOnServerAsync(row)).Token)).Plan;

        Assert.Equal("Neu importiert", plan.Into);
        var places = ImportService.IntoChoices(plan);
        Assert.Equal(("Neu importiert", "Neu importiert"), (places[1].Path, places[1].Name));
        Assert.Single(places, place => place.Path == "Neu importiert");
        await ImportService.SaveOnServerAsync(plan);
        Assert.Equal("Neu importiert", server.Decisions[^1]["target"]!["folder"]!.GetValue<string>());

        // a review of this computer offers no such place
        Assert.DoesNotContain(ImportService.IntoChoices(plan with { Token = null }), place => place.Path == "Neu importiert");
    }

    [Fact]
    public async Task A_refused_decision_saves_nothing_and_a_cancel_lets_the_files_wait()
    {
        var server = await OpenAsync();
        var row = Assert.Single(await ImportService.WaitingAsync());
        var import = await ImportService.WaitForServerAsync((await ImportService.SortOnServerAsync(row)).Token);
        var plan = import.Plan;

        // the trip without a name: MatPhoto refuses it on its album – nothing of the request saved (the hike's album choice neither)
        var nameless = plan with
        {
            Groups = [plan.Groups[0] with { ExistingAlbumPath = "" }, plan.Groups[1] with { Date = null, Title = "", TitleEdited = true }],
        };
        var refused = await Assert.ThrowsAsync<BusinessException>(() => ImportService.RunOnServerAsync(nameless));
        Assert.Equal(("Bitte das Album benennen.", "group:" + plan.Groups[1].Key), (refused.Message, refused.Field));
        var kept = server.Import(import.Token);
        Assert.Equal(("review", "2025.05.10 Berlin", plan.ServerAlbums.Single(album => album.Path == plan.Groups[0].ExistingAlbumPath).Id), (kept.State, kept.Groups[1].Name, kept.Groups[0].Album));

        // MatPhoto refuses an album without a name on every decision, also when nothing starts (a save for later, the save before a move)
        Assert.Equal("group:" + plan.Groups[1].Key, (await Assert.ThrowsAsync<BusinessException>(() => ImportService.SaveOnServerAsync(nameless))).Field);
        Assert.Equal("group:" + plan.Groups[1].Key,
            (await Assert.ThrowsAsync<BusinessException>(() => ImportService.MoveOnServerAsync(nameless, [plan.Groups[0].Items[0].SourcePath], plan.Groups[1].Key))).Field);
        Assert.Equal(2, server.Import(import.Token).Groups.Count);

        // saved for later: the review is MatPhoto's as it was left, reopened from "Wartet auf dich"
        await ImportService.SaveOnServerAsync(plan with { Groups = [plan.Groups[0], plan.Groups[1] with { Fate = ImportFate.Skip }] });
        Assert.False(server.Import(import.Token).Groups[1].Include);
        var reopened = await ImportService.SortOnServerAsync(Assert.Single(await ImportService.WaitingAsync()));
        Assert.Equal((import.Token, ImportFate.Skip), (reopened.Token, reopened.Plan.Groups[1].Fate));

        // cancelled: nothing imported, every file waits again (cancelled once more: MatPhoto says yes again)
        await ImportService.CancelOnServerAsync(import.Token);
        Assert.Equal("cancelled", server.Import(import.Token).State);
        await ImportService.CancelOnServerAsync(import.Token);
        var again = Assert.Single(await ImportService.WaitingAsync());
        Assert.Equal((7, (string?)null), (again.Count, again.Review));
        Assert.Equal(3, CatalogService.Count(PhotoScope.Everything));
    }

    [Fact]
    public async Task An_older_matphoto_offers_no_moving_or_skipping_of_files_and_says_so()
    {
        // older than 15.12.2026: no canSkip – no move, merge, skip of a file or preview (MatPhoto has no route for them: never asked)
        var server = await OpenAsync();
        server.KnowsImportEdits = false;
        var row = Assert.Single(await ImportService.WaitingAsync());
        var plan = (await ImportService.WaitForServerAsync((await ImportService.SortOnServerAsync(row)).Token)).Plan;
        Assert.Equal((false, false, false, false), (plan.ServerEdits, plan.SkipsFiles, plan.MovesFiles, plan.InPlace));
        Assert.NotNull(await ImportService.PreviewAsync(plan, plan.Groups[0].Items[0])); // its thumbnail instead
        Assert.DoesNotContain(server.Requests, request => request.EndsWith("/preview", StringComparison.Ordinal));

        // a group id MatPhoto does not have (a review sent after another device changed it) is passed over; one that is no number refused
        var saved = await ImportService.SaveOnServerAsync(plan with { Groups = [.. plan.Groups, plan.Groups[1] with { Key = "999", Fate = ImportFate.Skip }] });
        Assert.Equal(plan.Groups.Select(group => group.Key), saved.Plan.Groups.Select(group => group.Key));
        Assert.Equal("groups", (await Assert.ThrowsAsync<BusinessException>(() => ImportService.SaveOnServerAsync(plan with { Groups = [plan.Groups[0] with { Key = "manual:1" }] }))).Field);

        // one without the import API (every route of it unknown: its sign-in answers 401): nothing waits, the history is this computer's
        server.KnowsImports = false;
        Assert.Empty(await ImportService.WaitingAsync());
        Assert.Empty(await ImportService.HistoryAsync(8));
    }

    /// <summary>The library "Familie" of a MatPhoto (three photos) open, with a phone's backup waiting in its import folder: two days, a screenshot, a duplicate.</summary>
    private static async Task<FakeMatPhoto> OpenAsync()
    {
        var server = new FakeMatPhoto();
        server.AddWaiting("Backup Anna iPhone",
        [
            ("IMG_A1.JPG", Harbour, "Hamburg"),
            ("IMG_A2.JPG", Harbour.AddHours(1), "Hamburg"),
            ("IMG_A3.JPG", Harbour.AddHours(2), null),
            ("IMG_B1.JPG", Trip, "Berlin"),
            ("IMG_B2.JPG", Trip.AddHours(1), "Berlin"),
            ("Screenshot_1.png", Trip.AddHours(2), null),
            ("IMG_2041.JPG", new DateTime(2024, 7, 14, 10, 12, 5), null),
        ], noThumb: ["IMG_B2.JPG"]);
        MatPhotoClient.HandlerFactory = () => server;
        var library = LibraryService.Save(new LibraryInput
        {
            Name = "Familie",
            Kind = LibraryKind.MatPhoto,
            ServerUrl = "https://photo.example.com",
            RemoteLibraryId = FakeMatPhoto.LibraryId,
            AccountName = "anna@example.com",
            Token = FakeMatPhoto.Token,
        });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        return server;
    }

    [Fact]
    public async Task An_english_program_asks_matphoto_in_english_and_shows_its_names_of_places_as_they_come()
    {
        using (GermanTexts.English())
        {
            var server = await OpenAsync();
            var row = Assert.Single(await ImportService.WaitingAsync());
            var plan = (await ImportService.WaitForServerAsync((await ImportService.SortOnServerAsync(row)).Token)).Plan!;
            Assert.Equal(["en"], server.Languages);

            // MatPhoto names the places (in the language it was asked in): the review shows them as they come, never named again here
            Assert.Contains(plan.Groups, group => group.Places.SequenceEqual(["Hamburg"]));
            Assert.Contains(plan.Groups, group => group.Place == "Berlin");
        }
    }

    /// <summary>Reports at once (a <see cref="Progress{T}"/> posts to the thread pool, after the call may have returned).</summary>
    private sealed class SyncProgress(Action<WorkProgress> report) : IProgress<WorkProgress>
    {
        public void Report(WorkProgress value) => report(value);
    }
}

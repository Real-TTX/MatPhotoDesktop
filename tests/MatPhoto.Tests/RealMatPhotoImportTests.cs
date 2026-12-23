using System.Text;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;
using MatPhoto.Core.Sources;
using Xunit.Abstractions;

namespace MatPhoto.Tests;

/// <summary>
/// MatPhoto's import of a MatPhoto library against a REAL MatPhoto – only when asked for: <c>MATPHOTO_REAL_SERVER</c> (its address,
/// <c>http://10.10.238.204:14830</c>), <c>MATPHOTO_REAL_TOKEN</c> (a device token of an account that may change the library) and <c>MATPHOTO_REAL_FOLDER</c>
/// (a folder of an import folder that waits, its path <c>Imports/Desktop Test 1</c> or its name: two days of photos, one with at least four, the other with at
/// least three – a fresh copy every run, it is sorted for real). The desktop's own code end to end, as the import page drives it: "Wartet auf dich",
/// "Einsortieren", the review MatPhoto analysed, a skip, a move, a new album, a merge, a skipped album with a photo imported, one rejected and one discarded
/// out of it, a rule's rejection waiting with its skipped album and one taken back ("Wie das Album"), the run, the history, what still waits and a review
/// reopened. What the review shows before the run is what MatPhoto does. Never against a MatPhoto in use; CI never runs it.
/// </summary>
public sealed class RealMatPhotoImportTests(ITestOutputHelper output) : IDisposable
{
    private static readonly string? Server = Environment.GetEnvironmentVariable("MATPHOTO_REAL_SERVER");
    private static readonly string? Token = Environment.GetEnvironmentVariable("MATPHOTO_REAL_TOKEN");
    private static readonly string? Folder = Environment.GetEnvironmentVariable("MATPHOTO_REAL_FOLDER");

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [RealMatPhotoFact]
    public async Task A_waiting_folder_is_sorted_by_the_real_matphoto_as_the_review_of_the_desktop_shows_it()
    {
        ImportService.ServerPollInterval = TimeSpan.FromMilliseconds(500);
        ImportService.ServerArrivalPatience = TimeSpan.FromSeconds(60); // as the app: the scan of a library with thousands of photos takes its time
        var (library, remote, path) = await OpenAsync();

        // "Wartet auf dich": the folder's row, sorted by MatPhoto (a review an earlier run left open is cancelled first)
        var row = await RowAsync(path);
        Assert.True(ImportService.SortsOnServer);
        Assert.Null(row.LocalPath);
        Assert.Equal(remote, row.Storage);
        if (row.Review is { } left)
        {
            output.WriteLine($"an open review of the folder cancelled first: {left}");
            await ImportService.CancelOnServerAsync(left);
            row = await RowAsync(path);
        }

        Assert.Null(row.Review);
        Assert.True(row.Count > 0, $"nothing waits in {path}");

        string? open = null;
        try
        {
            // "Einsortieren": MatPhoto analyses, asked until the review waits
            var progress = new List<WorkProgress>();
            var started = await ImportService.SortOnServerAsync(row);
            open = started.Token;
            var import = await ImportService.WaitForServerAsync(open, new SyncProgress(progress.Add));
            Assert.Equal(ServerImportState.Review, import.State);
            Assert.Contains(progress, work => work.Total == row.Count);
            var plan = import.Plan;
            Report("the review as MatPhoto analysed it", plan);

            // the adapter's plan: this library, the folder, MatPhoto's edits, every waiting file once (albums, duplicates, unreadable)
            Assert.Equal((library.Id, open, path, true, true, true, true, true), (plan.LibraryId, plan.Token, plan.SourceFolder, plan.InPlace, plan.ServerEdits, plan.CanSkip, plan.SkipsFiles, plan.MovesFiles));
            Assert.Equal(row.Count, plan.FileCount);
            Assert.All(plan.Groups, group => Assert.NotEmpty(group.Items));
            Assert.Equal(plan.Groups.Count, plan.Groups.Select(group => group.Key).Distinct().Count());
            var ids = plan.Groups.SelectMany(group => group.Items).Concat(plan.Duplicates).Concat(plan.Unreadable).Select(item => item.SourcePath).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());
            Assert.All(plan.Groups, group => Assert.True(group.Date is not null || group.Title.Length > 0, $"group {group.Key} has no name"));
            Assert.All(plan.Groups.Where(group => group.ExistingAlbumPath.Length > 0), group => Assert.Contains(plan.ServerAlbums, album => album.Path == group.ExistingAlbumPath));

            // the folder is held by the review: listed with nothing left; "Weiter prüfen" and "Einsortieren" of a row without the token open this review
            var held = await RowAsync(path);
            Assert.Equal((0, row.Count, open), (held.Count, held.Held, held.Review));
            Assert.Equal(open, (await ImportService.SortOnServerAsync(held)).Token);
            Assert.Equal(open, (await ImportService.SortOnServerAsync(held with { Review = null })).Token);

            // the pictures of the review: MatPhoto's thumbnail and preview, both JPEG
            var pictured = plan.Groups.SelectMany(group => group.Items).First(item => item.Kind == MediaKind.Photo && item.HasThumbnail);
            AssertJpeg(await ImportService.ThumbnailAsync(plan, pictured), "thumbnail");
            AssertJpeg(await ImportService.PreviewAsync(plan, pictured), "preview");

            // two albums of plain photos: A of four photos or more, B of three or more
            static bool Plain(ImportGroup group) => group.Items.All(item => item.Kind == MediaKind.Photo && item.RuleIndex is null && item.Fate is null);
            var a = plan.Groups.FirstOrDefault(group => Plain(group) && group.Items.Count >= 4)
                ?? throw new InvalidOperationException($"{path} needs an album of at least four photos (see the report)");
            var b = plan.Groups.FirstOrDefault(group => group.Key != a.Key && Plain(group) && group.Items.Count >= 3)
                ?? throw new InvalidOperationException($"{path} needs a second album of at least three photos (see the report)");
            var (f1, f2, f3, f4) = (a.Items[0].SourcePath, a.Items[1].SourcePath, a.Items[2].SourcePath, a.Items[3].SourcePath);

            // an album without a name: refused on its album (the review shows it there), nothing of the request saved
            var nameless = plan with { Groups = Replace(Replace(plan.Groups, a with { Date = null, Title = "", TitleEdited = true }), b with { Fate = ImportFate.Skip }) };
            var refused = await Assert.ThrowsAsync<BusinessException>(() => ImportService.SaveOnServerAsync(nameless));
            Assert.Equal("group:" + a.Key, refused.Field);
            Assert.NotEmpty(refused.Message);
            var unchanged = (await ImportService.ServerImportAsync(open)).Plan;
            Assert.Equal((a.Date, a.Title, ImportFate.Import), (Group(unchanged, a.Key).Date, Group(unchanged, a.Key).Title, Group(unchanged, b.Key).Fate));

            // a photo of A skipped (not sent yet) and another moved into B: the skip goes with the decision before the move
            plan = plan with { Groups = Replace(plan.Groups, a with { Items = [.. a.Items.Select(item => item.SourcePath == f1 ? item with { Fate = ImportFate.Skip, FateChosen = true } : item)] }) };
            var moved = (await ImportService.MoveOnServerAsync(plan, [f2], b.Key)).Plan;
            Report("f2 moved into B, f1 skipped", moved);
            Assert.Equal((a.Key, b.Key), (GroupOf(moved, f1).Key, GroupOf(moved, f2).Key));
            Assert.Equal((a.Items.Count - 1, b.Items.Count + 1), (Group(moved, a.Key).Items.Count, Group(moved, b.Key).Items.Count));
            Assert.Equal((ImportFate.Skip, true), (FateOf(moved, f1), Item(moved, f1).FateChosen));
            Assert.Equal(ImportFate.Import, FateOf(moved, f2));
            Assert.Equal((a.Date, a.Title, b.Date, b.Title), (Group(moved, a.Key).Date, Group(moved, a.Key).Title, Group(moved, b.Key).Date, Group(moved, b.Key).Title));

            // "Neues Album aus Auswahl" of two photos of A: a new album right after A, named by MatPhoto after the day of the first
            var created = (await ImportService.MoveOnServerAsync(moved, [f3, f4], null)).Plan;
            Report("a new album of f3 + f4", created);
            var at = created.Groups.ToList().FindIndex(group => group.Key == a.Key);
            var n = created.Groups[at + 1];
            Assert.Equal(new[] { f3, f4 }.Order(StringComparer.Ordinal), n.Items.Select(item => item.SourcePath).Order(StringComparer.Ordinal));
            Assert.DoesNotContain(n.Key, plan.Groups.Select(group => group.Key));
            Assert.Equal((DateOnly.FromDateTime(Item(moved, f3).TakenDate), ImportFate.Import, ""), (n.Date, n.Fate, n.ExistingAlbumPath));
            Assert.Equal(a.Items.Count - 3, Group(created, a.Key).Items.Count);

            // its title typed, then A merged into it: the title goes with the decision before the merge, A is gone, its photos keep their fates (f1 skipped)
            var title = $"Desktop-Test {DateTime.Now:HHmmss}";
            created = created with { Groups = Replace(created.Groups, n with { Title = title, TitleEdited = true }) };
            var merged = (await ImportService.MergeOnServerAsync(created, a.Key, n.Key)).Plan;
            Report("A merged into the new album", merged);
            Assert.DoesNotContain(merged.Groups, group => group.Key == a.Key);
            var album = Group(merged, n.Key);
            Assert.Equal((n.Date, title, a.Items.Count - 1), (album.Date, album.Title, album.Items.Count));
            Assert.Equal(ImportFate.Skip, FateOf(merged, f1));

            // B skipped: the photo moved into it imported by the person, another rejected by the person – both come in –, a third discarded by the person – it
            // goes –; the rest of B waits
            var bNow = Group(merged, b.Key);
            var (f5, f6) = (bNow.Items.First(item => item.SourcePath != f2).SourcePath, bNow.Items.Last(item => item.SourcePath != f2).SourcePath);
            var groups = Replace(merged.Groups, bNow with
            {
                Fate = ImportFate.Skip,
                Items = [.. bNow.Items.Select(item => item.SourcePath == f2 ? item with { Fate = ImportFate.Import, FateChosen = true }
                    : item.SourcePath == f5 ? item with { Fate = ImportFate.Reject, FateChosen = true }
                    : item.SourcePath == f6 ? item with { Fate = ImportFate.Discard, FateChosen = true } : item)],
            });

            // the albums of what a rule rejects (the screenshots of a month): the first skipped – the rule's rejection waits with it –, the files of the second
            // "Wie das Album" (ImportPage.AsTheAlbum: out of "Aussortieren", imported as their album, not rejected)
            var ruled = groups.Where(group => group.Items.Count > 0 && group.Items.All(item => item.IsCleanup && item.RuleAction == InboxRuleAction.Reject)).ToList();
            if (ruled.Count > 0)
            {
                groups = Replace(groups, ruled[0] with { Fate = ImportFate.Skip });
            }

            if (ruled.Count > 1)
            {
                groups = Replace(groups, ruled[1] with { Items = [.. ruled[1].Items.Select(item => item with { Fate = null, FateChosen = false, RuleDismissed = true })] });
            }

            var review = merged with { Groups = groups };
            var shown = Shown(review);
            Assert.Equal((ImportFate.Import, ImportFate.Reject, ImportFate.Discard), (FateOf(review, f2), FateOf(review, f5), FateOf(review, f6)));
            Assert.All(Group(review, b.Key).Items.Where(item => item.SourcePath != f2 && item.SourcePath != f5 && item.SourcePath != f6),
                item => Assert.Equal(ImportFate.Skip, Group(review, b.Key).FateOf(item)));
            Assert.All(ruled.Take(1).SelectMany(group => group.Items), item => Assert.Equal(ImportFate.Skip, GroupOf(review, item.SourcePath).FateOf(item)));
            Assert.All(ruled.Skip(1).Take(1).SelectMany(group => group.Items), item => Assert.Equal(ImportFate.Import, FateOf(review, item.SourcePath)));

            // "Für später speichern": MatPhoto keeps exactly what the review shows
            var saved = (await ImportService.SaveOnServerAsync(review)).Plan;
            Report("saved", saved);
            Assert.Equal(shown, Shown(saved));
            Assert.Equal(review.Cleanup.Select(item => item.SourcePath).Order(StringComparer.Ordinal), saved.Cleanup.Select(item => item.SourcePath).Order(StringComparer.Ordinal));
            Assert.Equal((title, ImportFate.Skip), (Group(saved, n.Key).Title, Group(saved, b.Key).Fate));

            // what the foot of the review says (ImportPage.ShowSummary) is what MatPhoto does
            var imports = saved.Groups.Sum(group => group.ImportCount);
            var rejects = saved.Groups.Sum(group => group.Items.Count(item => group.Imports(item) && group.FateOf(item) == ImportFate.Reject));
            var discards = saved.Groups.Sum(group => group.Items.Count(group.Discards));
            var waits = saved.Groups.Sum(group => group.Items.Count(group.Skips)) + saved.Unreadable.Count;
            var albumPath = ImportService.ServerAlbumPath(Group(saved, n.Key), saved.Into);
            var bGroup = Group(saved, b.Key);
            var bPath = bGroup.ExistingAlbumPath.Length > 0 ? bGroup.ExistingAlbumPath : ImportService.ServerAlbumPath(bGroup, saved.Into);
            var waitingNames = saved.Groups.SelectMany(group => group.Items.Where(group.Skips)).Concat(saved.Unreadable).Select(item => item.FileName).Order(StringComparer.Ordinal).ToList();

            // "Importieren": the run, asked until it is done
            var result = await ImportService.RunOnServerAsync(saved);
            var finished = open;
            open = null;
            output.WriteLine($"result: {result.Imported} imported, {result.Rejected} rejected, {result.Discarded} discarded, {result.Waiting} waiting, {result.Failed} failed; " +
                $"albums {string.Join(", ", result.Albums)}; errors {string.Join(" | ", result.Errors)}");
            Assert.Equal((imports, rejects, discards, waits, 0), (result.Imported, result.Rejected, result.Discarded, result.Waiting, result.Failed));
            Assert.Contains(albumPath, result.Albums);
            Assert.Contains(bPath, result.Albums);

            // the new photos came into the index (MatPhoto's change feed): the new album with every photo of it, B's album with the two out of it
            var index = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items;
            Assert.Equal(Group(saved, n.Key).ImportCount, index.Count(photo => photo.AlbumPath == albumPath));
            Assert.Contains(index, photo => photo.AlbumPath == bPath && photo.Marks.Flag == PhotoFlag.Reject);

            // "Zuletzt importiert": MatPhoto's row named after the folder, with what it imported
            var history = await ImportService.HistoryAsync(50);
            var run = Assert.Single(history, entry => entry.Token == finished);
            Assert.Equal((LibraryLayout.NameOf(path), result.Imported, false, library.Id), (run.Source, run.Imported, run.Cancelled, run.LibraryId));

            // an edit of the review after the run (another device ran it): refused without a field – the page shows the import as MatPhoto has it now
            var late = await Assert.ThrowsAsync<BusinessException>(() => ImportService.MoveOnServerAsync(saved, [f3], b.Key));
            Assert.Null(late.Field);
            Assert.Equal(ServerImportState.Done, (await ImportService.ServerImportAsync(finished!)).State);

            // what was skipped waits under "Wartet auf dich" (no review holds it)
            var after = await RowAsync(path);
            Assert.Equal((result.Waiting, (string?)null, 0), (after.Count, after.Review, after.Held));

            // sorted again: a new review of exactly the files that waited; "Einsortieren" of the row (with and without its token) opens it again
            var again = await ImportService.WaitForServerAsync((await ImportService.SortOnServerAsync(after)).Token);
            open = again.Token;
            Report("sorted again", again.Plan);
            Assert.NotEqual(finished, open);
            Assert.Equal(ServerImportState.Review, again.State);
            Assert.Equal(waitingNames, again.Plan.Groups.SelectMany(group => group.Items).Concat(again.Plan.Duplicates).Concat(again.Plan.Unreadable)
                .Select(item => item.FileName).Order(StringComparer.Ordinal).ToList());
            var reopened = await RowAsync(path);
            Assert.Equal((0, result.Waiting, open), (reopened.Count, reopened.Held, reopened.Review));
            Assert.Equal(open, (await ImportService.SortOnServerAsync(reopened)).Token);
            Assert.Equal(open, (await ImportService.SortOnServerAsync(reopened with { Review = null })).Token);

            // "Import abbrechen": the files wait again
            await ImportService.CancelOnServerAsync(open);
            open = null;
            var last = await RowAsync(path);
            Assert.Equal((result.Waiting, (string?)null), (last.Count, last.Review));
        }
        finally
        {
            if (open is not null)
            {
                // a review the test left open (it failed): cancelled, so the folder waits again as it was
                try
                {
                    await ImportService.CancelOnServerAsync(open);
                }
                catch (Exception ex)
                {
                    output.WriteLine($"the review {open} could not be cancelled: {ex.Message}");
                }
            }
        }
    }

    /// <summary>The library of the folder (the account's row of it in <c>import/waiting</c>) added and opened as the library form does it.</summary>
    private static async Task<(Library Library, string Remote, string Path)> OpenAsync()
    {
        using var client = MatPhotoClient.Create(Server!, Token);
        var wanted = Folder!.Trim().Trim('/');
        var rows = await client.GetWaitingImportsAsync(CancellationToken.None);
        var row = rows.FirstOrDefault(row => row.Path.Trim('/') == wanted) ?? rows.FirstOrDefault(row => row.Name == wanted)
            ?? throw new InvalidOperationException($"\"{wanted}\" does not wait at {Server} (waiting: {string.Join(", ", rows.Select(row => row.Path))})");
        var remote = (await client.GetLibrariesAsync(CancellationToken.None)).Single(found => found.Id == row.Library);
        var library = LibraryService.Save(new LibraryInput
        {
            Name = remote.Name,
            Kind = LibraryKind.MatPhoto,
            ServerUrl = Server!,
            RemoteLibraryId = remote.Id,
            AccountName = "real-server test",
            Token = Token,
            AlbumDateFormat = remote.AlbumDateFormat,
        });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        return (library, remote.Id, row.Path);
    }

    private static async Task<WaitingImport> RowAsync(string path) =>
        (await ImportService.WaitingAsync()).SingleOrDefault(row => row.Path == path) ?? throw new InvalidOperationException($"{path} is not under \"Wartet auf dich\"");

    private static IReadOnlyList<ImportGroup> Replace(IReadOnlyList<ImportGroup> groups, ImportGroup changed) => [.. groups.Select(group => group.Key == changed.Key ? changed : group)];

    private static ImportGroup Group(ImportPlan plan, string key) => plan.Groups.Single(group => group.Key == key);

    private static ImportGroup GroupOf(ImportPlan plan, string id) => plan.Groups.Single(group => group.Items.Any(item => item.SourcePath == id));

    private static ImportItem Item(ImportPlan plan, string id) => plan.Groups.SelectMany(group => group.Items).Single(item => item.SourcePath == id);

    private static ImportFate FateOf(ImportPlan plan, string id) => GroupOf(plan, id).FateOf(Item(plan, id));

    /// <summary>What the review shows of every file: its album and what becomes of it.</summary>
    private static List<(string Id, string Group, ImportFate Fate)> Shown(ImportPlan plan) =>
        [.. plan.Groups.SelectMany(group => group.Items.Select(item => (item.SourcePath, group.Key, group.FateOf(item)))).OrderBy(shown => shown.SourcePath, StringComparer.Ordinal)];

    private static void AssertJpeg(byte[]? picture, string what)
    {
        Assert.True(picture is { Length: > 100 }, $"no {what}");
        Assert.Equal((0xFF, 0xD8), (picture![0], picture[1]));
    }

    private void Report(string step, ImportPlan plan)
    {
        var text = new StringBuilder($"-- {step}: into \"{plan.Into}\", {plan.Duplicates.Count} duplicates, {plan.Unreadable.Count} unreadable\n");
        foreach (var group in plan.Groups)
        {
            text.Append($"  [{group.Key}] {group.Date} \"{group.Title}\" {group.Reason} fate {group.Fate} album \"{group.ExistingAlbumPath}\"\n");
            foreach (var item in group.Items)
            {
                text.Append($"     {item.SourcePath} {item.FileName} {item.TakenDate:yyyy-MM-dd HH:mm} fate {item.Fate}{(item.FateChosen ? " (own)" : "")} rule {item.RuleAction} " +
                    $"{(item.IsCleanup ? "cleanup " : "")}-> {group.FateOf(item)}\n");
            }
        }

        output.WriteLine(text.ToString());
    }

    /// <summary>Reports at once (a <see cref="Progress{T}"/> posts to the thread pool, after the call may have returned).</summary>
    private sealed class SyncProgress(Action<WorkProgress> report) : IProgress<WorkProgress>
    {
        public void Report(WorkProgress value) => report(value);
    }

    private sealed class RealMatPhotoFactAttribute : FactAttribute
    {
        public RealMatPhotoFactAttribute()
        {
            if (string.IsNullOrEmpty(Server) || string.IsNullOrEmpty(Token) || string.IsNullOrEmpty(Folder))
            {
                Skip = "no real MatPhoto (MATPHOTO_REAL_SERVER, MATPHOTO_REAL_TOKEN, MATPHOTO_REAL_FOLDER)";
            }
        }
    }
}

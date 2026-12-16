using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Tests;

/// <summary>
/// The import folder of a folder library (<c>Imports</c>, as MatPhoto's: never scanned, never an album, never a target), "Wartet auf dich", a waiting folder
/// sorted within the library (moved with its sidecars, a journal line the other computers take, skipped files waiting, discarded and known files into the
/// library's trash, the device folder kept), the editing of the review (skip, move, new album, merge – pure functions), a folder that holds the library or lies
/// in it, and a run stopped halfway importing nothing twice.
/// </summary>
public sealed class ImportSortingTests : IDisposable
{
    private static readonly (double Lat, double Lon) Hamburg = (53.55, 10.0);
    private static readonly (double Lat, double Lon) Berlin = (52.52, 13.40);

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task The_import_folder_is_never_scanned_never_an_album_and_never_a_target()
    {
        var library = _data.Samples("NAS");
        InboxCard.Write(Path.Combine(library, "imports", "Backup Anna iPhone", "2025", "2025.05")); // found without case
        await TestData.OpenFolderAsync(library);

        var photos = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items;
        Assert.Equal(17, photos.Count);
        Assert.DoesNotContain(photos, photo => LibraryLayout.IsImportsPath(photo.Path));
        Assert.DoesNotContain(AlbumService.List(), album => LibraryLayout.IsImportsPath(album.Path));
        Assert.DoesNotContain(AlbumService.MoveTargets(), place => LibraryLayout.IsImportsPath(place.Path));
        Assert.DoesNotContain(ImportService.AlbumChoices(null), album => LibraryLayout.IsImportsPath(album.Path));

        // no album gets its name at the top, none goes into it
        Assert.Equal("Title", (await Assert.ThrowsAsync<BusinessException>(() => AlbumService.CreateAsync(null, "Imports"))).Field);
        Assert.Equal("Parent", (await Assert.ThrowsAsync<BusinessException>(() => AlbumService.CreateAsync(null, "Neu", "imports"))).Field);
        Assert.Equal("Parent", (await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MoveAsync("2025/2025.05.03 Wanderung im Harz", "Imports/Backup Anna iPhone"))).Field);

        // an index of before that holds files of it loses them at the next scan
        var store = LibraryService.Session!.Store;
        var lake = TestData.Photo("IMG_2041.JPG");
        store.Move(lake.Path, "Imports/Backup Anna iPhone/IMG_2041.JPG", "Imports/Backup Anna iPhone", "IMG_2041.JPG");
        store.AddFolder("Imports/Backup Anna iPhone");
        await LibraryService.ScanAsync();
        Assert.Equal(17, CatalogService.Count(PhotoScope.Everything));
        Assert.DoesNotContain(CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items, photo => LibraryLayout.IsImportsPath(photo.Path));
        Assert.DoesNotContain(AlbumService.List(), album => LibraryLayout.IsImportsPath(album.Path));
    }

    [Fact]
    public async Task What_waits_are_the_folders_below_the_import_folder_with_their_files()
    {
        var library = Path.Combine(_data.Folder, "NAS");
        InboxCard.Write(Path.Combine(library, "Imports", "Backup Anna iPhone", "2025", "2025.05"));
        InboxCard.Write(Path.Combine(library, "Imports", "2026.12.07 Anna Web"));
        Directory.CreateDirectory(Path.Combine(library, "Imports", "Leer"));
        InboxCard.Write(Path.Combine(library, "Imports", "@eaDir"));
        await TestData.OpenFolderAsync(library);

        var rows = await ImportService.WaitingAsync();

        Assert.Equal(["2026.12.07 Anna Web", "Backup Anna iPhone"], rows.Select(row => row.Name));
        Assert.All(rows, row => Assert.Equal(5, row.Count));
        Assert.All(rows, row => Assert.True(row.Bytes > 0));
        Assert.Equal(("Imports/Backup Anna iPhone", Path.Combine(library, "Imports", "Backup Anna iPhone")), (rows[1].Path, rows[1].LocalPath));
        Assert.Equal(0, CatalogService.Count(PhotoScope.Everything));
    }

    [Fact]
    public async Task A_waiting_folder_is_sorted_within_the_library_moved_with_its_sidecars_and_a_journal_line_and_what_is_skipped_waits()
    {
        var library = _data.Samples("NAS");
        var device = Path.Combine(library, "Imports", "Backup Anna iPhone");
        var month = Path.Combine(device, "2025", "2025.05");
        InboxCard.Write(month);
        var lake = Path.Combine(library, "2024", "2024.07.14 Sommer am See", "IMG_2041.JPG");
        File.Copy(lake, Path.Combine(month, "IMG_2041.JPG")); // the library has it
        XmpSidecar.Write(Path.Combine(month, "IMG_20250503_120000.jpg"), new PhotoMarks { Rating = 4 }, DevelopSettings.Default);
        await TestData.OpenFolderAsync(library);

        // Ben's computer has the library open too
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(library);
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();

        var row = Assert.Single(await ImportService.WaitingAsync());
        Assert.Equal(("Backup Anna iPhone", 6), (row.Name, row.Count));
        var plan = await ImportService.AnalyzeAsync(row.LocalPath!);

        // within the library: grouped by time and place, the folders of the backup name no album; what the library has stays out
        Assert.True(plan.InPlace);
        Assert.DoesNotContain(plan.Groups, group => group.Reason == ImportReason.Folder);
        Assert.Equal("IMG_2041.JPG", Assert.Single(plan.Duplicates).FileName);
        var day = plan.Groups.Single(group => group.Items.Any(item => item.FileName == "IMG_20250503_120000.jpg"));
        Assert.Equal((new DateOnly(2025, 5, 3), 4), (day.Date, day.Items.Count));

        // one photo skipped, one discarded, the screenshots skipped as an album
        var decided = plan with
        {
            Groups = [.. plan.Groups.Select(group => group.Reason == ImportReason.Screenshots ? group with { Fate = ImportFate.Skip } : group with
            {
                Items = [.. group.Items.Select(item => item.FileName switch
                {
                    "IMG_20250503_121500.jpg" => item with { Fate = ImportFate.Skip, FateChosen = true },
                    "IMG-20250503-WA0001.jpg" => item with { Fate = ImportFate.Discard, FateChosen = true },
                    _ => item,
                })],
            })],
        };
        var result = await ImportService.RunAsync(decided, move: false);

        Assert.Equal((2, 1, 2, 1, 0), (result.Imported, result.Discarded, result.Waiting, result.Cleaned, result.Failed));
        // the album of that day the library has takes them
        Assert.Equal(["2025/2025.05.03 Wanderung im Harz"], result.Albums);
        var sorted = Path.Combine(library, "2025", "2025.05.03 Wanderung im Harz", "IMG_20250503_120000.jpg");
        Assert.True(File.Exists(sorted));
        Assert.False(File.Exists(Path.Combine(month, "IMG_20250503_120000.jpg")));
        Assert.False(File.Exists(LibraryLayout.SidecarOf(Path.Combine(month, "IMG_20250503_120000.jpg"))));
        Assert.Equal(4, XmpSidecar.Read(sorted)!.Marks.Rating);
        Assert.Equal(("2025/2025.05.03 Wanderung im Harz", 4), (TestData.Photo("IMG_20250503_120000.jpg").AlbumPath, TestData.Photo("IMG_20250503_120000.jpg").Marks.Rating));
        Assert.True(File.Exists(Path.Combine(month, "IMG_20250503_121500.jpg")), "skipped: it waits");
        Assert.True(File.Exists(Path.Combine(month, "Screenshot_20250504-091500.png")), "an album skipped: it waits");
        Assert.True(File.Exists(lake), "the library's own photo stays");
        var trash = LibraryLayout.TrashDirectory(library);
        var discarded = Path.GetRelativePath(trash, Assert.Single(Directory.GetFiles(trash, "IMG-20250503-WA0001.jpg", SearchOption.AllDirectories)));
        Assert.Equal(Path.Combine("Imports", "Backup Anna iPhone", "2025", "2025.05", "WhatsApp Images", "IMG-20250503-WA0001.jpg"), discarded[(discarded.IndexOf(Path.DirectorySeparatorChar) + 1)..]);
        Assert.Single(Directory.GetFiles(trash, "IMG_2041.JPG", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(month, "IMG_2041.JPG")));
        var journal = File.ReadAllText(Assert.Single(Directory.GetFiles(LibraryLayout.JournalDirectory(library), "*.jsonl"), file =>
            File.ReadAllText(file).Contains("IMG_20250503_120000.jpg", StringComparison.Ordinal)));
        Assert.Contains("\"f\":\"Imports/Backup Anna iPhone/2025/2025.05/IMG_20250503_120000.jpg\"", journal);

        // Ben's computer takes it from the journal, and never a file of the import folder
        _data.UseComputer("ben-pc");
        await LibraryService.OpenAsync();
        Assert.True(await LibraryService.PollAsync());
        Assert.Equal(4, TestData.Photo("IMG_20250503_120000.jpg").Marks.Rating);
        Assert.Equal(19, CatalogService.Count(PhotoScope.Everything));
        Assert.DoesNotContain(CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items, photo => LibraryLayout.IsImportsPath(photo.Path));

        // what was skipped waits; sorted too, the month folders go and the device's folder stays
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        Assert.Equal(2, Assert.Single(await ImportService.WaitingAsync()).Count);

        // a Synology share puts its thumbnails beside the photos (@eaDir): the emptied month folders go with it
        var thumbs = Directory.CreateDirectory(Path.Combine(month, "@eaDir", "IMG_20250503_121500.jpg"));
        File.WriteAllText(Path.Combine(thumbs.FullName, "SYNOPHOTO_THUMB_S.jpg"), "thumb");
        var rest = await ImportService.AnalyzeAsync(device);
        Assert.Equal(2, (await ImportService.RunAsync(rest, move: false)).Imported);
        Assert.False(Directory.Exists(Path.Combine(device, "2025")));
        Assert.True(Directory.Exists(device));
        Assert.Empty(await ImportService.WaitingAsync());
    }

    [Fact]
    public async Task A_sorted_photo_leaves_the_row_of_an_index_of_before_is_imported_when_its_sidecar_cannot_follow_and_the_opening_lets_the_import_folder_go()
    {
        var library = _data.Samples("NAS");
        var month = Path.Combine(library, "Imports", "Backup Anna iPhone", "2025", "2025.05");
        InboxCard.Write(month);
        var photo = Path.Combine(month, "IMG_20250503_120000.jpg");
        XmpSidecar.Write(photo, new PhotoMarks { Rating = 4 }, DevelopSettings.Default);
        await TestData.OpenFolderAsync(library);

        // an index of before held the file of the import folder as a photo of an album
        var store = LibraryService.Session!.Store;
        store.Move(TestData.Photo("IMG_2041.JPG").Path, "Imports/Backup Anna iPhone/2025/2025.05/IMG_20250503_120000.jpg", "Imports/Backup Anna iPhone/2025/2025.05", "IMG_20250503_120000.jpg");

        // its sidecar cannot follow (a folder of that name in the album; on a share: a sidecar another program holds open)
        Directory.CreateDirectory(Path.Combine(library, "2025", "2025.05.03 Wanderung im Harz", "IMG_20250503_120000.jpg.xmp"));
        var plan = await ImportService.AnalyzeAsync(Path.GetDirectoryName(Path.GetDirectoryName(month))!);
        var day = plan.Groups.Single(group => group.Items.Any(item => item.FileName == "IMG_20250503_120000.jpg"));
        var result = await ImportService.RunAsync(plan with { Groups = [day] }, move: false);

        // the photo is in its album and counts as imported; its sidecar waits in the import folder; no row of the import folder is left
        Assert.Equal((day.ImportCount, 0), (result.Imported, result.Failed));
        Assert.True(File.Exists(Path.Combine(library, "2025", "2025.05.03 Wanderung im Harz", "IMG_20250503_120000.jpg")));
        Assert.False(File.Exists(photo));
        Assert.True(File.Exists(LibraryLayout.SidecarOf(photo)));
        Assert.Equal("2025/2025.05.03 Wanderung im Harz", TestData.Photo("IMG_20250503_120000.jpg").AlbumPath);
        Assert.DoesNotContain(CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items, item => LibraryLayout.IsImportsPath(item.Path));
        Assert.Contains("IMG_20250503_120000.jpg", string.Concat(Directory.GetFiles(LibraryLayout.JournalDirectory(library), "*.jsonl").Select(File.ReadAllText)));

        // another computer with an index of before: the opening says so and its first scan lets the import folder go at once (no scan at the start set)
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(library);
        LibraryService.Session!.Store.Move(TestData.Photo("P1050101.JPG").Path, "Imports/Backup Anna iPhone/Alt/P1050101.JPG", "Imports/Backup Anna iPhone/Alt", "P1050101.JPG");
        LibraryService.Session.Store.AddFolder("Imports/Backup Anna iPhone/Alt");
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        Assert.False(ImportService.ImportsLeftIndex);
        _data.UseComputer("ben-pc");
        await LibraryService.OpenAsync();
        Assert.True(ImportService.ImportsLeftIndex);
        for (var waited = 0; waited < 200 && CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.Any(item => LibraryLayout.IsImportsPath(item.Path)); waited++)
        {
            await Task.Delay(50);
        }

        Assert.DoesNotContain(CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items, item => LibraryLayout.IsImportsPath(item.Path));
        Assert.DoesNotContain(AlbumService.List(), album => LibraryLayout.IsImportsPath(album.Path));
    }

    [Fact]
    public async Task A_folder_the_library_lies_in_or_one_of_the_library_is_refused_but_a_neighbour_of_a_longer_name_is_not()
    {
        var library = Path.Combine(_data.Folder, "Fotos");
        Directory.CreateDirectory(Path.Combine(library, "2025"));
        await TestData.OpenFolderAsync(library);
        var neighbour = InboxCard.Write(Path.Combine(_data.Folder, "Fotos Handy"));

        var plan = await ImportService.AnalyzeAsync(neighbour);
        Assert.Equal((5, false), (plan.FileCount, plan.InPlace));

        var inside = await Assert.ThrowsAsync<BusinessException>(() => ImportService.AnalyzeAsync(Path.Combine(library, "2025")));
        Assert.Equal(("Der Ordner liegt schon in der Bibliothek.", "Folder"), (inside.Message, inside.Field));
        var around = await Assert.ThrowsAsync<BusinessException>(() => ImportService.AnalyzeAsync(_data.Folder));
        Assert.Equal(("In diesem Ordner liegt die Bibliothek.", "Folder"), (around.Message, around.Field));
        await Assert.ThrowsAsync<BusinessException>(() => ImportService.AnalyzeAsync(library));
    }

    [Fact]
    public async Task A_run_stopped_halfway_leaves_no_empty_album_and_the_rest_imports_nothing_twice()
    {
        var library = Path.Combine(_data.Folder, "Bibliothek");
        Directory.CreateDirectory(library);
        await TestData.OpenFolderAsync(library);
        var card = InboxCard.Write(Path.Combine(_data.Folder, "Handy"));
        var plan = await ImportService.AnalyzeAsync(card);

        // stopped at the first file: the album made for it goes again (and its year folder)
        var handled = new HashSet<string>(StringComparer.Ordinal);
        using (var stop = new CancellationTokenSource())
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImportService.RunAsync(plan, move: true, new Stop(stop, 0), stop.Token, handled));
        }

        Assert.Empty(handled);
        Assert.Equal([LibraryLayout.DataFolder], Directory.GetDirectories(library).Select(Path.GetFileName));

        // stopped after the first file: it is there, the review keeps only the rest, and the rest comes in once
        using (var stop = new CancellationTokenSource())
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImportService.RunAsync(plan, move: true, new Stop(stop, 1), stop.Token, handled));
        }

        var first = Assert.Single(handled);
        Assert.False(File.Exists(first));
        var rest = ImportService.Remaining(plan, handled);
        Assert.Equal(plan.Groups.Sum(group => group.Items.Count) - 1, rest.Groups.Sum(group => group.Items.Count));
        var result = await ImportService.RunAsync(rest, move: true);
        Assert.Equal((4, 0), (result.Imported, result.Failed));
        Assert.Equal(5, CatalogService.Count(PhotoScope.Everything));
        Assert.Empty(Directory.GetFiles(library, "* (2).*", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_skipped_album_waits_with_what_a_rule_gives_but_a_fate_the_person_chose_holds()
    {
        var rule = Item(new DateTime(2025, 6, 1, 10, 0, 0)) with { Fate = ImportFate.Discard, RuleIndex = 0, RuleAction = InboxRuleAction.Discard };
        var chosen = Item(new DateTime(2025, 6, 1, 11, 0, 0)) with { Fate = ImportFate.Discard, FateChosen = true };
        var plain = Item(new DateTime(2025, 6, 1, 12, 0, 0));
        var group = new ImportGroup { Key = "time:1", Items = [rule, chosen, plain], Fate = ImportFate.Skip };

        Assert.Equal([ImportFate.Skip, ImportFate.Discard, ImportFate.Skip], group.Items.Select(group.FateOf));
        Assert.Equal((0, 1, 2), (group.ImportCount, group.Items.Count(group.Discards), group.Items.Count(group.Skips)));

        // imported, the rule's discard holds again
        var imported = group with { Fate = ImportFate.Import };
        Assert.Equal([ImportFate.Discard, ImportFate.Discard, ImportFate.Import], imported.Items.Select(imported.FateOf));
        var skippedFile = imported with { Items = [.. imported.Items.Select(item => item == plain ? item with { Fate = ImportFate.Skip } : item)] };
        Assert.Equal(1, skippedFile.Items.Count(skippedFile.Skips));
    }

    [Fact]
    public void Files_moved_into_another_album_describe_both_again_keep_their_fates_and_a_name_the_person_gave()
    {
        var groups = ImportService.Suggest(
        [
            Item(new DateTime(2025, 6, 1, 10, 0, 0), Hamburg, "Hamburg"),
            Item(new DateTime(2025, 6, 3, 10, 0, 0), Berlin, "Berlin") with { Fate = ImportFate.Discard, FateChosen = true },
            Item(new DateTime(2025, 6, 3, 11, 0, 0), Berlin, "Berlin"),
            Item(new DateTime(2025, 6, 9, 10, 0, 0)),
        ], []);
        Assert.Equal(["Hamburg", "Berlin", ""], groups.Select(group => group.Title));
        var (hamburg, berlin) = (groups[0].Key, groups[1].Key);
        groups = [.. groups.Select(group => group.Key == berlin ? group with { Fate = ImportFate.Reject } : group)];

        var moved = ImportService.MoveItems(groups, [.. groups[1].Items.Select(item => item.SourcePath)], hamburg);

        // the Berlin album is gone; the first is named after the town most of its photos were taken in now, from its first photo's date
        Assert.Equal(2, moved.Count);
        Assert.Equal((hamburg, "Berlin", new DateOnly(2025, 6, 1), ImportReason.Place, 3), (moved[0].Key, moved[0].Title, moved[0].Date, moved[0].Reason, moved[0].Items.Count));
        Assert.Same(groups[2], moved[1]);
        Assert.Equal([ImportFate.Import, ImportFate.Discard, ImportFate.Import], moved[0].Items.Select(moved[0].FateOf));

        // a name the person gave stays, the place is described again
        var named = ImportService.MoveItems([groups[0] with { Title = "Oma 80", TitleEdited = true }, groups[1], groups[2]], [groups[1].Items[1].SourcePath], hamburg);
        Assert.Equal(("Oma 80", new DateOnly(2025, 6, 1), 2), (named[0].Title, named[0].Date, named[0].Items.Count));
        Assert.Equal("Berlin", named[1].Title);
        Assert.Single(named[1].Items);

        Assert.Equal("Group", Assert.Throws<BusinessException>(() => ImportService.MoveItems(groups, [groups[0].Items[0].SourcePath], "time:nicht-da")).Field);
        Assert.Same(groups, ImportService.MoveItems(groups, [groups[0].Items[0].SourcePath], hamburg));
    }

    [Fact]
    public void A_file_with_only_its_file_time_names_no_day_of_the_album_it_joins_or_makes()
    {
        var scan = Item(new DateTime(2019, 3, 2, 10, 0, 0)) with { DateSource = ImportDateSource.FileTime };
        var groups = ImportService.Suggest([Item(new DateTime(2024, 7, 14, 10, 0, 0), Hamburg, "Hamburg"), scan], []);
        var (lake, undated) = (groups.Single(group => group.Reason != ImportReason.NoDate), groups.Single(group => group.Reason == ImportReason.NoDate));

        // dragged onto an album of a day: it keeps that day
        var moved = ImportService.MoveItems(groups, [scan.SourcePath], lake.Key);
        Assert.Equal((new DateOnly(2024, 7, 14), "Hamburg", 2), (moved.Single().Date, moved.Single().Title, moved.Single().Items.Count));

        // a new album of it alone: today, as the files without a date are named; one with a dated file takes that file's day
        var today = DateOnly.FromDateTime(AppClock.Today);
        Assert.Equal(today, ImportService.NewGroup(groups, [scan.SourcePath]).Single(group => group.Key.StartsWith("manual:", StringComparison.Ordinal)).Date);
        Assert.Equal(new DateOnly(2024, 7, 14), ImportService.NewGroup(groups, [scan.SourcePath, lake.Items[0].SourcePath]).Single().Date);
        Assert.Equal(undated.Date, ImportService.MoveItems(groups, [lake.Items[0].SourcePath], undated.Key).Single().Date);
    }

    [Fact]
    public void A_new_album_from_chosen_files_comes_right_after_the_album_of_the_first_and_albums_merge()
    {
        var groups = ImportService.Suggest(
        [
            Item(new DateTime(2025, 6, 1, 10, 0, 0), Hamburg, "Hamburg"),
            Item(new DateTime(2025, 6, 1, 11, 0, 0), Hamburg, "Hamburg"),
            Item(new DateTime(2025, 6, 3, 10, 0, 0), Berlin, "Berlin"),
            Item(new DateTime(2025, 6, 3, 11, 0, 0), Berlin, "Berlin"),
            Item(new DateTime(2025, 6, 9, 10, 0, 0)),
        ], []);

        var created = ImportService.NewGroup(groups, [groups[0].Items[1].SourcePath, groups[2].Items[0].SourcePath]);
        Assert.Equal([groups[0].Key, "manual:1", groups[1].Key], created.Select(group => group.Key));
        Assert.Equal(("Hamburg", new DateOnly(2025, 6, 1), 2, false), (created[1].Title, created[1].Date, created[1].Items.Count, created[1].TitleEdited));
        Assert.Single(created[0].Items);

        var named = ImportService.NewGroup(created, [created[0].Items[0].SourcePath], "Oma 80");
        Assert.Equal(["manual:2", "manual:1", groups[1].Key], named.Select(group => group.Key));
        Assert.Equal(("Oma 80", true), (named[0].Title, named[0].TitleEdited));
        Assert.Equal("Items", Assert.Throws<BusinessException>(() => ImportService.NewGroup(named, [])).Field);

        var merged = ImportService.Merge(named, groups[1].Key, "manual:1");
        Assert.Equal(["manual:2", "manual:1"], merged.Select(group => group.Key));
        Assert.Equal((4, "Berlin", new DateOnly(2025, 6, 1)), (merged[1].Items.Count, merged[1].Title, merged[1].Date));
        Assert.Equal("Group", Assert.Throws<BusinessException>(() => ImportService.Merge(merged, "manual:1", "manual:1")).Field);
    }

    private static ImportItem Item(DateTime taken, (double Lat, double Lon)? position = null, string? place = null) => new()
    {
        SourcePath = $"/card/{taken:yyyyMMddHHmmss}.jpg",
        FileName = $"{taken:yyyyMMddHHmmss}.jpg",
        TakenDate = taken,
        DateSource = ImportDateSource.Metadata,
        Latitude = position?.Lat,
        Longitude = position?.Lon,
        Place = place,
    };

    /// <summary>A progress that stops the run when it reaches its <paramref name="at"/>-th file (synchronously, unlike <see cref="Progress{T}"/>).</summary>
    private sealed class Stop(CancellationTokenSource stop, int at) : IProgress<WorkProgress>
    {
        public void Report(WorkProgress value)
        {
            if (value.Done >= at && value.Current.Length > 0)
            {
                stop.Cancel();
            }
        }
    }
}

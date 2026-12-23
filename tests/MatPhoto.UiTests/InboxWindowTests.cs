using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;
using MatPhoto.Core.Platform;
using MatPhoto.Pages;
using MatPhoto.Tests;

namespace MatPhoto.UiTests;

/// <summary>
/// The import in the window: the tab "Import" of the library form with the import rules (added, filled, saved into <c>.thixphoto/inbox-rules.json</c>); the
/// review with "Aktion" per album, a fate per photo and the folded "Aussortieren" with "Alle verwerfen"; photos chosen with Ctrl and Shift, a new album of them,
/// a photo dropped on another album, albums merged and skipped – "Dateien" staying as chosen –; "Wartet auf dich" with the import folder of the library sorted
/// within it, and a review dropped when another library is opened.
/// </summary>
public sealed class InboxWindowTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly List<(string Action, string Path)> _system = [];

    public InboxWindowTests() => FileSystemActions.ForTests = (action, path) => _system.Add((action, path));

    public void Dispose()
    {
        FileSystemActions.ForTests = null;
        _data.Dispose();
    }

    [AvaloniaFact]
    public async Task The_library_form_edits_the_rules_of_the_inbox_in_the_library()
    {
        var folder = await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        window.ShowLibraryForm(LibraryService.Current!.Id);
        var form = window.LibraryForm;
        await form.InboxRulesLoaded;
        Assert.True(form.ImportTab.IsVisible);
        var rules = form.InboxRules;
        Assert.Single(rules.RuleCards);
        Assert.False(rules.IsChanged);

        rules.AddButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var second = rules.RuleCards[1];
        second.Name.Text = "Kassenzettel";
        second.KindBox("screenshots").IsChecked = false;
        second.Sources.Text = "WhatsApp, Download";
        second.AspectBox("tall").IsChecked = true;
        second.Then.SelectedIndex = (int)InboxRuleAction.Discard;
        Assert.True(rules.IsChanged);
        form.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => window.CurrentPage is not LibraryForm, "the form left");

        var saved = InboxRules.Parse(File.ReadAllText(Path.Combine(folder, ".thixphoto", InboxRules.FileName))).Rules!;
        Assert.Equal(2, saved.Count);
        Assert.Equal(("Kassenzettel", InboxRuleAction.Discard), (saved[1].Name, saved[1].Then));
        Assert.Equal(["WhatsApp", "Download"], saved[1].Sources);
        Assert.Equal(["tall"], saved[1].Aspects);
        Assert.Empty(saved[1].Kinds);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_review_shows_Aufraeumen_and_the_fates_of_albums_and_photos()
    {
        var library = Path.Combine(_data.Folder, "Neu");
        Directory.CreateDirectory(library);
        var created = LibraryService.Save(new LibraryInput { Name = "Neu", Kind = LibraryKind.Folder, FolderPath = library });
        await LibraryService.OpenAsync(created.Id);
        await LibraryService.ScanAsync();
        await ImportService.SaveRulesAsync(
        [
            new InboxRule { Kinds = ["screenshots"] },
            new InboxRule { Name = "Kassenzettel", Sources = ["WhatsApp"], Aspects = ["tall"], Then = InboxRuleAction.Discard },
        ]);
        var card = InboxCard.Write(Path.Combine(_data.Folder, "Handy"));

        var window = await TestData.WindowAsync();
        window.ShowImport();
        var page = window.ImportPage;
        await page.AnalyzeAsync(card);
        await page.PicturesLoaded;
        await TestData.SettleAsync();

        // "Aussortieren" folded with its files by reason; every album has "Aktion" with its four choices
        var cleanup = page.Cleanup!;
        Assert.Equal("Aussortieren", AutomationProperties.GetName(cleanup));
        Assert.False(cleanup.IsExpanded);
        Assert.All(page.Cards, card => Assert.Equal(["Importieren", "Importieren und ablehnen", "Verwerfen", "Überspringen"], card.Action.Items.Cast<string>()));
        Assert.Equal(3, page.Plan!.Cleanup.Count);

        // a photo of the day rejected by itself (its menu); "Alle verwerfen" discards the screenshot too
        var photo = page.Groups.SelectMany(group => group.Items).Single(item => item.FileName == "IMG_20250503_121500.jpg");
        page.SetFate(photo.SourcePath, ImportFate.Reject);
        page.SetCleanupFates(ImportFate.Discard, keep: false);
        await TestData.SettleAsync();
        Assert.All(page.Groups.SelectMany(group => group.Items).Where(item => item.IsCleanup), item => Assert.Equal(ImportFate.Discard, item.Fate));

        // one receipt taken back out: it leaves "Aussortieren"
        var receipt = page.Groups.SelectMany(group => group.Items).Single(item => item.FileName == "IMG-20250503-WA0002.jpg");
        page.SetFate(receipt.SourcePath, null, dismissed: true);
        await TestData.SettleAsync();
        Assert.Equal(2, page.Groups.SelectMany(group => group.Items).Count(item => item.IsCleanup));

        page.ImportButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => CatalogService.Count(PhotoScope.Everything) == 3, "3 photos imported");
        await TestData.SettleAsync();
        Assert.Empty(Directory.GetFiles(library, "Screenshot_*", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(library, "IMG-20250503-WA0001.jpg", SearchOption.AllDirectories));
        Assert.Single(Directory.GetFiles(library, "IMG-20250503-WA0002.jpg", SearchOption.AllDirectories));
        Assert.Equal(PhotoFlag.Reject, XmpSidecar.Read(Assert.Single(Directory.GetFiles(library, "IMG_20250503_121500.jpg", SearchOption.AllDirectories)))!.Marks.Flag);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_review_moves_photos_makes_and_merges_albums_and_skips_without_losing_what_was_chosen()
    {
        var library = Path.Combine(_data.Folder, "Neu");
        Directory.CreateDirectory(library);
        var created = LibraryService.Save(new LibraryInput { Name = "Neu", Kind = LibraryKind.Folder, FolderPath = library });
        await LibraryService.OpenAsync(created.Id);
        await LibraryService.ScanAsync();
        var card = InboxCard.Write(Path.Combine(_data.Folder, "Handy"));

        var window = await TestData.WindowAsync();
        window.ShowImport();
        var page = window.ImportPage;
        await page.AnalyzeAsync(card);
        await page.PicturesLoaded;
        await TestData.SettleAsync();
        page.ModeBox.SelectedIndex = (int)ImportMode.Move;

        // the cards are headed by their names: the day (no place), the screenshots
        Assert.Equal(["3. Mai 2025", "Bildschirmfotos"], page.Cards.Select(card => card.Heading.Text));
        var (day, screenshots) = (page.Cards[0].Key, page.Cards[1].Key);
        string Key(string name) => page.Groups.SelectMany(group => group.Items).Single(item => item.FileName == name).SourcePath;

        // two receipts chosen (a click, a Ctrl-click; Shift from the first chooses everything between): the bar, then a new album of them right after the day
        page.Select(Key("IMG-20250503-WA0001.jpg"), KeyModifiers.None);
        page.Select(Key("IMG_20250503_120000.jpg"), KeyModifiers.Shift);
        Assert.Equal(3, page.Selection.Count);
        page.Select(Key("IMG-20250503-WA0001.jpg"), KeyModifiers.None);
        page.Select(Key("IMG-20250503-WA0002.jpg"), ImportPage.CommandModifier);
        await TestData.SettleAsync();
        Assert.True(page.SelectionBar.IsVisible);
        Assert.True(Shows(page, "2 ausgewählt"));
        page.NewAlbumFrom([.. page.Selection]);
        await TestData.SettleAsync();
        Assert.Empty(page.Selection);
        Assert.False(page.SelectionBar.IsVisible);
        Assert.Equal([day, "manual:1", screenshots], page.Cards.Select(card => card.Key));
        page.Cards[1].Title.Text = "Belege";
        await TestData.SettleAsync();
        Assert.Equal(("Belege", true), (page.Cards[1].Heading.Text, page.Groups[1].TitleEdited));

        // a photo dropped on the screenshots; the screenshots merged into the day; the receipts skipped as an album, one photo by itself
        page.DropFiles(screenshots, [Key("IMG_20250503_121500.jpg")]);
        Assert.Equal(2, page.Groups.Single(group => group.Key == screenshots).Items.Count);
        page.MergeInto(screenshots, day);
        await TestData.SettleAsync();
        Assert.Equal([day, "manual:1"], page.Cards.Select(card => card.Key));
        Assert.Equal(3, page.Groups[0].Items.Count);
        page.SetGroupFate("manual:1", ImportFate.Skip);
        page.SetFates([Key("IMG_20250503_120000.jpg")], ImportFate.Skip);
        await TestData.SettleAsync();
        Assert.Equal(0, page.Groups[1].ImportCount);
        Assert.Equal("wird übersprungen", AutomationProperties.GetHelpText(page.Cards[0].Strip.Children.Single(tile => AutomationProperties.GetName(tile) == "IMG_20250503_120000.jpg")));
        Assert.Equal((int)ImportMode.Move, page.ModeBox.SelectedIndex);

        page.ImportButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => CatalogService.Count(PhotoScope.Everything) == 2, "2 photos imported");
        await TestData.UntilAsync(() => Shows(page, "2 importiert · 3 übersprungen"), "the result");
        Assert.True(File.Exists(Path.Combine(card, "IMG_20250503_120000.jpg")), "skipped: it stays");
        Assert.True(File.Exists(Path.Combine(card, "WhatsApp Images", "IMG-20250503-WA0001.jpg")));
        Assert.False(File.Exists(Path.Combine(card, "Screenshot_20250504-091500.png")), "moved");
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_album_of_many_photos_builds_the_tiles_beyond_the_first_only_when_they_are_shown()
    {
        var library = Path.Combine(_data.Folder, "Neu");
        Directory.CreateDirectory(library);
        var created = LibraryService.Save(new LibraryInput { Name = "Neu", Kind = LibraryKind.Folder, FolderPath = library });
        await LibraryService.OpenAsync(created.Id);
        await LibraryService.ScanAsync();
        var card = Directory.CreateDirectory(Path.Combine(_data.Folder, "Handy")).FullName;
        for (var index = 0; index < 18; index++)
        {
            using var bitmap = new SkiaSharp.SKBitmap(64, 48);
            bitmap.Erase(new SkiaSharp.SKColor((byte)(index * 13), 90, (byte)(200 - index * 7)));
            using var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
            File.WriteAllBytes(Path.Combine(card, $"IMG_20250503_12{index:00}00.jpg"), data.ToArray());
        }

        var window = await TestData.WindowAsync();
        window.ShowImport();
        var page = window.ImportPage;
        await page.AnalyzeAsync(card);
        await page.PicturesLoaded;
        await TestData.SettleAsync();

        // 14 tiles and "+4"; Shift chooses what is shown, never a photo nobody sees
        var strip = Assert.Single(page.Cards).Strip;
        Assert.Equal(ImportPage.StripShown + 1, strip.Children.Count);
        var more = Assert.IsType<Button>(strip.Children[^1]);
        Assert.Equal("+4", more.Content);
        var files = page.Groups[0].Items.Select(item => item.SourcePath).ToList();
        page.Select(files[0], KeyModifiers.None);
        page.Select(files[ImportPage.StripShown - 1], KeyModifiers.Shift);
        Assert.Equal(ImportPage.StripShown, page.Selection.Count);

        more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await page.PicturesLoaded;
        page.Select(files[^1], KeyModifiers.Shift);
        Assert.Equal(18, page.Selection.Count);
        await TestData.SettleAsync();
        Assert.Equal(files.Select(Path.GetFileName), strip.Children.Select(tile => AutomationProperties.GetName(tile)));
        page.SetFates([files[^1]], ImportFate.Skip);
        Assert.Equal("wird übersprungen", AutomationProperties.GetHelpText(strip.Children[^1]));

        // an edit builds the card again: it stays unfolded
        page.NewAlbumFrom([files[0]]);
        await page.PicturesLoaded;
        Assert.Equal(17, page.Cards.Max(fields => fields.Strip.Children.Count));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Wartet_auf_dich_sorts_the_import_folder_within_the_library_and_a_review_of_another_library_is_dropped()
    {
        var library = Path.Combine(_data.Folder, "NAS");
        var device = Path.Combine(library, "Imports", "Backup Anna iPhone");
        InboxCard.Write(Path.Combine(device, "2025", "2025.05"));
        var nas = LibraryService.Save(new LibraryInput { Name = "NAS", Kind = LibraryKind.Folder, FolderPath = library });
        var other = Path.Combine(_data.Folder, "Andere");
        Directory.CreateDirectory(other);
        var second = LibraryService.Save(new LibraryInput { Name = "Andere", Kind = LibraryKind.Folder, FolderPath = other });
        await LibraryService.OpenAsync(nas.Id);
        await LibraryService.ScanAsync();

        var window = await TestData.WindowAsync();
        window.ShowImport();
        var page = window.ImportPage;
        await page.WaitingLoaded;
        await TestData.SettleAsync();
        var row = Assert.Single(page.Waiting);
        Assert.Equal(("Backup Anna iPhone", 5), (row.Name, row.Count));
        Assert.True(Shows(page, "Wartet auf dich"));
        var sort = page.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Backup Anna iPhone einsortieren");

        // a review of this library is dropped when another one is opened
        sort.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => page.Plan is not null, "the review");
        await LibraryService.OpenAsync(second.Id);
        await TestData.UntilAsync(() => page.Plan is null, "the review dropped");
        await page.WaitingLoaded;
        Assert.Empty(page.Waiting);

        await LibraryService.OpenAsync(nas.Id);
        await TestData.UntilAsync(() => page.Waiting.Count == 1, "what waits");
        await TestData.SettleAsync();
        page.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Backup Anna iPhone einsortieren").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => page.Plan is not null, "the review");
        await page.PicturesLoaded;
        await TestData.SettleAsync();

        // within the library: always moved (no "Dateien"), the folders of the backup name no album
        Assert.True(page.Plan!.InPlace);
        Assert.DoesNotContain(page.ModeBox, page.GetVisualDescendants());
        Assert.DoesNotContain(page.Groups, group => group.Reason == ImportReason.Folder);
        page.ImportButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => CatalogService.Count(PhotoScope.Everything) == 5, "5 photos sorted");
        await TestData.UntilAsync(() => Shows(page, "5 importiert"), "the result");
        Assert.False(Directory.Exists(Path.Combine(device, "2025")));
        Assert.True(Directory.Exists(device));
        Assert.DoesNotContain(CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items, photo => LibraryLayout.IsImportsPath(photo.Path));

        page.ShowSources();
        await page.WaitingLoaded;
        Assert.Empty(page.Waiting);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Wartet_auf_dich_of_a_matphoto_library_shows_matphotos_review_and_sends_every_edit_there()
    {
        var server = await OpenMatPhotoAsync();
        var window = await TestData.WindowAsync();
        window.ShowImport();
        var page = window.ImportPage;
        await page.WaitingLoaded;
        await TestData.SettleAsync();
        Assert.Equal(("Backup Anna iPhone", 5), (Assert.Single(page.Waiting).Name, page.Waiting[0].Count));
        Button Find(string name) => page.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == name);

        // "Einsortieren": MatPhoto analyses (asked until the review), its review is shown here – no "Dateien", "Für später speichern" and "Import abbrechen"
        Find("Backup Anna iPhone einsortieren").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => page.Plan is not null, "MatPhoto's review");
        await page.ServerDone;
        await page.PicturesLoaded;
        await TestData.SettleAsync();
        var token = page.Plan!.Token!;
        Assert.True(page.Plan.InPlace);
        Assert.DoesNotContain(page.ModeBox, page.GetVisualDescendants());
        Assert.True(Shows(page, "Für später speichern") && Shows(page, "Import abbrechen"));
        Assert.Equal(["Wanderung im Harz", "Berlin"], page.Cards.Select(card => card.Heading.Text));
        var (hike, trip) = (page.Cards[0].Key, page.Cards[1].Key);
        string Key(string name) => page.Groups.SelectMany(group => group.Items).Single(item => item.FileName == name).SourcePath;

        // the trip renamed here, then a photo moved: the name goes with the decision before the move; the move is MatPhoto's
        page.Cards[1].Title.Text = "Ausflug";
        await TestData.SettleAsync();
        Assert.False(page.Groups[0].TitleEdited); // only the field changed is an edit
        page.MoveTo([Key("IMG_B2.JPG")], hike);
        await page.ServerDone;
        await TestData.SettleAsync();
        Assert.Equal("2025.05.10 Ausflug", server.Decisions[^1]["groups"]![1]!["name"]!.GetValue<string>());
        Assert.Equal([4, 1], page.Groups.Select(group => group.Items.Count));
        Assert.Equal("Ausflug", page.Cards[1].Heading.Text);

        // a new album of two photos (Ctrl), right after the hike; merged back
        page.Select(Key("IMG_A1.JPG"), KeyModifiers.None);
        page.Select(Key("IMG_A2.JPG"), ImportPage.CommandModifier);
        page.NewAlbumFrom([.. page.Selection]);
        await page.ServerDone;
        await TestData.SettleAsync();
        Assert.Equal(3, page.Cards.Count);
        Assert.Equal((hike, trip), (page.Cards[0].Key, page.Cards[2].Key));
        page.MergeInto(page.Cards[1].Key, hike);
        await page.ServerDone;
        await TestData.SettleAsync();
        Assert.Equal([hike, trip], page.Cards.Select(card => card.Key));

        // the viewer: MatPhoto's preview of a photo (the review's "Importieren" away meanwhile), the next one, a photo skipped there
        page.OpenViewer(Key("IMG_A3.JPG"));
        await page.ViewerLoaded;
        await TestData.SettleAsync();
        Assert.True(page.ViewerShowsPicture);
        Assert.False(Shows(page, "Für später speichern"));
        Assert.Contains(server.Requests, request => request.EndsWith($"/items/{Key("IMG_A3.JPG")}/preview", StringComparison.Ordinal));
        page.SetFates([Key("IMG_A3.JPG")], ImportFate.Skip);
        page.StepViewer(1);
        Assert.NotEqual(Key("IMG_A3.JPG"), page.ViewerKey);
        page.CloseViewer();
        await TestData.SettleAsync();
        Assert.True(Shows(page, "Für später speichern"));

        // the page left: the skip is saved in MatPhoto; back, the review is MatPhoto's again
        var decided = server.Decisions.Count;
        window.ShowPhotos(PhotoScope.All);
        await TestData.UntilAsync(() => server.Decisions.Count == decided + 1, "the review saved");
        Assert.Contains(server.Import(token).Groups.SelectMany(group => group.Items), item => item == ("IMG_A3.JPG", "skip"));
        window.ShowImport();
        await TestData.UntilAsync(() => page.Plan is not null, "the review again");
        await page.ServerDone;
        await TestData.SettleAsync();
        Assert.Equal(token, page.Plan!.Token);
        Assert.Equal("wird übersprungen", AutomationProperties.GetHelpText(page.Cards[0].Strip.Children.Single(tile => AutomationProperties.GetName(tile) == "IMG_A3.JPG")));

        // "Importieren": MatPhoto imports, the result says what still waits; the photos come into the index
        page.ImportButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => Shows(page, "4 importiert · 1 wartet weiter"), "the result");
        await TestData.UntilAsync(() => CatalogService.Count(PhotoScope.Everything) == 7, "4 photos more");
        Assert.Equal(["IMG_A3.JPG"], server.WaitingFiles("Backup Anna iPhone"));

        // what waits and "Zuletzt importiert" from MatPhoto
        page.ShowSources();
        await page.WaitingLoaded;
        await TestData.SettleAsync();
        Assert.Equal(1, Assert.Single(page.Waiting).Count);
        Assert.True(Shows(page, "4 importiert · 1 nicht importiert"));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Matphotos_review_keeps_an_album_of_another_library_and_a_new_album_instead_of_a_found_one_gets_the_name_shown()
    {
        var server = await OpenMatPhotoAsync();
        var token = (await ImportService.WaitForServerAsync((await ImportService.SortOnServerAsync(Assert.Single(await ImportService.WaitingAsync()))).Token)).Token;
        server.PutIntoAlbum(token, 1, FakeMatPhoto.OtherLibraryAlbumId); // the trip on the web into an album of another library
        var window = await TestData.WindowAsync();
        window.ShowImport();
        var page = window.ImportPage;
        await page.WaitingLoaded;
        await page.SortAsync(Assert.Single(page.Waiting)); // "Weiter prüfen"
        await page.ServerDone;
        await page.PicturesLoaded;
        await TestData.SettleAsync();

        // the trip: the other library's album in its field and its line, its name not to be changed here
        var trip = page.Cards[1];
        Assert.Equal(FakeMatPhoto.OtherLibraryAlbumId, Assert.IsType<ServerAlbum>(trip.Album.SelectedItem).Id);
        Assert.Contains(trip.Album.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "2024.07.14 Bei Oma (andere Bibliothek)");
        Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), block => block.Text?.EndsWith(" · → 2024/2024.07.14 Bei Oma (andere Bibliothek)", StringComparison.Ordinal) == true);
        Assert.False(trip.Title.IsEnabled);

        // the hike MatPhoto put into the album of its day: "Neues Album" makes the album of the name shown
        var hike = page.Cards[0];
        Assert.Equal("Wanderung im Harz", hike.Heading.Text);
        hike.Album.SelectedIndex = 0;
        await TestData.SettleAsync();
        Assert.True(page.Groups[0].TitleEdited);
        page.GetVisualDescendants().OfType<Button>().Single(button => Shows(button, "Für später speichern")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await page.ServerDone;
        var sent = server.Decisions[^1]["groups"]!.AsArray();
        Assert.Equal(("2025.05.03 Wanderung im Harz", null), (sent[0]!["name"]!.GetValue<string>(), sent[0]!["existingAlbum"]?.GetValue<string>()));
        Assert.Equal(FakeMatPhoto.OtherLibraryAlbumId, sent[1]!["existingAlbum"]!.GetValue<string>());
        Assert.Equal(("2025.05.03 Wanderung im Harz", null, FakeMatPhoto.OtherLibraryAlbumId), (server.Import(token).Groups[0].Name, server.Import(token).Groups[0].Album, server.Import(token).Groups[1].Album));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task While_matphoto_answers_a_move_the_review_takes_no_other_edit_and_nothing_starts()
    {
        var server = await OpenMatPhotoAsync();
        var window = await TestData.WindowAsync();
        window.ShowImport();
        var page = window.ImportPage;
        await page.WaitingLoaded;
        await page.SortAsync(Assert.Single(page.Waiting));
        await page.ServerDone;
        await page.PicturesLoaded;
        await TestData.SettleAsync();
        var token = page.Plan!.Token!;
        string Key(string name) => page.Groups.SelectMany(group => group.Items).Single(item => item.FileName == name).SourcePath;

        // MatPhoto takes its time with the move: the review is off, a fate set meanwhile changes nothing, "Importieren" starts nothing
        server.HoldImportEdit = new TaskCompletionSource();
        server.ImportEditTaken = new TaskCompletionSource();
        page.MoveTo([Key("IMG_A3.JPG")], page.Cards[1].Key);
        var moving = page.ServerDone;
        await TestData.UntilAsync(() => server.ImportEditTaken.Task.IsCompleted, "the move sent");
        Assert.False(page.ImportButton.IsEnabled || page.IntoBox.IsEnabled || page.SelectionBar.IsEnabled);
        page.SetFates([Key("IMG_B1.JPG")], ImportFate.Discard);
        Assert.Null(page.Groups.SelectMany(group => group.Items).Single(item => item.FileName == "IMG_B1.JPG").Fate);
        var decided = server.Decisions.Count;
        page.ImportButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        page.GetVisualDescendants().OfType<Button>().Single(button => Shows(button, "Für später speichern")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        // the answer: the photo moved, the review on again, nothing else sent
        server.HoldImportEdit.SetResult();
        server.HoldImportEdit = null;
        await moving;
        await TestData.SettleAsync();
        Assert.Equal(decided, server.Decisions.Count);
        Assert.Equal("review", server.Import(token).State);
        Assert.Equal([2, 3], page.Groups.Select(group => group.Items.Count));
        Assert.True(page.ImportButton.IsEnabled && page.IntoBox.IsEnabled);
        page.SetFates([Key("IMG_B1.JPG")], ImportFate.Discard);
        Assert.Equal(ImportFate.Discard, page.Groups.SelectMany(group => group.Items).Single(item => item.FileName == "IMG_B1.JPG").Fate);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Another_library_opened_from_the_window_saves_the_edits_of_matphotos_review_first()
    {
        var server = await OpenMatPhotoAsync();
        var other = AnotherLibrary();
        var window = await TestData.WindowAsync();
        window.ShowImport();
        var page = window.ImportPage;
        await page.WaitingLoaded;
        await page.SortAsync(Assert.Single(page.Waiting));
        await page.ServerDone;
        await TestData.SettleAsync();
        var token = page.Plan!.Token!;
        page.Cards[1].Title.Text = "Ausflug";
        page.SetFates([page.Groups[0].Items.Single(item => item.FileName == "IMG_A3.JPG").SourcePath], ImportFate.Skip);
        await TestData.SettleAsync();

        // another library from the title bar: the edits are in MatPhoto before the library goes, the review is dropped here
        await window.OpenLibraryAsync(other.Id);
        Assert.Equal("2025.05.10 Ausflug", server.Import(token).Groups[1].Name);
        Assert.Contains(server.Import(token).Groups.SelectMany(group => group.Items), item => item == ("IMG_A3.JPG", "skip"));
        await TestData.UntilAsync(() => page.Plan is null, "the review dropped");
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Another_library_opened_while_matphoto_analyses_stops_asking_it_without_an_error()
    {
        var server = await OpenMatPhotoAsync();
        server.AnalyzeRounds = 100_000;
        var other = AnotherLibrary();
        var interval = ImportService.ServerPollInterval;
        ImportService.ServerPollInterval = TimeSpan.FromMilliseconds(20);
        try
        {
            var window = await TestData.WindowAsync();
            window.ShowImport();
            var page = window.ImportPage;
            await page.WaitingLoaded;
            int Asked() => server.RequestsNow.Count(request => request.StartsWith("GET import/", StringComparison.Ordinal) && request != "GET import/waiting" && request != "GET import/history");

            var sorting = page.SortAsync(Assert.Single(page.Waiting));
            await TestData.UntilAsync(() => Asked() >= 3, "MatPhoto asked while it analyses");

            // the library closes with its connection to MatPhoto (opened by the tray or the setup, not through the window): no more asking, no error
            await LibraryService.OpenAsync(other.Id);
            await sorting;
            await TestData.SettleAsync();
            var asked = Asked();
            await Task.Delay(300);
            await TestData.SettleAsync();
            Assert.Equal(asked, Asked());
            Assert.Null(page.Plan);
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBlock>(), block => block.IsEffectivelyVisible && block.Text?.Contains("disposed", StringComparison.OrdinalIgnoreCase) == true);
            window.IsExiting = true;
            window.Close();
        }
        finally
        {
            ImportService.ServerPollInterval = interval;
        }
    }

    [AvaloniaFact]
    public async Task A_save_refused_when_the_page_goes_keeps_the_edits_and_says_why_on_return()
    {
        var server = await OpenMatPhotoAsync();
        var window = await TestData.WindowAsync();
        window.ShowImport();
        var page = window.ImportPage;
        await page.WaitingLoaded;
        await page.SortAsync(Assert.Single(page.Waiting));
        await page.ServerDone;
        await TestData.SettleAsync();
        var token = page.Plan!.Token!;
        string Key(string name) => page.Groups.SelectMany(group => group.Items).Single(item => item.FileName == name).SourcePath;

        // the trip's name emptied to be typed later, a photo skipped; the page left: MatPhoto refuses an album without a name, so nothing is saved
        page.Cards[1].Date.SelectedDate = null;
        page.Cards[1].Title.Text = "";
        page.SetFates([Key("IMG_A3.JPG")], ImportFate.Skip);
        await TestData.SettleAsync();
        var decided = server.Decisions.Count;
        window.ShowPhotos(PhotoScope.All);
        await TestData.UntilAsync(() => server.Decisions.Count == decided + 1, "the save tried");
        Assert.Contains(server.Import(token).Groups.SelectMany(group => group.Items), item => item == ("IMG_A3.JPG", null));

        // back: the edits are still here, with why (saved again on the way back: refused again)
        window.ShowImport();
        await TestData.UntilAsync(() => Shows(page, "Nicht in MatPhoto gespeichert: Bitte das Album benennen."), "why it is not saved");
        Assert.Equal(("", ImportFate.Skip), (page.Cards[1].Title.Text, page.Groups[0].Items.Single(item => item.FileName == "IMG_A3.JPG").Fate));

        // named again and saved for later: all of it in MatPhoto
        page.Cards[1].Title.Text = "Ausflug";
        await TestData.SettleAsync();
        page.GetVisualDescendants().OfType<Button>().Single(button => Shows(button, "Für später speichern")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await page.ServerDone;
        Assert.Equal("Ausflug", server.Import(token).Groups[1].Name);
        Assert.Contains(server.Import(token).Groups.SelectMany(group => group.Items), item => item == ("IMG_A3.JPG", "skip"));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_upload_still_under_way_is_said_and_neither_waited_for_nor_cancelled()
    {
        var server = await OpenMatPhotoAsync();
        var upload = server.AddUpload("2026.12.16 Anna Web", [("IMG_W1.JPG", new DateTime(2025, 5, 20, 10, 0, 0), null)]);
        var window = await TestData.WindowAsync();
        window.ShowImport();
        var page = window.ImportPage;
        await page.WaitingLoaded;
        await TestData.SettleAsync();

        await page.SortAsync(page.Waiting.Single(row => row.Name == "2026.12.16 Anna Web")); // "Weiter prüfen"
        await TestData.SettleAsync();
        Assert.True(Shows(page, "Wird noch hochgeladen."));
        Assert.Null(page.Plan);
        var asked = server.RequestsNow.Count(request => request == "GET import/" + upload);
        await TestData.SettleAsync();
        Assert.Equal(1, asked);
        Assert.Equal(asked, server.RequestsNow.Count(request => request == "GET import/" + upload));
        Assert.Equal("collecting", server.Import(upload).State);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_older_matphoto_is_said_once_and_a_review_is_cancelled_with_its_files_waiting()
    {
        var server = new FakeMatPhoto { KnowsImportEdits = false };
        server.AddWaiting("Backup Anna iPhone", [("IMG_A1.JPG", new DateTime(2025, 5, 3, 10, 0, 0), null), ("IMG_A2.JPG", new DateTime(2025, 5, 10, 10, 0, 0), null)]);
        Core.Sources.MatPhotoClient.HandlerFactory = () => server;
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
        var window = await TestData.WindowAsync();
        window.ShowImport();
        var page = window.ImportPage;
        await page.WaitingLoaded;
        await page.SortAsync(Assert.Single(page.Waiting));
        await page.PicturesLoaded;
        await TestData.SettleAsync();

        // no move, no skip of a file, no merge – said once
        Assert.True(Shows(page, ImportService.ServerUpdateMessage));
        Assert.False(page.Plan!.MovesFiles);
        page.Select(page.Groups[0].Items[0].SourcePath, KeyModifiers.None);
        await TestData.SettleAsync();
        Assert.True(page.SelectionBar.IsVisible);
        Assert.False(Shows(page, "Verschieben nach …") || Shows(page, "Neues Album aus Auswahl") || Shows(page, "Überspringen"));

        // "Import abbrechen" asks; confirmed, MatPhoto cancels it and the files wait again (an older MatPhoto tells no import folder: they stay where they are)
        page.GetVisualDescendants().OfType<Button>().Single(button => Shows(button, "Import abbrechen")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => Dialogs.ConfirmDialog.Current is not null, "the question");
        Assert.Equal("Die Dateien bleiben, wo sie sind.", Dialogs.ConfirmDialog.Current!.Message);
        Dialogs.ConfirmDialog.Current.Answer(true);
        await page.ServerDone;
        await page.WaitingLoaded;
        await TestData.SettleAsync();
        Assert.Null(page.Plan);
        Assert.Equal("cancelled", server.Import(server.TokenOf("Backup Anna iPhone")!).State);
        Assert.Equal(2, Assert.Single(page.Waiting).Count);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_sorted_review_is_not_dropped_without_a_question()
    {
        await _data.OpenSamplesAsync();
        var other = AnotherLibrary();
        var card = MatPhoto.Tests.InboxCard.Write(Path.Combine(_data.Folder, "Telefon"));
        var window = await TestData.WindowAsync();
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        window.ShowImport();
        var page = window.ImportPage;
        await page.AnalyzeAsync(card);
        await TestData.SettleAsync();
        void OtherSource() => page.GetVisualDescendants().OfType<Button>().Single(button => Shows(button, "Andere Quelle")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task AnswerAsync(bool drop)
        {
            await TestData.UntilAsync(() => Dialogs.ConfirmDialog.Current is not null, "the question");
            Dialogs.ConfirmDialog.Current!.Answer(drop);
            await TestData.UntilAsync(() => Dialogs.ConfirmDialog.Current is null, "the question is gone");
            await TestData.SettleAsync();
        }

        // nothing sorted yet: nothing is asked
        OtherSource();
        await TestData.SettleAsync();
        Assert.Null(page.Plan);

        await page.AnalyzeAsync(card);
        await TestData.SettleAsync();
        page.SetFate(page.Groups[0].Items[0].SourcePath, ImportFate.Skip);
        var groups = page.Groups.Count;

        OtherSource();
        await AnswerAsync(drop: false);
        Assert.Equal(groups, page.Groups.Count);

        // neither by another library nor by the end of MatPhoto
        var opened = window.OpenLibraryAsync(other.Id);
        await AnswerAsync(drop: false);
        Assert.False(await opened);
        Assert.NotEqual(other.Id, LibraryService.Current!.Id);
        window.CloseToTrayOrExit();
        await AnswerAsync(drop: false);
        Assert.Equal((0, true), (exits, window.CurrentPage is Pages.ImportPage));

        window.CloseToTrayOrExit();
        await AnswerAsync(drop: true);
        Assert.Equal(1, exits);
        OtherSource();
        await AnswerAsync(drop: true);
        Assert.Null(page.Plan);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_review_given_up_for_another_library_is_not_asked_about_again()
    {
        await _data.OpenSamplesAsync();
        var other = AnotherLibrary();
        var card = MatPhoto.Tests.InboxCard.Write(Path.Combine(_data.Folder, "Telefon"));
        var window = await TestData.WindowAsync();
        window.ShowImport();
        await window.ImportPage.AnalyzeAsync(card);
        await TestData.SettleAsync();
        window.ImportPage.SetFate(window.ImportPage.Groups[0].Items[0].SourcePath, ImportFate.Skip);
        window.ShowPhotos(PhotoScope.All);
        Assert.True(window.IsAtWork);

        var opened = window.OpenLibraryAsync(other.Id);
        await TestData.UntilAsync(() => Dialogs.ConfirmDialog.Current is not null, "the question");
        Dialogs.ConfirmDialog.Current!.Answer(true);
        Assert.True(await opened);

        Assert.False(window.IsAtWork);
        var end = window.MayEndAsync();
        await TestData.SettleAsync();
        Assert.Null(Dialogs.ConfirmDialog.Current);
        Assert.True(await end);
        window.IsExiting = true;
        window.Close();
    }

    /// <summary>A folder library "Andere" (empty) beside the one open.</summary>
    private Library AnotherLibrary()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_data.Folder, "Andere")).FullName;
        return LibraryService.Save(new LibraryInput { Name = "Andere", Kind = LibraryKind.Folder, FolderPath = folder });
    }

    /// <summary>The library "Familie" of a MatPhoto open, with a phone's backup of two days waiting in its import folder.</summary>
    private static async Task<FakeMatPhoto> OpenMatPhotoAsync()
    {
        var server = new FakeMatPhoto();
        var taken = new DateTime(2025, 5, 3, 10, 0, 0);
        server.AddWaiting("Backup Anna iPhone",
        [
            ("IMG_A1.JPG", taken, "Hamburg"), ("IMG_A2.JPG", taken.AddHours(1), "Hamburg"), ("IMG_A3.JPG", taken.AddHours(2), null),
            ("IMG_B1.JPG", taken.AddDays(7), "Berlin"), ("IMG_B2.JPG", taken.AddDays(7).AddHours(1), "Berlin"),
        ]);
        Core.Sources.MatPhotoClient.HandlerFactory = () => server;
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

    private static bool Shows(Control page, string text) => page.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == text && block.IsEffectivelyVisible);
}

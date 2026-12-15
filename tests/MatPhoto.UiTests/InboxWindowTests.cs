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
        page.Select(Key("IMG-20250503-WA0002.jpg"), KeyModifiers.Control);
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

    private static bool Shows(Control page, string text) => page.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == text && block.IsEffectivelyVisible);
}

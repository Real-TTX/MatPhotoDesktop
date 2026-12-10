using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Platform;
using ThixPhoto.Pages;
using ThixPhoto.Tests;

namespace ThixPhoto.UiTests;

/// <summary>
/// Step 3 of MatPhoto's docs/INBOX-RULES.md in the window: the tab "Import" of the library form with the rules of the inbox (added, filled, saved into
/// <c>.thixphoto/inbox-rules.json</c>), and the import review with "Was passiert" per album, a fate per photo and the folded "Aufräumen?" with "Alle verwerfen".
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

        // "Aufräumen?" folded with its files by reason; every album has "Was passiert"
        var cleanup = page.Cleanup!;
        Assert.Equal("Aufräumen?", AutomationProperties.GetName(cleanup));
        Assert.False(cleanup.IsExpanded);
        Assert.Equal(page.GroupFields.Count, page.GroupFates.Count);
        Assert.Equal(3, page.Plan!.Cleanup.Count);

        // a photo of the day rejected by itself (its menu); "Alle verwerfen" discards the screenshot too
        var photo = page.Groups.SelectMany(group => group.Items).Single(item => item.FileName == "IMG_20250503_121500.jpg");
        page.SetFate(photo.SourcePath, ImportFate.Reject);
        page.SetCleanupFates(ImportFate.Discard, keep: false);
        await TestData.SettleAsync();
        Assert.All(page.Groups.SelectMany(group => group.Items).Where(item => item.IsCleanup), item => Assert.Equal(ImportFate.Discard, item.Fate));

        // one receipt taken back out: it leaves "Aufräumen?"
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
}

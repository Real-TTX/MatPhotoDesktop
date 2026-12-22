using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MatDesktop;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;
using MatPhoto.Pages;

namespace MatPhoto.UiTests;

/// <summary>The tests that switch the language of the process run alone: every other test reads the German texts.</summary>
[CollectionDefinition(nameof(LanguageCollection), DisableParallelization = true)]
public sealed class LanguageCollection;

/// <summary>
/// MatPhoto in English (MatDesign docs/LANGUAGES.md, section 6): every page, tab and form of the main window and the photo view, opened with the sample library, shows no German
/// text: no ä, ö, ü or ß and none of the German words of <see cref="GermanWord"/>. The texts read are what a person reads or hears: the text of a text block, the content and header of a
/// control, a watermark, a tooltip, the name for a screen reader, the title, description, label and hint of MatDesktop's rows and fields. The samples themselves (album names, places,
/// titles in their sidecars) are data of the library and stay as they are: <see cref="IsData"/>.
/// </summary>
[Collection(nameof(LanguageCollection))]
public sealed partial class LanguageTests : IDisposable
{
    /// <summary>Texts that are German on purpose: the name of a language in itself, and the reason the video engine gave when this test process first loaded it (it is read once per process, before this test switched to English).</summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal) { "Deutsch" };

    private static bool IsVideoReason(string text) => MatPhoto.Core.Video.VideoSupport.Error is { Length: > 0 } reason && text.Contains(reason, StringComparison.Ordinal);

    private readonly TestData _data;

    public LanguageTests()
    {
        // English before the test data (the default presets of the fresh data folder are named in the language of the program)
        App.ApplyLanguage("en");
        _data = new TestData();
    }

    public void Dispose()
    {
        App.ApplyLanguage("de");
        _data.Dispose();
    }

    [GeneratedRegex(@"[äöüÄÖÜß]|\b(?:und|oder|nicht|kein|keine|keinen|mit|ohne|für|bei|auf|von|vom|zum|zur|der|die|das|den|dem|des|ist|sind|wird|werden|alle|Foto|Fotos|Bibliothek|Bibliotheken|Alben|Sammlung|Sammlungen|Einstellungen|Speichern|Zurück|Abbrechen|Ordner|Datei|Dateien|Papierkorb|Abgelehnt|Entdecken|Personen|Importieren|Exportieren|Vorgaben|Belichtung|Kontrast|Lichter|Tiefen|Sättigung|Schärfen|Körnung|Freistellen|Bewertung|Stichwörter|Titel|Beschreibung|Kamera|Objektiv|Neu|Strg|Uhr|Anmelden|Trennen|Verbindungen?)\b")]
    private static partial Regex GermanWord();

    [AvaloniaFact]
    public async Task Every_page_and_the_photo_view_speak_english()
    {
        Assert.False(MatLanguage.IsGerman);
        var library = await _data.OpenSamplesAsync();
        var waiting = Path.Combine(library, "Imports", "Backup Anna iPhone", "2026", "2026.11");
        Directory.CreateDirectory(waiting);
        MatPhoto.Tests.InboxCard.Write(waiting);
        var data = DataTexts();
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var window = await TestData.WindowAsync();

        async Task Look(string where, int rounds = 2)
        {
            await TestData.SettleAsync(rounds);
            foreach (var text in TextsOf(window))
            {
                if (!Allowed.Contains(text) && !IsVideoReason(text) && !IsData(text, data) && GermanWord().IsMatch(text))
                {
                    found.Add($"{where}: {text}");
                }
            }
        }

        window.ShowPhotos(PhotoScope.All);
        await Look("All photos", 4);
        // "Import" and "…" with Rejected and Trash (the menu is not open: its entries are read here)
        Assert.Equal(["Rejected", "Trash"], window.PhotosPage.MoreMenu().Items.OfType<MenuItem>().Select(item => item.Header as string));
        var grid = window.PhotosPage.Grid;
        await TestData.UntilAsync(() => grid.Photos.Count > 0, "the photos in the grid");
        if (MatPhoto.Core.Imaging.MagickSupport.IsAvailable)
        {
            // the place of a photo by GeoNames' English name, never the German one (Lissabon is the album's name, data of the library)
            grid.Select(grid.Photos.First(photo => photo.FileName == "PXL_20260308_101500.jpg").Id);
            await TestData.UntilAsync(() => window.PhotosPage.Panel.FactsText.Contains("Place ", StringComparison.Ordinal), "the facts of the photo of Lisbon");
            Assert.Contains("Place Lisbon, Portugal (", window.PhotosPage.Panel.FactsText, StringComparison.Ordinal);
            await Look("All photos, a photo of Lisbon");
        }

        window.ShowDevelop(grid.Photos[0].Id, grid.Photos);
        await window.DevelopPage.Showing;
        await window.DevelopPage.Rendering;
        await Look("Photo view", 4);
        window.ShowAlbums();
        await Look("Albums");
        window.ShowAlbumForm(null);
        await Look("Album form");
        window.ShowExplore();
        await Look("Explore", 4);
        var explore = Assert.IsType<ExplorePage>(window.CurrentPage);
        await TestData.UntilAsync(() => explore.Shown is not null, "the automatic albums");
        if (MatPhoto.Core.Imaging.MagickSupport.IsAvailable)
        {
            // the towns and countries by their English names (München, Lissabon, Deutschland only in a German program)
            Assert.Equal([("Hamburg", "Germany"), ("Bad Harzburg", "Germany"), ("Lisbon", "Portugal")], explore.Shown!.Places.Select(card => (card.Title, card.Subtitle)));
            Assert.Equal(["Germany", "Portugal"], explore.Shown.Countries.Select(card => card.Title));
        }
        window.ShowPeople();
        await Look("People");
        window.ShowCollections();
        await Look("Collections");
        window.ShowCollectionForm(null);
        await Look("Collection form");
        window.ShowImport();
        await window.ImportPage.WaitingLoaded;
        Assert.Single(window.ImportPage.Waiting);
        await Look("Import");

        // the review of a phone's folder: its albums, "Aussortieren" open, two photos chosen (the bar), one skipped; then a photo large
        var import = window.ImportPage;
        await import.AnalyzeAsync(MatPhoto.Tests.InboxCard.Write(Path.Combine(_data.Folder, "Phone")));
        await import.PicturesLoaded;
        Assert.Equal("Screenshots", import.Cards[^1].Heading.Text); // the album of the screenshots named in English too, not "Bildschirmfotos"
        import.Cleanup!.IsExpanded = true;
        var files = import.Groups.SelectMany(group => group.Items).Select(item => item.SourcePath).ToList();
        import.SetFates([files[0]], ImportFate.Skip);
        import.Select(files[0], Avalonia.Input.KeyModifiers.None);
        import.Select(files[1], Avalonia.Input.KeyModifiers.Control);
        await Look("Import review");
        import.OpenViewer(files[0]);
        await import.ViewerLoaded;
        await Look("Import viewer");
        import.CloseViewer();
        import.ShowSources();
        window.ShowLibraries();
        await Look("Libraries");
        window.ShowLibraryForm(null);
        await Look("Library form");
        foreach (var tab in new[] { PresetsPage.DevelopTab, PresetsPage.ExportTab })
        {
            window.ShowPresets(tab);
            await Look($"Presets, {tab}");
        }

        window.ShowDevelopPresetForm(null, null);
        await Look("Develop preset form");
        window.ShowExportPresetForm(null);
        await Look("Export preset form");
        window.ShowTrash();
        await Look("Trash");
        window.ShowRejected();
        await Look("Rejected");
        foreach (var tab in new[] { SettingsPage.GeneralTab, SettingsPage.LibraryTab, SettingsPage.ImportTab, SettingsPage.PresetsTab, SettingsPage.AiTab, SettingsPage.PeopleTab, SettingsPage.CloudTab, SettingsPage.UpdatesTab, SettingsPage.AdvancedTab })
        {
            window.ShowSettings(tab);
            await Look($"Settings, {tab}");
        }

        window.ShowAbout();
        await Look("About");

        window.IsExiting = true;
        window.Close();
        Assert.True(found.Count == 0, "German texts in the English program:\n" + string.Join("\n", found));
    }

    [Fact]
    public void The_looks_speak_the_language_in_force_whichever_was_asked_first()
    {
        Assert.Equal("Classic", Core.Business.LookService.Find("bw-classic")!.Name);
        App.ApplyLanguage("de");
        Assert.Equal("Klassisch", Core.Business.LookService.Find("bw-classic")!.Name);
        Assert.All(Core.Business.LookService.All, look => Assert.Contains(look.Group, Core.Business.LookService.Groups));
        App.ApplyLanguage("en");
        Assert.Equal("Classic", Core.Business.LookService.Find("bw-classic")!.Name);
    }

    [AvaloniaFact]
    public void The_setting_row_offers_the_system_deutsch_and_english_in_english()
    {
        var page = new SettingsPage();
        var row = page.FindControl<MatLanguageRow>("LanguageRow")!;
        Assert.Equal(["Deutsch", "English"], row.Choice.Items.OfType<MatLanguageChoice>().Skip(1).Select(choice => choice.Label));
        Assert.StartsWith("Like the system", row.Choice.Items.OfType<MatLanguageChoice>().First().Label, StringComparison.Ordinal);
    }

    /// <summary>The words of the sample library (album and folder names, places, titles, keywords, file names, the library's name): data, not texts of the program.</summary>
    private static HashSet<string> DataTexts()
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        foreach (var photo in CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items)
        {
            foreach (var part in new[] { photo.FileName, photo.Path, photo.AlbumPath, photo.Marks.Title, photo.Marks.Caption }.Concat(photo.Marks.Keywords))
            {
                if (!string.IsNullOrWhiteSpace(part))
                {
                    words.Add(part);
                    foreach (var piece in part.Split('/', ' '))
                    {
                        if (piece.Length > 2)
                        {
                            words.Add(piece);
                        }
                    }
                }
            }
        }

        if (LibraryService.Current is { } library)
        {
            words.Add(library.Name);
        }

        return words;
    }

    private static bool IsData(string text, HashSet<string> data) =>
        data.Contains(text) || GermanWord().Matches(text).All(match => data.Any(word => word.Contains(match.Value, StringComparison.Ordinal) && text.Contains(word, StringComparison.Ordinal)));

    /// <summary>What a person reads or hears in a window, as it is drawn now.</summary>
    private static IEnumerable<string> TextsOf(Window window)
    {
        var controls = window.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible)
            .Concat(window.GetLogicalDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible))
            .Distinct();
        foreach (var control in controls)
        {
            foreach (var text in TextsOf(control))
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    yield return text.Trim();
                }
            }
        }
    }

    private static IEnumerable<string?> TextsOf(Control control)
    {
        yield return AutomationProperties.GetName(control);
        yield return ToolTip.GetTip(control) as string;
        switch (control)
        {
            case TextBlock block:
                yield return block.Text;
                break;
            case TextBox box:
                yield return box.Watermark;
                break;
            case MatSettingRow row:
                yield return row.Title;
                yield return row.Description;
                break;
            case MatFormField field:
                yield return field.Label;
                yield return field.Hint;
                break;
            case Avalonia.Controls.Primitives.HeaderedContentControl headered:
                yield return headered.Header as string;
                yield return headered.Content as string;
                break;
            case ContentControl content:
                yield return content.Content as string;
                break;
        }
    }
}

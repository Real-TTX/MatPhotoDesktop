using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;
using MatPhoto.Dialogs;

namespace MatPhoto.Pages;

/// <summary>
/// The import from a memory card, a phone or a folder in three steps, like MatPhoto's: choose the source (the imports of this computer below); check the albums
/// MatPhoto suggests – photos close in time and place together, named after the town, a folder a person named as one album, screenshots per month –, each with
/// its thumbnails and places, its date and title, "Wohin" (a new album, or one the library has) and a switch; where the new albums go ("Neue Alben in"); what is
/// left out because the library has it already; then copy or move them.
/// </summary>
public sealed class ImportPage : UserControl
{
    /// <summary>How many thumbnails of an album the review shows before "+n".</summary>
    internal const int StripShown = 14;

    private static string NewAlbum => T("Ein neues Album", "A new album");

    private readonly PageFrame _frame = new(T("Importieren", "Import"), T("Fotos und Videos von einer Speicherkarte, einem Telefon oder einem Ordner in die Bibliothek holen.",
        "Bring photos and videos from a memory card, a phone or a folder into the library."));
    private readonly ContentControl _step = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly ProgressBar _progress = new() { Maximum = 1, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _progressText = new();
    private readonly ComboBox _mode = new() { MinWidth = 160, ItemsSource = new[] { T("Kopieren", "Copy"), T("Verschieben", "Move") } };
    private readonly ComboBox _into = new() { MinWidth = 300, MaxDropDownHeight = 360 };
    private readonly StackPanel _groupsPanel = new() { Spacing = 12 };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _import = Ui.Button("download", T("Importieren", "Import"), "MatButton.Primary");
    private readonly Button _other = Ui.Button("back", T("Andere Quelle", "Other source"));
    private readonly Button _cancel = Ui.Button("x", T("Abbrechen", "Cancel"));
    private List<ImportGroup> _groups = [];
    private ImportPlan? _plan;
    private CancellationTokenSource? _running;
    private CancellationTokenSource? _pictures;
    private readonly ContentControl _cleanupHost = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Dictionary<string, List<Action>> _tileRefresh = new(StringComparer.Ordinal);
    private List<Task>? _cleanupLoads;

    public ImportPage()
    {
        _progress.Themed("MatProgress");
        _progressText.Themed("MatText.Muted");
        AutomationProperties.SetName(_mode, T("Beim Import", "When importing"));
        AutomationProperties.SetName(_into, T("Neue Alben in", "New albums in"));
        _into.ItemTemplate = new FuncDataTemplate<AlbumPlace>((place, _) => place is null ? new Panel() : PlaceRow(place, indent: true), supportsRecycling: false);
        _into.SelectionBoxItemTemplate = new FuncDataTemplate<AlbumPlace>((place, _) => place is null ? new Panel() : PlaceRow(place, indent: false), supportsRecycling: false);
        _into.SelectionChanged += (_, _) => RefreshGroups();
        _import.Click += async (_, _) => await RunAsync();
        _other.Click += (_, _) => ShowSources();
        _cancel.Click += (_, _) => _running?.Cancel();
        _frame.Body = _step;
        Content = _frame;
        AttachedToVisualTree += (_, _) =>
        {
            if (_running is null && _plan is null)
            {
                ShowSources();
            }
        };
        DetachedFromVisualTree += (_, _) => _pictures?.Cancel();
    }

    internal IReadOnlyList<ImportGroup> Groups => _groups;

    internal ImportPlan? Plan => _plan;

    internal Button ImportButton => _import;

    internal ComboBox IntoBox => _into;

    /// <summary>The thumbnail loads of the review that are still running (the UI tests wait for them).</summary>
    internal Task PicturesLoaded { get; private set; } = Task.CompletedTask;

    /// <summary>The fields of each album of the review, in order (the UI tests change them).</summary>
    internal List<(CheckBox Include, TextBox Title, ComboBox Album, Panel Strip)> GroupFields { get; } = [];

    /// <summary>"Was passiert" of each album of the review, in order.</summary>
    internal List<ComboBox> GroupFates { get; } = [];

    /// <summary>The group "Aufräumen?" while the review shows one.</summary>
    internal Expander? Cleanup => _cleanupHost.Content as Expander;

    /// <summary>
    /// The fate of one file (MatPhoto's docs/INBOX-RULES.md): its own (null: as its group); <paramref name="dismissed"/> true takes it out of "Aufräumen?", false
    /// puts it back, null leaves it. Every tile of the file, the summary and "Aufräumen?" follow.
    /// </summary>
    internal void SetFate(string sourcePath, ImportFate? fate, bool? dismissed = null)
    {
        for (var index = 0; index < _groups.Count; index++)
        {
            var group = _groups[index];
            if (group.Items.Any(item => item.SourcePath == sourcePath))
            {
                _groups[index] = group with
                {
                    Items = [.. group.Items.Select(item => item.SourcePath != sourcePath ? item
                        : item with { Fate = fate, RuleDismissed = dismissed is { } taken && item.RuleIndex is not null ? taken : item.RuleDismissed })],
                };
            }
        }

        if (_tileRefresh.TryGetValue(sourcePath, out var refreshers))
        {
            refreshers.ForEach(refresh => refresh());
        }

        ShowSummary();
        if (dismissed is not null)
        {
            ShowCleanup();
        }
    }

    /// <summary>"Alle verwerfen / ablehnen / behalten" of "Aufräumen?".</summary>
    internal void SetCleanupFates(ImportFate? fate, bool keep)
    {
        foreach (var item in _groups.SelectMany(group => group.Items).Where(item => item.IsCleanup).ToList())
        {
            SetFate(item.SourcePath, keep ? null : fate, keep ? true : null);
        }

        ShowCleanup();
    }

    private ImportItem? Current(string sourcePath) => _groups.SelectMany(group => group.Items).FirstOrDefault(item => item.SourcePath == sourcePath);

    /// <summary>Shows a plan made elsewhere (the snapshots: a card shown as <c>E:\DCIM</c> on every machine).</summary>
    internal void ShowPlan(ImportPlan plan)
    {
        _plan = plan;
        _groups = [.. plan.Groups];
        ShowPlan();
    }

    /// <summary>Starts with this folder (tests, a card that was just inserted).</summary>
    public Task AnalyzeAsync(string folder) => AnalyzeFolderAsync(folder);

    /// <summary>The first step: the cards and drives that hold photos, a folder of one's own, and the imports of this computer.</summary>
    public void ShowSources()
    {
        _plan = null;
        _pictures?.Cancel();
        _frame.Message.Hide();
        _frame.SetFooter(new Panel());
        var cards = new WrapPanel();
        foreach (var drive in RemovableDrives())
        {
            cards.Children.Add(SourceCard("hard-drive", drive.Label, drive.Path, () => _ = AnalyzeFolderAsync(drive.Path)));
        }

        var pickedCard = SourceCard("folder-open", T("Ordner wählen …", "Choose a folder …"), T("Ein Ordner auf diesem Computer, im Netz oder auf einem Telefon", "A folder on this computer, on the network or on a phone"), async () =>
        {
            if (await FolderPicker.PickAsync(this, T("Woher sollen die Fotos kommen?", "Where should the photos come from?")) is { } folder)
            {
                await AnalyzeFolderAsync(folder);
            }
        });
        cards.Children.Add(pickedCard);
        var note = LibraryService.Current is null
            ? T("Lege zuerst eine Bibliothek an.", "Create a library first.")
            : LibraryService.CanWrite ? F("Die Fotos kommen in „{0}“.", "The photos go into “{0}”.", LibraryService.Current.Name) : F("In „{0}“ darfst du nichts hinzufügen.", "You can’t add anything to “{0}”.", LibraryService.Current.Name);
        var how = Ui.Text(T("MatPhoto liest jede Datei – wann und wo sie aufgenommen wurde, ob sie ein Bildschirmfoto ist und ob du sie schon hast (am Inhalt, "
            + "auch unter anderem Namen) – und schlägt Alben vor: Fotos, die zeitlich und örtlich nah sind, zusammen, benannt nach dem Ort.",
            "MatPhoto reads every file – when and where it was taken, whether it is a screenshot and whether you already have it (by its content, "
            + "also under another name) – and suggests albums: photos close in time and place together, named after the place."), "MatText.Muted");
        how.TextWrapping = TextWrapping.Wrap;
        how.MaxWidth = 760;
        how.HorizontalAlignment = HorizontalAlignment.Left;
        var content = new StackPanel { Spacing = 14, Children = { Ui.Text(note, "MatText.Muted"), cards, how } };
        if (History() is { } history)
        {
            content.Children.Add(history);
        }

        _step.Content = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    /// <summary>"Zuletzt importiert": the last imports of this computer into the open library, each with its albums to open.</summary>
    private Control? History()
    {
        var runs = ImportService.History(8);
        if (runs.Count == 0)
        {
            return null;
        }

        var list = new StackPanel { Spacing = 10 };
        foreach (var run in runs)
        {
            var counts = $"{Formats.Files(run.Imported)} {(run.Moved ? T("verschoben", "moved") : T("kopiert", "copied"))}"
                + (run.Skipped > 0 ? F(" · {0} übersprungen", " · {0} skipped", Formats.Count(run.Skipped)) : "")
                + (run.Failed > 0 ? F(" · {0} nicht lesbar oder fehlgeschlagen", " · {0} unreadable or failed", Formats.Count(run.Failed)) : "")
                + (run.Cancelled ? T(" · abgebrochen", " · canceled") : "");
            var albums = new WrapPanel();
            foreach (var album in run.Albums.Take(6))
            {
                var open = Ui.Button("folder-open", LibraryLayout.NameOf(album), "MatButton.Link");
                open.Margin = new Thickness(0, 0, 8, 0);
                ToolTip.SetTip(open, album);
                open.Click += (_, _) => Ui.MainOf(this)?.ShowPhotos(PhotoScope.Album, album);
                albums.Children.Add(open);
            }

            if (run.Albums.Count > 6)
            {
                albums.Children.Add(new TextBlock { Text = $"+{run.Albums.Count - 6}", VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted"));
            }

            list.Children.Add(new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = $"{run.Date.ToString("g", CultureInfo.CurrentCulture)} · {run.Source}", FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = counts, FontSize = MatTokens.Type.FsSm }.Themed("MatText.Muted"),
                    albums,
                },
            });
        }

        return Ui.Card(new StackPanel
        {
            Spacing = 12,
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new MatIcon { Icon = "clock", Size = 16 }, Ui.Text(T("Zuletzt importiert", "Recently imported"), weight: FontWeight.SemiBold) } }, list },
        }, new Thickness(18, 14));
    }

    private async Task AnalyzeFolderAsync(string folder)
    {
        if (_running is not null)
        {
            return;
        }

        _frame.Message.Hide();
        _running = new CancellationTokenSource();
        ShowProgress(T("Lese die Dateien …", "Reading the files …"));
        try
        {
            var progress = new Progress<WorkProgress>(work => ShowWork(work, T("Lese", "Reading")));
            _plan = await ImportService.AnalyzeAsync(folder, progress, _running.Token);
            _groups = [.. _plan.Groups];
            ShowPlan();
        }
        catch (OperationCanceledException)
        {
            ShowSources();
        }
        catch (BusinessException exception)
        {
            ShowSources();
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            _running?.Dispose();
            _running = null;
        }
    }

    private void ShowProgress(string text)
    {
        _progress.Value = 0;
        _progressText.Text = text;
        _step.Content = new StackPanel { Spacing = 10, Margin = new Thickness(0, 20, 0, 0), Children = { Loose(_progress), Loose(_progressText) } };
        _frame.SetFooter(new ActionBar { Children = { Loose(_cancel) } });
    }

    private void ShowWork(WorkProgress work, string verb)
    {
        _progress.Value = work.Fraction;
        _progressText.Text = work.Current.StartsWith("Vergleiche", StringComparison.Ordinal) || work.Current.StartsWith("Comparing", StringComparison.Ordinal) ? $"{work.Current} …"
            : work.Current.Length > 0 ? F("{0} {1} von {2}: {3}", "{0} {1} of {2}: {3}", verb, Formats.Count(work.Done + 1), Formats.Count(work.Total), work.Current)
            : F("{0} Dateien", "{0} files", Formats.Count(work.Total));
    }

    /// <summary>The second step: the suggested albums to check.</summary>
    private void ShowPlan()
    {
        if (_plan is null)
        {
            return;
        }

        if (_plan.FileCount == 0)
        {
            ShowSources();
            _frame.Message.Show(F("In „{0}“ sind keine Fotos oder Videos.", "There are no photos or videos in “{0}”.", _plan.SourceFolder), InfoSeverity.Info);
            return;
        }

        _pictures?.Cancel();
        _pictures = new CancellationTokenSource();
        var loads = new List<Task>();
        _mode.SelectedIndex = (int)SettingsService.Get().ImportMode;
        var places = AlbumService.MoveTargets().ToList();

        // the albums of a review before are gone: their refreshers must not run when the places are set (a second plan with fewer albums)
        _refreshGroups = null;
        _into.ItemsSource = places;
        _into.SelectedItem = places.FirstOrDefault(place => place.Path == _plan.Into) ?? places.FirstOrDefault();
        _into.IsEnabled = LibraryService.CanWrite;
        _groupsPanel.Children.Clear();
        GroupFields.Clear();
        GroupFates.Clear();
        _tileRefresh.Clear();
        _refreshGroups = null;
        for (var index = 0; index < _groups.Count; index++)
        {
            _groupsPanel.Children.Add(GroupCard(index, loads));
        }

        // "Aufräumen?" (folded, above the duplicates): the files the rules of the inbox name
        _cleanupLoads = loads;
        ShowCleanup();
        _groupsPanel.Children.Add(Loose(_cleanupHost));

        if (_plan.Duplicates.Count > 0)
        {
            var known = _plan.Duplicates.Count(item => item.IsDuplicate);
            var files = Formats.Files(_plan.Duplicates.Count);
            var one = _plan.Duplicates.Count == 1;
            var text = known == _plan.Duplicates.Count
                ? one ? F("{0} bleibt draußen: Die Bibliothek hat sie schon", "{0} stays out: the library already has it", files)
                    : F("{0} bleiben draußen: Die Bibliothek hat sie schon", "{0} stay out: the library already has them", files)
                : one ? F("{0} bleibt draußen: schon in der Bibliothek oder doppelt in dieser Quelle", "{0} stays out: already in the library or twice in this source", files)
                    : F("{0} bleiben draußen: schon in der Bibliothek oder doppelt in dieser Quelle", "{0} stay out: already in the library or twice in this source", files);
            _groupsPanel.Children.Add(ItemList("copy", text, _plan.Duplicates, item => item.IsDuplicate ? F("hat die Bibliothek als {0}", "the library has it as {0}", item.DuplicateOf)
                : F("wie {0} in dieser Quelle", "same as {0} in this source", Path.GetFileName(item.TwinOf)), loads));
        }

        if (_plan.Unreadable.Count > 0)
        {
            _groupsPanel.Children.Add(ItemList("alert", F("{0} konnten nicht gelesen werden", "{0} could not be read", Formats.Files(_plan.Unreadable.Count)), _plan.Unreadable, item => item.Error, null));
        }

        ShowSummary();
        var options = new WrapPanel
        {
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 24, 8), Children = { Ui.Text(T("Neue Alben in", "New albums in"), "MatText.Muted"), Loose(_into) } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 8), Children = { Ui.Text(T("Beim Import", "When importing"), "MatText.Muted"), Loose(_mode) } },
            },
        };
        foreach (var child in options.Children.OfType<StackPanel>())
        {
            foreach (var text in child.Children.OfType<TextBlock>())
            {
                text.VerticalAlignment = VerticalAlignment.Center;
            }
        }

        var top = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 12), Children = { Loose(_summary), options } };
        var scroll = new ScrollViewer { Content = Loose(_groupsPanel), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var body = new DockPanel();
        body.Children.Add(Ui.Docked(top, Dock.Top));
        body.Children.Add(scroll);
        _step.Content = body;
        _import.IsEnabled = LibraryService.CanWrite;
        _frame.SetFooter(new ActionBar { Children = { Loose(_import), Loose(_other) } });
        PicturesLoaded = Task.WhenAll(loads);
    }

    private void ShowSummary()
    {
        if (_plan is null)
        {
            return;
        }

        var selected = _groups.Sum(group => group.Items.Count(group.Imports));
        var bytes = _groups.Sum(group => group.Items.Where(group.Imports).Sum(item => item.Size));
        var albums = _groups.Count(group => group.Items.Any(group.Imports));
        var rejected = _groups.Sum(group => group.Items.Count(item => group.Imports(item) && group.FateOf(item) == ImportFate.Reject));
        var discarded = _groups.Sum(group => group.Items.Count(group.Discards));
        var fates = (rejected > 0 ? F(" Davon {0} abgelehnt.", " {0} of them rejected.", Formats.Count(rejected)) : "")
            + (discarded > 0 ? F(" {0} verworfen.", " {0} discarded.", Formats.Files(discarded)) : "");
        var duplicates = _plan.DuplicateCount > 0 ? F(" {0} davon hast du schon.", " You already have {0} of them.", Formats.Count(_plan.DuplicateCount)) : "";
        _summary.Text = F("{0} in {1}.{2} {3} {4} vorgeschlagen – ", "{0} in {1}.{2} {3} {4} suggested – ",
                Formats.Files(_plan.FileCount), _plan.SourceFolder, duplicates, _groups.Count, _groups.Count == 1 ? T("Album", "album") : T("Alben", "albums"))
            + F("prüfe die Namen, schalte aus, was du nicht willst, oder lege eine Gruppe in ein vorhandenes Album. Ausgewählt: {0} ({1}) in {2} {3}.{4}",
                "check the names, switch off what you don’t want, or put a group into an existing album. Selected: {0} ({1}) in {2} {3}.{4}",
                Formats.Count(selected), Formats.Bytes(bytes), albums, albums == 1 ? T("Album", "album") : T("Alben", "albums"), fates);
        _import.IsEnabled = (selected > 0 || discarded > 0) && LibraryService.CanWrite;
    }

    private string Into => (_into.SelectedItem as AlbumPlace)?.Path ?? "";

    private Action? _refreshGroups;

    private void RefreshGroups() => _refreshGroups?.Invoke();

    private Control GroupCard(int index, List<Task> loads)
    {
        var group = _groups[index];
        var check = new CheckBox { IsChecked = group.SelectedCount > 0, VerticalAlignment = VerticalAlignment.Center };
        var date = new CalendarDatePicker { Width = 170, SelectedDate = group.Date?.ToDateTime(TimeOnly.MinValue), Watermark = T("Ohne Datum", "No date") };
        var title = new TextBox { Text = group.Title, Watermark = T("Name des Albums, z. B. Urlaub in Lissabon", "Album name, e.g. Holiday in Lisbon"), MinWidth = 260 };
        var album = new ComboBox { MinWidth = 300, MaxDropDownHeight = 360 };
        var fate = new ComboBox { MinWidth = 300, ItemsSource = new[] { T("Importieren", "Import"), T("Importieren, aber ablehnen", "Import, but reject"), T("Verwerfen (nicht importieren)", "Discard (don’t import)") }, SelectedIndex = (int)group.Fate };
        AutomationProperties.SetName(fate, F("Was passiert mit Album {0}", "What happens to album {0}", index + 1));
        ToolTip.SetTip(fate, T("Abgelehnte Fotos kommen ins Album, aber nicht in die Erinnerungen. Verworfene Dateien werden nicht importiert (beim Verschieben: in den Papierkorb). Rechtsklick auf ein Foto: ein eigenes Schicksal.",
            "Rejected photos go into the album, but not into the memories. Discarded files are not imported (when moving: into the trash). Right-click a photo: a fate of its own."));
        var target = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm };
        AutomationProperties.SetName(check, F("Album {0} importieren", "Import album {0}", index + 1));
        AutomationProperties.SetName(date, F("Datum von Album {0}", "Date of album {0}", index + 1));
        AutomationProperties.SetName(title, F("Name von Album {0}", "Name of album {0}", index + 1));
        AutomationProperties.SetName(album, F("Wohin Album {0}", "Where album {0} goes", index + 1));
        target.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");

        // "Wohin": a new album, or one of the library – the ones of the dates nearest first
        var choices = new List<object> { NewAlbum };
        choices.AddRange(ImportService.AlbumChoices(group.Date ?? (group.Items.Count > 0 ? DateOnly.FromDateTime(group.Items[0].TakenDate) : null)).Select(record => record.Path));
        if (group.ExistingAlbumPath.Length > 0 && !choices.Contains(group.ExistingAlbumPath))
        {
            choices.Insert(1, group.ExistingAlbumPath);
        }

        album.ItemsSource = choices;
        album.SelectedItem = group.ExistingAlbumPath.Length > 0 ? group.ExistingAlbumPath : NewAlbum;
        album.ItemTemplate = new FuncDataTemplate<object>((choice, _) => new TextBlock
        {
            Text = choice is string path && path != NewAlbum ? LibraryLayout.NameOf(path) : NewAlbum,
            TextTrimming = TextTrimming.CharacterEllipsis,
            [ToolTip.TipProperty] = choice as string,
        }, supportsRecycling: false);

        void Update()
        {
            var current = _groups[index];
            var first = current.Items.Min(item => item.TakenDate);
            var last = current.Items.Max(item => item.TakenDate);
            var span = first.Date == last.Date ? first.ToString(T("d. MMMM yyyy", "MMMM d, yyyy"), CultureInfo.CurrentCulture)
                : $"{first.ToString("d", CultureInfo.CurrentCulture)} – {last.ToString("d", CultureInfo.CurrentCulture)}";
            var duplicates = current.Items.Count(item => item.IsDuplicate);
            string where;
            if (current.ExistingAlbumPath.Length > 0)
            {
                where = F("in das Album {0}", "into the album {0}", current.ExistingAlbumPath);
            }
            else if (LibraryService.Current is { } library && AlbumNames.Compose(current.Date, current.Title, library.AlbumDateFormat).Length > 0)
            {
                var path = AlbumService.PlannedPath(null, current.Date, current.Title, Into);
                where = AlbumService.Find(path) is null ? F("in das neue Album {0}", "into the new album {0}", path) : F("in das Album {0}, das es schon gibt", "into the album {0}, which already exists", path);
            }
            else
            {
                where = T("– gib einen Namen oder ein Datum an", "– enter a name or a date");
            }

            target.Text = $"{Formats.Files(current.Items.Count)} · {span}{(duplicates > 0 ? F(" · {0} hast du schon", " · you already have {0}", duplicates) : "")} · {where}";
            date.IsEnabled = title.IsEnabled = check.IsChecked == true && current.ExistingAlbumPath.Length == 0 && current.Fate != ImportFate.Discard;
            album.IsEnabled = check.IsChecked == true && current.Fate != ImportFate.Discard;
            fate.IsEnabled = check.IsChecked == true;
            foreach (var item in current.Items)
            {
                if (_tileRefresh.TryGetValue(item.SourcePath, out var refreshers))
                {
                    refreshers.ForEach(refresh => refresh());
                }
            }
            ShowSummary();
        }

        void Change(Func<ImportGroup, ImportGroup> change)
        {
            _groups[index] = change(_groups[index]);
            Update();
        }

        check.IsCheckedChanged += (_, _) =>
            Change(current => current with { Items = [.. current.Items.Select(item => item with { IsSelected = check.IsChecked == true })] });
        date.SelectedDateChanged += (_, _) => Change(current => current with { Date = date.SelectedDate is { } value ? DateOnly.FromDateTime(value) : null });
        title.TextChanged += (_, _) => Change(current => current with { Title = (title.Text ?? "").Trim() });
        fate.SelectionChanged += (_, _) => Change(current => current with { Fate = (ImportFate)Math.Max(0, fate.SelectedIndex) });
        album.SelectionChanged += (_, _) =>
        {
            var chosen = album.SelectedItem as string is { } path && path != NewAlbum ? path : "";
            Change(current => current with { ExistingAlbumPath = chosen });
            if (chosen.Length > 0 && AlbumService.Find(chosen) is { } record)
            {
                // the name shows the album it goes into (and stays when "Ein neues Album" is chosen again)
                date.SelectedDate = record.Date?.ToDateTime(TimeOnly.MinValue);
                title.Text = record.Title;
            }
        };
        _refreshGroups += Update;
        Update();

        // the head: why these files are one album, when, how many; the places; the thumbnails
        var (icon, reason) = group.Reason switch
        {
            ImportReason.Folder => ("folder", F("Aus einem Ordner: {0}", "From a folder: {0}", group.Key["folder:".Length..])),
            ImportReason.Place => ("globe", T("Gleiche Zeit und gleicher Ort", "Same time and place")),
            ImportReason.Screenshots => ("monitor", T("Bildschirmfotos eines Monats", "Screenshots of a month")),
            ImportReason.NoDate => ("calendar", T("Ohne Datum", "No date")),
            _ => ("clock", T("Zeitlich nah", "Close in time")),
        };
        var head = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children =
            {
                check,
                new MatIcon { Icon = icon, Size = 16, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = $"Album {index + 1}", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                new StatePill(reason, icon, Tone.Muted),
            },
        };
        var placeNames = group.Places;
        var placeText = placeNames.Count == 0 ? T("Kein Ort in den Fotos (sie haben keine GPS-Position)", "No place in the photos (they have no GPS position)")
            : string.Join(", ", placeNames.Take(3)) + (placeNames.Count > 3 ? F(" und {0} weitere", " and {0} more", placeNames.Count - 3) : "")
              + (group.LocatedCount < group.Items.Count ? F(" · {0} von {1} mit Ort", " · {0} of {1} with a place", group.LocatedCount, group.Items.Count) : "");
        var place = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                new MatIcon { Icon = "globe", Size = 14, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = placeText, FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center },
            },
        };
        place.Use(TextBlock.ForegroundProperty, placeNames.Count == 0 ? "Mat.TextFaint" : "Mat.TextMuted");
        var strip = Strip(group.Items, loads, decidable: true);
        GroupFields.Add((check, title, album, strip));
        GroupFates.Add(fate);

        var fields = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                head,
                place,
                strip,
                new WrapPanel
                {
                    Children =
                    {
                        Labeled(T("Datum", "Date"), date),
                        Labeled("Name", title),
                        Labeled(T("Wohin", "Where to"), album),
                        Labeled(T("Was passiert", "What happens"), fate),
                    },
                },
                target,
            },
        };
        return new Border { Padding = new Thickness(16, 12), Child = fields }.Themed("MatCard");
    }

    /// <summary>A control of the page placed again (each step builds its panels anew): out of the panel or the host it was in.</summary>
    private static T Loose<T>(T control)
        where T : Control
    {
        switch (control.Parent)
        {
            case Panel panel:
                panel.Children.Remove(control);
                break;
            case ContentControl host when ReferenceEquals(host.Content, control):
                host.Content = null;
                break;
        }

        return control;
    }

    private static Control Labeled(string label, Control field) => new StackPanel
    {
        Spacing = 4,
        Margin = new Thickness(0, 0, 14, 4),
        Children = { new TextBlock { Text = label, FontSize = MatTokens.Type.FsSm }.Themed("MatText.Muted"), field },
    };

    /// <summary>The thumbnails of files: the first <see cref="StripShown"/>, the rest behind "+n".</summary>
    private WrapPanel Strip(IReadOnlyList<ImportItem> items, List<Task>? loads, bool decidable = false)
    {
        var strip = new WrapPanel();
        for (var index = 0; index < items.Count; index++)
        {
            var tile = Tile(items[index], loads, index < StripShown, decidable);
            tile.IsVisible = index < StripShown;
            strip.Children.Add(tile);
        }

        if (items.Count > StripShown)
        {
            var more = new Button { Content = $"+{items.Count - StripShown}", Width = 72, Height = 72, Margin = new Thickness(0, 0, 6, 6), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(more, F("Alle {0} Dateien zeigen", "Show all {0} files", items.Count));
            ToolTip.SetTip(more, F("Alle {0} Dateien zeigen", "Show all {0} files", items.Count));
            more.Click += (_, _) =>
            {
                strip.Children.Remove(more);
                var hidden = strip.Children.Where(child => !child.IsVisible).ToList();
                foreach (var child in hidden)
                {
                    child.IsVisible = true;
                    if (child.Tag is Func<Task> load)
                    {
                        _ = load();
                    }
                }
            };
            strip.Children.Add(more);
        }

        return strip;
    }

    /// <summary>One file of the review: its thumbnail (a video or a file Skia cannot read: an icon), the name, date, camera and place on the tooltip.</summary>
    private Control Tile(ImportItem item, List<Task>? loads, bool loadNow, bool decidable = false)
    {
        var image = new Image { Stretch = Stretch.UniformToFill };
        var rejectMark = new MatIcon { Icon = "x", Size = 24, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var discardMark = new MatIcon { Icon = "trash", Size = 22, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var veil = new Border { Background = new SolidColorBrush(Color.FromArgb(110, 0, 0, 0)), IsVisible = false };
        var holder = new Border
        {
            Width = 72,
            Height = 72,
            Margin = new Thickness(0, 0, 6, 6),
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Child = new Panel
            {
                Children =
                {
                    new MatIcon { Icon = item.Kind == MediaKind.Video ? "play" : "image", Size = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                    image,
                    veil,
                    rejectMark,
                    discardMark,
                },
            },
        };
        holder.Use(Border.BackgroundProperty, "Mat.Surface2");
        var tip = string.Join(" · ", new[] { item.FileName, item.TakenDate.ToString("g", CultureInfo.CurrentCulture), item.SourceFolder, item.CameraModel, item.Place ?? item.Country, item.RuleReason }
            .Where(part => !string.IsNullOrEmpty(part)));
        ToolTip.SetTip(holder, tip);
        AutomationProperties.SetName(holder, item.FileName);
        rejectMark.IsVisible = discardMark.IsVisible = false;
        if (decidable)
        {
            // the fate of this file: what it shows, a menu to change it (right click)
            void Refresh()
            {
                var current = Current(item.SourcePath) ?? item;
                var group = _groups.FirstOrDefault(g => g.Items.Any(i => i.SourcePath == item.SourcePath));
                var shown = group is null ? current.Fate : group.Discards(current) ? ImportFate.Discard : group.Imports(current) ? group.FateOf(current) : null;
                rejectMark.IsVisible = shown == ImportFate.Reject;
                discardMark.IsVisible = shown == ImportFate.Discard;
                veil.IsVisible = shown is ImportFate.Reject or ImportFate.Discard;
                veil.Background = new SolidColorBrush(shown == ImportFate.Discard ? Color.FromArgb(130, 170, 25, 40) : Color.FromArgb(110, 0, 0, 0));
                AutomationProperties.SetHelpText(holder, shown switch { ImportFate.Reject => T("wird abgelehnt", "will be rejected"), ImportFate.Discard => T("wird verworfen", "will be discarded"), _ => "" });
            }

            MenuItem Choice(string header, string icon, Action act)
            {
                var entry = new MenuItem { Header = header, Icon = new MatIcon { Icon = icon, Size = 14 } };
                entry.Click += (_, _) => act();
                return entry;
            }

            holder.ContextMenu = new ContextMenu
            {
                ItemsSource = new object[]
                {
                    Choice(T("Importieren", "Import"), "check", () => SetFate(item.SourcePath, (Current(item.SourcePath) ?? item).RuleIndex is null ? ImportFate.Import : null, true)),
                    Choice(T("Ablehnen (importiert, nicht in den Erinnerungen)", "Reject (imported, not in the memories)"), "x", () => SetFate(item.SourcePath, ImportFate.Reject)),
                    Choice(T("Verwerfen (nicht importieren)", "Discard (don’t import)"), "trash", () => SetFate(item.SourcePath, ImportFate.Discard)),
                    Choice(T("Wie das Album", "Like the album"), "undo", () => SetFate(item.SourcePath, null, false)),
                },
            };
            if (!_tileRefresh.TryGetValue(item.SourcePath, out var list))
            {
                _tileRefresh[item.SourcePath] = list = [];
            }

            list.Add(Refresh);
            Refresh();
        }

        var token = _pictures?.Token ?? CancellationToken.None;
        async Task LoadAsync()
        {
            try
            {
                var jpeg = await ImportService.ThumbnailAsync(item, token);
                if (jpeg is not null && !token.IsCancellationRequested && await Task.Run(() => PhotoImages.Decode(jpeg), token) is { } bitmap)
                {
                    image.Source = bitmap;
                }
            }
            catch (OperationCanceledException)
            {
                // the review was left
            }
        }

        holder.Tag = (Func<Task>)LoadAsync;
        if (loadNow)
        {
            var load = LoadAsync();
            loads?.Add(load);
        }

        return holder;
    }

    /// <summary>
    /// "Aufräumen?" (MatPhoto's docs/INBOX-RULES.md), folded above the duplicates: the files a rule of the inbox names, by reason, with what the rule does;
    /// "Alle verwerfen", "Alle ablehnen", "Alle behalten". Built again when a file is taken out or put back.
    /// </summary>
    private void ShowCleanup()
    {
        var files = _groups.SelectMany(group => group.Items).Where(item => item.IsCleanup).ToList();
        if (files.Count == 0)
        {
            _cleanupHost.Content = null;
            _cleanupHost.IsVisible = false;
            return;
        }

        var wasOpen = Cleanup?.IsExpanded == true;
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(new TextBlock
        {
            Text = T("Die Regeln des Eingangs schlagen diese Dateien vor. Verwirf oder lehne sie alle ab, oder behalte einzelne (Rechtsklick auf ein Foto).",
                "The inbox rules suggest these files. Discard or reject them all, or keep some of them (right-click a photo)."),
            TextWrapping = TextWrapping.Wrap,
            FontSize = MatTokens.Type.FsSm,
        }.Themed("MatText.Muted"));
        foreach (var reason in files.GroupBy(item => (item.RuleReason, item.RuleAction)))
        {
            var then = reason.Key.RuleAction switch
            {
                InboxRuleAction.Reject => T("von der Regel abgelehnt", "rejected by the rule"),
                InboxRuleAction.Discard => T("von der Regel verworfen", "discarded by the rule"),
                _ => T("vorgeschlagen", "suggested"),
            };
            body.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = reason.Key.RuleReason, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                    new StatePill(then, reason.Key.RuleAction == InboxRuleAction.Discard ? "trash" : reason.Key.RuleAction == InboxRuleAction.Reject ? "x" : "sparkles", Tone.Muted),
                    new TextBlock { Text = Formats.Files(reason.Count()), FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted"),
                },
            });
            body.Children.Add(Strip([.. reason], _cleanupLoads, decidable: true));
        }

        var discardAll = Ui.Button("trash", T("Alle verwerfen", "Discard all"), "MatButton.Danger");
        var rejectAll = Ui.Button("x", T("Alle ablehnen", "Reject all"));
        var keepAll = Ui.Button("check", T("Alle behalten", "Keep all"));
        discardAll.Click += (_, _) => SetCleanupFates(ImportFate.Discard, keep: false);
        rejectAll.Click += (_, _) => SetCleanupFates(ImportFate.Reject, keep: false);
        keepAll.Click += (_, _) => SetCleanupFates(null, keep: true);
        var actions = new WrapPanel { Children = { rejectAll, keepAll, discardAll } };
        foreach (var button in actions.Children)
        {
            button.Margin = new Thickness(0, 0, 8, 0);
        }

        if (Ui.MainOf(this) is not null && LibraryService.Current is { } library)
        {
            var rules = Ui.Button("sliders", T("Regeln des Eingangs …", "Inbox rules …"), "MatButton.Link");
            rules.Click += (_, _) => Ui.MainOf(this)?.ShowLibraryForm(library.Id);
            actions.Children.Add(rules);
        }

        body.Children.Add(actions);
        var title = F("Aufräumen? · {0}", "Clean up? · {0}", Formats.Files(files.Count));
        var expander = new Expander
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsExpanded = wasOpen,
            Header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new MatIcon { Icon = "sparkles", Size = 16 }, new TextBlock { Text = title, FontWeight = FontWeight.SemiBold } } },
            Content = body,
        };
        AutomationProperties.SetName(expander, T("Aufräumen?", "Clean up?"));
        _cleanupHost.Content = expander;
        _cleanupHost.IsVisible = true;
    }

    /// <summary>Files left out of the albums (the library has them, they could not be read), folded: each with why.</summary>
    private Control ItemList(string icon, string title, IReadOnlyList<ImportItem> items, Func<ImportItem, string> why, List<Task>? loads)
    {
        var rows = new StackPanel { Spacing = 6 };
        foreach (var item in items.Take(200))
        {
            rows.Children.Add(new TextBlock { Text = $"{item.FileName} – {why(item)}", FontSize = MatTokens.Type.FsSm, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted"));
        }

        if (items.Count > 200)
        {
            rows.Children.Add(new TextBlock { Text = F("… und {0} weitere", "… and {0} more", items.Count - 200), FontSize = MatTokens.Type.FsSm }.Themed("MatText.Faint"));
        }

        var body = new StackPanel { Spacing = 10, Children = { Strip(items, loads), rows } };
        var expander = new Expander
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new MatIcon { Icon = icon, Size = 16 }, new TextBlock { Text = title, FontWeight = FontWeight.SemiBold } } },
            Content = body,
        };
        AutomationProperties.SetName(expander, title);
        return expander;
    }

    /// <summary>The third step: copy or move, with progress; then the result.</summary>
    private async Task RunAsync()
    {
        if (_plan is null || _running is not null)
        {
            return;
        }

        var plan = _plan with { Groups = _groups, Into = Into };
        var move = _mode.SelectedIndex == (int)ImportMode.Move;
        _running = new CancellationTokenSource();
        ShowProgress(move ? T("Verschiebe …", "Moving …") : T("Kopiere …", "Copying …"));
        try
        {
            var progress = new Progress<WorkProgress>(work => ShowWork(work, move ? T("Verschiebe", "Moving") : T("Kopiere", "Copying")));
            var result = await ImportService.RunAsync(plan, move, progress, _running.Token);
            ShowResult(result);
        }
        catch (OperationCanceledException)
        {
            _plan = plan;
            ShowPlan();
            _frame.Message.Show(T("Der Import wurde abgebrochen. Was schon kopiert war, ist in der Bibliothek.", "The import was canceled. What was already copied is in the library."), InfoSeverity.Info);
        }
        catch (BusinessException exception)
        {
            _plan = plan;
            ShowPlan();
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            _running?.Dispose();
            _running = null;
        }
    }

    private void ShowResult(ImportResult result)
    {
        _plan = null;
        _refreshGroups = null;
        _pictures?.Cancel();
        var text = (result.Imported == 1 ? T("1 Datei importiert", "1 file imported") : F("{0} Dateien importiert", "{0} files imported", Formats.Count(result.Imported)))
            + (result.Rejected > 0 ? F(" (davon {0} abgelehnt)", " ({0} of them rejected)", Formats.Count(result.Rejected)) : "")
            + (result.Discarded > 0 ? F(", {0} verworfen", ", {0} discarded", Formats.Files(result.Discarded)) : "");
        var there = result.AlreadyThere > 0 ? F(" {0} hatte die Bibliothek schon.", " The library already had {0}.", Formats.Files(result.AlreadyThere)) : "";
        if (result.Failed > 0)
        {
            _frame.Message.Show(F("{0}, {1} nicht: {2}{3}", "{0}, {1} failed: {2}{3}", text, result.Failed, string.Join(" · ", result.Errors.Take(3)), there), InfoSeverity.Warning);
        }
        else
        {
            _frame.Message.Show(F("{0} in {1} {2}.{3}", "{0} in {1} {2}.{3}", text, result.Albums.Count, result.Albums.Count == 1 ? T("Album", "album") : T("Alben", "albums"), there)
                + (result.DescribedLater > 0 ? T(" Die KI beschreibt die neuen Fotos jetzt im Hintergrund.", " The AI is now describing the new photos in the background.") : ""), InfoSeverity.Success);
        }

        var list = new StackPanel { Spacing = 6 };
        foreach (var album in result.Albums.Distinct())
        {
            var open = Ui.Button("folder-open", album, "MatButton.Link");
            open.Click += (_, _) => Ui.MainOf(this)?.ShowPhotos(PhotoScope.Album, album);
            list.Children.Add(open);
        }

        _step.Content = new StackPanel { Spacing = 10, Children = { Ui.Text(T("Die Alben:", "The albums:"), "MatText.Muted"), list } };
        var all = Ui.Button("image", T("Zu allen Fotos", "Go to all photos"), "MatButton.Primary");
        all.Click += (_, _) => Ui.MainOf(this)?.ShowPhotos(PhotoScope.All);
        var again = Ui.Button("download", T("Weitere importieren", "Import more"));
        again.Click += (_, _) => ShowSources();
        _frame.SetFooter(new ActionBar { Children = { all, again } });
    }

    private static Control PlaceRow(AlbumPlace place, bool indent) => new StackPanel
    {
        Orientation = Orientation.Horizontal,
        Spacing = 8,
        Margin = new Thickness(indent ? place.Depth * 16 : 0, 0, 0, 0),
        Children =
        {
            new MatIcon { Icon = AlbumsPage.PlaceIcon(place), Size = 15, VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = place.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
        },
    };

    private static Control SourceCard(string icon, string title, string detail, Action action)
    {
        var tile = Ui.IconTile(icon, 44, 22);
        tile.Margin = new Thickness(0, 0, 14, 0);
        var button = new Button
        {
            Width = 300,
            Margin = new Thickness(0, 0, 12, 12),
            Padding = new Thickness(16, 14),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Content = new DockPanel
            {
                Children =
                {
                    Ui.Docked(tile, Dock.Left),
                    new StackPanel
                    {
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                            new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm }.Themed("MatText.Muted"),
                        },
                    },
                },
            },
        };
        AutomationProperties.SetName(button, title);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>Memory cards and removable drives with a DCIM folder (or any removable drive).</summary>
    private static IReadOnlyList<(string Label, string Path)> RemovableDrives()
    {
        var drives = new List<(string, string)>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady || drive.DriveType != DriveType.Removable && !(OperatingSystem.IsMacOS() && drive.RootDirectory.FullName.StartsWith("/Volumes/", StringComparison.Ordinal)))
                {
                    continue;
                }

                var dcim = Path.Combine(drive.RootDirectory.FullName, "DCIM");
                var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.Name : $"{drive.VolumeLabel} ({drive.Name.TrimEnd('\\')})";
                drives.Add((label, Directory.Exists(dcim) ? dcim : drive.RootDirectory.FullName));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // a drive that went away meanwhile
        }

        return drives;
    }
}

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;

namespace MatPhoto.Pages;

/// <summary>The fields of one album of the review, in the order of the albums (the UI tests change them).</summary>
internal sealed record ImportCardFields(string Key, TextBlock Heading, CalendarDatePicker Date, TextBox Title, ComboBox Album, ComboBox Action, WrapPanel Strip, Button Menu);

/// <summary>
/// The review of an import: a card per album (keyed by its group, headed by its name) with its places, its thumbnails, Datum, Titel, Album and Aktion
/// (Importieren · Importieren und ablehnen · Verwerfen · Überspringen) and a menu (Zusammenführen mit, Überspringen); a photo's menu (Importieren · Ablehnen ·
/// Verwerfen · Überspringen · Verschieben nach · Wie das Album); several photos chosen with Ctrl/Shift and a bar for them; a photo or the chosen ones dragged
/// onto another album; "Aussortieren" (what the import rules name), what the library has already and what cannot be read, folded.
/// </summary>
public sealed partial class ImportPage
{
    /// <summary>The format of dragged files of the review (their source paths, one per line).</summary>
    internal static readonly DataFormat<string> ImportFilesFormat = DataFormat.CreateStringApplicationFormat("MatPhotoImportFiles");

    /// <summary>"Aktion" of an album, in the order of <see cref="ImportFate"/>.</summary>
    private static string[] ActionNames => [T("Importieren", "Import"), T("Importieren und ablehnen", "Import and reject"), T("Verwerfen", "Discard"), T("Überspringen", "Skip")];

    /// <summary>"Aktion" of an album whose files not imported are gone afterwards (<see cref="ImportPlan.CanSkip"/> false).</summary>
    private static string[] ActionNamesWithoutSkip => [T("Importieren", "Import"), T("Importieren und ablehnen", "Import and reject"), T("Verwerfen", "Discard"), T("Nicht importieren", "Don’t import")];

    private readonly StackPanel _cardsPanel = new() { Spacing = 12 };
    private readonly StackPanel _reviewPanel = new() { Spacing = 12 };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ContentControl _cleanupHost = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Dictionary<string, GroupCard> _cards = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Action> _cleanupTiles = new(StringComparer.Ordinal);
    private readonly HashSet<string> _selected = new(StringComparer.Ordinal);

    /// <summary>The albums of the review (their keys) whose "+n" was clicked: built again after an edit, they show all their files.</summary>
    private readonly HashSet<string> _openCards = new(StringComparer.Ordinal);
    private readonly Border _selectionBar = new() { IsVisible = false, Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(8) };
    private readonly TextBlock _selectionCount = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
    private readonly Button _moveSelection = Ui.Button("arrow-right", T("Verschieben nach …", "Move to …"));
    private readonly Button _newFromSelection = Ui.Button("plus", T("Neues Album aus Auswahl", "New album from selection"));
    private readonly Button _skipSelection = Ui.Button("minus", T("Überspringen", "Skip"));
    private readonly Button _rejectSelection = Ui.Button("x-circle", T("Ablehnen", "Reject"));
    private readonly Button _discardSelection = Ui.Button("trash", T("Verwerfen", "Discard"));
    private readonly Button _clearSelection = new() { Content = new MatIcon { Icon = "x", Size = 16 }, Padding = new Thickness(8, 6), VerticalAlignment = VerticalAlignment.Center };
    private List<Task> _loads = [];

    /// <summary>
    /// The albums of the library while a review is shown, read once per showing (a review of hundreds of albums asks the index once, not per card, keystroke or
    /// change of "Neue Alben in"): every folder by its path, and the list the field Album offers.
    /// </summary>
    private (IReadOnlyDictionary<string, AlbumRecord> Index, IReadOnlyList<AlbumRecord> List)? _libraryAlbums;

    private string? _anchor;
    private (Point Start, string Key, bool Narrow)? _press;

    /// <summary>The fields of each album of the review, in order.</summary>
    internal IReadOnlyList<ImportCardFields> Cards => [.. _groups.Where(group => _cards.ContainsKey(group.Key)).Select(group => _cards[group.Key].Fields)];

    /// <summary>The group "Aussortieren" while the review shows one.</summary>
    internal Expander? Cleanup => _cleanupHost.Content as Expander;

    /// <summary>The chosen photos (their source paths).</summary>
    internal IReadOnlyCollection<string> Selection => _selected;

    /// <summary>The bar of the chosen photos ("{n} ausgewählt" …).</summary>
    internal Border SelectionBar => _selectionBar;

    private string Into => (_into.SelectedItem as AlbumPlace)?.Path ?? "";

    /// <summary>
    /// The fate of one file (MatPhoto's docs/INBOX-RULES.md): its own (null: as its album); <paramref name="dismissed"/> true takes it out of "Aussortieren",
    /// false puts it back, null leaves it. Every tile of the file, its album, the summary and "Aussortieren" follow.
    /// </summary>
    internal void SetFate(string sourcePath, ImportFate? fate, bool? dismissed = null) => SetFates([sourcePath], fate, dismissed);

    /// <summary>The same fate for several files (the menu of a chosen photo, the bar of the chosen ones).</summary>
    internal void SetFates(IReadOnlyCollection<string> keys, ImportFate? fate, bool? dismissed = null) =>
        ChangeItems(keys, item => item with
        {
            Fate = fate,
            FateChosen = fate is not null,
            RuleDismissed = dismissed is { } taken && item.RuleIndex is not null ? taken : item.RuleDismissed,
        }, cleanupChanged: dismissed is not null);

    /// <summary>
    /// "Wie das Album": the files follow their album again. One a rule had given a fate leaves "Aussortieren" (it is no longer what the rule does), one a rule only
    /// suggests stays there.
    /// </summary>
    internal void AsTheAlbum(IReadOnlyCollection<string> keys) =>
        ChangeItems(keys, item => item with
        {
            Fate = null,
            FateChosen = false,
            RuleDismissed = item.RuleAction is InboxRuleAction.Reject or InboxRuleAction.Discard || (item.RuleIndex is null && item.RuleDismissed),
        }, cleanupChanged: true);

    /// <summary>"Alle verwerfen / ablehnen / behalten" of "Aussortieren" – in one pass, "Aussortieren" built once.</summary>
    internal void SetCleanupFates(ImportFate? fate, bool keep)
    {
        var keys = _groups.SelectMany(group => group.Items).Where(item => item.IsCleanup).Select(item => item.SourcePath).ToList();
        ChangeItems(keys, item => keep ? item with { Fate = null, FateChosen = false, RuleDismissed = true } : item with { Fate = fate, FateChosen = fate is not null }, cleanupChanged: true);
    }

    /// <summary>"Aktion" of an album.</summary>
    internal void SetGroupFate(string key, ImportFate fate)
    {
        if (_cards.TryGetValue(key, out var card))
        {
            card.Fields.Action.SelectedIndex = (int)fate;
        }
    }

    /// <summary>"Verschieben nach" an album of the review (also a drop on its card); MatPhoto's review: MatPhoto moves them (<see cref="ServerDone"/>).</summary>
    internal void MoveTo(IReadOnlyCollection<string> keys, string groupKey)
    {
        if (_plan?.Token is not null)
        {
            EditOnServer((plan, cancellation) => ImportService.MoveOnServerAsync(plan, keys, groupKey, null, cancellation));
            return;
        }

        ApplyEdit(() => ImportService.MoveItems(_groups, keys, groupKey));
        MarkChanged();
    }

    /// <summary>"Neues Album aus Auswahl": a new album of these files right after the album of the first; its title waits to be typed.</summary>
    internal void NewAlbumFrom(IReadOnlyCollection<string> keys, string? title = null)
    {
        var first = keys.FirstOrDefault();
        void FocusNew()
        {
            if (first is not null && _groups.FirstOrDefault(group => group.Items.Any(item => item.SourcePath == first)) is { } created && _cards.TryGetValue(created.Key, out var card))
            {
                Dispatcher.UIThread.Post(() =>
                {
                    card.View.BringIntoView();
                    card.Fields.Title.Focus();
                    card.Fields.Title.SelectAll();
                }, DispatcherPriority.Loaded);
            }
        }

        if (_plan?.Token is not null)
        {
            EditOnServer((plan, cancellation) => ImportService.MoveOnServerAsync(plan, keys, null, title, cancellation), FocusNew);
            return;
        }

        ApplyEdit(() => ImportService.NewGroup(_groups, keys, title));
        MarkChanged();
        FocusNew();
    }

    /// <summary>"Zusammenführen mit": every file of one album into another; the first goes.</summary>
    internal void MergeInto(string fromKey, string intoKey)
    {
        if (_plan?.Token is not null)
        {
            EditOnServer((plan, cancellation) => ImportService.MergeOnServerAsync(plan, fromKey, intoKey, cancellation));
            return;
        }

        ApplyEdit(() => ImportService.Merge(_groups, fromKey, intoKey));
        MarkChanged();
    }

    /// <summary>A click on a photo: alone, Ctrl (Cmd) adds or takes it away, Shift chooses from the last one clicked to it – of what is shown, never a photo behind "+n".</summary>
    internal void Select(string key, KeyModifiers modifiers)
    {
        var before = _selected.ToList();
        if (modifiers.HasFlag(KeyModifiers.Shift) && _anchor is not null)
        {
            var order = _groups.SelectMany(group => _openCards.Contains(group.Key) ? group.Items : group.Items.Take(StripShown)).Select(item => item.SourcePath).ToList();
            var (from, to) = (order.IndexOf(_anchor), order.IndexOf(key));
            if (from >= 0 && to >= 0)
            {
                _selected.Clear();
                _selected.UnionWith(order.Skip(Math.Min(from, to)).Take(Math.Abs(to - from) + 1));
            }
        }
        else if (modifiers.HasFlag(CommandModifier))
        {
            if (!_selected.Remove(key))
            {
                _selected.Add(key);
            }

            _anchor = key;
        }
        else
        {
            _selected.Clear();
            _selected.Add(key);
            _anchor = key;
        }

        SelectionChanged(before);
    }

    internal void ClearSelection()
    {
        var before = _selected.ToList();
        _selected.Clear();
        _anchor = null;
        SelectionChanged(before);
    }

    internal static KeyModifiers CommandModifier => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    private void SelectionChanged(IEnumerable<string> before)
    {
        RefreshTiles([.. before, .. _selected]);
        UpdateSelectionBar();
    }

    /// <summary>The chosen photos in the order of the review.</summary>
    private List<string> OrderedSelection() => [.. _groups.SelectMany(group => group.Items).Select(item => item.SourcePath).Where(_selected.Contains)];

    private void BuildSelectionBar()
    {
        var buttons = new WrapPanel { Children = { _selectionCount, _moveSelection, _newFromSelection, _skipSelection, _rejectSelection, _discardSelection } };
        foreach (var button in buttons.Children.OfType<Button>())
        {
            button.Margin = new Thickness(0, 2, 8, 2);
        }

        ToolTip.SetTip(_clearSelection, T("Auswahl aufheben", "Clear selection"));
        AutomationProperties.SetName(_clearSelection, T("Auswahl aufheben", "Clear selection"));
        _selectionBar.Child = new DockPanel { Children = { Ui.Docked(_clearSelection, Dock.Right), buttons } };
        _selectionBar.Use(Border.BackgroundProperty, "Mat.AccentSoft");
        AutomationProperties.SetName(_selectionBar, T("Auswahl", "Selection"));
        _moveSelection.Click += (_, _) =>
        {
            var flyout = new MenuFlyout();
            foreach (var entry in MoveEntries(OrderedSelection()))
            {
                flyout.Items.Add(entry);
            }

            flyout.ShowAt(_moveSelection);
        };
        _newFromSelection.Click += (_, _) => NewAlbumFrom(OrderedSelection());
        _skipSelection.Click += (_, _) => SetFates(OrderedSelection(), ImportFate.Skip);
        _rejectSelection.Click += (_, _) => SetFates(OrderedSelection(), ImportFate.Reject);
        _discardSelection.Click += (_, _) => SetFates(OrderedSelection(), ImportFate.Discard);
        _clearSelection.Click += (_, _) => ClearSelection();
    }

    private void UpdateSelectionBar()
    {
        _selectionBar.IsVisible = _selected.Count > 0 && _plan is not null;
        _selectionCount.Text = F("{0} ausgewählt", "{0} selected", Formats.Count(_selected.Count));
        _moveSelection.IsVisible = _newFromSelection.IsVisible = _plan?.MovesFiles != false;
        _skipSelection.IsVisible = _plan?.SkipsFiles != false;
    }

    /// <summary>A new review: its albums, "Neue Alben in" at the place it names (else the first), "Dateien" as it is.</summary>
    private void StartReview(ImportPlan plan)
    {
        ClearReview();
        _plan = plan;
        _groups = [.. plan.Groups];
        var places = ImportService.IntoChoices(plan).ToList();
        _into.ItemsSource = places;
        _into.SelectedItem = places.FirstOrDefault(place => place.Path == plan.Into) ?? places.FirstOrDefault();
        _into.IsEnabled = LibraryService.CanWrite && !_serverBusy;
        ShowPlan();
        _isSorted = false;
    }

    /// <summary>Forgets the albums, tiles and choices of a review.</summary>
    private void ClearReview()
    {
        _libraryAlbums = null;
        _cards.Clear();
        _cardsPanel.Children.Clear();
        _cleanupTiles.Clear();
        _cleanupHost.Content = null;
        _selected.Clear();
        _openCards.Clear();
        _anchor = null;
        _press = null;
        HideViewer();
        UpdateSelectionBar();
    }

    /// <summary>The second step: the albums to check. Built again keeps "Dateien" and "Neue Alben in".</summary>
    private void ShowPlan()
    {
        if (_plan is null)
        {
            return;
        }

        if (_plan.FileCount == 0)
        {
            var source = _plan.SourceFolder;
            ShowSources();
            _frame.Message.Show(F("In „{0}“ sind keine Fotos oder Videos.", "There are no photos or videos in “{0}”.", source), InfoSeverity.Info);
            return;
        }

        _pictures?.Cancel();
        _pictures = new CancellationTokenSource();
        _loads = [];
        _libraryAlbums = null;
        _cards.Clear();
        _cardsPanel.Children.Clear();
        foreach (var group in _groups)
        {
            var card = BuildCard(group);
            _cards[group.Key] = card;
            _cardsPanel.Children.Add(card.View);
        }

        _reviewPanel.Children.Clear();
        _reviewPanel.Children.Add(_cardsPanel);
        ShowCleanup();
        _reviewPanel.Children.Add(Loose(_cleanupHost));
        if (_plan.Duplicates.Count > 0)
        {
            var list = ItemList("copy", F("{0} schon vorhanden", "{0} already in the library", Formats.Count(_plan.Duplicates.Count)), _plan.Duplicates,
                item => _plan?.Token is not null ? T("schon vorhanden", "already in the library")
                    : item.IsDuplicate ? F("schon vorhanden: {0}", "already in the library: {0}", item.DuplicateOf)
                    : F("doppelt: {0}", "same as {0}", Path.GetFileName(item.TwinOf)),
                _plan.InPlace ? T("Kommen nach dem Import in den Papierkorb der Bibliothek.", "Go into the library’s trash after the import.") : null);
            _reviewPanel.Children.Add(list);
        }

        if (_plan.Unreadable.Count > 0)
        {
            _reviewPanel.Children.Add(ItemList("alert", F("{0} nicht lesbar", "{0} unreadable", Formats.Count(_plan.Unreadable.Count)), _plan.Unreadable, item => item.Error, null));
        }

        ShowSummary();
        var options = new WrapPanel
        {
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 24, 8), Children = { Ui.Text(T("Neue Alben in", "New albums in"), "MatText.Muted"), Loose(_into) } },
            },
        };
        if (!_plan.InPlace && _plan.Token is null)
        {
            // within the library the files are always moved (MatPhoto's import: as MatPhoto has it)
            options.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 8), Children = { Ui.Text(T("Dateien", "Files"), "MatText.Muted"), Loose(_mode) } });
        }

        var top = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 12), Children = { Loose(_summary), options, Loose(_selectionBar) } };
        _scroll.Content = _reviewPanel;
        var body = new DockPanel();
        body.Children.Add(Ui.Docked(top, Dock.Top));
        body.Children.Add(Loose(_scroll));
        HideViewer();
        _step.Content = new Panel { Children = { body, Loose(_viewer) } };
        ShowReviewFooter();
        UpdateSelectionBar();
        PicturesLoaded = Task.WhenAll(_loads.ToList());
    }

    /// <summary>"Importieren" and "Andere Quelle" – of MatPhoto's review "Importieren", "Für später speichern", "Import abbrechen".</summary>
    private void ShowReviewFooter()
    {
        _later.IsEnabled = _abort.IsEnabled = LibraryService.CanWrite && !_serverBusy;
        _frame.SetFooter(_plan?.Token is null
            ? new ActionBar { Children = { Loose(_import), Loose(_other) } }
            : new ActionBar { Children = { Loose(_import), Loose(_later), Loose(_abort) } });
    }

    /// <summary>
    /// An edit of the albums (move, new, merge): only the cards of the albums it changed are built again, in place – the list keeps where it was scrolled to,
    /// "Dateien" and "Neue Alben in" stay. The chosen photos are let go.
    /// </summary>
    private void ApplyEdit(Func<IReadOnlyList<ImportGroup>> edit)
    {
        IReadOnlyList<ImportGroup> after;
        try
        {
            after = edit();
        }
        catch (BusinessException exception)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
            return;
        }

        var offset = _scroll.Offset;
        var before = _groups.ToDictionary(group => group.Key, StringComparer.Ordinal);
        _groups = [.. after];
        foreach (var gone in _cards.Keys.Where(key => !_groups.Any(group => group.Key == key)).ToList())
        {
            _cards.Remove(gone);
        }

        foreach (var group in _groups.Where(group => !_cards.ContainsKey(group.Key) || !ReferenceEquals(before.GetValueOrDefault(group.Key), group)))
        {
            _cards[group.Key] = BuildCard(group);
        }

        var wanted = _groups.Select(group => (Control)_cards[group.Key].View).ToList();
        var children = _cardsPanel.Children;
        for (var index = 0; index < wanted.Count; index++)
        {
            if (index < children.Count && ReferenceEquals(children[index], wanted[index]))
            {
                continue;
            }

            children.Remove(wanted[index]);
            children.Insert(index, wanted[index]);
        }

        while (children.Count > wanted.Count)
        {
            children.RemoveAt(children.Count - 1);
        }

        _selected.Clear();
        _anchor = null;
        UpdateSelectionBar();
        ShowCleanup();
        ShowSummary();
        _frame.Message.Hide();
        RefreshViewer();
        PicturesLoaded = Task.WhenAll(_loads.ToList());
        _scroll.Offset = offset;
        Dispatcher.UIThread.Post(() => _scroll.Offset = offset, DispatcherPriority.Loaded);
    }

    /// <summary>Changes files of the review: their albums' cards, their tiles, the summary follow; "Aussortieren" is built again when it changed.</summary>
    private void ChangeItems(IReadOnlyCollection<string> keys, Func<ImportItem, ImportItem> change, bool cleanupChanged)
    {
        if (_serverBusy)
        {
            return; // MatPhoto's answer to a move or a merge replaces the albums: nothing changes before it
        }

        var wanted = keys.ToHashSet(StringComparer.Ordinal);
        var touched = new List<string>();
        for (var index = 0; index < _groups.Count; index++)
        {
            var group = _groups[index];
            if (group.Items.Any(item => wanted.Contains(item.SourcePath)))
            {
                _groups[index] = group with { Items = [.. group.Items.Select(item => wanted.Contains(item.SourcePath) ? change(item) : item)] };
                touched.Add(group.Key);
            }
        }

        foreach (var key in touched)
        {
            if (_cards.TryGetValue(key, out var card))
            {
                card.Update();
            }
        }

        RefreshTiles(wanted);
        ShowSummary();
        MarkChanged();
        if (cleanupChanged)
        {
            ShowCleanup();
        }

        RefreshViewer();
    }

    /// <summary>An edit of MatPhoto's review it was not sent yet.</summary>
    private void MarkChanged()
    {
        if (_plan?.Token is not null)
        {
            _serverChanged = true;
        }
        else
        {
            _isSorted = _plan is not null;
        }
    }

    private void RefreshTiles(IEnumerable<string> keys)
    {
        foreach (var key in keys.Distinct(StringComparer.Ordinal))
        {
            foreach (var card in _cards.Values)
            {
                if (card.Tiles.TryGetValue(key, out var refresh))
                {
                    refresh();
                }
            }

            if (_cleanupTiles.TryGetValue(key, out var cleanup))
            {
                cleanup();
            }
        }
    }

    private void UpdateCards()
    {
        foreach (var card in _cards.Values)
        {
            card.Update();
        }
    }

    private void ShowSummary()
    {
        if (_plan is null)
        {
            return;
        }

        var imports = _groups.Sum(group => group.ImportCount);
        var bytes = _groups.Sum(group => group.Items.Where(group.Imports).Sum(item => item.TotalSize));
        var size = _plan.Token is null ? $" ({Formats.Bytes(bytes)})" : ""; // MatPhoto tells no sizes
        var albums = _groups.Count(group => group.ImportCount > 0);
        var rejected = _groups.Sum(group => group.Items.Count(item => group.Imports(item) && group.FateOf(item) == ImportFate.Reject));
        var discarded = _groups.Sum(group => group.Items.Count(group.Discards));
        var skipped = _groups.Sum(group => group.Items.Count(group.Skips));
        var source = _plan.InPlace ? Path.GetFileName(Path.TrimEndingDirectorySeparator(_plan.SourceFolder)) : _plan.SourceFolder;
        var first = F("{0} aus {1}", "{0} from {1}", Formats.Files(_plan.FileCount), source)
            + (_plan.DuplicateCount > 0 ? F(" · {0} schon vorhanden", " · {0} already in the library", Formats.Count(_plan.DuplicateCount)) : "");
        var second = F("Zum Import: {0}{1} in {2}", "To import: {0}{1} in {2}", Formats.Files(imports), size,
                albums == 1 ? T("1 Album", "1 album") : F("{0} Alben", "{0} albums", Formats.Count(albums)))
            + (rejected > 0 ? F(" · {0} abgelehnt", " · {0} rejected", Formats.Count(rejected)) : "")
            + (discarded > 0 ? F(" · {0} verworfen", " · {0} discarded", Formats.Count(discarded)) : "")
            + (skipped > 0 ? F(" · {0} übersprungen", " · {0} skipped", Formats.Count(skipped)) : "");
        _summary.Text = $"{first}\n{second}";
        var cleans = _plan.InPlace && _plan.Duplicates.Any(item => item.IsDuplicate);
        _import.IsEnabled = (imports > 0 || discarded > 0 || cleans) && LibraryService.CanWrite && !_serverBusy;
    }

    /// <summary>The name of an album of the review: its title, else its date, else "Neues Album".</summary>
    private static string HeadingOf(ImportGroup group) =>
        group.Title.Length > 0 ? group.Title : group.Date is { } date ? date.ToString(LongDate, Formats.Culture) : NewAlbum;

    /// <summary>An album in a menu: its name with its date, so two of one town tell apart.</summary>
    private static string MenuLabelOf(ImportGroup group) =>
        group.Title.Length > 0 && group.Date is { } date ? $"{group.Title} · {date.ToString("d", Formats.Culture)}" : HeadingOf(group);

    /// <summary>An album of another library in the field Album: "Bei Oma (andere Bibliothek)".</summary>
    private static string OtherLibraryLabel(ServerAlbum album) => F("{0} (andere Bibliothek)", "{0} (another library)", album.Name);

    /// <summary>"3. Mai 2025" ("May 3, 2025").</summary>
    private static string LongDate => T("d. MMMM yyyy", "MMMM d, yyyy");

    private ImportGroup? GroupOf(string key) => _groups.FirstOrDefault(group => group.Key == key);

    private (IReadOnlyDictionary<string, AlbumRecord> Index, IReadOnlyList<AlbumRecord> List) LibraryAlbums() =>
        _libraryAlbums ??= (AlbumService.Index(), AlbumService.List());

    /// <summary>The album of the library at this path (<see cref="AlbumService.Find"/> through the albums read once), or null.</summary>
    private AlbumRecord? FindAlbum(string path) => LibraryAlbums().Index.GetValueOrDefault(path);

    private GroupCard BuildCard(ImportGroup group)
    {
        var key = group.Key;
        var tiles = new Dictionary<string, Action>(StringComparer.Ordinal);
        var name = HeadingOf(group);
        var heading = new TextBlock { FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsMd, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var date = new CalendarDatePicker { Width = 160, SelectedDate = group.Date?.ToDateTime(TimeOnly.MinValue), Watermark = T("Ohne Datum", "No date") };
        var title = new TextBox { Text = group.Title, Watermark = T("Titel", "Title"), Width = 230 };
        var album = new ComboBox { Width = 260, MaxDropDownHeight = 360 };
        var action = new ComboBox { Width = 210, ItemsSource = _plan?.CanSkip == false ? ActionNamesWithoutSkip : ActionNames, SelectedIndex = (int)group.Fate };
        var menu = new Button { Content = new MatIcon { Icon = "more-horizontal", Size = 16 }, Padding = new Thickness(8, 6), VerticalAlignment = VerticalAlignment.Center };
        var target = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm };
        var placeText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var place = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new MatIcon { Icon = "globe", Size = 14, VerticalAlignment = VerticalAlignment.Center }, placeText },
        };
        target.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        place.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        AutomationProperties.SetName(date, F("Datum von {0}", "Date of {0}", name));
        AutomationProperties.SetName(title, F("Titel von {0}", "Title of {0}", name));
        AutomationProperties.SetName(album, F("Album von {0}", "Album of {0}", name));
        AutomationProperties.SetName(action, F("Aktion für {0}", "Action for {0}", name));
        AutomationProperties.SetName(menu, F("Weitere Aktionen für {0}", "More actions for {0}", name));
        ToolTip.SetTip(menu, T("Weitere Aktionen", "More actions"));
        ToolTip.SetTip(action, T("Abgelehnte Fotos kommen ins Album, nicht in die Erinnerungen.", "Rejected photos go into the album, not into the memories."));

        // "Album": a new album, or one of the library – the ones of the dates nearest first
        var choices = new List<object> { NewAlbumChoice };
        var plan = _plan ?? new ImportPlan();
        choices.AddRange(ImportService.AlbumChoicePaths(plan, group.Date ?? (group.Items.Count > 0 && group.Items[0].TakenDate != default ? DateOnly.FromDateTime(group.Items[0].TakenDate) : null),
            plan.Token is null ? LibraryAlbums().List : null));
        if (group.ExistingAlbumPath.Length > 0 && !choices.Contains(group.ExistingAlbumPath))
        {
            choices.Insert(1, group.ExistingAlbumPath);
        }

        // an album of another library MatPhoto's review has for the group (put there on the web): offered as it is, under that name
        if (group.OtherLibraryAlbum is { } other)
        {
            choices.Insert(1, other);
        }

        album.ItemsSource = choices;
        album.SelectedItem = group.ExistingAlbumPath.Length > 0 ? group.ExistingAlbumPath : group.OtherLibraryAlbum ?? NewAlbumChoice;
        album.ItemTemplate = new FuncDataTemplate<object>((choice, _) => new TextBlock
        {
            Text = choice switch { string path => LibraryLayout.NameOf(path), ServerAlbum foreign => OtherLibraryLabel(foreign), _ => NewAlbum },
            TextTrimming = TextTrimming.CharacterEllipsis,
            [ToolTip.TipProperty] = choice switch { string path => path, ServerAlbum foreign => foreign.Path, _ => null },
        }, supportsRecycling: false);

        var strip = Strip(group.Items, _loads, tiles, key);

        void Update()
        {
            if (GroupOf(key) is not { Items.Count: > 0 } current)
            {
                return;
            }

            heading.Text = HeadingOf(current);
            var dated = current.Items.Where(item => item.TakenDate != default).Select(item => item.TakenDate).ToList();
            var span = dated.Count == 0 ? T("Ohne Datum", "No date")
                : dated.Min().Date == dated.Max().Date ? dated.Min().ToString(LongDate, Formats.Culture)
                : $"{dated.Min().ToString("d", Formats.Culture)} – {dated.Max().ToString("d", Formats.Culture)}";
            var duplicates = current.Items.Count(item => item.IsDuplicate);
            string where;
            if (current.Fate == ImportFate.Skip)
            {
                where = plan.CanSkip ? T("wird übersprungen", "will be skipped") : T("wird nicht importiert", "won’t be imported");
            }
            else if (current.Fate == ImportFate.Discard)
            {
                where = T("wird verworfen", "will be discarded");
            }
            else if (current.ExistingAlbumPath.Length > 0)
            {
                where = $"→ {current.ExistingAlbumPath}";
            }
            else if (current.OtherLibraryAlbum is { } foreign)
            {
                where = F("→ {0} (andere Bibliothek)", "→ {0} (another library)", foreign.Path);
            }
            else if (LibraryService.Current is { } library && AlbumNames.Compose(current.Date, current.Title, library.AlbumDateFormat).Length > 0)
            {
                var path = plan.Token is null ? AlbumService.PlannedPath(null, current.Date, current.Title, Into) : ImportService.ServerAlbumPath(current, Into);
                where = FindAlbum(path) is null ? F("→ {0} (neu)", "→ {0} (new)", path) : F("→ {0} (vorhanden)", "→ {0} (exists)", path);
            }
            else
            {
                where = T("Name oder Datum fehlt", "Name or date missing");
            }

            target.Text = $"{Formats.Files(current.Items.Count)} · {span}{(duplicates > 0 ? F(" · {0} schon vorhanden", " · {0} already in the library", Formats.Count(duplicates)) : "")} · {where}";
            var open = current.Fate is not (ImportFate.Skip or ImportFate.Discard);
            date.IsEnabled = title.IsEnabled = open && current.ExistingAlbumPath.Length == 0 && current.OtherLibraryAlbum is null;
            album.IsEnabled = open;
            var places = current.Places;
            placeText.Text = places.Count == 0 ? T("Kein Ort", "No place")
                : string.Join(", ", places.Take(3)) + (places.Count > 3 ? F(" und {0} weitere", " and {0} more", places.Count - 3) : "")
                  + (current.LocatedCount < current.Items.Count ? F(" · {0} von {1} mit Ort", " · {0} of {1} with a place", current.LocatedCount, current.Items.Count) : "");
            foreach (var refresh in tiles.Values)
            {
                refresh();
            }
        }

        void Change(Func<ImportGroup, ImportGroup> change)
        {
            var index = _groups.FindIndex(candidate => candidate.Key == key);
            if (index >= 0 && !_serverBusy)
            {
                _groups[index] = change(_groups[index]);
                Update();
                ShowSummary();
                MarkChanged();
            }
        }

        // only a change of a value is an edit (a field that shows its value again is none: a group named by the person stays named only by the person)
        date.SelectedDateChanged += (_, _) =>
        {
            var chosen = date.SelectedDate is { } value ? DateOnly.FromDateTime(value) : (DateOnly?)null;
            if (GroupOf(key) is { } current && current.Date != chosen)
            {
                Change(group => group with { Date = chosen, TitleEdited = true });
            }
        };
        title.TextChanged += (_, _) =>
        {
            var text = (title.Text ?? "").Trim();
            if (GroupOf(key) is { } current && current.Title != text)
            {
                Change(group => group with { Title = text, TitleEdited = true });
            }
        };
        action.SelectionChanged += (_, _) =>
        {
            var fate = (ImportFate)Math.Max(0, action.SelectedIndex);
            if (GroupOf(key) is { } current && current.Fate != fate)
            {
                Change(group => group with { Fate = fate });
            }
        };
        album.SelectionChanged += (_, _) =>
        {
            var chosen = album.SelectedItem as string ?? "";
            var foreign = album.SelectedItem as ServerAlbum;
            if (GroupOf(key) is not { } shown || (shown.ExistingAlbumPath == chosen && shown.OtherLibraryAlbum == foreign))
            {
                return;
            }

            // the name shown is the one the album gets: chosen here, it is the person's (MatPhoto's review is sent it, also when "Neues Album" follows an album)
            Change(current => current with { ExistingAlbumPath = chosen, OtherLibraryAlbum = foreign, TitleEdited = true });
            if (chosen.Length > 0)
            {
                // the name shows the album it goes into (and stays when "Neues Album" is chosen again) – one MatPhoto offers by its folder's name
                var (albumDate, albumTitle) = FindAlbum(chosen) is { } record ? (record.Date, record.Title) : AlbumNames.Parse(LibraryLayout.NameOf(chosen));
                date.SelectedDate = albumDate?.ToDateTime(TimeOnly.MinValue);
                title.Text = albumTitle;
            }
        };
        menu.Click += (_, _) => ShowGroupMenu(key, menu);

        // the head: the name, why these files are one album, the menu; the places; the thumbnails; the fields
        var (icon, reason) = group.Reason switch
        {
            ImportReason.Folder => ("folder", group.Key.StartsWith("folder:", StringComparison.Ordinal)
                ? F("Ordner: {0}", "Folder: {0}", LibraryLayout.NameOf(group.Key["folder:".Length..])) : T("Ordner", "Folder")),
            ImportReason.Place => ("globe", T("Zeit und Ort", "Time and place")),
            ImportReason.Screenshots => ("monitor", ""),
            ImportReason.NoDate => ("calendar", ""),
            _ => ("clock", T("Zeit", "Time")),
        };
        var headline = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { heading } };
        if (reason.Length > 0)
        {
            headline.Children.Add(new StatePill(reason, icon, Tone.Muted));
        }

        var head = new DockPanel { Children = { Ui.Docked(menu, Dock.Right), headline } };
        var fields = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                head,
                place,
                strip,
                new WrapPanel { Children = { Labeled(T("Datum", "Date"), date), Labeled(T("Titel", "Title"), title), Labeled(T("Album", "Album"), album), Labeled(T("Aktion", "Action"), action) } },
                target,
            },
        };
        var view = new Border { Padding = new Thickness(16, 12), Child = fields }.Themed("MatCard");
        AcceptFiles(view, key);
        var card = new GroupCard(key, view, new ImportCardFields(key, heading, date, title, album, action, strip, menu), Update, tiles);
        Update();
        return card;
    }

    /// <summary>A card takes photos dragged onto it (from another album of the review): they move into its album.</summary>
    private void AcceptFiles(Border view, string key)
    {
        DragDrop.SetAllowDrop(view, true);
        view.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = e.DataTransfer.Contains(ImportFilesFormat) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        });
        view.AddHandler(DragDrop.DragEnterEvent, (_, e) =>
        {
            if (e.DataTransfer.Contains(ImportFilesFormat))
            {
                view.Use(Border.BorderBrushProperty, "Mat.Accent");
            }
        });
        view.AddHandler(DragDrop.DragLeaveEvent, (_, _) => view.ClearValue(Border.BorderBrushProperty));
        view.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            view.ClearValue(Border.BorderBrushProperty);
            if (e.DataTransfer.TryGetValue(ImportFilesFormat) is { } text)
            {
                e.Handled = true;
                DropFiles(key, text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
            }
        });
    }

    /// <summary>Photos dropped on an album's card: they move into it (the ones in it already stay where they are).</summary>
    internal void DropFiles(string groupKey, IReadOnlyCollection<string> keys)
    {
        if (GroupOf(groupKey) is { } group && keys.Any(key => !group.Items.Any(item => item.SourcePath == key)))
        {
            MoveTo(keys, groupKey);
        }
    }

    /// <summary>The menu of an album: "Zusammenführen mit" another album, "Überspringen" (or "Importieren" again).</summary>
    private void ShowGroupMenu(string key, Control anchor)
    {
        if (GroupOf(key) is not { } group)
        {
            return;
        }

        var flyout = new MenuFlyout();
        if (_plan?.MovesFiles != false)
        {
            var merge = new MenuItem { Header = T("Zusammenführen mit", "Merge into"), Icon = new MatIcon { Icon = "merge-cells", Size = 16 } };
            foreach (var other in _groups.Where(other => other.Key != key))
            {
                var into = other.Key;
                merge.Items.Add(Choice(MenuLabelOf(other), "folder", () => MergeInto(key, into)));
            }

            merge.IsEnabled = merge.Items.Count > 0 && LibraryService.CanWrite;
            flyout.Items.Add(merge);
        }

        var skipped = group.Fate == ImportFate.Skip;
        var skip = _plan?.CanSkip == false ? T("Nicht importieren", "Don’t import") : T("Überspringen", "Skip");
        var toggle = Choice(skipped ? T("Importieren", "Import") : skip, skipped ? "check" : "minus", () => SetGroupFate(key, skipped ? ImportFate.Import : ImportFate.Skip));
        toggle.IsEnabled = LibraryService.CanWrite;
        flyout.Items.Add(toggle);
        flyout.ShowAt(anchor);
    }

    /// <summary>"Verschieben nach": the other albums of the review by their names, then "Neues Album".</summary>
    private List<Control> MoveEntries(IReadOnlyList<string> keys)
    {
        var wanted = keys.ToHashSet(StringComparer.Ordinal);
        var from = _groups.Where(group => group.Items.Any(item => wanted.Contains(item.SourcePath))).Select(group => group.Key).ToList();
        var entries = new List<Control>();
        foreach (var group in _groups.Where(group => !(from.Count == 1 && from[0] == group.Key)))
        {
            var into = group.Key;
            entries.Add(Choice(MenuLabelOf(group), "folder", () => MoveTo(keys, into)));
        }

        if (entries.Count > 0)
        {
            entries.Add(new Separator());
        }

        entries.Add(Choice(NewAlbum, "plus", () => NewAlbumFrom(keys)));
        return entries;
    }

    /// <summary>The menu of a photo (of the chosen ones when it is one of them).</summary>
    private List<Control> TileMenu(string key)
    {
        IReadOnlyList<string> keys = _selected.Contains(key) && _selected.Count > 1 ? OrderedSelection() : [key];
        List<Control> entries =
        [
            Choice(ViewLarge, "eye", () => OpenViewer(key)),
            new Separator(),
            Choice(T("Importieren", "Import"), "check", () => SetFates(keys, ImportFate.Import, dismissed: true)),
            Choice(T("Ablehnen", "Reject"), "x-circle", () => SetFates(keys, ImportFate.Reject)),
            Choice(T("Verwerfen", "Discard"), "trash", () => SetFates(keys, ImportFate.Discard)),
        ];
        if (_plan?.SkipsFiles != false)
        {
            entries.Add(Choice(T("Überspringen", "Skip"), "minus", () => SetFates(keys, ImportFate.Skip)));
        }

        if (_plan?.MovesFiles != false)
        {
            var move = new MenuItem { Header = T("Verschieben nach", "Move to"), Icon = new MatIcon { Icon = "arrow-right", Size = 16 } };
            foreach (var entry in MoveEntries(keys))
            {
                move.Items.Add(entry);
            }

            entries.Add(new Separator());
            entries.Add(move);
        }

        entries.Add(new Separator());
        entries.Add(Choice(T("Wie das Album", "As the album"), "undo", () => AsTheAlbum(keys)));
        return entries;
    }

    /// <summary>"Groß ansehen" of a photo's menu (it stays on in a library only read).</summary>
    private static string ViewLarge => T("Groß ansehen", "View large");

    private static MenuItem Choice(string header, string icon, Action act)
    {
        var entry = new MenuItem { Header = header, Icon = new MatIcon { Icon = icon, Size = 16 } };
        entry.Click += (_, _) => act();
        return entry;
    }

    /// <summary>The thumbnails of files: the first <see cref="StripShown"/>, the rest made behind "+n" when it is clicked (an album opened before shows them all).</summary>
    private WrapPanel Strip(IReadOnlyList<ImportItem> items, List<Task>? loads, Dictionary<string, Action>? tiles, string? groupKey = null)
    {
        var strip = new WrapPanel();
        var isOpen = groupKey is not null && _openCards.Contains(groupKey);
        foreach (var item in isOpen ? items : items.Take(StripShown))
        {
            strip.Children.Add(Tile(item, loads, tiles, groupKey));
        }

        if (items.Count > StripShown && !isOpen)
        {
            var more = new Button { Content = $"+{items.Count - StripShown}", Width = 72, Height = 72, Margin = new Thickness(0, 0, 6, 6), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(more, F("Alle {0} Dateien zeigen", "Show all {0} files", items.Count));
            ToolTip.SetTip(more, F("Alle {0} Dateien zeigen", "Show all {0} files", items.Count));
            more.Click += (_, _) =>
            {
                // the other tiles are made only now: a review of thousands of files builds what it shows (a tile's place in the selection is its file's)
                strip.Children.Remove(more);
                if (groupKey is not null)
                {
                    _openCards.Add(groupKey);
                }

                var shown = new List<Task>();
                foreach (var item in items.Skip(StripShown))
                {
                    strip.Children.Add(Tile(item, shown, tiles, groupKey));
                }

                PicturesLoaded = Task.WhenAll([PicturesLoaded, .. shown]);
            };
            strip.Children.Add(more);
        }

        return strip;
    }

    /// <summary>
    /// One file of the review: its thumbnail (a video or a file Skia cannot read: an icon), what becomes of it (rejected, discarded, skipped), whether it is
    /// chosen; the name, date, camera and place on the tooltip. With <paramref name="tiles"/> it has the menu of a photo; with <paramref name="groupKey"/>
    /// (a tile of an album's card) a click chooses it, a drag takes it (or the chosen ones) to another album.
    /// </summary>
    private Control Tile(ImportItem item, List<Task>? loads, Dictionary<string, Action>? tiles, string? groupKey)
    {
        var key = item.SourcePath;
        var selectable = groupKey is not null;
        var image = new Image { Stretch = Stretch.UniformToFill };
        var mark = new MatIcon { Size = 22, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
        var skipMark = new MatIcon { Icon = "minus", Size = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsVisible = false }
            .Use(MatIcon.ForegroundProperty, "Mat.Text");
        var skipVeil = new Border { IsVisible = false, Opacity = 0.75 }.Use(Border.BackgroundProperty, "Mat.Surface");
        var veil = new Border { IsVisible = false };
        var ring = new Border { BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(6), IsVisible = false }.Use(Border.BorderBrushProperty, "Mat.Accent");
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
                    skipVeil,
                    mark,
                    skipMark,
                    ring,
                },
            },
        };
        if (item.Live is not null)
        {
            // its video comes along: one tile, marked
            ((Panel)holder.Child).Children.Insert(2, new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(4, 1),
                Margin = new Thickness(4),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = "LIVE", FontSize = 9, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White },
            });
        }

        holder.Use(Border.BackgroundProperty, "Mat.Surface2");
        var tip = string.Join(" · ", new[] { item.FileName, item.Live is null ? null : "Live Photo", item.TakenDate.ToString("g", Formats.Culture), item.SourceFolder, item.CameraModel, item.Place ?? item.Country, item.RuleReason }
            .Where(part => !string.IsNullOrEmpty(part)));
        ToolTip.SetTip(holder, tip);
        AutomationProperties.SetName(holder, item.FileName);
        if (tiles is not null)
        {
            void Refresh()
            {
                var group = (groupKey is null ? null : GroupOf(groupKey)) is { } own && own.Items.Any(file => file.SourcePath == key)
                    ? own
                    : _groups.FirstOrDefault(candidate => candidate.Items.Any(file => file.SourcePath == key));
                var current = group?.Items.First(file => file.SourcePath == key) ?? item;
                var shown = group?.FateOf(current) ?? current.Fate ?? ImportFate.Import;
                skipVeil.IsVisible = skipMark.IsVisible = shown == ImportFate.Skip;
                mark.Icon = shown switch { ImportFate.Reject => "x", ImportFate.Discard => "trash", _ => null };
                mark.IsVisible = mark.Icon is not null;
                veil.IsVisible = mark.IsVisible;
                veil.Background = new SolidColorBrush(shown == ImportFate.Discard ? Color.FromArgb(130, 170, 25, 40) : Color.FromArgb(110, 0, 0, 0));
                ring.IsVisible = selectable && _selected.Contains(key);
                AutomationProperties.SetHelpText(holder, shown switch
                {
                    ImportFate.Reject => T("wird abgelehnt", "will be rejected"),
                    ImportFate.Discard => T("wird verworfen", "will be discarded"),
                    ImportFate.Skip => T("wird übersprungen", "will be skipped"),
                    _ => "",
                });
            }

            var menu = new ContextMenu();
            menu.Opening += (_, _) =>
            {
                menu.Items.Clear();
                foreach (var entry in TileMenu(key))
                {
                    entry.IsEnabled = entry.IsEnabled && (LibraryService.CanWrite || entry is MenuItem { Header: string header } && header == ViewLarge);
                    menu.Items.Add(entry);
                }
            };
            holder.ContextMenu = menu;
            tiles[key] = Refresh;
            Refresh();
        }

        if (selectable)
        {
            holder.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(holder).Properties.IsLeftButtonPressed)
                {
                    return;
                }

                // a click on a chosen photo keeps the choice for a drag; let go without one, it chooses only this photo
                var narrow = _selected.Contains(key) && (e.KeyModifiers & (KeyModifiers.Shift | CommandModifier)) == 0;
                if (!narrow)
                {
                    Select(key, e.KeyModifiers);
                }

                _press = (e.GetPosition(this), key, narrow);
                e.Handled = true;
            };
            holder.PointerReleased += (_, _) =>
            {
                if (_press is { Narrow: true } press && press.Key == key)
                {
                    Select(key, KeyModifiers.None);
                }

                _press = null;
            };
            holder.DoubleTapped += (_, e) =>
            {
                e.Handled = true;
                OpenViewer(key);
            };
            holder.PointerMoved += async (_, e) =>
            {
                if (_press is not { } press || press.Key != key || !LibraryService.CanWrite || _plan?.MovesFiles == false)
                {
                    return;
                }

                var position = e.GetPosition(this);
                if (Math.Abs(position.X - press.Start.X) < 8 && Math.Abs(position.Y - press.Start.Y) < 8)
                {
                    return;
                }

                _press = null;
                var keys = _selected.Contains(key) ? OrderedSelection() : [key];
                var data = new DataTransfer();
                data.Add(DataTransferItem.Create(ImportFilesFormat, string.Join('\n', keys)));
                await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move);
            };
        }

        var token = _pictures?.Token ?? CancellationToken.None;
        var plan = _plan ?? new ImportPlan();
        async Task LoadAsync()
        {
            try
            {
                var jpeg = await ImportService.ThumbnailAsync(plan, item, token);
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

        loads?.Add(LoadAsync());
        return holder;
    }

    /// <summary>
    /// "Aussortieren" (MatPhoto's docs/INBOX-RULES.md), folded below the albums: the files an import rule names, by reason, with what the rule does; "Alle
    /// ablehnen", "Alle behalten", "Alle verwerfen". Built again when a file is taken out or put back.
    /// </summary>
    private void ShowCleanup()
    {
        _cleanupTiles.Clear();
        var files = _groups.SelectMany(group => group.Items).Where(item => item.IsCleanup).ToList();
        if (files.Count == 0)
        {
            _cleanupHost.Content = null;
            _cleanupHost.IsVisible = false;
            return;
        }

        var wasOpen = Cleanup?.IsExpanded == true;
        var body = new StackPanel { Spacing = 10 };
        foreach (var reason in files.GroupBy(item => (item.RuleReason, item.RuleAction)))
        {
            var (then, icon) = reason.Key.RuleAction switch
            {
                InboxRuleAction.Reject => (T("Ablehnen", "Reject"), "x-circle"),
                InboxRuleAction.Discard => (T("Verwerfen", "Discard"), "trash"),
                _ => (T("Vorschlag", "Suggestion"), "filter"),
            };
            body.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = reason.Key.RuleReason, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                    new StatePill(then, icon, Tone.Muted),
                    new TextBlock { Text = Formats.Files(reason.Count()), FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted"),
                },
            });
            body.Children.Add(Strip([.. reason], _loads, _cleanupTiles));
        }

        var discardAll = Ui.Button("trash", T("Alle verwerfen", "Discard all"), "MatButton.Danger");
        var rejectAll = Ui.Button("x-circle", T("Alle ablehnen", "Reject all"));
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
            var rules = Ui.Button("sliders", T("Importregeln …", "Import rules …"), "MatButton.Link");
            rules.Click += (_, _) => Ui.MainOf(this)?.ShowLibraryForm(library.Id);
            actions.Children.Add(rules);
        }

        body.Children.Add(actions);
        var expander = new Expander
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsExpanded = wasOpen,
            Header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new MatIcon { Icon = "filter", Size = 16 }, new TextBlock { Text = F("Aussortieren · {0}", "Clean up · {0}", Formats.Files(files.Count)), FontWeight = FontWeight.SemiBold } } },
            Content = body,
        };
        AutomationProperties.SetName(expander, T("Aussortieren", "Clean up"));
        _cleanupHost.Content = expander;
        _cleanupHost.IsVisible = true;
    }

    /// <summary>Files left out of the albums (the library has them, they cannot be read), folded: each with why.</summary>
    private Control ItemList(string icon, string title, IReadOnlyList<ImportItem> items, Func<ImportItem, string> why, string? hint)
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

        var body = new StackPanel { Spacing = 10 };
        if (hint is not null)
        {
            body.Children.Add(new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm }.Themed("MatText.Muted"));
        }

        body.Children.Add(Strip(items, _loads, null));
        body.Children.Add(rows);
        var expander = new Expander
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new MatIcon { Icon = icon, Size = 16 }, new TextBlock { Text = title, FontWeight = FontWeight.SemiBold } } },
            Content = body,
        };
        AutomationProperties.SetName(expander, title);
        return expander;
    }

    /// <summary>The card of an album of the review: its view, its fields, how it shows the album now, and its tiles' refreshers (by source path).</summary>
    private sealed class GroupCard(string key, Border view, ImportCardFields fields, Action update, Dictionary<string, Action> tiles)
    {
        public string Key { get; } = key;

        public Border View { get; } = view;

        public ImportCardFields Fields { get; } = fields;

        public Action Update { get; } = update;

        public Dictionary<string, Action> Tiles { get; } = tiles;
    }
}

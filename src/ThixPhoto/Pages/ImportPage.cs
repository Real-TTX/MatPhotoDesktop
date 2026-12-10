using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixPhoto.Controls;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Models;
using ThixPhoto.Dialogs;

namespace ThixPhoto.Pages;

/// <summary>
/// The import from a memory card, a phone or a folder in three steps, like MatPhoto's: choose the source (the imports of this computer below); check the albums
/// ThixPhoto suggests – photos close in time and place together, named after the town, a folder a person named as one album, screenshots per month –, each with
/// its thumbnails and places, its date and title, "Wohin" (a new album, or one the library has) and a switch; where the new albums go ("Neue Alben in"); what is
/// left out because the library has it already; then copy or move them.
/// </summary>
public sealed class ImportPage : UserControl
{
    /// <summary>How many thumbnails of an album the review shows before "+n".</summary>
    internal const int StripShown = 14;

    private const string NewAlbum = "Ein neues Album";

    private readonly PageFrame _frame = new("Importieren", "Fotos und Videos von einer Speicherkarte, einem Telefon oder einem Ordner in die Bibliothek holen.");
    private readonly ContentControl _step = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly ProgressBar _progress = new() { Maximum = 1, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _progressText = new();
    private readonly ComboBox _mode = new() { MinWidth = 160, ItemsSource = new[] { "Kopieren", "Verschieben" } };
    private readonly ComboBox _into = new() { MinWidth = 300, MaxDropDownHeight = 360 };
    private readonly StackPanel _groupsPanel = new() { Spacing = 12 };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _import = Ui.Button("download", "Importieren", "MatButton.Primary");
    private readonly Button _other = Ui.Button("back", "Andere Quelle");
    private readonly Button _cancel = Ui.Button("x", "Abbrechen");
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
        AutomationProperties.SetName(_mode, "Beim Import");
        AutomationProperties.SetName(_into, "Neue Alben in");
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

        var pickedCard = SourceCard("folder-open", "Ordner wählen …", "Ein Ordner auf diesem Computer, im Netz oder auf einem Telefon", async () =>
        {
            if (await FolderPicker.PickAsync(this, "Woher sollen die Fotos kommen?") is { } folder)
            {
                await AnalyzeFolderAsync(folder);
            }
        });
        cards.Children.Add(pickedCard);
        var note = LibraryService.Current is null
            ? "Lege zuerst eine Bibliothek an."
            : LibraryService.CanWrite ? $"Die Fotos kommen in „{LibraryService.Current.Name}“." : $"In „{LibraryService.Current.Name}“ darfst du nichts hinzufügen.";
        var how = Ui.Text("ThixPhoto liest jede Datei – wann und wo sie aufgenommen wurde, ob sie ein Bildschirmfoto ist und ob du sie schon hast (am Inhalt, "
            + "auch unter anderem Namen) – und schlägt Alben vor: Fotos, die zeitlich und örtlich nah sind, zusammen, benannt nach dem Ort.", "MatText.Muted");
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
            var counts = $"{Formats.Files(run.Imported)} {(run.Moved ? "verschoben" : "kopiert")}"
                + (run.Skipped > 0 ? $" · {Formats.Count(run.Skipped)} übersprungen" : "")
                + (run.Failed > 0 ? $" · {Formats.Count(run.Failed)} nicht lesbar oder fehlgeschlagen" : "")
                + (run.Cancelled ? " · abgebrochen" : "");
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
                    new TextBlock { Text = $"{run.Date.ToString("dd.MM.yyyy HH:mm", Formats.German)} · {run.Source}", FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = counts, FontSize = MatTokens.Type.FsSm }.Themed("MatText.Muted"),
                    albums,
                },
            });
        }

        return Ui.Card(new StackPanel
        {
            Spacing = 12,
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new MatIcon { Icon = "clock", Size = 16 }, Ui.Text("Zuletzt importiert", weight: FontWeight.SemiBold) } }, list },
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
        ShowProgress("Lese die Dateien …");
        try
        {
            var progress = new Progress<WorkProgress>(work => ShowWork(work, "Lese"));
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
        _progressText.Text = work.Current.StartsWith("Vergleiche", StringComparison.Ordinal) ? $"{work.Current} …"
            : work.Current.Length > 0 ? $"{verb} {Formats.Count(work.Done + 1)} von {Formats.Count(work.Total)}: {work.Current}"
            : $"{Formats.Count(work.Total)} Dateien";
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
            _frame.Message.Show($"In „{_plan.SourceFolder}“ sind keine Fotos oder Videos.", InfoSeverity.Info);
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
            var text = known == _plan.Duplicates.Count
                ? $"{Formats.Files(_plan.Duplicates.Count)} {(_plan.Duplicates.Count == 1 ? "bleibt" : "bleiben")} draußen: Die Bibliothek hat sie schon"
                : $"{Formats.Files(_plan.Duplicates.Count)} {(_plan.Duplicates.Count == 1 ? "bleibt" : "bleiben")} draußen: schon in der Bibliothek oder doppelt in dieser Quelle";
            _groupsPanel.Children.Add(ItemList("copy", text, _plan.Duplicates, item => item.IsDuplicate ? $"hat die Bibliothek als {item.DuplicateOf}" : $"wie {Path.GetFileName(item.TwinOf)} in dieser Quelle", loads));
        }

        if (_plan.Unreadable.Count > 0)
        {
            _groupsPanel.Children.Add(ItemList("alert", $"{Formats.Files(_plan.Unreadable.Count)} konnten nicht gelesen werden", _plan.Unreadable, item => item.Error, null));
        }

        ShowSummary();
        var options = new WrapPanel
        {
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 24, 8), Children = { Ui.Text("Neue Alben in", "MatText.Muted"), Loose(_into) } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 8), Children = { Ui.Text("Beim Import", "MatText.Muted"), Loose(_mode) } },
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
        var fates = (rejected > 0 ? $" Davon {Formats.Count(rejected)} abgelehnt." : "") + (discarded > 0 ? $" {Formats.Files(discarded)} verworfen." : "");
        var duplicates = _plan.DuplicateCount > 0 ? $" {Formats.Count(_plan.DuplicateCount)} davon hast du schon." : "";
        _summary.Text = $"{Formats.Files(_plan.FileCount)} in {_plan.SourceFolder}.{duplicates} {_groups.Count} {(_groups.Count == 1 ? "Album" : "Alben")} vorgeschlagen – "
            + $"prüfe die Namen, schalte aus, was du nicht willst, oder lege eine Gruppe in ein vorhandenes Album. Ausgewählt: {Formats.Count(selected)} ({Formats.Bytes(bytes)}) in {albums} {(albums == 1 ? "Album" : "Alben")}.{fates}";
        _import.IsEnabled = (selected > 0 || discarded > 0) && LibraryService.CanWrite;
    }

    private string Into => (_into.SelectedItem as AlbumPlace)?.Path ?? "";

    private Action? _refreshGroups;

    private void RefreshGroups() => _refreshGroups?.Invoke();

    private Control GroupCard(int index, List<Task> loads)
    {
        var group = _groups[index];
        var check = new CheckBox { IsChecked = group.SelectedCount > 0, VerticalAlignment = VerticalAlignment.Center };
        var date = new CalendarDatePicker { Width = 170, SelectedDate = group.Date?.ToDateTime(TimeOnly.MinValue), Watermark = "Ohne Datum" };
        var title = new TextBox { Text = group.Title, Watermark = "Name des Albums, z. B. Urlaub in Lissabon", MinWidth = 260 };
        var album = new ComboBox { MinWidth = 300, MaxDropDownHeight = 360 };
        var fate = new ComboBox { MinWidth = 300, ItemsSource = new[] { "Importieren", "Importieren, aber ablehnen", "Verwerfen (nicht importieren)" }, SelectedIndex = (int)group.Fate };
        AutomationProperties.SetName(fate, $"Was passiert mit Album {index + 1}");
        ToolTip.SetTip(fate, "Abgelehnte Fotos kommen ins Album, aber nicht in die Erinnerungen. Verworfene Dateien werden nicht importiert (beim Verschieben: in den Papierkorb). Rechtsklick auf ein Foto: ein eigenes Schicksal.");
        var target = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm };
        AutomationProperties.SetName(check, $"Album {index + 1} importieren");
        AutomationProperties.SetName(date, $"Datum von Album {index + 1}");
        AutomationProperties.SetName(title, $"Name von Album {index + 1}");
        AutomationProperties.SetName(album, $"Wohin Album {index + 1}");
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
            var span = first.Date == last.Date ? first.ToString("d. MMMM yyyy", Formats.German) : $"{first:dd.MM.yyyy} – {last:dd.MM.yyyy}";
            var duplicates = current.Items.Count(item => item.IsDuplicate);
            string where;
            if (current.ExistingAlbumPath.Length > 0)
            {
                where = $"in das Album {current.ExistingAlbumPath}";
            }
            else if (LibraryService.Current is { } library && AlbumNames.Compose(current.Date, current.Title, library.AlbumDateFormat).Length > 0)
            {
                var path = AlbumService.PlannedPath(null, current.Date, current.Title, Into);
                where = AlbumService.Find(path) is null ? $"in das neue Album {path}" : $"in das Album {path}, das es schon gibt";
            }
            else
            {
                where = "– gib einen Namen oder ein Datum an";
            }

            target.Text = $"{Formats.Files(current.Items.Count)} · {span}{(duplicates > 0 ? $" · {duplicates} hast du schon" : "")} · {where}";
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
            ImportReason.Folder => ("folder", $"Aus einem Ordner: {group.Key["folder:".Length..]}"),
            ImportReason.Place => ("globe", "Gleiche Zeit und gleicher Ort"),
            ImportReason.Screenshots => ("monitor", "Bildschirmfotos eines Monats"),
            ImportReason.NoDate => ("calendar", "Ohne Datum"),
            _ => ("clock", "Zeitlich nah"),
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
        var placeText = placeNames.Count == 0 ? "Kein Ort in den Fotos (sie haben keine GPS-Position)"
            : string.Join(", ", placeNames.Take(3)) + (placeNames.Count > 3 ? $" und {placeNames.Count - 3} weitere" : "")
              + (group.LocatedCount < group.Items.Count ? $" · {group.LocatedCount} von {group.Items.Count} mit Ort" : "");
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
                        Labeled("Datum", date),
                        Labeled("Name", title),
                        Labeled("Wohin", album),
                        Labeled("Was passiert", fate),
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
            AutomationProperties.SetName(more, $"Alle {items.Count} Dateien zeigen");
            ToolTip.SetTip(more, $"Alle {items.Count} Dateien zeigen");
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
        var tip = string.Join(" · ", new[] { item.FileName, item.TakenDate.ToString("g", Formats.German), item.SourceFolder, item.CameraModel, item.Place ?? item.Country, item.RuleReason }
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
                AutomationProperties.SetHelpText(holder, shown switch { ImportFate.Reject => "wird abgelehnt", ImportFate.Discard => "wird verworfen", _ => "" });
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
                    Choice("Importieren", "check", () => SetFate(item.SourcePath, (Current(item.SourcePath) ?? item).RuleIndex is null ? ImportFate.Import : null, true)),
                    Choice("Ablehnen (importiert, nicht in den Erinnerungen)", "x", () => SetFate(item.SourcePath, ImportFate.Reject)),
                    Choice("Verwerfen (nicht importieren)", "trash", () => SetFate(item.SourcePath, ImportFate.Discard)),
                    Choice("Wie das Album", "undo", () => SetFate(item.SourcePath, null, false)),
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
            Text = "Die Regeln des Eingangs schlagen diese Dateien vor. Verwirf oder lehne sie alle ab, oder behalte einzelne (Rechtsklick auf ein Foto).",
            TextWrapping = TextWrapping.Wrap,
            FontSize = MatTokens.Type.FsSm,
        }.Themed("MatText.Muted"));
        foreach (var reason in files.GroupBy(item => (item.RuleReason, item.RuleAction)))
        {
            var then = reason.Key.RuleAction switch { InboxRuleAction.Reject => "von der Regel abgelehnt", InboxRuleAction.Discard => "von der Regel verworfen", _ => "vorgeschlagen" };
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

        var discardAll = Ui.Button("trash", "Alle verwerfen", "MatButton.Danger");
        var rejectAll = Ui.Button("x", "Alle ablehnen");
        var keepAll = Ui.Button("check", "Alle behalten");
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
            var rules = Ui.Button("sliders", "Regeln des Eingangs …", "MatButton.Link");
            rules.Click += (_, _) => Ui.MainOf(this)?.ShowLibraryForm(library.Id);
            actions.Children.Add(rules);
        }

        body.Children.Add(actions);
        var title = $"Aufräumen? · {Formats.Files(files.Count)}";
        var expander = new Expander
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsExpanded = wasOpen,
            Header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new MatIcon { Icon = "sparkles", Size = 16 }, new TextBlock { Text = title, FontWeight = FontWeight.SemiBold } } },
            Content = body,
        };
        AutomationProperties.SetName(expander, "Aufräumen?");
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
            rows.Children.Add(new TextBlock { Text = $"… und {items.Count - 200} weitere", FontSize = MatTokens.Type.FsSm }.Themed("MatText.Faint"));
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
        ShowProgress(move ? "Verschiebe …" : "Kopiere …");
        try
        {
            var progress = new Progress<WorkProgress>(work => ShowWork(work, move ? "Verschiebe" : "Kopiere"));
            var result = await ImportService.RunAsync(plan, move, progress, _running.Token);
            ShowResult(result);
        }
        catch (OperationCanceledException)
        {
            _plan = plan;
            ShowPlan();
            _frame.Message.Show("Der Import wurde abgebrochen. Was schon kopiert war, ist in der Bibliothek.", InfoSeverity.Info);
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
        var text = (result.Imported == 1 ? "1 Datei importiert" : $"{Formats.Count(result.Imported)} Dateien importiert")
            + (result.Rejected > 0 ? $" (davon {Formats.Count(result.Rejected)} abgelehnt)" : "")
            + (result.Discarded > 0 ? $", {Formats.Files(result.Discarded)} verworfen" : "");
        var there = result.AlreadyThere > 0 ? $" {Formats.Files(result.AlreadyThere)} hatte die Bibliothek schon." : "";
        if (result.Failed > 0)
        {
            _frame.Message.Show($"{text}, {result.Failed} nicht: {string.Join(" · ", result.Errors.Take(3))}{there}", InfoSeverity.Warning);
        }
        else
        {
            _frame.Message.Show($"{text} in {result.Albums.Count} {(result.Albums.Count == 1 ? "Album" : "Alben")}.{there}"
                + (result.DescribedLater > 0 ? " Die KI beschreibt die neuen Fotos jetzt im Hintergrund." : ""), InfoSeverity.Success);
        }

        var list = new StackPanel { Spacing = 6 };
        foreach (var album in result.Albums.Distinct())
        {
            var open = Ui.Button("folder-open", album, "MatButton.Link");
            open.Click += (_, _) => Ui.MainOf(this)?.ShowPhotos(PhotoScope.Album, album);
            list.Children.Add(open);
        }

        _step.Content = new StackPanel { Spacing = 10, Children = { Ui.Text("Die Alben:", "MatText.Muted"), list } };
        var all = Ui.Button("image", "Zu allen Fotos", "MatButton.Primary");
        all.Click += (_, _) => Ui.MainOf(this)?.ShowPhotos(PhotoScope.All);
        var again = Ui.Button("download", "Weitere importieren");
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

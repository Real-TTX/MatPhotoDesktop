using System.Globalization;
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
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Dialogs;

namespace MatPhoto.Pages;

/// <summary>
/// The import in three steps, like MatPhoto's: choose what to import – "Wartet auf dich" (the folders of the library's import folder, an iPhone's backup on the
/// NAS: sorted within the library; of a MatPhoto library MatPhoto's import, its open reviews "Weiter prüfen"), a memory card, a folder – with the imports of this
/// computer (and MatPhoto's) below; check the albums suggested (photos close in time and place together, named after the town, a folder a person named as one
/// album, screenshots per month) – skip, reject or discard albums and photos, move photos between albums (menu, drag, several at once), merge albums, make a new
/// one from a selection, look at a photo large (<see cref="ImportPage"/>'s review part); then copy or move them. MatPhoto's review is shown the same way: its
/// edits go to MatPhoto (<see cref="ImportService.MoveOnServerAsync"/> …), MatPhoto is asked every two seconds while it works.
/// </summary>
public sealed partial class ImportPage : UserControl
{
    /// <summary>How many thumbnails of an album the review shows before "+n".</summary>
    internal const int StripShown = 14;

    private const string NewAlbum = "Neues Album";

    private readonly PageFrame _frame = new("Importieren", "Von Speicherkarte oder Ordner importieren.");
    private readonly ContentControl _step = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly ProgressBar _progress = new() { Maximum = 1, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _progressText = new();
    private readonly ComboBox _mode = new() { MinWidth = 160, ItemsSource = new[] { T("Kopieren", "Copy"), T("Verschieben", "Move") } };
    private readonly ComboBox _into = new() { MinWidth = 300, MaxDropDownHeight = 360 };
    private readonly Button _import = Ui.Button("download", "Importieren", "MatButton.Primary");
    private readonly Button _other = Ui.Button("back", "Andere Quelle");
    private readonly Button _cancel = Ui.Button("x", "Abbrechen");
    private readonly Button _later = Ui.Button("clock", "Für später speichern");
    private readonly Button _abort = Ui.Button("x", "Import abbrechen");
    private readonly ContentControl _waitingHost = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, IsVisible = false };
    private readonly ContentControl _historyHost = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly HashSet<string> _updateSaid = new(StringComparer.Ordinal);
    private List<ImportGroup> _groups = [];
    private ImportPlan? _plan;
    private CancellationTokenSource? _running;
    private CancellationTokenSource? _pictures;
    private CancellationTokenSource? _waiting;

    /// <summary>The work running now is MatPhoto's (asked while it works): it stops being asked when the page goes, MatPhoto goes on.</summary>
    private bool _serverWork;

    /// <summary>"Abbrechen" of the progress was pressed (not the page left).</summary>
    private bool _cancelAsked;

    /// <summary>MatPhoto's review has edits it was not sent yet: they are saved before a move or merge and when the page goes.</summary>
    private bool _serverChanged;

    /// <summary>The save of MatPhoto's review when the page went (a reopening waits for it).</summary>
    private Task _serverSave = Task.CompletedTask;

    public ImportPage()
    {
        _progress.Themed("MatProgress");
        _progressText.Themed("MatText.Muted");
        AutomationProperties.SetName(_mode, "Dateien");
        AutomationProperties.SetName(_into, "Neue Alben in");
        _into.ItemTemplate = new FuncDataTemplate<AlbumPlace>((place, _) => place is null ? new Panel() : PlaceRow(place, indent: true), supportsRecycling: false);
        _into.SelectionBoxItemTemplate = new FuncDataTemplate<AlbumPlace>((place, _) => place is null ? new Panel() : PlaceRow(place, indent: false), supportsRecycling: false);
        _into.SelectionChanged += (_, _) =>
        {
            UpdateCards();
            MarkServerChanged();
        };
        _import.Click += async (_, _) => await RunAsync();
        _other.Click += (_, _) => ShowSources();
        _cancel.Click += (_, _) =>
        {
            _cancelAsked = true;
            _running?.Cancel();
        };
        _later.Click += async (_, _) => await SaveForLaterAsync();
        _abort.Click += async (_, _) => await AbortServerAsync();
        _frame.Body = _step;
        Content = _frame;
        BuildSelectionBar();
        AttachedToVisualTree += (_, _) =>
        {
            LibraryService.CurrentChanged += OnLibraryChanged;
            if (_running is not null)
            {
                return;
            }

            // a review of another library (opened while this page was not shown) is dropped; MatPhoto's is asked again (it may have changed meanwhile); one
            // whose thumbnails stopped loading is shown again
            if (_plan is null || _plan.LibraryId != LibraryService.Current?.Id)
            {
                ShowSources();
            }
            else if (_plan.Token is { } token)
            {
                _ = ReopenServerAsync(token);
            }
            else if (_pictures?.IsCancellationRequested != false)
            {
                ShowPlan();
            }
        };
        DetachedFromVisualTree += (_, _) =>
        {
            LibraryService.CurrentChanged -= OnLibraryChanged;
            _pictures?.Cancel();
            _waiting?.Cancel();
            if (_serverWork)
            {
                // MatPhoto goes on without this page asking
                _running?.Cancel();
            }
            else if (_plan is { Token: not null } plan && _serverChanged && _running is null)
            {
                _serverChanged = false;
                _serverSave = SaveQuietlyAsync(plan with { Groups = [.. _groups], Into = Into });
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _selected.Count > 0 && e.Source is not TextBox)
            {
                ClearSelection();
                e.Handled = true;
            }
        };
    }

    internal IReadOnlyList<ImportGroup> Groups => _groups;

    internal ImportPlan? Plan => _plan;

    internal Button ImportButton => _import;

    internal ComboBox IntoBox => _into;

    /// <summary>"Dateien" (Kopieren, Verschieben) – hidden for an import within the library.</summary>
    internal ComboBox ModeBox => _mode;

    /// <summary>The thumbnail loads of the review that are still running (the UI tests wait for them).</summary>
    internal Task PicturesLoaded { get; private set; } = Task.CompletedTask;

    /// <summary>The list "Wartet auf dich" of the sources step, once it is read (the UI tests wait for it).</summary>
    internal Task WaitingLoaded { get; private set; } = Task.CompletedTask;

    /// <summary>What "Wartet auf dich" shows now.</summary>
    internal IReadOnlyList<WaitingImport> Waiting { get; private set; } = [];

    /// <summary>Shows a plan made elsewhere (the snapshots: a card shown as <c>E:\DCIM</c> on every machine).</summary>
    internal void ShowPlan(ImportPlan plan)
    {
        _mode.SelectedIndex = (int)SettingsService.Get().ImportMode;
        StartReview(plan);
    }

    /// <summary>Starts with this folder (tests, a card that was just inserted).</summary>
    public Task AnalyzeAsync(string folder) => AnalyzeFolderAsync(folder);

    /// <summary>
    /// "Einsortieren" of a row of "Wartet auf dich": a folder of the library's import folder is analysed here and sorted within the library; MatPhoto's folder is
    /// sorted by MatPhoto (a new import, or "Weiter prüfen": its open review), shown here once it waits for the review.
    /// </summary>
    internal async Task SortAsync(WaitingImport row)
    {
        if (row.LocalPath is { } folder)
        {
            await AnalyzeFolderAsync(folder);
        }
        else
        {
            await OpenServerAsync(cancellation => ImportService.SortOnServerAsync(row, cancellation));
        }
    }

    /// <summary>The work of MatPhoto's import (the opening, the asking, a move, the run) that is under way (the UI tests wait for it).</summary>
    internal Task ServerDone { get; private set; } = Task.CompletedTask;

    /// <summary>The first step: what waits to be sorted, the cards and drives that hold photos, a folder of one's own, and the imports of this computer.</summary>
    public void ShowSources()
    {
        _plan = null;
        _groups = [];
        _serverChanged = false;
        _pictures?.Cancel();
        ClearReview();
        _frame.Message.Hide();
        _frame.SetFooter(new Panel());
        var cards = new WrapPanel();
        foreach (var drive in RemovableDrives())
        {
            cards.Children.Add(SourceCard("hard-drive", drive.Label, drive.Path, () => _ = AnalyzeFolderAsync(drive.Path)));
        }

        cards.Children.Add(SourceCard("folder-open", "Ordner wählen …", "Auf diesem Computer oder im Netzwerk", async () =>
        {
            if (await FolderPicker.PickAsync(this, "Ordner zum Importieren wählen") is { } folder)
            {
                await AnalyzeFolderAsync(folder);
            }
        }));
        var note = LibraryService.Current is null
            ? "Lege zuerst eine Bibliothek an."
            : LibraryService.CanWrite ? $"Ziel: {LibraryService.Current.Name}" : $"In „{LibraryService.Current.Name}“ darfst du nichts hinzufügen.";
        _historyHost.Content = HistoryCard(ImportService.History(8));
        var content = new StackPanel { Spacing = 14, Children = { Ui.Text(note, "MatText.Muted"), Loose(_waitingHost), cards, Loose(_historyHost) } };

        _step.Content = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        WaitingLoaded = LoadWaitingAsync();
    }

    /// <summary>Reads "Wartet auf dich" (a NAS may take a moment to count) and shows it above the sources when something waits.</summary>
    private async Task LoadWaitingAsync()
    {
        _waiting?.Cancel();
        var cancel = _waiting = new CancellationTokenSource();
        _waitingHost.Content = null;
        _waitingHost.IsVisible = false;
        Waiting = [];
        IReadOnlyList<WaitingImport> rows;
        IReadOnlyList<ImportRun>? runs = null;
        try
        {
            // a MatPhoto library: MatPhoto's imports join those of this computer
            var history = ImportService.SortsOnServer ? ImportService.HistoryAsync(8, cancel.Token) : null;
            rows = await ImportService.WaitingAsync(cancel.Token);
            runs = history is null ? null : await history;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cancel.IsCancellationRequested || _plan is not null || _running is not null)
        {
            return;
        }

        Waiting = rows;
        _waitingHost.Content = rows.Count == 0 ? null : WaitingCard(rows);
        _waitingHost.IsVisible = rows.Count > 0;
        if (runs is not null)
        {
            _historyHost.Content = HistoryCard(runs);
        }
    }

    /// <summary>"Wartet auf dich": a row per folder with its files and "Einsortieren" (an open review of MatPhoto: "Weiter prüfen").</summary>
    private Control WaitingCard(IReadOnlyList<WaitingImport> rows)
    {
        var list = new StackPanel { Spacing = 10 };
        foreach (var row in rows)
        {
            var sort = Ui.Button(row.Review is null ? "download" : "eye", row.Review is null ? "Einsortieren" : "Weiter prüfen");
            sort.IsEnabled = LibraryService.CanWrite;
            sort.VerticalAlignment = VerticalAlignment.Center;
            sort.Margin = new Thickness(12, 0, 0, 0);
            AutomationProperties.SetName(sort, $"{row.Name} {(row.Review is null ? "einsortieren" : "weiter prüfen")}");
            sort.Click += async (_, _) => await SortAsync(row);
            var tile = Ui.IconTile(row.Name.StartsWith("Backup", StringComparison.OrdinalIgnoreCase) ? "smartphone" : "folder", 36, 18);
            tile.Margin = new Thickness(0, 0, 12, 0);
            var counts = row.Count > 0 ? $"{Formats.Files(row.Count)} · {Formats.Bytes(row.Bytes)}" : "";
            if (row.Held > 0)
            {
                counts += (counts.Length > 0 ? " · " : "") + $"{Formats.Count(row.Held)} in Prüfung";
            }

            list.Children.Add(new DockPanel
            {
                Children =
                {
                    Ui.Docked(tile, Dock.Left),
                    Ui.Docked(sort, Dock.Right),
                    new StackPanel
                    {
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new TextBlock { Text = row.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                            new TextBlock { Text = counts, FontSize = MatTokens.Type.FsSm }.Themed("MatText.Muted"),
                        },
                    },
                },
            });
        }

        var card = Ui.Card(new StackPanel
        {
            Spacing = 12,
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new MatIcon { Icon = "download", Size = 16 }, Ui.Text("Wartet auf dich", weight: FontWeight.SemiBold) } }, list },
        }, new Thickness(18, 14));
        AutomationProperties.SetName(card, "Wartet auf dich");
        return card;
    }

    /// <summary>"Zuletzt importiert": the last imports of this computer into the open library (and MatPhoto's of a MatPhoto library), each with its albums to open.</summary>
    private Control? HistoryCard(IReadOnlyList<ImportRun> runs)
    {
        if (runs.Count == 0)
        {
            return null;
        }

        var list = new StackPanel { Spacing = 10 };
        foreach (var run in runs)
        {
            var counts = (run.Token is null ? $"{Formats.Files(run.Imported)} {(run.Moved ? "verschoben" : "kopiert")}" : $"{Formats.Count(run.Imported)} importiert")
                + (run.Skipped > 0 ? $" · {Formats.Count(run.Skipped)} nicht importiert" : "")
                + (run.Failed > 0 ? $" · {Formats.Count(run.Failed)} fehlgeschlagen" : "")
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
        _waiting?.Cancel();
        _running = new CancellationTokenSource();
        ShowProgress("Wird analysiert …");
        try
        {
            var progress = new Progress<WorkProgress>(work => ShowWork(work, null));
            var plan = await ImportService.AnalyzeAsync(folder, progress, _running.Token);
            if (plan.LibraryId != LibraryService.Current?.Id)
            {
                // another library was opened meanwhile: nothing of this one is shown there
                ShowSources();
                return;
            }

            _mode.SelectedIndex = (int)SettingsService.Get().ImportMode;
            StartReview(plan);
        }
        catch (Exception exception) when (exception is OperationCanceledException or LibraryClosedException)
        {
            ShowSources();
        }
        catch (BusinessException exception)
        {
            ShowSources();
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
        catch (Exception exception)
        {
            // never left in the progress: what went wrong is said, the sources are there again
            Log.Error($"Import: the analysis of {folder} failed", exception);
            ShowSources();
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            _running?.Dispose();
            _running = null;
        }
    }

    /// <summary>The progress step; <paramref name="cancellable"/> false: no "Abbrechen" (MatPhoto's run cannot be stopped – leaving the page is enough).</summary>
    private void ShowProgress(string text, bool cancellable = true)
    {
        _progress.Value = 0;
        _progressText.Text = text;
        _step.Content = new StackPanel { Spacing = 10, Margin = new Thickness(0, 20, 0, 0), Children = { Loose(_progress), Loose(_progressText) } };
        _frame.SetFooter(cancellable ? new ActionBar { Children = { Loose(_cancel) } } : new Panel());
    }

    /// <summary>The progress line of MatPhoto's work: "Wird analysiert: 12 von 30 Dateien".</summary>
    private void ShowServerWork(WorkProgress work, string verb)
    {
        _progress.Value = work.Fraction;
        _progressText.Text = work.Total > 0 ? $"{verb}: {Formats.Count(work.Done)} von {Formats.Files(work.Total)}" : $"{verb} …";
    }

    /// <summary>The progress line: the reading ("12 von 30 Dateien gelesen: IMG.jpg"), the search for duplicates, the image model, the run (<paramref name="verb"/>).</summary>
    private void ShowWork(WorkProgress work, string? verb)
    {
        _progress.Value = work.Fraction;
        var step = $"{Formats.Count(Math.Min(work.Done + 1, work.Total))} von {Formats.Count(work.Total)}";
        var model = ImportService.ImageModelProgress + ": ";
        _progressText.Text = work.Current switch
        {
            "" => Formats.Files(work.Total),
            var current when current.StartsWith(ImportService.DuplicatesProgress + ": ", StringComparison.Ordinal) => current,
            var current when current.StartsWith(model, StringComparison.Ordinal) => $"{ImportService.ImageModelProgress} · {step}: {current[model.Length..]}",
            var current => verb is null ? $"{step} Dateien gelesen: {current}" : $"{verb}: {step} · {current}",
        };
    }

    /// <summary>The third step: copy or move (within the library always moved), with progress; then the result.</summary>
    private async Task RunAsync()
    {
        if (_plan is null || _running is not null)
        {
            return;
        }

        if (_plan.Token is not null)
        {
            await RunOnServerAsync();
            return;
        }

        var plan = _plan with { Groups = [.. _groups], Into = Into };
        var move = plan.InPlace || _mode.SelectedIndex == (int)ImportMode.Move;
        var handled = new HashSet<string>(StringComparer.Ordinal);
        var verb = move ? "Wird verschoben" : "Wird kopiert";
        _running = new CancellationTokenSource();
        ShowProgress($"{verb} …");
        try
        {
            var progress = new Progress<WorkProgress>(work => ShowWork(work, verb));
            var result = await ImportService.RunAsync(plan, move, progress, _running.Token, handled);
            ShowResult(result, plan);
        }
        catch (OperationCanceledException)
        {
            BackToReview(plan, handled, "Import abgebrochen. Bereits importierte Dateien bleiben in der Bibliothek.", InfoSeverity.Info);
        }
        catch (LibraryClosedException)
        {
            ShowSources();
        }
        catch (BusinessException exception)
        {
            BackToReview(plan, handled, exception.Message, InfoSeverity.Error);
        }
        catch (Exception exception)
        {
            // never left in the progress (a server gone, a share away): what went wrong is said, the review is there again with what is left
            Log.Error("Import: the run failed", exception);
            BackToReview(plan, handled, exception.Message, InfoSeverity.Error);
        }
        finally
        {
            _running?.Dispose();
            _running = null;
        }
    }

    /// <summary>After a run that stopped: the review again with only what it did not do yet (nothing is imported twice); "Dateien" and "Neue Alben in" stay.</summary>
    private void BackToReview(ImportPlan plan, IReadOnlySet<string> handled, string message, InfoSeverity severity)
    {
        var rest = ImportService.Remaining(plan, handled);
        if (rest.LibraryId != LibraryService.Current?.Id || rest.Groups.Count == 0 && !(rest.InPlace && rest.Duplicates.Any(item => item.IsDuplicate)))
        {
            ShowSources();
        }
        else
        {
            StartReview(rest);
        }

        _frame.Message.Show(message, severity);
    }

    private void ShowResult(ImportResult result, ImportPlan plan)
    {
        _plan = null;
        _groups = [];
        _pictures?.Cancel();
        ClearReview();
        var parts = new List<string> { $"{Formats.Count(result.Imported)} importiert" };
        if (result.Rejected > 0)
        {
            parts.Add($"{Formats.Count(result.Rejected)} abgelehnt");
        }

        if (result.Discarded > 0)
        {
            parts.Add($"{Formats.Count(result.Discarded)} verworfen");
        }

        if (result.Waiting > 0)
        {
            parts.Add(plan.InPlace || plan.Token is not null ? $"{Formats.Count(result.Waiting)} {(result.Waiting == 1 ? "wartet" : "warten")} weiter" : $"{Formats.Count(result.Waiting)} übersprungen");
        }

        if (result.AlreadyThere + result.Cleaned > 0)
        {
            parts.Add($"{Formats.Count(result.AlreadyThere + result.Cleaned)} schon vorhanden");
        }

        var text = string.Join(" · ", parts);
        if (result.Failed > 0)
        {
            _frame.Message.Show($"{text} · {Formats.Count(result.Failed)} fehlgeschlagen: {string.Join(" · ", result.Errors.Take(3))}", InfoSeverity.Warning);
        }
        else
        {
            _frame.Message.Show(text, InfoSeverity.Success);
        }

        var list = new StackPanel { Spacing = 6 };
        foreach (var album in result.Albums.Distinct())
        {
            var open = Ui.Button("folder-open", album, "MatButton.Link");
            open.Click += (_, _) => Ui.MainOf(this)?.ShowPhotos(PhotoScope.Album, album);
            list.Children.Add(open);
        }

        _step.Content = result.Albums.Count == 0 ? new Panel() : new StackPanel { Spacing = 10, Children = { Ui.Text("Alben", "MatText.Muted"), list } };
        var all = Ui.Button("image", "Alle Fotos", "MatButton.Primary");
        all.Click += (_, _) => Ui.MainOf(this)?.ShowPhotos(PhotoScope.All);
        var again = Ui.Button("download", "Weitere importieren");
        again.Click += (_, _) => ShowSources();
        _frame.SetFooter(new ActionBar { Children = { all, again } });
    }

    /// <summary>Another library was opened: a review of the one before is dropped (a run of it stops), never imported into this one.</summary>
    private void OnLibraryChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_running is not null)
        {
            if (_plan is { } plan && plan.LibraryId != LibraryService.Current?.Id)
            {
                _running.Cancel();
            }

            return;
        }

        if (_plan is null || _plan.LibraryId != LibraryService.Current?.Id)
        {
            ShowSources();
        }
    });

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
            case Decorator decorator when ReferenceEquals(decorator.Child, control):
                decorator.Child = null;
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

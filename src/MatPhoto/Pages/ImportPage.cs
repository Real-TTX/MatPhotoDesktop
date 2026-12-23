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

    /// <summary>The choice "Neues Album" of a card's field Album (its label: <see cref="NewAlbum"/>).</summary>
    private static readonly object NewAlbumChoice = new();

    private static string NewAlbum => T("Neues Album", "New album");

    private readonly PageFrame _frame = new(T("Importieren", "Import"), T("Von Speicherkarte oder Ordner importieren.", "Import from a memory card or a folder."));
    private readonly ContentControl _step = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly ProgressBar _progress = new() { Maximum = 1, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _progressText = new();
    private readonly ComboBox _mode = new() { MinWidth = 160, ItemsSource = new[] { T("Kopieren", "Copy"), T("Verschieben", "Move") } };
    private readonly ComboBox _into = new() { MinWidth = 300, MaxDropDownHeight = 360 };
    private readonly Button _import = Ui.Button("download", T("Importieren", "Import"), "MatButton.Primary");
    private readonly Button _other = Ui.Button("back", T("Andere Quelle", "Other source"));
    private readonly Button _cancel = Ui.Button("x", T("Abbrechen", "Cancel"));
    private readonly Button _later = Ui.Button("clock", T("Für später speichern", "Save for later"));
    private readonly Button _abort = Ui.Button("x", T("Import abbrechen", "Cancel import"));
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

    /// <summary>The person sorted this computer's review (names, albums, fates): it lives only here, so it is not dropped without a question.</summary>
    private bool _isSorted;

    /// <summary>The save of MatPhoto's review when the page went (a reopening waits for it).</summary>
    private Task _serverSave = Task.CompletedTask;

    /// <summary>MatPhoto answers a move, a new album or a merge (<see cref="SetServerBusy"/>).</summary>
    private bool _serverBusy;

    /// <summary>Why the save when the page went failed (its edits are kept, <see cref="_serverChanged"/>), or null.</summary>
    private string? _serverSaveError;

    public ImportPage()
    {
        _progress.Themed("MatProgress");
        _progressText.Themed("MatText.Muted");
        AutomationProperties.SetName(_mode, T("Dateien", "Files"));
        AutomationProperties.SetName(_into, T("Neue Alben in", "New albums in"));
        _into.ItemTemplate = new FuncDataTemplate<AlbumPlace>((place, _) => place is null ? new Panel() : PlaceRow(place, indent: true), supportsRecycling: false);
        _into.SelectionBoxItemTemplate = new FuncDataTemplate<AlbumPlace>((place, _) => place is null ? new Panel() : PlaceRow(place, indent: false), supportsRecycling: false);
        _into.SelectionChanged += (_, _) =>
        {
            UpdateCards();
            MarkChanged();
        };
        _import.Click += async (_, _) => await RunAsync();
        _other.Click += async (_, _) =>
        {
            if (await MayDropReviewAsync())
            {
                ShowSources();
            }
        };
        _cancel.Click += (_, _) =>
        {
            _cancelAsked = true;
            _running?.Cancel();
        };
        _later.Click += async (_, _) => await SaveForLaterAsync();
        _abort.Click += async (_, _) => await AbortServerAsync();
        // a page of Alle Fotos (its button "Importieren", Ctrl/Cmd+I)
        _frame.SetBack(T("Alle Fotos", "All photos"), () => Ui.MainOf(this)?.GoBack());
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
                _ = ReturnToServerReviewAsync(token);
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
            else if (_plan is { Token: not null } plan && _serverChanged && _running is null && !_serverBusy)
            {
                _serverSave = SaveWhenLeftAsync(plan with { Groups = [.. _groups], Into = Into });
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

    /// <summary>A sorted review of the open library that lives only here (one of a library left meanwhile was given up then).</summary>
    internal bool HasSortedReview => _isSorted && _running is null && _plan is { Token: null } plan && plan.LibraryId == LibraryService.Current?.Id;

    /// <summary>
    /// Asks before a sorted review of this computer is dropped ("Andere Quelle", another library, the end of MatPhoto); true when it may go – or nothing would be
    /// lost: nothing sorted yet, MatPhoto keeps its own reviews.
    /// </summary>
    internal async Task<bool> MayDropReviewAsync()
    {
        if (!HasSortedReview)
        {
            return true;
        }

        return ConfirmDialog.Current is null && await ConfirmDialog.AskAsync(Ui.WindowOf(this) ?? App.Instance?.MainWindow, T("Sortierung verwerfen?", "Discard your sorting?"),
            T("Die Dateien bleiben, wo sie sind.", "The files stay where they are."), T("Verwerfen", "Discard"), isDestructive: true);
    }

    /// <summary>The work of MatPhoto's import (the opening, the asking, a move, the run) that is under way (the UI tests wait for it).</summary>
    internal Task ServerDone { get; private set; } = Task.CompletedTask;

    /// <summary>The first step: what waits to be sorted, the cards and drives that hold photos, a folder of one's own, and the imports of this computer.</summary>
    public void ShowSources()
    {
        _isSorted = false;
        _plan = null;
        _groups = [];
        _serverChanged = false;
        _serverSaveError = null;
        _pictures?.Cancel();
        ClearReview();
        _frame.Message.Hide();
        _frame.SetFooter(new Panel());
        var cards = new WrapPanel();
        foreach (var drive in RemovableDrives())
        {
            cards.Children.Add(SourceCard("hard-drive", drive.Label, drive.Path, () => _ = AnalyzeFolderAsync(drive.Path)));
        }

        cards.Children.Add(SourceCard("folder-open", T("Ordner wählen …", "Choose a folder …"), T("Auf diesem Computer oder im Netzwerk", "On this computer or in the network"), async () =>
        {
            if (await FolderPicker.PickAsync(this, T("Ordner zum Importieren wählen", "Choose a folder to import")) is { } folder)
            {
                await AnalyzeFolderAsync(folder);
            }
        }));
        var note = LibraryService.Current is null
            ? T("Lege zuerst eine Bibliothek an.", "Create a library first.")
            : LibraryService.CanWrite ? F("Ziel: {0}", "Destination: {0}", LibraryService.Current.Name)
            : F("In „{0}“ darfst du nichts hinzufügen.", "You can’t add anything to “{0}”.", LibraryService.Current.Name);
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
        IReadOnlyList<WaitingImport>? rows;
        IReadOnlyList<ImportRun>? runs = null;
        try
        {
            // a MatPhoto library: MatPhoto's imports join those of this computer
            var history = ImportService.SortsOnServer ? ImportService.HistoryAsync(8, cancel.Token) : null;
            rows = await ImportService.ReadWaitingAsync(cancel.Token);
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

        // nothing waits, or nobody can tell now: that is no empty list
        Waiting = rows ?? [];
        _waitingHost.Content = rows is null ? Ui.Text(T("Der Importordner ist gerade nicht erreichbar.", "The import folder can’t be reached right now."), "MatText.Muted") : rows.Count == 0 ? null : WaitingCard(rows);
        _waitingHost.IsVisible = _waitingHost.Content is not null;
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
            var sort = Ui.Button(row.Review is null ? "download" : "eye", row.Review is null ? T("Einsortieren", "Sort into albums") : T("Weiter prüfen", "Continue review"));
            sort.IsEnabled = LibraryService.CanWrite;
            sort.VerticalAlignment = VerticalAlignment.Center;
            sort.Margin = new Thickness(12, 0, 0, 0);
            AutomationProperties.SetName(sort, row.Review is null ? F("{0} einsortieren", "Sort {0} into albums", row.Name) : F("{0} weiter prüfen", "Continue the review of {0}", row.Name));
            sort.Click += async (_, _) => await SortAsync(row);
            var tile = Ui.IconTile(row.Name.StartsWith("Backup", StringComparison.OrdinalIgnoreCase) ? "smartphone" : "folder", 36, 18);
            tile.Margin = new Thickness(0, 0, 12, 0);
            var counts = row.Count > 0 ? $"{Formats.Files(row.Count)} · {Formats.Bytes(row.Bytes)}" : "";
            if (row.Held > 0)
            {
                counts += (counts.Length > 0 ? " · " : "") + F("{0} in Prüfung", "{0} in review", Formats.Count(row.Held));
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

        var body = new StackPanel
        {
            Spacing = 12,
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new MatIcon { Icon = "download", Size = 16 }, Ui.Text(T("Wartet auf dich", "Waiting for you"), weight: FontWeight.SemiBold) } } },
        };
        if (ImportService.ImportsLeftIndex)
        {
            // an index of before showed them as albums: where they went, said while this library is open
            body.Children.Add(new TextBlock { Text = ImportsMovedNote, TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm }.Themed("MatText.Muted"));
        }

        body.Children.Add(list);
        var card = Ui.Card(body, new Thickness(18, 14));
        AutomationProperties.SetName(card, T("Wartet auf dich", "Waiting for you"));
        return card;
    }

    /// <summary>What "Wartet auf dich" says once the index of before let the import folder go.</summary>
    internal static string ImportsMovedNote => T("Fotos in „Imports“ warten jetzt hier – auch Alben, die dort lagen.", "Photos in “Imports” now wait here – albums that were there too.");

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
            var counts = (run.Token is not null ? F("{0} importiert", "{0} imported", Formats.Count(run.Imported))
                    : run.Moved ? F("{0} verschoben", "{0} moved", Formats.Files(run.Imported)) : F("{0} kopiert", "{0} copied", Formats.Files(run.Imported)))
                + (run.Skipped > 0 ? F(" · {0} nicht importiert", " · {0} not imported", Formats.Count(run.Skipped)) : "")
                + (run.Failed > 0 ? F(" · {0} fehlgeschlagen", " · {0} failed", Formats.Count(run.Failed)) : "")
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
        _waiting?.Cancel();
        _running = new CancellationTokenSource();
        ShowProgress(T("Wird analysiert …", "Analysing …"));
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

    /// <summary>The progress line of MatPhoto's work: "Wird analysiert: 12 von 30 Dateien" ("Analysing: 12 of 30 files").</summary>
    private void ShowServerWork(WorkProgress work, string verb)
    {
        _progress.Value = work.Fraction;
        _progressText.Text = work.Total > 0 ? F("{0}: {1} von {2}", "{0}: {1} of {2}", verb, Formats.Count(work.Done), Formats.Files(work.Total)) : $"{verb} …";
    }

    /// <summary>
    /// The progress line: the reading ("12 von 30 Dateien gelesen: IMG.jpg", "1 von 1 Datei gelesen: …"), the search for duplicates, the image model, the run
    /// (<paramref name="verb"/>).
    /// </summary>
    private void ShowWork(WorkProgress work, string? verb)
    {
        _progress.Value = work.Fraction;
        var step = F("{0} von {1}", "{0} of {1}", Formats.Count(Math.Min(work.Done + 1, work.Total)), Formats.Count(work.Total));
        var model = ImportService.ImageModelProgress + ": ";
        _progressText.Text = work.Current switch
        {
            "" => Formats.Files(work.Total),
            var current when current.StartsWith(ImportService.DuplicatesProgress + ": ", StringComparison.Ordinal) => current,
            var current when current.StartsWith(model, StringComparison.Ordinal) => $"{ImportService.ImageModelProgress} · {step}: {current[model.Length..]}",
            var current when verb is not null => $"{verb}: {step} · {current}",
            var current => work.Total == 1 ? F("{0} Datei gelesen: {1}", "{0} file read: {1}", step, current) : F("{0} Dateien gelesen: {1}", "{0} files read: {1}", step, current),
        };
    }

    /// <summary>The third step: copy or move (within the library always moved), with progress; then the result.</summary>
    private async Task RunAsync()
    {
        if (_plan is null || _running is not null || _serverBusy)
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
        var verb = move ? T("Wird verschoben", "Moving") : T("Wird kopiert", "Copying");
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
            BackToReview(plan, handled, T("Import abgebrochen. Bereits importierte Dateien bleiben in der Bibliothek.", "Import canceled. Files already imported stay in the library."), InfoSeverity.Info);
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
        ImportService.CountWaiting();
        var rest = ImportService.Remaining(plan, handled);
        if (rest.LibraryId != LibraryService.Current?.Id || rest.Groups.Count == 0 && !(rest.InPlace && rest.Duplicates.Any(item => item.IsDuplicate)))
        {
            ShowSources();
        }
        else
        {
            var sorted = _isSorted;
            StartReview(rest);
            _isSorted = sorted;
        }

        _frame.Message.Show(message, severity);
    }

    private void ShowResult(ImportResult result, ImportPlan plan)
    {
        ImportService.CountWaiting();
        _isSorted = false;
        _plan = null;
        _groups = [];
        _pictures?.Cancel();
        ClearReview();
        var parts = new List<string> { F("{0} importiert", "{0} imported", Formats.Count(result.Imported)) };
        if (result.Rejected > 0)
        {
            parts.Add(F("{0} abgelehnt", "{0} rejected", Formats.Count(result.Rejected)));
        }

        if (result.Discarded > 0)
        {
            parts.Add(F("{0} verworfen", "{0} discarded", Formats.Count(result.Discarded)));
        }

        if (result.Waiting > 0)
        {
            parts.Add(plan.InPlace || plan.Token is not null ? StillWaiting(result.Waiting) : F("{0} übersprungen", "{0} skipped", Formats.Count(result.Waiting)));
        }

        if (result.AlreadyThere + result.Cleaned > 0)
        {
            parts.Add(F("{0} schon vorhanden", "{0} already in the library", Formats.Count(result.AlreadyThere + result.Cleaned)));
        }

        var text = string.Join(" · ", parts);
        if (result.Failed > 0)
        {
            _frame.Message.Show(F("{0} · {1} fehlgeschlagen: {2}", "{0} · {1} failed: {2}", text, Formats.Count(result.Failed), string.Join(" · ", result.Errors.Take(3))), InfoSeverity.Warning);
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

        _step.Content = result.Albums.Count == 0 ? new Panel() : new StackPanel { Spacing = 10, Children = { Ui.Text(T("Alben", "Albums"), "MatText.Muted"), list } };
        var all = Ui.Button("image", T("Alle Fotos", "All photos"), "MatButton.Primary");
        all.Click += (_, _) => Ui.MainOf(this)?.ShowPhotos(PhotoScope.All);
        var again = Ui.Button("download", T("Weitere importieren", "Import more"));
        again.Click += (_, _) => ShowSources();
        _frame.SetFooter(new ActionBar { Children = { all, again } });
    }

    /// <summary>"3 warten weiter", "1 wartet weiter" ("3 still waiting"): the files a run left in the import folder.</summary>
    private static string StillWaiting(int count) =>
        count == 1 ? F("{0} wartet weiter", "{0} still waiting", Formats.Count(count)) : F("{0} warten weiter", "{0} still waiting", Formats.Count(count));

    /// <summary>
    /// Another library was opened: a review of the one before is dropped (a run of it stops), never imported into this one; MatPhoto is no longer asked about
    /// an import of the library closed (its connection went with it).
    /// </summary>
    private void OnLibraryChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_running is not null)
        {
            if (_serverWork || (_plan is { } plan && plan.LibraryId != LibraryService.Current?.Id))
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

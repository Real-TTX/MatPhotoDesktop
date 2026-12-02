using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixPhoto.Controls;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Models;
using ThixPhoto.Dialogs;

namespace ThixPhoto.Pages;

/// <summary>
/// The import from a memory card, a phone or a folder in three steps: choose the source; check the albums ThixPhoto suggests (a folder a person named is one album, the
/// rest goes by the day; date and title can be changed, albums that exist are found, photos the library has already are left out); copy or move them.
/// </summary>
public sealed class ImportPage : UserControl
{
    private readonly PageFrame _frame = new("Importieren", "Fotos und Videos von einer Speicherkarte, einem Telefon oder einem Ordner in die Bibliothek holen.");
    private readonly ContentControl _step = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly ProgressBar _progress = new() { Maximum = 1, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _progressText = new();
    private readonly ComboBox _mode = new() { MinWidth = 180, ItemsSource = new[] { "Kopieren", "Verschieben" } };
    private readonly StackPanel _groupsPanel = new() { Spacing = 10 };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _import = Ui.Button("download", "Importieren", "MatButton.Primary");
    private readonly Button _other = Ui.Button("back", "Andere Quelle");
    private readonly Button _cancel = Ui.Button("x", "Abbrechen");
    private List<ImportGroup> _groups = [];
    private ImportPlan? _plan;
    private CancellationTokenSource? _running;

    public ImportPage()
    {
        _progress.Themed("MatProgress");
        _progressText.Themed("MatText.Muted");
        AutomationProperties.SetName(_mode, "Beim Import");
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
    }

    internal IReadOnlyList<ImportGroup> Groups => _groups;

    internal Button ImportButton => _import;

    /// <summary>Starts with this folder (tests, a card that was just inserted).</summary>
    public Task AnalyzeAsync(string folder) => AnalyzeFolderAsync(folder);

    /// <summary>The first step: the cards and drives that hold photos, and a folder of one's own.</summary>
    public void ShowSources()
    {
        _plan = null;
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
        _step.Content = new StackPanel { Spacing = 14, Children = { Ui.Text(note, "MatText.Muted"), cards } };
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
        _step.Content = new StackPanel { Spacing = 10, Margin = new Thickness(0, 20, 0, 0), Children = { _progress, _progressText } };
        _frame.SetFooter(new ActionBar { Children = { _cancel } });
    }

    private void ShowWork(WorkProgress work, string verb)
    {
        _progress.Value = work.Fraction;
        _progressText.Text = work.Current.Length > 0 ? $"{verb} {Formats.Count(work.Done + 1)} von {Formats.Count(work.Total)}: {work.Current}" : $"{Formats.Count(work.Total)} Dateien";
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

        _mode.SelectedIndex = (int)SettingsService.Get().ImportMode;
        _groupsPanel.Children.Clear();
        for (var index = 0; index < _groups.Count; index++)
        {
            _groupsPanel.Children.Add(GroupCard(index));
        }

        ShowSummary();
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 12), Children = { Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { Ui.Text("Beim Import", "MatText.Muted"), _mode } }, Dock.Right), _summary } };
        var scroll = new ScrollViewer { Content = _groupsPanel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var body = new DockPanel();
        body.Children.Add(Ui.Docked(top, Dock.Top));
        body.Children.Add(scroll);
        _step.Content = body;
        _import.IsEnabled = LibraryService.CanWrite;
        _frame.SetFooter(new ActionBar { Children = { _import, _other } });
    }

    private void ShowSummary()
    {
        if (_plan is null)
        {
            return;
        }

        var selected = _groups.Sum(group => group.SelectedCount);
        var bytes = _groups.Sum(group => group.Items.Where(item => item.IsSelected).Sum(item => item.Size));
        var duplicates = _plan.DuplicateCount > 0 ? $" {Formats.Count(_plan.DuplicateCount)} hat die Bibliothek schon." : "";
        _summary.Text = $"{Formats.Count(_plan.FileCount)} Dateien in {_plan.SourceFolder}.{duplicates} Ausgewählt: {Formats.Count(selected)} ({Formats.Bytes(bytes)}) in {_groups.Count(group => group.SelectedCount > 0)} Alben.";
        _import.IsEnabled = selected > 0 && LibraryService.CanWrite;
    }

    private Control GroupCard(int index)
    {
        var group = _groups[index];
        var check = new CheckBox { IsChecked = group.SelectedCount > 0, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 12, 0) };
        var date = new CalendarDatePicker { Width = 170, SelectedDate = group.Date?.ToDateTime(TimeOnly.MinValue), Watermark = "Ohne Datum" };
        var title = new TextBox { Text = group.Title, Watermark = "Name des Albums, z. B. Urlaub in Lissabon", MinWidth = 280 };
        var target = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm };
        AutomationProperties.SetName(check, $"Album {index + 1} importieren");
        AutomationProperties.SetName(date, $"Datum von Album {index + 1}");
        AutomationProperties.SetName(title, $"Name von Album {index + 1}");
        target.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");

        void Update()
        {
            var current = _groups[index];
            var first = current.Items.Min(item => item.TakenDate);
            var last = current.Items.Max(item => item.TakenDate);
            var span = first.Date == last.Date ? first.ToString("d. MMMM yyyy", Formats.German) : $"{first:dd.MM.yyyy} – {last:dd.MM.yyyy}";
            var duplicates = current.Items.Count(item => item.IsDuplicate);
            var where = current.ExistingAlbumPath.Length > 0
                ? $"in das bestehende Album {current.ExistingAlbumPath}"
                : AlbumService.PathFor(current.Date, current.Title) is { Length: > 0 } path ? $"in das neue Album {path}" : "– gib einen Namen oder ein Datum an";
            target.Text = $"{Formats.Count(current.Items.Count)} Dateien · {span}{(duplicates > 0 ? $" · {duplicates} schon vorhanden" : "")} · {where}";
            date.IsEnabled = title.IsEnabled = check.IsChecked == true;
            ShowSummary();
        }

        void Change(Func<ImportGroup, ImportGroup> change)
        {
            var changed = change(_groups[index]);
            var existing = AlbumService.List().FirstOrDefault(album => album.Date == changed.Date && album.Title.Equals(changed.Title, StringComparison.CurrentCultureIgnoreCase));
            _groups[index] = changed with { ExistingAlbumPath = existing?.Path ?? "" };
            Update();
        }

        check.IsCheckedChanged += (_, _) =>
        {
            var skip = SettingsService.Get().ImportSkipsDuplicates;
            Change(current => current with { Items = [.. current.Items.Select(item => item with { IsSelected = check.IsChecked == true && !(item.IsDuplicate && skip) })] });
        };
        date.SelectedDateChanged += (_, _) => Change(current => current with { Date = date.SelectedDate is { } value ? DateOnly.FromDateTime(value) : null });
        title.LostFocus += (_, _) => Change(current => current with { Title = (title.Text ?? "").Trim() });
        title.TextChanged += (_, _) => Change(current => current with { Title = (title.Text ?? "").Trim() });
        Update();

        var source = group.Key.StartsWith("folder:", StringComparison.Ordinal) ? $"Ordner {group.Key[7..]}" : "nach Aufnahmetag";
        var fields = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { date, title } },
                target,
                new TextBlock { Text = $"Vorschlag: {source}", FontSize = MatTokens.Type.FsXs }.Themed("MatText.Faint"),
            },
        };
        return new Border { Padding = new Thickness(16, 12), Child = new DockPanel { Children = { Ui.Docked(check, Dock.Left), fields } } }.Themed("MatCard");
    }

    /// <summary>The third step: copy or move, with progress; then the result.</summary>
    private async Task RunAsync()
    {
        if (_plan is null || _running is not null)
        {
            return;
        }

        var plan = _plan with { Groups = _groups };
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
            ShowPlan();
            _frame.Message.Show("Der Import wurde abgebrochen. Was schon kopiert war, ist in der Bibliothek.", InfoSeverity.Info);
        }
        catch (BusinessException exception)
        {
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
        var text = result.Imported == 1 ? "1 Datei importiert" : $"{Formats.Count(result.Imported)} Dateien importiert";
        if (result.Failed > 0)
        {
            _frame.Message.Show($"{text}, {result.Failed} nicht: {string.Join(" · ", result.Errors.Take(3))}", InfoSeverity.Warning);
        }
        else
        {
            _frame.Message.Show($"{text} in {result.Albums.Count} {(result.Albums.Count == 1 ? "Album" : "Alben")}."
                + (result.DescribedLater > 0 ? " Die KI beschreibt die neuen Fotos jetzt im Hintergrund." : ""), InfoSeverity.Success);
        }

        var list = new StackPanel { Spacing = 6 };
        foreach (var album in result.Albums.Distinct())
        {
            var open = Ui.Button("folder-open", album, "MatButton.Link");
            open.Click += (_, _) => Ui.MainOf(this)?.ShowPhotos(PhotoScope.Album, album);
            list.Children.Add(open);
        }

        _step.Content = new StackPanel { Spacing = 10, Children = { Ui.Text("Die neuen Alben:", "MatText.Muted"), list } };
        var all = Ui.Button("image", "Zu allen Fotos", "MatButton.Primary");
        all.Click += (_, _) => Ui.MainOf(this)?.ShowPhotos(PhotoScope.All);
        var again = Ui.Button("download", "Weitere importieren");
        again.Click += (_, _) => ShowSources();
        _frame.SetFooter(new ActionBar { Children = { all, again } });
    }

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

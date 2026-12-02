using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixPhoto.Controls;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Models;
using ThixPhoto.Dialogs;

namespace ThixPhoto.Pages;

/// <summary>The albums of the library (folders with photos): search, year and order above the table; Öffnen, Neues Album, Bearbeiten and – with a gap – Löschen below.</summary>
public sealed class AlbumsPage : UserControl
{
    private readonly PageFrame _frame = new("Alben", "Jedes Album ist ein Ordner der Bibliothek – „Jahr/Datum Name“, lesbar auch ohne ThixPhoto.");
    private readonly EntryList<AlbumRecord> _list;
    private readonly ComboBox _year;
    private readonly ComboBox _sort;
    private readonly Button _open = Ui.Button("folder-open", "Öffnen", "MatButton.Primary");
    private readonly Button _add = Ui.Button("plus", "Neues Album");
    private readonly Button _edit = Ui.Button("edit", "Bearbeiten");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");

    public AlbumsPage()
    {
        _list = new EntryList<AlbumRecord>("Alben suchen", "Alben", AlbumService.List, (album, search) => EntryList<AlbumRecord>.Has(album.Path, search), album => album.Path);
        _year = _list.Toolbar.AddChoice("Jahr", ["Alle Jahre"], 130);
        _sort = _list.Toolbar.AddChoice("Sortierung", ["Neueste zuerst", "Älteste zuerst", "Name", "Meiste Fotos"], 160);
        _list.Arrange = entries =>
        {
            if (_year.SelectedIndex > 0 && _year.SelectedItem is string year)
            {
                entries = entries.Where(album => album.Path.StartsWith(year + "/", StringComparison.Ordinal) || album.Date?.Year.ToString() == year);
            }

            return _sort.SelectedIndex switch
            {
                1 => entries.OrderBy(album => album.Date ?? DateOnly.MaxValue).ThenBy(album => album.Name),
                2 => entries.OrderBy(album => album.Name, StringComparer.CurrentCultureIgnoreCase),
                3 => entries.OrderByDescending(album => album.PhotoCount),
                _ => entries.OrderByDescending(album => album.Date ?? DateOnly.MinValue).ThenBy(album => album.Name),
            };
        };
        _list.Table
            .AddColumn("Album", "3*", album => AlbumCell(album))
            .AddColumn("Fotos", "90", album => DataTable<AlbumRecord>.TextCell(Formats.Count(album.PhotoCount)), alignRight: true)
            .AddColumn("Aufgenommen", "2*", album => DataTable<AlbumRecord>.TextCell(Span(album), "Mat.TextMuted"));
        _list.Table.EmptyText = "Noch keine Alben. Lege eines an oder importiere Fotos – der Import legt die Alben selbst an.";
        _list.Table.ItemActivated += (_, album) => Open(album);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();

        _open.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } album)
            {
                Open(album);
            }
        };
        _add.Click += (_, _) => Ui.MainOf(this)?.ShowAlbumForm(null);
        _edit.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } album)
            {
                Ui.MainOf(this)?.ShowAlbumForm(album.Path);
            }
        };
        _delete.Click += async (_, _) => await DeleteAsync();
        ActionBar.SetSeparated(_delete, true);

        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _frame.SetFooter(new ActionBar { Children = { _open, _add, _edit, _delete } }, _list.Pager);
        Content = _frame;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    internal DataTable<AlbumRecord> Table => _list.Table;

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void Refresh()
    {
        var years = AlbumService.List().Select(album => album.Date?.Year.ToString() ?? album.Path.Split('/')[0]).Where(year => year.Length == 4 && int.TryParse(year, out _))
            .Distinct().OrderByDescending(year => year).ToList();
        var chosen = _year.SelectedItem as string;
        _year.ItemsSource = new[] { "Alle Jahre" }.Concat(years).ToList();
        _year.SelectedItem = chosen is not null && years.Contains(chosen) ? chosen : "Alle Jahre";
        _list.Refresh();
        UpdateActions();
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void UpdateActions()
    {
        var chosen = _list.Table.SelectedItem is not null;
        var canWrite = LibraryService.CanWrite;
        _open.IsEnabled = chosen;
        _add.IsEnabled = canWrite;
        _edit.IsEnabled = chosen && canWrite;
        _delete.IsEnabled = chosen && canWrite && !AccessPolicy.IsDeleteDisabled;
    }

    private void Open(AlbumRecord album) => Ui.MainOf(this)?.ShowPhotos(PhotoScope.Album, album.Path);

    private async Task DeleteAsync()
    {
        if (_list.Table.SelectedItem is not { } album)
        {
            return;
        }

        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), $"„{album.Name}“ löschen?",
                album.PhotoCount == 0 ? "Der leere Ordner wird entfernt." : $"Das Album und seine {Formats.Count(album.PhotoCount)} Fotos kommen in den Papierkorb der Bibliothek – von dort holst du sie zurück.",
                "Löschen", isDestructive: true))
        {
            return;
        }

        try
        {
            await AlbumService.DeleteAsync(album.Path);
            ShowMessage($"„{album.Name}“ ist gelöscht.", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            ShowMessage(exception.Message, InfoSeverity.Error);
        }

        Refresh();
    }

    private static string Span(AlbumRecord album) => (album.FirstTaken, album.LastTaken) switch
    {
        ({ } first, { } last) when first.Date == last.Date => first.ToString("d. MMMM yyyy", Formats.German),
        ({ } first, { } last) => $"{first.ToString("dd.MM.yyyy", Formats.German)} – {last.ToString("dd.MM.yyyy", Formats.German)}",
        _ => "–",
    };

    private static Control AlbumCell(AlbumRecord album)
    {
        var tile = Ui.IconTile(album.PhotoCount > 0 ? "image" : "folder", 34, 17);
        tile.Margin = new Thickness(0, 0, 12, 0);
        return new DockPanel
        {
            Children =
            {
                Ui.Docked(tile, Dock.Left),
                new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = album.Name, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Text = album.Path, FontSize = MatTokens.Type.FsXs, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted"),
                    },
                },
            },
        };
    }
}

/// <summary>Creates or renames an album: its date and its title make the folder name (as the library names its albums, shown below).</summary>
public sealed class AlbumForm : UserControl
{
    private readonly PageFrame _frame = new("Neues Album");
    private readonly FormFields _fields = new();
    private readonly CalendarDatePicker _date = new() { Width = 200, SelectedDateFormat = CalendarDatePickerFormat.Short };
    private readonly CheckBox _noDate = new() { Content = "Ohne Datum" };
    private readonly TextBox _title = new() { Watermark = "z. B. Sommer am See" };
    private readonly TextBlock _folder = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");
    private string? _path;

    public AlbumForm()
    {
        AutomationProperties.SetName(_date, "Datum");
        AutomationProperties.SetName(_title, "Titel");
        _folder.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _date.SelectedDateChanged += (_, _) => ShowFolder();
        _noDate.IsCheckedChanged += (_, _) =>
        {
            _date.IsEnabled = _noDate.IsChecked != true;
            ShowFolder();
        };
        _title.TextChanged += (_, _) => ShowFolder();
        _save.IsDefault = true;
        _save.Click += async (_, _) => await SaveAsync();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) => await DeleteAsync();

        var form = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add("Date", "Datum", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { _date, _noDate } }, "Der Tag, an dem die Fotos entstanden sind; er steht vorn im Ordnernamen."),
                _fields.Add("Title", "Titel", _title),
                _folder,
            },
        };
        _frame.Body = PageFrame.FormBody(form, 620);
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete));
        Content = _frame;
    }

    /// <summary>Called with the album's path after it was saved or deleted.</summary>
    public Action<string?>? Closed { get; set; }

    internal TextBox TitleBox => _title;

    internal CalendarDatePicker DateBox => _date;

    internal Button SaveButton => _save;

    public void Load(string? path)
    {
        _path = path;
        _fields.Clear();
        _frame.Message.Hide();
        var album = path is null ? null : AlbumService.Find(path);
        _frame.TitleText.Text = album is null ? "Neues Album" : $"Album „{album.Name}“";
        _frame.Subtitle = album is null ? "Ein neuer Ordner in der Bibliothek." : $"{Formats.Count(album.PhotoCount)} Fotos · {album.Path}";
        _date.SelectedDate = album?.Date is { } date ? date.ToDateTime(TimeOnly.MinValue) : path is null ? DateTime.Today : null;
        _noDate.IsChecked = album is not null && album.Date is null;
        _title.Text = album?.Title ?? "";
        _delete.IsVisible = album is not null;
        _delete.IsEnabled = !AccessPolicy.IsDeleteDisabled;
        _save.IsEnabled = LibraryService.CanWrite;
        ShowFolder();
    }

    private DateOnly? Date => _noDate.IsChecked == true || _date.SelectedDate is not { } date ? null : DateOnly.FromDateTime(date);

    private void ShowFolder()
    {
        var name = AlbumNames.Compose(Date, (_title.Text ?? "").Trim(), LibraryService.Current?.AlbumDateFormat ?? "yyyy.MM.dd");
        _folder.Text = name.Length == 0 ? "Gib ein Datum oder einen Titel an." : $"Ordner: {AlbumService.PathFor(Date, (_title.Text ?? "").Trim())}";
    }

    private async Task SaveAsync()
    {
        _fields.Clear();
        _frame.Message.Hide();
        try
        {
            var path = _path is null
                ? await AlbumService.CreateAsync(Date, (_title.Text ?? "").Trim())
                : await AlbumService.RenameAsync(_path, Date, (_title.Text ?? "").Trim());
            Closed?.Invoke(path);
        }
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }
        }
    }

    private async Task DeleteAsync()
    {
        if (_path is null || AlbumService.Find(_path) is not { } album)
        {
            return;
        }

        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), $"„{album.Name}“ löschen?",
                $"Das Album und seine {Formats.Count(album.PhotoCount)} Fotos kommen in den Papierkorb der Bibliothek – von dort holst du sie zurück.", "Löschen", isDestructive: true))
        {
            return;
        }

        try
        {
            await AlbumService.DeleteAsync(_path);
            Closed?.Invoke(null);
        }
        catch (BusinessException exception)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}

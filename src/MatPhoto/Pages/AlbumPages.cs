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
using MatPhoto.Core.Platform;
using MatPhoto.Dialogs;

namespace MatPhoto.Pages;

/// <summary>
/// The albums of the library (folders with photos, also inside other albums): search, year and order above the table; Öffnen, Neues Album, Bearbeiten,
/// Verschieben and – with a gap – Löschen below.
/// </summary>
public sealed class AlbumsPage : UserControl
{
    private readonly PageFrame _frame = new(T("Alben", "Albums"), T("Jedes Album ist ein Ordner der Bibliothek – „Jahr/Datum Name“, lesbar auch ohne MatPhoto.", "Every album is a folder of the library – “Year/Date Name”, readable without MatPhoto too."));
    private readonly EntryList<AlbumRecord> _list;
    private readonly ComboBox _year;
    private readonly ComboBox _sort;
    private readonly Button _open = Ui.Button("folder-open", T("Öffnen", "Open"), "MatButton.Primary");
    private readonly Button _add = Ui.Button("plus", T("Neues Album", "New album"));
    private readonly Button _edit = Ui.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _move = Ui.Button("folder", T("Verschieben …", "Move …"));
    private readonly Button _delete = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");

    public AlbumsPage()
    {
        _list = new EntryList<AlbumRecord>(T("Alben suchen", "Search albums"), T("Alben", "Albums"), AlbumService.List, (album, search) => EntryList<AlbumRecord>.Has(album.Path, search), album => album.Path);
        _year = _list.Toolbar.AddChoice(T("Jahr", "Year"), [T("Alle Jahre", "All years")], 130);
        _sort = _list.Toolbar.AddChoice(T("Sortierung", "Sort"), [T("Neueste zuerst", "Newest first"), T("Älteste zuerst", "Oldest first"), T("Name", "Name"), T("Meiste Fotos", "Most photos")], 160);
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
            .AddColumn(T("Album", "Album"), "3*", album => AlbumCell(album))
            .AddColumn(T("Fotos", "Photos"), "90", album => DataTable<AlbumRecord>.TextCell(Formats.Count(album.PhotoCount)), alignRight: true)
            .AddColumn(T("Aufgenommen", "Taken"), "2*", album => DataTable<AlbumRecord>.TextCell(Span(album), "Mat.TextMuted"));
        _list.Table.EmptyText = T("Noch keine Alben. Lege eines an oder importiere Fotos – der Import legt die Alben selbst an.", "No albums yet. Create one or import photos – the import creates the albums itself.");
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
        _move.Click += async (_, _) => await MoveAsync();
        _delete.Click += async (_, _) => await DeleteAsync();
        ActionBar.SetSeparated(_delete, true);

        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _frame.SetFooter(new ActionBar { Children = { _open, _add, _edit, _move, _delete } }, _list.Pager);
        Content = _frame;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    internal DataTable<AlbumRecord> Table => _list.Table;

    internal Button EditButton => _edit;

    internal Button MoveButton => _move;

    internal Button DeleteButton => _delete;

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    /// <summary>The album at this path is the chosen one (saved in its form) – from the next refresh on, which comes now.</summary>
    public void Choose(string path)
    {
        _list.ChosenKey = path;
        Refresh();
    }

    /// <summary>An album moved (<paramref name="from"/> → <paramref name="to"/>): the chosen album – it or one inside it – stays chosen at its new place.</summary>
    public void FollowAlbum(string from, string to)
    {
        if (_list.ChosenKey is string chosen && LibraryLayout.IsSameOrInside(chosen, from))
        {
            Choose(to + chosen[from.Length..]);
        }
    }

    public void Refresh()
    {
        var years = AlbumService.List().Select(album => album.Date?.Year.ToString() ?? album.Path.Split('/')[0]).Where(year => year.Length == 4 && int.TryParse(year, out _))
            .Distinct().OrderByDescending(year => year).ToList();
        var chosen = _year.SelectedItem as string;
        _year.ItemsSource = new[] { T("Alle Jahre", "All years") }.Concat(years).ToList();
        _year.SelectedItem = chosen is not null && years.Contains(chosen) ? chosen : T("Alle Jahre", "All years");
        _list.Refresh();
        UpdateActions();
    }

    /// <summary>What a move says: where the album lies now („Sommer“ liegt jetzt in „2024.07 Urlaub“).</summary>
    internal static string MovedText(string oldPath, string newPath)
    {
        var name = LibraryLayout.NameOf(newPath);
        var parent = LibraryLayout.ParentOf(newPath);
        if (newPath.Equals(oldPath, StringComparison.OrdinalIgnoreCase))
        {
            return F("„{0}“ liegt schon dort.", "“{0}” is already there.", name);
        }

        return parent.Length == 0 ? F("„{0}“ liegt jetzt ganz oben in der Bibliothek.", "“{0}” is now at the top of the library.", name) : F("„{0}“ liegt jetzt in „{1}“.", "“{0}” is now in “{1}”.", name, LibraryLayout.NameOf(parent));
    }

    /// <summary>
    /// The places an album can go to as entries of the chooser: the tree of folders, "Oberste Ebene" (and the top of a library with year folders) first; the
    /// folder it lies in now says so – also when two places mean it (an album without a date: "Oberste Ebene" is the top of the library).
    /// </summary>
    internal static IReadOnlyList<ChoiceEntry> MoveChoices(AlbumRecord album)
    {
        var date = AlbumService.DateOf(album.Path);
        var parent = LibraryLayout.ParentOf(album.Path);
        var top = AlbumService.TopLevelOf(date);
        return [.. AlbumService.MoveTargets(album.Path).Select(place => new ChoiceEntry(place.Path, PlaceIcon(place), place.Name,
            AlbumService.FolderOf(place.Path, date).Equals(parent, StringComparison.OrdinalIgnoreCase) ? T("Hier liegt es jetzt", "It’s here now")
            : place.IsTopLevel ? (top.Length == 0 ? T("Ganz oben in der Bibliothek", "At the top of the library") : F("Im Jahresordner {0}", "In the year folder {0}", top))
            : place.IsLibraryTop ? T("Ganz oben, in keinem Jahresordner", "At the top, in no year folder")
            : place.Depth > 0 ? $"in {LibraryLayout.ParentOf(place.Path).Replace("/", " › ", StringComparison.Ordinal)}" : "",
            place.Depth))];
    }

    /// <summary>The icon of a place: the house for "Oberste Ebene", the library for its top, else a folder.</summary>
    internal static string PlaceIcon(AlbumPlace place) => place.IsTopLevel ? "home" : place.IsLibraryTop ? "database" : "folder";

    /// <summary>
    /// What the question before deleting an album says – what goes into the trash with it: an empty folder, its photos, or the albums inside it and all their
    /// photos too (with their names).
    /// </summary>
    internal static string DeleteText(AlbumContents contents)
    {
        var (photos, albums) = (contents.PhotoCount, contents.Albums.Count);
        if (albums == 0)
        {
            return photos switch
            {
                0 => T("Der leere Ordner wird entfernt.", "The empty folder is removed."),
                1 => T("Das Album und sein Foto kommen in den Papierkorb der Bibliothek – von dort holst du es zurück.", "The album and its photo go into the library’s trash – you can get it back from there."),
                _ => F("Das Album und seine {0} Fotos kommen in den Papierkorb der Bibliothek – von dort holst du sie zurück.", "The album and its {0} photos go into the library’s trash – you can get them back from there.", Formats.Count(photos)),
            };
        }

        var names = string.Join(", ", contents.Albums.Take(3).Select(path => F("„{0}“", "“{0}”", LibraryLayout.NameOf(path)))) + (albums > 3 ? " …" : "");
        var inside = albums == 1 ? F("das Album {0} darin", "The album {0} inside it", names) : F("die {0} Alben darin ({1})", "The {0} albums inside it ({1})", albums, names);
        var withPhotos = photos switch
        {
            0 => "",
            1 => T(" und ein Foto", " and one photo"),
            _ => F(" und {0} Fotos", " and {0} photos", Formats.Count(photos)),
        };
        return F("Mit ihm {0} {1}{2} in den Papierkorb der Bibliothek – von dort holst du alles zurück.", "{1}{2} {0} into the library’s trash with it – you can get everything back from there.",
            albums == 1 && photos == 0 ? T("kommt", "goes") : T("kommen", "go"), inside, withPhotos);
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void UpdateActions()
    {
        // the photos directly in the library folder (the entry without a path) can be opened – they are no album to edit, move or delete; a year folder with
        // photos of its own keeps its name and its place
        var chosen = _list.Table.SelectedItem;
        var album = chosen is { Path.Length: > 0 };
        var canWrite = LibraryService.CanWrite;
        var canChange = chosen is not null && AlbumService.CanChange(chosen.Path);
        _open.IsEnabled = chosen is not null;
        _add.IsEnabled = canWrite;
        _edit.IsEnabled = canChange;
        _move.IsEnabled = canChange;
        _delete.IsEnabled = album && canWrite && !AccessPolicy.IsDeleteDisabled;
    }

    private void Open(AlbumRecord album) => Ui.MainOf(this)?.ShowPhotos(PhotoScope.Album, album.Path);

    /// <summary>"Verschieben …": the chosen album into another album or folder, or to "Oberste Ebene".</summary>
    private async Task MoveAsync()
    {
        if (_list.Table.SelectedItem is not { } album)
        {
            return;
        }

        var choices = MoveChoices(album);
        var first = choices.FirstOrDefault(choice => AlbumService.CanMove(album.Path, choice.Key))?.Key;
        if (await ChooseDialog.ShowAsync(Ui.WindowOf(this), F("„{0}“ verschieben – wohin?", "Move “{0}” – where to?", album.Name), T("Verschieben", "Move"), choices, first) is not { } into)
        {
            return;
        }

        _frame.Message.Hide();
        try
        {
            var moved = await AlbumService.MoveAsync(album.Path, into);
            FollowAlbum(album.Path, moved);
            ShowMessage(MovedText(album.Path, moved), moved == album.Path ? InfoSeverity.Info : InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            ShowMessage(exception.Message, InfoSeverity.Error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or StorageException)
        {
            ShowMessage(F("Das ging nicht: {0}", "That didn’t work: {0}", exception.Message), InfoSeverity.Error);
        }

        Refresh();
    }

    private async Task DeleteAsync()
    {
        if (_list.Table.SelectedItem is not { } album)
        {
            return;
        }

        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), F("„{0}“ löschen?", "Delete “{0}”?", album.Name), DeleteText(AlbumService.ContentsOf(album.Path)), T("Löschen", "Delete"), isDestructive: true))
        {
            return;
        }

        try
        {
            await AlbumService.DeleteAsync(album.Path);
            ShowMessage(F("„{0}“ ist gelöscht.", "“{0}” is deleted.", album.Name), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            ShowMessage(exception.Message, InfoSeverity.Error);
        }

        Refresh();
    }

    private static string Span(AlbumRecord album) => (album.FirstTaken, album.LastTaken) switch
    {
        ({ } first, { } last) when first.Date == last.Date => first.ToString(T("d. MMMM yyyy", "MMMM d, yyyy"), CultureInfo.CurrentCulture),
        ({ } first, { } last) => $"{first.ToString("d", CultureInfo.CurrentCulture)} – {last.ToString("d", CultureInfo.CurrentCulture)}",
        _ => "–",
    };

    /// <summary>The name, and muted below it where the album lies: in another album (its name), then its folder.</summary>
    private static Control AlbumCell(AlbumRecord album)
    {
        var tile = Ui.IconTile(album.PhotoCount > 0 ? "image" : "folder", 34, 17);
        tile.Margin = new Thickness(0, 0, 12, 0);
        var place = LibraryLayout.ParentOf(album.Path);
        var inFolder = AlbumService.PlaceOf(album.Path) is { Length: > 0 } and not AlbumPlace.LibraryTopPath;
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
                        new TextBlock
                        {
                            Text = inFolder ? F("in „{0}“ · {1}", "in “{0}” · {1}", LibraryLayout.NameOf(place), album.Path) : album.Path,
                            FontSize = MatTokens.Type.FsXs,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                        }.Themed("MatText.Muted"),
                    },
                },
            },
        };
    }
}

/// <summary>
/// Creates or renames an album: its date and its title make the folder name (as the library names its albums), "Liegt in" its place – "Oberste Ebene" (the
/// year folder of its date) or another album or folder. The folder it gets shows below; saving is one move of its folder.
/// </summary>
public sealed class AlbumForm : UserControl
{
    private readonly PageFrame _frame = new(T("Neues Album", "New album"));
    private readonly FormFields _fields = new();
    private readonly CalendarDatePicker _date = new() { Width = 200, SelectedDateFormat = CalendarDatePickerFormat.Short };
    private readonly CheckBox _noDate = new() { Content = T("Ohne Datum", "No date") };
    private readonly TextBox _title = new() { Watermark = T("z. B. Sommer am See", "e.g. Summer at the lake") };
    private readonly ComboBox _place = new() { MinWidth = 320, MaxDropDownHeight = 360 };
    private readonly TextBlock _folder = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _save = Ui.Button("save", T("Speichern", "Save"), "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", T("Zurück", "Back"));
    private readonly Button _delete = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");
    private string? _path;

    /// <summary>The place the form opened with ("" = "Oberste Ebene"): saved unchanged, the album keeps its place (at "Oberste Ebene" it follows its date).</summary>
    private string _placeAtStart = "";

    public AlbumForm()
    {
        AutomationProperties.SetName(_date, T("Datum", "Date"));
        AutomationProperties.SetName(_title, T("Titel", "Title"));
        AutomationProperties.SetName(_place, T("Liegt in", "Inside"));
        _folder.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _place.ItemTemplate = new FuncDataTemplate<AlbumPlace>((place, _) => place is null ? new Panel() : PlaceRow(place, indent: true), supportsRecycling: false);
        _place.SelectionBoxItemTemplate = new FuncDataTemplate<AlbumPlace>((place, _) => place is null ? new Panel() : PlaceRow(place, indent: false), supportsRecycling: false);
        _date.SelectedDateChanged += (_, _) => ShowFolder();
        _noDate.IsCheckedChanged += (_, _) =>
        {
            _date.IsEnabled = _noDate.IsChecked != true;
            ShowFolder();
        };
        _title.TextChanged += (_, _) => ShowFolder();
        _place.SelectionChanged += (_, _) => ShowFolder();
        _save.IsDefault = true;
        _save.Click += async (_, _) => await SaveAsync();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) => await DeleteAsync();

        var form = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add("Date", T("Datum", "Date"), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { _date, _noDate } }, T("Der Tag, an dem die Fotos entstanden sind; er steht vorn im Ordnernamen.", "The day the photos were taken; it comes first in the folder name.")),
                _fields.Add("Title", T("Titel", "Title"), _title),
                _fields.Add("Parent", T("Liegt in", "Inside"), _place, T("Ein Album kann in einem anderen Album liegen – „Oberste Ebene“ ist der Platz seines Datums.", "An album can be inside another album – “Top level” is the place of its date.")),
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

    internal ComboBox PlaceBox => _place;

    internal TextBlock FolderText => _folder;

    internal Button SaveButton => _save;

    internal Button DeleteButton => _delete;

    /// <summary>An album to edit (<paramref name="path"/>), or a new one – at "Oberste Ebene" or inside <paramref name="parent"/>.</summary>
    public void Load(string? path, string? parent = null)
    {
        _path = path;
        _fields.Clear();
        _frame.Message.Hide();
        var album = path is null ? null : AlbumService.Find(path);
        _frame.TitleText.Text = album is null ? T("Neues Album", "New album") : F("Album „{0}“", "Album “{0}”", album.Name);
        _frame.Subtitle = album is null ? T("Ein neuer Ordner in der Bibliothek.", "A new folder in the library.") : F("{0} Fotos · {1}", "{0} photos · {1}", Formats.Count(album.PhotoCount), album.Path);
        _date.SelectedDate = album?.Date is { } date ? date.ToDateTime(TimeOnly.MinValue) : path is null ? DateTime.Today : null;
        _noDate.IsChecked = album is not null && album.Date is null;
        _title.Text = album?.Title ?? "";
        _delete.IsVisible = album is not null;
        _delete.IsEnabled = !AccessPolicy.IsDeleteDisabled;
        _save.IsEnabled = LibraryService.CanWrite;
        _place.IsEnabled = LibraryService.CanWrite;

        _placeAtStart = album is not null ? AlbumService.PlaceOf(album.Path) : parent ?? "";
        ShowPlaces(null);
        ShowFolder();
    }

    /// <summary>
    /// An album moved meanwhile (<paramref name="from"/> → <paramref name="to"/>, dragged in the menu beside the form): when it is the album of the form, one it lies
    /// in or the place chosen in "Liegt in", the form goes on at the new place – with the date and the title typed so far, and the place chosen (at its new path).
    /// </summary>
    public void FollowAlbum(string from, string to)
    {
        string Follow(string path) => path.Length > 0 && LibraryLayout.IsSameOrInside(path, from) ? to + path[from.Length..] : path;
        var chosen = Into is { } into ? Follow(into) : null;
        if (_path is not null)
        {
            _path = Follow(_path);
            if (AlbumService.Find(_path) is { } album)
            {
                _frame.Subtitle = F("{0} Fotos · {1}", "{0} photos · {1}", Formats.Count(album.PhotoCount), album.Path);
            }

            _placeAtStart = AlbumService.PlaceOf(_path);
        }
        else
        {
            _placeAtStart = Follow(_placeAtStart);
        }

        ShowPlaces(chosen);
        ShowFolder();
    }

    /// <summary>The places the album can go to in "Liegt in", <paramref name="chosen"/> (else where it lies) selected – also a folder the index does not know yet.</summary>
    private void ShowPlaces(string? chosen)
    {
        var places = AlbumService.MoveTargets(_path).ToList();
        if (_placeAtStart.Length > 0 && !places.Any(place => place.Path.Equals(_placeAtStart, StringComparison.OrdinalIgnoreCase)))
        {
            places.Insert(places.TakeWhile(place => place.IsTopLevel || place.IsLibraryTop).Count(), new AlbumPlace(_placeAtStart, LibraryLayout.NameOf(_placeAtStart), 0));
        }

        AlbumPlace? Of(string? path) => path is null ? null : places.FirstOrDefault(place => place.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        _place.ItemsSource = places;
        _place.SelectedItem = Of(chosen) ?? Of(_placeAtStart) ?? places.FirstOrDefault();
    }

    private DateOnly? Date => _noDate.IsChecked == true || _date.SelectedDate is not { } date ? null : DateOnly.FromDateTime(date);

    /// <summary>The place chosen: null while it is the one the form opened with (the album keeps its place), "" for "Oberste Ebene", else a folder.</summary>
    private string? Into => _place.SelectedItem is AlbumPlace place && !place.Path.Equals(_placeAtStart, StringComparison.OrdinalIgnoreCase) ? place.Path : null;

    private void ShowFolder()
    {
        if (LibraryService.Current is not { } library)
        {
            _folder.Text = "";
            return;
        }

        var title = (_title.Text ?? "").Trim();
        if (AlbumNames.Compose(Date, title, library.AlbumDateFormat).Length == 0)
        {
            _folder.Text = T("Gib ein Datum oder einen Titel an.", "Enter a date or a title.");
            return;
        }

        var into = Into ?? (_path is null ? _placeAtStart : null);
        _folder.Text = F("Ordner: {0}", "Folder: {0}", AlbumService.PlannedPath(_path, Date, title, into));
    }

    private async Task SaveAsync()
    {
        _fields.Clear();
        _frame.Message.Hide();
        try
        {
            var title = (_title.Text ?? "").Trim();
            var place = (_place.SelectedItem as AlbumPlace)?.Path ?? "";
            var path = _path is null
                ? await AlbumService.CreateAsync(Date, title, place.Length > 0 ? place : null)
                : await AlbumService.RenameAsync(_path, Date, title, Into);
            Closed?.Invoke(path);
        }
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or StorageException)
        {
            _frame.Message.Show(F("Das ging nicht: {0}", "That didn’t work: {0}", exception.Message), InfoSeverity.Error);
        }
    }

    private async Task DeleteAsync()
    {
        if (_path is null || AlbumService.Find(_path) is not { } album)
        {
            return;
        }

        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), F("„{0}“ löschen?", "Delete “{0}”?", album.Name), AlbumsPage.DeleteText(AlbumService.ContentsOf(album.Path)), T("Löschen", "Delete"), isDestructive: true))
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

    /// <summary>A place in the list: "Oberste Ebene" with the house, a folder indented by its depth in the tree.</summary>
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
}

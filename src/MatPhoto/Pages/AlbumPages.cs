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
/// The albums of the library (folders with photos, also inside other albums): search, year and order above the table; Öffnen, Neues Album, Umbenennen,
/// Verschieben nach …, Zusammenführen mit … and – with a gap – In den Papierkorb below.
/// </summary>
public sealed class AlbumsPage : UserControl
{
    private readonly PageFrame _frame = new(T("Alben", "Albums"), T("Jedes Album ist ein Ordner der Bibliothek – „Jahr/Datum Name“, lesbar auch ohne MatPhoto.", "Every album is a folder of the library – “Year/Date Name”, readable without MatPhoto too."));
    private readonly EntryList<AlbumRecord> _list;
    private readonly ComboBox _year;
    private readonly ComboBox _sort;
    private readonly Button _open = Ui.Button("folder-open", T("Öffnen", "Open"), "MatButton.Primary");
    private readonly Button _add = Ui.Button("plus", T("Neues Album", "New album"));
    private readonly Button _edit = Ui.Button("edit", T("Umbenennen", "Rename"));
    private readonly Button _move = Ui.Button("folder", T("Verschieben nach …", "Move to …"));
    private readonly Button _merge = Ui.Button("merge-cells", T("Zusammenführen mit …", "Merge into …"));
    private readonly Button _delete = Ui.Button("trash", T("In den Papierkorb", "Move to trash"), "MatButton.Danger");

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
        _list.Table.EmptyText = T("Noch keine Alben. Lege eines an oder importiere Fotos.", "No albums yet. Create one or import photos.");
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
        _move.Click += async (_, _) => await ChangeAsync((window, path) => window.MoveAlbumAsync(path));
        _merge.Click += async (_, _) => await ChangeAsync((window, path) => window.MergeAlbumAsync(path));
        _delete.Click += async (_, _) => await ChangeAsync((window, path) => window.TrashAlbumAsync(path));
        ActionBar.SetSeparated(_delete, true);

        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _frame.SetFooter(new ActionBar { Children = { _open, _add, _edit, _move, _merge, _delete } }, _list.Pager);
        Content = _frame;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    internal DataTable<AlbumRecord> Table => _list.Table;

    internal Button EditButton => _edit;

    internal Button MoveButton => _move;

    internal Button MergeButton => _merge;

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
        _merge.IsEnabled = canChange;
        _delete.IsEnabled = album && canWrite && !AccessPolicy.IsDeleteDisabled;
    }

    private void Open(AlbumRecord album) => Ui.MainOf(this)?.ShowPhotos(PhotoScope.Album, album.Path);

    /// <summary>What the window does with the chosen album (<see cref="MainWindow.MoveAlbumAsync"/> …), the same as from the menu.</summary>
    private async Task ChangeAsync(Func<MainWindow, string, Task> change)
    {
        if (_list.Table.SelectedItem is { } album && Ui.MainOf(this) is { } window)
        {
            _frame.Message.Hide();
            await change(window, album.Path);
            Refresh();
        }
    }

    /// <summary>An album in a chooser: its name, below it its folder and how many photos it has.</summary>
    internal static ChoiceEntry EntryOf(AlbumRecord album, string? group = null) =>
        new(album.Path, "folder", album.Name, F("{0} · {1} Fotos", "{0} · {1} photos", album.Path, Formats.Count(album.PhotoCount)), Group: group);

    /// <summary>The question before an album goes into the trash, with what goes with it.</summary>
    internal static Task<bool> AskTrashAsync(Window? owner, string path) =>
        ConfirmDialog.AskAsync(owner, F("„{0}“ in den Papierkorb?", "Move “{0}” to trash?", LibraryLayout.NameOf(path)), DeleteText(AlbumService.ContentsOf(path)), T("In den Papierkorb", "Move to trash"), isDestructive: true);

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
/// year folder of its date) or another album or folder. The folder it gets shows below; saving is one move of its folder. A new one may be made of chosen photos:
/// their date and town are filled in, saving moves them into it.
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
    private readonly Button _delete = Ui.Button("trash", T("In den Papierkorb", "Move to trash"), "MatButton.Danger");
    private string? _path;

    /// <summary>The photos a new album is made of, and their library (null: an album without photos, or one that is there).</summary>
    private (Guid Library, IReadOnlyList<long> Ids)? _photos;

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

    /// <summary>Called with the album's path after it was saved.</summary>
    public Action<string>? Closed { get; set; }

    /// <summary>The album being renamed (null: a new one).</summary>
    internal string? AlbumPath => _path;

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
        _photos = null;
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

    /// <summary>A new album of these photos: named after their first day and the town of most of them.</summary>
    internal void Load(Guid library, IReadOnlyList<long> photos)
    {
        Load(null);
        _photos = (library, photos);
        var (date, title) = AlbumService.SuggestFor(photos);
        _date.SelectedDate = date?.ToDateTime(TimeOnly.MinValue);
        _noDate.IsChecked = date is null;
        _title.Text = title;
        _frame.Subtitle = photos.Count == 1 ? T("1 Foto kommt hinein.", "1 photo goes into it.") : F("{0} Fotos kommen hinein.", "{0} photos go into it.", Formats.Count(photos.Count));
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _title.Focus();
            _title.SelectAll();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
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
        if (Ui.MainOf(this) is not { } window || LibraryService.Current is not { } library)
        {
            return;
        }

        _save.IsEnabled = false;
        try
        {
            var title = (_title.Text ?? "").Trim();
            var place = (_place.SelectedItem as AlbumPlace)?.Path ?? "";
            var (old, date, into) = (_path, Date, Into);
            if (_photos is { } photos)
            {
                var made = await window.CreateAlbumAsync(photos.Library, photos.Ids, date, title, place.Length > 0 ? place : null);
                if (window.CurrentPage == this)
                {
                    window.GoBack();
                }

                window.ShowCreated(made);
                return;
            }

            var path = "";
            await window.ChangeAlbumsAsync(library.Id, 0, async (_, stop) => path = old is null
                ? await AlbumService.CreateAsync(date, title, place.Length > 0 ? place : null, stop)
                : await AlbumService.RenameAsync(old, date, title, into, stop));
            if (old is not null && path != old)
            {
                window.FollowAlbum(old, path);
            }

            Closed?.Invoke(path);
        }
        catch (Exception exception) when (exception is LibraryClosedException or OperationCanceledException)
        {
            // another library was opened, or MatPhoto ends: nothing of this form went anywhere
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
        finally
        {
            _save.IsEnabled = LibraryService.CanWrite;
        }
    }

    /// <summary>The window asks, puts the album into the trash and leaves its form.</summary>
    private async Task DeleteAsync()
    {
        if (_path is { } path && Ui.MainOf(this) is { } window)
        {
            await window.TrashAlbumAsync(path);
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

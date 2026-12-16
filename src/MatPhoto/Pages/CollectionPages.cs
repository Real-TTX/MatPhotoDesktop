using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;
using MatPhoto.Dialogs;

namespace MatPhoto.Pages;

/// <summary>
/// The collections of the library (Lightroom's collections): a collection holds photos of any album without moving them; a smart collection shows every photo that
/// meets its rules. They are stored in the library (<c>.thixphoto/collections</c>), so every computer sees them.
/// </summary>
public sealed class CollectionsPage : UserControl
{
    private readonly PageFrame _frame = new(T("Sammlungen", "Collections"), T("Fotos aus verschiedenen Alben zusammenstellen, ohne sie zu verschieben – von Hand oder nach Regeln.", "Gather photos from different albums without moving them – by hand or by rules."));
    private readonly EntryList<PhotoCollection> _list;
    private readonly ComboBox _kind;
    private readonly Button _open = Ui.Button("folder-open", T("Öffnen", "Open"), "MatButton.Primary");
    private readonly Button _add = Ui.Button("plus", T("Neue Sammlung", "New collection"));
    private readonly Button _edit = Ui.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _delete = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");

    public CollectionsPage()
    {
        _list = new EntryList<PhotoCollection>(T("Sammlungen suchen", "Search collections"), T("Sammlungen", "Collections"), CollectionService.List,
            (collection, search) => EntryList<PhotoCollection>.Has(collection.Name, search) || EntryList<PhotoCollection>.Has(collection.Description, search), collection => collection.Id);
        _kind = _list.Toolbar.AddChoice(T("Art", "Kind"), [T("Alle Arten", "All kinds"), T("Sammlungen", "Collections"), T("Intelligente Sammlungen", "Smart collections")], 200);
        var sort = _list.Toolbar.AddChoice(T("Sortierung", "Sort"), [T("Name", "Name"), T("Zuletzt geändert", "Last changed"), T("Meiste Fotos", "Most photos")], 170);
        _list.Arrange = entries =>
        {
            entries = _kind.SelectedIndex switch
            {
                1 => entries.Where(collection => !collection.IsSmart),
                2 => entries.Where(collection => collection.IsSmart),
                _ => entries,
            };
            return sort.SelectedIndex switch
            {
                1 => entries.OrderByDescending(collection => collection.UpdateDate),
                2 => entries.OrderByDescending(CollectionService.CountOf),
                _ => entries.OrderBy(collection => collection.Name, StringComparer.CurrentCultureIgnoreCase),
            };
        };
        _list.Table
            .AddColumn(T("Sammlung", "Collection"), "3*", Cell)
            .AddColumn(T("Art", "Kind"), "180", collection => DataTable<PhotoCollection>.TextCell(collection.IsSmart ? T("Intelligent", "Smart") : T("Von Hand", "By hand"), "Mat.TextMuted"))
            .AddColumn(T("Fotos", "Photos"), "90", collection => DataTable<PhotoCollection>.TextCell(Formats.Count(CollectionService.CountOf(collection))), alignRight: true)
            .AddColumn(T("Geändert", "Changed"), "150", collection => DataTable<PhotoCollection>.TextCell(Formats.When(collection.UpdateDate), "Mat.TextMuted"));
        _list.Table.EmptyText = T("Noch keine Sammlung.", "No collection yet.");
        _list.Table.ItemActivated += (_, collection) => Ui.MainOf(this)?.ShowPhotos(PhotoScope.Collection, collectionId: collection.Id);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _open.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } collection)
            {
                Ui.MainOf(this)?.ShowPhotos(PhotoScope.Collection, collectionId: collection.Id);
            }
        };
        _add.Click += (_, _) => Ui.MainOf(this)?.ShowCollectionForm(null);
        _edit.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } collection)
            {
                Ui.MainOf(this)?.ShowCollectionForm(collection.Id);
            }
        };
        _delete.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } collection && await CollectionForm.ConfirmDeleteAsync(this, collection))
            {
                await Run(() => CollectionService.DeleteAsync(collection.Id), F("„{0}“ ist gelöscht – die Fotos bleiben in ihren Alben.", "“{0}” is deleted – the photos stay in their albums.", collection.Name));
            }
        };
        ActionBar.SetSeparated(_delete, true);
        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _frame.SetFooter(new ActionBar { Children = { _open, _add, _edit, _delete } }, _list.Pager);
        Content = _frame;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    internal DataTable<PhotoCollection> Table => _list.Table;

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void Refresh()
    {
        _list.Refresh();
        UpdateActions();
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void UpdateActions()
    {
        var chosen = _list.Table.SelectedItem is not null;
        _open.IsEnabled = chosen;
        _add.IsEnabled = LibraryService.CanWrite;
        _edit.IsEnabled = _delete.IsEnabled = chosen && LibraryService.CanWrite;
    }

    private async Task Run(Func<Task> action, string success)
    {
        try
        {
            await action();
            ShowMessage(success, InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            ShowMessage(exception.Message, InfoSeverity.Error);
        }

        Refresh();
    }

    private static Control Cell(PhotoCollection collection)
    {
        var tile = Ui.IconTile(collection.IsSmart ? "sparkles" : "layers", 34, 17);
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
                        new TextBlock { Text = collection.Name, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Text = collection.Description, IsVisible = collection.Description.Length > 0, FontSize = MatTokens.Type.FsXs, TextTrimming = TextTrimming.CharacterEllipsis }
                            .Themed("MatText.Muted"),
                    },
                },
            },
        };
    }
}

/// <summary>Creates or edits a collection: name, description and its kind; a smart collection has its rules (only the parts that matter show).</summary>
public sealed class CollectionForm : UserControl
{
    private readonly PageFrame _frame = new(T("Neue Sammlung", "New collection"));
    private readonly FormFields _fields = new();
    private readonly TextBox _name = new();
    private readonly TextBox _description = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60 };
    private readonly ChoiceCards _kind = new(T("Art", "Kind"), [
        new CardChoice("manual", "layers", T("Sammlung", "Collection"), T("Du legst die Fotos selbst hinein – per Ziehen oder „Zu Sammlung …“.", "You put the photos in yourself – by dragging or with “To collection …”.")),
        new CardChoice("smart", "sparkles", T("Intelligente Sammlung", "Smart collection"), T("Zeigt jedes Foto, das den Regeln entspricht – auch künftige.", "Shows every photo that matches the rules – future ones too.")),
    ]);
    private readonly StackPanel _rules = new() { Spacing = 4 };
    private readonly TextBox _search = new() { Watermark = T("Name, Album, Stichwort, Kamera", "Name, album, keyword, camera") };
    private readonly ComboBox _rating = new() { MinWidth = 200, ItemsSource = new[] { T("Egal", "Any"), T("ab ★", "★ and up"), T("ab ★★", "★★ and up"), T("ab ★★★", "★★★ and up"), T("ab ★★★★", "★★★★ and up"), "★★★★★" } };
    private readonly ComboBox _flag = new() { MinWidth = 200, ItemsSource = new[] { T("Egal", "Any"), T("Favoriten", "Favorites"), T("Abgelehnte", "Rejected"), T("Ohne Markierung", "Unflagged") } };
    private readonly ComboBox _label = new() { MinWidth = 200 };
    private readonly AutoCompleteBox _keyword = new() { MinimumPrefixLength = 1, FilterMode = AutoCompleteFilterMode.ContainsOrdinal };
    private readonly AutoCompleteBox _camera = new() { MinimumPrefixLength = 1, FilterMode = AutoCompleteFilterMode.ContainsOrdinal };
    private readonly AutoCompleteBox _person = new() { MinimumPrefixLength = 1, FilterMode = AutoCompleteFilterMode.ContainsOrdinal };
    private readonly CalendarDatePicker _from = new() { Width = 180 };
    private readonly CalendarDatePicker _to = new() { Width = 180 };
    private readonly Button _save = Ui.Button("save", T("Speichern", "Save"), "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", T("Zurück", "Back"));
    private readonly Button _delete = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");
    private Guid? _id;

    public CollectionForm()
    {
        AutomationProperties.SetName(_name, T("Name", "Name"));
        AutomationProperties.SetName(_description, T("Beschreibung", "Description"));
        _label.ItemsSource = new[] { T("Egal", "Any") }.Concat(LabelColors.All.Select(LabelColors.Name)).ToList();
        _kind.SelectionChanged += (_, _) => _rules.IsVisible = _kind.SelectedKey == "smart";
        _rules.Children.Add(FormFields.Section(T("Regeln", "Rules")));
        _rules.Children.Add(_fields.Add("Search", T("Enthält", "Contains"), _search));
        _rules.Children.Add(FormFields.Pair(_fields.Add("MinRating", T("Bewertung", "Rating"), _rating), _fields.Add("Flag", T("Markierung", "Flag"), _flag)));
        _rules.Children.Add(FormFields.Pair(_fields.Add("Label", T("Farbe", "Color"), _label), _fields.Add("Keyword", T("Stichwort", "Keyword"), _keyword)));
        _rules.Children.Add(FormFields.Pair(_fields.Add("Camera", T("Kamera", "Camera"), _camera), _fields.Add("Person", T("Person", "Person"), _person)));
        _rules.Children.Add(FormFields.Pair(_fields.Add("TakenFrom", T("Aufgenommen ab", "Taken from"), _from), _fields.Add("TakenTo", T("Aufgenommen bis", "Taken until"), _to)));
        _save.IsDefault = true;
        _save.Click += async (_, _) => await SaveAsync();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (_id is { } id && CollectionService.Find(id) is { } collection && await ConfirmDeleteAsync(this, collection))
            {
                await Run(async () =>
                {
                    await CollectionService.DeleteAsync(id);
                    Closed?.Invoke(null);
                });
            }
        };

        var form = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add("Name", T("Name", "Name"), _name),
                _fields.Add("Description", T("Beschreibung", "Description"), _description),
                _fields.Add("Kind", T("Art", "Kind"), _kind),
                _rules,
            },
        };
        _frame.Body = PageFrame.FormBody(form);
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete));
        Content = _frame;
    }

    /// <summary>Called with the saved collection (null after deleting).</summary>
    public Action<PhotoCollection?>? Closed { get; set; }

    internal TextBox NameBox => _name;

    internal ChoiceCards KindCards => _kind;

    internal ComboBox RatingBox => _rating;

    internal StackPanel RulesPanel => _rules;

    internal Button SaveButton => _save;

    public void Load(Guid? id)
    {
        _id = id;
        _fields.Clear();
        _frame.Message.Hide();
        var collection = id is { } known ? CollectionService.Find(known) : null;
        _frame.TitleText.Text = collection is null ? T("Neue Sammlung", "New collection") : F("Sammlung „{0}“", "Collection “{0}”", collection.Name);
        _frame.Subtitle = collection is null ? "" : F("{0} Fotos", "{0} photos", Formats.Count(CollectionService.CountOf(collection)));
        _name.Text = collection?.Name ?? "";
        _description.Text = collection?.Description ?? "";
        _kind.SelectedKey = collection?.IsSmart == true ? "smart" : "manual";
        _kind.IsEnabled = collection is null;
        var filter = collection?.SmartFilter ?? PhotoFilter.None;
        _search.Text = filter.Search;
        _rating.SelectedIndex = filter.MinRating;
        _flag.SelectedIndex = filter.Flag switch { PhotoFlag.Pick => 1, PhotoFlag.Reject => 2, PhotoFlag.None => 3, _ => 0 };
        _label.SelectedIndex = filter.Label is { } label ? Array.IndexOf(LabelColors.All, label) + 1 : 0;
        _keyword.ItemsSource = CatalogService.Keywords().Select(entry => entry.Keyword).ToList();
        _keyword.Text = filter.Keyword;
        _camera.ItemsSource = CatalogService.Cameras();
        _camera.Text = filter.Camera;
        _person.ItemsSource = PeopleService.Names();
        _person.Text = filter.Person.StartsWith('#') ? "" : filter.Person;
        _from.SelectedDate = filter.TakenFrom?.ToDateTime(TimeOnly.MinValue);
        _to.SelectedDate = filter.TakenTo?.ToDateTime(TimeOnly.MinValue);
        _rules.IsVisible = _kind.SelectedKey == "smart";
        _delete.IsVisible = collection is not null;
        _save.IsEnabled = LibraryService.CanWrite;
    }

    internal static Task<bool> ConfirmDeleteAsync(Control owner, PhotoCollection collection) => ConfirmDialog.AskAsync(Ui.WindowOf(owner), F("„{0}“ löschen?", "Delete “{0}”?", collection.Name),
        T("Nur die Sammlung geht – die Fotos bleiben in ihren Alben.", "Only the collection goes – the photos stay in their albums."), T("Löschen", "Delete"), isDestructive: true);

    private PhotoFilter? Filter() => _kind.SelectedKey != "smart"
        ? null
        : new PhotoFilter
        {
            Search = (_search.Text ?? "").Trim(),
            MinRating = Math.Max(0, _rating.SelectedIndex),
            Flag = _flag.SelectedIndex switch { 1 => PhotoFlag.Pick, 2 => PhotoFlag.Reject, 3 => PhotoFlag.None, _ => null },
            Label = _label.SelectedIndex > 0 ? LabelColors.All[_label.SelectedIndex - 1] : null,
            Keyword = (_keyword.Text ?? "").Trim(),
            Camera = (_camera.Text ?? "").Trim(),
            Person = PeopleService.Clean(_person.Text) ?? "",
            TakenFrom = _from.SelectedDate is { } from ? DateOnly.FromDateTime(from) : null,
            TakenTo = _to.SelectedDate is { } to ? DateOnly.FromDateTime(to) : null,
        };

    private Task SaveAsync() => Run(async () =>
    {
        var collection = await CollectionService.SaveAsync(_id, (_name.Text ?? "").Trim(), (_description.Text ?? "").Trim(), Filter());
        Closed?.Invoke(collection);
    });

    private async Task Run(Func<Task> action)
    {
        _fields.Clear();
        _frame.Message.Hide();
        try
        {
            await action();
        }
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }
        }
    }
}

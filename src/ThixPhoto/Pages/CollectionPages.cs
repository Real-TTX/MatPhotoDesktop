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
/// The collections of the library (Lightroom's collections): a collection holds photos of any album without moving them; a smart collection shows every photo that
/// meets its rules. They are stored in the library (<c>.thixphoto/collections</c>), so every computer sees them.
/// </summary>
public sealed class CollectionsPage : UserControl
{
    private readonly PageFrame _frame = new("Sammlungen", "Fotos aus verschiedenen Alben zusammenstellen, ohne sie zu verschieben – von Hand oder nach Regeln.");
    private readonly EntryList<PhotoCollection> _list;
    private readonly ComboBox _kind;
    private readonly Button _open = Ui.Button("folder-open", "Öffnen", "MatButton.Primary");
    private readonly Button _add = Ui.Button("plus", "Neue Sammlung");
    private readonly Button _edit = Ui.Button("edit", "Bearbeiten");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");

    public CollectionsPage()
    {
        _list = new EntryList<PhotoCollection>("Sammlungen suchen", "Sammlungen", CollectionService.List,
            (collection, search) => EntryList<PhotoCollection>.Has(collection.Name, search) || EntryList<PhotoCollection>.Has(collection.Description, search), collection => collection.Id);
        _kind = _list.Toolbar.AddChoice("Art", ["Alle Arten", "Sammlungen", "Intelligente Sammlungen"], 200);
        var sort = _list.Toolbar.AddChoice("Sortierung", ["Name", "Zuletzt geändert", "Meiste Fotos"], 170);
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
            .AddColumn("Sammlung", "3*", Cell)
            .AddColumn("Art", "180", collection => DataTable<PhotoCollection>.TextCell(collection.IsSmart ? "Intelligent" : "Von Hand", "Mat.TextMuted"))
            .AddColumn("Fotos", "90", collection => DataTable<PhotoCollection>.TextCell(Formats.Count(CollectionService.CountOf(collection))), alignRight: true)
            .AddColumn("Geändert", "150", collection => DataTable<PhotoCollection>.TextCell(Formats.When(collection.UpdateDate), "Mat.TextMuted"));
        _list.Table.EmptyText = "Noch keine Sammlung.";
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
                await Run(() => CollectionService.DeleteAsync(collection.Id), $"„{collection.Name}“ ist gelöscht – die Fotos bleiben in ihren Alben.");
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
    private readonly PageFrame _frame = new("Neue Sammlung");
    private readonly FormFields _fields = new();
    private readonly TextBox _name = new();
    private readonly TextBox _description = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60 };
    private readonly ChoiceCards _kind = new("Art", [
        new CardChoice("manual", "layers", "Sammlung", "Du legst die Fotos selbst hinein – per Ziehen oder „Zu Sammlung …“."),
        new CardChoice("smart", "sparkles", "Intelligente Sammlung", "Zeigt jedes Foto, das den Regeln entspricht – auch künftige."),
    ]);
    private readonly StackPanel _rules = new() { Spacing = 4 };
    private readonly TextBox _search = new() { Watermark = "Name, Album, Stichwort, Kamera" };
    private readonly ComboBox _rating = new() { MinWidth = 200, ItemsSource = new[] { "Egal", "ab ★", "ab ★★", "ab ★★★", "ab ★★★★", "★★★★★" } };
    private readonly ComboBox _flag = new() { MinWidth = 200, ItemsSource = new[] { "Egal", "Favoriten", "Abgelehnte", "Ohne Markierung" } };
    private readonly ComboBox _label = new() { MinWidth = 200 };
    private readonly AutoCompleteBox _keyword = new() { MinimumPrefixLength = 1, FilterMode = AutoCompleteFilterMode.ContainsOrdinal };
    private readonly AutoCompleteBox _camera = new() { MinimumPrefixLength = 1, FilterMode = AutoCompleteFilterMode.ContainsOrdinal };
    private readonly AutoCompleteBox _person = new() { MinimumPrefixLength = 1, FilterMode = AutoCompleteFilterMode.ContainsOrdinal };
    private readonly CalendarDatePicker _from = new() { Width = 180 };
    private readonly CalendarDatePicker _to = new() { Width = 180 };
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");
    private Guid? _id;

    public CollectionForm()
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_description, "Beschreibung");
        _label.ItemsSource = new[] { "Egal" }.Concat(LabelColors.All.Select(LabelColors.Name)).ToList();
        _kind.SelectionChanged += (_, _) => _rules.IsVisible = _kind.SelectedKey == "smart";
        _rules.Children.Add(FormFields.Section("Regeln"));
        _rules.Children.Add(_fields.Add("Search", "Enthält", _search));
        _rules.Children.Add(FormFields.Pair(_fields.Add("MinRating", "Bewertung", _rating), _fields.Add("Flag", "Markierung", _flag)));
        _rules.Children.Add(FormFields.Pair(_fields.Add("Label", "Farbe", _label), _fields.Add("Keyword", "Stichwort", _keyword)));
        _rules.Children.Add(FormFields.Pair(_fields.Add("Camera", "Kamera", _camera), _fields.Add("Person", "Person", _person)));
        _rules.Children.Add(FormFields.Pair(_fields.Add("TakenFrom", "Aufgenommen ab", _from), _fields.Add("TakenTo", "Aufgenommen bis", _to)));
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
                _fields.Add("Name", "Name", _name),
                _fields.Add("Description", "Beschreibung", _description),
                _fields.Add("Kind", "Art", _kind),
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
        _frame.TitleText.Text = collection is null ? "Neue Sammlung" : $"Sammlung „{collection.Name}“";
        _frame.Subtitle = collection is null ? "" : $"{Formats.Count(CollectionService.CountOf(collection))} Fotos";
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

    internal static Task<bool> ConfirmDeleteAsync(Control owner, PhotoCollection collection) => ConfirmDialog.AskAsync(Ui.WindowOf(owner), $"„{collection.Name}“ löschen?",
        "Nur die Sammlung geht – die Fotos bleiben in ihren Alben.", "Löschen", isDestructive: true);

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

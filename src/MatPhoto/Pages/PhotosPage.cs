using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatDesktop;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;
using MatPhoto.Dialogs;

namespace MatPhoto.Pages;

/// <summary>
/// The photos of a view (all, favourites, edited, an album, a collection) as a grid: above it search, filters (stars, flag, colour), the order and the size of the
/// tiles; at its right the panel with the information and the marks of the chosen photos (stars, favourite, colour, keywords, title, description) and the quick
/// develop (presets, copy and paste); below it the actions. Keys as in Lightroom: 0–5 stars, P favourite, X rejected, U neither, 6–9 colours, Enter or D develops,
/// Entf moves to the trash, Ctrl/Cmd+Shift+C/V copies and pastes the development, Ctrl/Cmd+[ and ] turn, Ctrl/Cmd+E exports.
/// </summary>
public sealed class PhotosPage : UserControl
{
    private static string[] SortNames => [T("Neueste zuerst", "Newest first"), T("Älteste zuerst", "Oldest first"), T("Name", "Name"), T("Bewertung", "Rating"), T("Zuletzt geändert", "Last changed")];

    private readonly PageFrame _frame = new(T("Alle Fotos", "All photos"));
    private readonly PhotoGrid _grid = new();
    private readonly ListToolbar _toolbar = new(SearchWatermark);
    private static string SearchWatermark => T("Fotos suchen (Name, Album, Ort, Stichwort, Kamera)", "Search photos (name, album, place, keyword, camera)");
    private static string MeaningWatermark => T("Nach Bedeutung suchen (z. B. baden, Abendlicht)", "Search by meaning (e.g. swimming, evening light)");

    private readonly ToggleButton _aiSearch = new() { Content = new MatIcon { Icon = "sparkles", Size = 18 }, Padding = new Thickness(8, 4) };
    private readonly ComboBox _ratingFilter;
    private readonly ComboBox _flagFilter;
    private readonly ComboBox _labelFilter;
    private readonly ComboBox _personFilter;
    private readonly ComboBox _sort;

    /// <summary>What the entries of the person filter stand for: empty (all), a name, or <c>#&lt;id&gt;</c> of a person without a name.</summary>
    private List<string> _personValues = [""];
    private readonly Slider _size = new() { Minimum = AppSettings.MinThumbnailSize, Maximum = AppSettings.MaxThumbnailSize, Width = 140, VerticalAlignment = VerticalAlignment.Center };
    private readonly ToggleButton _panelToggle = new() { Content = new MatIcon { Icon = "info", Size = 18 }, Padding = new Thickness(8, 4) };
    private readonly Border _panelHost = new() { Width = 320, BorderThickness = new Thickness(1, 0, 0, 0), Margin = new Thickness(16, 0, 0, 0) };
    private readonly ContentControl _gridHost = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock _selectionText = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _reloadTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Button _develop = Ui.Button("sliders", T("Entwickeln", "Develop"), "MatButton.Primary");
    private readonly Button _export = Ui.Button("export", T("Exportieren …", "Export …"));
    private readonly Button _describe = Ui.Button("sparkles", T("Mit KI beschreiben", "Describe with AI"));
    private readonly Button _move = Ui.Button("folder", T("Verschieben nach …", "Move to …"));
    private readonly Button _addToCollection = Ui.Button("layers", T("Zu Sammlung …", "To collection …"));
    private readonly Button _removeFromCollection = Ui.Button("minus", T("Aus Sammlung entfernen", "Remove from collection"));
    private readonly Button _trash = Ui.Button("trash", T("In den Papierkorb", "Move to trash"), "MatButton.Danger");
    private readonly Button _trashRejected = Ui.Button("trash", T("Alle in den Papierkorb", "Move all to trash"), "MatButton.Danger");
    private readonly Button _import = Ui.Button("download", T("Importieren", "Import"), "MatButton.Primary");
    private readonly Button _more = new();

    /// <summary>Above Alle Fotos: how many photos of the import folder (an iPhone's backup) wait to be sorted, and the way there.</summary>
    private readonly InfoBar _waiting = new();
    private readonly CheckBox _hideRejected;
    private readonly InfoPanel _panel;
    private PhotoQuery _query = new() { Scope = PhotoScope.All };
    private bool _isLoading;
    private int _loadVersion;

    /// <summary>The photo the view chooses once it is read again (<see cref="ShowCopy"/>).</summary>
    private long? _toChoose;

    /// <summary>The library the grid's photos are of: their ids mean other photos in another library, so a change of them runs only in this one.</summary>
    private Guid? _shownLibrary;
    private DevelopSettings? _copied;

    /// <summary>
    /// The copy of a development asked for last (it reads the photo's file): a paste waits for it and takes what it read – or, when it could not read it, why
    /// (nothing is pasted then, not even an older copy).
    /// </summary>
    private Task<(DevelopSettings? Settings, string? Failure)> _copying = Task.FromResult<(DevelopSettings?, string?)>((null, null));

    /// <summary>Counts the copies asked for: one that finishes after a newer one was asked for does not count.</summary>
    private int _copyVersion;
    /// <summary>A photo pressed with the left button: a drag of the chosen photos starts after a few pixels.</summary>
    private (Point Start, long Photo)? _dragStart;
    private CancellationTokenSource? _describing;
    private bool _isAiSearch;

    public PhotosPage()
    {
        _panel = new InfoPanel(this);
        // the search by meaning (KI) right beside the search field: a switch with the sparkles
        _toolbar.AddItem(_aiSearch);
        AutomationProperties.SetName(_aiSearch, T("Nach Bedeutung suchen (KI)", "Search by meaning (AI)"));
        ToolTip.SetTip(_aiSearch, T("Nach Bedeutung suchen (KI): „Wasser“ findet auch den Badesee und das Meer. Die KI kennt Titel, Beschreibung und Stichwörter der Fotos.", "Search by meaning (AI): “water” also finds the lake and the sea. The AI knows the photos’ titles, captions and keywords."));
        _aiSearch.IsCheckedChanged += (_, _) =>
        {
            _toolbar.SearchBox.Watermark = _aiSearch.IsChecked == true ? MeaningWatermark : SearchWatermark;
            if (!_isLoading && _toolbar.SearchText.Length > 0)
            {
                _searchTimer.Stop();
                _searchTimer.Start();
            }
        };
        _ratingFilter = _toolbar.AddChoice(T("Bewertung", "Rating"), [T("Alle Bewertungen", "All ratings"), T("ab ★", "★ and up"), T("ab ★★", "★★ and up"), T("ab ★★★", "★★★ and up"), T("ab ★★★★", "★★★★ and up"), "★★★★★"], 150);
        _flagFilter = _toolbar.AddChoice(T("Markierung", "Flag"), [T("Alle Markierungen", "All flags"), T("Favoriten", "Favorites"), T("Abgelehnte", "Rejected"), T("Ohne Markierung", "Unflagged")], 160);
        _labelFilter = _toolbar.AddChoice(T("Farbe", "Color"), [T("Alle Farben", "All colors"), .. LabelColors.All.Select(LabelColors.Name)], 130);
        _personFilter = _toolbar.AddChoice(T("Person", "Person"), [T("Alle Personen", "All people")], 150);
        _sort = _toolbar.AddChoice(T("Sortierung", "Sort"), SortNames, 160);

        // an album or a collection shows its rejected photos dimmed – or not at all (remembered on this computer)
        _hideRejected = _toolbar.AddSwitch(T("Abgelehnte ausblenden", "Hide rejected"));
        _hideRejected.IsChecked = SettingsService.Get().HideRejected;
        ToolTip.SetTip(_hideRejected, T("Abgelehnte Fotos (X) in Alben und Sammlungen nicht zeigen. Unter „Abgelehnt“ stehen sie alle.", "Don’t show rejected photos (X) in albums and collections. “Rejected” lists them all."));
        _hideRejected.IsCheckedChanged += (_, _) =>
        {
            if (!_isLoading)
            {
                SettingsService.Remember(current => current with { HideRejected = _hideRejected.IsChecked == true });
            }
        };
        var sizeIcon = new MatIcon { Icon = "grid", Size = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 6, 0) }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        AutomationProperties.SetName(_size, T("Größe der Vorschaubilder", "Thumbnail size"));
        AutomationProperties.SetName(_panelToggle, T("Informationen", "Info"));
        ToolTip.SetTip(_panelToggle, T("Informationen ein- und ausblenden (I)", "Show or hide info (I)"));
        _toolbar.Changed += (_, _) =>
        {
            if (!_isLoading)
            {
                _searchTimer.Stop();
                _searchTimer.Start();
            }
        };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            Reload();
        };
        _reloadTimer.Tick += (_, _) =>
        {
            _reloadTimer.Stop();
            Reload();
        };

        var settings = SettingsService.Get();
        _size.Value = settings.ThumbnailSize;
        _grid.TileSize = settings.ThumbnailSize;
        _size.ValueChanged += (_, _) =>
        {
            _grid.TileSize = _size.Value;
            if (!_isLoading)
            {
                SettingsService.Remember(current => current with { ThumbnailSize = (int)Math.Round(_size.Value) });
            }
        };
        _panelToggle.IsChecked = settings.IsPanelOpen;
        _panelHost.IsVisible = settings.IsPanelOpen;
        _panelToggle.IsCheckedChanged += (_, _) =>
        {
            _panelHost.IsVisible = _panelToggle.IsChecked == true;
            SettingsService.Remember(current => current with { IsPanelOpen = _panelToggle.IsChecked == true });
        };

        _panelHost.Use(Border.BorderBrushProperty, "Mat.Border");
        _panelHost.Child = new ScrollViewer { Content = _panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(18, 0, 6, 0) };
        _grid.SelectionChanged += (_, _) => OnSelection();
        _grid.Activated += (_, photo) => OpenDevelop(photo);
        _grid.ContextMenu = BuildContextMenu();
        _grid.AddHandler(PointerPressedEvent, (_, e) => _dragStart = e.GetCurrentPoint(_grid).Properties.IsLeftButtonPressed && (e.Source as Visual)?.FindAncestorOfType<PhotoTile>(includeSelf: true) is { } tile
            ? (e.GetPosition(_grid), tile.Photo.Id) : null, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _grid.AddHandler(PointerMovedEvent, OnGridPointerMoved, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _grid.AddHandler(PointerReleasedEvent, (_, _) => _dragStart = null, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        body.Children.Add(new DockPanel { Children = { Ui.Docked(_waiting, Dock.Top), _gridHost } });
        body.Children.Add(Ui.Cell(_panelHost, 0, 1));
        _frame.SetToolbar(_toolbar);
        _frame.Body = body;

        _develop.Click += (_, _) =>
        {
            if (_grid.Current is { } photo)
            {
                OpenDevelop(photo);
            }
        };
        _export.Click += async (_, _) => await ExportAsync();
        _describe.Click += async (_, _) => await DescribeAsync();
        _move.Click += async (_, _) => await MoveAsync();
        _addToCollection.Click += async (_, _) => await AddToCollectionAsync();
        _removeFromCollection.Click += async (_, _) => await RunAsync(() => CollectionService.RemoveAsync(_query.CollectionId, [.. _grid.SelectedIds]), T("Aus der Sammlung entfernt.", "Removed from the collection."));
        _trash.Click += async (_, _) => await TrashAsync();
        ActionBar.SetSeparated(_trash, true);
        _trashRejected.Click += async (_, _) => await TrashRejectedAsync();
        ToolTip.SetTip(_trashRejected, T("Jedes abgelehnte Foto der Bibliothek in den Papierkorb – von dort holst du es zurück, bis er geleert wird.", "Moves every rejected photo of the library to the trash – you can get it back from there until the trash is emptied."));
        _selectionText.Themed("MatText.Muted");
        _frame.SetFooter(new ActionBar { Children = { _develop, _export, _move, _addToCollection, _removeFromCollection, _trash, _trashRejected } }, _selectionText);

        // Alle Fotos: "Importieren" and, quieter, "…" with Abgelehnt and Papierkorb – the pages that belong to all photos
        _import.Click += (_, _) => Ui.MainOf(this)?.ShowImport();
        _import.VerticalAlignment = _more.VerticalAlignment = VerticalAlignment.Center;
        ToolTip.SetTip(_import, F("Fotos von Speicherkarte oder Ordner importieren ({0}+I)", "Import photos from a memory card or a folder ({0}+I)", Ui.CommandKey.Name));
        _more.Content = new MatIcon { Icon = "more-horizontal", Size = 18 };
        _more.Padding = new Thickness(8, 4);
        _more.Themed("MatButton.Icon");
        _more.Click += (_, _) => MoreMenu().ShowAt(_more);
        _frame.AddHeaderButton(new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Children = { sizeIcon, _size } });
        _frame.AddHeaderButton(_panelToggle);
        _frame.AddHeaderButton(_more);
        _frame.AddHeaderButton(_import);

        Content = _frame;
        KeyDown += OnKeyDown;
        Ui.WhileShown(this, Subscribe, Unsubscribe, Reload);
    }

    public PhotoGrid Grid => _grid;

    public PhotoQuery Query => _query;

    internal InfoPanel Panel => _panel;

    internal ListToolbar Toolbar => _toolbar;

    internal Button DescribeButton => _describe;

    internal ToggleButton AiSearch => _aiSearch;

    /// <summary>"Abgelehnte ausblenden" (albums and collections).</summary>
    internal CheckBox HideRejectedSwitch => _hideRejected;

    /// <summary>"Alle in den Papierkorb" (the view Abgelehnt).</summary>
    internal Button TrashRejectedButton => _trashRejected;

    /// <summary>"Importieren" beside the title of Alle Fotos.</summary>
    internal Button ImportButton => _import;

    /// <summary>"…" beside the title: Abgelehnt and Papierkorb of Alle Fotos, what can be done with the album shown.</summary>
    internal Button MoreButton => _more;

    /// <summary>The link back above the title (Abgelehnt: to Alle Fotos; an automatic album: to Entdecken).</summary>
    internal Button BackButton => _frame.BackButton;

    /// <summary>
    /// The menu of "…": Abgelehnt and Papierkorb, each opening its page (Alle Fotos stays the item of the menu); of an album what its menu in the sidebar has
    /// (<see cref="MainWindow.AlbumMenu"/>).
    /// </summary>
    internal MenuFlyout MoreMenu()
    {
        if (_query.Scope == PhotoScope.Album)
        {
            var album = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
            foreach (var entry in Ui.MainOf(this)?.AlbumMenu(_query.AlbumPath) ?? [])
            {
                album.Items.Add(entry);
            }

            return album;
        }

        var rejected = new MenuItem { Header = T("Abgelehnt", "Rejected"), Icon = new MatIcon { Icon = "x-circle", Size = 16 } };
        rejected.Click += (_, _) => Ui.MainOf(this)?.ShowRejected();
        var trash = new MenuItem { Header = T("Papierkorb", "Trash"), Icon = new MatIcon { Icon = "trash", Size = 16 } };
        trash.Click += (_, _) => Ui.MainOf(this)?.ShowTrash();
        return new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight, Items = { rejected, trash } };
    }

    public string TitleText => _frame.TitleText.Text ?? "";

    /// <summary>What the frame says above the photos (null: nothing).</summary>
    internal string? Message => _frame.Message.IsVisible ? _frame.Message.Text : null;

    internal InfoBar MessageLine => _frame.Message;

    /// <summary>"312 Fotos warten auf dich." with "Einsortieren" (tests).</summary>
    internal InfoBar WaitingLine => _waiting;

    /// <summary>Reads the development of a photo for "Entwicklung kopieren" in place of <see cref="DevelopService.GetToCopyAsync"/> (tests: a read that waits or fails).</summary>
    internal static Func<long, Task<DevelopSettings>>? ReadDevelopForTests { get; set; }

    /// <summary>All photos with a person on them (a name, or <c>#&lt;id&gt;</c> of a person without one); the other filters stay.</summary>
    public void ShowPerson(string person)
    {
        _isLoading = true;
        FillPeople(person);
        _isLoading = false;
        Show(PhotoScope.All);
    }

    /// <summary>The entries of the person filter: every named person, the one chosen (also one without a name) kept.</summary>
    private void FillPeople(string chosen)
    {
        var names = PeopleService.Names();
        var values = new List<string> { "" };
        values.AddRange(names);
        if (chosen.Length > 0 && !values.Contains(chosen, StringComparer.CurrentCultureIgnoreCase))
        {
            values.Add(chosen);
        }

        var wasLoading = _isLoading;
        _isLoading = true;
        _personValues = values;
        _personFilter.ItemsSource = values.Select(value => value.Length == 0 ? T("Alle Personen", "All people") : value.StartsWith('#') ? T("Person ohne Namen", "Unnamed person") : value).ToList();
        _personFilter.SelectedIndex = Math.Max(0, values.FindIndex(value => value.Equals(chosen, StringComparison.CurrentCultureIgnoreCase)));
        _personFilter.IsVisible = values.Count > 1;
        _isLoading = wasLoading;
    }

    private string ChosenPerson => _personFilter.SelectedIndex > 0 && _personFilter.SelectedIndex < _personValues.Count ? _personValues[_personFilter.SelectedIndex] : "";

    /// <summary>The photos of an automatic album of Entdecken (a place, a type, a camera, a year); the filters stay, the search starts empty.</summary>
    public void ShowExplore(ExploreScope scope) => Show(PhotoScope.Explore, explore: scope);

    /// <summary>Shows a view of the library (the filters stay, the search starts empty).</summary>
    public void Show(PhotoScope scope, string albumPath = "", Guid collectionId = default, ExploreScope? explore = null)
    {
        _query = new PhotoQuery
        {
            Scope = scope,
            AlbumPath = albumPath,
            IncludeSubAlbums = scope == PhotoScope.Album && AlbumService.Find(albumPath) is null or { PhotoCount: 0 },
            CollectionId = collectionId,
            Explore = scope == PhotoScope.Explore ? explore : null,
            Sort = _query.Sort,
        };
        _isLoading = true;
        _toolbar.SearchBox.Text = "";
        _isLoading = false;
        _grid.ClearSelection();
        Reload();
    }

    /// <summary>
    /// An album moved (<paramref name="from"/> → <paramref name="to"/>): a view of it or of an album inside it shows the same album at its new place, with its
    /// search, filters and chosen photos – also while it waits under the photo view. Returns the album the view shows now, null when it shows none of them.
    /// </summary>
    public string? FollowAlbum(string from, string to)
    {
        if (_query is not { Scope: PhotoScope.Album } query || !Core.Files.LibraryLayout.IsSameOrInside(query.AlbumPath, from))
        {
            return null;
        }

        _query = query with { AlbumPath = to + query.AlbumPath[from.Length..] };
        Reload();
        return _query.AlbumPath;
    }

    /// <summary>A copy came into the library: the view of its album shows and chooses it.</summary>
    internal void ShowCopy(MatPixelCopy copy)
    {
        if (_query.Scope == PhotoScope.Album && (copy.AlbumPath.Equals(_query.AlbumPath, StringComparison.OrdinalIgnoreCase)
                                                 || (_query.IncludeSubAlbums && Core.Files.LibraryLayout.IsSameOrInside(copy.AlbumPath, _query.AlbumPath))))
        {
            _toChoose = copy.PhotoId;
            Reload();
        }
    }

    /// <summary>Reads the view again (after a change of the library; keeps the chosen photos).</summary>
    public void Reload()
    {
        if (LibraryService.Current is not { } open)
        {
            ShowNoLibrary();
            return;
        }

        FillPeople(ChosenPerson);
        var query = _query with { Filter = FilterFromToolbar(), Sort = (PhotoSort)Math.Max(0, _sort.SelectedIndex), HideRejected = _hideRejected.IsChecked == true };
        var version = ++_loadVersion;
        _aiSearch.IsVisible = AiService.CanSearch;

        // the search by meaning (KI): the closest first; the plain search finds the words as they are
        var byMeaning = _aiSearch.IsVisible && _aiSearch.IsChecked == true && query.Filter.Search.Length > 0;
        var library = open.Id;
        var load = Task.Run(async () =>
        {
            // read in the library of now only: when another one opened meanwhile, its reload shows its photos
            IReadOnlyList<PhotoRecord> found = [];
            await LibraryService.RunInAsync(library, async () => found = byMeaning ? await AiService.SearchAsync(query) : CatalogService.Query(query).Items);
            return found;
        });
        _ = load.ContinueWith(task =>
        {
            _ = task.Exception; // observed: a load of a library closed meanwhile ends with LibraryClosedException, never an error
            if (version != _loadVersion)
            {
                return;
            }

            if (task.IsFaulted)
            {
                if (byMeaning && task.Exception?.InnerException is BusinessException failure)
                {
                    Ui.Post(() => ShowMessage(failure.Message, InfoSeverity.Error));
                }

                return;
            }

            Ui.Post(() =>
            {
                _isAiSearch = byMeaning;
                _shownLibrary = library;
                Show(task.Result);
            });
        }, TaskScheduler.Default);
        ShowHeader();
    }

    /// <summary>After a change of marks: the tiles at once, the view (filters!) a moment later.</summary>
    internal void Refresh(IReadOnlyCollection<long> ids)
    {
        _grid.Replace(CatalogService.FindMany(ids));
        _reloadTimer.Stop();
        _reloadTimer.Start();
    }

    internal void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    private void Subscribe()
    {
        LibraryService.Changed += OnLibraryChanged;
        LibraryService.CurrentChanged += OnLibraryChanged;
        AiService.DescribedInBackground += OnDescribedInBackground;
        ImportService.WaitingChanged += OnWaitingChanged;
    }

    private void Unsubscribe()
    {
        LibraryService.Changed -= OnLibraryChanged;
        LibraryService.CurrentChanged -= OnLibraryChanged;
        AiService.DescribedInBackground -= OnDescribedInBackground;
        ImportService.WaitingChanged -= OnWaitingChanged;
    }

    private void OnWaitingChanged(object? sender, EventArgs e) => Ui.Post(ShowWaiting);

    private void ShowWaiting()
    {
        var count = _query.Scope == PhotoScope.All && LibraryService.CanWrite ? ImportService.WaitingCount : 0;
        if (count == 0)
        {
            _waiting.Hide();
            return;
        }

        _waiting.Show(count == 1 ? T("1 Foto wartet auf dich.", "1 photo is waiting for you.") : F("{0} Fotos warten auf dich.", "{0} photos are waiting for you.", Formats.Count(count)), InfoSeverity.Info,
            new InfoAction(T("Einsortieren", "Sort into albums"), "download", () => Ui.MainOf(this)?.ShowImport()));
    }

    private void OnLibraryChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        _reloadTimer.Stop();
        _reloadTimer.Start();
    });

    private PhotoFilter FilterFromToolbar() => new()
    {
        Search = _toolbar.SearchText,
        MinRating = Math.Max(0, _ratingFilter.SelectedIndex),
        Flag = _flagFilter.SelectedIndex switch { 1 => PhotoFlag.Pick, 2 => PhotoFlag.Reject, 3 => PhotoFlag.None, _ => null },
        Label = _labelFilter.SelectedIndex > 0 ? LabelColors.All[_labelFilter.SelectedIndex - 1] : null,
        Person = ChosenPerson,
    };

    private void ShowHeader()
    {
        var (title, subtitle) = _query.Scope switch
        {
            PhotoScope.Favorites => (T("Favoriten", "Favorites"), T("Die Fotos mit dem Herz (P) – in Lightroom „markiert“.", "The photos with the heart (P) – “picked” in Lightroom.")),
            PhotoScope.Edited => (T("Bearbeitet", "Edited"), T("Fotos mit einer Entwicklung, einem Zuschnitt oder einer Drehung.", "Photos with develop settings, a crop or a rotation.")),
            PhotoScope.Rejected => (T("Abgelehnt", "Rejected"), T("Fotos mit dem X (abgelehnt) – keine Erinnerungen, bereit für den Papierkorb.", "Photos with the X (rejected) – not memories, ready for the trash.")),
            PhotoScope.Album => (Core.Files.LibraryLayout.NameOf(_query.AlbumPath), _query.AlbumPath),
            PhotoScope.Explore when _query.Explore is { } explore => (ExploreService.TitleOf(explore), ExploreService.SubtitleOf(explore)),
            PhotoScope.Collection => (CollectionService.Find(_query.CollectionId)?.Name ?? T("Sammlung", "Collection"), CollectionService.Find(_query.CollectionId) is { } collection
                ? collection.Description.Length > 0 ? collection.Description : collection.IsSmart ? T("Intelligente Sammlung: zeigt jedes Foto, das ihren Regeln entspricht.", "Smart collection: shows every photo that matches its rules.") : T("Sammlung", "Collection")
                : ""),
            _ => (T("Alle Fotos", "All photos"), LibraryService.Current?.Name ?? ""),
        };
        _frame.TitleText.Text = title;
        _frame.Subtitle = subtitle;
        _removeFromCollection.IsVisible = _query.Scope == PhotoScope.Collection && CollectionService.Find(_query.CollectionId) is { IsSmart: false };
        _hideRejected.IsVisible = _query.Scope is PhotoScope.Album or PhotoScope.Collection;

        // Importieren and "…" (Abgelehnt, Papierkorb) on Alle Fotos, "…" of an album that can be changed; the view Abgelehnt and an automatic album of Entdecken
        // lead back to their page
        _import.IsVisible = _query.Scope == PhotoScope.All;
        _more.IsVisible = _import.IsVisible || (_query.Scope == PhotoScope.Album && AlbumService.CanChange(_query.AlbumPath));
        var more = _import.IsVisible ? T("Weitere Ansichten", "More views") : T("Album ändern", "Change album");
        AutomationProperties.SetName(_more, more);
        ToolTip.SetTip(_more, _import.IsVisible ? T("Abgelehnt, Papierkorb", "Rejected, trash") : more);
        ShowWaiting();
        switch (_query.Scope)
        {
            case PhotoScope.Rejected:
                _frame.SetBack(T("Alle Fotos", "All photos"), () => Ui.MainOf(this)?.ShowPhotos(PhotoScope.All));
                break;
            case PhotoScope.Explore:
                _frame.SetBack(T("Entdecken", "Explore"), () => Ui.MainOf(this)?.GoBack());
                break;
            default:
                _frame.SetBack(null);
                break;
        }
    }

    private void Show(IReadOnlyList<PhotoRecord> photos)
    {
        ShowHeader();
        _frame.ShowTools(true);
        _panelHost.IsVisible = _panelToggle.IsChecked == true;
        if (photos.Count == 0)
        {
            var filtered = !FilterFromToolbar().IsEmpty;
            Button? action = null;
            if (!filtered && _query.Scope is PhotoScope.All or PhotoScope.Album && LibraryService.CanWrite)
            {
                action = Ui.Button("download", T("Fotos importieren", "Import photos"), "MatButton.Primary");
                action.Click += (_, _) => Ui.MainOf(this)?.ShowImport();
            }

            _gridHost.Content = new EmptyState(_query.Scope switch { PhotoScope.Explore => "compass", PhotoScope.Rejected => "x-circle", _ => "image" },
                filtered ? T("Keine Treffer", "No matches") : _query.Scope switch
                {
                    PhotoScope.Explore => T("Hier ist nichts", "Nothing here"),
                    PhotoScope.Rejected => T("Nichts abgelehnt", "Nothing rejected"),
                    _ => T("Hier sind noch keine Fotos", "No photos here yet"),
                },
                filtered ? _isAiSearch
                    ? T("Kein Foto passt zur Suche nach Bedeutung. Die KI kennt nur Fotos mit Titel, Beschreibung oder Stichwörtern – „Mit KI beschreiben“ schreibt sie.", "No photo matches the search by meaning. The AI only knows photos with a title, caption or keywords – “Describe with AI” writes them.")
                    : T("Kein Foto passt zur Suche und den Filtern.", "No photo matches the search and the filters.") : _query.Scope switch
                {
                    PhotoScope.Favorites => T("Markiere Fotos mit dem Herz (Taste P), dann stehen sie hier.", "Mark photos with the heart (key P) and they show up here."),
                    PhotoScope.Edited => T("Entwickelte Fotos stehen hier.", "Developed photos show up here."),
                    PhotoScope.Rejected => T("Lehne ein Foto ab, das du nicht behalten willst (Taste X) – dann steht es hier und nicht mehr bei deinen Erinnerungen.", "Reject a photo you don’t want to keep (key X) – it then shows up here and no longer among your memories."),
                    PhotoScope.Collection => T("Ziehe Fotos auf die Sammlung in der Seitenleiste oder nutze „Zu Sammlung …“.", "Drag photos onto the collection in the sidebar or use “To collection …”."),
                    PhotoScope.Explore => T("Kein Foto der Bibliothek gehört hierher.", "No photo of the library belongs here."),
                    _ => T("Importiere Fotos von einer Speicherkarte oder einem Ordner – oder lege sie in den Ordner der Bibliothek.", "Import photos from a card or a folder – or put them into the library’s folder."),
                }, action);
            _grid.SetPhotos([]);
        }
        else
        {
            // rejected photos show dimmed among the others, as they are where only they show (Abgelehnt, the filter "Abgelehnte")
            _gridHost.Content = _grid;
            _grid.DimsRejected = _query.Scope != PhotoScope.Rejected && FilterFromToolbar().Flag != PhotoFlag.Reject;
            _grid.SetPhotos(photos);
            if (_toChoose is { } copy)
            {
                _grid.Select(copy);
            }
        }

        _toChoose = null;
        var first = photos.Count > 0 ? photos.Min(photo => photo.TakenDate) : (DateTime?)null;
        var last = photos.Count > 0 ? photos.Max(photo => photo.TakenDate) : (DateTime?)null;
        if (_query.Scope == PhotoScope.All && first is { } from && last is { } to)
        {
            _frame.Subtitle = F("{0} · {1} Fotos · {2}–{3}", "{0} · {1} photos · {2}–{3}", LibraryService.Current?.Name, Formats.Count(photos.Count), from.Year, to.Year);
        }

        OnSelection();
    }

    private void ShowNoLibrary()
    {
        _shownLibrary = null;
        _frame.TitleText.Text = T("Willkommen bei MatPhoto", "Welcome to MatPhoto");
        _frame.SetBack(null);
        _frame.Subtitle = "";

        // nothing to search, filter or act on yet: only the way to a library
        _frame.ShowTools(false);
        _waiting.Hide();
        _panelHost.IsVisible = false;
        var create = Ui.Button("plus", T("Bibliothek anlegen", "Create library"), "MatButton.Primary");
        create.Click += (_, _) => Ui.MainOf(this)?.ShowLibraryForm(null);
        _gridHost.Content = new EmptyState("image", T("Noch keine Bibliothek", "No library yet"),
            T("Eine Bibliothek ist ein Ordner mit Fotos – auf diesem Computer, auf der NAS (dann sehen alle Computer dieselbe Bibliothek) oder auf einem MatPhoto-Server. Die Alben sind Ordner, die du auch ohne diese App lesen kannst.", "A library is a folder of photos – on this computer, on the NAS (then every computer sees the same library) or on a MatPhoto server. The albums are folders you can read without this app too."),
            create);
        _grid.SetPhotos([]);
        OnSelection();
    }

    private void OnSelection()
    {
        var count = _grid.SelectedIds.Count;
        var canWrite = LibraryService.CanWrite;
        _selectionText.Text = _grid.Photos.Count == 0 ? "" : count == 0 ? F("{0} Fotos", "{0} photos", Formats.Count(_grid.Photos.Count)) : F("{0} von {1} ausgewählt", "{0} of {1} selected", Formats.Count(count), Formats.Count(_grid.Photos.Count));
        _develop.IsEnabled = _grid.Current is not null;
        _export.IsEnabled = count > 0;
        _describe.IsVisible = AiService.CanDescribe || _describing is not null;
        _describe.IsEnabled = _describing is not null || (count > 0 && canWrite);
        _addToCollection.IsEnabled = _removeFromCollection.IsEnabled = count > 0 && canWrite;
        _move.IsEnabled = count > 0 && canWrite && !IsMoving;
        _trash.IsEnabled = count > 0 && canWrite && !AccessPolicy.IsDeleteDisabled && !IsMoving;

        // "Alle in den Papierkorb" of the view Abgelehnt (not in a library that is only read)
        _trashRejected.IsVisible = _query.Scope == PhotoScope.Rejected && canWrite && !AccessPolicy.IsDeleteDisabled;
        _trashRejected.IsEnabled = _grid.Photos.Count > 0;
        _panel.Show(_grid.SelectedPhotos, _grid.Current);
    }

    private bool IsMoving => Ui.MainOf(this)?.IsChangingAlbums == true;

    /// <summary>A move of photos began or ended: "Verschieben nach …" and "In den Papierkorb" wait for it.</summary>
    internal void UpdateActions() => OnSelection();

    /// <summary>A photo opens in the photo view, a video in the video view (it says there when this computer cannot play it); both step through every item.</summary>
    private void OpenDevelop(PhotoRecord photo) => Ui.MainOf(this)?.ShowDevelop(photo.Id, [.. _grid.Photos]);

    // ---------------------------------------------------------------------------------------------------------------- actions

    /// <summary>
    /// Runs a change of the business layer in the library the grid shows (never in another one opened meanwhile: the ids of its photos mean other photos
    /// there – <see cref="LibraryService.RunInAsync"/>); its error shows above the grid.
    /// </summary>
    internal async Task RunAsync(Func<Task> action, string? success = null)
    {
        _frame.Message.Hide();
        var ids = _grid.SelectedIds.ToList();
        var library = _shownLibrary;
        try
        {
            await (library is { } shown ? LibraryService.RunInAsync(shown, action) : action());
            if (success is not null)
            {
                ShowMessage(success, InfoSeverity.Success);
            }
        }
        catch (LibraryClosedException)
        {
            // another library was opened: the grid follows it, nothing of this change went there
            return;
        }
        catch (BusinessException exception)
        {
            ShowMessage(exception.Message, InfoSeverity.Error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Core.Platform.StorageException)
        {
            ShowMessage(F("Das ging nicht: {0}", "That didn’t work: {0}", exception.Message), InfoSeverity.Error);
        }

        Refresh(ids);
    }

    /// <summary>
    /// A move or a trash of photos: the message says how many went and, when some stayed, which and why – those stay chosen, so they can be tried again.
    /// <paramref name="done"/>: the sentence for a number of photos, without its period.
    /// </summary>
    private async Task RunChangeAsync(Func<Task<PhotoChange>> action, Func<int, string> done)
    {
        PhotoChange? change = null;
        await RunAsync(async () => change = await action());
        Reload();
        if (change is { Done: > 0 } or { Failed.Count: > 0 })
        {
            ShowMessage(ChangeText(change, done), change.Failed.Count > 0 || change.Note is not null ? InfoSeverity.Warning : InfoSeverity.Success);
        }
    }

    /// <summary>"12 Fotos nach „Harz“ verschoben, 2 nicht: IMG_2041.JPG ist in einem anderen Programm geöffnet."</summary>
    internal static string ChangeText(PhotoChange change, Func<int, string> done) =>
        done(change.Done) + (change.Failed.Count > 0 ? F(", {0} nicht: {1}.", ", {0} not: {1}.", Formats.Count(change.Failed.Count), change.Reasons)
            : change.IsStopped ? T(" – der Rest blieb, wo er war.", " – the rest stayed where it was.")
            : change.Note is { } note ? F(" – {0}.", " – {0}.", note) : ".");

    /// <summary>A change of the people of the photo (the info panel): the message says what it did, or why not.</summary>
    internal async Task RunPeopleAsync(Func<Task> change, string done)
    {
        try
        {
            await change();
            ShowMessage(done, InfoSeverity.Success);
        }
        catch (BusinessException ex)
        {
            ShowMessage(ex.Message, InfoSeverity.Error);
        }

        Refresh(_grid.SelectedIds.ToList());
    }

    internal Task ChangeMarksAsync(Func<IReadOnlyCollection<long>, Task> change)
    {
        var ids = _grid.SelectedIds.ToList();
        return ids.Count == 0 ? Task.CompletedTask : RunAsync(() => change(ids));
    }

    /// <summary>
    /// The AI describes the chosen photos (title, description, keywords into their XMP); the button (in the panel, under the texts it writes, and in the context
    /// menu) stops it meanwhile.
    /// </summary>
    private async Task DescribeAsync()
    {
        if (_describing is not null)
        {
            await _describing.CancelAsync();
            return;
        }

        var ids = _grid.SelectedIds.ToList();
        if (ids.Count == 0 || _shownLibrary is not { } library)
        {
            return;
        }

        _describing = new CancellationTokenSource();
        _describe.Content = new IconLabel { Icon = "x", Text = T("Beschreiben abbrechen", "Stop describing") };
        _frame.Message.Hide();
        var progress = new Progress<WorkProgress>(step =>
        {
            if (_describing is not null && step.Done < step.Total)
            {
                ShowMessage(F("Die KI beschreibt Foto {0} von {1}: {2} …", "The AI is describing photo {0} of {1}: {2} …", step.Done + 1, step.Total, step.Current), InfoSeverity.Info);
            }
        });
        try
        {
            AiDescribeResult? result = null;
            var token = _describing.Token;
            await LibraryService.RunInAsync(library, async () => result = await AiService.DescribeAsync(ids, progress, token));
            ShowMessage(DescribedText(result!), result!.Failed > 0 ? InfoSeverity.Warning : InfoSeverity.Success);
        }
        catch (LibraryClosedException)
        {
            // another library was opened: what the AI answered afterwards went nowhere
            _frame.Message.Hide();
        }
        catch (OperationCanceledException)
        {
            ShowMessage(T("Abgebrochen – was die KI schon beschrieben hat, bleibt.", "Stopped – what the AI has already described stays."), InfoSeverity.Info);
        }
        catch (BusinessException exception)
        {
            ShowMessage(exception.Message, InfoSeverity.Error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Core.Platform.StorageException)
        {
            ShowMessage(F("Das ging nicht: {0}", "That didn’t work: {0}", exception.Message), InfoSeverity.Error);
        }
        finally
        {
            _describing.Dispose();
            _describing = null;
            _describe.Content = new IconLabel { Icon = "sparkles", Text = T("Mit KI beschreiben", "Describe with AI") };
            Refresh(ids);
            OnSelection();
        }
    }

    internal static string DescribedText(AiDescribeResult result)
    {
        var text = result.Described == 1 ? T("Die KI hat 1 Foto beschrieben", "The AI described 1 photo") : F("Die KI hat {0} Fotos beschrieben", "The AI described {0} photos", Formats.Count(result.Described));
        if (result.Skipped > 0)
        {
            text += result.Skipped == 1 ? T(", 1 Video übersprungen", ", skipped 1 video") : F(", {0} Videos übersprungen", ", skipped {0} videos", result.Skipped);
        }

        return result.Failed > 0 ? F("{0}, {1} nicht: {2}", "{0}, {1} not: {2}", text, result.Failed, string.Join(" · ", result.Errors.Take(2))) : text + ".";
    }

    private void OnDescribedInBackground(object? sender, AiDescribeResult result) => Ui.Post(() =>
    {
        ShowMessage(DescribedText(result) + T(" (nach dem Import)", " (after the import)"), result.Failed > 0 ? InfoSeverity.Warning : InfoSeverity.Success);
        _reloadTimer.Stop();
        _reloadTimer.Start();
    });

    private async Task ExportAsync()
    {
        if (_grid.SelectedIds.Count > 0 && Ui.WindowOf(this) is { } window)
        {
            await ExportDialog.ShowAsync(window, [.. _grid.SelectedPhotos.Select(photo => photo.Id)]);
        }
    }

    /// <summary>
    /// "Verschieben nach …": the albums used last, those of the days of the photos, then all, newest first – and a new one, named by what is typed (without a
    /// name: its form).
    /// </summary>
    private async Task MoveAsync()
    {
        if (_grid.SelectedIds.Count == 0 || IsMoving || _shownLibrary is not { } library || Ui.MainOf(this) is not { } window)
        {
            return;
        }

        IReadOnlyList<long> ids = [.. _grid.SelectedIds];
        var choices = AlbumService.ChoicesFor(ids);
        var entries = choices.Select(choice => AlbumsPage.EntryOf(choice.Album, choice.Group switch
        {
            AlbumChoiceGroup.Recent => T("Zuletzt verwendet", "Used last"),
            AlbumChoiceGroup.SameDays => T("Von denselben Tagen", "From the same days"),
            _ => T("Alle Alben", "All albums"),
        })).ToList();
        var date = AlbumService.SuggestFor(ids).Date;
        ChoiceEntry New(string name) => new(NewAlbumKey + name, "plus", name.Length == 0 ? T("Neues Album …", "New album …") : F("Neues Album „{0}“", "New album “{0}”", name),
            name.Length == 0 ? "" : AlbumService.PlannedPath(null, date, name, null));
        var chosen = await ChooseDialog.ShowAsync(window, ids.Count == 1 ? T("1 Foto verschieben nach …", "Move 1 photo to …") : F("{0} Fotos verschieben nach …", "Move {0} photos to …", Formats.Count(ids.Count)),
            T("Verschieben", "Move"), entries, choices.FirstOrDefault(choice => choice.Group != AlbumChoiceGroup.All)?.Album.Path ?? "", New);
        if (chosen is null)
        {
            return;
        }

        if (!chosen.StartsWith(NewAlbumKey, StringComparison.Ordinal))
        {
            await window.MovePhotosAsync(library, ids, chosen);
        }
        else if (chosen[NewAlbumKey.Length..] is { Length: > 0 } name)
        {
            await window.CreateAlbumFromPickerAsync(library, ids, date, name);
        }
        else
        {
            window.ShowNewAlbumForm(library, ids);
        }
    }

    /// <summary>The key of the new album in the chooser (no path of an album has a line break), followed by its name.</summary>
    internal const string NewAlbumKey = "\n";

    /// <summary>Photos of the grid into an album (a drop in the menu).</summary>
    internal async Task MoveToAsync(IReadOnlyList<long> ids, string albumPath)
    {
        if (_shownLibrary is { } library && Ui.MainOf(this) is { } window)
        {
            await window.MovePhotosAsync(library, ids, albumPath);
        }
    }

    /// <summary>"Neues Album aus Auswahl", photos dropped on "Alben".</summary>
    internal void NewAlbumFrom(IReadOnlyList<long> ids)
    {
        if (ids.Count > 0 && !IsMoving && _shownLibrary is { } library)
        {
            Ui.MainOf(this)?.ShowNewAlbumForm(library, ids);
        }
    }

    private async Task AddToCollectionAsync()
    {
        var entries = CollectionService.List().Where(collection => !collection.IsSmart)
            .Select(collection => new ChoiceEntry(collection.Id.ToString("D"), "layers", collection.Name, F("{0} Fotos", "{0} photos", Formats.Count(collection.Items.Count)))).ToList();
        if (entries.Count == 0)
        {
            ShowMessage(T("Es gibt noch keine Sammlung – lege eine mit + neben „Sammlungen“ an.", "There is no collection yet – create one with + next to “Collections”."), InfoSeverity.Info);
            return;
        }

        if (await ChooseDialog.ShowAsync(Ui.WindowOf(this), T("Zu welcher Sammlung?", "To which collection?"), T("Hinzufügen", "Add"), entries) is { } key && Guid.TryParse(key, out var id))
        {
            await RunAsync(() => CollectionService.AddAsync(id, [.. _grid.SelectedIds]), F("Zu „{0}“ hinzugefügt.", "Added to “{0}”.", CollectionService.Find(id)?.Name));
        }
    }

    private async Task TrashAsync()
    {
        var count = _grid.SelectedIds.Count;
        if (count == 0 || IsMoving || !await ConfirmDialog.AskAsync(Ui.WindowOf(this), count == 1 ? T("Foto in den Papierkorb?", "Move photo to trash?") : F("{0} Fotos in den Papierkorb?", "Move {0} photos to trash?", count),
                T("Die Dateien kommen in den Papierkorb der Bibliothek (Ordner .thixphoto/trash) – von dort holst du sie zurück, bis er geleert wird. Andere Computer sehen das sofort.", "The files go into the library’s trash (folder .thixphoto/trash) – you can get them back from there until it is emptied. Other computers see it right away."),
                T("In den Papierkorb", "Move to trash"), isDestructive: true))
        {
            return;
        }

        await RunChangeAsync(() => TrashService.TrashPhotosAsync([.. _grid.SelectedIds]), TrashedText);
    }

    private static string TrashedText(int count) =>
        count == 1 ? T("1 Foto ist im Papierkorb", "1 photo is in the trash") : F("{0} Fotos sind im Papierkorb", "{0} photos are in the trash", Formats.Count(count));

    /// <summary>"Alle in den Papierkorb" of the view Abgelehnt: asks first, then every rejected photo of the library goes into its trash.</summary>
    private async Task TrashRejectedAsync()
    {
        var count = CatalogService.Count(PhotoScope.Rejected);
        if (count == 0 || !await ConfirmDialog.AskAsync(Ui.WindowOf(this), count == 1 ? T("Das abgelehnte Foto in den Papierkorb?", "Move the rejected photo to trash?") : F("Alle {0} abgelehnten Fotos in den Papierkorb?", "Move all {0} rejected photos to trash?", count),
                T("Die Dateien kommen in den Papierkorb der Bibliothek – von dort holst du sie zurück, bis er geleert wird. Andere Computer sehen das sofort.", "The files go into the library’s trash – you can get them back from there until it is emptied. Other computers see it right away."),
                T("Alle in den Papierkorb", "Move all to trash"), isDestructive: true))
        {
            return;
        }

        await RunChangeAsync(() => TrashService.TrashRejectedAsync(), TrashedText);
    }

    /// <summary>"Entwicklung kopieren": reads the development of the current photo (a moment on a share); the copy asked for last is the one that counts.</summary>
    internal void CopyDevelop()
    {
        if (_grid.Current is { } photo)
        {
            _copying = CopyDevelopAsync(photo, ++_copyVersion);
        }
    }

    /// <summary>
    /// The development of the photo as its file (or MatPhoto) has it, or why it cannot be read or copied; it becomes the copied one only while no newer copy was
    /// asked for – one that cannot be read leaves nothing copied, so no paste takes an older copy instead. MatPhoto must confirm it: a MatPhoto that cannot be
    /// reached, or that cannot read the photo's development now, copies nothing (<see cref="DevelopService.GetToCopyAsync"/>).
    /// </summary>
    private async Task<(DevelopSettings? Settings, string? Failure)> CopyDevelopAsync(PhotoRecord photo, int version)
    {
        DevelopSettings copied;
        try
        {
            // the file's development (the index may not know all of it yet after an update)
            copied = await (ReadDevelopForTests?.Invoke(photo.Id) ?? DevelopService.GetToCopyAsync(photo.Id));
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException or Core.Platform.StorageException)
        {
            // why nothing was copied: a refusal says it in its own words, an error of the place after what failed
            var failure = exception is BusinessException ? exception.Message : F("Die Entwicklung konnte nicht gelesen werden: {0}", "The develop settings could not be read: {0}", exception.Message);
            if (version == _copyVersion)
            {
                _copied = null;
                ShowMessage(failure, InfoSeverity.Error);
                _panel.Show(_grid.SelectedPhotos, _grid.Current);
            }

            return (null, failure);
        }

        if (version == _copyVersion)
        {
            _copied = copied;
            ShowMessage(T("Die Entwicklung ist kopiert (ohne Zuschnitt und Drehung) – mit Strg+Umschalt+V auf andere Fotos übertragen.", "The develop settings are copied (without crop and rotation) – paste them onto other photos with Ctrl+Shift+V."), InfoSeverity.Info);
            _panel.Show(_grid.SelectedPhotos, _grid.Current);
        }

        return (copied, null);
    }

    internal bool HasCopiedDevelop => _copied is not null;

    /// <summary>
    /// "Entwicklung einfügen" on the chosen photos: the development copied last – while that copy still reads its file, the paste says so and waits for it.
    /// When that copy could not read it, the paste says so and pastes nothing (whether it failed before or while the paste waited).
    /// </summary>
    internal async Task PasteDevelopAsync()
    {
        var ids = _grid.SelectedIds.ToList();
        if (ids.Count == 0)
        {
            return;
        }

        var library = LibraryService.Current?.Id;
        var copying = _copying;
        if (!copying.IsCompleted)
        {
            ShowMessage(T("Die kopierte Entwicklung wird noch gelesen – sie wird gleich eingefügt …", "The copied develop settings are still being read – they’ll be pasted in a moment …"), InfoSeverity.Info);
        }

        var (copied, failure) = await copying;
        if (failure is not null)
        {
            ShowMessage(F("Nichts eingefügt. {0}", "Nothing pasted. {0}", failure), InfoSeverity.Error);
            return;
        }

        if (copied is null)
        {
            // nothing copied
            return;
        }

        if (LibraryService.Current?.Id != library)
        {
            // the chosen photos are ids of the library of then: nothing goes onto the photos of another one
            _frame.Message.Hide();
            return;
        }

        await RunAsync(() => DevelopService.PasteAsync(ids, copied));
    }

    private ContextMenu BuildContextMenu()
    {
        MenuItem Item(string text, string icon, Action action, string? key = null)
        {
            var item = new MenuItem { Header = text, Icon = new MatIcon { Icon = icon, Size = 16 }, InputGesture = key is null ? null : KeyGesture.Parse(key) };
            item.Click += (_, _) => action();
            return item;
        }

        var command = OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";
        var menu = new ContextMenu();
        menu.Items.Add(Item(T("Entwickeln", "Develop"), "sliders", () =>
        {
            if (_grid.Current is { } photo)
            {
                OpenDevelop(photo);
            }
        }, "Enter"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(T("Favorit", "Favorite"), "heart", () => _ = ChangeMarksAsync(ids => CatalogService.SetFlagAsync(ids, PhotoFlag.Pick)), "P"));
        menu.Items.Add(Item(T("Ablehnen", "Reject"), "x-circle", () => _ = ChangeMarksAsync(ids => CatalogService.SetFlagAsync(ids, PhotoFlag.Reject)), "X"));
        menu.Items.Add(Item(T("Markierung aufheben", "Remove flag"), "circle", () => _ = ChangeMarksAsync(ids => CatalogService.SetFlagAsync(ids, PhotoFlag.None)), "U"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(T("Entwicklung kopieren", "Copy develop settings"), "copy", CopyDevelop, $"{command}+Shift+C"));
        menu.Items.Add(Item(T("Entwicklung einfügen", "Paste develop settings"), "paste", () => _ = PasteDevelopAsync(), $"{command}+Shift+V"));
        menu.Items.Add(Item(T("Entwicklung zurücksetzen", "Reset develop settings"), "restore", () => _ = ChangeMarksAsync(ids => DevelopService.ResetAsync(ids))));
        var turnLeft = Item(T("Nach links drehen", "Rotate left"), Ui.TurnIconName, () => _ = ChangeMarksAsync(ids => DevelopService.RotateAsync(ids, -1)), $"{command}+Left");
        var turnRight = Item(T("Nach rechts drehen", "Rotate right"), Ui.TurnIconName, () => _ = ChangeMarksAsync(ids => DevelopService.RotateAsync(ids, 1)), $"{command}+Right");
        turnLeft.Icon = Ui.TurnIcon(right: false, 16);
        menu.Items.Add(turnLeft);
        menu.Items.Add(turnRight);
        menu.Items.Add(new Separator());
        var describe = Item(T("Mit KI beschreiben", "Describe with AI"), "sparkles", () => _ = DescribeAsync());
        menu.Items.Add(describe);
        menu.Items.Add(Item(T("Exportieren …", "Export …"), "export", () => _ = ExportAsync(), $"{command}+E"));
        var openInMatPixel = Item(T("In MatPixel öffnen", "Open in MatPixel"), "palette", OpenInMatPixel);
        menu.Items.Add(openInMatPixel);
        menu.Items.Add(Item(T("Verschieben nach …", "Move to …"), "folder", () => _ = MoveAsync()));
        menu.Items.Add(Item(T("Neues Album aus Auswahl", "New album from selection"), "plus", () => NewAlbumFrom([.. _grid.SelectedIds])));
        menu.Items.Add(Item(T("Zu Sammlung hinzufügen …", "Add to collection …"), "layers", () => _ = AddToCollectionAsync()));
        menu.Items.Add(Item(T("Im Ordner zeigen", "Show in folder"), "folder-open", ShowInFolder));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(T("In den Papierkorb", "Move to trash"), "trash", () => _ = TrashAsync(), "Delete"));
        menu.Opening += (_, _) =>
        {
            var canWrite = LibraryService.CanWrite && _grid.SelectedIds.Count > 0;
            foreach (var item in menu.Items.OfType<MenuItem>())
            {
                item.IsEnabled = _grid.SelectedIds.Count > 0 && (canWrite || item.Header is string header && (header == T("Exportieren …", "Export …") || header == T("Im Ordner zeigen", "Show in folder") || header == T("Entwicklung kopieren", "Copy develop settings")));
            }

            openInMatPixel.IsVisible = _grid.SelectedPhotos.Any(MatPixelService.CanOpen);
            describe.IsVisible = AiService.CanDescribe;
            describe.IsEnabled = describe.IsEnabled && _describing is null;
        };
        return menu;
    }

    /// <summary>Each chosen photo in MatPixel; the videos among them stay out of it.</summary>
    private void OpenInMatPixel()
    {
        if (_shownLibrary is { } library)
        {
            _ = Ui.MainOf(this)?.OpenInMatPixelAsync(library, [.. _grid.SelectedPhotos.Where(MatPixelService.CanOpen).Select(photo => photo.Id)]);
        }
    }

    private void ShowInFolder()
    {
        if (_grid.Current is { } photo && LibraryService.CurrentRoot is { } root)
        {
            var path = Path.Combine(root, photo.Path.Replace('/', Path.DirectorySeparatorChar));
            Ui.OpenExternal(Path.GetDirectoryName(path) ?? root);
        }
    }

    private async void OnGridPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStart is not { } press || !_grid.SelectedIds.Contains(press.Photo) || !LibraryService.CanWrite || TopLevel.GetTopLevel(this) is not { } window)
        {
            return;
        }

        var position = e.GetPosition(_grid);
        if (Math.Abs(position.X - press.Start.X) < 8 && Math.Abs(position.Y - press.Start.Y) < 8)
        {
            return;
        }

        _dragStart = null;
        _grid.KeepSelection();
        var ids = _grid.SelectedIds.ToList();
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(PhotoSidebar.PhotoIdsFormat, string.Join(',', ids)));
        using var badge = new DragBadge(window, ids.Count == 1 ? T("1 Foto", "1 photo") : F("{0} Fotos", "{0} photos", Formats.Count(ids.Count)), e.GetPosition(window));
        LastDrag = (ids, badge.Text);
        await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move | DragDropEffects.Copy);
    }

    /// <summary>Tests: the photos of the last drag and what it said it carries.</summary>
    internal (IReadOnlyList<long> Ids, string Text)? LastDrag { get; private set; }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox || _grid.Photos.Count == 0)
        {
            return;
        }

        var command = e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        // Ctrl/Cmd+← → turn the chosen photos, as in the photo view ([ ] of an English keyboard too); AltGr (Ctrl+Alt) types characters on a German keyboard –
        // AltGr+ß is a backslash – and never turns a photo
        var turns = command && !e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        Func<IReadOnlyCollection<long>, Task>? change = e.Key switch
        {
            >= Key.D0 and <= Key.D5 when !command => ids => CatalogService.SetRatingAsync(ids, e.Key - Key.D0),
            >= Key.NumPad0 and <= Key.NumPad5 when !command => ids => CatalogService.SetRatingAsync(ids, e.Key - Key.NumPad0),
            Key.D6 when !command => ids => CatalogService.SetLabelAsync(ids, ColorLabel.Red),
            Key.D7 when !command => ids => CatalogService.SetLabelAsync(ids, ColorLabel.Yellow),
            Key.D8 when !command => ids => CatalogService.SetLabelAsync(ids, ColorLabel.Green),
            Key.D9 when !command => ids => CatalogService.SetLabelAsync(ids, ColorLabel.Blue),
            Key.P when !command => ids => CatalogService.SetFlagAsync(ids, PhotoFlag.Pick),
            Key.X when !command => ids => CatalogService.SetFlagAsync(ids, PhotoFlag.Reject),
            Key.U when !command => ids => CatalogService.SetFlagAsync(ids, PhotoFlag.None),
            Key.Left or Key.OemOpenBrackets when turns => ids => DevelopService.RotateAsync(ids, -1),
            Key.Right or Key.OemCloseBrackets when turns => ids => DevelopService.RotateAsync(ids, 1),
            _ => null,
        };
        if (change is not null)
        {
            e.Handled = true;
            if (LibraryService.CanWrite)
            {
                _ = ChangeMarksAsync(change);
            }

            return;
        }

        switch (e.Key)
        {
            case Key.D when !command && _grid.Current is { } photo:
                e.Handled = true;
                OpenDevelop(photo);
                break;
            case Key.I when !command:
                e.Handled = true;
                _panelToggle.IsChecked = _panelToggle.IsChecked != true;
                break;
            case Key.C when command && shift:
                e.Handled = true;
                CopyDevelop();
                break;
            case Key.V when command && shift && LibraryService.CanWrite:
                e.Handled = true;
                _ = PasteDevelopAsync();
                break;
            case Key.E when command:
                e.Handled = true;
                _ = ExportAsync();
                break;
            case Key.Delete or Key.Back when _trash.IsEnabled:
                e.Handled = true;
                _ = TrashAsync();
                break;
        }
    }
}

/// <summary>
/// The panel at the right of the grid: what the current photo is (name, date, camera, exposure, place, album), the marks of the chosen photos (a change applies to
/// all of them), the keywords, title and description, and the quick develop (a preset, copy and paste, reset).
/// </summary>
internal sealed class InfoPanel : StackPanel
{
    private readonly PhotosPage _page;
    private readonly Image _preview = new() { Stretch = Stretch.Uniform, MaxHeight = 200 };
    private readonly TextBlock _name = new() { FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsLg, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _facts = new() { TextWrapping = TextWrapping.Wrap, LineHeight = 21 };
    private readonly RatingStars _rating = new();
    private readonly FlagButtons _flag = new();
    private readonly LabelPicker _label = new();
    private readonly KeywordEditor _keywords = new();
    private readonly TextBox _title = new() { Watermark = T("Titel", "Title") };
    private readonly TextBox _caption = new() { Watermark = T("Beschreibung", "Caption"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64 };
    private readonly ComboBox _preset = new() { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = T("Look oder Vorgabe anwenden …", "Apply a look or preset …") };
    private List<(string Text, Func<IReadOnlyCollection<long>, Task> Apply)> _quickLooks = [];
    private readonly Button _paste = Ui.Button("paste", T("Einfügen", "Paste"));
    private readonly StackPanel _editors = new() { Spacing = 8 };
    private readonly StackPanel _people = new() { Spacing = 6 };
    private readonly TextBlock _peopleSection = Section(T("Personen", "People"));
    private readonly TextBlock _empty = new() { Text = T("Wähle ein Foto, um es hier zu sehen und zu bewerten.", "Choose a photo to see and rate it here."), TextWrapping = TextWrapping.Wrap };
    private IReadOnlyList<PhotoRecord> _photos = [];
    private PhotoRecord? _current;
    private bool _isShowing;
    private CancellationTokenSource? _loading;

    public InfoPanel(PhotosPage page)
    {
        _page = page;
        Spacing = 10;
        Margin = new Thickness(0, 0, 0, 20);
        _empty.Themed("MatText.Muted");
        _facts.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _facts.FontSize = MatTokens.Type.FsSm;
        AutomationProperties.SetName(_title, T("Titel", "Title"));
        AutomationProperties.SetName(_caption, T("Beschreibung", "Caption"));
        AutomationProperties.SetName(_preset, T("Look oder Vorgabe anwenden", "Apply a look or preset"));
        var previewFrame = new Border { Child = _preview, CornerRadius = new CornerRadius(10), ClipToBounds = true, Padding = new Thickness(8) };
        previewFrame.Use(Border.BackgroundProperty, "Mat.Surface2");

        _rating.Changed += (_, rating) => _ = _page.ChangeMarksAsync(ids => CatalogService.SetRatingAsync(ids, rating));
        _flag.Changed += (_, flag) => _ = _page.ChangeMarksAsync(ids => CatalogService.SetFlagAsync(ids, flag));
        _label.Changed += (_, label) => _ = _page.ChangeMarksAsync(ids => CatalogService.SetLabelAsync(ids, label));
        _keywords.Added += (_, keyword) => _ = _page.ChangeMarksAsync(ids => CatalogService.AddKeywordAsync(ids, keyword));
        _keywords.Removed += (_, keyword) => _ = _page.ChangeMarksAsync(ids => CatalogService.RemoveKeywordAsync(ids, keyword));
        _title.LostFocus += (_, _) => SaveText();
        _caption.LostFocus += (_, _) => SaveText();
        _title.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                SaveText();
            }
        };
        _preset.SelectionChanged += (_, _) =>
        {
            if (_isShowing || _preset.SelectedIndex < 0)
            {
                return;
            }

            var (_, apply) = _quickLooks[_preset.SelectedIndex];
            _ = _page.ChangeMarksAsync(apply);
            Dispatcher.UIThread.Post(() =>
            {
                _isShowing = true;
                _preset.SelectedIndex = -1;
                _isShowing = false;
            });
        };
        var copy = Ui.Button("copy", T("Kopieren", "Copy"));
        copy.Click += (_, _) => _page.CopyDevelop();
        _paste.Click += (_, _) => _ = _page.PasteDevelopAsync();
        var reset = Ui.Button("restore", T("Zurücksetzen", "Reset"));
        reset.Click += (_, _) => _ = _page.ChangeMarksAsync(ids => DevelopService.ResetAsync(ids));

        _editors.Children.Add(Section(T("Bewertung", "Rating")));
        _editors.Children.Add(_rating);
        _editors.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Margin = new Thickness(0, 4, 0, 0), Children = { _flag, _label } });
        _editors.Children.Add(_peopleSection);
        _editors.Children.Add(_people);
        _editors.Children.Add(Section(T("Stichwörter", "Keywords")));
        _editors.Children.Add(_keywords);
        _editors.Children.Add(Section(T("Titel und Beschreibung", "Title and caption")));
        _editors.Children.Add(_title);
        _editors.Children.Add(_caption);
        _editors.Children.Add(new WrapPanel { Children = { Spaced(_page.DescribeButton) } });
        _editors.Children.Add(Section(T("Schnellentwicklung", "Quick develop")));
        _editors.Children.Add(_preset);
        _editors.Children.Add(new WrapPanel { Children = { Spaced(copy), Spaced(_paste), Spaced(reset) } });

        Children.Add(previewFrame);
        Children.Add(_name);
        Children.Add(_facts);
        Children.Add(_empty);
        Children.Add(_editors);
    }

    internal RatingStars Rating => _rating;

    /// <summary>The facts below the marks (date, camera, size, place, album) as shown.</summary>
    internal string FactsText => _facts.Text ?? "";

    /// <summary>The faces on the photo (one chosen): each with its name – a name typed here goes to that face ("Das ist …"), a person opens with the arrow.</summary>
    private void ShowPeople(PhotoRecord? photo)
    {
        _people.Children.Clear();
        var faces = photo is null ? [] : PeopleService.OnPhoto(photo.Id);
        _peopleSection.IsVisible = _people.IsVisible = faces.Count > 0;
        var names = faces.Count > 0 ? PeopleService.Names() : [];
        foreach (var face in faces)
        {
            var name = new AutoCompleteBox
            {
                Text = face.Name ?? "",
                Watermark = T("Wer ist das?", "Who is this?"),
                ItemsSource = names,
                MinimumPrefixLength = 1,
                FilterMode = AutoCompleteFilterMode.StartsWith,
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = LibraryService.CanWrite,
            };
            AutomationProperties.SetName(name, T("Name der Person", "Name of the person"));
            async Task NameAsync()
            {
                var text = PeopleService.Clean(name.Text);
                if (text is null || string.Equals(text, face.Name, StringComparison.Ordinal))
                {
                    return;
                }

                await _page.RunPeopleAsync(() => PeopleService.AssignAsync([face.FaceId], text), F("„{0}“ steht jetzt in der XMP-Datei.", "“{0}” is now in the XMP file.", text));
            }

            name.KeyDown += async (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    await NameAsync();
                }
            };
            name.LostFocus += async (_, _) => await NameAsync();
            var open = new Button { Content = new MatIcon { Icon = "chevron-right", Size = 16 }, Padding = new Thickness(6), IsVisible = face.PersonId is not null, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(open, T("Person öffnen", "Open person"));
            ToolTip.SetTip(open, T("Person öffnen", "Open person"));
            open.Click += (_, _) =>
            {
                if (face.PersonId is { } id)
                {
                    Ui.MainOf(this)?.ShowPerson(id);
                }
            };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8 };
            row.Children.Add(Ui.Cell(new FacePicture(face.FaceId, 36), 0, 0));
            row.Children.Add(Ui.Cell(name, 0, 1));
            row.Children.Add(Ui.Cell(open, 0, 2));
            _people.Children.Add(row);
        }
    }

    internal KeywordEditor Keywords => _keywords;

    internal TextBox TitleBox => _title;

    public void Show(IReadOnlyList<PhotoRecord> photos, PhotoRecord? current)
    {
        _isShowing = true;
        try
        {
            var changedPhoto = !ReferenceEquals(current, _current);
            _photos = photos;
            _current = current is not null && photos.Any(photo => photo.Id == current.Id) ? current : photos.FirstOrDefault();
            var hasPhoto = _current is not null;
            _empty.IsVisible = !hasPhoto;
            _editors.IsVisible = _name.IsVisible = _facts.IsVisible = hasPhoto;
            ((Control)Children[0]).IsVisible = hasPhoto;
            if (_current is not { } photo)
            {
                return;
            }

            var canWrite = LibraryService.CanWrite;
            _editors.IsEnabled = canWrite;
            _name.Text = photos.Count > 1 ? F("{0} Fotos ausgewählt", "{0} photos selected", Formats.Count(photos.Count)) : photo.FileName;
            _facts.Text = Facts(photo, photos.Count);
            var marks = photos.Select(each => each.Marks).ToList();
            _rating.Rating = marks.All(each => each.Rating == marks[0].Rating) ? marks[0].Rating : 0;
            _flag.Flag = marks.All(each => each.Flag == marks[0].Flag) ? marks[0].Flag : PhotoFlag.None;
            _label.Label = marks.All(each => each.Label == marks[0].Label) ? marks[0].Label : ColorLabel.None;
            var keywords = marks.SelectMany(each => each.Keywords).Distinct(StringComparer.Ordinal).OrderBy(keyword => keyword, StringComparer.CurrentCultureIgnoreCase);
            _keywords.Show(keywords, CatalogService.Keywords().Select(entry => entry.Keyword));
            ShowPeople(photos.Count == 1 ? photo : null);
            if (!_title.IsFocused)
            {
                _title.Text = marks.All(each => each.Title == marks[0].Title) ? marks[0].Title : "";
            }

            if (!_caption.IsFocused)
            {
                _caption.Text = marks.All(each => each.Caption == marks[0].Caption) ? marks[0].Caption : "";
            }

            _title.Watermark = marks.All(each => each.Title == marks[0].Title) ? T("Titel", "Title") : T("(verschiedene)", "(various)");
            // MatPhoto's looks and the person's own presets – for every chosen photo at once
            _quickLooks =
            [
                .. LookService.All.Select(look => ($"{look.Group} › {look.Name}", (Func<IReadOnlyCollection<long>, Task>)(ids => LookService.ApplyAsync(ids, look.Key)))),
                .. PresetService.ListDevelop().Select(preset => ($"{T("Eigene", "Custom")} › {(preset.Group.Length > 0 ? $"{preset.Group} › " : "")}{preset.Name}",
                    (Func<IReadOnlyCollection<long>, Task>)(ids => DevelopService.ApplyPresetAsync(ids, preset.Id)))),
            ];
            _preset.ItemsSource = _quickLooks.Select(look => look.Text).ToList();
            _paste.IsEnabled = _page.HasCopiedDevelop;
            if (changedPhoto || _preview.Source is null)
            {
                LoadPreview(photo);
            }
        }
        finally
        {
            _isShowing = false;
        }
    }

    private async void LoadPreview(PhotoRecord photo)
    {
        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        _preview.Source = PhotoImages.Cached(photo);
        try
        {
            var bitmap = await PhotoImages.ThumbnailAsync(photo, loading.Token);
            if (!loading.IsCancellationRequested)
            {
                _preview.Source = bitmap;
            }
        }
        catch (OperationCanceledException)
        {
            // another photo
        }
    }

    private void SaveText()
    {
        if (_isShowing || _photos.Count == 0)
        {
            return;
        }

        var title = (_title.Text ?? "").Trim();
        var caption = (_caption.Text ?? "").Trim();
        var marks = _photos.Select(photo => photo.Marks).ToList();
        var titleChanged = marks.Any(each => each.Title != title) && (title.Length > 0 || marks.All(each => each.Title == marks[0].Title));
        var captionChanged = marks.Any(each => each.Caption != caption) && (caption.Length > 0 || marks.All(each => each.Caption == marks[0].Caption));
        if (!titleChanged && !captionChanged)
        {
            return;
        }

        _ = _page.ChangeMarksAsync(ids => CatalogService.ChangeMarksAsync(ids, current => current with
        {
            Title = titleChanged ? title : current.Title,
            Caption = captionChanged ? caption : current.Caption,
        }));
    }

    private static string Facts(PhotoRecord photo, int count)
    {
        var lines = new List<string> { photo.TakenDate.ToString(T("dddd, d. MMMM yyyy, HH:mm", "dddd, MMMM d, yyyy, HH:mm"), CultureInfo.CurrentCulture) };
        if (photo.Camera.Length > 0)
        {
            lines.Add(photo.LensModel is { Length: > 0 } lens ? $"{photo.Camera} · {lens}" : photo.Camera);
        }

        var exposure = new List<string>();
        if (photo.FNumber is { } f)
        {
            exposure.Add($"f/{f.ToString("0.#", CultureInfo.CurrentCulture)}");
        }

        if (photo.ExposureTime is { } time && time > 0)
        {
            exposure.Add(time >= 1 ? $"{time.ToString("0.#", CultureInfo.CurrentCulture)} s" : $"1/{Math.Round(1 / time)} s");
        }

        if (photo.Iso is { } iso)
        {
            exposure.Add($"ISO {iso}");
        }

        if (photo.FocalLength is { } focal)
        {
            exposure.Add($"{focal.ToString("0", CultureInfo.CurrentCulture)} mm");
        }

        if (exposure.Count > 0)
        {
            lines.Add(string.Join(" · ", exposure));
        }

        var size = photo.Width > 0 ? $"{photo.Width} × {photo.Height} · {Formats.Bytes(photo.Size)}" : Formats.Bytes(photo.Size);
        lines.Add(photo.IsRaw ? $"RAW · {size}" : size);
        if (photo.Latitude is { } latitude && photo.Longitude is { } longitude)
        {
            // the town of the position in the language of the program (München, Bayern, Deutschland – the index keeps GeoNames' name)
            lines.Add(Core.Infrastructure.GeoPlaces.Nearest(latitude, longitude) is { } place
                ? F("Ort {0} ({1:0.0000}, {2:0.0000})", "Place {0} ({1:0.0000}, {2:0.0000})", Core.Infrastructure.GeoPlaces.PlaceName(place), latitude, longitude)
                : F("Ort {0:0.0000}, {1:0.0000}", "Place {0:0.0000}, {1:0.0000}", latitude, longitude));
        }

        lines.Add(photo.AlbumPath.Length > 0 ? F("Album {0}", "Album {0}", photo.AlbumPath) : T("Ohne Album (Wurzel der Bibliothek)", "No album (root of the library)"));
        if (count > 1)
        {
            lines.Insert(0, F("Zuletzt gewählt: {0}", "Last chosen: {0}", photo.FileName));
        }

        return string.Join('\n', lines);
    }

    private static TextBlock Section(string title) => new TextBlock { Text = title, Margin = new Thickness(0, 10, 0, 0) }.Themed("MatText.FieldLabel");

    private static Control Spaced(Control control)
    {
        control.Margin = new Thickness(0, 0, 8, 8);
        return control;
    }
}

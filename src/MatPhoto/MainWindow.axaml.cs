using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using MatDesktop;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Platform;
using MatPhoto.Pages;

namespace MatPhoto;

/// <summary>
/// The main window: the photos of the library (all, favourites, edited, an album, a collection), the develop view, the albums, Entdecken with the people, the collections, the
/// import and the trash (pages of Alle Fotos), the libraries, the settings with the presets and About in one window. Forms and the develop view open on top of a page and "Zurück" (or Esc) returns to it.
/// Closing the window ends MatPhoto – or, with "Anwendung ins Tray minimieren" on, only hides it: MatPhoto keeps the library up to date in the tray /
/// menu bar (TrayBehavior). Keys: Ctrl/Cmd+1 Alle Fotos, +2 Favoriten, +3 Alben,
/// +4 Sammlungen, +I Importieren, +, Einstellungen, +B fold the menu, +Z the last change of albums back (grid, Alben), F5 read the library again, Esc back.
/// </summary>
public partial class MainWindow : MatWindow
{
    private readonly PhotosPage _photos = new();
    private readonly Lazy<DevelopPage> _develop = new(() => new DevelopPage());
    private readonly Lazy<VideoPage> _video = new(() => new VideoPage());
    private readonly Lazy<AlbumsPage> _albums = new(() => new AlbumsPage());
    private readonly Lazy<AlbumForm> _albumForm = new(() => new AlbumForm());
    private readonly Lazy<ExplorePage> _explore = new(() => new ExplorePage());
    private readonly Lazy<PeoplePage> _people = new(() => new PeoplePage());
    private readonly Lazy<PersonPage> _person = new(() => new PersonPage());
    private readonly Lazy<CollectionsPage> _collections = new(() => new CollectionsPage());
    private readonly Lazy<CollectionForm> _collectionForm = new(() => new CollectionForm());
    private readonly Lazy<ImportPage> _import = new(() => new ImportPage());
    private readonly Lazy<LibrariesPage> _libraries = new(() => new LibrariesPage());
    private readonly Lazy<LibraryForm> _libraryForm = new(() => new LibraryForm());
    private readonly Lazy<DevelopPresetForm> _developPresetForm = new(() => new DevelopPresetForm());
    private readonly Lazy<ExportPresetForm> _exportPresetForm = new(() => new ExportPresetForm());
    private readonly Lazy<TrashPage> _trash = new(() => new TrashPage());
    private readonly Lazy<SettingsPage> _settings = new(() => new SettingsPage());
    private readonly Lazy<AboutPage> _about = new(() => new AboutPage());
    private readonly Stack<(Control Page, string? NavKey)> _history = new();
    private bool _sidebarRefreshPosted;

    /// <summary>The fold of the menu before "Nur das Foto" folded it for the moment (null: the menu is as the person left it).</summary>
    private bool? _foldBeforePhotoOnly;
    private bool _isFoldingForPhotoOnly;

    public MainWindow()
    {
        InitializeComponent();
        UseOwnTitleBar();
        var settings = SettingsService.Get();
        // where it was; outside the screens connected now centred in its default size, maximised again on its screen (MatDesktop)
        var defaults = new AppSettings();
        RestorePlacement(
            new MatWindowPlacement(settings.WindowX, settings.WindowY, settings.WindowWidth, settings.WindowHeight, MatWindowPlacement.ParseMode(settings.WindowMode)),
            new Size(defaults.WindowWidth, defaults.WindowHeight));

        TitleBar.Logo = Ui.Logo;
        TitleBar.CloseRequested += (_, e) =>
        {
            e.Handled = true;
            CloseToTrayOrExit();
        };

        Sidebar.Version = AppInfo.Version;
        Sidebar.Channel = AppInfo.Channel;
        Sidebar.TitleBar = TitleBar;
        Sidebar.FoldShortcut = $"{Ui.CommandKey.Name}+B";
        Sidebar.IsFolded = settings.IsSidebarCollapsed;
        Sidebar.Navigate += (_, key) => Navigate(key);
        Sidebar.AboutRequested += (_, _) => ShowAbout();
        Sidebar.UpdateRequested += (_, _) => ShowSettings(SettingsPage.UpdatesTab);
        Sidebar.AddAlbumRequested += (_, _) => ShowAlbumForm(null);
        Sidebar.AddCollectionRequested += (_, _) => ShowCollectionForm(null);
        Sidebar.PhotosDropped += async (_, drop) => await OnPhotosDroppedAsync(drop.Key, drop.Ids);
        Sidebar.AlbumDropped += async (_, drop) => await MoveAlbumToAsync(drop.Album, drop.Into, OpenLibrary);
        Sidebar.FoldChanged += (_, folded) =>
        {
            if (!_isFoldingForPhotoOnly)
            {
                // the person folded or opened the menu: that is the state from now on, also after "Nur das Foto"
                _foldBeforePhotoOnly = null;
                SettingsService.Remember(current => current with { IsSidebarCollapsed = folded });
            }

            ApplySidebar();
        };
        AddToMenuFoot();
        LibraryButton.Click += (_, _) => ShowLibraryMenu();
        Sidebar.Current = PhotoSidebar.AllKey;
        PageHost.Content = _photos;

        PlacementChanged += (_, placement) =>
        {
            // the full screen of a video is for the moment: the window starts again where it was before it
            if (placement.Mode == MatWindowMode.FullScreen && _video.IsValueCreated && _video.Value.IsFullScreen)
            {
                return;
            }

            SettingsService.Remember(current => current with
            {
                WindowX = placement.X,
                WindowY = placement.Y,
                WindowWidth = placement.Width,
                WindowHeight = placement.Height,
                WindowMode = placement.Mode.ToString(),
            });
        };

        WireForms();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        LibraryService.CurrentChanged += OnLibrary;
        LibraryService.CurrentChanged += OnOtherLibrary;
        LibraryService.Changed += OnLibrary;
        LibraryService.ListChanged += OnLibrary;
        LibraryService.StatusChanged += OnStatus;
        EventHandler<UpdateCheckResult> onUpdate = (_, _) => Ui.Post(ApplySidebar);
        EventHandler<SyncStatus> onCloud = (_, _) => Ui.Post(RefreshCloudStatus);
        EventHandler<AppSettings> onSettings = (_, _) => Ui.Post(RefreshCloudStatus);
        UpdateCoordinator.Checked += onUpdate;
        CloudSyncService.StatusChanged += onCloud;
        SettingsService.Changed += onSettings;
        MatPixelService.CopyTaken += OnCopyTaken;
        MatPixelService.CopyRefused += OnCopyRefused;

        // every handler on a static event goes with the window: a closed window must not stay reachable and work on (a UI test closes one per test)
        Closed += (_, _) =>
        {
            LibraryService.CurrentChanged -= OnLibrary;
            LibraryService.CurrentChanged -= OnOtherLibrary;
            LibraryService.Changed -= OnLibrary;
            LibraryService.ListChanged -= OnLibrary;
            LibraryService.StatusChanged -= OnStatus;
            UpdateCoordinator.Checked -= onUpdate;
            CloudSyncService.StatusChanged -= onCloud;
            SettingsService.Changed -= onSettings;
            MatPixelService.CopyTaken -= OnCopyTaken;
            MatPixelService.CopyRefused -= OnCopyRefused;
        };
        ApplySidebar();
        RefreshSidebar();
        RefreshStatus();
    }

    /// <summary>Set by App when the application ends: then the window really closes.</summary>
    public bool IsExiting { get; set; }

    public bool IsSidebarCollapsed => Sidebar.IsFolded;

    public Button SidebarToggle => Sidebar.FoldButton;

    /// <summary>The version at the foot of the menu (<c>Version 1.0.0 · release</c>, SETUP-07): it opens About.</summary>
    public Button VersionButton => Sidebar.VersionButton;

    public PhotoSidebar Menu => Sidebar;

    public TextBlock CloudText { get; private set; } = null!;

    public TextBlock LibraryStateText { get; private set; } = null!;

    public string LibraryTitle => LibraryText.Text ?? "";

    public PhotosPage PhotosPage => _photos;

    public DevelopPage DevelopPage => _develop.Value;

    public VideoPage VideoPage => _video.Value;

    /// <summary>The photo view, if it was ever shown, still writes a change (the end of a UI test waits for it before the library closes).</summary>
    internal bool IsSavingForTests => IsChangingAlbums || (_develop.IsValueCreated && _develop.Value.IsSaving) || (_video.IsValueCreated && _video.Value.IsSaving);

    public AlbumsPage AlbumsPage => _albums.Value;

    public ExplorePage ExplorePage => _explore.Value;

    public AlbumForm AlbumForm => _albumForm.Value;

    public CollectionsPage CollectionsPage => _collections.Value;

    public CollectionForm CollectionForm => _collectionForm.Value;

    public ImportPage ImportPage => _import.Value;

    public LibrariesPage LibrariesPage => _libraries.Value;

    public LibraryForm LibraryForm => _libraryForm.Value;

    /// <summary>The presets: the tab Vorgaben of the settings.</summary>
    public PresetsPage PresetsPage => _settings.Value.Presets;

    public DevelopPresetForm DevelopPresetForm => _developPresetForm.Value;

    public ExportPresetForm ExportPresetForm => _exportPresetForm.Value;

    public TrashPage TrashPage => _trash.Value;

    public SettingsPage SettingsPage => _settings.Value;

    public object? CurrentPage => PageHost.Content;

    private Button CloudStatus { get; set; } = null!;

    private Ellipse CloudDot { get; set; } = null!;

    private Ellipse LibraryStateDot { get; set; } = null!;

    public void ToggleSidebar() => Sidebar.IsFolded = !Sidebar.IsFolded;

    /// <summary>
    /// "Nur das Foto" (F in the photo view): the menu folds to its rail for the moment, without remembering it; false gives back the fold the person chose.
    /// </summary>
    public void SetPhotoOnly(bool photoOnly)
    {
        var isPhotoOnly = _foldBeforePhotoOnly is not null;
        if (photoOnly == isPhotoOnly)
        {
            return;
        }

        var folded = photoOnly || _foldBeforePhotoOnly == true;
        _foldBeforePhotoOnly = photoOnly ? Sidebar.IsFolded : null;
        _isFoldingForPhotoOnly = true;
        try
        {
            Sidebar.IsFolded = folded;
        }
        finally
        {
            _isFoldingForPhotoOnly = false;
        }
    }

    /// <summary>
    /// Opens another library (the title bar, the tray, the libraries, the form of a new one); the photo view first drops a crop that was not taken and writes what
    /// is pending – into the library it belongs to – and then goes: its photo and filmstrip are the library's before. The library that is open already, as it is,
    /// changes nothing: the photo view stays with its crop, zoom and undo (false). So does the answer that a sorted review of the import stays.
    /// </summary>
    public async Task<bool> OpenLibraryAsync(Guid id)
    {
        // the same check as LibraryService.OpenAsync's: an edited definition of the open library opens it anew
        var changes = LibraryService.Current is not { } open || open != LibraryService.Find(id);
        if (LibraryService.Current?.Id != id && !await MayDropReviewAsync())
        {
            return false;
        }

        if (changes && _develop.IsValueCreated)
        {
            await _develop.Value.LeaveAsync();
        }

        if (changes && _video.IsValueCreated)
        {
            await _video.Value.LeaveAsync();
        }

        // MatPhoto's review with edits it was not sent yet: saved while its library is still open
        if (changes && _import.IsValueCreated)
        {
            await _import.Value.LeaveAsync();
        }

        await LibraryService.OpenAsync(id);
        if (changes && _develop.IsValueCreated)
        {
            LeavePhotoView(_develop.Value);
        }

        if (changes && _video.IsValueCreated)
        {
            LeavePhotoView(_video.Value);
        }

        return changes;
    }

    /// <summary>Tray, second start, Dock: show the window in front.</summary>
    public void ShowFromTray()
    {
        TrayBehavior.ApplyDock(windowShown: true);
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        WindowActivation.BringToFront(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    }

    // ---------------------------------------------------------------------------------------------------------------- sections

    /// <summary>A view of the library in the grid.</summary>
    public void ShowPhotos(PhotoScope scope, string albumPath = "", Guid collectionId = default)
    {
        var key = scope switch
        {
            PhotoScope.Favorites => PhotoSidebar.FavoritesKey,
            PhotoScope.Edited => PhotoSidebar.EditedKey,
            PhotoScope.Album => PhotoSidebar.AlbumPrefix + albumPath,
            PhotoScope.Collection => PhotoSidebar.CollectionPrefix + collectionId.ToString("D"),
            _ => PhotoSidebar.AllKey,
        };
        if (scope == PhotoScope.Album)
        {
            Sidebar.Reveal(albumPath);
        }

        ShowSection(key, _photos);
        _photos.Show(scope, albumPath, collectionId);
    }

    public void ShowAlbums() => ShowSection(PhotoSidebar.AlbumsKey, _albums.Value);

    public void ShowExplore() => ShowSection(PhotoSidebar.ExploreKey, _explore.Value);

    /// <summary>The photos of an automatic album of Entdecken (a place, a type, a camera, a year); back leads to Entdecken.</summary>
    public void ShowExplore(ExploreScope scope)
    {
        Push(_photos);
        _photos.ShowExplore(scope);
    }

    /// <summary>
    /// Personen – a part of Entdecken: opened from Entdecken ("Alle anzeigen") it lies on top of it; from elsewhere it is shown alone. Back leads
    /// to Entdecken, which stays the current item of the menu.
    /// </summary>
    public void ShowPeople() => ShowBelow(PhotoSidebar.ExploreKey, _people.Value, _explore.IsValueCreated && PageHost.Content == _explore.Value);

    /// <summary>One person (from the page Personen or the info panel); back leads where it was opened from.</summary>
    public void ShowPerson(long personId)
    {
        Push(_person.Value);
        _person.Value.Show(personId);
    }

    /// <summary>The photos of a person (a name, or <c>#&lt;id&gt;</c> of a person without one); back leads to the person.</summary>
    public void ShowPhotosOf(string person)
    {
        Push(_photos);
        _photos.ShowPerson(person);
    }

    /// <summary>Back, and the page that shows then if it is a <typeparamref name="T"/>.</summary>
    public T? GoBackTo<T>()
        where T : Control
    {
        GoBack();
        return PageHost.Content as T;
    }

    public void ShowCollections() => ShowSection(PhotoSidebar.CollectionsKey, _collections.Value);

    /// <summary>Importieren – a page of Alle Fotos (its button, Ctrl/Cmd+I, the tray, "Wartet auf dich"): "Alle Fotos" stays the current item of the menu.</summary>
    public void ShowImport() => ShowBelow(PhotoSidebar.AllKey, _import.Value, IsShowingAllPhotos);

    public void ShowLibraries() => ShowSection(PhotoSidebar.LibrariesKey, _libraries.Value);

    /// <summary>The presets: the tab Vorgaben of the settings (<paramref name="tab"/>: the develop or the export presets).</summary>
    public void ShowPresets(string? tab = null)
    {
        ShowSettings(SettingsPage.PresetsTab);
        if (tab is not null)
        {
            _settings.Value.Presets.SelectTab(tab);
        }
    }

    /// <summary>The trash – a page of Alle Fotos ("…" beside Importieren): "Alle Fotos" stays the current item of the menu.</summary>
    public void ShowTrash() => ShowBelow(PhotoSidebar.AllKey, _trash.Value, IsShowingAllPhotos);

    /// <summary>The view Abgelehnt – a view of Alle Fotos ("…" beside Importieren): "Alle Fotos" stays the current item of the menu.</summary>
    public void ShowRejected() => ShowPhotos(PhotoScope.Rejected);

    /// <summary>Alle Fotos is shown (not another view of the grid, not a page on top of it).</summary>
    private bool IsShowingAllPhotos => PageHost.Content == _photos && _photos.Query.Scope == PhotoScope.All && Sidebar.Current == PhotoSidebar.AllKey;

    /// <summary>
    /// A page that belongs to a page of the menu (<paramref name="parentKey"/>: Importieren and Papierkorb to Alle Fotos, Personen to Entdecken): opened from
    /// that page it lies on top of it, so back finds it as it was; else it is shown alone and back leads to that page (<see cref="GoBack"/>). The item of
    /// the menu stays the parent's.
    /// </summary>
    private void ShowBelow(string parentKey, Control page, bool fromParent)
    {
        if (PageHost.Content == page)
        {
            Sidebar.Current = parentKey;
        }
        else if (fromParent)
        {
            Push(page);
        }
        else
        {
            ShowSection(parentKey, page);
        }
    }

    public void ShowSettings(string? tab = null)
    {
        ShowSection(PhotoSidebar.SettingsKey, _settings.Value);
        if (tab is not null)
        {
            _settings.Value.SelectTab(tab);
        }
    }

    public void ShowAbout() => ShowSection(null, _about.Value);

    // ---------------------------------------------------------------------------------------------------------------- pages on top

    /// <summary>The develop view of a photo – or the video view of a video; the filmstrip shows <paramref name="photos"/> (photos and videos).</summary>
    public void ShowDevelop(long photoId, IReadOnlyList<PhotoRecord> photos) => ShowItem(photoId, photos, replace: false);

    /// <summary>
    /// The view of an item of a list: a photo in the photo view, a video in the video view. <paramref name="replace"/>: stepping from one view into the other
    /// replaces it (going back leads where the view was opened from).
    /// </summary>
    public void ShowItem(long id, IReadOnlyList<PhotoRecord> items, bool replace)
    {
        var item = items.FirstOrDefault(each => each.Id == id) ?? CatalogService.Find(id);
        Control page = item?.Kind == MediaKind.Video ? _video.Value : _develop.Value;
        if (replace && PageHost.Content is Pages.DevelopPage or Pages.VideoPage)
        {
            PageHost.Content = page;
        }
        else
        {
            Push(page);
        }

        if (page is Pages.VideoPage video)
        {
            video.Load(id, items);
        }
        else
        {
            _develop.Value.Load(id, items);
        }
    }

    /// <summary>The form of an album (<paramref name="path"/>), or of a new one – at "Oberste Ebene" or inside <paramref name="parent"/>.</summary>
    public void ShowAlbumForm(string? path, string? parent = null)
    {
        _albumForm.Value.Load(path, parent);
        Push(_albumForm.Value);
    }

    public void ShowCollectionForm(Guid? id)
    {
        _collectionForm.Value.Load(id);
        Push(_collectionForm.Value);
    }

    public void ShowLibraryForm(Guid? id)
    {
        _libraryForm.Value.Load(id);
        Push(_libraryForm.Value);
    }

    /// <summary>A develop preset (null: a new one, starting from <paramref name="from"/>).</summary>
    public void ShowDevelopPresetForm(Guid? id, DevelopSettings? from)
    {
        _developPresetForm.Value.Load(id, from);
        Push(_developPresetForm.Value);
    }

    public void ShowExportPresetForm(Guid? id)
    {
        _exportPresetForm.Value.Load(id);
        Push(_exportPresetForm.Value);
    }

    /// <summary>
    /// Back to the page a form or the develop view was opened from; with none, to the page of the menu a page belongs to (Personen: Entdecken; Importieren,
    /// Papierkorb, Abgelehnt: Alle Fotos), else the photos.
    /// </summary>
    public void GoBack()
    {
        if (_history.Count == 0)
        {
            if (Sidebar.Current == PhotoSidebar.ExploreKey && !(_explore.IsValueCreated && PageHost.Content == _explore.Value))
            {
                ShowExplore();
                return;
            }

            if (Sidebar.Current == PhotoSidebar.AllKey && (PageHost.Content != _photos || _photos.Query.Scope == PhotoScope.Rejected))
            {
                ShowPhotos(PhotoScope.All);
                return;
            }

            ShowSection(Sidebar.Current?.StartsWith(PhotoSidebar.AlbumPrefix, StringComparison.Ordinal) == true ? Sidebar.Current : PhotoSidebar.AllKey, _photos);
            _photos.Reload();
            return;
        }

        var (page, key) = _history.Pop();
        Sidebar.Current = key;
        PageHost.Content = page;
        switch (page)
        {
            case PhotosPage photos:
                photos.Reload();
                break;
            case AlbumsPage albums:
                albums.Refresh();
                break;
            case ExplorePage explore:
                explore.Refresh();
                break;
            case PeoplePage people:
                people.Refresh();
                break;
            case PersonPage person:
                person.Refresh();
                break;
            case CollectionsPage collections:
                collections.Refresh();
                break;
            case LibrariesPage libraries:
                libraries.Refresh();
                break;
        }
    }

    private void Navigate(string key)
    {
        switch (key)
        {
            case PhotoSidebar.FavoritesKey:
                ShowPhotos(PhotoScope.Favorites);
                break;
            case PhotoSidebar.EditedKey:
                ShowPhotos(PhotoScope.Edited);
                break;
            case PhotoSidebar.AlbumsKey:
                ShowAlbums();
                break;
            case PhotoSidebar.ExploreKey:
                ShowExplore();
                break;
            case PhotoSidebar.CollectionsKey:
                ShowCollections();
                break;
            case PhotoSidebar.LibrariesKey:
                ShowLibraries();
                break;
            case PhotoSidebar.SettingsKey:
                ShowSettings();
                break;
            case var album when album.StartsWith(PhotoSidebar.AlbumPrefix, StringComparison.Ordinal):
                ShowPhotos(PhotoScope.Album, album[PhotoSidebar.AlbumPrefix.Length..]);
                break;
            case var collection when collection.StartsWith(PhotoSidebar.CollectionPrefix, StringComparison.Ordinal)
                                     && Guid.TryParse(collection[PhotoSidebar.CollectionPrefix.Length..], out var id):
                ShowPhotos(PhotoScope.Collection, collectionId: id);
                break;
            default:
                ShowPhotos(PhotoScope.All);
                break;
        }
    }

    /// <summary>The photo or video view of a library that is no longer open goes: shown, the grid takes its place; under a form, going back leads past it.</summary>
    private void LeavePhotoView(Control develop)
    {
        if (PageHost.Content == develop)
        {
            ShowPhotos(PhotoScope.All);
            return;
        }

        if (_history.Any(entry => entry.Page == develop))
        {
            // the pages under the photo view stay; it and what was opened from it go
            var below = _history.Reverse().TakeWhile(entry => entry.Page != develop).ToList();
            _history.Clear();
            foreach (var entry in below)
            {
                _history.Push(entry);
            }
        }
    }

    private void ShowSection(string? key, Control page)
    {
        _history.Clear();
        Sidebar.Current = key;
        PageHost.Content = page;
    }

    private void Push(Control page)
    {
        if (PageHost.Content is Control current && current != page)
        {
            _history.Push((current, Sidebar.Current));
        }

        PageHost.Content = page;
    }

    /// <summary>What a form does when it is done: back to where it came from, with a message there.</summary>
    private void WireForms()
    {
        _albumForm.Value.Closed = path =>
        {
            GoBack();
            (PageHost.Content as AlbumsPage)?.Choose(path);
            ShowInfo(F("„{0}“ ist gespeichert.", "“{0}” is saved.", Core.Files.LibraryLayout.NameOf(path)), InfoSeverity.Success);
        };
        _collectionForm.Value.Closed = collection =>
        {
            GoBack();
            if (collection is not null && PageHost.Content is CollectionsPage collections)
            {
                collections.ShowMessage(F("„{0}“ ist gespeichert.", "“{0}” is saved.", collection.Name), InfoSeverity.Success);
            }
        };
        _libraryForm.Value.Closed = library =>
        {
            if (library is not null && LibraryService.Current?.Id == library.Id && _history.Count > 0 && _history.Peek().Page is PhotosPage)
            {
                GoBack();
                return;
            }

            GoBack();
            if (PageHost.Content is LibrariesPage libraries)
            {
                libraries.ShowMessage(library is null
                    ? T("Die Bibliothek ist entfernt – die Fotos sind unberührt.", "The library has been removed – the photos are untouched.")
                    : F("„{0}“ ist gespeichert.", "“{0}” is saved.", library.Name), InfoSeverity.Success);
            }
        };
        _developPresetForm.Value.Closed = preset =>
        {
            GoBack();
            if (preset is not null && PageHost.Content is SettingsPage settings)
            {
                settings.Presets.ShowMessage(F("„{0}“ ist gespeichert.", "“{0}” is saved.", preset.Name), InfoSeverity.Success);
            }
        };
        _exportPresetForm.Value.Closed = preset =>
        {
            GoBack();
            if (preset is not null && PageHost.Content is SettingsPage settings)
            {
                settings.Presets.ShowMessage(F("„{0}“ ist gespeichert.", "“{0}” is saved.", preset.Name), InfoSeverity.Success);
            }
        };
    }

    private async Task OnPhotosDroppedAsync(string key, IReadOnlyList<long> ids)
    {
        if (key.StartsWith(PhotoSidebar.CollectionPrefix, StringComparison.Ordinal) && Guid.TryParse(key[PhotoSidebar.CollectionPrefix.Length..], out var collectionId))
        {
            await _photos.RunAsync(() => CollectionService.AddAsync(collectionId, ids), ids.Count == 1
                ? F("{0} Foto zu „{1}“ hinzugefügt.", "{0} photo added to “{1}”.", ids.Count, CollectionService.Find(collectionId)?.Name)
                : F("{0} Fotos zu „{1}“ hinzugefügt.", "{0} photos added to “{1}”.", ids.Count, CollectionService.Find(collectionId)?.Name));
        }
        else if (key == PhotoSidebar.NewAlbumKey)
        {
            _photos.NewAlbumFrom(ids);
        }
        else
        {
            await _photos.MoveToAsync(ids, key);
        }
    }

    /// <summary>
    /// An album moved (<paramref name="from"/> → <paramref name="to"/>): the photos page of it or of an album inside it – shown or waiting under another page –
    /// shows it at its new place, and the menu marks it there (now, and when going back to it); the album form open beside the menu goes on with it.
    /// </summary>
    internal void FollowAlbum(string from, string to)
    {
        if (_albumForm.IsValueCreated)
        {
            _albumForm.Value.FollowAlbum(from, to);
        }

        if (_albums.IsValueCreated)
        {
            _albums.Value.FollowAlbum(from, to);
        }

        string? Follow(string? key) => key is not null && key.StartsWith(PhotoSidebar.AlbumPrefix, StringComparison.Ordinal)
            && Core.Files.LibraryLayout.IsSameOrInside(key[PhotoSidebar.AlbumPrefix.Length..], from)
                ? PhotoSidebar.AlbumPrefix + to + key[(PhotoSidebar.AlbumPrefix.Length + from.Length)..]
                : key;

        if (_photos.FollowAlbum(from, to) is { } shown && (PageHost.Content == _photos || _history.Any(entry => entry.Page == _photos)))
        {
            Sidebar.Reveal(shown);
        }

        var below = _history.Reverse().Select(entry => (entry.Page, Follow(entry.NavKey))).ToList();
        _history.Clear();
        foreach (var entry in below)
        {
            _history.Push(entry);
        }

        Sidebar.Current = Follow(Sidebar.Current);
    }

    /// <summary>
    /// A short message about what the person just did (an album dragged in the menu) on the page shown: its message bar, over the photo in the photo view –
    /// never as a notification of the desktop, which is only for what the person did not cause (TRAY-04).
    /// </summary>
    internal void ShowInfo(string message, InfoSeverity severity, InfoAction? action = null)
    {
        switch (PageHost.Content)
        {
            case DevelopPage develop:
                develop.ShowMessage(message, severity);
                break;
            case VideoPage video:
                video.ShowMessage(message, severity);
                break;
            case var _ when MessageLine is { } line:
                line.Show(message, severity, action);
                line.BringIntoView();
                break;
            default:
                // every page of the window has a place for it (WindowTests.An_album_dragged_beside_the_settings_or_about_says_so_there_and_every_page_has_a_place_…)
                Log.Warning($"Window: no place for a message on {PageHost.Content?.GetType().Name ?? "no page"}");
                break;
        }
    }

    /// <summary>The message line of the page shown (null: the photo and the video view, whose notes come and go over the picture).</summary>
    private InfoBar? MessageLine => PageHost.Content switch
    {
        SettingsPage settings => settings.PageMessage,
        AboutPage about => about.PageMessage,
        Control page => page.GetLogicalDescendants().Prepend(page).OfType<PageFrame>().FirstOrDefault()?.Message,
        _ => null,
    };

    /// <summary>"Rückgängig" of a message is about the library of before.</summary>
    private void OnOtherLibrary(object? sender, EventArgs e) => Ui.Post(() =>
    {
        _photos.MessageLine.HideIfActing();
        MessageLine?.HideIfActing();
    });

    /// <summary>The person closes the window. Not so when MatPhoto ends, and when the system logs off or restarts: a window that stays open would refuse that for the whole computer.</summary>
    internal static bool HidesInsteadOfClosing(WindowCloseReason reason, bool isExiting) =>
        !isExiting && reason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The X (and Alt+F4) only hides: MatPhoto keeps running in the tray / menu bar – unless "Anwendung ins Tray minimieren" is off (the
        // default): then it ends.
        if (HidesInsteadOfClosing(e.CloseReason, IsExiting))
        {
            e.Cancel = true;
            CloseToTrayOrExit();
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// Raised when closing the window should end MatPhoto ("Anwendung ins Tray minimieren" is off); App ends it. Tests listen here instead of
    /// ending the test host.
    /// </summary>
    public event EventHandler? ExitRequested;

    private async Task ExitAsync()
    {
        if (await MayEndAsync())
        {
            ExitRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Asks before a sorted review of the import is lost (<see cref="ImportPage.MayDropReviewAsync"/>); when it stays, it is shown.</summary>
    internal async Task<bool> MayDropReviewAsync()
    {
        if (!_import.IsValueCreated || await _import.Value.MayDropReviewAsync())
        {
            return true;
        }

        ShowImport();
        return false;
    }

    /// <summary>The X, Alt+F4 and Cmd+W: into the tray when "Anwendung ins Tray minimieren" is on (macOS: out of the Dock as well), else MatPhoto ends.</summary>
    public void CloseToTrayOrExit()
    {
        if (!TrayBehavior.MinimizeToTray)
        {
            _ = ExitAsync();
            return;
        }

        Hide();
        TrayBehavior.ApplyDock(windowShown: false);
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        var withCommand = e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier);
        switch (e.Key)
        {
            case Key.D1 when withCommand:
                e.Handled = true;
                ShowPhotos(PhotoScope.All);
                break;
            case Key.D2 when withCommand:
                e.Handled = true;
                ShowPhotos(PhotoScope.Favorites);
                break;
            case Key.D3 when withCommand:
                e.Handled = true;
                ShowAlbums();
                break;
            case Key.D4 when withCommand:
                e.Handled = true;
                ShowCollections();
                break;
            case Key.I when withCommand:
                e.Handled = true;
                ShowImport();
                break;
            case Key.OemComma when withCommand:
                e.Handled = true;
                ShowSettings();
                break;
            case Key.B when withCommand:
                e.Handled = true;
                ToggleSidebar();
                break;
            case Key.Z when withCommand && (e.KeyModifiers & (KeyModifiers.Shift | KeyModifiers.Alt)) == 0 && e.Source is not TextBox && PageHost.Content is Pages.PhotosPage or Pages.AlbumsPage
                            && AlbumService.LastStep is { } step:
                e.Handled = true;
                _ = UndoAlbumsAsync(step);
                break;
            case Key.F5:
                e.Handled = true;
                _ = RescanAsync();
                break;
            case Key.Escape when OwnedWindows.Count == 0 && PageHost.Content is not Pages.DevelopPage { IsCropping: true } and not Pages.VideoPage { IsFullScreen: true }
                                 && (_history.Count > 0 || PageHost.Content is not Pages.PhotosPage || _photos.Query.Scope == PhotoScope.Rejected):
                e.Handled = true;
                GoBack();
                break;
        }
    }

    private static async Task RescanAsync()
    {
        try
        {
            await LibraryService.ScanAsync();
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Rescan: {exception.Message}");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- library and state

    private void OnLibrary(object? sender, EventArgs e)
    {
        if (_sidebarRefreshPosted)
        {
            return;
        }

        _sidebarRefreshPosted = true;
        Ui.Post(() =>
        {
            _sidebarRefreshPosted = false;
            RefreshSidebar();
            RefreshStatus();
        });
    }

    private void OnStatus(object? sender, LibraryStatus status) => Ui.Post(RefreshStatus);

    private void RefreshSidebar()
    {
        // albums are dragged in the menu only while the library can be changed
        Sidebar.CanMoveAlbum = LibraryService.CanWrite ? AlbumService.CanMove : null;
        Sidebar.CanDragAlbum = AlbumService.CanChange;
        Sidebar.AlbumMenu = AlbumMenu;
        Sidebar.ShowAlbums(AlbumService.List());
        Sidebar.ShowCollections(CollectionService.List());
    }

    /// <summary>The open library in the title bar and at the foot of the menu, with what it does.</summary>
    private void RefreshStatus()
    {
        var library = LibraryService.Current;
        var status = LibraryService.Status;
        LibraryText.Text = library?.Name ?? T("Keine Bibliothek", "No library");
        var (dot, text) = status.State switch
        {
            LibraryState.Ready => ("Mat.Success", status.Message),
            LibraryState.Scanning => ("Mat.Accent", status.Message),
            LibraryState.Opening => ("Mat.Accent", T("Öffnet …", "Opening …")),
            LibraryState.Offline => ("Mat.Warning", status.Message),
            _ => ("Mat.TextFaint", T("Keine Bibliothek geöffnet", "No library open")),
        };
        LibraryDot.Use(Shape.FillProperty, dot);
        LibraryStateDot.Use(Shape.FillProperty, dot);
        ToolTip.SetTip(LibraryButton, library is null ? T("Bibliothek anlegen", "Create a library") : $"{library.Name} · {library.Address}\n{text}");
        ScanStatus.IsVisible = status.State is LibraryState.Scanning or LibraryState.Opening;
        ScanText.Text = status.Progress is { Total: > 0 } progress ? $"{status.Message} {Formats.Percent(progress.Fraction)}" : status.Message;
        LibraryStateText.Text = library is null ? T("Keine Bibliothek", "No library") : text;
        AutomationProperties.SetName(LibraryButton, F("Bibliothek {0} – wechseln", "Library {0} – switch", LibraryText.Text));
    }

    private void ShowLibraryMenu()
    {
        var menu = new MenuFlyout();
        foreach (var library in LibraryService.List().OrderBy(library => library.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var id = library.Id;
            var item = new MenuItem
            {
                Header = library.Name,
                Icon = new MatIcon { Icon = LibraryService.Current?.Id == id ? "check" : LibraryForm.IconOf(library.Kind), Size = 16 },
            };
            item.Click += async (_, _) =>
            {
                // the library that is open already keeps the photo view as it is
                if (await OpenLibraryAsync(id) || PageHost.Content is not (Pages.DevelopPage or Pages.VideoPage))
                {
                    ShowPhotos(PhotoScope.All);
                }
            };
            menu.Items.Add(item);
        }

        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new Separator());
        }

        var manage = new MenuItem { Header = T("Bibliotheken verwalten …", "Manage libraries …"), Icon = new MatIcon { Icon = "database", Size = 16 } };
        manage.Click += (_, _) => ShowLibraries();
        var add = new MenuItem { Header = T("Neue Bibliothek …", "New library …"), Icon = new MatIcon { Icon = "plus", Size = 16 } };
        add.Click += (_, _) => ShowLibraryForm(null);
        menu.Items.Add(manage);
        menu.Items.Add(add);
        menu.ShowAt(LibraryButton);
    }

    /// <summary>The state of the library and of the cloud at the foot of the menu (above the version).</summary>
    private void AddToMenuFoot()
    {
        LibraryStateDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
        LibraryStateText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        var libraryState = FootButton("database", LibraryStateDot, LibraryStateText);
        libraryState.Click += (_, _) => ShowLibraries();
        AutomationProperties.SetName(libraryState, T("Zustand der Bibliothek", "State of the library"));

        CloudDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
        CloudText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        CloudStatus = FootButton("cloud", CloudDot, CloudText);
        CloudStatus.Click += (_, _) => ShowSettings(SettingsPage.CloudTab);
        Sidebar.Foot = new StackPanel { Spacing = 2, Margin = new Thickness(0, 10, 0, 8), Children = { libraryState, CloudStatus } };
    }

    private static Button FootButton(string icon, Ellipse dot, TextBlock text) => new Button
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Left,
        Padding = new Thickness(8, 0),
        Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 9,
            Children = { new Panel { Children = { new MatIcon { Icon = icon, Size = 18 }, dot } }, text },
        },
    }.Themed("MatButton.Ghost");

    private void ApplySidebar()
    {
        var folded = IsSidebarCollapsed;
        CloudText.IsVisible = LibraryStateText.IsVisible = !folded;
        Sidebar.UpdateVersion = UpdateService.LastResult is { IsUpdateAvailable: true, Manifest: { } manifest } ? manifest.Version : null;
        RefreshCloudStatus();
    }

    private void RefreshCloudStatus()
    {
        var cloud = SettingsService.Get().Cloud;
        var status = CloudSyncService.Status;
        (CloudText.Text, var dot) = status.State switch
        {
            CloudState.Online => (F("Abgeglichen · {0}", "Synced · {0}", cloud.UserName), "Mat.Success"),
            CloudState.Syncing => (T("Gleiche ab …", "Syncing …"), "Mat.Accent"),
            CloudState.Connecting => (T("Verbinde …", "Connecting …"), "Mat.Accent"),
            CloudState.Offline => (T("Cloud nicht erreichbar", "Cloud not reachable"), "Mat.Warning"),
            CloudState.SignedOut => (T("Abgemeldet – neu anmelden", "Signed out – sign in again"), "Mat.Danger"),
            _ => cloud.IsConnected ? (T("Cloud verbunden", "Cloud connected"), "Mat.Success") : (T("Mit MatCloud verbinden", "Connect to MatCloud"), (string?)null),
        };
        CloudDot.IsVisible = dot is not null;
        if (dot is not null)
        {
            CloudDot.Use(Shape.FillProperty, dot);
        }

        var tip = status.LastSync is { } last ? F("{0} (zuletzt {1})", "{0} (last {1})", status.Message, last.ToLocalTime().ToString("T", CultureInfo.CurrentCulture)) : status.Message;
        ToolTip.SetTip(CloudStatus, IsSidebarCollapsed ? $"{CloudText.Text}\n{tip}" : tip);
        AutomationProperties.SetName(CloudStatus, CloudText.Text);
    }
}

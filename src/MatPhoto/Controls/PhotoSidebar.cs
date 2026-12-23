using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;

namespace MatPhoto.Controls;

/// <summary>
/// The menu of MatPhoto in MatDesktop's look (the items are MatNavItems), like the sidebar of Fotos and MatPhoto: the views of the library (Alle Fotos, Favoriten,
/// Bearbeitet, Entdecken), the albums as a tree of their folders (years, then the albums of a year), the collections; below the line Bibliotheken and Einstellungen
/// (Importieren, Papierkorb and Abgelehnt are reached from Alle Fotos, Personen from Entdecken, the presets in the settings); at the foot the state, the version (About) and the fold to a rail. Photos dragged from the grid onto an album move there, onto a
/// collection they are added to it, onto "Alben" or its + they make a new album. An album dragged onto another album or folder moves into it, onto "Alben" to "Oberste Ebene" – only where it can go
/// (<see cref="CanMoveAlbum"/>: not into itself, not inside itself, not where it lies, not in a library that is only read); a year folder is not dragged
/// (<see cref="CanDragAlbum"/>).
/// </summary>
public sealed class PhotoSidebar : Border
{
    public const string AllKey = "all";
    public const string FavoritesKey = "favorites";
    public const string EditedKey = "edited";
    public const string AlbumsKey = "albums";
    public const string ExploreKey = "explore";
    public const string CollectionsKey = "collections";
    public const string LibrariesKey = "libraries";
    public const string SettingsKey = "settings";
    public const string AlbumPrefix = "album:";
    public const string CollectionPrefix = "collection:";

    /// <summary>The key photos dropped on "Alben" or its + come with: they go into a new album.</summary>
    public const string NewAlbumKey = "new:";

    /// <summary>The format of dragged photos (their ids, comma separated).</summary>
    public static readonly DataFormat<string> PhotoIdsFormat = DataFormat.CreateStringApplicationFormat("MatPhotoPhotoIds");

    /// <summary>The format of a dragged album (its path).</summary>
    public static readonly DataFormat<string> AlbumPathFormat = DataFormat.CreateStringApplicationFormat("MatPhotoAlbumPath");

    private readonly Dictionary<string, MatNavItem> _items = [];
    private readonly StackPanel _main = new() { Spacing = 2 };
    private readonly StackPanel _albums = new() { Spacing = 1 };
    private readonly StackPanel _collections = new() { Spacing = 1 };
    private readonly StackPanel _bottom = new() { Spacing = 2 };
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    private readonly Button _addAlbum = AddButton(T("Neues Album", "New album"));
    private readonly Button _addCollection = AddButton(T("Neue Sammlung", "New collection"));
    private readonly TextBlock _versionText = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _version = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _updateText = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _update = new() { HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false, Margin = new Thickness(0, 0, 0, 6) };
    private readonly Button _fold = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl _foot = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Control _albumsHeader;
    private readonly Control _collectionsHeader;
    private IReadOnlyList<AlbumRecord> _albumRecords = [];
    private IReadOnlyList<PhotoCollection> _collectionRecords = [];
    private string? _current;
    private bool _isFolded;

    /// <summary>An album node pressed with the left button (where, which album) – a drag of it starts after a few pixels.</summary>
    private (Point Start, string Path, Control Item)? _albumPress;

    /// <summary>The album being dragged from this menu (also when a drop target cannot read the data of the drag).</summary>
    private string? _draggedAlbum;

    /// <summary>A closed folder the mouse rests on while something is dragged opens after a moment, so the album inside it can be reached.</summary>
    private readonly DispatcherTimer _openWhileDragging = new() { Interval = TimeSpan.FromMilliseconds(700) };

    private readonly ScrollViewer _scroll = new();

    private string? _dragOver;

    /// <summary>True right after a drag: the click the release makes does not open the album.</summary>
    private bool _justDragged;

    private double _windowWidth = 1280;
    private TopLevel? _topLevel;

    public PhotoSidebar()
    {
        BorderThickness = new Thickness(0, 0, 1, 0);
        this.Use(BackgroundProperty, "Mat.NavBg");
        this.Use(BorderBrushProperty, "Mat.Border");
        var command = Ui.CommandKey.Name;
        _main.Children.Add(Item(AllKey, "image", T("Alle Fotos", "All photos"), $"{command}+1"));
        _main.Children.Add(Item(FavoritesKey, "heart", T("Favoriten", "Favorites"), $"{command}+2"));
        _main.Children.Add(Item(EditedKey, "sliders", T("Bearbeitet", "Edited")));
        _main.Children.Add(Item(ExploreKey, "compass", T("Entdecken", "Explore")));
        var albumsItem = Item(AlbumsKey, "folder", T("Alben", "Albums"), $"{command}+3");
        AcceptDrop(albumsItem, NewAlbumKey, "");
        AcceptDrop(_addAlbum, NewAlbumKey, null);
        _albumsHeader = Header(albumsItem, _addAlbum);
        _collectionsHeader = Header(Item(CollectionsKey, "layers", T("Sammlungen", "Collections"), $"{command}+4"), _addCollection);
        _addAlbum.Click += (_, _) => AddAlbumRequested?.Invoke(this, EventArgs.Empty);
        _addCollection.Click += (_, _) => AddCollectionRequested?.Invoke(this, EventArgs.Empty);
        _bottom.Children.Add(Item(LibrariesKey, "database", T("Bibliotheken", "Libraries")));
        _bottom.Children.Add(Line());
        _bottom.Children.Add(Item(SettingsKey, "settings", T("Einstellungen", "Settings"), $"{command}+,"));

        var scrolled = new StackPanel
        {
            Children = { _main, Line(), _albumsHeader, _albums, new Border { Height = 8 }, _collectionsHeader, _collections },
        };
        _scroll.Content = scrolled;
        _scroll.HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        _scroll.Margin = new Thickness(0, 0, -8, 0);
        _scroll.Padding = new Thickness(0, 0, 8, 0);
        _scroll.AddHandler(DragDrop.DragOverEvent, (_, e) => ScrollWhileDragging(e.GetPosition(_scroll).Y), Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        _openWhileDragging.Tick += (_, _) => OpenDraggedOver();

        _version.Themed("MatButton.Link");
        _version.Content = _versionText;
        _version.Click += (_, _) => AboutRequested?.Invoke(this, EventArgs.Empty);
        _update.Themed("MatButton.Link");
        _update.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new MatIcon { Icon = "download", Size = 16 }, _updateText } };
        _update.Click += (_, _) => UpdateRequested?.Invoke(this, EventArgs.Empty);
        _fold.Themed("MatButton.Icon");
        _fold.Click += (_, _) => IsFolded = !IsFolded;
        var versionRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { _version, Ui.Cell(_fold, 0, 1) } };
        var foot = new StackPanel { Children = { _foot, _update, versionRow } };

        // Bibliotheken and Einstellungen follow right below the views, albums and collections: a short menu leaves its room below them, above the
        // state and the version – never between Sammlungen and Bibliotheken; a long one scrolls and they stay on screen
        var dock = new DockPanel { Margin = new Thickness(12, 14, 12, 12) };
        dock.Children.Add(Ui.Docked(foot, Dock.Bottom));
        dock.Children.Add(new MenuPanel { Children = { _scroll, new StackPanel { Children = { Line(), _bottom } } } });
        Child = dock;
        AutomationProperties.SetName(this, T("Menü", "Menu"));
        Refresh();
    }

    /// <summary>An item was chosen: its key (<see cref="AllKey"/> …, <c>album:2024/2024.07.14 Sommer</c>, <c>collection:&lt;id&gt;</c>).</summary>
    public event EventHandler<string>? Navigate;

    public event EventHandler? AboutRequested;

    public event EventHandler? UpdateRequested;

    public event EventHandler? AddAlbumRequested;

    public event EventHandler? AddCollectionRequested;

    /// <summary>Photos were dropped on an album (its path) or a collection (key <c>collection:&lt;id&gt;</c>).</summary>
    public event EventHandler<(string Key, IReadOnlyList<long> Ids)>? PhotosDropped;

    /// <summary>An album (its path) was dropped on a folder it can go to (its path; "" = "Oberste Ebene").</summary>
    public event EventHandler<(string Album, string Into)>? AlbumDropped;

    /// <summary>Whether an album (its path) can go to a place ("" = "Oberste Ebene") now; null: albums are not dragged (a library that is only read).</summary>
    public Func<string, string, bool>? CanMoveAlbum { get; set; }

    /// <summary>Whether an album (its path) can be dragged at all – not a year folder, which keeps its place; null: every album while albums can be moved.</summary>
    public Func<string, bool>? CanDragAlbum { get; set; }

    /// <summary>The menu of an album (its path): Umbenennen, Verschieben nach … – empty: it has none.</summary>
    internal Func<string, IReadOnlyList<Control>>? AlbumMenu { get; set; }

    public event EventHandler<bool>? FoldChanged;

    public MatTitleBar? TitleBar { get; set; }

    public string Version { get; set; } = "0.0.0";

    public string Channel { get; set; } = MatVersion.Release;

    public string FoldShortcut { get; set; } = "";

    public Button VersionButton => _version;

    public Button FoldButton => _fold;

    /// <summary>The state of the library and the cloud above the version.</summary>
    public Control? Foot
    {
        get => _foot.Content as Control;
        set => _foot.Content = value;
    }

    /// <summary>The version of an update that waits (a link above the version), or null.</summary>
    public string? UpdateVersion
    {
        get => _update.IsVisible ? _updateText.Text : null;
        set
        {
            _update.IsVisible = value is not null;
            _updateText.Text = value is null ? "" : F("Update auf {0}", "Update to {0}", value);
            Refresh();
        }
    }

    public bool IsFolded
    {
        get => _isFolded;
        set
        {
            if (_isFolded == value)
            {
                return;
            }

            _isFolded = value;
            Refresh();
            ApplyWindowWidth(_windowWidth);
            FoldChanged?.Invoke(this, value);
        }
    }

    /// <summary>The key of the item shown now (its item has the accent tint), or null.</summary>
    public string? Current
    {
        get => _current;
        set
        {
            _current = value;
            foreach (var (key, item) in _items)
            {
                item.IsCurrent = key == value;
            }
        }
    }

    /// <summary>The item of a key (tests).</summary>
    public MatNavItem? ItemOf(string key) => _items.GetValueOrDefault(key);

    /// <summary>Shows the albums of the library as a tree of their folders.</summary>
    public void ShowAlbums(IReadOnlyList<AlbumRecord> albums)
    {
        _albumRecords = albums;
        if (_expanded.Count == 0 && albums.Count > 0)
        {
            // the newest year is open at first
            var newest = albums.Select(album => album.Path.Split('/')[0]).Where(first => albums.Any(album => album.Path.StartsWith(first + "/", StringComparison.Ordinal)))
                .OrderByDescending(first => first, StringComparer.Ordinal).FirstOrDefault();
            if (newest is not null)
            {
                _expanded.Add(newest);
            }
        }

        BuildAlbums();
    }

    public void ShowCollections(IReadOnlyList<PhotoCollection> collections)
    {
        _collectionRecords = collections;
        foreach (var key in _items.Keys.Where(key => key.StartsWith(CollectionPrefix, StringComparison.Ordinal)).ToList())
        {
            _items.Remove(key);
        }

        _collections.Children.Clear();
        foreach (var collection in collections.OrderBy(collection => collection.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var item = Item(CollectionPrefix + collection.Id.ToString("D"), collection.IsSmart ? "sparkles" : "layers", collection.Name, isSmall: true);
            item.Margin = new Thickness(14, 0, 0, 0);
            if (!collection.IsSmart)
            {
                AcceptDrop(item, CollectionPrefix + collection.Id.ToString("D"), null);
            }

            _collections.Children.Add(item);
        }

        Refresh();
    }

    /// <summary>Opens the folders above an album (when it is shown from somewhere else).</summary>
    public void Reveal(string albumPath)
    {
        var parts = albumPath.Split('/');
        for (var length = 1; length < parts.Length; length++)
        {
            _expanded.Add(string.Join('/', parts.Take(length)));
        }

        BuildAlbums();
    }

    public void ApplyWindowWidth(double windowWidth)
    {
        _windowWidth = windowWidth;
        Width = MatNav.WidthFor(_isFolded, windowWidth);
        if (TitleBar is not null)
        {
            TitleBar.BrandWidth = Width;
            TitleBar.IsNameVisible = !_isFolded || OperatingSystem.IsMacOS();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null)
        {
            _topLevel.SizeChanged += OnTopLevelSizeChanged;
            ApplyWindowWidth(_topLevel.ClientSize.Width > 0 ? _topLevel.ClientSize.Width : _windowWidth);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null)
        {
            _topLevel.SizeChanged -= OnTopLevelSizeChanged;
            _topLevel = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OnTopLevelSizeChanged(object? sender, SizeChangedEventArgs e) => ApplyWindowWidth(e.NewSize.Width);

    private void BuildAlbums()
    {
        foreach (var key in _items.Keys.Where(key => key.StartsWith(AlbumPrefix, StringComparison.Ordinal)).ToList())
        {
            _items.Remove(key);
        }

        _albums.Children.Clear();
        var root = new Node("", "");
        foreach (var album in _albumRecords)
        {
            var node = root;
            var parts = album.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (var index = 0; index < parts.Length; index++)
            {
                var path = string.Join('/', parts.Take(index + 1));
                if (!node.Children.TryGetValue(parts[index], out var child))
                {
                    child = new Node(parts[index], path);
                    node.Children[parts[index]] = child;
                }

                node = child;
            }

            node.Album = album;
        }

        AddNodes(root, 0);
        Refresh();
    }

    private void AddNodes(Node parent, int depth)
    {
        // years and dated albums: the newest first; other names by the alphabet
        var children = parent.Children.Values.OrderByDescending(node => node.Album?.Date ?? (int.TryParse(node.Name, out var year) ? new DateOnly(Math.Clamp(year, 1, 9999), 1, 1) : DateOnly.MinValue))
            .ThenBy(node => node.Name, StringComparer.CurrentCultureIgnoreCase);
        foreach (var node in children)
        {
            var hasChildren = node.Children.Count > 0;
            var isOpen = _expanded.Contains(node.Path);
            var icon = hasChildren ? (isOpen ? "chevron-down" : "chevron-right") : "image";
            var item = Item(AlbumPrefix + node.Path, icon, node.Name, isSmall: true);
            item.Margin = new Thickness(14 + depth * 14, 0, 0, 0);
            var count = node.Album?.PhotoCount ?? 0;
            ToolTip.SetTip(item, count > 0 ? $"{node.Name} · {Formats.Count(count)} {(count == 1 ? T("Foto", "photo") : T("Fotos", "photos"))}" : node.Name);
            if (hasChildren)
            {
                var path = node.Path;
                item.Click += (_, _) =>
                {
                    if (!_expanded.Remove(path))
                    {
                        _expanded.Add(path);
                    }

                    BuildAlbums();
                };
            }

            AcceptDrop(item, node.Path, node.Path);
            if (node.Album is not null)
            {
                AllowAlbumDrag(item, node.Path);
                item.ContextMenu = MenuOf(node.Path);
            }

            _albums.Children.Add(item);
            if (hasChildren && isOpen)
            {
                AddNodes(node, depth + 1);
            }
        }
    }

    private ContextMenu MenuOf(string path)
    {
        var menu = new ContextMenu();
        menu.Opening += (_, e) =>
        {
            menu.Items.Clear();
            foreach (var entry in AlbumMenu?.Invoke(path) ?? [])
            {
                menu.Items.Add(entry);
            }

            e.Cancel = menu.Items.Count == 0;
        };
        return menu;
    }

    private MatNavItem Item(string key, string icon, string label, string? shortcut = null, bool isSmall = false)
    {
        var item = new MatNavItem(icon, label, shortcut) { IsCurrent = key == _current, IsFolded = _isFolded };
        if (isSmall)
        {
            item.MinHeight = 30;
            item.FontWeight = FontWeight.Normal;
        }

        item.Click += (_, _) =>
        {
            if (_justDragged)
            {
                return;
            }

            Current = key;
            Navigate?.Invoke(this, key);
        };
        _items[key] = item;
        return item;
    }

    /// <summary>
    /// What a drag may do over an item: photos move onto an album (and are added to a collection), an album moves into a folder it can go to
    /// (<paramref name="albumTarget"/>, "" = "Oberste Ebene") – nothing elsewhere: no photos on a year folder that has none itself, they would be in no album.
    /// </summary>
    internal DragDropEffects DropEffect(IDataTransfer data, string? photoKey, string? albumTarget)
    {
        if (photoKey is not null && data.Contains(PhotoIdsFormat))
        {
            return photoKey.StartsWith(CollectionPrefix, StringComparison.Ordinal) ? DragDropEffects.Copy
                : photoKey == NewAlbumKey ? (LibraryService.CanWrite ? DragDropEffects.Move : DragDropEffects.None)
                : AlbumService.CanTakePhotos(photoKey) ? DragDropEffects.Move : DragDropEffects.None;
        }

        return albumTarget is not null && DraggedAlbum(data) is { } album && CanMoveAlbum?.Invoke(album, albumTarget) == true ? DragDropEffects.Move : DragDropEffects.None;
    }

    /// <summary>The path of the album a drag carries (null: none).</summary>
    private string? DraggedAlbum(IDataTransfer data) => data.Contains(AlbumPathFormat) ? data.TryGetValue(AlbumPathFormat) ?? _draggedAlbum : null;

    /// <summary>
    /// What an item takes: photos (<paramref name="photoKey"/>: the album they move to, a collection they are added to, <see cref="NewAlbumKey"/>) and albums (<paramref name="albumTarget"/>:
    /// the folder they move into, "" = "Oberste Ebene") – an album only where it can go, so nothing shows a drop that would not happen.
    /// </summary>
    private void AcceptDrop(Control item, string? photoKey, string? albumTarget)
    {
        DragDrop.SetAllowDrop(item, true);
        item.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = DropEffect(e.DataTransfer, photoKey, albumTarget);
            e.Handled = true;
        });
        item.AddHandler(DragDrop.DragEnterEvent, (_, e) =>
        {
            // the row it would go to is marked
            if (DropEffect(e.DataTransfer, photoKey, albumTarget) != DragDropEffects.None)
            {
                item.Use(BackgroundProperty, "Mat.AccentSoftStrong");
            }

            _dragOver = albumTarget;
            _openWhileDragging.Stop();
            _openWhileDragging.Start();
        });
        item.AddHandler(DragDrop.DragLeaveEvent, (_, _) => EndDragOver(item));
        item.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            EndDragOver(item);
            e.Handled = true;
            if (photoKey is not null && e.DataTransfer.TryGetValue(PhotoIdsFormat) is { } text)
            {
                if (DropEffect(e.DataTransfer, photoKey, null) == DragDropEffects.None)
                {
                    return;
                }

                var ids = text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).ToList();
                PhotosDropped?.Invoke(this, (photoKey, ids));
            }
            else if (albumTarget is not null && DraggedAlbum(e.DataTransfer) is { } album && DropEffect(e.DataTransfer, null, albumTarget) == DragDropEffects.Move)
            {
                AlbumDropped?.Invoke(this, (album, albumTarget));
            }
        });
    }

    private void EndDragOver(Control item)
    {
        item.ClearValue(BackgroundProperty);
        _openWhileDragging.Stop();
        _dragOver = null;
    }

    /// <summary>The mouse rested on an item during a drag: a closed folder opens (the tests do not wait for the timer).</summary>
    internal void OpenDraggedOver()
    {
        _openWhileDragging.Stop();
        if (_dragOver is { Length: > 0 } path && _albumRecords.Any(album => album.Path.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)) && _expanded.Add(path))
        {
            BuildAlbums();
        }
    }

    /// <summary>Near its upper and lower edge the menu scrolls under a drag: an album out of sight can be reached.</summary>
    private void ScrollWhileDragging(double y)
    {
        const double edge = 28;
        var step = y < edge ? -edge : y > _scroll.Bounds.Height - edge ? edge : 0;
        if (step != 0)
        {
            _scroll.Offset = _scroll.Offset.WithY(Math.Clamp(_scroll.Offset.Y + step, 0, Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height)));
        }
    }

    /// <summary>Whether a drag of this album node starts: while albums can be moved, and not for one that keeps its place (<see cref="CanDragAlbum"/>).</summary>
    internal bool CanDrag(string path) => CanMoveAlbum is not null && CanDragAlbum?.Invoke(path) != false;

    /// <summary>An album node can be dragged (onto another album, a folder or "Alben") while albums can be moved.</summary>
    private void AllowAlbumDrag(Control item, string path)
    {
        item.AddHandler(PointerPressedEvent, (_, e) =>
        {
            _albumPress = e.GetCurrentPoint(item).Properties.IsLeftButtonPressed && CanDrag(path) ? (e.GetPosition(this), path, item) : null;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        item.AddHandler(PointerReleasedEvent, (_, _) => _albumPress = null, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        item.AddHandler(PointerMovedEvent, async (_, e) =>
        {
            if (_albumPress is not { } press || press.Item != item || CanMoveAlbum is null)
            {
                return;
            }

            var position = e.GetPosition(this);
            if (Math.Abs(position.X - press.Start.X) < 8 && Math.Abs(position.Y - press.Start.Y) < 8)
            {
                return;
            }

            _albumPress = null;
            _draggedAlbum = press.Path;
            _justDragged = true;
            try
            {
                var data = new DataTransfer();
                data.Add(DataTransferItem.Create(AlbumPathFormat, press.Path));
                await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move);
            }
            finally
            {
                _draggedAlbum = null;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => _justDragged = false, Avalonia.Threading.DispatcherPriority.Background);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void Refresh()
    {
        foreach (var item in _items.Values)
        {
            item.IsFolded = _isFolded;
        }

        // folded: the rail shows the views and the list pages; the trees need the room of the open menu
        _albums.IsVisible = _collections.IsVisible = !_isFolded;
        _addAlbum.IsVisible = _addCollection.IsVisible = !_isFolded;
        _versionText.Text = _isFolded ? Version.Split('-')[0] : MatVersion.Format(Version, Channel);
        ToolTip.SetTip(_version, MatVersion.Format(Version, Channel));
        _update.IsVisible = _updateText.Text is { Length: > 0 };
        _fold.Content = new MatIcon { Icon = "sidebar", Size = 18 };
        ToolTip.SetTip(_fold, _isFolded ? F("Menü öffnen ({0})", "Open menu ({0})", FoldShortcut) : F("Menü einklappen ({0})", "Collapse menu ({0})", FoldShortcut));
        AutomationProperties.SetName(_fold, _isFolded ? T("Menü öffnen", "Open menu") : T("Menü einklappen", "Collapse menu"));
        Grid.SetColumn(_fold, _isFolded ? 0 : 1);
        _version.IsVisible = !_isFolded;
    }

    private static Control Header(MatNavItem item, Button add) => new Grid
    {
        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
        Children = { item, Ui.Cell(add, 0, 1) },
    };

    private static Button AddButton(string name)
    {
        var button = new Button { Content = new MatIcon { Icon = "plus", Size = 16 }, Padding = new Thickness(6), VerticalAlignment = VerticalAlignment.Center }.Themed("MatButton.Icon");
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }

    private static Border Line() => new Border { Height = 1, Margin = new Thickness(12, 8, 12, 8) }.Use(Border.BackgroundProperty, "Mat.Border");

    /// <summary>
    /// The scrolled part (child 0) as tall as its content but at most the room the part below it (child 1) leaves; the part below right after it.
    /// </summary>
    private sealed class MenuPanel : Panel
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            var (scrolled, below) = (Children[0], Children[1]);
            below.Measure(availableSize.WithHeight(double.PositiveInfinity));
            scrolled.Measure(availableSize.WithHeight(Math.Max(0, availableSize.Height - below.DesiredSize.Height)));
            return new Size(Math.Max(scrolled.DesiredSize.Width, below.DesiredSize.Width), scrolled.DesiredSize.Height + below.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var (scrolled, below) = (Children[0], Children[1]);
            var height = Math.Min(scrolled.DesiredSize.Height, Math.Max(0, finalSize.Height - below.DesiredSize.Height));
            scrolled.Arrange(new Rect(0, 0, finalSize.Width, height));
            below.Arrange(new Rect(0, height, finalSize.Width, below.DesiredSize.Height));
            return finalSize;
        }
    }

    private sealed class Node(string name, string path)
    {
        public string Name { get; } = name;

        public string Path { get; } = path;

        public AlbumRecord? Album { get; set; }

        public Dictionary<string, Node> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}

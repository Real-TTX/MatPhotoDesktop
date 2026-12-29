using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;

namespace MatPhoto.Controls;

/// <summary>
/// The photos of a view as a grid of thumbnails (Lightroom's grid, Apple's Fotos): virtualised by rows, so a library of 100.000 photos scrolls like one of 100. A click
/// chooses a photo, Ctrl/Cmd adds or removes one, Shift a range; the arrow keys move, Ctrl/Cmd+A chooses all, a double click or Enter opens the photo
/// (<see cref="Activated"/>). The marks (stars, favourite, rejected, colour) show on each tile; a rejected photo is dimmed.
/// </summary>
public sealed class PhotoGrid : UserControl
{
    public const double Gap = 8;
    private const double EdgePadding = 4;

    private readonly ItemsControl _rows = new();
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly HashSet<long> _selected = [];
    private readonly HashSet<PhotoTile> _tiles = [];
    private readonly Dictionary<long, int> _indexOf = [];
    private List<PhotoRecord> _photos = [];
    private int _columns;
    private double _cell;
    private double _tileSize = 180;
    private int _current = -1;
    private int _anchor = -1;

    /// <summary>A chosen photo pressed among several: they stay chosen for a drag; let go without one, only this photo is chosen.</summary>
    private long? _pressed;

    public PhotoGrid()
    {
        Focusable = true;
        _rows.ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel());
        _rows.ItemTemplate = new FuncDataTemplate<PhotoRow>((row, _) => row is null ? new Panel() : BuildRow(row), supportsRecycling: false);
        _rows.Margin = new Thickness(EdgePadding);
        _scroll.Content = _rows;
        Content = _scroll;
        AutomationProperties.SetName(this, T("Fotos", "Photos"));
        SizeChanged += (_, _) => Layout();
        KeyDown += OnKeyDown;

        // here, not at the tile: a grid built anew between press and release has other tiles
        AddHandler(PointerReleasedEvent, (_, _) => EndPress(), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>The chosen photos changed (or the current one).</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>A photo was opened (double click, Enter).</summary>
    public event EventHandler<PhotoRecord>? Activated;

    public IReadOnlyList<PhotoRecord> Photos => _photos;

    /// <summary>The ids of the chosen photos.</summary>
    public IReadOnlyCollection<long> SelectedIds => _selected;

    /// <summary>The chosen photos in the order of the view.</summary>
    public IReadOnlyList<PhotoRecord> SelectedPhotos => [.. _photos.Where(photo => _selected.Contains(photo.Id))];

    /// <summary>The photo with the focus (the last one clicked); its information shows in the panel.</summary>
    public PhotoRecord? Current => _current >= 0 && _current < _photos.Count ? _photos[_current] : null;

    /// <summary>The number of columns as laid out now.</summary>
    public int Columns => Math.Max(1, _columns);

    /// <summary>The edge of a tile wished for; the tiles grow a little so that the rows fill the width.</summary>
    public double TileSize
    {
        get => _tileSize;
        set
        {
            _tileSize = Math.Clamp(value, 80, 600);
            _columns = 0;
            Layout();
        }
    }

    /// <summary>
    /// A rejected photo shows dimmed (an album, a collection); a view of rejected photos only (Abgelehnt, the filter "Abgelehnte") shows them as they are. Takes
    /// effect with the next <see cref="SetPhotos"/>.
    /// </summary>
    public bool DimsRejected { get; set; } = true;

    /// <summary>Tests: the tiles on screen now.</summary>
    internal IReadOnlyCollection<PhotoTile> TilesShown => _tiles;

    /// <summary>Shows these photos; the chosen ones that are still there stay chosen, the place in the grid stays where it can.</summary>
    public void SetPhotos(IReadOnlyList<PhotoRecord> photos)
    {
        var currentId = Current?.Id;
        _photos = [.. photos];
        _indexOf.Clear();
        for (var index = 0; index < _photos.Count; index++)
        {
            _indexOf[_photos[index].Id] = index;
        }

        _selected.IntersectWith(_indexOf.Keys);
        _current = currentId is { } id && _indexOf.TryGetValue(id, out var currentIndex) ? currentIndex : _selected.Count > 0 ? _indexOf[_selected.First()] : -1;
        _anchor = _current;
        Rebuild(keepOffset: true);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>New marks or a new development of photos that are shown: the tiles change without building the grid again.</summary>
    public void Replace(IEnumerable<PhotoRecord> changed)
    {
        foreach (var photo in changed)
        {
            if (_indexOf.TryGetValue(photo.Id, out var index))
            {
                _photos[index] = photo;
            }
        }

        foreach (var tile in _tiles)
        {
            if (_indexOf.TryGetValue(tile.Photo.Id, out var index) && !ReferenceEquals(_photos[index], tile.Photo))
            {
                tile.SetPhoto(_photos[index]);
            }
        }

        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SelectAll()
    {
        _selected.Clear();
        _selected.UnionWith(_indexOf.Keys);
        if (_current < 0 && _photos.Count > 0)
        {
            _current = 0;
        }

        Changed();
    }

    public void ClearSelection()
    {
        _selected.Clear();
        Changed();
    }

    /// <summary>Chooses one photo (and only it) and scrolls it into sight.</summary>
    public void Select(long id)
    {
        if (!_indexOf.TryGetValue(id, out var index))
        {
            return;
        }

        _selected.Clear();
        _selected.Add(id);
        _current = _anchor = index;
        ScrollTo(index);
        Changed();
    }

    /// <summary>Scrolls the photo at this place of the view into sight.</summary>
    public void ScrollTo(int index)
    {
        if (index < 0 || index >= _photos.Count || _columns == 0)
        {
            return;
        }

        var rowHeight = _cell + Gap;
        var top = index / _columns * rowHeight + EdgePadding;
        var offset = _scroll.Offset.Y;
        if (top < offset)
        {
            _scroll.Offset = new Vector(0, top);
        }
        else if (top + rowHeight > offset + _scroll.Viewport.Height)
        {
            _scroll.Offset = new Vector(0, Math.Max(0, top + rowHeight - _scroll.Viewport.Height));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus(NavigationMethod.Pointer);
    }

    // ---------------------------------------------------------------------------------------------------------------- layout

    private void Layout()
    {
        var width = Bounds.Width - EdgePadding * 2 - 14; // room for the scroll bar
        if (width <= 0)
        {
            return;
        }

        var columns = Math.Max(1, (int)((width + Gap) / (_tileSize + Gap)));
        var cell = Math.Floor((width - (columns - 1) * Gap) / columns);
        if (columns == _columns && Math.Abs(cell - _cell) < 0.5)
        {
            return;
        }

        var firstIndex = _columns > 0 && _cell > 0 ? (int)(_scroll.Offset.Y / (_cell + Gap)) * _columns : 0;
        _columns = columns;
        _cell = cell;
        Rebuild(keepOffset: false);
        if (firstIndex > 0)
        {
            Dispatcher.UIThread.Post(() => _scroll.Offset = new Vector(0, firstIndex / _columns * (_cell + Gap)), DispatcherPriority.Loaded);
        }
    }

    private void Rebuild(bool keepOffset)
    {
        if (_columns == 0)
        {
            return;
        }

        var offset = _scroll.Offset;
        var rows = new List<PhotoRow>((_photos.Count + _columns - 1) / _columns);
        for (var start = 0; start < _photos.Count; start += _columns)
        {
            rows.Add(new PhotoRow(start, Math.Min(_columns, _photos.Count - start)));
        }

        _rows.ItemsSource = rows;
        if (keepOffset)
        {
            Dispatcher.UIThread.Post(() => _scroll.Offset = offset, DispatcherPriority.Loaded);
        }
    }

    private Control BuildRow(PhotoRow row)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Gap, Margin = new Thickness(0, 0, 0, Gap), Height = _cell };
        for (var index = row.Start; index < row.Start + row.Count && index < _photos.Count; index++)
        {
            var tile = new PhotoTile(_photos[index], _cell, DimsRejected);
            tile.SetState(_selected.Contains(_photos[index].Id), index == _current);
            tile.AttachedToVisualTree += (_, _) => _tiles.Add(tile);
            tile.DetachedFromVisualTree += (_, _) => _tiles.Remove(tile);
            tile.PointerPressed += OnTilePressed;
            tile.DoubleTapped += (_, _) => Activated?.Invoke(this, tile.Photo);
            panel.Children.Add(tile);
        }

        return panel;
    }

    // ---------------------------------------------------------------------------------------------------------------- choosing

    /// <summary>A drag of the chosen photos starts: letting go of it chooses nothing.</summary>
    internal void KeepSelection() => _pressed = null;

    private void EndPress()
    {
        if (_pressed is { } photo && _indexOf.TryGetValue(photo, out var index))
        {
            _selected.Clear();
            _selected.Add(photo);
            _current = _anchor = index;
            Changed();
        }

        _pressed = null;
    }

    private void OnTilePressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = null;
        if (sender is not PhotoTile tile || !_indexOf.TryGetValue(tile.Photo.Id, out var index))
        {
            return;
        }

        var point = e.GetCurrentPoint(tile);
        var command = e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (point.Properties.IsRightButtonPressed)
        {
            // the context menu acts on the chosen photos: a photo outside the choice becomes the choice
            if (!_selected.Contains(tile.Photo.Id))
            {
                _selected.Clear();
                _selected.Add(tile.Photo.Id);
            }

            _current = index;
            Changed();
            return;
        }

        if (e.ClickCount > 1)
        {
            return;
        }

        if (shift && _anchor >= 0)
        {
            if (!command)
            {
                _selected.Clear();
            }

            var (from, to) = _anchor <= index ? (_anchor, index) : (index, _anchor);
            for (var each = from; each <= to; each++)
            {
                _selected.Add(_photos[each].Id);
            }
        }
        else if (command)
        {
            if (!_selected.Remove(tile.Photo.Id))
            {
                _selected.Add(tile.Photo.Id);
            }

            _anchor = index;
        }
        else if (_selected.Count > 1 && _selected.Contains(tile.Photo.Id))
        {
            _pressed = tile.Photo.Id;
        }
        else
        {
            _selected.Clear();
            _selected.Add(tile.Photo.Id);
            _anchor = index;
        }

        _current = index;
        Changed();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_photos.Count == 0)
        {
            return;
        }

        var command = e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var rowsPerPage = Math.Max(1, (int)(_scroll.Viewport.Height / Math.Max(1, _cell + Gap)));

        // Ctrl/Cmd+← → turn the chosen photos (the page does it, as the photo view does); AltGr (Ctrl+Alt) is no command
        var turns = command && !e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        int? target = e.Key switch
        {
            Key.Left when !turns => _current - 1,
            Key.Right when !turns => _current + 1,
            Key.Up => _current - Columns,
            Key.Down => _current + Columns,
            Key.Home => 0,
            Key.End => _photos.Count - 1,
            Key.PageUp => _current - Columns * rowsPerPage,
            Key.PageDown => _current + Columns * rowsPerPage,
            _ => null,
        };
        if (target is { } next)
        {
            e.Handled = true;
            MoveTo(Math.Clamp(next, 0, _photos.Count - 1), shift);
            return;
        }

        if (e.Key == Key.A && command)
        {
            e.Handled = true;
            SelectAll();
        }
        else if (e.Key == Key.Enter && Current is { } current)
        {
            e.Handled = true;
            Activated?.Invoke(this, current);
        }
    }

    private void MoveTo(int index, bool extend)
    {
        if (_current < 0)
        {
            index = 0;
        }

        if (extend && _anchor >= 0)
        {
            _selected.Clear();
            var (from, to) = _anchor <= index ? (_anchor, index) : (index, _anchor);
            for (var each = from; each <= to; each++)
            {
                _selected.Add(_photos[each].Id);
            }
        }
        else
        {
            _selected.Clear();
            _selected.Add(_photos[index].Id);
            _anchor = index;
        }

        _current = index;
        ScrollTo(index);
        Changed();
    }

    private void Changed()
    {
        foreach (var tile in _tiles)
        {
            tile.SetState(_selected.Contains(tile.Photo.Id), _indexOf.TryGetValue(tile.Photo.Id, out var index) && index == _current);
        }

        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed record PhotoRow(int Start, int Count);
}

/// <summary>One photo in the grid: the thumbnail on a quiet square, the marks at its edges.</summary>
public sealed class PhotoTile : Border
{
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly MatIcon _flag = new() { Size = 16, IsVisible = false };
    private readonly MatIcon _edited = new() { Icon = "sliders", Size = 14, IsVisible = false };
    private readonly MatIcon _video = new() { Icon = "play", Size = 28, IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsFilled = true };
    private readonly TextBlock _stars = new() { FontSize = 12, IsVisible = false };
    private readonly Border _label = new() { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), IsVisible = false };
    private readonly TextBlock _raw = new() { Text = "RAW", FontSize = 10, FontWeight = FontWeight.SemiBold, IsVisible = false };
    private readonly TextBlock _duration = new() { FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _durationBadge = new() { Padding = new Thickness(6, 1, 7, 1), CornerRadius = new CornerRadius(8), IsVisible = false, Background = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)) };
    private readonly bool _dimsRejected;
    private CancellationTokenSource? _loading;

    public PhotoTile(PhotoRecord photo, double size, bool dimsRejected = true)
    {
        Photo = photo;
        _dimsRejected = dimsRejected;
        Width = size;
        Height = size;
        CornerRadius = new CornerRadius(10);
        BorderThickness = new Thickness(2);
        BorderBrush = Brushes.Transparent;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        this.Use(BackgroundProperty, "Mat.Surface2");
        _image.Margin = new Thickness(size > 140 ? 10 : 6);
        _flag.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        _edited.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        _video.Foreground = Brushes.White;
        _stars.Use(TextBlock.ForegroundProperty, "Mat.Warning");
        _raw.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");

        var top = new DockPanel { Margin = new Thickness(8, 6), VerticalAlignment = VerticalAlignment.Top };
        top.Children.Add(Ui.Docked(_flag, Dock.Right));
        top.Children.Add(Ui.Docked(_edited, Dock.Left));
        var bottom = new DockPanel { Margin = new Thickness(8, 4), VerticalAlignment = VerticalAlignment.Bottom };
        bottom.Children.Add(Ui.Docked(_raw, Dock.Right));

        // a video: its length where "RAW" goes (a video is never RAW) – on the picture, so white on a shade of black
        _durationBadge.Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            Children = { new MatIcon { Icon = "play", Size = 10, IsFilled = true, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center }, _duration },
        };
        bottom.Children.Add(Ui.Docked(_durationBadge, Dock.Right));
        bottom.Children.Add(Ui.Docked(_label, Dock.Left));
        _label.Margin = new Thickness(0, 0, 6, 0);
        bottom.Children.Add(_stars);
        Child = new Panel { Children = { _image, _video, top, bottom } };
        Show();
    }

    public PhotoRecord Photo { get; private set; }

    /// <summary>Tests: how strong the picture shows (a rejected photo dimmed).</summary>
    internal double PictureOpacity => _image.Opacity;

    public void SetPhoto(PhotoRecord photo)
    {
        var reload = photo.EditStamp != Photo.EditStamp || photo.Modified != Photo.Modified || photo.Path != Photo.Path || photo.PictureVersion != Photo.PictureVersion;
        Photo = photo;
        Show();
        if (reload && VisualRoot is not null)
        {
            Load();
        }
    }

    public void SetState(bool isSelected, bool isCurrent)
    {
        if (isSelected)
        {
            this.Use(BackgroundProperty, "Mat.AccentSoftStrong");
            this.Use(BorderBrushProperty, isCurrent ? "Mat.Accent" : "Mat.AccentSoftStrong");
        }
        else
        {
            this.Use(BackgroundProperty, "Mat.Surface2");
            BorderBrush = Brushes.Transparent;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Load();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _loading?.Cancel();
        _loading = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void Show()
    {
        var marks = Photo.Marks;
        _stars.IsVisible = marks.Rating > 0;
        _stars.Text = new string('★', Math.Clamp(marks.Rating, 0, 5));
        _flag.IsVisible = marks.Flag != PhotoFlag.None;
        _flag.Icon = marks.Flag == PhotoFlag.Reject ? "x-circle" : "heart";
        _flag.IsFilled = marks.Flag == PhotoFlag.Pick;
        _flag.Use(MatIcon.ForegroundProperty, marks.Flag == PhotoFlag.Reject ? "Mat.DangerText" : "Mat.AccentText");
        _label.IsVisible = marks.Label != ColorLabel.None;
        _label.Background = LabelColors.Brush(marks.Label);
        _edited.IsVisible = Photo.IsEdited;
        _raw.IsVisible = Photo.IsRaw;
        var isVideo = Photo.Kind == MediaKind.Video;
        _video.IsVisible = isVideo && _image.Source is null;
        _durationBadge.IsVisible = isVideo;
        _duration.Text = Photo.ShownDurationMs is { } length ? Formats.VideoTime(length, isLength: true) : "";
        _duration.IsVisible = _duration.Text.Length > 0;
        AutomationProperties.SetName(_durationBadge, _duration.Text.Length > 0 ? $"Video, {_duration.Text}" : "Video");
        _image.Opacity = marks.Flag == PhotoFlag.Reject && _dimsRejected ? 0.4 : 1;
        AutomationProperties.SetName(this, Photo.FileName);
        ToolTip.SetTip(this, $"{Photo.FileName}\n{Photo.TakenDate.ToString("g", Formats.Culture)}");
    }

    private async void Load()
    {
        _loading?.Cancel();
        if (PhotoImages.Cached(Photo) is { } cached)
        {
            _image.Source = cached;
            _video.IsVisible = false;
            return;
        }

        var loading = _loading = new CancellationTokenSource();
        var photo = Photo;
        try
        {
            var bitmap = await PhotoImages.ThumbnailAsync(photo, loading.Token);
            if (!loading.IsCancellationRequested && ReferenceEquals(photo, Photo))
            {
                _image.Source = bitmap;
                _video.IsVisible = Photo.Kind == MediaKind.Video && bitmap is null;
                if (Photo.Kind == MediaKind.Video && Photo.DurationMs is null && CatalogService.Find(Photo.Id) is { DurationMs: not null } read && read.Path == Photo.Path)
                {
                    // the poster's read brought the length into the index: the badge comes with the tile
                    Photo = read;
                    Show();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // scrolled away
        }
    }
}

/// <summary>The colours of the colour labels (as Lightroom: red, yellow, green, blue, purple) and their names (German or English, shown only).</summary>
internal static class LabelColors
{
    public static readonly ColorLabel[] All = [ColorLabel.Red, ColorLabel.Yellow, ColorLabel.Green, ColorLabel.Blue, ColorLabel.Purple];

    public static IBrush Brush(ColorLabel label) => label switch
    {
        ColorLabel.Red => new SolidColorBrush(Color.Parse("#E5484D")),
        ColorLabel.Yellow => new SolidColorBrush(Color.Parse("#F5C400")),
        ColorLabel.Green => new SolidColorBrush(Color.Parse("#30A46C")),
        ColorLabel.Blue => new SolidColorBrush(Color.Parse("#3E7BFA")),
        ColorLabel.Purple => new SolidColorBrush(Color.Parse("#8E4EC6")),
        _ => Brushes.Transparent,
    };

    public static string Name(ColorLabel label) => label switch
    {
        ColorLabel.Red => T("Rot", "Red"),
        ColorLabel.Yellow => T("Gelb", "Yellow"),
        ColorLabel.Green => T("Grün", "Green"),
        ColorLabel.Blue => T("Blau", "Blue"),
        ColorLabel.Purple => T("Lila", "Purple"),
        _ => T("Keine", "None"),
    };
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace ThixPhoto.Controls;

/// <summary>
/// The photo of the photo view, as large as it goes: fitted to the stage or zoomed – the mouse wheel zooms around the pointer, a double click switches between
/// "Einpassen" and 100 % (one pixel of the photo on one pixel of the screen), a zoomed photo is moved by dragging. Comparing shows the photo before its
/// development left of a divider that is dragged; cropping lays the crop frame over the whole photo.
/// </summary>
internal sealed class PhotoStage : Panel
{
    private const double MaxZoom = 4;
    private const double DividerGrip = 16;

    private readonly Canvas _canvas = new();
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly Image _before = new() { Stretch = Stretch.Fill, IsVisible = false };
    private readonly Border _divider = new() { Width = 2, IsVisible = false, IsHitTestVisible = false };
    private readonly Border _grip = new() { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), IsVisible = false, IsHitTestVisible = false };
    private readonly Border _beforeLabel = Badge("Vorher");
    private readonly Border _afterLabel = Badge("Nachher");
    private double? _zoom;
    private Vector _offset;
    private double _split = 0.5;
    private Point? _dragFrom;
    private Vector _offsetAtDrag;
    private bool _dragsDivider;
    private bool _isComparing;

    public PhotoStage()
    {
        ClipToBounds = true;
        Background = Brushes.Transparent;
        _divider.Background = Brushes.White;
        _grip.Background = Brushes.White;
        _grip.BoxShadow = BoxShadows.Parse("0 2 8 0 #66000000");
        _grip.Child = new MatIcon { Icon = "columns", Size = 16, Foreground = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Crop.IsVisible = false;
        _canvas.Children.Add(_image);
        _canvas.Children.Add(_before);
        _canvas.Children.Add(_divider);
        _canvas.Children.Add(_grip);
        _canvas.Children.Add(Crop);
        _canvas.Children.Add(_beforeLabel);
        _canvas.Children.Add(_afterLabel);
        Children.Add(_canvas);
        _beforeLabel.IsVisible = _afterLabel.IsVisible = false;
        SizeChanged += (_, _) => Relayout();
        PointerWheelChanged += OnWheel;
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += (_, _) => EndDrag();
        PointerCaptureLost += (_, _) => EndDrag();
        DoubleTapped += OnDoubleTapped;
    }

    /// <summary>The zoom changed (the page shows it).</summary>
    public event EventHandler? ZoomChanged;

    /// <summary>The crop frame on the photo (shown while cropping).</summary>
    public CropOverlay Crop { get; } = new();

    public IImage? Source
    {
        get => _image.Source;
        set
        {
            _image.Source = value;
            Relayout();
        }
    }

    /// <summary>The photo before its development (comparing).</summary>
    public IImage? BeforeSource
    {
        get => _before.Source;
        set => _before.Source = value;
    }

    /// <summary>The size of the photo as developed at full resolution – 100 % shows one of its pixels on one pixel of the screen.</summary>
    public Size PhotoSize { get; private set; }

    public bool IsFitted => _zoom is null;

    /// <summary>Screen pixels per pixel of the photo (also when fitted).</summary>
    public double Scale => _zoom ?? FitScale;

    /// <summary>Where the photo is on the stage.</summary>
    public Rect PictureRect { get; private set; }

    public bool IsComparing
    {
        get => _isComparing;
        set
        {
            _isComparing = value;
            _before.IsVisible = _divider.IsVisible = _grip.IsVisible = _beforeLabel.IsVisible = _afterLabel.IsVisible = value;
            Relayout();
        }
    }

    public bool IsCropping
    {
        get => Crop.IsVisible;
        set
        {
            Crop.IsVisible = value;
            if (value)
            {
                Fit();
            }
        }
    }

    private double FitScale
    {
        get
        {
            var size = Bounds.Size;
            if (PhotoSize.Width <= 0 || PhotoSize.Height <= 0 || size.Width <= 0 || size.Height <= 0)
            {
                return 1;
            }

            // a little air around a fitted photo; while cropping more, for the handles
            var margin = IsCropping ? 28 : 6;
            return Math.Min((size.Width - 2 * margin) / PhotoSize.Width, (size.Height - 2 * margin) / PhotoSize.Height);
        }
    }

    /// <summary>A new photo (or a new crop): fitted again unless <paramref name="keepZoom"/>.</summary>
    public void SetPhotoSize(Size size, bool keepZoom = false)
    {
        PhotoSize = size;
        if (!keepZoom)
        {
            _zoom = null;
            _offset = default;
        }

        Relayout();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Fit()
    {
        _zoom = null;
        _offset = default;
        Relayout();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Zooms to <paramref name="scale"/> (1 = 100 %) keeping the point <paramref name="around"/> of the stage where it is (default: the middle).</summary>
    public void ZoomTo(double scale, Point? around = null)
    {
        if (IsCropping || PhotoSize.Width <= 0)
        {
            return;
        }

        var fit = FitScale;
        if (scale <= fit * 1.001)
        {
            Fit();
            return;
        }

        scale = Math.Min(scale, MaxZoom);
        var point = around ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        var rect = PictureRect;
        var old = Scale;
        var photoX = (point.X - rect.X) / old;
        var photoY = (point.Y - rect.Y) / old;
        var width = PhotoSize.Width * scale;
        var height = PhotoSize.Height * scale;
        var left = point.X - photoX * scale;
        var top = point.Y - photoY * scale;
        _zoom = scale;
        _offset = new Vector(left - (Bounds.Width - width) / 2, top - (Bounds.Height - height) / 2);
        Relayout();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ZoomBy(double factor, Point? around = null) => ZoomTo(Scale * factor, around);

    /// <summary>Between "Einpassen" and 100 % (a photo smaller than the stage: twice its fitted size).</summary>
    public void ToggleZoom(Point? around = null)
    {
        if (IsFitted)
        {
            // 100 %; a photo smaller than the stage twice its fitted size
            ZoomTo(FitScale < 0.999 ? 1 : FitScale * 2, around);
        }
        else
        {
            Fit();
        }
    }

    private void Relayout()
    {
        var view = Bounds.Size;
        if (PhotoSize.Width <= 0 || PhotoSize.Height <= 0 || view.Width <= 0)
        {
            return;
        }

        var scale = Scale;
        var width = PhotoSize.Width * scale;
        var height = PhotoSize.Height * scale;
        var left = Place(view.Width, width, ref _offset, horizontal: true);
        var top = Place(view.Height, height, ref _offset, horizontal: false);
        PictureRect = new Rect(left, top, width, height);
        foreach (var control in new Control[] { _image, _before, Crop })
        {
            Canvas.SetLeft(control, left);
            Canvas.SetTop(control, top);
            control.Width = width;
            control.Height = height;
        }

        if (_isComparing)
        {
            var visibleLeft = Math.Max(0, left);
            var visibleRight = Math.Min(view.Width, left + width);
            var x = Math.Clamp(left + _split * width, visibleLeft, visibleRight);
            _before.Clip = new RectangleGeometry(new Rect(0, 0, Math.Max(0, x - left), height));
            var visibleTop = Math.Max(0, top);
            var visibleHeight = Math.Min(view.Height, top + height) - visibleTop;
            Canvas.SetLeft(_divider, x - 1);
            Canvas.SetTop(_divider, visibleTop);
            _divider.Height = Math.Max(0, visibleHeight);
            Canvas.SetLeft(_grip, x - 15);
            Canvas.SetTop(_grip, visibleTop + visibleHeight / 2 - 15);
            Canvas.SetLeft(_beforeLabel, visibleLeft + 12);
            Canvas.SetTop(_beforeLabel, visibleTop + 12);
            _afterLabel.Measure(Size.Infinity);
            Canvas.SetLeft(_afterLabel, visibleRight - 12 - _afterLabel.DesiredSize.Width);
            Canvas.SetTop(_afterLabel, visibleTop + 12);
        }

        Cursor = IsFitted ? Cursor.Default : new Cursor(StandardCursorType.Hand);
    }

    /// <summary>A photo smaller than the stage sits in the middle; a larger one covers it and is moved only as far as it reaches.</summary>
    private static double Place(double view, double size, ref Vector offset, bool horizontal)
    {
        var centred = (view - size) / 2;
        if (size <= view)
        {
            offset = horizontal ? new Vector(0, offset.Y) : new Vector(offset.X, 0);
            return centred;
        }

        var shift = Math.Clamp(horizontal ? offset.X : offset.Y, view - size - centred, -centred);
        offset = horizontal ? new Vector(shift, offset.Y) : new Vector(offset.X, shift);
        return centred + shift;
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (IsCropping)
        {
            return;
        }

        e.Handled = true;
        ZoomBy(e.Delta.Y > 0 ? 1.25 : 1 / 1.25, e.GetPosition(this));
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsCropping || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.ClickCount > 1)
        {
            return;
        }

        var point = e.GetPosition(this);
        var dividerX = PictureRect.X + _split * PictureRect.Width;
        _dragsDivider = _isComparing && Math.Abs(point.X - dividerX) <= DividerGrip;
        if (_dragsDivider || !IsFitted)
        {
            _dragFrom = point;
            _offsetAtDrag = _offset;
            e.Pointer.Capture(this);
            Cursor = new Cursor(_dragsDivider ? StandardCursorType.SizeWestEast : StandardCursorType.SizeAll);
            e.Handled = true;
        }
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        var point = e.GetPosition(this);
        if (_dragFrom is not { } from)
        {
            if (_isComparing && !IsCropping)
            {
                var dividerX = PictureRect.X + _split * PictureRect.Width;
                Cursor = Math.Abs(point.X - dividerX) <= DividerGrip ? new Cursor(StandardCursorType.SizeWestEast)
                    : IsFitted ? Cursor.Default : new Cursor(StandardCursorType.Hand);
            }

            return;
        }

        if (_dragsDivider)
        {
            _split = PictureRect.Width <= 0 ? 0.5 : Math.Clamp((point.X - PictureRect.X) / PictureRect.Width, 0, 1);
        }
        else
        {
            _offset = _offsetAtDrag + (point - from);
        }

        Relayout();
    }

    private void EndDrag()
    {
        if (_dragFrom is null)
        {
            return;
        }

        _dragFrom = null;
        _dragsDivider = false;
        Relayout();
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (!IsCropping)
        {
            e.Handled = true;
            ToggleZoom(e.GetPosition(this));
        }
    }

    private static Border Badge(string text)
    {
        var badge = new Border
        {
            Padding = new Thickness(10, 4),
            CornerRadius = new CornerRadius(6),
            IsHitTestVisible = false,
            Child = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = MatTokens.Type.FsSm, FontWeight = FontWeight.SemiBold },
        };
        badge.Use(Border.BackgroundProperty, "Mat.Overlay");
        return badge;
    }
}

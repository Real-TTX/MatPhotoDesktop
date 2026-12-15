using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace MatPhoto.Controls;

/// <summary>
/// The photo of the photo view, as large as it goes: fitted to the stage or zoomed – the mouse wheel zooms around the pointer (a touchpad as smoothly as it
/// scrolls, a pinch too; scrolling sideways moves a zoomed photo), a double click switches between "Einpassen" and 100 % (one pixel of the photo on one pixel of
/// the screen), a zoomed photo is moved by dragging. Comparing shows the photo before its development left of a divider that is dragged; cropping lays the crop
/// frame over the whole photo. A picture and the size of the photo it shows come together (<see cref="Show"/>), so nothing is ever stretched to another shape.
/// </summary>
internal sealed class PhotoStage : Panel
{
    /// <summary>The largest zoom: four pixels of the screen for one of the photo (a photo smaller than that fitted: twice its fitted size).</summary>
    private const double MaxZoom = 4;
    private const double DividerGrip = 16;

    /// <summary>How far a side of a smaller picture of the photo may be off its exact size: the picture and its crop are rounded to whole pixels.</summary>
    private const double Rounding = 1.01;

    private readonly Canvas _canvas = new();
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly Image _before = new() { Stretch = Stretch.Fill, IsVisible = false };
    private readonly Border _divider = new() { Width = 2, IsVisible = false, IsHitTestVisible = false };
    private readonly Border _grip = new() { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), IsVisible = false, IsHitTestVisible = false };
    private readonly Border _beforeLabel = Badge(T("Vorher", "Before"));
    private readonly Border _afterLabel = Badge(T("Nachher", "After"));
    private TopLevel? _topLevel;
    private Size _requestedSize;
    private double? _zoom;
    private Vector _offset;
    private double _split = 0.5;
    private double _dividerX;
    private Point? _dragFrom;
    private Vector _offsetAtDrag;
    private bool _dragsDivider;
    private bool _isComparing;
    private bool _isCropping;

    public PhotoStage()
    {
        ClipToBounds = true;
        Background = Brushes.Transparent;
        _divider.Background = Brushes.White;
        _grip.Background = Brushes.White;
        _grip.BoxShadow = BoxShadows.Parse("0 2 8 0 #66000000");
        _grip.Child = new MatIcon { Icon = "more-vertical", Size = 16, Foreground = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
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
        SizeChanged += (_, _) => OnSizeChanged();
        PointerWheelChanged += OnWheel;
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += (_, _) => EndDrag();
        PointerCaptureLost += (_, _) => EndDrag();
        DoubleTapped += OnDoubleTapped;
        AddHandler(Gestures.PointerTouchPadGestureMagnifyEvent, OnPinch);
    }

    /// <summary>The zoom changed (the page shows it).</summary>
    public event EventHandler? ZoomChanged;

    /// <summary>The crop frame on the photo (shown while cropping, once the whole photo is on the stage).</summary>
    public CropOverlay Crop { get; } = new();

    /// <summary>The picture on the stage (<see cref="Show"/> puts one there).</summary>
    public IImage? Source => _image.Source;

    /// <summary>The photo before its development (comparing; <see cref="ShowBefore"/> puts one there).</summary>
    public IImage? BeforeSource => _before.Source;

    /// <summary>The photo before its development shows: comparing, and its picture has the shape of the photo on the stage.</summary>
    public bool ShowsBefore => _before.IsVisible;

    /// <summary>The size of the photo as developed at full resolution – 100 % shows one of its pixels on one pixel of the screen.</summary>
    public Size PhotoSize { get; private set; }

    public bool IsFitted => _zoom is null;

    /// <summary>Units of the layout per pixel of the photo (also when fitted).</summary>
    public double Scale => _zoom ?? FitScale;

    /// <summary>Pixels of the screen per pixel of the photo: what the zoom says in per cent.</summary>
    public double PixelScale => Scale * DeviceScale;

    /// <summary>Pixels of the screen per unit of the layout (the display scaling of the system: 1.5 at 150 %).</summary>
    public double DeviceScale => _topLevel?.RenderScaling ?? TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    /// <summary>Where the photo is on the stage.</summary>
    public Rect PictureRect { get; private set; }

    public bool IsComparing
    {
        get => _isComparing;
        set
        {
            _isComparing = value;
            _divider.IsVisible = _grip.IsVisible = _afterLabel.IsVisible = value;
            ShowBeforeWhenItFits();
            Relayout();
        }
    }

    /// <summary>The crop frame is on the photo: the photo is fitted (with room for the handles) and neither zooms nor moves.</summary>
    public bool IsCropping
    {
        get => _isCropping;
        set
        {
            _isCropping = value;
            if (!value)
            {
                Crop.IsVisible = false;
            }

            Fit();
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
            var margin = _isCropping ? 28 : 6;
            return Math.Max(0.0001, Math.Min((size.Width - 2 * margin) / PhotoSize.Width, (size.Height - 2 * margin) / PhotoSize.Height));
        }
    }

    /// <summary>The largest zoom now (it follows the scaling of the screen and the size of the stage).</summary>
    private double MaxScale => Math.Max(MaxZoom / DeviceScale, FitScale * 2);

    /// <summary>
    /// A picture of the photo with the size of the photo it shows at full resolution. A picture of another shape than that size (an index that knew the size
    /// wrongly) keeps its own shape – a difference within the rounding of a smaller picture to whole pixels is none. A new photo (<paramref name="fit"/>) or
    /// another size asked for is fitted again; the same size keeps the zoom (a full-size picture for a preview, the before view). <paramref name="cropFrame"/>:
    /// the picture is the whole photo for the crop frame, which shows from now on while cropping.
    /// </summary>
    public void Show(IImage? source, Size photoSize, bool fit = false, bool cropFrame = false)
    {
        var sameSize = Math.Abs(photoSize.Width - _requestedSize.Width) < 0.5 && Math.Abs(photoSize.Height - _requestedSize.Height) < 0.5;
        _requestedSize = photoSize;
        if (source is { Size: { Width: > 0, Height: > 0 } picture } && photoSize.Width > 0 && photoSize.Height > 0 && !FitsShape(picture, photoSize))
        {
            photoSize = new Size(photoSize.Width, Math.Max(1, photoSize.Width * picture.Height / picture.Width));
        }

        _image.Source = source;
        PhotoSize = photoSize;
        Crop.IsVisible = _isCropping && cropFrame;
        ShowBeforeWhenItFits();
        if (fit || !sameSize)
        {
            _zoom = null;
            _offset = default;
            Relayout();
            ZoomChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        Relayout();
    }

    /// <summary>The picture of the photo before its development (comparing); it shows only in the shape of the photo on the stage, never stretched to another.</summary>
    public void ShowBefore(IImage? source)
    {
        _before.Source = source;
        ShowBeforeWhenItFits();
        Relayout();
    }

    public void Fit()
    {
        _zoom = null;
        _offset = default;
        Relayout();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Zooms to <paramref name="scale"/> (units of the layout per pixel of the photo) keeping the point <paramref name="around"/> of the stage where it is (default:
    /// the middle). Never smaller than fitted, never larger than <see cref="MaxZoom"/> pixels of the screen per pixel – a photo that is fitted larger than that
    /// zooms to twice its fitted size.
    /// </summary>
    public void ZoomTo(double scale, Point? around = null)
    {
        if (_isCropping || PhotoSize.Width <= 0)
        {
            return;
        }

        // zooming in never makes the photo smaller: beyond the largest zoom (the stage became smaller meanwhile) it stays where it is
        var fit = FitScale;
        var max = MaxScale;
        scale = Math.Min(scale, scale > Scale ? Math.Max(max, Scale) : max);
        if (scale <= fit * 1.001)
        {
            Fit();
            return;
        }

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

    /// <summary>Between "Einpassen" and 100 % – one pixel of the photo on one pixel of the screen (a photo smaller than the stage: twice its fitted size).</summary>
    public void ToggleZoom(Point? around = null)
    {
        if (IsFitted)
        {
            var actual = 1 / DeviceScale;
            ZoomTo(FitScale < actual * 0.999 ? actual : FitScale * 2, around);
        }
        else
        {
            Fit();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null)
        {
            _topLevel.ScalingChanged += OnScalingChanged;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null)
        {
            _topLevel.ScalingChanged -= OnScalingChanged;
            _topLevel = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>The window went to a screen of another scaling: 100 % is another number of layout units, and a zoom beyond the largest one of it comes back to it.</summary>
    private void OnScalingChanged(object? sender, EventArgs e)
    {
        if (_zoom is { } zoom && zoom > MaxScale)
        {
            ZoomTo(MaxScale);
            return;
        }

        Relayout();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The stage got larger or smaller: a zoom that is now no larger than fitted becomes "Einpassen".</summary>
    private void OnSizeChanged()
    {
        if (_zoom is { } zoom && zoom <= FitScale * 1.001)
        {
            Fit();
            return;
        }

        Relayout();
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
            _dividerX = x;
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

    /// <summary>
    /// A picture of <paramref name="picture"/> pixels has the shape of a photo of <paramref name="photoSize"/>: there is a scale that makes both sides of the
    /// photo the picture's within the rounding of a smaller picture and its crop to whole pixels (a strong crop of a preview is off by more than a per cent).
    /// </summary>
    private static bool FitsShape(Size picture, Size photoSize) =>
        (picture.Width - Rounding) / photoSize.Width <= (picture.Height + Rounding) / photoSize.Height
        && (picture.Height - Rounding) / photoSize.Height <= (picture.Width + Rounding) / photoSize.Width;

    /// <summary>The photo before its development shows while comparing – only when its picture has the shape of the photo on the stage.</summary>
    private void ShowBeforeWhenItFits()
    {
        var fits = _before.Source is { Size: { Width: > 0, Height: > 0 } picture } && PhotoSize.Width > 0 && PhotoSize.Height > 0 && FitsShape(picture, PhotoSize);
        _before.IsVisible = _beforeLabel.IsVisible = _isComparing && fits;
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

    /// <summary>
    /// The wheel zooms in proportion to how far it turned: a notch of a mouse is one step of 25 %, a touchpad sends small parts of a notch and zooms smoothly.
    /// Scrolling sideways (a swipe, a tilted wheel) moves a zoomed photo and never zooms.
    /// </summary>
    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_isCropping)
        {
            return;
        }

        var (dx, dy) = (e.Delta.X, e.Delta.Y);
        if (Math.Abs(dx) > Math.Abs(dy))
        {
            if (!IsFitted)
            {
                e.Handled = true;
                _offset += new Vector(dx * 50, 0);
                Relayout();
            }

            return;
        }

        if (dy == 0)
        {
            return;
        }

        e.Handled = true;
        ZoomBy(Math.Pow(1.25, Math.Clamp(dy, -3, 3)), e.GetPosition(this));
    }

    /// <summary>Two fingers on a touchpad pulled apart or together (macOS).</summary>
    private void OnPinch(object? sender, PointerDeltaEventArgs e)
    {
        if (_isCropping)
        {
            return;
        }

        e.Handled = true;
        ZoomBy(Math.Max(0.1, 1 + e.Delta.X), e.GetPosition(this));
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_isCropping || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.ClickCount > 1)
        {
            return;
        }

        // the divider is grabbed where it is drawn (zoomed, it stays at the edge of the stage when its place on the photo is outside)
        var point = e.GetPosition(this);
        _dragsDivider = _isComparing && Math.Abs(point.X - _dividerX) <= DividerGrip;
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
            if (_isComparing && !_isCropping)
            {
                Cursor = Math.Abs(point.X - _dividerX) <= DividerGrip ? new Cursor(StandardCursorType.SizeWestEast)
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
        if (!_isCropping)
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

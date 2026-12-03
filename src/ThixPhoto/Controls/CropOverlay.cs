using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;

namespace ThixPhoto.Controls;

/// <summary>
/// The crop frame on the photo (Zuschneiden): outside it the photo is dimmed, thirds help with the composition; corners and edges are dragged, the frame is moved
/// from inside – the whole photo and a band around it take the pointer, not only the lines drawn. With an aspect ratio the frame keeps its shape: the edge or
/// corner dragged leads, the edges across from it stay, and at the border of the photo the frame stops growing. <see cref="Frame"/> is in shares of the photo as
/// shown (0 to 1), as <c>CropLeft</c>… are.
/// </summary>
internal sealed class CropOverlay : Control, ICustomHitTest
{
    private const double MinimumShare = 0.05;

    /// <summary>The smallest crop a development has (<see cref="Core.Business.DevelopService.Validate"/>): a frame laid on is never smaller.</summary>
    private const double SmallestCrop = 0.01;
    private const double Grip = 14;

    private static readonly IBrush Dim = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0));
    private static readonly IPen FramePen = new Pen(Brushes.White, 1.5);
    private static readonly IPen ThirdsPen = new Pen(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 1);
    private static readonly IPen HandlePen = new Pen(Brushes.White, 4, lineCap: PenLineCap.Square);

    private Rect _frame = new(0, 0, 1, 1);
    private Rect _frameAtDrag;
    private Point? _dragFrom;
    private Edges _edges;

    [Flags]
    private enum Edges
    {
        None = 0,
        Left = 1,
        Top = 2,
        Right = 4,
        Bottom = 8,
        Move = 16,
    }

    public CropOverlay()
    {
        Focusable = false;
        ClipToBounds = false;
    }

    /// <summary>The frame was changed by the person.</summary>
    public event EventHandler? FrameChanged;

    /// <summary>The frame in shares of the photo: left, top, width, height.</summary>
    public Rect Frame
    {
        get => _frame;
        set
        {
            _frame = Normalize(value);
            InvalidateVisual();
        }
    }

    /// <summary>The width of the frame divided by its height in pixels of the photo; null: free.</summary>
    public double? Ratio { get; set; }

    /// <summary>The width of the photo divided by its height (for the aspect ratio).</summary>
    public double PhotoAspect { get; set; } = 1.5;

    /// <summary>The photo and the band of the grips around it take the pointer (Avalonia hits a control only where it drew, and inside the frame nothing is drawn).</summary>
    public bool HitTest(Point point) => new Rect(Bounds.Size).Inflate(Grip).Contains(point);

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        var frame = ToScreen(_frame);
        context.DrawRectangle(Dim, null, new Rect(0, 0, bounds.Width, frame.Top));
        context.DrawRectangle(Dim, null, new Rect(0, frame.Bottom, bounds.Width, bounds.Height - frame.Bottom));
        context.DrawRectangle(Dim, null, new Rect(0, frame.Top, frame.Left, frame.Height));
        context.DrawRectangle(Dim, null, new Rect(frame.Right, frame.Top, bounds.Width - frame.Right, frame.Height));
        for (var third = 1; third <= 2; third++)
        {
            var x = frame.Left + frame.Width * third / 3;
            var y = frame.Top + frame.Height * third / 3;
            context.DrawLine(ThirdsPen, new Point(x, frame.Top), new Point(x, frame.Bottom));
            context.DrawLine(ThirdsPen, new Point(frame.Left, y), new Point(frame.Right, y));
        }

        context.DrawRectangle(null, FramePen, frame);
        const double arm = 18;
        foreach (var (corner, dx, dy) in new[] { (frame.TopLeft, 1, 1), (frame.TopRight, -1, 1), (frame.BottomLeft, 1, -1), (frame.BottomRight, -1, -1) })
        {
            context.DrawLine(HandlePen, corner, corner + new Point(arm * dx, 0));
            context.DrawLine(HandlePen, corner, corner + new Point(0, arm * dy));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        EndDrag();
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var point = e.GetPosition(this);
        _edges = EdgesAt(point);
        if (_edges == Edges.None)
        {
            return;
        }

        _dragFrom = point;
        _frameAtDrag = _frame;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragFrom is not null && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            // the release went elsewhere (another window took the mouse): the frame no longer follows
            EndDrag();
        }

        var point = e.GetPosition(this);
        if (_dragFrom is not { } from)
        {
            Cursor = CursorFor(EdgesAt(point));
            return;
        }

        e.Handled = true;
        var dx = (point.X - from.X) / Math.Max(1, Bounds.Width);
        var dy = (point.Y - from.Y) / Math.Max(1, Bounds.Height);
        var start = _frameAtDrag;
        double left = start.Left, top = start.Top, right = start.Right, bottom = start.Bottom;
        if (_edges == Edges.Move)
        {
            var moveX = Math.Clamp(dx, -start.Left, Math.Max(-start.Left, 1 - start.Right));
            var moveY = Math.Clamp(dy, -start.Top, Math.Max(-start.Top, 1 - start.Bottom));
            _frame = new Rect(start.Left + moveX, start.Top + moveY, start.Width, start.Height);
        }
        else
        {
            // a frame of a ratio can be narrower than the smallest frame dragged by hand (a strip of a panorama): the limits never cross
            if (_edges.HasFlag(Edges.Left))
            {
                left = Math.Clamp(start.Left + dx, 0, Math.Max(0, right - MinimumShare));
            }

            if (_edges.HasFlag(Edges.Right))
            {
                right = Math.Clamp(start.Right + dx, Math.Min(1, left + MinimumShare), 1);
            }

            if (_edges.HasFlag(Edges.Top))
            {
                top = Math.Clamp(start.Top + dy, 0, Math.Max(0, bottom - MinimumShare));
            }

            if (_edges.HasFlag(Edges.Bottom))
            {
                bottom = Math.Clamp(start.Bottom + dy, Math.Min(1, top + MinimumShare), 1);
            }

            var dragged = new Rect(left, top, right - left, bottom - top);
            _frame = Ratio is { } ratio ? KeepRatio(start, dragged, ratio) : dragged;
        }

        InvalidateVisual();
        FrameChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        EndDrag();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndDrag();
    }

    /// <summary>
    /// The largest frame of the aspect ratio in the middle of the photo (the page decides whether it stands upright or lies across) – in its ratio also when it is
    /// narrower than the smallest frame dragged by hand (an upright ratio on a panorama).
    /// </summary>
    public void CentreRatio(double? ratio)
    {
        Ratio = ratio;
        if (Ratio is not { } shape)
        {
            InvalidateVisual();
            return;
        }

        double width = 1, height = 1;
        if (shape > PhotoAspect)
        {
            height = PhotoAspect / shape;
        }
        else
        {
            width = shape / PhotoAspect;
        }

        _frame = new Rect((1 - width) / 2, (1 - height) / 2, width, height);
        InvalidateVisual();
        FrameChanged?.Invoke(this, EventArgs.Empty);
    }

    private void EndDrag()
    {
        _dragFrom = null;
        _edges = Edges.None;
    }

    /// <summary>
    /// The frame with the aspect ratio after a drag from <paramref name="start"/>: the dimension dragged leads (a corner: the one that moved more), the edges
    /// across from the drag stay where they were, an edge dragged alone keeps the frame centred the other way, and the size stops at the border of the photo
    /// instead of pushing the edges that stay. It grows to the smallest frame dragged by hand only as far as the room allows: a ratio that cannot be that wide
    /// and high inside the photo keeps its ratio and stays inside.
    /// </summary>
    private Rect KeepRatio(Rect start, Rect dragged, double ratio)
    {
        var shape = ratio / PhotoAspect;
        bool left = _edges.HasFlag(Edges.Left), right = _edges.HasFlag(Edges.Right), top = _edges.HasFlag(Edges.Top), bottom = _edges.HasFlag(Edges.Bottom);
        var horizontal = left || right;
        var vertical = top || bottom;
        var widthLeads = horizontal
            && (!vertical || Math.Abs(dragged.Width - start.Width) / start.Width >= Math.Abs(dragged.Height - start.Height) / start.Height);
        var width = widthLeads ? dragged.Width : dragged.Height * shape;
        var height = width / shape;

        var centreX = start.Left + start.Width / 2;
        var centreY = start.Top + start.Height / 2;
        var roomX = left ? start.Right : right ? 1 - start.Left : 2 * Math.Min(centreX, 1 - centreX);
        var roomY = top ? start.Bottom : bottom ? 1 - start.Top : 2 * Math.Min(centreY, 1 - centreY);
        var fit = Math.Min(1, Math.Min(roomX / width, roomY / height));
        width *= fit;
        height *= fit;
        if (width < MinimumShare || height < MinimumShare)
        {
            var grow = Math.Min(Math.Max(MinimumShare / width, MinimumShare / height), Math.Min(roomX / width, roomY / height));
            if (grow > 1)
            {
                width *= grow;
                height *= grow;
            }
        }

        var x = left ? start.Right - width : right ? start.Left : centreX - width / 2;
        var y = top ? start.Bottom - height : bottom ? start.Top : centreY - height / 2;
        return new Rect(Math.Clamp(x, 0, Math.Max(0, 1 - width)), Math.Clamp(y, 0, Math.Max(0, 1 - height)), width, height);
    }

    private Edges EdgesAt(Point point)
    {
        var frame = ToScreen(_frame);
        var edges = Edges.None;
        var withinX = point.X >= frame.Left - Grip && point.X <= frame.Right + Grip;
        var withinY = point.Y >= frame.Top - Grip && point.Y <= frame.Bottom + Grip;
        if (withinY && Math.Abs(point.X - frame.Left) <= Grip)
        {
            edges |= Edges.Left;
        }
        else if (withinY && Math.Abs(point.X - frame.Right) <= Grip)
        {
            edges |= Edges.Right;
        }

        if (withinX && Math.Abs(point.Y - frame.Top) <= Grip)
        {
            edges |= Edges.Top;
        }
        else if (withinX && Math.Abs(point.Y - frame.Bottom) <= Grip)
        {
            edges |= Edges.Bottom;
        }

        return edges == Edges.None && frame.Contains(point) ? Edges.Move : edges;
    }

    private static Cursor CursorFor(Edges edges) => edges switch
    {
        Edges.Move => new Cursor(StandardCursorType.SizeAll),
        Edges.Left or Edges.Right => new Cursor(StandardCursorType.SizeWestEast),
        Edges.Top or Edges.Bottom => new Cursor(StandardCursorType.SizeNorthSouth),
        Edges.Left | Edges.Top or Edges.Right | Edges.Bottom => new Cursor(StandardCursorType.TopLeftCorner),
        Edges.Right | Edges.Top or Edges.Left | Edges.Bottom => new Cursor(StandardCursorType.TopRightCorner),
        _ => Cursor.Default,
    };

    private Rect ToScreen(Rect share) =>
        new(share.X * Bounds.Width, share.Y * Bounds.Height, share.Width * Bounds.Width, share.Height * Bounds.Height);

    /// <summary>
    /// A frame laid on (a saved crop, the whole photo) inside the photo: it keeps its size down to the smallest crop a development has – a saved narrow strip of a
    /// panorama is not widened to the smallest frame dragged by hand, so taking it again without a change changes nothing.
    /// </summary>
    private static Rect Normalize(Rect frame)
    {
        var width = Math.Clamp(frame.Width, SmallestCrop, 1);
        var height = Math.Clamp(frame.Height, SmallestCrop, 1);
        return new Rect(Math.Clamp(frame.Left, 0, 1 - width), Math.Clamp(frame.Top, 0, 1 - height), width, height);
    }
}

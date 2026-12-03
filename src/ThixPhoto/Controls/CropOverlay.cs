using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace ThixPhoto.Controls;

/// <summary>
/// The crop frame on the photo (Zuschneiden): outside it the photo is dimmed, thirds help with the composition; corners and edges are dragged, the frame is moved
/// from inside. With an aspect ratio the frame keeps its shape. <see cref="Frame"/> is in shares of the photo as shown (0 to 1), as <c>CropLeft</c>… are.
/// </summary>
internal sealed class CropOverlay : Control
{
    private const double MinimumShare = 0.05;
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
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var point = e.GetPosition(this);
        _edges = HitTest(point);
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
        var point = e.GetPosition(this);
        if (_dragFrom is not { } from)
        {
            Cursor = CursorFor(HitTest(point));
            return;
        }

        e.Handled = true;
        var dx = (point.X - from.X) / Math.Max(1, Bounds.Width);
        var dy = (point.Y - from.Y) / Math.Max(1, Bounds.Height);
        var start = _frameAtDrag;
        double left = start.Left, top = start.Top, right = start.Right, bottom = start.Bottom;
        if (_edges == Edges.Move)
        {
            var moveX = Math.Clamp(dx, -start.Left, 1 - start.Right);
            var moveY = Math.Clamp(dy, -start.Top, 1 - start.Bottom);
            _frame = new Rect(start.Left + moveX, start.Top + moveY, start.Width, start.Height);
        }
        else
        {
            if (_edges.HasFlag(Edges.Left))
            {
                left = Math.Clamp(start.Left + dx, 0, right - MinimumShare);
            }

            if (_edges.HasFlag(Edges.Right))
            {
                right = Math.Clamp(start.Right + dx, left + MinimumShare, 1);
            }

            if (_edges.HasFlag(Edges.Top))
            {
                top = Math.Clamp(start.Top + dy, 0, bottom - MinimumShare);
            }

            if (_edges.HasFlag(Edges.Bottom))
            {
                bottom = Math.Clamp(start.Bottom + dy, top + MinimumShare, 1);
            }

            _frame = Ratio is { } ratio ? KeepRatio(new Rect(left, top, right - left, bottom - top), ratio) : new Rect(left, top, right - left, bottom - top);
        }

        InvalidateVisual();
        FrameChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragFrom = null;
        _edges = Edges.None;
    }

    /// <summary>The largest frame of the aspect ratio in the middle of the photo (the ratio turns with a portrait photo: 3 : 2 becomes 2 : 3).</summary>
    public void CentreRatio(double? ratio)
    {
        Ratio = ratio is { } wanted && PhotoAspect < 1 && wanted > 1 ? 1 / wanted : ratio;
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

        Frame = new Rect((1 - width) / 2, (1 - height) / 2, width, height);
        FrameChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The frame with the aspect ratio: the height follows the width (as far as the photo reaches, else the width follows the height).</summary>
    private Rect KeepRatio(Rect frame, double ratio)
    {
        var height = frame.Width * PhotoAspect / ratio;
        var width = frame.Width;
        if (height > 1)
        {
            height = 1;
            width = height * ratio / PhotoAspect;
        }

        var top = _edges.HasFlag(Edges.Top) ? frame.Bottom - height : frame.Top;
        var left = _edges.HasFlag(Edges.Left) ? frame.Right - width : frame.Left;
        top = Math.Clamp(top, 0, 1 - height);
        left = Math.Clamp(left, 0, 1 - width);
        return new Rect(left, top, width, height);
    }

    private Edges HitTest(Point point)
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

    private static Rect Normalize(Rect frame)
    {
        var left = Math.Clamp(frame.Left, 0, 1 - MinimumShare);
        var top = Math.Clamp(frame.Top, 0, 1 - MinimumShare);
        return new Rect(left, top, Math.Clamp(frame.Width, MinimumShare, 1 - left), Math.Clamp(frame.Height, MinimumShare, 1 - top));
    }
}

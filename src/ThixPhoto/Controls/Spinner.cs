using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace ThixPhoto.Controls;

/// <summary>A small turning arc in the accent colour: something works (the library is read, a picture is developed). It turns only while it is visible.</summary>
public sealed class Spinner : Control
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private double _angle;

    public Spinner()
    {
        _timer.Tick += (_, _) =>
        {
            _angle = (_angle + 12) % 360;
            InvalidateVisual();
        };
        AttachedToVisualTree += (_, _) => _timer.Start();
        DetachedFromVisualTree += (_, _) => _timer.Stop();
    }

    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0 || !IsEffectivelyVisible)
        {
            return;
        }

        var brush = this.FindResource("Mat.Accent") as IBrush ?? Brushes.DodgerBlue;
        var track = this.FindResource("Mat.Border") as IBrush ?? Brushes.LightGray;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var radius = size / 2 - 1.5;
        context.DrawEllipse(null, new Pen(track, 2), center, radius, radius);
        var start = _angle * Math.PI / 180;
        var end = start + Math.PI * 0.6;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(center.X + radius * Math.Cos(start), center.Y + radius * Math.Sin(start)), false);
            path.ArcTo(new Point(center.X + radius * Math.Cos(end), center.Y + radius * Math.Sin(end)), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            path.EndFigure(false);
        }

        context.DrawGeometry(null, new Pen(brush, 2, lineCap: PenLineCap.Round), geometry);
    }
}

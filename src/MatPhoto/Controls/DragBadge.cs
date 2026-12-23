using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using MatDesktop;

namespace MatPhoto.Controls;

/// <summary>What a drag carries ("20 Fotos") beside the mouse, over the whole window, until it is disposed: a drag shows no picture of its own.</summary>
internal sealed class DragBadge : IDisposable
{
    private readonly TopLevel _window;
    private readonly OverlayLayer? _layer;
    private readonly Border _badge;
    private readonly bool _tookDrops;

    public DragBadge(TopLevel window, string text, Point at)
    {
        _window = window;
        Text = text;
        _badge = new Border
        {
            Child = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White },
            Padding = new Thickness(10, 4),
            CornerRadius = new CornerRadius(12),
            IsHitTestVisible = false,
        }.Use(Border.BackgroundProperty, "Mat.Accent");
        _layer = OverlayLayer.GetOverlayLayer(window);
        _layer?.Children.Add(_badge);
        Place(at);

        // the window hears of the drag only where it takes drops: everywhere while this one lasts, with nothing to drop on but what says so itself
        _tookDrops = DragDrop.GetAllowDrop(window);
        DragDrop.SetAllowDrop(window, true);
        window.AddHandler(DragDrop.DragOverEvent, OnDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    public string Text { get; }

    /// <summary>Tests: where it is.</summary>
    internal Point Position => new(Canvas.GetLeft(_badge), Canvas.GetTop(_badge));

    public void Dispose()
    {
        _window.RemoveHandler(DragDrop.DragOverEvent, OnDragOver);
        DragDrop.SetAllowDrop(_window, _tookDrops);
        _layer?.Children.Remove(_badge);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        Place(e.GetPosition(_window));
        if (!e.Handled)
        {
            e.DragEffects = DragDropEffects.None;
        }
    }

    private void Place(Point at)
    {
        Canvas.SetLeft(_badge, at.X + 16);
        Canvas.SetTop(_badge, at.Y + 18);
    }
}

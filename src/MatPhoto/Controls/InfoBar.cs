using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace MatPhoto.Controls;

/// <summary>The button of a message: "Rückgängig", "Abbrechen", "Einsortieren".</summary>
internal sealed record InfoAction(string Text, string Icon, Action Run);

public enum InfoSeverity
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>
/// A message in a tinted box with an icon (results, hints, errors without a field), like MatUi's alert (mat-alert): the
/// tint of the state behind it, the icon in the text colour of the state, the message in the text colour – and the one button that helps, when there is one
/// ("Rückgängig", "Abbrechen"). Hidden until shown.
/// </summary>
public sealed class InfoBar : Border
{
    private readonly MatIcon _icon = new() { Size = 18, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 10, 0) };
    private readonly SelectableTextBlock _text = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private InfoAction? _shown;

    public InfoBar()
    {
        IsVisible = false;
        this.Use(CornerRadiusProperty, "Mat.Radius");
        Padding = new Thickness(MatTokens.Size.Space4, MatTokens.Size.Space3);
        Margin = new Thickness(0, 0, 0, 12);
        _text.Use(SelectableTextBlock.ForegroundProperty, "Mat.Text");
        var dock = new DockPanel();
        DockPanel.SetDock(_icon, Dock.Left);
        dock.Children.Add(_icon);
        dock.Children.Add(Ui.Docked(ActionButton, Dock.Right));
        dock.Children.Add(_text);
        ActionButton.Click += (_, _) => _shown?.Run();
        Child = dock;
    }

    /// <summary>The message shown (tests).</summary>
    public string? Text => _text.Text;

    /// <summary>The button of the message (hidden when it has none).</summary>
    internal Button ActionButton { get; } = new() { IsVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };

    public void Show(string message, InfoSeverity severity) => Show(message, severity, null);

    internal void Show(string message, InfoSeverity severity, InfoAction? action)
    {
        _shown = action;
        ActionButton.IsVisible = action is not null;
        if (action is not null && (ActionButton.Content as IconLabel)?.Text != action.Text)
        {
            // only when it is another one: a progress that shows its next number leaves the button under the mouse alone
            ActionButton.Content = new IconLabel { Icon = action.Icon, Text = action.Text };
        }

        var (state, icon) = severity switch
        {
            InfoSeverity.Success => ("Success", "check-circle"),
            InfoSeverity.Warning => ("Warning", "alert"),
            InfoSeverity.Error => ("Danger", "x-circle"),
            _ => ("Info", "info"),
        };
        this.Use(BackgroundProperty, $"Mat.{state}Bg");
        _icon.Use(MatIcon.ForegroundProperty, $"Mat.{state}Text");
        _icon.Icon = icon;
        _text.Text = message;
        IsVisible = true;
    }

    public void Hide() => IsVisible = false;

    /// <summary>Hides a message whose button no longer means anything (another library is open).</summary>
    internal void HideIfActing()
    {
        if (ActionButton.IsVisible)
        {
            Hide();
        }
    }
}

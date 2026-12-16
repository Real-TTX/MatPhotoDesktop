using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace MatPhoto.Controls;

/// <summary>
/// The frame of every page: above the title of a page opened from another one a link back to it (Alle Fotos above Papierkorb, Entdecken above Personen), the
/// title (with buttons at its right where a page has them), a sentence below it, the message line, then the toolbar (filter, search, sort) above the content and the actions (left, from positive to negative, delete with a gap) and the pagination below it – one code for all pages.
/// </summary>
internal sealed class PageFrame : DockPanel
{
    private readonly StackPanel _top = new();
    private readonly DockPanel _titleRow = new();
    private readonly StackPanel _headerButtons = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl _toolbar = new() { Margin = new Thickness(0, 16, 0, 0), IsVisible = false };
    private readonly DockPanel _footer = new() { Margin = new Thickness(0, 14, 0, 0), IsVisible = false };
    private readonly ContentControl _body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock _backText = new() { VerticalAlignment = VerticalAlignment.Center };
    private Action? _backAction;

    public PageFrame(string title, string? subtitle = null)
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Margin = new Thickness(0);
        TitleText = new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.PageTitle");
        SubtitleText = new TextBlock { Text = subtitle ?? "", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), IsVisible = subtitle is not null }.Themed("MatText.Muted");
        _titleRow.Children.Add(Ui.Docked(_headerButtons, Dock.Right));
        _titleRow.Children.Add(TitleText);
        BackButton = new Button
        {
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 6),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children = { new MatIcon { Icon = "chevron-left", Size = 14, VerticalAlignment = VerticalAlignment.Center }, _backText },
            },
        }.Themed("MatButton.Link");
        BackButton.Click += (_, _) => _backAction?.Invoke();
        _top.Children.Add(BackButton);
        _top.Children.Add(_titleRow);
        _top.Children.Add(SubtitleText);
        _top.Children.Add(Message);
        _top.Children.Add(_toolbar);
        Message.Margin = new Thickness(0, 12, 0, 0);

        var inner = new DockPanel { Margin = new Thickness(32, 24, 32, 20) };
        inner.Children.Add(Ui.Docked(_top, Dock.Top));
        inner.Children.Add(Ui.Docked(_footer, Dock.Bottom));
        _body.Margin = new Thickness(0, 14, 0, 0);
        inner.Children.Add(_body);
        Children.Add(inner);
    }

    public TextBlock TitleText { get; }

    public TextBlock SubtitleText { get; }

    public InfoBar Message { get; } = new();

    /// <summary>The link back above the title (hidden on a page of the menu).</summary>
    public Button BackButton { get; }

    /// <summary>The link back above the title: the name of the page it leads to and what it does; null: no link (a page of the menu).</summary>
    public void SetBack(string? label, Action? back = null)
    {
        _backAction = back;
        _backText.Text = label ?? "";
        BackButton.IsVisible = label is not null;
        Avalonia.Automation.AutomationProperties.SetName(BackButton, label is null ? null : F("Zurück zu {0}", "Back to {0}", label));
        ToolTip.SetTip(BackButton, label is null ? null : F("Zurück zu {0} (Esc)", "Back to {0} (Esc)", label));
    }

    public string Subtitle
    {
        set
        {
            SubtitleText.Text = value;
            SubtitleText.IsVisible = value.Length > 0;
        }
    }

    public Control? Body
    {
        get => _body.Content as Control;
        set => _body.Content = value;
    }

    /// <summary>
    /// Shows or hides the working parts of the page – the buttons beside the title, the toolbar and the actions – while the title, the sentence and the
    /// message stay (a page with nothing to work on: no library yet).
    /// </summary>
    public void ShowTools(bool visible)
    {
        _headerButtons.IsVisible = visible;
        _toolbar.IsVisible = visible && _toolbar.Content is not null;
        _footer.IsVisible = visible && _footer.Children.Count > 0;
    }

    /// <summary>Buttons at the right of the title (a page's main action that is not about a chosen entry).</summary>
    public void AddHeaderButton(Control button) => _headerButtons.Children.Add(button);

    public void SetToolbar(Control toolbar)
    {
        _toolbar.Content = toolbar;
        _toolbar.IsVisible = true;
    }

    /// <summary>The actions below the content (left) and optionally the pagination or a note (right).</summary>
    public void SetFooter(Control actions, Control? right = null)
    {
        _footer.Children.Clear();
        if (right is not null)
        {
            _footer.Children.Add(Ui.Docked(right, Dock.Right));
        }

        _footer.Children.Add(actions);
        _footer.IsVisible = true;
    }

    /// <summary>The buttons of a form in one row: Speichern, Zurück, and with a gap Löschen (hidden for a new entry).</summary>
    public static ActionBar FormActions(Button save, Button back, Button? delete = null)
    {
        var bar = new ActionBar { Children = { save, back } };
        if (delete is not null)
        {
            ActionBar.SetSeparated(delete, true);
            bar.Children.Add(delete);
        }

        return bar;
    }

    /// <summary>A form's content: scrolls, keeps a readable width.</summary>
    public static ScrollViewer FormBody(Control content, double maxWidth = 760) => new()
    {
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        Content = new Border { Child = content, MaxWidth = maxWidth, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(0, 0, 16, 0) },
    };
}

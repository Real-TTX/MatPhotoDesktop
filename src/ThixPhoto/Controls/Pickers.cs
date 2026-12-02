using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using MatDesktop;

namespace ThixPhoto.Controls;

/// <summary>One choice of <see cref="ChoiceCards"/>: its key, icon, title and the sentence that explains it.</summary>
public sealed record CardChoice(string Key, string Icon, string Title, string Description);

/// <summary>
/// A choice among a few options as cards side by side (the kind of a library: Ordner, Netzwerkfreigabe, MatPhoto): icon, title and a short
/// explanation; the chosen card has the accent tint and line. Keys and arrows move the choice like in a list.
/// </summary>
public sealed class ChoiceCards : ListBox
{
    public ChoiceCards(string name, IReadOnlyList<CardChoice> choices)
    {
        this.Themed("MatList");
        ItemsPanel = new FuncTemplate<Panel?>(() => new UniformGrid { Rows = 1 });
        ItemContainerTheme = new ControlTheme(typeof(ListBoxItem))
        {
            BasedOn = Ui.Theme("MatCardRow"),
            Setters = { new Setter(MarginProperty, new Thickness(0, 0, 10, 0)), new Setter(PaddingProperty, new Thickness(16, 14)) },
        };
        ItemTemplate = new FuncDataTemplate<CardChoice>((choice, _) => choice is null ? new Panel() : Card(choice), supportsRecycling: false);
        ItemsSource = choices;
        AutomationProperties.SetName(this, name);
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    /// <summary>The key of the chosen card.</summary>
    public string? SelectedKey
    {
        get => (SelectedItem as CardChoice)?.Key;
        set => SelectedItem = (ItemsSource as IEnumerable<CardChoice>)?.FirstOrDefault(choice => choice.Key == value);
    }

    private static Control Card(CardChoice choice)
    {
        var text = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = choice.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = choice.Description, TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted"),
            },
        };
        var tile = Ui.IconTile(choice.Icon, 36, 18);
        tile.VerticalAlignment = VerticalAlignment.Top;
        tile.Margin = new Thickness(0, 0, 12, 0);
        return new DockPanel { Children = { Ui.Docked(tile, Dock.Left), text } };
    }
}

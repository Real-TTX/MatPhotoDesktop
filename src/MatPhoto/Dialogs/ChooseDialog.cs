using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatPhoto.Controls;

namespace MatPhoto.Dialogs;

/// <summary>
/// One entry to choose from: its key, the name shown and a line below it; <see cref="Depth"/> indents it as a level of a tree, <see cref="Group"/> is the heading
/// it stands under while nothing is searched ("Zuletzt verwendet").
/// </summary>
internal sealed record ChoiceEntry(string Key, string Icon, string Title, string Detail, int Depth = 0, string? Group = null);

/// <summary>Chooses one entry of a long list with a search above it (the album to move photos to, the collection to add them to). Enter takes it, Esc cancels.</summary>
internal sealed class ChooseDialog : MatWindow
{
    private readonly IReadOnlyList<ChoiceEntry> _entries;
    private readonly TextBox _search = new() { Watermark = T("Suchen …", "Search …") };
    private readonly ListBox _list = new() { Height = 340 };
    private readonly string? _selectedKey;
    private readonly Func<string, ChoiceEntry>? _create;
    private readonly Button _confirm;
    private string? _chosen;

    /// <summary>The headings of the groups in the list: shown, never chosen.</summary>
    private sealed record Heading(string Text);

    private ChooseDialog(string title, string confirmText, IReadOnlyList<ChoiceEntry> entries, string? selectedKey, Func<string, ChoiceEntry>? create)
    {
        _entries = entries;
        _selectedKey = selectedKey;
        _create = create;
        Title = title;
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");
        _search.Themed("MatSearchBox");
        AutomationProperties.SetName(_search, T("Suchen", "Search"));
        _list.Themed("MatList");
        AutomationProperties.SetName(_list, title);
        _list.ItemTemplate = new FuncDataTemplate<object>((item, _) => item switch { ChoiceEntry entry => Row(entry), Heading heading => HeadingRow(heading), _ => new Panel() }, supportsRecycling: false);
        _list.ContainerPrepared += (_, e) => e.Container.IsEnabled = e.Index >= _list.ItemCount || _list.Items[e.Index] is not Heading;
        _search.TextChanged += (_, _) => Filter();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && _list.ItemCount > 0)
            {
                e.Handled = true;
                _list.SelectedIndex = _list.SelectedIndex >= 0 ? _list.SelectedIndex : Shown.FindIndex(item => item is ChoiceEntry);
                _list.ContainerFromIndex(_list.SelectedIndex)?.Focus();
            }
        };
        _list.DoubleTapped += (_, _) => Confirm();
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Confirm();
            }
        };

        _confirm = new Button { Content = new IconLabel { Icon = "check", Text = confirmText }, IsDefault = true }.Themed("MatButton.Primary");
        _confirm.Click += (_, _) => Confirm();
        _list.SelectionChanged += (_, _) => _confirm.IsEnabled = _list.SelectedItem is ChoiceEntry;
        var cancel = new Button { Content = new IconLabel { Icon = "x", Text = T("Abbrechen", "Cancel") }, IsCancel = true };
        cancel.Click += (_, _) => Close();
        var heading = new TextBlock { Text = title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 12) };
        var listCard = new Border { Child = _list, Padding = new Thickness(4), Margin = new Thickness(0, 10, 0, 18) }.Themed("MatCard");
        Content = new StackPanel { Margin = new Thickness(24, 22), Children = { heading, _search, listCard, new ActionBar { Children = { _confirm, cancel } } } };
        Filter();
        Opened += (_, _) =>
        {
            Current = this;
            _search.Focus();
        };
        Closed += (_, _) => Current = Current == this ? null : Current;
    }

    /// <summary>The dialog shown now (tests choose in it).</summary>
    internal static ChooseDialog? Current { get; private set; }

    /// <summary>Chooses an entry as a click would (tests).</summary>
    internal void Answer(string? key)
    {
        _chosen = key;
        Close();
    }

    /// <summary>The entries to choose from (tests).</summary>
    internal IReadOnlyList<ChoiceEntry> Entries => _entries;

    /// <summary>The search field, the entry chosen now and the headings (tests).</summary>
    internal TextBox SearchBox => _search;

    internal ChoiceEntry? Selected => _list.SelectedItem as ChoiceEntry;

    internal IReadOnlyList<string> Headings => [.. Shown.OfType<Heading>().Select(heading => heading.Text)];

    /// <summary>
    /// The key of the chosen entry, or null when cancelled; <paramref name="selectedKey"/>: the entry chosen at first (null: the first one, "" of none: nothing).
    /// <paramref name="create"/>: the entry for a new one, first in the list, made of what is typed – chosen by itself only when nothing else matches.
    /// </summary>
    public static async Task<string?> ShowAsync(Window? owner, string title, string confirmText, IReadOnlyList<ChoiceEntry> entries, string? selectedKey = null, Func<string, ChoiceEntry>? create = null)
    {
        var dialog = new ChooseDialog(title, confirmText, entries, selectedKey, create);
        if (owner is null)
        {
            return null;
        }

        await dialog.ShowDialog(owner);
        return dialog._chosen;
    }

    private void Confirm()
    {
        if (_list.SelectedItem is ChoiceEntry entry)
        {
            _chosen = entry.Key;
            Close();
        }
    }

    private void Filter()
    {
        var text = (_search.Text ?? "").Trim();
        var found = text.Length == 0
            ? _entries
            : [.. _entries.Where(entry => entry.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase) || entry.Detail.Contains(text, StringComparison.CurrentCultureIgnoreCase))];
        var shown = new List<object>();
        if (_create is not null)
        {
            shown.Add(_create(text));
        }

        string? group = null;
        foreach (var entry in found)
        {
            if (text.Length == 0 && entry.Group is { } next && next != group)
            {
                shown.Add(new Heading(group = next));
            }

            shown.Add(entry);
        }

        _list.ItemsSource = shown;
        int IndexOf(ChoiceEntry? entry) => entry is null ? -1 : shown.IndexOf(entry);
        var selected = text.Length > 0 ? IndexOf(found.FirstOrDefault()) : IndexOf(_entries.FirstOrDefault(entry => _selectedKey is null ? _create is null : entry.Key == _selectedKey));

        // nothing fits what is typed: a new one of that name
        _list.SelectedIndex = selected < 0 && text.Length > 0 && _create is not null ? 0 : selected;
        _confirm.IsEnabled = _list.SelectedItem is ChoiceEntry;
    }

    private List<object> Shown => _list.ItemsSource as List<object> ?? [];

    private static Control HeadingRow(Heading heading) => new TextBlock { Text = heading.Text, FontSize = MatTokens.Type.FsSm, FontWeight = FontWeight.SemiBold, Margin = new Thickness(4, 8, 4, 0) }.Themed("MatText.Muted");

    private static Control Row(ChoiceEntry entry)
    {
        var tile = Ui.IconTile(entry.Icon, 32, 16);
        tile.Margin = new Thickness(0, 0, 12, 0);
        return new DockPanel
        {
            Margin = new Thickness(4 + (entry.Depth * 16), 2, 4, 2),
            Children =
            {
                Ui.Docked(tile, Dock.Left),
                new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = entry.Title, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Text = entry.Detail, IsVisible = entry.Detail.Length > 0, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted"),
                    },
                },
            },
        };
    }
}

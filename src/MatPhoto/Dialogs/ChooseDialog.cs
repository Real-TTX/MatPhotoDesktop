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

/// <summary>One entry to choose from: its key, the name shown and a line below it; <see cref="Depth"/> indents it as a level of a tree.</summary>
internal sealed record ChoiceEntry(string Key, string Icon, string Title, string Detail, int Depth = 0);

/// <summary>Chooses one entry of a long list with a search above it (the album to move photos to, the collection to add them to). Enter takes it, Esc cancels.</summary>
internal sealed class ChooseDialog : MatWindow
{
    private readonly IReadOnlyList<ChoiceEntry> _entries;
    private readonly TextBox _search = new() { Watermark = T("Suchen …", "Search …") };
    private readonly ListBox _list = new() { Height = 340 };
    private readonly string? _selectedKey;
    private string? _chosen;

    private ChooseDialog(string title, string confirmText, IReadOnlyList<ChoiceEntry> entries, string? selectedKey)
    {
        _entries = entries;
        _selectedKey = selectedKey;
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
        _list.ItemTemplate = new FuncDataTemplate<ChoiceEntry>((entry, _) => entry is null ? new Panel() : Row(entry), supportsRecycling: false);
        _search.TextChanged += (_, _) => Filter();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && _list.ItemCount > 0)
            {
                e.Handled = true;
                _list.SelectedIndex = Math.Max(0, _list.SelectedIndex);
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

        var confirm = new Button { Content = new IconLabel { Icon = "check", Text = confirmText }, IsDefault = true }.Themed("MatButton.Primary");
        confirm.Click += (_, _) => Confirm();
        var cancel = new Button { Content = new IconLabel { Icon = "x", Text = T("Abbrechen", "Cancel") }, IsCancel = true };
        cancel.Click += (_, _) => Close();
        var heading = new TextBlock { Text = title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 12) };
        var listCard = new Border { Child = _list, Padding = new Thickness(4), Margin = new Thickness(0, 10, 0, 18) }.Themed("MatCard");
        Content = new StackPanel { Margin = new Thickness(24, 22), Children = { heading, _search, listCard, new ActionBar { Children = { confirm, cancel } } } };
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

    /// <summary>The key of the chosen entry, or null when cancelled; <paramref name="selectedKey"/>: the entry chosen at first (else the first one).</summary>
    public static async Task<string?> ShowAsync(Window? owner, string title, string confirmText, IReadOnlyList<ChoiceEntry> entries, string? selectedKey = null)
    {
        var dialog = new ChooseDialog(title, confirmText, entries, selectedKey);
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
        var shown = text.Length == 0
            ? _entries
            : [.. _entries.Where(entry => entry.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase) || entry.Detail.Contains(text, StringComparison.CurrentCultureIgnoreCase))];
        _list.ItemsSource = shown;
        var selected = text.Length == 0 && _selectedKey is not null ? shown.ToList().FindIndex(entry => entry.Key == _selectedKey) : -1;
        _list.SelectedIndex = selected >= 0 ? selected : shown.Count > 0 ? 0 : -1;
    }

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

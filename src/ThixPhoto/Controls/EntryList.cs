using Avalonia.Input;
using Avalonia.Interactivity;

namespace ThixPhoto.Controls;

/// <summary>
/// The list part of a list page in one code: the toolbar (search, filters, the order) above the table, the pagination below it. The page says where the entries
/// come from, which match a search and how they are ordered; the toolbar and the pager call <see cref="Refresh"/>.
/// </summary>
internal sealed class EntryList<T>
    where T : class
{
    private readonly int _pageSize;
    private readonly Func<IReadOnlyList<T>> _load;
    private readonly Func<T, string, bool> _matches;
    private readonly Func<T, object> _keyOf;
    private int _pageIndex;
    private bool _refreshing;

    public EntryList(string searchWatermark, string tableName, Func<IReadOnlyList<T>> load, Func<T, string, bool> matches, Func<T, object> keyOf, int pageSize = 50)
    {
        _load = load;
        _matches = matches;
        _keyOf = keyOf;
        _pageSize = pageSize;
        Toolbar = new ListToolbar(searchWatermark);
        Table = new DataTable<T>(tableName);
        Pager = new Pager(hideWhenSingle: true);
        Toolbar.Changed += (_, _) =>
        {
            _pageIndex = 0;
            Refresh();
        };
        Pager.PageChanged += (_, index) =>
        {
            _pageIndex = index;
            Refresh();
        };
        Table.SelectionChanged += (_, _) =>
        {
            // what the person (or the page) chose; what a refresh chose, Refresh decides
            if (!_refreshing)
            {
                ChosenKey = SelectedKey;
            }
        };

        // a click on the row that is chosen already chooses it too (the selection does not change)
        Table.List.AddHandler(InputElement.TappedEvent, (_, _) => ChosenKey = SelectedKey, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>
    /// The key of the chosen entry – the row chosen on screen, by the person or by a refresh (a search that hides the chosen row chooses another, and that one stays
    /// chosen when the search goes). Only an entry that left the list itself stays the chosen one until a page gives its new key (an album moved:
    /// AlbumsPage.FollowAlbum) or it is back; a refresh chooses it whenever it is there.
    /// </summary>
    public object? ChosenKey { get; set; }

    public ListToolbar Toolbar { get; }

    public DataTable<T> Table { get; }

    public Pager Pager { get; }

    /// <summary>Further filters and the order of the toolbar's own choices (applied after the search).</summary>
    public Func<IEnumerable<T>, IEnumerable<T>>? Arrange { get; set; }

    /// <summary>The entries shown after search and filters (all pages).</summary>
    public IReadOnlyList<T> Matching { get; private set; } = [];

    private object? SelectedKey => Table.SelectedItem is { } entry ? _keyOf(entry) : null;

    public void Refresh()
    {
        var search = Toolbar.SearchText;
        var all = _load();
        IEnumerable<T> entries = all;
        if (search.Length > 0)
        {
            entries = entries.Where(entry => _matches(entry, search));
        }

        if (Arrange is not null)
        {
            entries = Arrange(entries);
        }

        Matching = [.. entries];
        var pageCount = Math.Max(1, (Matching.Count + _pageSize - 1) / _pageSize);
        _pageIndex = Math.Clamp(_pageIndex, 0, pageCount - 1);
        _refreshing = true;
        try
        {
            Table.SetItems([.. Matching.Skip(_pageIndex * _pageSize).Take(_pageSize)], _keyOf, preferredKey: ChosenKey);
        }
        finally
        {
            _refreshing = false;
        }

        // the row chosen now is the chosen entry – unless the chosen one left the list itself (not only the rows shown: a search, a filter, another page)
        if (ChosenKey is null || all.Any(entry => Equals(_keyOf(entry), ChosenKey)))
        {
            ChosenKey = SelectedKey;
        }

        Pager.Show(_pageIndex, pageCount, Matching.Count, _pageSize);
    }

    /// <summary>True when the text contains the search, ignoring case.</summary>
    public static bool Has(string? text, string search) => text?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true;
}

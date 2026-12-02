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
    }

    public ListToolbar Toolbar { get; }

    public DataTable<T> Table { get; }

    public Pager Pager { get; }

    /// <summary>Further filters and the order of the toolbar's own choices (applied after the search).</summary>
    public Func<IEnumerable<T>, IEnumerable<T>>? Arrange { get; set; }

    /// <summary>The entries shown after search and filters (all pages).</summary>
    public IReadOnlyList<T> Matching { get; private set; } = [];

    public void Refresh()
    {
        var search = Toolbar.SearchText;
        IEnumerable<T> entries = _load();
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
        Table.SetItems([.. Matching.Skip(_pageIndex * _pageSize).Take(_pageSize)], _keyOf);
        Pager.Show(_pageIndex, pageCount, Matching.Count, _pageSize);
    }

    /// <summary>True when the text contains the search, ignoring case.</summary>
    public static bool Has(string? text, string search) => text?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true;
}

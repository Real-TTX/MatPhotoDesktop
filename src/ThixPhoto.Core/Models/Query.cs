namespace ThixPhoto.Core.Models;

/// <summary>Which photos a view shows.</summary>
public enum PhotoScope
{
    All = 0,
    Favorites = 1,
    Album = 2,
    Collection = 3,

    /// <summary>"Abgelehnt": every rejected photo of the library (the photos to throw away), newest first.</summary>
    Rejected = 4,
    Edited = 5,
    Videos = 6,
    Raw = 7,

    /// <summary>An automatic album of Entdecken (<see cref="PhotoQuery.Explore"/>): a place, a type, a camera or a year.</summary>
    Explore = 8,

    /// <summary>
    /// Every photo of the library, the rejected ones too – no view of a person (<see cref="All"/> leaves the rejected out), but the work on the whole index:
    /// the thumbnails kept, the texts of the search by meaning, the self test.
    /// </summary>
    Everything = 9,
}

public enum PhotoSort
{
    NewestFirst = 0,
    OldestFirst = 1,
    Name = 2,
    Rating = 3,
    RecentlyChanged = 4,
}

/// <summary>The filter of the toolbar (and of a smart collection).</summary>
public sealed record PhotoFilter
{
    public static readonly PhotoFilter None = new();

    /// <summary>Words that must each occur in the name, album, title, caption, keywords or camera.</summary>
    public string Search { get; init; } = "";

    /// <summary>At least this many stars (0: any).</summary>
    public int MinRating { get; init; }

    /// <summary>Only photos with this flag (null: any).</summary>
    public PhotoFlag? Flag { get; init; }

    /// <summary>Only photos with this label (null: any).</summary>
    public ColorLabel? Label { get; init; }

    /// <summary>Only photos with this keyword (empty: any).</summary>
    public string Keyword { get; init; } = "";

    /// <summary>Only photos of this camera (empty: any).</summary>
    public string Camera { get; init; } = "";

    public DateOnly? TakenFrom { get; init; }

    public DateOnly? TakenTo { get; init; }

    /// <summary>
    /// Only photos with this person on them (empty: any): a name – the same on every computer, so a smart collection keeps it – or <c>#&lt;id&gt;</c> for a
    /// person of this computer without a name yet.
    /// </summary>
    public string Person { get; init; } = "";

    public bool IsEmpty => Search.Length == 0 && MinRating == 0 && Flag is null && Label is null && Keyword.Length == 0 && Camera.Length == 0
        && TakenFrom is null && TakenTo is null && Person.Length == 0;
}

/// <summary>What the grid asks the catalog for.</summary>
public sealed record PhotoQuery
{
    public PhotoScope Scope { get; init; }

    /// <summary><see cref="PhotoScope.Album"/>: the album path.</summary>
    public string AlbumPath { get; init; } = "";

    /// <summary><see cref="PhotoScope.Album"/>: also the photos of the folders below it.</summary>
    public bool IncludeSubAlbums { get; init; }

    /// <summary><see cref="PhotoScope.Collection"/>: the collection.</summary>
    public Guid CollectionId { get; init; }

    /// <summary><see cref="PhotoScope.Explore"/>: the automatic album (null: none – nothing is shown).</summary>
    public ExploreScope? Explore { get; init; }

    public PhotoFilter Filter { get; init; } = PhotoFilter.None;

    public PhotoSort Sort { get; init; }

    public int Offset { get; init; }

    /// <summary>At most this many (0: all).</summary>
    public int Limit { get; init; }

    /// <summary>
    /// <see cref="PhotoScope.Album"/> and <see cref="PhotoScope.Collection"/>: "Abgelehnte ausblenden" – their rejected photos are left out (else they show,
    /// dimmed).
    /// </summary>
    public bool HideRejected { get; init; }

    /// <summary>
    /// Rejected photos are no memories: the timeline (all photos), the favourites and Entdecken leave them out, an album or a collection only with
    /// <see cref="HideRejected"/> – a filter by the flag "Abgelehnt" shows them anywhere, and so does the view <see cref="PhotoScope.Rejected"/>.
    /// </summary>
    public bool LeavesOutRejected => Filter.Flag != PhotoFlag.Reject && Scope switch
    {
        PhotoScope.All or PhotoScope.Favorites or PhotoScope.Explore => true,
        PhotoScope.Album or PhotoScope.Collection => HideRejected,
        _ => false,
    };
}

/// <summary>A page of a list and how many there are in all.</summary>
public sealed record Page<T>(IReadOnlyList<T> Items, int TotalCount, int Offset);

/// <summary>
/// A collection (like a Lightroom collection or a MatPhoto list): photos of any album for a project, by reference only – the photos stay in their albums.
/// A smart collection has a <see cref="SmartFilter"/> instead of items. Kept in the library (<c>.thixphoto/collections/&lt;id&gt;.json</c>), readable.
/// </summary>
public sealed record PhotoCollection
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    /// <summary>The paths of the photos in the library (a moved photo is found again by the journal).</summary>
    public IReadOnlyList<string> Items { get; init; } = [];

    /// <summary>A smart collection: every photo that matches (null: a plain collection).</summary>
    public PhotoFilter? SmartFilter { get; init; }

    public DateTimeOffset CreateDate { get; init; }

    public DateTimeOffset UpdateDate { get; init; }

    public bool IsSmart => SmartFilter is not null;
}

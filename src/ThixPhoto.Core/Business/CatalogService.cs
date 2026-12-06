using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Business;

/// <summary>
/// The photos of the open library: the grid's pages, the numbers of the menu, the marks (stars, flag, colour label, keywords, title …). Every change is
/// written where the library keeps it (the XMP sidecar, MatPhoto) before the index takes it.
/// </summary>
public static class CatalogService
{
    public const int MaxKeywordLength = 100;

    /// <summary>A page of the grid. A collection scope reads the collection of the library.</summary>
    public static Page<PhotoRecord> Query(PhotoQuery query)
    {
        var session = LibraryService.Session;
        if (session is null)
        {
            return new Page<PhotoRecord>([], 0, 0);
        }

        var (items, smart) = CollectionScope(session, query);
        return session.Store.Query(query, items, smart);
    }

    /// <summary>The ids of the whole view in its order (select all, previous and next in the loupe).</summary>
    public static IReadOnlyList<long> Ids(PhotoQuery query)
    {
        var session = LibraryService.Session;
        if (session is null)
        {
            return [];
        }

        var (items, smart) = CollectionScope(session, query);
        return session.Store.Ids(query, items, smart);
    }

    public static int Count(PhotoScope scope) => LibraryService.Session?.Store.Count(scope) ?? 0;

    public static PhotoRecord? Find(long id) => LibraryService.Session?.Store.Find(id);

    public static IReadOnlyList<PhotoRecord> FindMany(IReadOnlyCollection<long> ids) => LibraryService.Session?.Store.FindMany(ids) ?? [];

    public static IReadOnlyList<(string Keyword, int Count)> Keywords() => LibraryService.Session?.Store.Keywords() ?? [];

    public static IReadOnlyList<string> Cameras() => LibraryService.Session?.Store.Cameras() ?? [];

    /// <summary>
    /// The page of a photo of the open library in MatPhoto's web UI ("In MatPhoto öffnen"): its timeline with the photo open in the viewer,
    /// <c>/Photos#m&lt;id&gt;</c> (MatPhoto's Pages/Photos/Index; its grid, wwwroot/js/photos.js, opens the viewer for the media id after <c>#m</c> – the
    /// photo's id of the app API). A photo whose id is no number MatPhoto would take there gets the page of its library. Null outside a MatPhoto library
    /// (see <see cref="LibraryService.WebUrl"/>) and for a photo MatPhoto has given no id.
    /// </summary>
    public static string? WebUrl(PhotoRecord photo) => LibraryService.Current is { } library ? WebUrl(library, photo) : null;

    /// <summary>The page of a photo of <paramref name="library"/> in MatPhoto's web UI (see <see cref="WebUrl(PhotoRecord)"/>).</summary>
    public static string? WebUrl(Library library, PhotoRecord photo)
    {
        if (photo.RemoteId is not { Length: > 0 } id || LibraryService.WebUrl(library) is not { } libraryUrl || LibraryService.MatPhotoWebBase(library.ServerUrl) is not { } server)
        {
            return null;
        }

        return id.All(char.IsAsciiDigit) ? server + "/Photos#m" + id : libraryUrl;
    }

    // ---- Marks -----------------------------------------------------------------------------------------------------

    public static Task SetRatingAsync(IReadOnlyCollection<long> ids, int rating, CancellationToken cancellationToken = default)
    {
        if (rating is < 0 or > 5)
        {
            throw new BusinessException("Die Bewertung ist 0 bis 5 Sterne.");
        }

        return ChangeMarksAsync(ids, marks => marks with { Rating = rating }, cancellationToken);
    }

    public static Task SetFlagAsync(IReadOnlyCollection<long> ids, PhotoFlag flag, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(flag))
        {
            throw new BusinessException("Diese Markierung gibt es nicht.");
        }

        return ChangeMarksAsync(ids, marks => marks with { Flag = flag }, cancellationToken);
    }

    /// <summary>Favourite = picked: a heart on, or off again when every photo is picked already.</summary>
    public static Task ToggleFavoriteAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default)
    {
        var photos = FindMany(ids);
        var target = photos.All(photo => photo.Marks.Flag == PhotoFlag.Pick) ? PhotoFlag.None : PhotoFlag.Pick;
        return SetFlagAsync(ids, target, cancellationToken);
    }

    public static Task SetLabelAsync(IReadOnlyCollection<long> ids, ColorLabel label, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(label))
        {
            throw new BusinessException("Diese Farbmarkierung gibt es nicht.");
        }

        return ChangeMarksAsync(ids, marks => marks with { Label = marks.Label == label && ids.Count == 1 ? ColorLabel.None : label }, cancellationToken);
    }

    public static Task AddKeywordAsync(IReadOnlyCollection<long> ids, string keyword, CancellationToken cancellationToken = default)
    {
        var clean = CleanKeyword(keyword);
        return ChangeMarksAsync(ids, marks => marks.Keywords.Contains(clean, StringComparer.CurrentCultureIgnoreCase)
            ? marks
            : marks with { Keywords = [.. marks.Keywords, clean] }, cancellationToken);
    }

    public static Task RemoveKeywordAsync(IReadOnlyCollection<long> ids, string keyword, CancellationToken cancellationToken = default) =>
        ChangeMarksAsync(ids, marks => marks with { Keywords = [.. marks.Keywords.Where(item => !item.Equals(keyword, StringComparison.CurrentCultureIgnoreCase))] },
            cancellationToken);

    /// <summary>Title, caption, author and copyright of photos (an empty field of several photos keeps what each has, when <paramref name="onlyFilled"/>).</summary>
    public static Task SetDescriptionAsync(IReadOnlyCollection<long> ids, string title, string caption, string creator, string copyright, bool onlyFilled,
        CancellationToken cancellationToken = default)
    {
        foreach (var (value, field) in new[] { (title, "Title"), (creator, "Creator"), (copyright, "Copyright") })
        {
            if (value.Length > 250)
            {
                throw new BusinessException("Höchstens 250 Zeichen.", field);
            }
        }

        if (caption.Length > 4000)
        {
            throw new BusinessException("Die Beschreibung ist zu lang (höchstens 4000 Zeichen).", "Caption");
        }

        string Pick(string value, string current) => onlyFilled && value.Trim().Length == 0 ? current : value.Trim();
        return ChangeMarksAsync(ids, marks => marks with
        {
            Title = Pick(title, marks.Title),
            Caption = Pick(caption, marks.Caption),
            Creator = Pick(creator, marks.Creator),
            Copyright = Pick(copyright, marks.Copyright),
        }, cancellationToken);
    }

    /// <summary>
    /// Changes the marks of photos: written into the library (sidecars, MatPhoto), then into the index. The development is not sent: it stays as the library
    /// has it (the index may know less of it).
    /// </summary>
    public static Task ChangeMarksAsync(IReadOnlyCollection<long> ids, Func<PhotoMarks, PhotoMarks> change, CancellationToken cancellationToken = default) =>
        ChangeMarksOfEachAsync(ids, photo => change(photo.Marks), cancellationToken);

    /// <summary>Changes the marks of photos, each by what is known of it (the people on it: <see cref="PeopleService"/>).</summary>
    internal static async Task ChangeMarksOfEachAsync(IReadOnlyCollection<long> ids, Func<PhotoRecord, PhotoMarks> change, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var changed = await session.ChangeOneByOneAsync(async () =>
        {
            var photos = await session.FindToChangeAsync(ids, cancellationToken);
            var changes = photos
                .Select(photo => (Photo: photo, Marks: change(photo), Develop: (DevelopEdit?)null))
                .Where(item => !item.Marks.Equals(item.Photo.Marks))
                .ToList();
            if (changes.Count == 0)
            {
                return false;
            }

            var written = await session.Source.WriteMarksAsync(changes, cancellationToken);
            session.Store.UpdateMarks(written);
            return true;
        }, cancellationToken);
        if (changed)
        {
            LibraryService.RaiseChanged();
        }
    }

    private static string CleanKeyword(string keyword)
    {
        var parts = keyword.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var clean = string.Join('|', parts);
        if (clean.Length == 0)
        {
            throw new BusinessException("Gib ein Stichwort ein.", "Keyword");
        }

        if (clean.Length > MaxKeywordLength)
        {
            throw new BusinessException($"Ein Stichwort hat höchstens {MaxKeywordLength} Zeichen.", "Keyword");
        }

        return clean;
    }

    private static (IReadOnlyList<string>? Items, PhotoFilter? Smart) CollectionScope(LibrarySession session, PhotoQuery query)
    {
        if (query.Scope != PhotoScope.Collection)
        {
            return (null, null);
        }

        var collection = session.Collections.FirstOrDefault(item => item.Id == query.CollectionId);
        return collection is null ? ([], null) : (collection.Items, collection.SmartFilter);
    }
}

/// <summary>The trash of the open library: photos and albums go there first; only emptying deletes them for good.</summary>
public static class TrashService
{
    public static async Task<IReadOnlyList<TrashEntry>> ListAsync(CancellationToken cancellationToken = default)
    {
        var session = LibraryService.Session;
        return session is null ? [] : await session.Source.ListTrashAsync(cancellationToken);
    }

    public static async Task TrashPhotosAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        AccessPolicy.EnsureDeleteAllowed();
        var photos = session.Store.FindMany(ids);
        if (photos.Count == 0)
        {
            return;
        }

        await session.Source.TrashPhotosAsync(session.Store, photos, cancellationToken);
        await CollectionService.ForgetAsync(photos, cancellationToken);
        LibraryService.RaiseChanged();
    }

    public static async Task RestoreAsync(IReadOnlyList<TrashEntry> entries, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        await session.Source.RestoreAsync(session.Store, entries, cancellationToken);
        LibraryService.RaiseChanged();
    }

    public static async Task EmptyAsync(CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        AccessPolicy.EnsureDeleteAllowed();
        await session.Source.EmptyTrashAsync(cancellationToken);
    }
}

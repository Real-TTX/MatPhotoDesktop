using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Business;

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
            throw new BusinessException(T("Die Bewertung ist 0 bis 5 Sterne.", "The rating is 0 to 5 stars."));
        }

        return ChangeMarksAsync(ids, marks => marks with { Rating = rating }, cancellationToken);
    }

    public static Task SetFlagAsync(IReadOnlyCollection<long> ids, PhotoFlag flag, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(flag))
        {
            throw new BusinessException(T("Diese Markierung gibt es nicht.", "This flag doesn’t exist."));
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
            throw new BusinessException(T("Diese Farbmarkierung gibt es nicht.", "This color label doesn’t exist."));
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
                throw new BusinessException(T("Höchstens 250 Zeichen.", "At most 250 characters."), field);
            }
        }

        if (caption.Length > 4000)
        {
            throw new BusinessException(T("Die Beschreibung ist zu lang (höchstens 4000 Zeichen).", "The caption is too long (at most 4000 characters)."), "Caption");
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

    /// <summary>
    /// Changes the marks of photos, each by what is known of it (the people on it: <see cref="PeopleService"/>). A photo that becomes rejected is rejected from
    /// now on (<see cref="PhotoMarks.RejectedAt"/>, in the same write), one that stays rejected keeps its moment, one that leaves the flag loses it.
    /// <paramref name="renewsRejection"/>: the change sets the moment of a photo that stays rejected itself (a photo brought back from the trash).
    /// </summary>
    internal static async Task ChangeMarksOfEachAsync(IReadOnlyCollection<long> ids, Func<PhotoRecord, PhotoMarks> change, CancellationToken cancellationToken = default,
        bool renewsRejection = false)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var changed = await session.ChangeOneByOneAsync(async () =>
        {
            var photos = await session.FindToChangeAsync(ids, cancellationToken);
            var now = AppClock.UtcNow;
            PhotoMarks Changed(PhotoRecord photo)
            {
                var marks = change(photo);
                return renewsRejection && marks.Flag == PhotoFlag.Reject && photo.Marks.Flag == PhotoFlag.Reject ? marks : marks.RejectionFrom(photo.Marks, now);
            }

            var changes = photos
                .Select(photo => (Photo: photo, Marks: Changed(photo), Develop: (DevelopEdit?)null))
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
            throw new BusinessException(T("Gib ein Stichwort ein.", "Enter a keyword."), "Keyword");
        }

        if (clean.Length > MaxKeywordLength)
        {
            throw new BusinessException(F("Ein Stichwort hat höchstens {0} Zeichen.", "A keyword has at most {0} characters.", MaxKeywordLength), "Keyword");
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

    /// <summary>
    /// Moves photos into the trash (a Live Photo with its video). One that cannot go stays and is named in the answer, the others go; what went leaves the
    /// collections.
    /// </summary>
    public static async Task<PhotoChange> TrashPhotosAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        AccessPolicy.EnsureDeleteAllowed();
        var photos = session.Store.FindMany(ids);
        if (photos.Count == 0)
        {
            return PhotoChange.None;
        }

        var change = await session.Source.TrashPhotosAsync(session.Store, photos, cancellationToken);
        var note = await CollectionService.ForgetAsync(session, photos, change.Files);
        LibraryService.EnsureOpen(session);
        LibraryService.RaiseChanged();
        return change.Result with { Note = note };
    }

    /// <summary>
    /// "Alle in den Papierkorb" of the view Abgelehnt: every rejected photo of the library goes into its trash (the usual trash – it comes back from there).
    /// </summary>
    public static async Task<PhotoChange> TrashRejectedAsync(CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        AccessPolicy.EnsureDeleteAllowed();
        return await TrashPhotosAsync(session.Store.Ids(new PhotoQuery { Scope = PhotoScope.Rejected }), cancellationToken);
    }

    /// <summary>
    /// The timer of a folder library ("Abgelehnte nach … Tagen in den Papierkorb", in its manifest): every photo rejected longer ago than that goes into the trash
    /// – the computer that has the library open does it, so every computer does the same. The sidecar is asked first (the file is the truth: another computer may
    /// have taken the flag away); a reject without its moment (Lightroom's, or one of before) never goes. A MatPhoto library is left to its server. Returns how
    /// many went.
    /// </summary>
    public static Task<int> TrashOutdatedRejectedAsync(CancellationToken cancellationToken = default) =>
        TrashOutdatedRejectedAsync(LibraryService.RequireSession(), cancellationToken);

    internal static async Task<int> TrashOutdatedRejectedAsync(LibrarySession session, CancellationToken cancellationToken)
    {
        LibraryService.BindTo(session);
        if (!session.Source.CanWrite || AccessPolicy.IsDeleteDisabled)
        {
            return 0;
        }

        var setting = await session.Source.ReadRejectedTrashAsync(cancellationToken);
        if (setting.IsSetInMatPhoto || !setting.IsOn)
        {
            return 0;
        }

        var before = AppClock.UtcNow - TimeSpan.FromDays(setting.Days);

        // one after the other with the changes of marks: a photo taken out of "Abgelehnt" in this moment stays
        var trashed = await session.ChangeOneByOneAsync(async () =>
        {
            var gone = new List<(PhotoRecord Photo, IReadOnlyList<(string From, string To)> Files)>();
            foreach (var photo in session.Store.RejectedBefore(before))
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break; // what went leaves the collections first
                }

                try
                {
                    var content = await session.Source.ReadMarksAsync(photo, cancellationToken);
                    if (content.Marks is not { Flag: PhotoFlag.Reject, RejectedAt: { } rejectedAt } || rejectedAt >= before)
                    {
                        continue;
                    }

                    // another computer took it meanwhile, or the file cannot be moved now: the next round (or that computer's journal) settles it
                    var change = await session.Source.TrashPhotosAsync(session.Store, [photo], cancellationToken);
                    if (change.Done > 0)
                    {
                        gone.Add((photo, change.Files));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warning($"Rejected photo {photo.Path} not trashed by the timer: {ex.GetType().Name}");
                }
            }

            return gone;
        }, cancellationToken);
        if (trashed.Count == 0)
        {
            return 0;
        }

        await CollectionService.ForgetAsync(session, [.. trashed.Select(item => item.Photo)], [.. trashed.SelectMany(item => item.Files)]);
        Log.Info($"Library {session.Library.Id}: {trashed.Count} rejected photo(s) older than {setting.Days} days into the trash");
        LibraryService.RaiseChanged();
        return trashed.Count;
    }

    /// <summary>Brings photos back out of the trash (a Live Photo with its video); one that cannot come stays there and is named in the answer.</summary>
    public static async Task<PhotoChange> RestoreAsync(IReadOnlyList<TrashEntry> entries, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var change = await session.Source.RestoreAsync(session.Store, entries, cancellationToken);
        LibraryService.EnsureOpen(session);
        await RenewRejectionsAsync(session, [.. change.Files.Select(file => file.To)], CancellationToken.None);
        LibraryService.RaiseChanged();
        return change.Result;
    }

    /// <summary>
    /// A rejected photo the timer of a folder library trashed and a person brought back stays rejected – from now on (<c>thixphoto:RejectedAt</c> written
    /// anew), so the next round of the timer does not take it again at once.
    /// </summary>
    private static async Task RenewRejectionsAsync(LibrarySession session, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        LibraryService.BindTo(session);
        var setting = await session.Source.ReadRejectedTrashAsync(cancellationToken);
        if (setting.IsSetInMatPhoto || !setting.IsOn)
        {
            return;
        }

        var now = AppClock.UtcNow;
        var before = now - TimeSpan.FromDays(setting.Days);
        var due = paths.Select(path => session.Store.FindByPath(path))
            .Where(photo => photo?.Marks is { Flag: PhotoFlag.Reject, RejectedAt: { } rejectedAt } && rejectedAt < before)
            .Select(photo => photo!.Id)
            .ToList();
        if (due.Count > 0)
        {
            await CatalogService.ChangeMarksOfEachAsync(due, photo => photo.Marks with { RejectedAt = PhotoMarks.WholeSeconds(now) }, cancellationToken,
                renewsRejection: true);
        }
    }

    public static async Task EmptyAsync(CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        AccessPolicy.EnsureDeleteAllowed();
        await session.Source.EmptyTrashAsync(cancellationToken);
    }
}

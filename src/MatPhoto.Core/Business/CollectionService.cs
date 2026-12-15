using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Business;

/// <summary>
/// Collections of the open library (like Lightroom's collections, MatPhoto's lists): photos of any album for a project, by reference; a smart collection
/// holds every photo that matches its filter. Kept in the library (<c>.thixphoto/collections</c> or MatPhoto), so every computer has them.
/// </summary>
public static class CollectionService
{
    public static IReadOnlyList<PhotoCollection> List() => LibraryService.Session?.Collections ?? [];

    public static PhotoCollection? Find(Guid id) => List().FirstOrDefault(collection => collection.Id == id);

    /// <summary>How many photos each collection has now.</summary>
    public static int CountOf(PhotoCollection collection) =>
        CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Collection, CollectionId = collection.Id, Limit = 1 }).TotalCount;

    public static async Task<PhotoCollection> SaveAsync(Guid? id, string name, string description, PhotoFilter? smartFilter, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var clean = name.Trim();
        if (clean.Length == 0)
        {
            throw new BusinessException(T("Gib der Sammlung einen Namen.", "Give the collection a name."), nameof(PhotoCollection.Name));
        }

        if (clean.Length > 100)
        {
            throw new BusinessException(T("Der Name ist zu lang (höchstens 100 Zeichen).", "The name is too long (at most 100 characters)."), nameof(PhotoCollection.Name));
        }

        if (List().Any(collection => collection.Id != id && collection.Name.Equals(clean, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException(F("Eine Sammlung „{0}“ gibt es schon.", "There is already a collection “{0}”.", clean), nameof(PhotoCollection.Name));
        }

        if (smartFilter is not null && smartFilter.IsEmpty)
        {
            throw new BusinessException(T("Eine intelligente Sammlung braucht mindestens eine Bedingung.", "A smart collection needs at least one condition."), nameof(PhotoCollection.SmartFilter));
        }

        if (description.Length > 1000)
        {
            throw new BusinessException(T("Die Beschreibung ist zu lang (höchstens 1000 Zeichen).", "The description is too long (at most 1000 characters)."), nameof(PhotoCollection.Description));
        }

        var existing = id is { } known ? Find(known) ?? throw new BusinessException(T("Diese Sammlung gibt es nicht mehr.", "This collection no longer exists.")) : null;
        var now = AppClock.Now;
        var collection = (existing ?? new PhotoCollection { CreateDate = now }) with
        {
            Name = clean,
            Description = description.Trim(),
            SmartFilter = smartFilter,
            Items = smartFilter is null ? existing?.Items ?? [] : [],
            UpdateDate = now,
        };
        await StoreAsync(session, collection, cancellationToken);
        return collection;
    }

    public static async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        _ = Find(id) ?? throw new BusinessException(T("Diese Sammlung gibt es nicht mehr.", "This collection no longer exists."));
        await session.Source.DeleteCollectionAsync(id, cancellationToken);
        session.SetCollections([.. session.Collections.Where(collection => collection.Id != id)]);
        LibraryService.RaiseChanged();
    }

    public static async Task AddAsync(Guid id, IReadOnlyCollection<long> photoIds, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var collection = Find(id) ?? throw new BusinessException(T("Diese Sammlung gibt es nicht mehr.", "This collection no longer exists."));
        if (collection.IsSmart)
        {
            throw new BusinessException(T("In eine intelligente Sammlung kommen Fotos durch ihre Bedingungen, nicht von Hand.", "Photos get into a smart collection through its conditions, not by hand."));
        }

        var keys = session.Store.FindMany(photoIds).Select(KeyOf);
        var items = collection.Items.Concat(keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        await StoreAsync(session, collection with { Items = items, UpdateDate = AppClock.Now }, cancellationToken);
    }

    public static async Task RemoveAsync(Guid id, IReadOnlyCollection<long> photoIds, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var collection = Find(id) ?? throw new BusinessException(T("Diese Sammlung gibt es nicht mehr.", "This collection no longer exists."));
        var keys = session.Store.FindMany(photoIds).SelectMany(photo => new[] { photo.Path, KeyOf(photo) }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        await StoreAsync(session, collection with { Items = [.. collection.Items.Where(item => !keys.Contains(item))], UpdateDate = AppClock.Now }, cancellationToken);
    }

    /// <summary>Photos moved: the collections follow them (folder libraries address photos by path).</summary>
    internal static async Task FollowMovesAsync(IReadOnlyDictionary<string, string> moves, CancellationToken cancellationToken)
    {
        var session = LibraryService.Session;
        if (session is null || moves.Count == 0)
        {
            return;
        }

        foreach (var collection in session.Collections.Where(collection => collection.Items.Any(moves.ContainsKey)).ToList())
        {
            await StoreAsync(session, collection with { Items = [.. collection.Items.Select(item => moves.GetValueOrDefault(item, item))] }, cancellationToken);
        }
    }

    /// <summary>An album was renamed: its photos in collections follow.</summary>
    internal static async Task FollowAlbumAsync(string from, string to, CancellationToken cancellationToken)
    {
        var session = LibraryService.Session;
        if (session is null)
        {
            return;
        }

        var prefix = from + "/";
        foreach (var collection in session.Collections.Where(collection => collection.Items.Any(item => item.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))).ToList())
        {
            await StoreAsync(session, collection with
            {
                Items = [.. collection.Items.Select(item => item.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? to + "/" + item[prefix.Length..] : item)],
            }, cancellationToken);
        }
    }

    /// <summary>Photos went into the trash: they leave the collections.</summary>
    internal static async Task ForgetAsync(IReadOnlyList<PhotoRecord> photos, CancellationToken cancellationToken)
    {
        var session = LibraryService.Session;
        if (session is null)
        {
            return;
        }

        var keys = photos.SelectMany(photo => new[] { photo.Path, KeyOf(photo) }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var collection in session.Collections.Where(collection => collection.Items.Any(keys.Contains)).ToList())
        {
            await StoreAsync(session, collection with { Items = [.. collection.Items.Where(item => !keys.Contains(item))] }, cancellationToken);
        }
    }

    private static string KeyOf(PhotoRecord photo) => photo.RemoteId is { } remote ? "matphoto:" + remote : photo.Path;

    private static async Task StoreAsync(LibrarySession session, PhotoCollection collection, CancellationToken cancellationToken)
    {
        await session.Source.SaveCollectionAsync(collection, cancellationToken);
        session.SetCollections([.. session.Collections.Where(item => item.Id != collection.Id).Append(collection)
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)]);
        LibraryService.RaiseChanged();
    }
}

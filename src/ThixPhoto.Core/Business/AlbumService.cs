using System.Globalization;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Business;

/// <summary>
/// The albums of the open library. An album IS a folder with a human readable name (<c>2023/2023.11.09 Hochzeit Julius</c>): creating one makes the folder,
/// renaming renames it, deleting moves it into the trash – what a person sees on the NAS is what ThixPhoto shows.
/// </summary>
public static class AlbumService
{
    /// <summary>Every album, newest first; folders that only hold other albums (a year) are left out.</summary>
    public static IReadOnlyList<AlbumRecord> List()
    {
        var session = LibraryService.Session;
        if (session is null)
        {
            return [];
        }

        var albums = session.Store.Albums();
        var parents = albums.Select(album => LibraryLayout.ParentOf(album.Path)).Where(path => path.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. albums
            .Where(album => album.Path.Length > 0 || album.PhotoCount > 0)
            .Where(album => album.PhotoCount > 0 || !parents.Contains(album.Path))
            .OrderByDescending(album => album.Date ?? DateOnly.MinValue)
            .ThenBy(album => album.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public static AlbumRecord? Find(string path) => LibraryService.Session?.Store.Albums().FirstOrDefault(album => album.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    /// <summary>The folder an album with this date and title gets: in its year folder when the library uses them.</summary>
    public static string PathFor(DateOnly? date, string title, string? parent = null)
    {
        var library = LibraryService.Current ?? throw new BusinessException("Es ist keine Bibliothek geöffnet.");
        var name = AlbumNames.Compose(date, title, library.AlbumDateFormat);
        if (name.Length == 0)
        {
            throw new BusinessException("Gib dem Album einen Namen oder ein Datum.", "Title");
        }

        var folder = parent ?? (library.UsesYearFolders && date is { } day ? day.Year.ToString(CultureInfo.InvariantCulture) : "");
        return LibraryLayout.Join(folder, name);
    }

    public static async Task<string> CreateAsync(DateOnly? date, string title, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var path = PathFor(date, title);
        if (Find(path) is not null || (session.Source.Root is { } root && Directory.Exists(LibraryLayout.ToLocal(root, path))))
        {
            throw new BusinessException($"Das Album „{LibraryLayout.NameOf(path)}“ gibt es schon.", "Title");
        }

        await session.Source.CreateAlbumAsync(session.Store, path, cancellationToken);
        LibraryService.RaiseChanged();
        return path;
    }

    /// <summary>Renames an album (its folder); it stays in the folder it is in. Returns the new path.</summary>
    public static async Task<string> RenameAsync(string path, DateOnly? date, string title, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        if (path.Length == 0 || Find(path) is null)
        {
            throw new BusinessException("Dieses Album gibt es nicht mehr.");
        }

        var parent = LibraryLayout.ParentOf(path);
        var library = session.Library;
        if (library.UsesYearFolders && date is { } day && parent == day.Year.ToString(CultureInfo.InvariantCulture))
        {
            parent = day.Year.ToString(CultureInfo.InvariantCulture);
        }

        var newPath = PathFor(date, title, parent);
        if (newPath.Equals(path, StringComparison.Ordinal))
        {
            return path;
        }

        if (!newPath.Equals(path, StringComparison.OrdinalIgnoreCase)
            && (Find(newPath) is not null || (session.Source.Root is { } root && Directory.Exists(LibraryLayout.ToLocal(root, newPath)))))
        {
            throw new BusinessException($"Ein Album „{LibraryLayout.NameOf(newPath)}“ gibt es dort schon.", "Title");
        }

        await session.Source.RenameAlbumAsync(session.Store, path, newPath, cancellationToken);
        await CollectionService.FollowAlbumAsync(path, newPath, cancellationToken);
        LibraryService.RaiseChanged();
        return newPath;
    }

    /// <summary>Moves an album with all its photos into the trash.</summary>
    public static async Task DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        AccessPolicy.EnsureDeleteAllowed();
        if (path.Length == 0)
        {
            throw new BusinessException("Die oberste Ebene der Bibliothek ist kein Album.");
        }

        await session.Source.TrashAlbumAsync(session.Store, path, cancellationToken);
        LibraryService.RaiseChanged();
    }

    /// <summary>Moves photos into an album (with their sidecars).</summary>
    public static async Task MovePhotosAsync(IReadOnlyCollection<long> ids, string albumPath, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var photos = session.Store.FindMany(ids);
        if (photos.Count == 0)
        {
            return;
        }

        var before = photos.ToDictionary(photo => photo.Id, photo => photo.Path);
        await session.Source.MovePhotosAsync(session.Store, photos, albumPath, cancellationToken);
        var after = session.Store.FindMany(ids).ToDictionary(photo => photo.Id, photo => photo.Path);
        await CollectionService.FollowMovesAsync(before.Where(pair => after.ContainsKey(pair.Key))
            .ToDictionary(pair => pair.Value, pair => after[pair.Key], StringComparer.OrdinalIgnoreCase), cancellationToken);
        LibraryService.RaiseChanged();
    }
}

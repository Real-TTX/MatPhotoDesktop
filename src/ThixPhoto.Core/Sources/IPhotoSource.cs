using ThixPhoto.Core.Files;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Sources;

/// <summary>
/// Where the photos of a library live and how ThixPhoto reaches them: a folder (this computer, a drive, a NAS share) or a MatPhoto server. The business layer
/// talks only to this; it never knows whether a photo is a file or a record on a server.
/// </summary>
internal interface IPhotoSource : IDisposable
{
    Library Library { get; }

    /// <summary>The folder of the library on this computer (a folder library), null for MatPhoto.</summary>
    string? Root { get; }

    /// <summary>Where thumbnails are kept (the library's own cache folder or one on this computer).</summary>
    string CacheDirectory { get; }

    /// <summary>Whether photos and albums can be changed (a read-only share, a MatPhoto viewer).</summary>
    bool CanWrite { get; }

    /// <summary>Connects (mounts the share, checks the server) and makes the library's own folder when it is new.</summary>
    Task OpenAsync(CancellationToken cancellationToken);

    /// <summary>Brings the index up to date with the whole library.</summary>
    Task<ScanResult> ScanAsync(CatalogStore store, IProgress<WorkProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Takes what other computers changed since the last call (the journals, the change feed of MatPhoto); true when something changed.</summary>
    Task<bool> PollChangesAsync(CatalogStore store, CancellationToken cancellationToken);

    /// <summary>A file of the photo on this computer that can be decoded: the file itself, or a download of the original (MatPhoto).</summary>
    Task<string> GetOriginalAsync(PhotoRecord photo, CancellationToken cancellationToken);

    /// <summary>A rendered picture the server has (MatPhoto: its preview); null when the source has none and the photo is decoded here.</summary>
    Task<byte[]?> GetServerPreviewAsync(PhotoRecord photo, bool thumbnail, CancellationToken cancellationToken);

    /// <summary>The marks and the development of a photo as the source has them now (an <see cref="IOException"/> when its sidecar cannot be read now).</summary>
    Task<SidecarContent> ReadMarksAsync(PhotoRecord photo, CancellationToken cancellationToken);

    /// <summary>
    /// Asks the library for one photo and puts its answer into the index, where the library answers for one photo by itself (MatPhoto: it reads the photo's
    /// sidecar first when its record is older than its reading of sidecars). False when it does not: a folder library (its sidecar is read where the index may
    /// not know it), a MatPhoto older than that call, a photo it does not know or that moved meanwhile (the change feed brings it).
    /// </summary>
    Task<bool> RefreshAsync(CatalogStore store, PhotoRecord photo, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the marks and the development of photos (sidecars or the server); a development of null stays as the library has it (a change of marks only).
    /// A sidecar writes the development wanted (<see cref="DevelopEdit.To"/>); MatPhoto gets only what changed, so it keeps what the index does not know.
    /// Returns what the index should remember: the marks and the development as the library keeps them now, the sidecar times (MatPhoto: the versions of its
    /// pictures).
    /// </summary>
    Task<IReadOnlyList<(long Id, PhotoMarks Marks, DevelopSettings Develop, long SidecarModified)>> WriteMarksAsync(
        IReadOnlyList<(PhotoRecord Photo, PhotoMarks Marks, DevelopEdit? Develop)> changes, CancellationToken cancellationToken);

    Task CreateAlbumAsync(CatalogStore store, string albumPath, CancellationToken cancellationToken);

    Task RenameAlbumAsync(CatalogStore store, string albumPath, string newAlbumPath, CancellationToken cancellationToken);

    /// <summary>Moves photos into another album (with their sidecars); a name that is taken there gets " (2)".</summary>
    Task MovePhotosAsync(CatalogStore store, IReadOnlyList<PhotoRecord> photos, string albumPath, CancellationToken cancellationToken);

    /// <summary>Moves photos into the trash of the library.</summary>
    Task TrashPhotosAsync(CatalogStore store, IReadOnlyList<PhotoRecord> photos, CancellationToken cancellationToken);

    /// <summary>Moves an album with everything in it into the trash.</summary>
    Task TrashAlbumAsync(CatalogStore store, string albumPath, CancellationToken cancellationToken);

    Task<IReadOnlyList<TrashEntry>> ListTrashAsync(CancellationToken cancellationToken);

    Task RestoreAsync(CatalogStore store, IReadOnlyList<TrashEntry> entries, CancellationToken cancellationToken);

    /// <summary>Deletes what is in the trash for good.</summary>
    Task EmptyTrashAsync(CancellationToken cancellationToken);

    /// <summary>Puts a file into an album (copy or move); returns its path in the library.</summary>
    Task<string> ImportFileAsync(CatalogStore store, string sourcePath, string albumPath, bool move, CancellationToken cancellationToken);

    Task<IReadOnlyList<PhotoCollection>> LoadCollectionsAsync(CancellationToken cancellationToken);

    Task SaveCollectionAsync(PhotoCollection collection, CancellationToken cancellationToken);

    Task DeleteCollectionAsync(Guid id, CancellationToken cancellationToken);
}

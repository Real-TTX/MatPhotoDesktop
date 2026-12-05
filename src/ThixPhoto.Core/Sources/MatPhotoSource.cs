using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Platform;
using ThixPhoto.Core.Video;

namespace ThixPhoto.Core.Sources;

/// <summary>
/// A library on a MatPhoto server: the photos stay there, ThixPhoto keeps an index of them, shows the server's previews and writes marks, development, albums
/// and collections through MatPhoto's API for apps. MatPhoto writes the same XMP sidecars into its storage, so a folder library on the same NAS and a MatPhoto
/// library see the same marks.
/// </summary>
internal sealed class MatPhotoSource(Library library, string? token) : IPhotoSource
{
    private const string RevisionKey = "matphoto-revision";
    private const int PageSize = 500;

    /// <summary>The longest album path MatPhoto takes.</summary>
    private const int MaxPathLength = 1000;

    private static readonly TimeSpan OnePhotoTimeout = TimeSpan.FromSeconds(20);

    private static readonly string ColorNoiseReductionName = JsonNamingPolicy.CamelCase.ConvertName(nameof(DevelopSettings.ColorNoiseReduction));

    private readonly MatPhotoClient _client = MatPhotoClient.Create(library.ServerUrl, token);
    private readonly string _downloads = Path.Combine(Path.GetTempPath(), "ThixPhoto", library.Id.ToString("N"));

    public Library Library { get; } = library;

    public string? Root => null;

    public bool CanWrite { get; private set; }

    public string CacheDirectory => Path.Combine(AppPaths.LibraryDirectory(Library.Id), "cache");

    private string RemoteId => Library.RemoteLibraryId;

    public async Task OpenAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(token))
        {
            throw new StorageException(StorageErrorKind.Authentication, "ThixPhoto ist bei MatPhoto nicht angemeldet. Bitte in der Bibliothek neu anmelden.");
        }

        var libraries = await _client.GetLibrariesAsync(cancellationToken);
        var remote = libraries.FirstOrDefault(item => item.Id == RemoteId)
            ?? throw new StorageException(StorageErrorKind.Unreachable, "Die Bibliothek gibt es in MatPhoto nicht mehr (oder sie ist nicht mehr freigegeben).");
        CanWrite = remote.CanWrite;
    }

    public async Task<ScanResult> ScanAsync(CatalogStore store, IProgress<WorkProgress>? progress, CancellationToken cancellationToken)
    {
        var known = store.FileStates();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? cursor = null;
        long revision = 0;
        var added = 0;
        var changed = 0;
        do
        {
            var page = await _client.GetMediaAsync(RemoteId, cursor, PageSize, cancellationToken);
            revision = Math.Max(revision, page.Revision);
            var records = new List<(PhotoRecord, DevelopSettings, long)>();
            foreach (var media in page.Items)
            {
                var record = ToRecord(media);
                seen.Add(record.Photo.Path);
                if (!known.TryGetValue(record.Photo.Path, out var state))
                {
                    added++;
                }
                else if (state.Size != record.Photo.Size || state.SidecarModified != record.SidecarModified)
                {
                    // the file or the server's pictures of it changed (a mark comes with the change feed)
                    changed++;
                }

                records.Add(record);
            }

            store.Upsert(records);
            cursor = page.Next;
            progress?.Report(new WorkProgress(seen.Count, 0, ""));
        }
        while (cursor is not null);

        var removed = known.Keys.Where(path => !seen.Contains(path)).ToList();
        store.Delete(removed);
        var albums = await _client.GetAlbumsAsync(RemoteId, cancellationToken);
        store.ReplaceFolders(albums.Select(album => album.Path));
        store.SetState(RevisionKey, revision.ToString(CultureInfo.InvariantCulture));
        store.SetState("last-scan", AppClock.Now.ToString("O", CultureInfo.InvariantCulture));

        // every record came again with the development MatPhoto has
        store.DevelopRead();
        return new ScanResult(added, changed, removed.Count, 0, seen.Count);
    }

    public async Task<bool> PollChangesAsync(CatalogStore store, CancellationToken cancellationToken)
    {
        var since = long.TryParse(store.GetState(RevisionKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var known) ? known : 0;
        var changes = await _client.GetChangesAsync(RemoteId, since, cancellationToken);
        if (changes.Revision == since)
        {
            return false;
        }

        // every photo keeps its row and its id (the photo view and the grid hold them): a moved one moves in the index – also when photos swap their paths or
        // one takes the path another one leaves –, a deleted one leaves it, a changed one is updated where it is
        store.ApplyRemoteChanges(changes.Deleted, [.. changes.Items.Select(ToRecord)]);

        // the feed names the albums that are new, renamed, moved or counted again – not the paths an album left, never an album put into the trash: an album the
        // index does not know (one made, renamed or moved into another album elsewhere), photos that left (an album put into the trash takes its photos) or a
        // change the feed names nothing of (an empty album put into the trash) bring the server's list of albums, so no album gone elsewhere stays here
        var folders = store.Folders();
        if (changes.Albums.Any(album => !folders.Contains(album)) || changes.Deleted.Count > 0
            || (changes.Items.Count == 0 && changes.Albums.Count == 0 && !changes.CollectionsChanged))
        {
            var albums = await _client.GetAlbumsAsync(RemoteId, cancellationToken);
            store.ReplaceFolders(albums.Select(album => album.Path));
        }

        store.SetState(RevisionKey, changes.Revision.ToString(CultureInfo.InvariantCulture));
        return true;
    }

    public async Task<string> GetOriginalAsync(PhotoRecord photo, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_downloads);
        var path = Path.Combine(_downloads, $"{photo.RemoteId}-{photo.Size}{Path.GetExtension(photo.FileName)}");
        if (!File.Exists(path))
        {
            var bytes = await _client.GetFileAsync(RemoteId, photo.RemoteId!, "original", cancellationToken);
            await File.WriteAllBytesAsync(path, bytes, cancellationToken);
        }

        return path;
    }

    public bool MakesVideoPosters => false;

    public bool CanEditVideos => false;

    public Task<string?> RenderVideoAsync(PhotoRecord photo, IProgress<WorkProgress>? progress, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task<VideoEditWritten> WriteVideoEditAsync(CatalogStore store, PhotoRecord photo, VideoEditChange change, CancellationToken cancellationToken) =>
        throw new BusinessException("Zum Bearbeiten von Videos braucht MatPhoto ein Update.");

    public async Task<Func<VideoInput>> OpenVideoAsync(PhotoRecord photo, IProgress<WorkProgress>? progress, CancellationToken cancellationToken)
    {
        // as today: the original downloaded, then played here (the stream above 64 MB comes with the MatPhoto-library work)
        var path = await GetOriginalAsync(photo, cancellationToken);
        return () => VideoInput.FromFile(path);
    }

    public async Task<ServerPicture?> GetServerPreviewAsync(PhotoRecord photo, bool thumbnail, CancellationToken cancellationToken) =>
        photo.RemoteId is null ? null : await _client.GetPictureAsync(RemoteId, photo.RemoteId, thumbnail ? "thumb" : "preview", cancellationToken);

    public Task<SidecarContent> ReadMarksAsync(PhotoRecord photo, CancellationToken cancellationToken) =>
        Task.FromResult(new SidecarContent(photo.Marks, DevelopSettings.Default));

    /// <summary>
    /// <c>GET …/media/{id}</c>: MatPhoto reads the photo's sidecar first when its record is outdated, so the answer is never a reading its update replaced – or
    /// it says it could not (<c>developRead</c> false; a MatPhoto that does not tell it is taken as read). It waits <see cref="OnePhotoTimeout"/> at most (the
    /// photo view waits for it). The index takes the answer only onto the row that is still where it was asked for (<see cref="CatalogStore.PutAnswer"/>).
    /// </summary>
    public async Task<PhotoAnswer?> RefreshAsync(CatalogStore store, PhotoRecord photo, CancellationToken cancellationToken)
    {
        if (photo.RemoteId is null)
        {
            return null;
        }

        MatPhotoMediaDto? media;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(OnePhotoTimeout);
            try
            {
                media = await _client.GetOneMediaAsync(RemoteId, photo.RemoteId, timeout.Token);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new StorageException(StorageErrorKind.Unreachable, "MatPhoto antwortet nicht.", ex);
            }
        }

        if (media is null || media.Id != photo.RemoteId)
        {
            return null;
        }

        var record = ToRecord(media);
        return new PhotoAnswer(record.Develop, media.DevelopRead != false, store.PutAnswer(photo.Path, record));
    }

    /// <summary>
    /// Puts the marks, then a change of the development onto the one MatPhoto has (its answer to the marks reads the sidecar, so it knows what the index may not
    /// know yet: Lightroom's texture, split toning, noise reduction) – see <see cref="DevelopBody"/>. The index remembers what MatPhoto answered (a MatPhoto
    /// that does not know a tool yet keeps less), with the version of its pictures.
    /// </summary>
    public async Task<IReadOnlyList<(long Id, PhotoMarks Marks, DevelopSettings Develop, long SidecarModified)>> WriteMarksAsync(
        IReadOnlyList<(PhotoRecord Photo, PhotoMarks Marks, DevelopEdit? Develop)> changes, CancellationToken cancellationToken)
    {
        EnsureWritable();
        var written = new List<(long, PhotoMarks, DevelopSettings, long)>();
        foreach (var (photo, marks, develop) in changes)
        {
            var result = await _client.PutMarksAsync(RemoteId, photo.RemoteId!, marks, cancellationToken);
            if (develop is not null && DevelopBody(result.Develop, develop) is { } body)
            {
                result = await _client.PutDevelopAsync(RemoteId, photo.RemoteId!, body, cancellationToken);
            }

            written.Add((photo.Id, result.Marks?.ToMarks() ?? marks, result.Develop ?? DevelopSettings.Default, PictureStamp(result)));
        }

        return written;
    }

    /// <summary>
    /// <c>GET …/albums</c>: a folder is there when it is an album or lies above one (MatPhoto lists no year folder). The index takes the list – an album put into
    /// the trash elsewhere leaves it now (the change feed never names one).
    /// </summary>
    public async Task<bool> HasFolderAsync(CatalogStore store, string folderPath, CancellationToken cancellationToken)
    {
        var albums = await _client.GetAlbumsAsync(RemoteId, cancellationToken);
        store.ReplaceFolders(albums.Select(album => album.Path));
        return albums.Any(album => LibraryLayout.IsSameOrInside(album.Path, folderPath));
    }

    /// <summary>
    /// MatPhoto takes in an album path only names it would give itself (<c>AlbumNames.Clean</c> of every part – of any length: a date and a title of 110
    /// characters make 121 –, as its <c>CleanPath</c>), at most 1000 characters – a folder its scan found may have another (two spaces, a dot at the end): such an
    /// album can be neither renamed nor moved through the API, nothing goes into it.
    /// </summary>
    public string? RefusedFolderName(string albumPath) =>
        albumPath.Split('/').FirstOrDefault(part => !AlbumNames.Clean(part, int.MaxValue).Equals(part, StringComparison.Ordinal))
        ?? (albumPath.Length > MaxPathLength ? LibraryLayout.NameOf(albumPath) : null);

    public async Task CreateAlbumAsync(CatalogStore store, string albumPath, CancellationToken cancellationToken)
    {
        EnsureWritable();
        await _client.CreateAlbumAsync(RemoteId, albumPath, cancellationToken);
        store.AddFolder(albumPath);
    }

    /// <summary>
    /// <c>POST …/albums/rename</c> with the new path – also one in another folder: MatPhoto moves the folder with everything in it (its photos keep their ids)
    /// and makes the folders above the new place.
    /// </summary>
    public async Task RenameAlbumAsync(CatalogStore store, string albumPath, string newAlbumPath, CancellationToken cancellationToken)
    {
        EnsureWritable();
        await _client.RenameAlbumAsync(RemoteId, albumPath, newAlbumPath, cancellationToken);
        store.MoveFolder(albumPath, newAlbumPath);
    }

    public Task RemoveEmptyFolderAsync(CatalogStore store, string folderPath, CancellationToken cancellationToken)
    {
        EnsureWritable();
        if (folderPath.Length > 0)
        {
            store.RemoveFolder(folderPath);
        }

        return Task.CompletedTask;
    }

    public async Task MovePhotosAsync(CatalogStore store, IReadOnlyList<PhotoRecord> photos, string albumPath, CancellationToken cancellationToken)
    {
        EnsureWritable();
        var moved = await _client.MoveMediaAsync(RemoteId, [.. photos.Select(photo => photo.RemoteId!)], albumPath, cancellationToken);
        store.Delete(photos.Select(photo => photo.Path));
        store.Upsert([.. moved.Select(ToRecord)]);
        store.AddFolder(albumPath);
    }

    public async Task TrashPhotosAsync(CatalogStore store, IReadOnlyList<PhotoRecord> photos, CancellationToken cancellationToken)
    {
        EnsureWritable();
        await _client.TrashMediaAsync(RemoteId, [.. photos.Select(photo => photo.RemoteId!)], cancellationToken);
        store.Delete(photos.Select(photo => photo.Path));
    }

    public async Task TrashAlbumAsync(CatalogStore store, string albumPath, CancellationToken cancellationToken)
    {
        EnsureWritable();
        await _client.TrashAlbumAsync(RemoteId, albumPath, cancellationToken);
        store.RemoveFolder(albumPath);
    }

    public async Task<IReadOnlyList<TrashEntry>> ListTrashAsync(CancellationToken cancellationToken) =>
        [.. (await _client.GetTrashAsync(RemoteId, cancellationToken)).Select(item => new TrashEntry
        {
            Id = item.Id,
            OriginalPath = item.OriginalPath,
            FileName = item.FileName,
            Size = item.Size,
            DeletedDate = item.DeletedDate,
            Kind = item.Kind == "video" ? MediaKind.Video : MediaKind.Photo,
        })];

    public async Task RestoreAsync(CatalogStore store, IReadOnlyList<TrashEntry> entries, CancellationToken cancellationToken)
    {
        EnsureWritable();
        var restored = await _client.RestoreAsync(RemoteId, [.. entries.Select(entry => entry.Id)], cancellationToken);
        store.Upsert([.. restored.Select(ToRecord)]);
    }

    public Task EmptyTrashAsync(CancellationToken cancellationToken)
    {
        EnsureWritable();
        return _client.EmptyTrashAsync(RemoteId, cancellationToken);
    }

    public async Task<ImportedFile> ImportFileAsync(CatalogStore store, string sourcePath, string albumPath, bool move, bool keepDuplicate, CancellationToken cancellationToken)
    {
        EnsureWritable();
        var sidecars = FolderSource.SourceSidecars(sourcePath);
        var upload = await _client.UploadAsync(RemoteId, albumPath, sourcePath, sidecars.FirstOrDefault(), keepDuplicate, cancellationToken);
        var record = ToRecord(upload.Media);
        store.Upsert([record]);
        if (upload.AlreadyThere)
        {
            // MatPhoto has this file already: nothing was written, the card keeps it
            return new ImportedFile(record.Photo.Path, AlreadyThere: true);
        }

        store.AddFolder(albumPath);

        // a MatPhoto that knows no sidecar answers the photo without its marks: they go the usual way, so nothing of the sidecar is lost
        if (sidecars.Count > 0 && XmpSidecar.Read(sourcePath) is { } wanted
            && (!wanted.Marks.Equals(record.Photo.Marks) || !wanted.Develop.Equals(record.Develop)) && store.FindByPath(record.Photo.Path) is { } photo)
        {
            var written = await WriteMarksAsync([(photo, wanted.Marks, new DevelopEdit(record.Develop, wanted.Develop))], cancellationToken);
            store.UpdateMarks(written);
        }

        if (move)
        {
            File.Delete(sourcePath);
            FolderSource.DeleteSourceSidecars(sourcePath, sidecars);
        }

        return new ImportedFile(record.Photo.Path);
    }

    public async Task<IReadOnlyList<PhotoCollection>> LoadCollectionsAsync(CancellationToken cancellationToken)
    {
        var collections = await _client.GetCollectionsAsync(RemoteId, cancellationToken);
        return [.. collections.Select(item => new PhotoCollection
        {
            Id = Guid.TryParse(item.Id, out var id) ? id : DeterministicId(item.Id),
            Name = item.Name,
            Description = item.Description,
            Items = [.. item.MediaIds.Select(mediaId => "matphoto:" + mediaId)],
            SmartFilter = item.SmartFilter,
            UpdateDate = item.UpdateDate,
        })];
    }

    public Task SaveCollectionAsync(PhotoCollection collection, CancellationToken cancellationToken)
    {
        EnsureWritable();
        return _client.PutCollectionAsync(RemoteId, new MatPhotoCollectionDto(collection.Id.ToString("D"), collection.Name, collection.Description,
            [.. collection.Items.Where(item => item.StartsWith("matphoto:", StringComparison.Ordinal)).Select(item => item["matphoto:".Length..])],
            collection.SmartFilter, collection.UpdateDate), cancellationToken);
    }

    public Task DeleteCollectionAsync(Guid id, CancellationToken cancellationToken)
    {
        EnsureWritable();
        return _client.DeleteCollectionAsync(RemoteId, id.ToString("D"), cancellationToken);
    }

    public void Dispose()
    {
        _client.Dispose();
        try
        {
            if (Directory.Exists(_downloads))
            {
                Directory.Delete(_downloads, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the system cleans its temporary folder
        }
    }

    private void EnsureWritable()
    {
        if (!CanWrite)
        {
            throw new BusinessException($"In MatPhoto darfst du die Bibliothek „{Library.Name}“ nur ansehen.");
        }
    }

    /// <summary>
    /// What <c>PUT …/develop</c> gets for a change of the development MatPhoto answered (null: nothing to send). Onto a development: what the change made
    /// (<see cref="DevelopSettings.ChangesFrom"/>) and every other setting of the result that is not at its default – a MatPhoto that merges keeps what it is
    /// not sent, an older one that takes the body as the whole development loses nothing –, and nothing when the change makes no difference there. MatPhoto
    /// answers no development for one that develops nothing, but its sidecar may still keep values nobody sees (a split toning hue without its colour, a balance,
    /// a straightening of a thousandth of a degree): then the whole development the change wants goes, as the photo view shows it
    /// (<see cref="DevelopEdit.Wanted"/>: also a hue the view set before, which MatPhoto kept without answering it), so nothing hidden comes back with the change
    /// – but Lightroom's colour noise reduction of its RAWs only when the change made it (0 to 25 develop alike).
    /// </summary>
    private static JsonObject? DevelopBody(DevelopSettings? stored, DevelopEdit edit)
    {
        var changed = edit.To.ChangesFrom(edit.From);
        if (changed.Count == 0)
        {
            return null;
        }

        if (stored is null)
        {
            var whole = edit.Wanted.ToJson();
            if (!changed.ContainsKey(ColorNoiseReductionName))
            {
                whole.Remove(ColorNoiseReductionName);
            }

            return whole;
        }

        var wanted = stored.With(changed);
        if (wanted == stored)
        {
            return null;
        }

        var body = wanted.ChangesFrom(DevelopSettings.Default);
        foreach (var (name, value) in changed)
        {
            body[name] = value?.DeepClone();
        }

        return body;
    }

    private static (PhotoRecord Photo, DevelopSettings Develop, long SidecarModified) ToRecord(MatPhotoMediaDto media) => (new PhotoRecord
    {
        Path = LibraryLayout.Join(media.AlbumPath, media.FileName),
        AlbumPath = media.AlbumPath,
        FileName = media.FileName,
        Kind = media.Kind == "video" ? MediaKind.Video : MediaKind.Photo,
        IsRaw = media.IsRaw,
        Size = media.Size,
        Modified = media.Modified,
        TakenDate = media.TakenDate,
        Width = media.Width,
        Height = media.Height,
        CameraMake = media.CameraMake,
        CameraModel = media.CameraModel,
        LensModel = media.LensModel,
        FNumber = media.FNumber,
        ExposureTime = media.ExposureTime,
        Iso = media.Iso,
        FocalLength = media.FocalLength,
        Latitude = media.Latitude,
        Longitude = media.Longitude,
        Marks = media.Marks?.ToMarks() ?? PhotoMarks.Empty,
        RemoteId = media.Id,
        ContentHash = ContentHash.IsHash(media.ContentHash) ? media.ContentHash : null,
    }, media.Develop ?? DevelopSettings.Default, PictureStamp(media));

    /// <summary>
    /// The version of the server's pictures of a photo as a number for the index (<see cref="PhotoRecord.PictureVersion"/>; it only compares): a mark leaves it
    /// as it is, so the thumbnails and previews stay. 0 for a MatPhoto that does not tell it – its pictures are kept per development, as before.
    /// </summary>
    private static long PictureStamp(MatPhotoMediaDto media) => string.IsNullOrEmpty(media.PictureVersion) ? 0
        : BitConverter.ToInt64(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(media.PictureVersion)), 0) & long.MaxValue;

    private static Guid DeterministicId(string text) => new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
}

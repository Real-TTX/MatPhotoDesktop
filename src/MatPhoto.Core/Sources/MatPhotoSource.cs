using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Platform;
using MatPhoto.Core.Video;

namespace MatPhoto.Core.Sources;

/// <summary>
/// A library on a MatPhoto server: the photos stay there, MatPhoto keeps an index of them, shows the server's previews and writes marks, development, albums
/// and collections through MatPhoto's API for apps. MatPhoto writes the same XMP sidecars into its storage, so a folder library on the same NAS and a MatPhoto
/// library see the same marks.
/// </summary>
internal sealed class MatPhotoSource(Library library, string? token) : IPhotoSource, IServerImports
{
    private const string RevisionKey = "matphoto-revision";
    private const int PageSize = 500;

    /// <summary>So many photos go into one trash (<see cref="ChangeInBlocksAsync"/>).</summary>
    internal const int ChangeBlock = 200;

    /// <summary>So many photos go into one move: "Abbrechen" stops between two of them.</summary>
    internal static int MoveBlock { get; set; } = 50;

    /// <summary>The longest album path MatPhoto takes.</summary>
    private const int MaxPathLength = 1000;

    private static readonly TimeSpan OnePhotoTimeout = TimeSpan.FromSeconds(20);

    private static readonly string ColorNoiseReductionName = JsonNamingPolicy.CamelCase.ConvertName(nameof(DevelopSettings.ColorNoiseReduction));

    private static string VideoUpdateMessage => T("Zum Bearbeiten von Videos braucht MatPhoto ein Update.", "MatPhoto needs an update to edit videos.");

    private readonly MatPhotoClient _client = MatPhotoClient.Create(library.ServerUrl, token);
    private readonly string _downloads = Path.Combine(Business.LinuxFiles.TemporaryFolder("MatPhoto"), library.Id.ToString("N"));

    /// <summary>One download of a file at a time (the tile, the player and an export may want the same original at once).</summary>
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _downloading = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether this MatPhoto has the video API (<c>video</c> in a video's answer): null until a video came, false once one came without it or <c>PUT …/video</c>
    /// was not there.
    /// </summary>
    private bool? _videoApi;

    /// <summary>"Abgelehnte nach … Tagen in den Papierkorb" of the library in MatPhoto (<c>GET libraries</c> at the opening; 0 off, also from an older MatPhoto).</summary>
    private int _rejectedTrashDays;

    /// <summary>MatPhoto's last answer per import in review: a decision sends the files whose fate changed since.</summary>
    private readonly ConcurrentDictionary<string, ImportPlan> _answers = new(StringComparer.Ordinal);

    public Library Library { get; } = library;

    public string? Root => null;

    public bool CanWrite { get; private set; }

    public string CacheDirectory => Path.Combine(AppPaths.LibraryDirectory(Library.Id), "cache");

    private string RemoteId => Library.RemoteLibraryId;

    public async Task OpenAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(token))
        {
            throw new StorageException(StorageErrorKind.Authentication, T("Diese App ist beim MatPhoto-Server nicht angemeldet. Bitte in der Bibliothek neu anmelden.", "This app is not signed in to the MatPhoto server. Please sign in again in the library."));
        }

        var libraries = await _client.GetLibrariesAsync(cancellationToken);
        var remote = libraries.FirstOrDefault(item => item.Id == RemoteId)
            ?? throw new StorageException(StorageErrorKind.Unreachable, T("Die Bibliothek gibt es in MatPhoto nicht mehr (oder sie ist nicht mehr freigegeben).", "The library no longer exists in MatPhoto (or it is no longer shared)."));
        CanWrite = remote.CanWrite;
        _rejectedTrashDays = remote.RejectedTrashDays is { } days && days > 0 ? days : 0;

        // what an earlier run left: half downloads, and the cache trimmed to its limit
        await Task.Run(() => TrimDownloads(_downloads, keep: null), cancellationToken);
    }

    /// <summary>Above this an original is read through ranges (<see cref="HttpRangeStream"/>) instead of being downloaded first (a test sets it lower).</summary>
    internal static long StreamAbove { get; set; } = 64L * 1024 * 1024;

    /// <summary>What the downloads of a library may take on this computer; the files read longest ago go first.</summary>
    internal static long DownloadLimit { get; set; } = 2L * 1024 * 1024 * 1024;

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
        // change the feed names nothing of (an empty album put into the trash) bring the server's list of albums, so no album gone elsewhere stays here. A MatPhoto
        // that tells albumsChanged names every such change by it; the other signs are for an older one
        var folders = store.Folders();
        if (changes.AlbumsChanged == true || changes.Albums.Any(album => !folders.Contains(album)) || changes.Deleted.Count > 0
            || (changes.Items.Count == 0 && changes.Albums.Count == 0 && !changes.CollectionsChanged))
        {
            var albums = await _client.GetAlbumsAsync(RemoteId, cancellationToken);
            store.ReplaceFolders(albums.Select(album => album.Path));
        }

        store.SetState(RevisionKey, changes.Revision.ToString(CultureInfo.InvariantCulture));
        return true;
    }

    /// <summary>
    /// The original downloaded into this computer's temporary folder (<c>&lt;id&gt;-&lt;size&gt;.&lt;ext&gt;</c>), once: streamed to disk through a file of its own,
    /// one download per file at a time; the folder is kept under <see cref="DownloadLimit"/>.
    /// </summary>
    public Task<string> GetOriginalAsync(PhotoRecord photo, CancellationToken cancellationToken) =>
        DownloadOnceAsync(photo, "original", _ => $"{photo.RemoteId}-{photo.Size}{Path.GetExtension(photo.FileName)}", null, cancellationToken);

    public bool MakesVideoPosters => false;

    /// <summary>Until a video says otherwise, MatPhoto is taken to have the video API; an edit it does not know (404) switches editing off with its message.</summary>
    public bool CanEditVideos => _videoApi != false;

    /// <summary>
    /// <c>render</c>: MatPhoto's frame-exact MP4 of the edit as it is now (kept per edit; MatPhoto may first prepare it – the progress says how far). A 404 in
    /// MatPhoto's words: the video is gone; a bare one: a video with neither picture nor sound left (MatPhoto renders nothing of it), else a MatPhoto without
    /// the route.
    /// </summary>
    public async Task<string?> RenderVideoAsync(PhotoRecord photo, IProgress<WorkProgress>? progress, CancellationToken cancellationToken)
    {
        if (_videoApi == false)
        {
            throw new BusinessException(RenderUpdateMessage);
        }

        var edit = photo.EditStamp.Length > 0 ? photo.EditStamp : "original";
        try
        {
            return await DownloadOnceAsync(photo, "render", _ => $"{photo.RemoteId}-{photo.Size}-{edit}.mp4", progress, cancellationToken);
        }
        catch (StorageException ex) when (ex.IsNotFound)
        {
            throw ex.IsAnswered ? new BusinessException(GoneMessage)
                : photo.Video is { HasVideo: false } ? new BusinessException(T("Dieses Video hat kein Bild – ohne seinen Ton macht MatPhoto kein MP4 daraus.", "This video has no picture – without its sound MatPhoto makes no MP4 of it."))
                : new BusinessException(RenderUpdateMessage);
        }
    }

    private static string RenderUpdateMessage => T("Als MP4 umwandeln kann MatPhoto erst nach einem Update.", "MatPhoto can convert to MP4 only after an update.");

    private static string GoneMessage => T("Dieses Video gibt es nicht mehr.", "This video no longer exists.");

    /// <summary>
    /// A file the system's player opens: <c>play</c> – MatPhoto's H.264 rendition when the original is not one every player knows (a 3GP), else the original –;
    /// the original from a MatPhoto without the video API.
    /// </summary>
    public async Task<string> GetPlayableAsync(PhotoRecord photo, IProgress<WorkProgress>? progress, CancellationToken cancellationToken)
    {
        if (_videoApi == false)
        {
            return await GetOriginalAsync(photo, cancellationToken);
        }

        try
        {
            // what came (X-MatPhoto-Play) names the file: the rendition is an MP4, the original keeps its extension
            return await DownloadOnceAsync(photo, "play", answer => $"{photo.RemoteId}-{photo.Size}-play" + (answer?.Played switch
            {
                "rendition" => ".mp4",
                "original" => Path.GetExtension(photo.FileName),
                _ => answer?.MediaType == "video/mp4" ? ".mp4" : Path.GetExtension(photo.FileName),
            }), progress, cancellationToken);
        }
        catch (StorageException ex) when (ex.IsNotFound && !ex.IsAnswered)
        {
            // a MatPhoto without the route
            return await GetOriginalAsync(photo, cancellationToken);
        }
        catch (StorageException ex) when (ex.IsNotFound)
        {
            throw new BusinessException(GoneMessage);
        }
    }

    /// <summary><c>PUT …/video</c> with the fields the view changed – checked first on what the index has, MatPhoto checks them on what it has.</summary>
    public async Task<VideoEditWritten> WriteVideoEditAsync(CatalogStore store, PhotoRecord photo, VideoEditChange change, CancellationToken cancellationToken)
    {
        EnsureWritable();
        if (_videoApi == false)
        {
            throw new BusinessException(VideoUpdateMessage);
        }

        var (merged, _, _) = change.OnTo(store.VideoEditOf(photo.Id), photo.VideoRotation, photo.VideoFlip);
        Business.VideoService.EnsureValid(merged);
        var body = VideoBody(change);
        MatPhotoMediaDto media;
        try
        {
            media = await _client.PutVideoAsync(RemoteId, photo.RemoteId!, body, cancellationToken);
        }
        catch (StorageException ex) when (ex.IsNotFound && ex.IsAnswered)
        {
            // MatPhoto's own 404: the video is gone (deleted, in the trash, the hidden video of a Live Photo) – editing stays for the others
            throw new BusinessException(GoneMessage);
        }
        catch (StorageException ex) when (ex.IsNotFound)
        {
            // a 404 without MatPhoto's words: a MatPhoto without the route
            _videoApi = false;
            throw new BusinessException(VideoUpdateMessage);
        }

        if (media.Video is null)
        {
            _videoApi = false;
            throw new BusinessException(VideoUpdateMessage);
        }

        var record = ToRecord(media);
        store.PutAnswer(photo.Path, record);
        return new VideoEditWritten(record.Photo.Marks, record.Develop, record.Photo.VideoEdit, record.SidecarModified);
    }

    /// <summary>
    /// What the engine reads: an original up to <see cref="StreamAbove"/> downloaded once and read from disk, a larger one read where it is through HTTP ranges
    /// (one open response, a new one per seek – nothing waits for the whole file).
    /// </summary>
    public async Task<Func<VideoInput>> OpenVideoAsync(PhotoRecord photo, IProgress<WorkProgress>? progress, CancellationToken cancellationToken)
    {
        var cached = Path.Combine(_downloads, $"{photo.RemoteId}-{photo.Size}{Path.GetExtension(photo.FileName)}");
        if (photo.Size <= StreamAbove || File.Exists(cached))
        {
            var path = await GetOriginalAsync(photo, cancellationToken);
            return () => VideoInput.FromFile(path);
        }

        var address = _client.FileAddress(RemoteId, photo.RemoteId!, "original");
        var first = await HttpRangeStream.OpenAsync(_client.Streaming, address, cancellationToken);
        var name = photo.FileName;
        var stream = first;
        return () =>
        {
            // the first opening takes the stream asked for above, every other one (a player opened again) its own – its HEAD waits the idle timeout at most
            // (on the engine's thread, never the UI's); an error is an IOException, as of any read
            if (Interlocked.Exchange(ref stream, null) is not { } next)
            {
                try
                {
                    next = HttpRangeStream.OpenAsync(_client.Streaming, address, CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (StorageException ex)
                {
                    throw new IOException(ex.Message, ex);
                }
            }

            return VideoInput.FromStream(next, name);
        };
    }

    /// <summary>
    /// A file of a media downloaded once into the temporary folder of the library: one download per file at a time (a second caller waits and takes the
    /// file), then the folder is trimmed to <see cref="DownloadLimit"/>.
    /// </summary>
    private async Task<string> DownloadOnceAsync(PhotoRecord photo, string kind, Func<DownloadAnswer?, string> name, IProgress<WorkProgress>? progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_downloads);
        var key = $"{photo.RemoteId}|{kind}";
        var gate = _downloading.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            // a file of the same kind with any media type (play: MP4 or the original's)
            var known = name(null);
            var there = kind == "play"
                ? Directory.EnumerateFiles(_downloads, Path.GetFileNameWithoutExtension(known) + ".*").FirstOrDefault(file => !file.EndsWith(".part", StringComparison.Ordinal)
                    && Path.GetFileNameWithoutExtension(file) == Path.GetFileNameWithoutExtension(known))
                : File.Exists(Path.Combine(_downloads, known)) ? Path.Combine(_downloads, known) : null;
            if (there is null)
            {
                there = await _client.DownloadAsync(RemoteId, photo.RemoteId!, kind, type => Path.Combine(_downloads, name(type)), progress, cancellationToken);
                await Task.Run(() => TrimDownloads(_downloads, there), CancellationToken.None);
            }

            Touch(there);
            return there;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// The temporary folder of a library under <see cref="DownloadLimit"/>: half downloads older than a day go, then the files read longest ago until the rest
    /// fits – never <paramref name="keep"/>, a file in use stays.
    /// </summary>
    internal static void TrimDownloads(string folder, string? keep)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        var files = new DirectoryInfo(folder).GetFiles().ToList();
        foreach (var part in files.Where(file => file.Name.EndsWith(".part", StringComparison.Ordinal) && file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)).ToList())
        {
            if (DeleteQuietly(part))
            {
                files.Remove(part);
            }
        }

        var total = files.Sum(file => file.Length);
        foreach (var file in files.Where(file => !file.Name.EndsWith(".part", StringComparison.Ordinal)).OrderBy(file => file.LastAccessTimeUtc))
        {
            if (total <= DownloadLimit)
            {
                break;
            }

            var length = file.Length;
            if (!string.Equals(file.FullName, keep is null ? null : Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase) && DeleteQuietly(file))
            {
                total -= length;
            }
        }
    }

    private static bool DeleteQuietly(FileInfo file)
    {
        try
        {
            file.Delete();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Marks a download as read now (the systems do not keep the time a file was read reliably).</summary>
    private static void Touch(string file)
    {
        try
        {
            File.SetLastAccessTimeUtc(file, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // it goes earlier
        }
    }

    /// <summary>The body of <c>PUT …/video</c>: only what the view changed; <c>null</c> clears the end and the poster.</summary>
    internal static JsonObject VideoBody(VideoEditChange change)
    {
        var body = new JsonObject();
        if (change.Edit.TrimStartMs != change.FromEdit.TrimStartMs)
        {
            body["trimStartMs"] = change.Edit.TrimStartMs;
        }

        if (change.Edit.TrimEndMs != change.FromEdit.TrimEndMs)
        {
            body["trimEndMs"] = change.Edit.TrimEndMs;
        }

        if (change.Edit.PosterTimeMs != change.FromEdit.PosterTimeMs)
        {
            body["posterTimeMs"] = change.Edit.PosterTimeMs;
        }

        if (change.Edit.Mute != change.FromEdit.Mute)
        {
            body["mute"] = change.Edit.Mute;
        }

        if (change.Rotation != change.FromRotation)
        {
            body["rotation"] = ((change.Rotation % 4) + 4) % 4;
        }

        if (change.Flip != change.FromFlip)
        {
            body["flipHorizontal"] = change.Flip;
        }

        return body;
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
                throw new StorageException(StorageErrorKind.Unreachable, T("MatPhoto antwortet nicht.", "MatPhoto does not answer."), ex);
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
            if (photo.Kind == MediaKind.Video)
            {
                // a video has no development in MatPhoto: a turn or mirror (the sidecar of an imported video) goes into its video edit
                if (develop is not null && (develop.To.Rotation != develop.From.Rotation || develop.To.FlipHorizontal != develop.From.FlipHorizontal)
                    && result.Video is { } video)
                {
                    var turn = new VideoEditChange(VideoEdit.Empty, develop.To.Rotation, develop.To.FlipHorizontal, VideoEdit.Empty, develop.From.Rotation,
                        develop.From.FlipHorizontal);
                    result = await _client.PutVideoAsync(RemoteId, photo.RemoteId!, VideoBody(turn), cancellationToken);
                }
            }
            else if (develop is not null && DevelopBody(result.Develop, develop) is { } body)
            {
                result = await _client.PutDevelopAsync(RemoteId, photo.RemoteId!, body, cancellationToken);
            }

            var record = ToRecord(result);
            written.Add((photo.Id, result.Marks?.ToMarks() ?? marks, record.Develop, record.SidecarModified));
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

    /// <summary>MatPhoto lists its albums with their photos: one it still has a photo of stays, whatever the index knows.</summary>
    public async Task RemoveEmptyAlbumAsync(CatalogStore store, string albumPath, CancellationToken cancellationToken)
    {
        EnsureWritable();
        var inside = (await _client.GetAlbumsAsync(RemoteId, cancellationToken)).Where(album => LibraryLayout.IsSameOrInside(album.Path, albumPath)).ToList();
        if (inside.Any(album => album.PhotoCount > 0 || !album.Path.Equals(albumPath, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        if (inside.Count > 0)
        {
            await _client.TrashAlbumAsync(RemoteId, albumPath, cancellationToken);
        }

        store.RemoveFolder(albumPath);
    }

    public async Task<SourceChange> PutBackAsync(CatalogStore store, IReadOnlyList<(PhotoRecord Photo, string Path)> photos, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        // each into the album it came from; MatPhoto gives the names itself
        var (done, files, failed) = (0, new List<(string From, string To)>(), new List<PhotoFailure>());
        foreach (var album in photos.GroupBy(item => LibraryLayout.ParentOf(item.Path), StringComparer.OrdinalIgnoreCase))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            var before = done + failed.Count;
            var change = await MovePhotosAsync(store, [.. album.Select(item => item.Photo)], album.Key, progress is null ? null : new Progress(count => progress.Report(before + count)), cancellationToken);
            done += change.Done;
            files.AddRange(change.Files);
            failed.AddRange(change.Failed);
        }

        return new SourceChange(done, files, failed);
    }

    private sealed class Progress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    public Task<SourceChange> MovePhotosAsync(CatalogStore store, IReadOnlyList<PhotoRecord> photos, string albumPath, IProgress<int>? progress, CancellationToken cancellationToken) =>
        ChangeInBlocksAsync(store, [.. photos.Where(photo => !photo.AlbumPath.Equals(albumPath, StringComparison.OrdinalIgnoreCase))], MoveBlock, async ids =>
        {
            // never cut off: MatPhoto moves them all the same, and the index would not know
            var moved = await _client.MoveMediaAsync(RemoteId, ids, albumPath, CancellationToken.None);
            store.ApplyRemoteChanges([], [.. moved.Select(ToRecord)]);
            store.AddFolder(albumPath);
        }, photo => photo?.AlbumPath.Equals(albumPath, StringComparison.OrdinalIgnoreCase) == true, isGoneDone: false, progress, cancellationToken);

    public Task<SourceChange> TrashPhotosAsync(CatalogStore store, IReadOnlyList<PhotoRecord> photos, CancellationToken cancellationToken) =>
        ChangeInBlocksAsync(store, photos, ChangeBlock, async ids =>
        {
            await _client.TrashMediaAsync(RemoteId, ids, CancellationToken.None);
            store.ApplyRemoteChanges(ids, []);
        }, photo => photo is null, isGoneDone: true, progress: null, cancellationToken);

    /// <summary>
    /// Sends a change of photos in blocks: an answer that does not come in time stands for one block, never for all. MatPhoto goes on with the others when one photo
    /// fails, but then answers only the error – so its change feed is asked what became of each (<paramref name="isDone"/> on its row), and a block it refused
    /// because of a photo that is gone goes once more without it. What it cannot be asked about, and everything after it, counts as stayed. A cancel stops before
    /// the next block and answers what is done.
    /// </summary>
    private async Task<SourceChange> ChangeInBlocksAsync(CatalogStore store, IReadOnlyList<PhotoRecord> photos, int blockSize, Func<IReadOnlyList<string>, Task> send, Func<PhotoRecord?, bool> isDone,
        bool isGoneDone, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        EnsureWritable();
        var files = new List<(string From, string To)>();
        var failed = new List<PhotoFailure>();
        string? stopped = null;
        foreach (var block in photos.Chunk(blockSize))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            var error = stopped;
            IReadOnlyList<PhotoRecord> waiting = block;
            for (var attempt = 0; attempt < 2 && waiting.Count > 0 && stopped is null; attempt++)
            {
                try
                {
                    await send([.. waiting.Select(photo => photo.RemoteId!)]);
                    break;
                }
                catch (Exception ex) when (ex is StorageException or BusinessException)
                {
                    error = ex.Message;
                    if (!await TakeFeedAsync(store, CancellationToken.None))
                    {
                        stopped = error;
                        break;
                    }

                    var left = waiting.Where(photo => store.Find(photo.Id) is { } now && !isDone(now)).ToList();
                    if (left.Count == waiting.Count)
                    {
                        // it refused all of them: it would refuse the next ones too
                        stopped = error;
                    }

                    waiting = left;
                }
            }

            foreach (var photo in block)
            {
                var now = store.Find(photo.Id);
                if (isDone(now))
                {
                    files.Add((photo.Path, now?.Path ?? ""));
                }
                else
                {
                    failed.Add(new PhotoFailure(photo.Id, now is null && !isGoneDone ? F("{0} gibt es nicht mehr", "{0} no longer exists", photo.FileName)
                        : error?.TrimEnd('.', ' ') ?? F("{0} blieb, wo es ist", "{0} stayed where it is", photo.FileName)));
                }
            }

            progress?.Report(files.Count + failed.Count);
        }

        return new SourceChange(files.Count, files, failed);
    }

    /// <summary>
    /// Puts what MatPhoto's change feed says into the index without counting it as read (the next poll takes the same changes with everything that hangs on them:
    /// albums, collections). False when MatPhoto does not answer.
    /// </summary>
    private async Task<bool> TakeFeedAsync(CatalogStore store, CancellationToken cancellationToken)
    {
        try
        {
            var since = long.TryParse(store.GetState(RevisionKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var known) ? known : 0;
            var changes = await _client.GetChangesAsync(RemoteId, since, cancellationToken);
            store.ApplyRemoteChanges(changes.Deleted, [.. changes.Items.Select(ToRecord)]);
            return true;
        }
        catch (Exception ex) when (ex is StorageException or BusinessException)
        {
            return false;
        }
    }

    /// <summary>MatPhoto's own setting of the library (<c>rejectedTrashDays</c> of <c>GET libraries</c> at the opening): its server trashes them, MatPhoto never.</summary>
    public Task<RejectedTrash> ReadRejectedTrashAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new RejectedTrash(_rejectedTrashDays, IsSetInMatPhoto: true, CanChange: false));

    public Task WriteRejectedTrashDaysAsync(int days, CancellationToken cancellationToken) =>
        throw new BusinessException(T("Das stellst du in MatPhoto ein (Verwaltung › Speicher › die Bibliothek).", "You set this in MatPhoto (Administration › Storage › the library)."), "RejectedTrashDays");

    /// <summary>MatPhoto's rules of the library (<c>GET libraries/{id}/inbox-rules</c>); an older MatPhoto without them: the default, not changeable here.</summary>
    public async Task<InboxRuleSet> ReadInboxRulesAsync(CancellationToken cancellationToken)
    {
        try
        {
            var answer = await _client.GetInboxRulesAsync(RemoteId, cancellationToken);
            var rules = InboxRules.Parse(answer).Rules ?? InboxRules.Default;
            var custom = answer.TryGetProperty("custom", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.True;
            var canChange = answer.TryGetProperty("canChange", out var w) && w.ValueKind == System.Text.Json.JsonValueKind.True;
            return new InboxRuleSet(rules, custom, canChange && CanWrite);
        }
        catch (StorageException ex) when (ex.IsNotFound && !ex.IsAnswered)
        {
            return InboxRuleSet.Default(false);
        }
    }

    public async Task WriteInboxRulesAsync(IReadOnlyList<InboxRule>? rules, CancellationToken cancellationToken)
    {
        EnsureWritable();
        await _client.PutInboxRulesAsync(RemoteId, InboxRules.ToBody(rules), cancellationToken);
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

    public async Task<SourceChange> RestoreAsync(CatalogStore store, IReadOnlyList<TrashEntry> entries, CancellationToken cancellationToken)
    {
        EnsureWritable();
        try
        {
            var restored = await _client.RestoreAsync(RemoteId, [.. entries.Select(entry => entry.Id)], cancellationToken);
            store.ApplyRemoteChanges([], [.. restored.Select(ToRecord)]);
            return new SourceChange(entries.Count, [], []);
        }
        catch (Exception ex) when ((ex is StorageException or BusinessException) && entries.Count > 1)
        {
            // one of them failed: MatPhoto brought the others back and answers only the error – what is still in its trash stayed
            if (!await TakeFeedAsync(store, cancellationToken))
            {
                throw;
            }

            var inTrash = (await ListTrashAsync(cancellationToken)).Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
            var failed = entries.Where(entry => inTrash.Contains(entry.Id)).Select(_ => new PhotoFailure(0, ex.Message.TrimEnd('.', ' '))).ToList();
            return new SourceChange(entries.Count - failed.Count, [], failed);
        }
    }

    public Task EmptyTrashAsync(CancellationToken cancellationToken)
    {
        EnsureWritable();
        return _client.EmptyTrashAsync(RemoteId, cancellationToken);
    }

    /// <summary>MatPhoto keeps no file of an import of this computer in its trash: the import uses the system's trash where there surely is one.</summary>
    public Task<bool> TrashImportFileAsync(string sourcePath, string trashPath, CancellationToken cancellationToken) => Task.FromResult(false);

    /// <summary>
    /// What waits in the import folders of this library for the account (<c>GET import/waiting</c>, its rows of this library – also a folder whose files an open
    /// review holds all of); an older MatPhoto without it: nothing.
    /// </summary>
    public async Task<IReadOnlyList<WaitingImport>> ListWaitingAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<MatPhotoWaitingDto> rows;
        try
        {
            rows = await _client.GetWaitingImportsAsync(cancellationToken);
        }
        catch (StorageException ex) when (ex.IsNotFound && !ex.IsAnswered)
        {
            return [];
        }

        return [.. rows.Where(row => row.Library == RemoteId && (row.Count > 0 || row.Review is { Length: > 0 })).Select(MatPhotoImports.ToWaiting)];
    }

    // ---- The import MatPhoto runs (IServerImports) ------------------------------------------------------------------------------------------------------

    /// <summary>"Einsortieren" of a waiting folder: MatPhoto's open review of it, else a new import of it (moved within the library).</summary>
    public async Task<string> StartImportAsync(WaitingImport row, CancellationToken cancellationToken)
    {
        EnsureWritable();
        if (row.Review is { } review)
        {
            return review;
        }

        var started = await _client.StartImportAsync(row.Storage ?? RemoteId, row.Path, move: true, cancellationToken);
        return started.Token;
    }

    public async Task<ServerImport> GetImportAsync(string token, CancellationToken cancellationToken) =>
        Answered(await _client.GetImportAsync(token, cancellationToken));

    public async Task<byte[]?> GetImportPictureAsync(string token, string item, bool preview, CancellationToken cancellationToken)
    {
        try
        {
            return await _client.GetImportPictureAsync(token, item, preview ? "preview" : "thumb", cancellationToken);
        }
        catch (StorageException ex) when (ex.IsNotFound && !ex.IsAnswered)
        {
            // no picture of it (asked only of a MatPhoto that has them: ImportPlan.ServerEdits)
            return null;
        }
    }

    public async Task<ServerImport> DecideImportAsync(ImportPlan plan, bool start, CancellationToken cancellationToken)
    {
        EnsureWritable();
        var token = plan.Token ?? throw new ArgumentException("Not an import of MatPhoto.", nameof(plan));
        var decision = MatPhotoImports.ToDecision(plan, _answers.GetValueOrDefault(token), Library, start);
        return Answered(await _client.DecideImportAsync(token, decision, cancellationToken));
    }

    public Task<ServerImport> MoveImportItemsAsync(string token, IReadOnlyList<string> items, string? group, string? name, CancellationToken cancellationToken) =>
        EditImportAsync(() => _client.MoveImportItemsAsync(token, items, group, name, cancellationToken));

    public Task<ServerImport> MergeImportGroupsAsync(string token, string group, string into, CancellationToken cancellationToken) =>
        EditImportAsync(() => _client.MergeImportGroupsAsync(token, group, into, cancellationToken));

    public async Task CancelImportAsync(string token, CancellationToken cancellationToken)
    {
        await _client.CancelImportAsync(token, cancellationToken);
        _answers.TryRemove(token, out _);
    }

    public async Task<IReadOnlyList<ImportRun>> ImportHistoryAsync(CancellationToken cancellationToken)
    {
        try
        {
            // the imports of this library – every one of the account from a MatPhoto that tells no library
            return [.. (await _client.GetImportHistoryAsync(cancellationToken))
                .Where(row => row.State is "done" or "failed" or "cancelled" && (row.Library is null || row.Library == RemoteId))
                .Select(row => MatPhotoImports.ToRun(row, Library.Id))];
        }
        catch (StorageException ex) when (ex.IsNotFound && !ex.IsAnswered)
        {
            return [];
        }
    }

    /// <summary>A move or a merge of the review (offered only by a MatPhoto that sends <c>canSkip</c>: ImportPlan.ServerEdits).</summary>
    private async Task<ServerImport> EditImportAsync(Func<Task<MatPhotoImportDto>> edit)
    {
        EnsureWritable();
        return Answered(await edit());
    }

    /// <summary>An answer of MatPhoto's import as the review shows it, kept as the last answer of its import (what a decision compares with).</summary>
    private ServerImport Answered(MatPhotoImportDto answer)
    {
        var import = MatPhotoImports.ToImport(answer, Library);
        if (import.State == ServerImportState.Review)
        {
            _answers[import.Token] = import.Plan;
        }
        else
        {
            _answers.TryRemove(import.Token, out _);
        }

        return import;
    }

    public async Task<ImportedFile> ImportFileAsync(CatalogStore store, string sourcePath, string albumPath, bool move, bool keepDuplicate, CancellationToken cancellationToken,
        bool isLivePhoto = false, string? name = null)
    {
        EnsureWritable();
        var sidecars = FolderSource.SourceSidecars(sourcePath);
        if (isLivePhoto)
        {
            // MatPhoto gives a file a free name one by one: a name no photo of the album has with any ending keeps the video from a stranger's photo
            var taken = store.PhotoPathsIn(albumPath).Where(path => LibraryLayout.ParentOf(path).Equals(albumPath, StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var stem = Path.GetFileNameWithoutExtension(sourcePath);
            var free = stem;
            for (var number = 2; taken.Contains(free); number++)
            {
                free = $"{stem} ({number})";
            }

            name = free + Path.GetExtension(sourcePath);
        }

        var upload = await _client.UploadAsync(RemoteId, albumPath, sourcePath, sidecars.FirstOrDefault(), keepDuplicate, cancellationToken, name);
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
            && (!(wanted.Marks with { RejectedAt = record.Photo.Marks.RejectedAt }).Equals(record.Photo.Marks) || !wanted.Develop.Equals(record.Develop))
            && store.FindByPath(record.Photo.Path) is { } photo)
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

    public async Task<EditedSaved> SaveEditedAsync(CatalogStore store, EditedPicture picture, CancellationToken cancellationToken)
    {
        EnsureWritable();
        if (picture.Original?.RemoteId is { } original && await SendEditedAsync(original, picture, cancellationToken) is { } media)
        {
            // the copy may have the size it had: a download of before must not stand in for it
            ForgetDownloads(media.Id);
            var record = ToRecord(media);
            store.ApplyRemoteChanges([], [record]);
            store.AddFolder(record.Photo.AlbumPath);
            return new EditedSaved(record.Photo.Path, IsNew: media.Id != picture.Copy?.RemoteId);
        }

        // an older MatPhoto, or the original is gone there: an upload, which cannot take the place of a photo – so it takes over the marks of the copy before, which goes
        // into the trash after it (where that is not allowed, both stay)
        if (picture.Copy is { } before)
        {
            XmpSidecar.Write(picture.File, before.Marks with { Faces = [] }, store.DevelopOf(before.Id));
        }

        var saved = await ImportFileAsync(store, picture.File, picture.AlbumPath, move: false, keepDuplicate: true, cancellationToken);
        if (picture is { Copy: { } old, MayTrash: true } && (await TrashPhotosAsync(store, [old], cancellationToken)).Failed is [var failure, ..])
        {
            Log.Warning($"The copy {old.RemoteId} of before stays in MatPhoto: {failure.Text}");
        }

        return new EditedSaved(saved.Path, IsNew: picture.Copy is null);
    }

    /// <summary>The copy as MatPhoto has it now – made anew where the one of before is gone or somebody else wrote it –; null when it does not know the call or no longer has the original.</summary>
    private async Task<MatPhotoMediaDto?> SendEditedAsync(string original, EditedPicture picture, CancellationToken cancellationToken)
    {
        try
        {
            return await _client.PostEditedAsync(RemoteId, original, picture.Copy?.RemoteId, picture.Bare, isPng: picture.File.EndsWith(".png", StringComparison.Ordinal), cancellationToken);
        }
        catch (StorageException exception) when (exception.IsNotFound && exception.IsAnswered)
        {
            Log.Info("MatPhoto no longer has the original of an edited picture");
            return null;
        }
    }

    private void ForgetDownloads(string mediaId)
    {
        try
        {
            foreach (var file in Directory.Exists(_downloads) ? Directory.GetFiles(_downloads, mediaId + "-*") : [])
            {
                File.Delete(file);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"A download of before stays: {exception.Message}");
        }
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
            throw new BusinessException(F("In MatPhoto darfst du die Bibliothek „{0}“ nur ansehen.", "In MatPhoto you may only view the library “{0}”.", Library.Name));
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

    /// <summary>
    /// A media of MatPhoto as the index keeps it – the one mapping of every answer (pages, the change feed, the answers to a change, one photo): a video's turn
    /// and mirror come from its <c>video</c> (MatPhoto answers no development for a video), its edit and length too. A video without <c>video</c> tells a
    /// MatPhoto older than the video API.
    /// </summary>
    private (PhotoRecord Photo, DevelopSettings Develop, long SidecarModified) ToRecord(MatPhotoMediaDto media)
    {
        if (media.Kind == "video")
        {
            _videoApi = media.Video is not null;
        }

        return Map(media);
    }

    internal static (PhotoRecord Photo, DevelopSettings Develop, long SidecarModified) Map(MatPhotoMediaDto media)
    {
        var video = media.Kind == "video" ? media.Video : null;
        var develop = video is null ? media.Develop ?? DevelopSettings.Default
            : DevelopSettings.Default with { Rotation = (((video.Rotation ?? 0) % 4) + 4) % 4, FlipHorizontal = video.FlipHorizontal ?? false };
        var duration = media.DurationMs ?? video?.DurationMs;

        // what MatPhoto has not read yet is not known here either (null), never a video without picture or sound
        var known = video is not null && (duration is > 0 || video.VideoCodec is not null || video.AudioCodec is not null);
        var record = ToPhoto(media) with
        {
            DurationMs = duration is > 0 ? duration : null,
            VideoEdit = video is null ? VideoEdit.Empty : new VideoEdit
            {
                TrimStartMs = Math.Max(0, video.TrimStartMs ?? 0),
                TrimEndMs = video.TrimEndMs,
                PosterTimeMs = video.PosterTimeMs,
                Mute = video.Mute ?? false,
            },
            VideoRotation = develop.Rotation,
            VideoFlip = develop.FlipHorizontal,
            Video = !known ? null : new VideoFacts
            {
                DurationMs = duration is > 0 ? duration.Value : 0,
                Width = video!.Width is > 0 ? video.Width.Value : media.Width,
                Height = video.Height is > 0 ? video.Height.Value : media.Height,
                FrameRate = video.FrameRate is > 0 and < 1000 ? video.FrameRate.Value : 0,
                VideoCodec = video.VideoCodec,
                AudioCodec = video.AudioCodec,
            },
        };
        return (record, develop, PictureStamp(media));
    }

    private static PhotoRecord ToPhoto(MatPhotoMediaDto media) => new()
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
        // MatPhoto's app API does not tell what only the file says: a screenshot is known by its name, an animation and a photo without a date not at all
        Traits = Imaging.MetadataReader.IsScreenshotName(media.FileName) ? PhotoTraits.Screenshot : PhotoTraits.None,
        Marks = media.Marks?.ToMarks() ?? PhotoMarks.Empty,
        RemoteId = media.Id,
        ContentHash = ContentHash.IsHash(media.ContentHash) ? media.ContentHash : null,
    };

    /// <summary>
    /// The version of the server's pictures of a photo as a number for the index (<see cref="PhotoRecord.PictureVersion"/>; it only compares): a mark leaves it
    /// as it is, so the thumbnails and previews stay. 0 for a MatPhoto that does not tell it – its pictures are kept per development, as before.
    /// </summary>
    private static long PictureStamp(MatPhotoMediaDto media) => string.IsNullOrEmpty(media.PictureVersion) ? 0
        : BitConverter.ToInt64(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(media.PictureVersion)), 0) & long.MaxValue;

    private static Guid DeterministicId(string text) => new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
}

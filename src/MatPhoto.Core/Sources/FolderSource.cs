using System.Globalization;
using System.Text.Json;
using MatPhoto.Core.Files;
using MatPhoto.Core.Imaging;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Platform;
using MatPhoto.Core.Video;

namespace MatPhoto.Core.Sources;

/// <summary>
/// A library in a folder: of this computer, a drive, or a NAS share (connected with its own sign-in, or mounted already). The photos are files in album
/// folders, their marks and development XMP sidecars beside them, collections, journals, shared thumbnails and the trash in <c>.thixphoto/</c> (docs/FORMAT.md).
/// Several computers open the same folder: each writes only its own journal and the sidecars of what it changed.
/// </summary>
internal sealed class FolderSource(Library library, Guid deviceId, string deviceName, bool shareThumbnails, string? password) : IPhotoSource
{
    private const string JournalOffsetsKey = "journal-offsets";
    private const int BatchSize = 100;
    private const string TrashStampFormat = "yyyy-MM-dd HHmmss";

    private string? _root;

    /// <summary>Tests: runs in a poll right after the journals were read (a share that goes away for a moment then).</summary>
    internal static Action? JournalReadForTests { get; set; }

    /// <summary>Tests: runs in a rename of only the case of an album between its two steps (the second one failing then).</summary>
    internal static Action? CaseRenameForTests { get; set; }

    public Library Library { get; } = library;

    public string? Root => _root;

    public bool CanWrite { get; private set; }

    public string CacheDirectory => shareThumbnails && CanWrite && _root is not null
        ? LibraryLayout.CacheDirectory(_root)
        : Path.Combine(AppPaths.LibraryDirectory(Library.Id), "cache");

    private string RootOrThrow => _root ?? throw new InvalidOperationException("the library is not open");

    public async Task OpenAsync(CancellationToken cancellationToken)
    {
        if (Library.Kind == LibraryKind.NetworkShare)
        {
            var address = NetworkShares.Parse(Library.ShareAddress)
                ?? throw new StorageException(StorageErrorKind.Unreachable, F("„{0}“ ist keine Adresse einer Freigabe.", "“{0}” is not the address of a share.", Library.ShareAddress));
            _root = await NetworkShares.ConnectAsync(address, Library.UserName, password, Library.Id, cancellationToken);
        }
        else
        {
            _root = Library.FolderPath;
        }

        if (!Directory.Exists(_root))
        {
            throw new StorageException(StorageErrorKind.Unreachable, F("Der Ordner „{0}“ ist nicht erreichbar.", "The folder “{0}” cannot be reached.", _root));
        }

        // a library of a newer MatPhoto (a newer format) is only read: this one does not know what the newer one writes
        if (LibraryFiles.ReadManifest(_root) is { FormatVersion: > LibraryLayout.FormatVersion } newer)
        {
            CanWrite = false;
            Log.Warning($"Library {Library.Id}: format {newer.FormatVersion} of a newer MatPhoto, read only");
            return;
        }

        try
        {
            if (LibraryFiles.ReadManifest(_root) is null)
            {
                LibraryFiles.WriteManifest(_root, new LibraryManifest
                {
                    Id = Library.Id,
                    Name = Library.Name,
                    CreateDate = AppClock.Now,
                    CreatedBy = $"{AppInfo.ProductName} {AppInfo.Version}",
                });
            }

            Directory.CreateDirectory(LibraryLayout.JournalDirectory(_root));
            CanWrite = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            CanWrite = false;
            Log.Warning($"Library {Library.Id}: read only ({ex.GetType().Name})");
        }
    }

    // ---- Scan ------------------------------------------------------------------------------------------------------

    public Task<ScanResult> ScanAsync(CatalogStore store, IProgress<WorkProgress>? progress, CancellationToken cancellationToken) =>
        Task.Run(() => Scan(store, progress, cancellationToken), cancellationToken);

    private ScanResult Scan(CatalogStore store, IProgress<WorkProgress>? progress, CancellationToken cancellationToken)
    {
        var root = RootOrThrow;
        var known = store.FileStates();
        var developOutdated = store.DevelopOutdated;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new List<string>();
        var toIndex = new List<string>();
        var sidecarOnly = new List<(long Id, string Path, bool Listed, bool Unread)>();
        var readAgain = new List<(long Id, string Path)>();
        var failed = 0;

        var pending = new Stack<string>();
        pending.Push("");
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = pending.Pop();
            var directory = new DirectoryInfo(LibraryLayout.ToLocal(root, relative));
            FileSystemInfo[] entries;
            try
            {
                entries = directory.GetFileSystemInfos();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                failed++;
                continue;
            }

            var files = entries.OfType<FileInfo>().ToDictionary(file => file.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo folder)
                {
                    // the import folder at the top waits to be sorted: no album, its files no photos of the library (an index that has them loses them now)
                    if (MediaFormats.IsScanned(folder.Name) && !folder.Attributes.HasFlag(FileAttributes.ReparsePoint)
                        && !(relative.Length == 0 && LibraryLayout.IsImportsPath(folder.Name)))
                    {
                        var path = LibraryLayout.Join(relative, folder.Name);
                        folders.Add(path);
                        pending.Push(path);
                    }

                    continue;
                }

                if (entry is not FileInfo file || !MediaFormats.IsMedia(file.Name))
                {
                    continue;
                }

                var libraryPath = LibraryLayout.Join(relative, file.Name);
                seen.Add(libraryPath);
                var sidecar = SidecarStamp(files, file.Name);
                if (!known.TryGetValue(libraryPath, out var state) || state.Size != file.Length || state.Modified != Milliseconds(file.LastWriteTimeUtc) || state.TraitsUnread)
                {
                    toIndex.Add(libraryPath);
                }
                else if (state.SidecarModified != sidecar)
                {
                    sidecarOnly.Add((state.Id, libraryPath, sidecar != 0, state.SidecarModified == CatalogStore.SidecarUnread));
                }
                else if (developOutdated && sidecar != 0)
                {
                    readAgain.Add((state.Id, libraryPath));
                }
            }

            progress?.Report(new WorkProgress(0, 0, relative));
        }

        var removed = known.Keys.Where(path => !seen.Contains(path)).ToList();
        store.Delete(removed);

        // while the index holds what an older MatPhoto read: a known photo this scan cannot read keeps that reading, so it waits as unread
        // (PhotoRecord.SidecarUnread) – a change reads its sidecar first, and the next scans read it by itself
        var notRead = new List<long>();
        var added = toIndex.Count(path => !known.ContainsKey(path));
        var done = 0;
        foreach (var batch in toIndex.Chunk(BatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var records = new List<(PhotoRecord, DevelopSettings, long)>();
            foreach (var path in batch)
            {
                // a photo whose sidecar cannot be read now: a new one is indexed without what the sidecar says (every scan reads it again), a known one keeps its
                // row and its old time, so the next scan reads it again
                var record = ReadPhoto(root, path);
                var sidecarUnread = record?.SidecarModified == CatalogStore.SidecarUnread;
                if (record is null || sidecarUnread)
                {
                    failed++;
                    if (developOutdated && known.TryGetValue(path, out var state))
                    {
                        notRead.Add(state.Id);
                    }
                }

                if (record is { } read && (!sidecarUnread || !known.ContainsKey(path)))
                {
                    records.Add(read);
                }
            }

            store.Upsert(records);
            done += batch.Length;
            progress?.Report(new WorkProgress(done, toIndex.Count, batch[^1]));
        }

        // a sidecar that cannot be read now keeps what the index knows and its old time: the next scan reads it again; one that could not be read before says
        // now what the index did not know, which is no change of the photo
        var sidecarsRead = new List<(long Id, PhotoMarks Marks, DevelopSettings Develop, long SidecarModified)>();
        var readAtLast = new List<(long Id, PhotoMarks Marks, DevelopSettings Develop, long SidecarModified)>();
        var videoEdits = new List<(long Id, VideoEdit Edit)>();
        foreach (var item in sidecarOnly)
        {
            if (ReadMarksOf(root, item.Id, item.Path, item.Listed, out var unreadable, out var video) is { } read)
            {
                (item.Unread ? readAtLast : sidecarsRead).Add(read);
                videoEdits.Add((item.Id, video));
            }
            else
            {
                failed++;
                if (developOutdated && unreadable && !item.Unread)
                {
                    notRead.Add(item.Id);
                }
            }
        }

        if (sidecarsRead.Count > 0)
        {
            store.UpdateMarks(sidecarsRead);
        }

        if (readAtLast.Count > 0)
        {
            store.UpdateReadAgain(readAtLast);
        }

        // what the sidecars of videos say of their edits (after their development: the stamp takes the turn from it)
        store.UpdateVideoEdits(videoEdits);

        // the sidecars an older MatPhoto read: only a development that reads differently now changes, without counting as a change of the photo; a sidecar that
        // cannot be read now keeps the index as it is and is read again by itself at the next scans (a broken one: that MatPhoto saw the same file)
        var readDifferently = 0;
        done = 0;
        foreach (var batch in readAgain.Chunk(BatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var changed = new List<(long Id, PhotoMarks Marks, DevelopSettings Develop, long SidecarModified)>();
            var unread = new List<long>();
            foreach (var item in batch)
            {
                if (ReadMarksOf(root, item.Id, item.Path, listed: true, out var unreadable, out var video) is { } read)
                {
                    if (read.Develop != store.DevelopOf(item.Id) || !read.Marks.Faces.SequenceEqual(store.FacesOf(item.Id)))
                    {
                        changed.Add(read);
                    }

                    store.UpdateVideoEdits([(item.Id, video)]);
                }
                else if (unreadable)
                {
                    failed++;
                    unread.Add(item.Id);
                }
            }

            if (changed.Count > 0)
            {
                store.UpdateReadAgain(changed);
                readDifferently += changed.Count;
            }

            store.MarkSidecarUnread(unread);
            done += batch.Length;
            progress?.Report(new WorkProgress(done, readAgain.Count, batch[^1].Path));
        }

        // every sidecar was tried: one that could not be read waits by itself, not with every other one of the library – nothing is left that holds the older
        // MatPhoto's reading without saying so
        if (developOutdated)
        {
            store.MarkSidecarUnread(notRead);
            store.DevelopRead();
        }

        store.ReplaceFolders(folders);
        store.SetState("last-scan", AppClock.Now.ToString("O", CultureInfo.InvariantCulture));
        return new ScanResult(added, toIndex.Count - added + sidecarsRead.Count + readAtLast.Count + readDifferently, removed.Count, failed, seen.Count);
    }

    /// <summary>
    /// Reads one file of the library: its metadata, its sidecar (or the marks it carries itself). Null when the file cannot be read now; a sidecar that cannot
    /// be read now gives the photo without what it says (the marks the file carries itself, no development) and the time <see cref="CatalogStore.SidecarUnread"/>.
    /// </summary>
    private static (PhotoRecord Photo, DevelopSettings Develop, long SidecarModified)? ReadPhoto(string root, string libraryPath)
    {
        var local = LibraryLayout.ToLocal(root, libraryPath);
        var format = MediaFormats.Of(local);
        if (format is null)
        {
            return null;
        }

        try
        {
            var file = new FileInfo(local);
            if (!file.Exists)
            {
                return null;
            }

            PhotoMetadata metadata;
            using (var stream = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024))
            {
                metadata = MetadataReader.Read(stream, format);
            }

            var album = LibraryLayout.ParentOf(libraryPath);
            var dated = metadata.TakenDate
                ?? MetadataReader.DateFromName(file.Name)
                ?? AlbumNames.Parse(LibraryLayout.NameOf(album)).Date?.ToDateTime(TimeOnly.MinValue);
            var taken = dated ?? DateTime.SpecifyKind(file.LastWriteTime, DateTimeKind.Unspecified);
            var traits = (dated is null ? PhotoTraits.Undated : PhotoTraits.None)
                | (metadata.IsAnimated ? PhotoTraits.Animated : PhotoTraits.None)
                | (MetadataReader.IsScreenshot(format.Kind, metadata, file.Name) ? PhotoTraits.Screenshot : PhotoTraits.None);
            var turned = metadata.Orientation is >= 5 and <= 8;
            var sidecar = XmpSidecar.Read(local, out var status);
            if (status == SidecarStatus.Unreadable)
            {
                Log.Warning($"Scan: the sidecar of {libraryPath} could not be read");
            }

            var photo = new PhotoRecord
            {
                Path = libraryPath,
                AlbumPath = album,
                FileName = file.Name,
                Kind = format.Kind,
                IsRaw = format.IsRaw,
                Size = file.Length,
                Modified = new DateTimeOffset(file.LastWriteTimeUtc).ToUniversalTime(),
                TakenDate = taken,
                Width = turned ? metadata.Height : metadata.Width,
                Height = turned ? metadata.Width : metadata.Height,
                CameraMake = metadata.CameraMake,
                CameraModel = metadata.CameraModel,
                LensModel = metadata.LensModel,
                FNumber = metadata.FNumber,
                ExposureTime = metadata.ExposureTime,
                Iso = metadata.Iso,
                FocalLength = metadata.FocalLength,
                Latitude = metadata.Latitude,
                Longitude = metadata.Longitude,
                Traits = traits,
                Marks = sidecar?.Marks ?? metadata.EmbeddedMarks ?? PhotoMarks.Empty,
                VideoEdit = sidecar?.Video ?? VideoEdit.Empty,
            };
            return (photo, sidecar?.Develop ?? DevelopSettings.Default, status == SidecarStatus.Unreadable ? CatalogStore.SidecarUnread : SidecarStamp(local));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Scan: {libraryPath} could not be read ({ex.GetType().Name})");
            return null;
        }
    }

    /// <summary>
    /// The marks and the development the sidecar of a photo says now (none: no marks, no development). Null when it says something that cannot be read: it is
    /// broken, or – <paramref name="unreadable"/> – another program holds it, the access is missing, the share went away or the sidecar the folder listed
    /// (<paramref name="listed"/>) is not there; the index keeps what it knows of the photo, a later scan reads it again.
    /// </summary>
    private static (long Id, PhotoMarks Marks, DevelopSettings Develop, long SidecarModified)? ReadMarksOf(string root, long id, string libraryPath, bool listed,
        out bool unreadable) => ReadMarksOf(root, id, libraryPath, listed, out unreadable, out _);

    /// <inheritdoc cref="ReadMarksOf(string, long, string, bool, out bool)"/>
    /// <param name="video">What the sidecar of a video says of its edit (empty for a photo).</param>
    private static (long Id, PhotoMarks Marks, DevelopSettings Develop, long SidecarModified)? ReadMarksOf(string root, long id, string libraryPath, bool listed,
        out bool unreadable, out VideoEdit video)
    {
        video = VideoEdit.Empty;
        var local = LibraryLayout.ToLocal(root, libraryPath);
        var sidecar = XmpSidecar.Read(local, out var status);
        unreadable = status == SidecarStatus.Unreadable || (status == SidecarStatus.None && listed);
        if (unreadable || status == SidecarStatus.Broken)
        {
            Log.Warning($"Scan: the sidecar of {libraryPath} could not be read ({status})");
            return null;
        }

        video = sidecar?.Video ?? VideoEdit.Empty;
        return (id, sidecar?.Marks ?? PhotoMarks.Empty, sidecar?.Develop ?? DevelopSettings.Default, SidecarStamp(local));
    }

    /// <summary>
    /// Indexes these paths again (they changed somewhere else); paths that are gone leave the index. A photo whose sidecar cannot be read now keeps the row the
    /// index has (a new one comes without what its sidecar says, which every scan tries again).
    /// </summary>
    private void Reindex(CatalogStore store, IEnumerable<string> libraryPaths)
    {
        var root = RootOrThrow;
        var records = new List<(PhotoRecord, DevelopSettings, long)>();
        var gone = new List<string>();
        var waiting = new List<string>();
        foreach (var path in libraryPaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (LibraryLayout.IsImportsPath(path))
            {
                // a file of the import folder is never a photo of the library
                waiting.Add(path);
            }
            else if (ReadPhoto(root, path) is { } record)
            {
                if (record.SidecarModified != CatalogStore.SidecarUnread || store.FindByPath(path) is null)
                {
                    records.Add(record);
                }
            }
            else if (!File.Exists(LibraryLayout.ToLocal(root, path)))
            {
                gone.Add(path);
            }
        }

        store.Upsert(records);
        store.Delete(waiting);

        // a file is gone only while the library can be seen: a share away for a moment answers "not there" too (the next full scan tells)
        if (gone.Count > 0 && Directory.Exists(LibraryLayout.DataDirectory(root)))
        {
            store.Delete(gone);
        }
    }

    // ---- Other computers -------------------------------------------------------------------------------------------

    public Task<bool> PollChangesAsync(CatalogStore store, CancellationToken cancellationToken) => Task.Run(() =>
    {
        var root = RootOrThrow;
        var offsets = DeserializeOffsets(store.GetState(JournalOffsetsKey));
        var (entries, newOffsets) = LibraryJournal.ReadNew(root, deviceId, offsets);
        JournalReadForTests?.Invoke();
        if (entries.Count == 0)
        {
            if (newOffsets.Count != offsets.Count)
            {
                store.SetState(JournalOffsetsKey, JsonSerializer.Serialize(newOffsets));
            }

            return false;
        }

        // First what the lines mean and where the disk has their folders; the index changes only after that, and only when the library could be seen after the
        // last answer: a share away for a moment answers "not there" for every folder – then the poll stops with an IOException before it changed anything, and the
        // same lines are read again next time (a line taken twice is not one taken once: a name freed and taken again, a photo at its new place already).
        // The lines in their order; where a folder that was renamed or moved (or made and moved later) is, is asked at the end – an album made and then moved into
        // another one, a year folder emptied and made again are where the last line put them, and what is gone leaves no empty album behind. The folder above a
        // new place only comes in when it is there: that it is gone is told by a line of its own (the trash, a year folder a move emptied)
        var steps = new List<Action>();
        var unseen = false;
        bool IsThere(string folder)
        {
            var there = Directory.Exists(LibraryLayout.ToLocal(root, folder));
            unseen |= !there;
            return there;
        }

        var reindex = new List<string>();
        var placed = new List<string>();
        var made = new List<string>();
        var parents = new List<string>();

        // the folder above a folder made, moved or removed comes into the index when it is there – also a year folder an album was made in and left again, which
        // a file of another program keeps (the computer that wrote the lines has it too)
        void AddParent(string folder)
        {
            if (LibraryLayout.ParentOf(folder) is { Length: > 0 } parent)
            {
                parents.Add(parent);
            }
        }

        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            if (entry.Change != JournalChange.Collection && LibraryLayout.IsImportsPath(entry.Path))
            {
                // the import folder is no part of the library: what another computer did in it changes nothing here
                continue;
            }

            switch (entry.Change)
            {
                case JournalChange.Moved when entry.From is { } sorted && LibraryLayout.IsImportsPath(sorted):
                    // sorted out of the import folder into an album: a photo that came in (an index of before still holding it there lets it go)
                    steps.Add(() => store.Delete([sorted]));
                    reindex.Add(entry.Path);
                    break;
                case JournalChange.Moved when entry.From is { } photoFrom:
                    steps.Add(() => store.Move(photoFrom, entry.Path, LibraryLayout.ParentOf(entry.Path), LibraryLayout.NameOf(entry.Path)));
                    reindex.Add(entry.Path);
                    break;
                case JournalChange.Trashed:
                    steps.Add(() => store.Delete([entry.Path]));
                    break;
                case JournalChange.Album when entry.From is { } folderFrom:
                    // renamed or moved into another folder, with everything in it (the albums inside it too)
                    steps.Add(() => store.MoveFolder(folderFrom, entry.Path));
                    foreach (var paths in new[] { reindex, placed, made, parents })
                    {
                        FollowFolder(paths, folderFrom, entry.Path);
                    }

                    placed.Add(entry.Path);
                    AddParent(entry.Path);
                    break;
                case JournalChange.Album when entries.Skip(index + 1).Any(later => later is { Change: JournalChange.Album, From: { } from } && LibraryLayout.IsSameOrInside(entry.Path, from)):
                    // made (or removed), then moved with a folder it is in: where it is now counts. A folder that is not there now takes what the index has at
                    // its place first – an album put into the trash and made again under its name must not carry the trashed photos to where the new one went
                    if (!IsThere(entry.Path))
                    {
                        steps.Add(() => store.RemoveFolder(entry.Path));
                    }

                    placed.Add(entry.Path);
                    made.Add(entry.Path);
                    AddParent(entry.Path);
                    break;
                case JournalChange.Album:
                    // made, put into the trash or a year folder a move emptied – one line for each: the index has it as the disk has it now
                    steps.Add(IsThere(entry.Path) ? () => store.AddFolder(entry.Path) : () => store.RemoveFolder(entry.Path));
                    made.Add(entry.Path);
                    AddParent(entry.Path);
                    break;
                case JournalChange.Collection:
                    break;
                default:
                    reindex.Add(entry.Path);
                    break;
            }
        }

        // where the lines put a folder: there – or this computer moved a folder above it meanwhile (its own line never comes back to it), and only a scan of the
        // whole library finds it: what the index has of it stays until then, and that scan is wanted (a folder a later line removed left nothing behind)
        foreach (var folder in placed.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            steps.Add(IsThere(folder) ? () => store.AddFolder(folder) : () =>
            {
                if (store.HasAnythingIn(folder))
                {
                    Log.Warning($"Library {Library.Id}: {folder} is not where another computer put it; the library is read again");
                    store.WantScan();
                }
            });
        }

        foreach (var parent in parents.Distinct(StringComparer.OrdinalIgnoreCase).Where(parent => Directory.Exists(LibraryLayout.ToLocal(root, parent))))
        {
            steps.Add(() => store.AddFolder(parent));
        }

        // a folder made, put into the trash or emptied – the same line – that is there now holds only what is there: an album put into the trash and made again
        // under its name keeps no photo of the trash (what another computer moved into it meanwhile stays)
        foreach (var folder in made.Distinct(StringComparer.OrdinalIgnoreCase).Where(folder => Directory.Exists(LibraryLayout.ToLocal(root, folder))))
        {
            steps.Add(() => reindex.AddRange(store.PhotoPathsIn(folder).Where(path => !File.Exists(LibraryLayout.ToLocal(root, path)))));
        }

        if (unseen)
        {
            EnsureLibraryVisible(root);
        }

        foreach (var step in steps)
        {
            step();
        }

        Reindex(store, reindex);
        store.SetState(JournalOffsetsKey, JsonSerializer.Serialize(newOffsets));
        return true;
    }, cancellationToken);

    // ---- Photos ----------------------------------------------------------------------------------------------------

    public Task<string> GetOriginalAsync(PhotoRecord photo, CancellationToken cancellationToken) =>
        Task.FromResult(LibraryLayout.ToLocal(RootOrThrow, photo.Path));

    public Task<ServerPicture?> GetServerPreviewAsync(PhotoRecord photo, bool thumbnail, CancellationToken cancellationToken) => Task.FromResult<ServerPicture?>(null);

    public bool MakesVideoPosters => true;

    public bool CanEditVideos => true;

    public Task<string?> RenderVideoAsync(PhotoRecord photo, IProgress<WorkProgress>? progress, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task<string> GetPlayableAsync(PhotoRecord photo, IProgress<WorkProgress>? progress, CancellationToken cancellationToken) =>
        GetOriginalAsync(photo, cancellationToken);

    public Task<VideoEditWritten> WriteVideoEditAsync(CatalogStore store, PhotoRecord photo, VideoEditChange change, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            EnsureWritable();
            var local = LibraryLayout.ToLocal(RootOrThrow, photo.Path);

            // what the sidecar has now (another computer may have changed it): the change goes onto it; one that cannot be read now is not written over
            var content = ReadSidecar(local, photo.FileName);
            var develop = content?.Develop ?? store.DevelopOf(photo.Id);
            var (edit, rotation, flip) = change.OnTo(content?.Video ?? store.VideoEditOf(photo.Id), develop.Rotation, develop.FlipHorizontal);
            Business.VideoService.EnsureValid(edit);
            develop = develop with { Rotation = ((rotation % 4) + 4) % 4, FlipHorizontal = flip };
            var marks = content?.Marks ?? photo.Marks;
            XmpSidecar.Write(local, marks, develop, (photo.Width, photo.Height), edit);
            Journal([Entry(JournalChange.Photo, photo.Path)]);
            return new VideoEditWritten(marks, develop, edit, SidecarStamp(local));
        }, cancellationToken);

    public Task<Func<VideoInput>> OpenVideoAsync(PhotoRecord photo, IProgress<WorkProgress>? progress, CancellationToken cancellationToken)
    {
        var path = LibraryLayout.ToLocal(RootOrThrow, photo.Path);
        return Task.FromResult<Func<VideoInput>>(() => VideoInput.FromFile(path));
    }

    public Task<SidecarContent> ReadMarksAsync(PhotoRecord photo, CancellationToken cancellationToken) => Task.Run(() =>
        ReadSidecar(LibraryLayout.ToLocal(RootOrThrow, photo.Path), photo.FileName) ?? new SidecarContent(photo.Marks, DevelopSettings.Default), cancellationToken);

    public Task<PhotoAnswer?> RefreshAsync(CatalogStore store, PhotoRecord photo, CancellationToken cancellationToken) => Task.FromResult<PhotoAnswer?>(null);

    public Task<IReadOnlyList<(long Id, PhotoMarks Marks, DevelopSettings Develop, long SidecarModified)>> WriteMarksAsync(
        IReadOnlyList<(PhotoRecord Photo, PhotoMarks Marks, DevelopEdit? Develop)> changes, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        var written = new List<(long, PhotoMarks, DevelopSettings, long)>();
        foreach (var (photo, marks, change) in changes)
        {
            var local = LibraryLayout.ToLocal(root, photo.Path);

            // marks only: the development the sidecar has (a broken one is replaced; one that cannot be read now is not written over with none)
            var develop = change?.To ?? ReadSidecar(local, photo.FileName)?.Develop ?? DevelopSettings.Default;
            XmpSidecar.Write(local, marks, develop, (photo.Width, photo.Height));
            written.Add((photo.Id, marks, develop, SidecarStamp(local)));
        }

        Journal(changes.Select(change => Entry(JournalChange.Photo, change.Photo.Path)));
        return (IReadOnlyList<(long, PhotoMarks, DevelopSettings, long)>)written;
    }, cancellationToken);

    // ---- Albums ----------------------------------------------------------------------------------------------------

    public Task<bool> HasFolderAsync(CatalogStore store, string folderPath, CancellationToken cancellationToken) =>
        Task.Run(() => Directory.Exists(LibraryLayout.ToLocal(RootOrThrow, folderPath)), cancellationToken);

    public string? RefusedFolderName(string albumPath) => null;

    public Task CreateAlbumAsync(CatalogStore store, string albumPath, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        Directory.CreateDirectory(LibraryLayout.ToLocal(RootOrThrow, albumPath));
        var parent = LibraryLayout.ParentOf(albumPath);
        if (parent.Length > 0)
        {
            store.AddFolder(parent);
        }

        store.AddFolder(albumPath);
        Journal([Entry(JournalChange.Album, albumPath)]);
    }, cancellationToken);

    public Task RenameAlbumAsync(CatalogStore store, string albumPath, string newAlbumPath, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        var source = LibraryLayout.ToLocal(root, albumPath);
        var target = LibraryLayout.ToLocal(root, newAlbumPath);
        var parentFolder = LibraryLayout.ParentOf(newAlbumPath);
        var parentLocal = Path.GetDirectoryName(target)!;
        var madeParent = false;
        if (!Directory.Exists(parentLocal))
        {
            // only a year folder is made for an album (its "Oberste Ebene"): any other folder that is not there went meanwhile – into the trash of another
            // computer, elsewhere – and must not come back with this album in it
            if (!LibraryLayout.IsYearFolder(parentFolder))
            {
                throw new BusinessException(F("Den Ordner „{0}“ gibt es nicht mehr.", "The folder “{0}” no longer exists.", LibraryLayout.NameOf(parentFolder)), "Parent");
            }

            Directory.CreateDirectory(parentLocal);
            madeParent = true;
        }

        if (source.Equals(target, StringComparison.OrdinalIgnoreCase))
        {
            // only the case of the name changes: through a name of its own, which every file system takes. When the second step fails (a folder of the new
            // spelling beside it on a share that tells the case apart, a sharing violation), the album gets its name back – nothing is left half renamed
            var between = UniquePath(source + ".renaming");
            Directory.Move(source, between);
            try
            {
                CaseRenameForTests?.Invoke();
                Directory.Move(between, target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try
                {
                    Directory.Move(between, source);
                }
                catch (Exception back) when (back is IOException or UnauthorizedAccessException)
                {
                    Log.Warning($"Library {Library.Id}: {albumPath} stays as {Path.GetFileName(between)} ({back.GetType().Name})");
                }

                throw;
            }
        }
        else
        {
            try
            {
                Directory.Move(source, target);
            }
            catch (Exception) when (madeParent)
            {
                // the album did not move (a photo of it open in another program, the album gone meanwhile): the year folder made for it goes again – nothing
                // is left half done
                RemoveFolderMadeForMove(parentLocal, parentFolder);
                throw;
            }
        }

        store.MoveFolder(albumPath, newAlbumPath);
        if (LibraryLayout.ParentOf(newAlbumPath) is { Length: > 0 } parent)
        {
            store.AddFolder(parent);
        }

        Journal([Entry(JournalChange.Album, newAlbumPath, albumPath)]);
    }, cancellationToken);

    public Task RemoveEmptyFolderAsync(CatalogStore store, string folderPath, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        if (folderPath.Length == 0)
        {
            return;
        }

        var local = LibraryLayout.ToLocal(RootOrThrow, folderPath);
        try
        {
            if (Directory.Exists(local))
            {
                // what a system or a NAS leaves in a folder by itself (Finder's .DS_Store, Thumbs.db, desktop.ini, Synology's @eaDir) is nothing: it goes
                // with the folder; anything else (a file of another program) keeps the folder – the list of the albums shows it then, so it can be deleted
                var folder = new DirectoryInfo(local);
                var entries = folder.GetFileSystemInfos();
                if (!entries.All(entry => MediaFormats.IsSystemLeftover(entry.Name)))
                {
                    return;
                }

                if (folder.Attributes.HasFlag(FileAttributes.ReadOnly))
                {
                    folder.Attributes &= ~FileAttributes.ReadOnly; // Windows marks a folder with a desktop.ini so, and does not delete it then
                }

                foreach (var entry in entries)
                {
                    if (entry is DirectoryInfo leftover)
                    {
                        leftover.Delete(recursive: true);
                    }
                    else
                    {
                        entry.Attributes = FileAttributes.Normal;
                        entry.Delete();
                    }
                }

                folder.Delete(recursive: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Library {Library.Id}: the empty folder {folderPath} could not be removed ({ex.GetType().Name})");
            return;
        }

        store.RemoveFolder(folderPath);
        Journal([Entry(JournalChange.Album, folderPath)]);
    }, cancellationToken);

    /// <summary>
    /// The year folder <see cref="RenameAlbumAsync"/> made for an album that then did not move goes again – only while it is empty (another computer may have
    /// put an album into it meanwhile); a failure only leaves it, with a log line.
    /// </summary>
    private void RemoveFolderMadeForMove(string local, string folderPath)
    {
        try
        {
            Directory.Delete(local, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Library {Library.Id}: the folder {folderPath} made for a move that failed stays ({ex.GetType().Name})");
        }
    }

    public Task MovePhotosAsync(CatalogStore store, IReadOnlyList<PhotoRecord> photos, string albumPath, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        var targetFolder = LibraryLayout.ToLocal(root, albumPath);
        Directory.CreateDirectory(targetFolder);
        var entries = new List<JournalEntry>();
        foreach (var photo in photos.Where(photo => !photo.AlbumPath.Equals(albumPath, StringComparison.OrdinalIgnoreCase)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = LibraryLayout.ToLocal(root, photo.Path);
            var target = UniquePath(Path.Combine(targetFolder, photo.FileName));
            MoveWithSidecars(source, target, photo.IsRaw);
            var newPath = LibraryLayout.ToLibrary(root, target);
            store.Move(photo.Path, newPath, albumPath, Path.GetFileName(target));
            entries.Add(Entry(JournalChange.Moved, newPath, photo.Path));
        }

        store.AddFolder(albumPath);
        Journal(entries);
    }, cancellationToken);

    // ---- Trash -----------------------------------------------------------------------------------------------------

    public Task TrashPhotosAsync(CatalogStore store, IReadOnlyList<PhotoRecord> photos, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        var trash = NewTrashFolder(root);
        var entries = new List<JournalEntry>();
        foreach (var photo in photos)
        {
            var target = Path.Combine(trash, photo.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            MoveWithSidecars(LibraryLayout.ToLocal(root, photo.Path), target, photo.IsRaw);
            entries.Add(Entry(JournalChange.Trashed, photo.Path));
        }

        store.Delete(photos.Select(photo => photo.Path));
        Journal(entries);
    }, cancellationToken);

    public Task<RejectedTrash> ReadRejectedTrashAsync(CancellationToken cancellationToken) => Task.Run(() =>
        new RejectedTrash(LibraryFiles.ReadManifest(RootOrThrow)?.RejectedTrashDays ?? 0, IsSetInMatPhoto: false, CanChange: CanWrite), cancellationToken);

    public Task WriteRejectedTrashDaysAsync(int days, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        WriteRejectedTrashDays(RootOrThrow, Library, days);
    }, cancellationToken);

    /// <summary>The rules of the inbox: <c>.thixphoto/inbox-rules.json</c> (FORMAT.md); none or a file that cannot be read now is the default.</summary>
    public Task<InboxRuleSet> ReadInboxRulesAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        var file = Path.Combine(LibraryLayout.DataDirectory(RootOrThrow), InboxRules.FileName);
        try
        {
            return File.Exists(file) && InboxRules.Parse(File.ReadAllText(file)).Rules is { } rules
                ? new InboxRuleSet(rules, true, CanWrite)
                : InboxRuleSet.Default(CanWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return InboxRuleSet.Default(CanWrite);
        }
    }, cancellationToken);

    /// <summary>Writes <c>.thixphoto/inbox-rules.json</c> atomically (null: the file goes, the default again).</summary>
    public Task WriteInboxRulesAsync(IReadOnlyList<InboxRule>? rules, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var folder = LibraryLayout.DataDirectory(RootOrThrow);
        var file = Path.Combine(folder, InboxRules.FileName);
        if (rules is null)
        {
            File.Delete(file);
            return;
        }

        Directory.CreateDirectory(folder);
        var temporary = file + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(temporary, InboxRules.ToJson(rules) + "\n", new System.Text.UTF8Encoding(false));
        File.Move(temporary, file, overwrite: true);
    }, cancellationToken);

    /// <summary>
    /// "Abgelehnte nach … Tagen in den Papierkorb" into the manifest of the library in <paramref name="root"/> (also of one that is not open), every other entry
    /// kept; a library without a manifest gets one.
    /// </summary>
    internal static void WriteRejectedTrashDays(string root, Library library, int days)
    {
        var read = LibraryFiles.ReadManifest(root);
        if (read is null && File.Exists(LibraryLayout.ManifestFile(root)))
        {
            // there but not readable now (another computer writes it, the share hiccups): never written over with a new one
            throw new BusinessException(T("Die Beschreibung der Bibliothek (.thixphoto/library.json) kann gerade nicht gelesen werden. Versuche es gleich noch einmal.",
                "The description of the library (.thixphoto/library.json) cannot be read right now. Try again in a moment."));
        }

        var manifest = read ?? new LibraryManifest
        {
            Id = library.Id,
            Name = library.Name,
            CreateDate = AppClock.Now,
            CreatedBy = $"{AppInfo.ProductName} {AppInfo.Version}",
        };
        if (manifest.FormatVersion > LibraryLayout.FormatVersion)
        {
            throw new BusinessException(F("Die Bibliothek „{0}“ kann nur gelesen werden.", "The library “{0}” is read only.", library.Name));
        }

        LibraryFiles.WriteManifest(root, manifest with { RejectedTrashDays = days });
    }

    public Task TrashAlbumAsync(CatalogStore store, string albumPath, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        var batch = NewTrashFolder(root);
        var inTrash = albumPath.Replace('/', Path.DirectorySeparatorChar);
        if (Path.Exists(Path.Combine(batch, inTrash)))
        {
            // photos of it went into the trash in this second already (on this computer or another one): the album gets a batch of its own beside it
            batch = UniquePath(batch);
        }

        var target = Path.Combine(batch, inTrash);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Directory.Move(LibraryLayout.ToLocal(root, albumPath), target);
        store.RemoveFolder(albumPath);
        Journal([Entry(JournalChange.Album, albumPath)]);
    }, cancellationToken);

    public Task<IReadOnlyList<TrashEntry>> ListTrashAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        var trash = LibraryLayout.TrashDirectory(RootOrThrow);
        var entries = new List<TrashEntry>();
        if (!Directory.Exists(trash))
        {
            return (IReadOnlyList<TrashEntry>)entries;
        }

        foreach (var batch in Directory.EnumerateDirectories(trash))
        {
            var stamp = Path.GetFileName(batch);
            var deleted = stamp.Length >= TrashStampFormat.Length
                && DateTimeOffset.TryParseExact(stamp[..TrashStampFormat.Length], TrashStampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var when)
                ? when
                : new DateTimeOffset(Directory.GetCreationTime(batch));
            foreach (var file in new DirectoryInfo(batch).EnumerateFiles("*", SearchOption.AllDirectories).Where(file => MediaFormats.IsMedia(file.Name)))
            {
                var original = Path.GetRelativePath(batch, file.FullName).Replace('\\', '/');
                entries.Add(new TrashEntry
                {
                    Id = stamp + "/" + original,
                    OriginalPath = original,
                    FileName = file.Name,
                    Size = file.Length,
                    DeletedDate = deleted,
                    Kind = MediaFormats.Of(file.Name)?.Kind ?? MediaKind.Photo,
                });
            }
        }

        return entries.OrderByDescending(entry => entry.DeletedDate).ThenBy(entry => entry.OriginalPath, StringComparer.OrdinalIgnoreCase).ToList();
    }, cancellationToken);

    public Task RestoreAsync(CatalogStore store, IReadOnlyList<TrashEntry> entries, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        var trash = LibraryLayout.TrashDirectory(root);
        var restored = new List<string>();
        foreach (var entry in entries)
        {
            var source = Path.GetFullPath(Path.Combine(trash, entry.Id.Replace('/', Path.DirectorySeparatorChar)));
            if (!source.StartsWith(Path.GetFullPath(trash), StringComparison.OrdinalIgnoreCase) || !File.Exists(source))
            {
                continue;
            }

            var target = UniquePath(LibraryLayout.ToLocal(root, entry.OriginalPath));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            MoveWithSidecars(source, target, MediaFormats.Of(source)?.IsRaw == true);
            var path = LibraryLayout.ToLibrary(root, target);
            if (LibraryLayout.IsImportsPath(path))
            {
                // a file an import discarded goes back into the import folder, where it waits again
                continue;
            }

            restored.Add(path);
            store.AddFolder(LibraryLayout.ParentOf(path));
        }

        RemoveEmptyFolders(trash);
        Reindex(store, restored);
        Journal(restored.Select(path => Entry(JournalChange.Restored, path)));
    }, cancellationToken);

    public Task EmptyTrashAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var trash = LibraryLayout.TrashDirectory(RootOrThrow);
        if (Directory.Exists(trash))
        {
            foreach (var batch in Directory.EnumerateDirectories(trash))
            {
                Directory.Delete(batch, recursive: true);
            }
        }
    }, cancellationToken);

    // ---- Import ----------------------------------------------------------------------------------------------------

    public Task<ImportedFile> ImportFileAsync(CatalogStore store, string sourcePath, string albumPath, bool move, bool keepDuplicate, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        if (LibraryLayout.IsImportsPath(albumPath))
        {
            throw new BusinessException(T("In den Importordner kann nichts importiert werden.", "Nothing can be imported into the import folder."), "Album");
        }

        var folder = LibraryLayout.ToLocal(root, albumPath);
        Directory.CreateDirectory(folder);
        var target = UniquePath(Path.Combine(folder, Path.GetFileName(sourcePath)));
        if (LibraryLayout.IsSameOrInsideLocal(sourcePath, root))
        {
            return SortIntoAlbum(store, root, sourcePath, target, albumPath);
        }

        var temporary = target + ".importing";
        File.Copy(sourcePath, temporary, overwrite: true);
        File.SetLastWriteTimeUtc(temporary, File.GetLastWriteTimeUtc(sourcePath));
        File.Move(temporary, target);
        var sidecars = SourceSidecars(sourcePath);
        foreach (var sidecar in sidecars)
        {
            if (!File.Exists(LibraryLayout.SidecarOf(target)))
            {
                File.Copy(sidecar, LibraryLayout.SidecarOf(target));
                File.SetLastWriteTimeUtc(LibraryLayout.SidecarOf(target), File.GetLastWriteTimeUtc(sidecar));
            }
        }

        if (move)
        {
            // the card is emptied: the file and the sidecars that came along (an Adobe sidecar another file of that name shares stays)
            File.Delete(sourcePath);
            DeleteSourceSidecars(sourcePath, sidecars);
        }

        var path = LibraryLayout.ToLibrary(root, target);
        Reindex(store, [path]);
        store.AddFolder(albumPath);
        Journal([Entry(JournalChange.Added, path)]);
        return new ImportedFile(path);
    }, cancellationToken);

    /// <summary>
    /// A file of the import folder sorted into an album: moved on the share (one move – never a copy and a delete) with its sidecar (Adobe's of its name becomes
    /// its own; one another photo of that name shares is copied and stays for it), and a journal line <c>Moved</c>, so the other computers take it in. Once the
    /// photo moved it is imported, whatever follows: a sidecar that cannot follow stays where it was (logged), the line is written, and an index that cannot
    /// take it now (the library closed meanwhile, a share away) catches up at the next scan. The index loses the row of the import folder an index of before
    /// may still hold.
    /// </summary>
    private ImportedFile SortIntoAlbum(CatalogStore store, string root, string sourcePath, string target, string albumPath)
    {
        var from = LibraryLayout.ToLibrary(root, sourcePath);
        var sidecar = SourceSidecars(sourcePath).FirstOrDefault();
        var shared = sidecar is not null && !sidecar.Equals(LibraryLayout.SidecarOf(sourcePath), StringComparison.OrdinalIgnoreCase) && HasNamesake(sourcePath);
        File.Move(sourcePath, target);
        var path = LibraryLayout.ToLibrary(root, target);
        if (sidecar is not null && !File.Exists(LibraryLayout.SidecarOf(target)))
        {
            try
            {
                if (shared)
                {
                    File.Copy(sidecar, LibraryLayout.SidecarOf(target));
                    File.SetLastWriteTimeUtc(LibraryLayout.SidecarOf(target), File.GetLastWriteTimeUtc(sidecar));
                }
                else
                {
                    File.Move(sidecar, LibraryLayout.SidecarOf(target));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"Import: the sidecar of {path} stays in the import folder ({ex.Message})");
            }
        }

        // never throws (a journal that cannot be written is logged): the other computers take the photo with its sidecar, else at their next scan
        Journal([Entry(JournalChange.Moved, path, from)]);
        try
        {
            store.Delete([from]);
            Reindex(store, [path]);
            store.AddFolder(albumPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LibraryClosedException)
        {
            Log.Info($"Import: {path} comes into the index with the next scan ({ex.GetType().Name})");
        }

        return new ImportedFile(path);
    }

    /// <summary>
    /// A file an import discards goes into the library's trash under <paramref name="trashPath"/> (a path of the import folder: brought back, it waits there again),
    /// with its sidecar – also from a card (a move to another drive copies and then deletes, into the trash). No journal line: the import folder is no part of
    /// the library.
    /// </summary>
    public Task<bool> TrashImportFileAsync(string sourcePath, string trashPath, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        var target = UniquePath(Path.Combine(NewTrashFolder(root), trashPath.Replace('/', Path.DirectorySeparatorChar)));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var sidecar = SourceSidecars(sourcePath).FirstOrDefault();
        var shared = sidecar is not null && !sidecar.Equals(LibraryLayout.SidecarOf(sourcePath), StringComparison.OrdinalIgnoreCase) && HasNamesake(sourcePath);
        File.Move(sourcePath, target);
        if (sidecar is not null)
        {
            if (shared)
            {
                File.Copy(sidecar, LibraryLayout.SidecarOf(target), overwrite: true);
            }
            else
            {
                File.Move(sidecar, LibraryLayout.SidecarOf(target), overwrite: true);
            }
        }

        return true;
    }, cancellationToken);

    /// <summary>
    /// The folders below the import folder (<c>Imports/Backup Anna iPhone</c>, found without case) with the photos and videos in them and their size – the
    /// folders a scan leaves out are left out here too; an empty one is not listed.
    /// </summary>
    public Task<IReadOnlyList<WaitingImport>> ListWaitingAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        var root = RootOrThrow;
        var rows = new List<WaitingImport>();
        var imports = new DirectoryInfo(root).EnumerateDirectories().FirstOrDefault(folder => LibraryLayout.IsImportsPath(folder.Name));
        if (imports is null)
        {
            return (IReadOnlyList<WaitingImport>)rows;
        }

        foreach (var folder in imports.EnumerateDirectories().Where(folder => MediaFormats.IsScanned(folder.Name)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (count, bytes) = CountMedia(folder, cancellationToken);
            if (count > 0)
            {
                var path = LibraryLayout.Join(LibraryLayout.ImportsFolder, folder.Name);
                rows.Add(new WaitingImport { Key = path, Name = folder.Name, Count = count, Bytes = bytes, LocalPath = folder.FullName, Path = path });
            }
        }

        return rows.OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }, cancellationToken);

    /// <summary>The photos and videos in a folder and the folders in it a scan enters, and their bytes.</summary>
    private static (int Count, long Bytes) CountMedia(DirectoryInfo folder, CancellationToken cancellationToken)
    {
        var (count, bytes) = (0, 0L);
        var pending = new Stack<DirectoryInfo>([folder]);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileSystemInfo[] entries;
            try
            {
                entries = pending.Pop().GetFileSystemInfos();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo child && MediaFormats.IsScanned(child.Name) && !child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    pending.Push(child);
                }
                else if (entry is FileInfo file && MediaFormats.IsMedia(file.Name))
                {
                    count++;
                    bytes += file.Length;
                }
            }
        }

        return (count, bytes);
    }

    /// <summary>The sidecars of a file outside a library: MatPhoto's <c>IMG.JPG.xmp</c>, else Adobe's <c>IMG.xmp</c> (the first one there is taken).</summary>
    internal static IReadOnlyList<string> SourceSidecars(string sourcePath) =>
        LibraryLayout.ExistingSidecarOf(sourcePath) is { } sidecar ? [sidecar] : [];

    /// <summary>
    /// Takes the sidecars of a file the import moved out of the source – but an Adobe sidecar another photo of that name still shares (<c>IMG.CR2</c> and
    /// <c>IMG.JPG</c> with one <c>IMG.xmp</c>) stays for that one.
    /// </summary>
    internal static void DeleteSourceSidecars(string sourcePath, IReadOnlyList<string> sidecars)
    {
        foreach (var sidecar in sidecars.Where(sidecar => sidecar.Equals(LibraryLayout.SidecarOf(sourcePath), StringComparison.OrdinalIgnoreCase) || !HasNamesake(sourcePath)))
        {
            File.Delete(sidecar);
        }
    }

    /// <summary>Another photo of the same name with another extension beside it.</summary>
    private static bool HasNamesake(string sourcePath)
    {
        var folder = Path.GetDirectoryName(sourcePath)!;
        var stem = Path.GetFileNameWithoutExtension(sourcePath);
        return Directory.EnumerateFiles(folder, stem + ".*").Any(file => !file.Equals(sourcePath, StringComparison.OrdinalIgnoreCase) && MediaFormats.IsMedia(Path.GetFileName(file)));
    }

    // ---- Collections -----------------------------------------------------------------------------------------------

    public Task<IReadOnlyList<PhotoCollection>> LoadCollectionsAsync(CancellationToken cancellationToken) =>
        Task.Run(() => LibraryFiles.ReadCollections(RootOrThrow), cancellationToken);

    public Task SaveCollectionAsync(PhotoCollection collection, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        LibraryFiles.WriteCollection(RootOrThrow, collection);
        Journal([Entry(JournalChange.Collection, collection.Id.ToString("N"))]);
    }, cancellationToken);

    public Task DeleteCollectionAsync(Guid id, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        LibraryFiles.DeleteCollection(RootOrThrow, id);
        Journal([Entry(JournalChange.Collection, id.ToString("N"))]);
    }, cancellationToken);

    public void Dispose()
    {
        // a connected share stays connected for the session (like a mapped drive)
    }

    // ---- Plumbing --------------------------------------------------------------------------------------------------

    private void EnsureWritable()
    {
        if (!CanWrite)
        {
            throw new BusinessException(F("Die Bibliothek „{0}“ kann nur gelesen werden.", "The library “{0}” is read only.", Library.Name));
        }
    }

    private JournalEntry Entry(JournalChange change, string path, string? from = null) =>
        new() { Time = AppClock.UtcNow, Change = change, Path = path, From = from, Device = deviceName };

    private void Journal(IEnumerable<JournalEntry> entries)
    {
        try
        {
            LibraryJournal.Append(RootOrThrow, deviceId, entries);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Journal of {Library.Id} could not be written ({ex.GetType().Name})");
        }
    }

    /// <summary>
    /// The sidecar of a photo (null: none, or a broken one); an <see cref="IOException"/> when it is there but cannot be read now – nothing may then be written
    /// as if it said nothing.
    /// </summary>
    private static SidecarContent? ReadSidecar(string localPhotoPath, string fileName)
    {
        var content = XmpSidecar.Read(localPhotoPath, out var status);
        return status == SidecarStatus.Unreadable
            ? throw new IOException(F("Die XMP-Datei von „{0}“ kann gerade nicht gelesen werden – ein anderes Programm hat sie geöffnet, der Zugriff fehlt "
                + "oder die Freigabe ist nicht erreichbar. Bitte später noch einmal versuchen.",
                "The XMP file of “{0}” cannot be read right now – another program has it open, access is missing "
                + "or the share cannot be reached. Please try again later.", fileName))
            : content;
    }

    /// <summary>The time of a photo's sidecar (its own or Adobe's, the later one; 0 without one).</summary>
    private static long SidecarStamp(string localPhotoPath)
    {
        long stamp = 0;
        foreach (var path in new[] { LibraryLayout.SidecarOf(localPhotoPath), LibraryLayout.AdobeSidecarOf(localPhotoPath) })
        {
            if (path != LibraryLayout.SidecarOf(localPhotoPath) && !LibraryLayout.MayUseAdobeSidecar(localPhotoPath))
            {
                // the Adobe sidecar of a Live Photo is its photo's
                continue;
            }

            var info = new FileInfo(path);
            if (info.Exists)
            {
                stamp = Math.Max(stamp, Milliseconds(info.LastWriteTimeUtc));
            }
        }

        return stamp;
    }

    private static long SidecarStamp(Dictionary<string, FileInfo> files, string fileName)
    {
        long stamp = 0;
        if (files.TryGetValue(fileName + ".xmp", out var own))
        {
            stamp = Milliseconds(own.LastWriteTimeUtc);
        }

        if (files.TryGetValue(Path.ChangeExtension(fileName, ".xmp"), out var adobe) && !IsVideoBesidePhoto(files, fileName))
        {
            stamp = Math.Max(stamp, Milliseconds(adobe.LastWriteTimeUtc));
        }

        return stamp;
    }

    /// <summary>A video with a photo of its name in the same folder (a Live Photo): Adobe's sidecar of that name is the photo's.</summary>
    private static bool IsVideoBesidePhoto(Dictionary<string, FileInfo> files, string fileName)
    {
        if (MediaFormats.Of(fileName)?.Kind != MediaKind.Video)
        {
            return false;
        }

        var stem = Path.GetFileNameWithoutExtension(fileName);
        return files.Keys.Any(name => Path.GetFileNameWithoutExtension(name).Equals(stem, StringComparison.OrdinalIgnoreCase) && MediaFormats.Of(name)?.Kind == MediaKind.Photo);
    }

    private static long Milliseconds(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    /// <summary>Moves a photo with its sidecar (and Adobe's sidecar of a RAW).</summary>
    private static void MoveWithSidecars(string source, string target, bool isRaw)
    {
        File.Move(source, target);
        if (File.Exists(LibraryLayout.SidecarOf(source)))
        {
            File.Move(LibraryLayout.SidecarOf(source), LibraryLayout.SidecarOf(target), overwrite: true);
        }

        if (isRaw && File.Exists(LibraryLayout.AdobeSidecarOf(source)) && !File.Exists(LibraryLayout.AdobeSidecarOf(target)))
        {
            File.Move(LibraryLayout.AdobeSidecarOf(source), LibraryLayout.AdobeSidecarOf(target));
        }
    }

    /// <summary>A free name in the folder: <c>IMG_0001.JPG</c>, else <c>IMG_0001 (2).JPG</c> …</summary>
    internal static string UniquePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return path;
        }

        var folder = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var number = 2; ; number++)
        {
            var candidate = Path.Combine(folder, $"{name} ({number}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>The trash folder of what went into the trash in one second (a second batch of that second has " (2)" after it).</summary>
    private static string NewTrashFolder(string root)
    {
        var folder = Path.Combine(LibraryLayout.TrashDirectory(root), AppClock.Now.ToString(TrashStampFormat, CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static void RemoveEmptyFolders(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (var child in Directory.EnumerateDirectories(directory))
        {
            RemoveEmptyFolders(child);
            if (!Directory.EnumerateFileSystemEntries(child).Any())
            {
                Directory.Delete(child);
            }
        }
    }

    /// <summary>
    /// "Not there" counts only while the library itself can be seen (its journals, just read): a share away for a moment answers "not there" for every folder,
    /// which must not take photos out of the index. The poll stops before it changed the index, without keeping how far it read, and reads the same lines again
    /// next time.
    /// </summary>
    private static void EnsureLibraryVisible(string root)
    {
        if (!Directory.Exists(LibraryLayout.JournalDirectory(root)))
        {
            throw new IOException($"The library at {root} cannot be seen now; its changes are read again later");
        }
    }

    /// <summary>Paths in a folder that moved (<c>from/…</c>) are now in its new place (<c>to/…</c>).</summary>
    private static void FollowFolder(List<string> paths, string from, string to)
    {
        for (var index = 0; index < paths.Count; index++)
        {
            if (LibraryLayout.IsSameOrInside(paths[index], from))
            {
                paths[index] = to + paths[index][from.Length..];
            }
        }
    }

    private static Dictionary<string, long> DeserializeOffsets(string? json)
    {
        try
        {
            return json is null ? [] : JsonSerializer.Deserialize<Dictionary<string, long>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

using System.Globalization;
using System.Text.Json;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Imaging;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Platform;

namespace ThixPhoto.Core.Sources;

/// <summary>
/// A library in a folder: of this computer, a drive, or a NAS share (connected with its own sign-in, or mounted already). The photos are files in album
/// folders, their marks and development XMP sidecars beside them, collections, journals, shared thumbnails and the trash in <c>.thixphoto/</c> (docs/FORMAT.md).
/// Several computers open the same folder: each writes only its own journal and the sidecars of what it changed.
/// </summary>
internal sealed class FolderSource(Library library, Guid deviceId, string deviceName, bool shareThumbnails, string? password) : IPhotoSource
{
    private const string JournalOffsetsKey = "journal-offsets";
    private const int BatchSize = 100;

    private string? _root;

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
                ?? throw new StorageException(StorageErrorKind.Unreachable, $"„{Library.ShareAddress}“ ist keine Adresse einer Freigabe.");
            _root = await NetworkShares.ConnectAsync(address, Library.UserName, password, Library.Id, cancellationToken);
        }
        else
        {
            _root = Library.FolderPath;
        }

        if (!Directory.Exists(_root))
        {
            throw new StorageException(StorageErrorKind.Unreachable, $"Der Ordner „{_root}“ ist nicht erreichbar.");
        }

        // a library of a newer ThixPhoto (a newer format) is only read: this one does not know what the newer one writes
        if (LibraryFiles.ReadManifest(_root) is { FormatVersion: > LibraryLayout.FormatVersion } newer)
        {
            CanWrite = false;
            Log.Warning($"Library {Library.Id}: format {newer.FormatVersion} of a newer ThixPhoto, read only");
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
                    if (MediaFormats.IsScanned(folder.Name) && !folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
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
                if (!known.TryGetValue(libraryPath, out var state) || state.Size != file.Length || state.Modified != Milliseconds(file.LastWriteTimeUtc))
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

        // while the index holds what an older ThixPhoto read: a known photo this scan cannot read keeps that reading, so it waits as unread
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
        foreach (var item in sidecarOnly)
        {
            if (ReadMarksOf(root, item.Id, item.Path, item.Listed, out var unreadable) is { } read)
            {
                (item.Unread ? readAtLast : sidecarsRead).Add(read);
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

        // the sidecars an older ThixPhoto read: only a development that reads differently now changes, without counting as a change of the photo; a sidecar that
        // cannot be read now keeps the index as it is and is read again by itself at the next scans (a broken one: that ThixPhoto saw the same file)
        var readDifferently = 0;
        done = 0;
        foreach (var batch in readAgain.Chunk(BatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var changed = new List<(long Id, PhotoMarks Marks, DevelopSettings Develop, long SidecarModified)>();
            var unread = new List<long>();
            foreach (var item in batch)
            {
                if (ReadMarksOf(root, item.Id, item.Path, listed: true, out var unreadable) is { } read)
                {
                    if (read.Develop != store.DevelopOf(item.Id))
                    {
                        changed.Add(read);
                    }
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
        // ThixPhoto's reading without saying so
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
            var taken = metadata.TakenDate
                ?? MetadataReader.DateFromName(file.Name)
                ?? AlbumNames.Parse(LibraryLayout.NameOf(album)).Date?.ToDateTime(TimeOnly.MinValue)
                ?? DateTime.SpecifyKind(file.LastWriteTime, DateTimeKind.Unspecified);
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
                Marks = sidecar?.Marks ?? metadata.EmbeddedMarks ?? PhotoMarks.Empty,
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
        out bool unreadable)
    {
        var local = LibraryLayout.ToLocal(root, libraryPath);
        var sidecar = XmpSidecar.Read(local, out var status);
        unreadable = status == SidecarStatus.Unreadable || (status == SidecarStatus.None && listed);
        if (unreadable || status == SidecarStatus.Broken)
        {
            Log.Warning($"Scan: the sidecar of {libraryPath} could not be read ({status})");
            return null;
        }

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
        foreach (var path in libraryPaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (ReadPhoto(root, path) is { } record)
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
        store.Delete(gone);
    }

    // ---- Other computers -------------------------------------------------------------------------------------------

    public Task<bool> PollChangesAsync(CatalogStore store, CancellationToken cancellationToken) => Task.Run(() =>
    {
        var root = RootOrThrow;
        var offsets = DeserializeOffsets(store.GetState(JournalOffsetsKey));
        var (entries, newOffsets) = LibraryJournal.ReadNew(root, deviceId, offsets);
        if (entries.Count == 0)
        {
            if (newOffsets.Count != offsets.Count)
            {
                store.SetState(JournalOffsetsKey, JsonSerializer.Serialize(newOffsets));
            }

            return false;
        }

        var reindex = new List<string>();
        foreach (var entry in entries)
        {
            switch (entry.Change)
            {
                case JournalChange.Moved when entry.From is not null:
                    store.Move(entry.From, entry.Path, LibraryLayout.ParentOf(entry.Path), LibraryLayout.NameOf(entry.Path));
                    reindex.Add(entry.Path);
                    break;
                case JournalChange.Trashed:
                    store.Delete([entry.Path]);
                    break;
                case JournalChange.Album when entry.From is not null:
                    store.MoveFolder(entry.From, entry.Path);
                    break;
                case JournalChange.Album:
                    if (Directory.Exists(LibraryLayout.ToLocal(root, entry.Path)))
                    {
                        store.AddFolder(entry.Path);
                    }
                    else
                    {
                        store.RemoveFolder(entry.Path);
                    }

                    break;
                case JournalChange.Collection:
                    break;
                default:
                    reindex.Add(entry.Path);
                    break;
            }
        }

        Reindex(store, reindex);
        store.SetState(JournalOffsetsKey, JsonSerializer.Serialize(newOffsets));
        return true;
    }, cancellationToken);

    // ---- Photos ----------------------------------------------------------------------------------------------------

    public Task<string> GetOriginalAsync(PhotoRecord photo, CancellationToken cancellationToken) =>
        Task.FromResult(LibraryLayout.ToLocal(RootOrThrow, photo.Path));

    public Task<ServerPicture?> GetServerPreviewAsync(PhotoRecord photo, bool thumbnail, CancellationToken cancellationToken) => Task.FromResult<ServerPicture?>(null);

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
            XmpSidecar.Write(local, marks, develop);
            written.Add((photo.Id, marks, develop, SidecarStamp(local)));
        }

        Journal(changes.Select(change => Entry(JournalChange.Photo, change.Photo.Path)));
        return (IReadOnlyList<(long, PhotoMarks, DevelopSettings, long)>)written;
    }, cancellationToken);

    // ---- Albums ----------------------------------------------------------------------------------------------------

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
        var target = LibraryLayout.ToLocal(root, newAlbumPath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Directory.Move(LibraryLayout.ToLocal(root, albumPath), target);
        store.MoveFolder(albumPath, newAlbumPath);
        Journal([Entry(JournalChange.Album, newAlbumPath, albumPath)]);
    }, cancellationToken);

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

    public Task TrashAlbumAsync(CatalogStore store, string albumPath, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        var target = Path.Combine(NewTrashFolder(root), albumPath.Replace('/', Path.DirectorySeparatorChar));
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
            var deleted = DateTimeOffset.TryParseExact(stamp, "yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var when)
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

    public Task<string> ImportFileAsync(CatalogStore store, string sourcePath, string albumPath, bool move, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        var folder = LibraryLayout.ToLocal(root, albumPath);
        Directory.CreateDirectory(folder);
        var target = UniquePath(Path.Combine(folder, Path.GetFileName(sourcePath)));
        var temporary = target + ".importing";
        File.Copy(sourcePath, temporary, overwrite: true);
        File.SetLastWriteTimeUtc(temporary, File.GetLastWriteTimeUtc(sourcePath));
        File.Move(temporary, target);
        foreach (var sidecar in new[] { LibraryLayout.SidecarOf(sourcePath), LibraryLayout.AdobeSidecarOf(sourcePath) })
        {
            if (File.Exists(sidecar) && !File.Exists(LibraryLayout.SidecarOf(target)))
            {
                File.Copy(sidecar, LibraryLayout.SidecarOf(target));
            }
        }

        if (move)
        {
            File.Delete(sourcePath);
        }

        var path = LibraryLayout.ToLibrary(root, target);
        Reindex(store, [path]);
        store.AddFolder(albumPath);
        Journal([Entry(JournalChange.Added, path)]);
        return path;
    }, cancellationToken);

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
            throw new BusinessException($"Die Bibliothek „{Library.Name}“ kann nur gelesen werden.");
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
            ? throw new IOException($"Die XMP-Datei von „{fileName}“ kann gerade nicht gelesen werden – ein anderes Programm hat sie geöffnet, der Zugriff fehlt "
                + "oder die Freigabe ist nicht erreichbar. Bitte später noch einmal versuchen.")
            : content;
    }

    /// <summary>The time of a photo's sidecar (its own or Adobe's, the later one; 0 without one).</summary>
    private static long SidecarStamp(string localPhotoPath)
    {
        long stamp = 0;
        foreach (var path in new[] { LibraryLayout.SidecarOf(localPhotoPath), LibraryLayout.AdobeSidecarOf(localPhotoPath) })
        {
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

        if (files.TryGetValue(Path.ChangeExtension(fileName, ".xmp"), out var adobe))
        {
            stamp = Math.Max(stamp, Milliseconds(adobe.LastWriteTimeUtc));
        }

        return stamp;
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

    private static string NewTrashFolder(string root)
    {
        var folder = Path.Combine(LibraryLayout.TrashDirectory(root), AppClock.Now.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture));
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

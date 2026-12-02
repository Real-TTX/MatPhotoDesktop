using ThixPhoto.Core.Files;
using ThixPhoto.Core.Imaging;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Business;

/// <summary>
/// The import from a memory card, a phone or a folder, like MatPhoto's smart import: every file is read, photos the library has already are marked, and
/// albums are suggested – a folder a person named is ONE album (<c>2010 Urlaub Berlin/20100127</c> → <c>2010 Urlaub Berlin</c>); the rest goes by the day it
/// was taken. The person checks names and choice; then the files are copied (or moved) into the album folders.
/// </summary>
public static class ImportService
{
    public static async Task<ImportPlan> AnalyzeAsync(string sourceFolder, IProgress<WorkProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        if (!Directory.Exists(sourceFolder))
        {
            throw new BusinessException("Diesen Ordner gibt es nicht (ist die Karte noch eingesteckt?).", "Folder");
        }

        if (session.Source.Root is { } root && Path.GetFullPath(sourceFolder).StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException("Der Ordner liegt schon in der Bibliothek.", "Folder");
        }

        var skipDuplicates = SettingsService.Get().ImportSkipsDuplicates;
        return await Task.Run(() =>
        {
            var files = Enumerate(sourceFolder).ToList();
            var items = new List<ImportItem>();
            for (var index = 0; index < files.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var file = files[index];
                progress?.Report(new WorkProgress(index, files.Count, file.Name));
                var format = MediaFormats.Of(file.Name)!;
                DateTime? taken = null;
                try
                {
                    using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024);
                    taken = MetadataReader.Read(stream, format).TakenDate;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // the time of the file then
                }

                var takenDate = taken ?? MetadataReader.DateFromName(file.Name) ?? DateTime.SpecifyKind(file.LastWriteTime, DateTimeKind.Unspecified);
                var duplicate = session.Store.Contains(file.Name, file.Length, takenDate);
                items.Add(new ImportItem
                {
                    SourcePath = file.FullName,
                    SourceFolder = Path.GetRelativePath(sourceFolder, file.DirectoryName!).Replace('\\', '/') is var folder && folder == "." ? "" : folder,
                    FileName = file.Name,
                    Size = file.Length,
                    TakenDate = takenDate,
                    Kind = format.Kind,
                    IsRaw = format.IsRaw,
                    IsDuplicate = duplicate,
                    IsSelected = !(duplicate && skipDuplicates),
                });
            }

            progress?.Report(new WorkProgress(files.Count, files.Count, ""));
            return new ImportPlan { SourceFolder = sourceFolder, Groups = Suggest(items, AlbumService.List()) };
        }, cancellationToken);
    }

    /// <summary>The albums for the files: a folder a person named is one album, everything else one album per day.</summary>
    public static IReadOnlyList<ImportGroup> Suggest(IReadOnlyList<ImportItem> items, IReadOnlyList<AlbumRecord> albums)
    {
        var groups = new List<ImportGroup>();
        foreach (var named in items.GroupBy(item => AlbumNames.AlbumFolderOf(item.SourceFolder) ?? "", StringComparer.OrdinalIgnoreCase))
        {
            if (named.Key.Length > 0)
            {
                var folderName = LibraryLayout.NameOf(named.Key);
                var (date, title) = AlbumNames.Parse(folderName);
                if (date is null)
                {
                    var (year, rest) = AlbumNames.ParseYear(folderName);
                    date = year is { } y ? new DateOnly(y, 1, 1) : DateOnly.FromDateTime(named.Min(item => item.TakenDate));
                    title = year is null ? folderName : rest;
                }

                groups.Add(WithExisting(new ImportGroup { Key = "folder:" + named.Key, Date = date, Title = title, Items = [.. named.OrderBy(item => item.TakenDate)] }, albums));
                continue;
            }

            foreach (var day in named.GroupBy(item => DateOnly.FromDateTime(item.TakenDate)).OrderBy(day => day.Key))
            {
                groups.Add(WithExisting(new ImportGroup { Key = "day:" + day.Key.ToString("yyyy-MM-dd"), Date = day.Key, Title = "", Items = [.. day.OrderBy(item => item.TakenDate)] }, albums));
            }
        }

        return [.. groups.OrderBy(group => group.Date ?? DateOnly.MaxValue)];
    }

    /// <summary>Copies (or moves) the chosen files into their albums; albums that do not exist yet are made.</summary>
    public static async Task<ImportResult> RunAsync(ImportPlan plan, bool move, IProgress<WorkProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var chosen = plan.Groups.Where(group => group.SelectedCount > 0).ToList();
        if (chosen.Count == 0)
        {
            throw new BusinessException("Es ist nichts zum Importieren ausgewählt.");
        }

        foreach (var group in chosen.Where(group => group.ExistingAlbumPath.Length == 0))
        {
            if (AlbumNames.Compose(group.Date, group.Title, session.Library.AlbumDateFormat).Length == 0)
            {
                throw new BusinessException("Jedes Album braucht einen Namen oder ein Datum.", "Title");
            }
        }

        var total = chosen.Sum(group => group.SelectedCount);
        var done = 0;
        var imported = 0;
        var failed = 0;
        var errors = new List<string>();
        var albums = new List<string>();
        var photoIds = new List<long>();
        foreach (var group in chosen)
        {
            var albumPath = group.ExistingAlbumPath.Length > 0 ? group.ExistingAlbumPath : AlbumService.PathFor(group.Date, group.Title);
            if (AlbumService.Find(albumPath) is null)
            {
                await session.Source.CreateAlbumAsync(session.Store, albumPath, cancellationToken);
            }

            albums.Add(albumPath);
            foreach (var item in group.Items.Where(item => item.IsSelected))
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new WorkProgress(done, total, item.FileName));
                try
                {
                    var path = await session.Source.ImportFileAsync(session.Store, item.SourcePath, albumPath, move, cancellationToken);
                    imported++;
                    if (session.Store.FindByPath(path) is { Kind: MediaKind.Photo } photo)
                    {
                        photoIds.Add(photo.Id);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Platform.StorageException)
                {
                    failed++;
                    errors.Add($"{item.FileName}: {ex.Message}");
                }

                done++;
            }

            LibraryService.RaiseChanged();
        }

        progress?.Report(new WorkProgress(total, total, ""));

        // the AI describes the new photos after the import (Einstellungen › KI), in the background: the import does not wait for it
        var describedLater = AiService.DescribesImports ? photoIds.Count : 0;
        if (describedLater > 0)
        {
            AiService.DescribeInBackground(photoIds);
        }

        return new ImportResult(imported, plan.FileCount - total, failed, albums, errors, describedLater);
    }

    /// <summary>
    /// The album the library has already for a group: the same day and title; for a day without a title the one album of that day (the photos of the phone join the
    /// album that the photos of the camera of that day are in).
    /// </summary>
    private static ImportGroup WithExisting(ImportGroup group, IReadOnlyList<AlbumRecord> albums)
    {
        var sameDay = albums.Where(album => group.Date is not null && album.Date == group.Date).ToList();
        var existing = group.Title.Length == 0
            ? sameDay.Count == 1 ? sameDay[0] : sameDay.FirstOrDefault(album => album.Title.Length == 0)
            : sameDay.FirstOrDefault(album => album.Title.Equals(group.Title, StringComparison.CurrentCultureIgnoreCase));
        return existing is null ? group : group with { ExistingAlbumPath = existing.Path, Title = existing.Title };
    }

    private static IEnumerable<FileInfo> Enumerate(string folder)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(folder));
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            FileSystemInfo[] entries;
            try
            {
                entries = directory.GetFileSystemInfos();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo child && MediaFormats.IsScanned(child.Name))
                {
                    pending.Push(child);
                }
                else if (entry is FileInfo file && MediaFormats.IsMedia(file.Name))
                {
                    yield return file;
                }
            }
        }
    }
}

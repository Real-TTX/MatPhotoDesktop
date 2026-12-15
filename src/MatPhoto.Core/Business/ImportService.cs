using System.Collections.Concurrent;
using MatPhoto.Core.Files;
using MatPhoto.Core.Imaging;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Business;

/// <summary>
/// The import from a memory card, a phone or a folder, like MatPhoto's smart import. Every file is read: when and where it was taken (the town nearest to its GPS
/// position, offline: <see cref="GeoPlaces"/>), whether it is a screenshot, and its content hash (<see cref="ContentHash"/>, MatPhoto's rule). The library's photos
/// of the same size are hashed too – lazily, only those, once: the hash stays in the index until a scan finds the file changed (a MatPhoto library answers it
/// with every photo) –, so a file the library has already is found under any name, and one that came twice comes in once. The rest is suggested as albums
/// (<see cref="Suggest"/>, MatPhoto's thresholds): a folder a person named is ONE album; the other photos make a new album where more than
/// <see cref="GapHours"/> hours on another day or more than <see cref="DistanceKm"/> km lie between two of them, named after the date and the town most were
/// taken in; screenshots are an album per month, files without a date one of their own. The person checks the names, switches albums off, puts one into an
/// album the library has, chooses where the new albums go (<see cref="ImportPlan.Into"/>: also inside an album); then the files are copied (or moved, which
/// empties the card) with their sidecars and file times. Each import is kept in this computer's history (<see cref="History"/>).
/// </summary>
public static class ImportService
{
    /// <summary>More than this many hours between two photos on different days start a new album (MatPhoto's <c>ImportGapHours</c>).</summary>
    public const int GapHours = 8;

    /// <summary>Two photos in a row taken further apart than this (and more than <see cref="DistanceGapHours"/> later) start a new album (MatPhoto's <c>ImportDistanceKm</c>).</summary>
    public const int DistanceKm = 50;

    /// <summary>A distance counts only with this much time between the photos: a drive with the camera in the hand is one album.</summary>
    public const int DistanceGapHours = 1;

    /// <summary>The title of the album of the screenshots of a month.</summary>
    public const string ScreenshotsTitle = "Bildschirmfotos";

    /// <summary>The title of the album of the files without a date of their own.</summary>
    public const string UndatedTitle = "Ohne Datum";

    /// <summary>The long edge of a thumbnail of the review.</summary>
    public const int ThumbnailEdge = 240;

    /// <summary>How many imports the history keeps per library.</summary>
    private const int HistoryKept = 50;

    private const int MaxThumbnails = 3000;

    private static readonly ConcurrentDictionary<string, byte[]> Thumbnails = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim ThumbnailGate = new(Math.Clamp(Environment.ProcessorCount / 2, 1, 3));

    public static async Task<ImportPlan> AnalyzeAsync(string sourceFolder, IProgress<WorkProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        LibraryService.BindTo(session);
        if (!Directory.Exists(sourceFolder))
        {
            throw new BusinessException(T("Diesen Ordner gibt es nicht (ist die Karte noch eingesteckt?).", "This folder doesn’t exist (is the card still inserted?)."), "Folder");
        }

        if (session.Source.Root is { } root && Path.GetFullPath(sourceFolder).StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException(T("Der Ordner liegt schon in der Bibliothek.", "The folder is already in the library."), "Folder");
        }

        var skipDuplicates = SettingsService.Get().ImportSkipsDuplicates;
        Thumbnails.Clear();
        var rules = (await RulesOfAsync(session, cancellationToken)).Rules;
        return await Task.Run(async () =>
        {
            var files = Enumerate(sourceFolder).OrderBy(file => file.FullName, StringComparer.OrdinalIgnoreCase).ToList();
            var items = new List<ImportItem>();
            for (var index = 0; index < files.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new WorkProgress(index, files.Count, files[index].Name));
                items.Add(Read(files[index], sourceFolder));
            }

            progress?.Report(new WorkProgress(files.Count, files.Count, ""));
            items = await FindDuplicatesAsync(session, items, progress, cancellationToken);

            var unreadable = items.Where(item => item.Error.Length > 0).ToList();
            var readable = items.Except(unreadable).ToList();

            // twice on the card comes in once, always; what the library has stays out unless the settings say to import it again
            var leftOut = readable.Where(item => item.TwinOf.Length > 0 || (skipDuplicates && item.IsDuplicate)).Select(item => item with { IsSelected = false }).ToList();
            var grouped = readable.Where(item => !(item.TwinOf.Length > 0 || (skipDuplicates && item.IsDuplicate))).ToList();
            // step 4: the image model looks at the photos of the import when a rule asks for it (and it works on this computer)
            InboxContext? context = null;
            if (rules.Any(rule => rule.Enabled && rule.NeedsImageModel) && ImageModelService.IsEnabled && ImageModelService.ModelsThere)
            {
                context = ImageModelService.ContextFor(session);
                for (var index = 0; index < grouped.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (grouped[index].Kind == MediaKind.Photo)
                    {
                        progress?.Report(new WorkProgress(index, grouped.Count, F("Bildmodell: {0}", "Image model: {0}", grouped[index].FileName)));
                        grouped[index] = grouped[index] with { Embedding = ImageModelService.EmbedFile(grouped[index].SourcePath) };
                    }
                }
            }

            return new ImportPlan
            {
                SourceFolder = sourceFolder,
                Groups = ApplyRules(Suggest(grouped, AlbumService.List()), rules, context),
                Duplicates = leftOut,
                Unreadable = unreadable,
                Rules = rules,
            };
        }, cancellationToken);
    }

    /// <summary>
    /// The rules of the inbox of the open library (<c>IPhotoSource.ReadInboxRulesAsync</c>); a library that cannot tell them now (a share away, MatPhoto
    /// offline) has the default for this import.
    /// </summary>
    public static async Task<InboxRuleSet> RulesAsync(CancellationToken cancellationToken = default) => await RulesOfAsync(LibraryService.RequireSession(), cancellationToken);

    private static async Task<InboxRuleSet> RulesOfAsync(LibrarySession session, CancellationToken cancellationToken)
    {
        try
        {
            return await session.Source.ReadInboxRulesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Platform.StorageException or HttpRequestException)
        {
            return InboxRuleSet.Default(false);
        }
    }

    /// <summary>Saves the rules of the inbox of the open library (null: back to the default) – only where the library may be changed and tells its rules.</summary>
    public static async Task SaveRulesAsync(IReadOnlyList<InboxRule>? rules, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        if (!(await session.Source.ReadInboxRulesAsync(cancellationToken)).CanChange)
        {
            throw new BusinessException(T("Die Regeln dieser Bibliothek kannst du hier nicht ändern (in MatPhoto: nur wer die Bibliothek bearbeiten darf, und ab der MatPhoto-Version mit den Regeln).",
                "You can’t change the rules of this library here (in MatPhoto: only someone who may edit the library, and from the MatPhoto version with the rules on)."));
        }

        if (rules is not null)
        {
            foreach (var (rule, index) in rules.Select((rule, index) => (rule, index)))
            {
                if (!rule.HasCondition)
                {
                    throw new BusinessException(F("Regel {0} braucht mindestens eine Bedingung.", "Rule {0} needs at least one condition.", index + 1), "Rules");
                }

                if (rule.From is { } from && rule.To is { } to && from > to)
                {
                    throw new BusinessException(F("Regel {0}: Der letzte Tag liegt vor dem ersten.", "Rule {0}: the last day is before the first.", index + 1), "Rules");
                }
            }
        }

        await session.Source.WriteInboxRulesAsync(rules, cancellationToken);
    }

    /// <summary>
    /// The rules of the inbox on the files of the suggestion: the first enabled rule that fits a file names it (<see cref="ImportItem.RuleIndex"/>, the file is in
    /// "Aufräumen?") and a rule that rejects or discards gives it that fate. As MatPhoto's <c>ImportService.ApplyRules</c>.
    /// </summary>
    public static IReadOnlyList<ImportGroup> ApplyRules(IReadOnlyList<ImportGroup> groups, IReadOnlyList<InboxRule> rules, InboxContext? context = null) =>
        [.. groups.Select(group => group with
        {
            Items = [.. group.Items.Select(item => InboxRules.Match(rules, item, context) is { } match
                ? item with
                {
                    RuleIndex = match.Index,
                    RuleReason = InboxRules.Reason(match.Rule),
                    RuleAction = match.Rule.Then,
                    RuleDismissed = false,
                    Fate = match.Rule.Then switch { InboxRuleAction.Reject => ImportFate.Reject, InboxRuleAction.Discard => ImportFate.Discard, _ => item.Fate },
                }
                : item)],
        })];

    /// <summary>
    /// The albums for the files (MatPhoto's suggestion). A folder a person made and named is one album, whatever the dates of its photos say (cameras with a
    /// clock that was never set): <c>2010 Urlaub Berlin</c> with its day folders <c>20100127</c> … is one album. The other files (no folder, the folders of a phone
    /// or a camera), ordered by their time, become albums: a new one starts when more than <see cref="GapHours"/> hours lie between two photos on different
    /// days, or when two photos in a row were taken more than <see cref="DistanceKm"/> km and <see cref="DistanceGapHours"/> hour apart; each is named after the
    /// date of its first photo and the town most of them were taken in. Of those, screenshots become an album per month, files without a date of their own one
    /// album (named after today). An album the library has for a suggestion is found (<see cref="WithExisting"/>).
    /// </summary>
    public static IReadOnlyList<ImportGroup> Suggest(IReadOnlyList<ImportItem> items, IReadOnlyList<AlbumRecord> albums)
    {
        var groups = new List<ImportGroup>();
        var foldered = items.Select(item => (Item: item, Folder: AlbumNames.AlbumFolderOf(item.SourceFolder))).Where(pair => pair.Folder is not null).ToList();
        foreach (var folder in foldered.GroupBy(pair => pair.Folder!, StringComparer.OrdinalIgnoreCase))
        {
            var list = folder.Select(pair => pair.Item).OrderBy(item => item.TakenDate).ThenBy(item => item.FileName, StringComparer.OrdinalIgnoreCase).ToList();
            groups.Add(DescribeFolder(list, folder.Key));
        }

        var rest = items.Except(foldered.Select(pair => pair.Item)).ToList();
        var screenshots = rest.Where(item => item.IsScreenshot && item.DateSource != ImportDateSource.FileTime).ToList();
        var undated = rest.Where(item => item.DateSource == ImportDateSource.FileTime).Except(screenshots).ToList();
        var dated = rest.Except(screenshots).Except(undated).OrderBy(item => item.TakenDate).ThenBy(item => item.FileName, StringComparer.OrdinalIgnoreCase).ToList();

        var current = new List<ImportItem>();
        void Close()
        {
            if (current.Count > 0)
            {
                groups.Add(Describe(current, ImportReason.Time, "time:" + current[0].TakenDate.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)));
                current = [];
            }
        }

        foreach (var item in dated)
        {
            if (current.Count > 0)
            {
                var last = current[^1];
                var gap = item.TakenDate - last.TakenDate;
                var otherDay = item.TakenDate.Date != last.TakenDate.Date;
                var far = item.Latitude is { } latitude && item.Longitude is { } longitude && LastPosition(current) is { } position
                    && GeoPlaces.DistanceKm(position.Latitude, position.Longitude, latitude, longitude) > DistanceKm && gap > TimeSpan.FromHours(DistanceGapHours);
                if ((gap > TimeSpan.FromHours(GapHours) && otherDay) || far)
                {
                    Close();
                }
            }

            current.Add(item);
        }

        Close();

        // the folders and the times side by side, by their first photo (a folder without any date at the end); then the screenshots, then what has no date
        groups = [.. groups.OrderBy(group => group.Date is null ? DateTime.MaxValue : group.Items.Min(item => item.TakenDate)).ThenBy(group => group.Title, StringComparer.CurrentCultureIgnoreCase)];
        foreach (var month in screenshots.GroupBy(item => (item.TakenDate.Year, item.TakenDate.Month)).OrderBy(month => month.Key))
        {
            var list = month.OrderBy(item => item.TakenDate).ToList();
            groups.Add(new ImportGroup
            {
                Key = $"screenshots:{month.Key.Year:D4}-{month.Key.Month:D2}",
                Reason = ImportReason.Screenshots,
                Date = new DateOnly(month.Key.Year, month.Key.Month, 1),
                Title = ScreenshotsTitle,
                Place = Describe(list, ImportReason.Screenshots, "").Place,
                Items = list,
            });
        }

        if (undated.Count > 0)
        {
            groups.Add(new ImportGroup
            {
                Key = "nodate",
                Reason = ImportReason.NoDate,
                Date = DateOnly.FromDateTime(AppClock.Today),
                Title = UndatedTitle,
                Items = [.. undated.OrderBy(item => item.TakenDate)],
            });
        }

        return [.. groups.Select(group => WithExisting(group, albums))];
    }

    /// <summary>
    /// The albums a group can go into, the ones whose date is nearest to <paramref name="near"/> first (albums without a date at the end); never a year
    /// folder.
    /// </summary>
    public static IReadOnlyList<AlbumRecord> AlbumChoices(DateOnly? near) =>
        [.. AlbumService.List()
            .Where(album => !LibraryLayout.IsYearFolder(album.Path))
            .OrderBy(album => album.Date is { } date && near is { } day ? Math.Abs(date.DayNumber - day.DayNumber) : int.MaxValue)
            .ThenByDescending(album => album.Date ?? DateOnly.MinValue)
            .ThenBy(album => album.Path, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>
    /// Copies (or moves) the chosen files into their albums: an album of the library a group was put into, else a new album at <see cref="ImportPlan.Into"/>
    /// (one of that name there already takes them). Moving empties the card: the files and their sidecars go, and the folders they left with nothing else in
    /// them. Every import goes into this computer's history, also one stopped halfway.
    /// </summary>
    public static async Task<ImportResult> RunAsync(ImportPlan plan, bool move, IProgress<WorkProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        LibraryService.BindTo(session);
        session.EnsureWritable();
        var chosen = plan.Groups.Where(group => group.Items.Any(group.Imports)).ToList();
        var discarding = plan.Groups.SelectMany(group => group.Items.Where(group.Discards)).ToList();
        if (chosen.Count == 0 && discarding.Count == 0)
        {
            throw new BusinessException(T("Es ist nichts zum Importieren ausgewählt.", "Nothing is selected to import."));
        }

        foreach (var group in chosen.Where(group => group.ExistingAlbumPath.Length == 0))
        {
            if (AlbumNames.Compose(group.Date, group.Title, session.Library.AlbumDateFormat).Length == 0)
            {
                throw new BusinessException(T("Jedes Album braucht einen Namen oder ein Datum.", "Every album needs a name or a date."), "Title");
            }
        }

        if (chosen.Any(group => group.ExistingAlbumPath.Length == 0))
        {
            await AlbumService.EnsureImportPlaceAsync(plan.Into, cancellationToken);
        }

        var total = chosen.Sum(group => group.Items.Count(group.Imports)) + discarding.Count;
        var done = 0;
        var imported = 0;
        var rejected = 0;
        var discarded = 0;
        var alreadyThere = 0;
        var failed = 0;
        var errors = new List<string>();
        var albums = new List<string>();
        var photoIds = new List<long>();
        var left = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cancelled = true;
        try
        {
            // discarded: not imported; moving, the file and its sidecars go into the trash of the system (the card is emptied as with an import)
            foreach (var item in discarding)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new WorkProgress(done, total, item.FileName));
                try
                {
                    if (move)
                    {
                        DiscardFile(item.SourcePath);
                        left.Add(Path.GetDirectoryName(item.SourcePath)!);
                    }

                    discarded++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++;
                    errors.Add($"{item.FileName}: {ex.Message}");
                }

                done++;
            }

            foreach (var group in chosen)
            {
                string albumPath;
                if (group.ExistingAlbumPath.Length > 0)
                {
                    albumPath = group.ExistingAlbumPath;
                    if (AlbumService.Find(albumPath) is null && !await session.Source.HasFolderAsync(session.Store, albumPath, cancellationToken))
                    {
                        throw new BusinessException(F("Das Album „{0}“ gibt es nicht mehr – wähle ein anderes.", "The album “{0}” no longer exists – choose another one.", LibraryLayout.NameOf(albumPath)), "Album");
                    }
                }
                else
                {
                    albumPath = await AlbumService.OpenOrCreateForImportAsync(group.Date, group.Title, plan.Into, cancellationToken);
                }

                var importedHere = 0;
                var rejectHere = new List<long>();
                foreach (var item in group.Items.Where(group.Imports))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report(new WorkProgress(done, total, item.FileName));
                    try
                    {
                        var file = await session.Source.ImportFileAsync(session.Store, item.SourcePath, albumPath, move, item.IsDuplicate || item.TwinOf.Length > 0, cancellationToken);
                        if (file.AlreadyThere)
                        {
                            alreadyThere++;
                        }
                        else
                        {
                            imported++;
                            importedHere++;
                            if (move)
                            {
                                left.Add(Path.GetDirectoryName(item.SourcePath)!);
                            }
                        }

                        if (session.Store.FindByPath(file.Path) is { } photo)
                        {
                            // the hash is known: the next import finds this file without reading it again
                            if (photo.ContentHash is null && item.ContentHash.Length > 0 && photo.Size == item.Size)
                            {
                                session.Store.SetContentHash(photo.Id, item.ContentHash, photo.Size, photo.Modified);
                            }

                            if (!file.AlreadyThere && photo.Kind == MediaKind.Photo)
                            {
                                photoIds.Add(photo.Id);
                            }

                            if (!file.AlreadyThere && group.FateOf(item) == ImportFate.Reject)
                            {
                                rejectHere.Add(photo.Id);
                            }
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Platform.StorageException or HttpRequestException)
                    {
                        failed++;
                        errors.Add($"{item.FileName}: {ex.Message}");
                    }

                    done++;
                }

                // the fate Ablehnen: in the album with the flag "Abgelehnt" and its moment (sidecar, journal, index – MatPhoto: its marks)
                if (rejectHere.Count > 0)
                {
                    try
                    {
                        await CatalogService.SetFlagAsync(rejectHere, PhotoFlag.Reject, cancellationToken);
                        rejected += rejectHere.Count;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Platform.StorageException or HttpRequestException or BusinessException)
                    {
                        errors.Add(F("Abgelehnt werden konnten {0} Dateien nicht: {1}", "{0} files could not be rejected: {1}", rejectHere.Count, ex.Message));
                    }
                }

                if (importedHere > 0 || group.ExistingAlbumPath.Length == 0)
                {
                    albums.Add(albumPath);
                }

                LibraryService.RaiseChanged();
            }

            cancelled = false;
        }
        finally
        {
            if (left.Count > 0)
            {
                RemoveEmptyFolders(plan.SourceFolder, left);
            }

            if (imported + failed + alreadyThere > 0 || !cancelled)
            {
                AppStore.AddImportRun(new ImportRun
                {
                    LibraryId = session.Library.Id,
                    Date = AppClock.Now.LocalDateTime,
                    Source = plan.SourceFolder,
                    Moved = move,
                    Imported = imported,
                    Skipped = plan.FileCount - plan.Unreadable.Count - imported - failed - discarded,
                    Failed = failed + plan.Unreadable.Count,
                    Albums = [.. albums.Distinct(StringComparer.OrdinalIgnoreCase)],
                    Cancelled = cancelled,
                }, HistoryKept);
            }
        }

        progress?.Report(new WorkProgress(total, total, ""));

        // the AI describes the new photos after the import (Einstellungen › KI), in the background: the import does not wait for it
        var describedLater = AiService.DescribesImports ? photoIds.Count : 0;
        if (describedLater > 0)
        {
            AiService.DescribeInBackground(photoIds);
        }

        errors.AddRange(plan.Unreadable.Select(item => $"{item.FileName}: {item.Error}"));
        return new ImportResult(imported, plan.FileCount - plan.Unreadable.Count - imported - failed - discarded, failed + plan.Unreadable.Count,
            [.. albums.Distinct(StringComparer.OrdinalIgnoreCase)], errors, describedLater, alreadyThere) { Rejected = rejected, Discarded = discarded };
    }

    /// <summary>A file discarded by a moving import: it and its sidecars (ours and Adobe's of its name, when no other file shares it) into the trash of the system.</summary>
    private static void DiscardFile(string path)
    {
        foreach (var file in new[] { path, path + ".xmp", path + ".XMP" }.Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists))
        {
            Platform.FileSystemActions.Delete(file, useTrash: true);
        }
    }

    /// <summary>The imports of this computer into the open library, the newest first.</summary>
    public static IReadOnlyList<ImportRun> History(int limit = 10) =>
        LibraryService.Current is { } library ? AppStore.LoadImportRuns(library.Id, limit) : [];

    /// <summary>
    /// A small picture of a file of the review (JPEG, long edge <see cref="ThumbnailEdge"/>), made from the file on the card and kept in memory while the review
    /// is open; null for a video or a file that cannot be decoded.
    /// </summary>
    public static async Task<byte[]?> ThumbnailAsync(ImportItem item, CancellationToken cancellationToken = default)
    {
        if (item.Kind != MediaKind.Photo)
        {
            return null;
        }

        var key = $"{item.SourcePath}|{item.Size}";
        if (Thumbnails.TryGetValue(key, out var cached))
        {
            return cached;
        }

        // the slot is taken, used and given back on the thread pool, never through the caller's thread (as ThumbnailService: a continuation posted to a UI
        // dispatcher that ended meanwhile never runs its finally, and the slot is gone for good)
        return await Task.Run(() => MakeThumbnailAsync(item, key, cancellationToken), cancellationToken);
    }

    private static async Task<byte[]?> MakeThumbnailAsync(ImportItem item, string key, CancellationToken cancellationToken)
    {
        await ThumbnailGate.WaitAsync(cancellationToken);
        try
        {
            if (Thumbnails.TryGetValue(key, out var cached))
            {
                return cached;
            }

            byte[]? jpeg;
            try
            {
                jpeg = ThumbnailService.Render(item.SourcePath, DevelopSettings.Default, ThumbnailEdge);
            }
            catch (Exception ex) when (ex is ImageDecodeException or IOException or UnauthorizedAccessException)
            {
                jpeg = null;
            }

            if (jpeg is not null)
            {
                if (Thumbnails.Count >= MaxThumbnails)
                {
                    Thumbnails.Clear();
                }

                Thumbnails[key] = jpeg;
            }

            return jpeg;
        }
        finally
        {
            ThumbnailGate.Release();
        }
    }

    /// <summary>Reads one file of the source: its time and where it comes from, its place, whether it is a screenshot, its content hash.</summary>
    private static ImportItem Read(FileInfo file, string sourceFolder)
    {
        var format = MediaFormats.Of(file.Name)!;
        var folder = Path.GetRelativePath(sourceFolder, file.DirectoryName!).Replace('\\', '/') is var relative && relative == "." ? "" : relative;
        var item = new ImportItem
        {
            SourcePath = file.FullName,
            SourceFolder = folder,
            FileName = file.Name,
            Size = file.Length,
            Kind = format.Kind,
            IsRaw = format.IsRaw,
            TakenDate = DateTime.SpecifyKind(file.LastWriteTime, DateTimeKind.Unspecified),
            DateSource = ImportDateSource.FileTime,
        };

        PhotoMetadata metadata;
        string hash;
        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1024 * 1024);
            metadata = MetadataReader.Read(stream, format);
            hash = ContentHash.Of(stream, format.Kind);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return item with { Error = ex.Message, IsSelected = false };
        }

        var folderDate = AlbumNames.Parse(LibraryLayout.NameOf(folder)).Date;
        (item, var dateSource) = metadata.TakenDate is { } taken ? (item with { TakenDate = taken }, ImportDateSource.Metadata)
            : MetadataReader.DateFromName(file.Name) is { } named ? (item with { TakenDate = named }, ImportDateSource.FileName)
            : folderDate is { } day ? (item with { TakenDate = day.ToDateTime(new TimeOnly(12, 0)) }, ImportDateSource.Folder)
            : (item, ImportDateSource.FileTime);
        var place = metadata.Latitude is { } latitude && metadata.Longitude is { } longitude ? GeoPlaces.Nearest(latitude, longitude) : null;
        var (width, height) = metadata.Orientation is >= 5 and <= 8 ? (metadata.Height, metadata.Width) : (metadata.Width, metadata.Height);
        return item with
        {
            Width = width,
            Height = height,
            DateSource = dateSource,
            ContentHash = hash,
            Latitude = metadata.Latitude,
            Longitude = metadata.Longitude,
            Place = place?.City,
            Country = place is null ? null : GeoPlaces.CountryName(place.CountryCode),
            CameraModel = metadata.CameraModel,
            IsScreenshot = MetadataReader.IsScreenshot(format.Kind, metadata, file.Name),
        };
    }

    /// <summary>
    /// Marks what the library has already and what came twice. Only the library's photos of a size a file of the import has can have its content: those without a
    /// hash in the index are hashed now (a MatPhoto library's original is fetched for it) and the index keeps it. A photo that cannot be read now counts as
    /// the same file when its name, size and time taken are (the rule before the hash).
    /// </summary>
    private static async Task<List<ImportItem>> FindDuplicatesAsync(LibrarySession session, List<ImportItem> items, IProgress<WorkProgress>? progress, CancellationToken cancellationToken)
    {
        var readable = items.Where(item => item.Error.Length == 0).ToList();
        var candidates = session.Store.WithSizes([.. readable.Select(item => item.Size).Distinct()]);
        var known = new Dictionary<(string Hash, long Size), string>();
        var unhashed = new List<PhotoRecord>();
        for (var index = 0; index < candidates.Count; index++)
        {
            var photo = candidates[index];
            var hash = photo.ContentHash;
            if (hash is null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new WorkProgress(index, candidates.Count, T("Vergleiche mit ", "Comparing with ") + photo.FileName));
                try
                {
                    var original = await session.Source.GetOriginalAsync(photo, cancellationToken);
                    hash = await Task.Run(() => ContentHash.Of(original, photo.Kind), cancellationToken);
                    session.Store.SetContentHash(photo.Id, hash, photo.Size, photo.Modified);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Platform.StorageException or HttpRequestException)
                {
                    unhashed.Add(photo);
                    continue;
                }
            }

            known.TryAdd((hash, photo.Size), photo.Path);
        }

        var first = new Dictionary<(string Hash, long Size), string>();
        var result = new List<ImportItem>(items.Count);
        foreach (var item in items)
        {
            if (item.Error.Length > 0)
            {
                result.Add(item);
                continue;
            }

            var key = (item.ContentHash, item.Size);
            var duplicateOf = known.GetValueOrDefault(key)
                ?? unhashed.FirstOrDefault(photo => photo.Size == item.Size && photo.FileName.Equals(item.FileName, StringComparison.OrdinalIgnoreCase)
                    && SameMinute(photo.TakenDate, item.TakenDate))?.Path
                ?? "";
            var twinOf = duplicateOf.Length == 0 && first.TryGetValue(key, out var path) ? path : "";
            first.TryAdd(key, item.SourcePath);
            result.Add(item with { DuplicateOf = duplicateOf, TwinOf = twinOf });
        }

        return result;
    }

    private static bool SameMinute(DateTime first, DateTime second) =>
        first.Date == second.Date && first.Hour == second.Hour && first.Minute == second.Minute;

    private static (double Latitude, double Longitude)? LastPosition(List<ImportItem> items)
    {
        for (var index = items.Count - 1; index >= 0; index--)
        {
            if (items[index].Latitude is { } latitude && items[index].Longitude is { } longitude)
            {
                return (latitude, longitude);
            }
        }

        return null;
    }

    /// <summary>
    /// The album of a folder. A date in the folder name stays; a year (<c>2010 Ausflug Hamburg</c>) becomes the first day of the folder in that year
    /// (<c>2010.12.17 Ausflug Hamburg</c>), and when no photo of the folder is of that year the camera clock was wrong and the name stays as it is (no date:
    /// <c>2008 Familie Olleck</c>); a name without a date gets the date of the first photo with a date of its own.
    /// </summary>
    private static ImportGroup DescribeFolder(List<ImportItem> items, string folder)
    {
        var group = Describe(items, ImportReason.Folder, "folder:" + folder);
        var name = LibraryLayout.NameOf(folder);
        var dates = items.Where(item => item.DateSource != ImportDateSource.FileTime).Select(item => item.TakenDate).Order().ToList();
        var (date, title) = AlbumNames.Parse(name);
        if (date is null)
        {
            var (year, rest) = AlbumNames.ParseYear(name);
            if (year is { } y)
            {
                var first = dates.Where(day => day.Year == y).Select(day => (DateTime?)day).FirstOrDefault();
                (date, title) = first is { } day ? ((DateOnly?)DateOnly.FromDateTime(day), rest) : (null, name);
            }
            else
            {
                (date, title) = (dates.Count > 0 ? DateOnly.FromDateTime(dates[0]) : (DateOnly?)null, name);
            }
        }

        return group with { Date = date, Title = title };
    }

    /// <summary>An album of files close in time: the date of its first photo and the town (else the country) most of them were taken in.</summary>
    private static ImportGroup Describe(List<ImportItem> items, ImportReason reason, string key)
    {
        var place = items.Where(item => item.Place is not null).GroupBy(item => item.Place).OrderByDescending(group => group.Count()).Select(group => group.Key).FirstOrDefault()
            ?? items.Where(item => item.Country is not null).GroupBy(item => item.Country).OrderByDescending(group => group.Count()).Select(group => group.Key).FirstOrDefault();
        return new ImportGroup
        {
            Key = key,
            Reason = place is not null && reason == ImportReason.Time ? ImportReason.Place : reason,
            Date = items.Count == 0 ? null : DateOnly.FromDateTime(items.Min(item => item.TakenDate)),
            Title = place ?? "",
            Place = place,
            Items = [.. items],
        };
    }

    /// <summary>
    /// The album the library has already for a suggestion (as MatPhoto's import finds it): for a folder the album of the same date and name; for photos close in
    /// time the album of that day with the same title, else the one album of that day (the photos of the phone join the album the photos of the camera of that
    /// day are in). Screenshots and files without a date go into the album of their name, which the run finds itself.
    /// </summary>
    private static ImportGroup WithExisting(ImportGroup group, IReadOnlyList<AlbumRecord> albums)
    {
        if (group.Reason is ImportReason.Screenshots or ImportReason.NoDate || group.Date is null)
        {
            return group;
        }

        var sameDay = albums.Where(album => album.Date == group.Date && !LibraryLayout.IsYearFolder(album.Path)).ToList();
        var named = sameDay.Where(album => album.Title.Equals(group.Title, StringComparison.CurrentCultureIgnoreCase)).ToList();
        var existing = named.Count == 1 ? named[0] : group.Reason != ImportReason.Folder && named.Count == 0 && sameDay.Count == 1 ? sameDay[0] : null;
        return existing is null ? group : group with { ExistingAlbumPath = existing.Path, Title = existing.Title };
    }

    /// <summary>
    /// After a move: the folders below the source the files left that hold nothing else now (only what a system leaves: <c>.DS_Store</c>, <c>Thumbs.db</c> …) are
    /// removed, the deepest first, so their parents can follow. The source folder itself stays (a card, an inbox is used again).
    /// </summary>
    private static void RemoveEmptyFolders(string sourceFolder, IEnumerable<string> left)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceFolder));
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in left)
        {
            for (var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                 path.Length > root.Length && path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                 path = Path.GetDirectoryName(path)!)
            {
                candidates.Add(path);
            }
        }

        foreach (var folder in candidates.OrderByDescending(path => path.Length))
        {
            try
            {
                var entries = new DirectoryInfo(folder).GetFileSystemInfos();
                if (entries.All(entry => entry is FileInfo && MediaFormats.IsSystemLeftover(entry.Name)))
                {
                    foreach (var entry in entries)
                    {
                        entry.Attributes = FileAttributes.Normal;
                        entry.Delete();
                    }

                    Directory.Delete(folder);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Info($"Import: the empty folder {folder} stays ({ex.Message})");
            }
        }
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

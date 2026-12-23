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
/// taken in; screenshots are an album per month, files without a date one of their own. The person checks the names, skips groups or files
/// (<see cref="ImportFate.Skip"/>), moves files between groups (<see cref="MoveItems"/>, <see cref="NewGroup"/>, <see cref="Merge"/>), puts a group into an
/// album the library has, chooses where the new albums go (<see cref="ImportPlan.Into"/>: also inside an album); then the files are copied (or moved, which
/// empties the card) with their sidecars and file times. A folder of the library's import folder (<see cref="LibraryLayout.ImportsFolder"/>, "Wartet auf dich":
/// <see cref="WaitingAsync"/>) is sorted within the library (<see cref="ImportPlan.InPlace"/>): grouped by time and place, its files moved. Each import is kept
/// in this computer's history (<see cref="History"/>).
/// </summary>
public static partial class ImportService
{
    /// <summary>More than this many hours between two photos on different days start a new album (MatPhoto's <c>ImportGapHours</c>).</summary>
    public const int GapHours = 8;

    /// <summary>Two photos in a row taken further apart than this (and more than <see cref="DistanceGapHours"/> later) start a new album (MatPhoto's <c>ImportDistanceKm</c>).</summary>
    public const int DistanceKm = 50;

    /// <summary>A distance counts only with this much time between the photos: a drive with the camera in the hand is one album.</summary>
    public const int DistanceGapHours = 1;

    /// <summary>
    /// The title of the album of the screenshots of a month, in the language of the program as MatPhoto names it (<c>Import.Screenshots</c>): "Bildschirmfotos",
    /// "Screenshots". An album of either name of that month is found (<see cref="TitlesOf"/>).
    /// </summary>
    public static string ScreenshotsTitle => T(ScreenshotsTitles.German, ScreenshotsTitles.English);

    /// <summary>
    /// The title of the album of the files without a date of their own, in the language of the program as MatPhoto names it (<c>Import.Undated</c>): "Ohne
    /// Datum", "Undated". An album of either name of that day is found (<see cref="TitlesOf"/>).
    /// </summary>
    public static string UndatedTitle => T(UndatedTitles.German, UndatedTitles.English);

    private static readonly (string German, string English) ScreenshotsTitles = ("Bildschirmfotos", "Screenshots");
    private static readonly (string German, string English) UndatedTitles = ("Ohne Datum", "Undated");

    /// <summary>The long edge of a thumbnail of the review.</summary>
    public const int ThumbnailEdge = 240;

    /// <summary>How many imports the history keeps per library.</summary>
    private const int HistoryKept = 50;

    private const int MaxThumbnails = 3000;

    private static readonly ConcurrentDictionary<string, byte[]> Thumbnails = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim ThumbnailGate = new(Math.Clamp(Environment.ProcessorCount / 2, 1, 3));

    /// <summary>The words of the progress while the library's photos of the sizes of the import are read for their content.</summary>
    public static string DuplicatesProgress => T("Suche Duplikate", "Looking for duplicates");

    /// <summary>The words of the progress while the image model looks at the photos of the import.</summary>
    public static string ImageModelProgress => T("Bildmodell", "Image model");

    /// <summary>
    /// Reads the files of a folder and suggests albums. A folder of the library is taken only in its import folder (sorted within the library:
    /// <see cref="ImportPlan.InPlace"/> – grouped by time and place, the folder names there name no album); a folder the library lies in is refused.
    /// </summary>
    public static async Task<ImportPlan> AnalyzeAsync(string sourceFolder, IProgress<WorkProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        LibraryService.BindTo(session);
        if (!Directory.Exists(sourceFolder))
        {
            throw new BusinessException(T("Diesen Ordner gibt es nicht.", "This folder doesn’t exist."), "Folder");
        }

        var inPlace = false;
        if (session.Source.Root is { } root)
        {
            if (LibraryLayout.IsSameOrInsideLocal(root, sourceFolder))
            {
                // the whole library would be read and its own photos imported again
                throw new BusinessException(T("In diesem Ordner liegt die Bibliothek.", "The library lies in this folder."), "Folder");
            }

            if (LibraryLayout.IsSameOrInsideLocal(sourceFolder, root))
            {
                inPlace = LibraryLayout.IsImportsPath(LibraryLayout.ToLibrary(root, Path.GetFullPath(sourceFolder)));
                if (!inPlace)
                {
                    throw new BusinessException(T("Der Ordner liegt schon in der Bibliothek.", "The folder is already in the library."), "Folder");
                }
            }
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
            var leftOut = readable.Where(item => item.TwinOf.Length > 0 || (skipDuplicates && item.IsDuplicate)).ToList();
            var grouped = JoinLivePhotos([.. readable.Where(item => !(item.TwinOf.Length > 0 || (skipDuplicates && item.IsDuplicate)))]);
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
                        progress?.Report(new WorkProgress(index, grouped.Count, $"{ImageModelProgress}: {grouped[index].FileName}"));
                        grouped[index] = grouped[index] with { Embedding = ImageModelService.EmbedFile(grouped[index].SourcePath) };
                    }
                }
            }

            return new ImportPlan
            {
                LibraryId = session.Library.Id,
                SourceFolder = sourceFolder,
                InPlace = inPlace,
                Groups = ApplyRules(Suggest(grouped, AlbumService.List(), folderAlbums: !inPlace), rules, context),
                Duplicates = leftOut,
                Unreadable = unreadable,
                Rules = rules,
            };
        }, cancellationToken);
    }

    /// <summary>
    /// The video of a Live Photo goes onto its photo (<see cref="ImportItem.Live"/>; the rule: <see cref="LivePhotos"/>): the review shows one file, and nothing –
    /// a rule for videos, a drag into another album – takes the two apart. Only when both come in: a video the library has already stays out by itself.
    /// </summary>
    private static List<ImportItem> JoinLivePhotos(List<ImportItem> items)
    {
        var videos = new Dictionary<string, ImportItem>(StringComparer.Ordinal);
        foreach (var namesakes in items.GroupBy(item => (item.SourceFolder, Stem: Path.GetFileNameWithoutExtension(item.FileName).ToUpperInvariant())).Where(group => group.Count() > 1))
        {
            if (LivePhotos.PairOf(namesakes, item => item.FileName, item => item.DurationMs) is { } pair)
            {
                videos[pair.Still.SourcePath] = pair.Video;
            }
        }

        var joined = videos.Values.Select(video => video.SourcePath).ToHashSet(StringComparer.Ordinal);
        return [.. items.Where(item => !joined.Contains(item.SourcePath)).Select(item => videos.TryGetValue(item.SourcePath, out var video) ? item with { Live = video } : item)];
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
            throw new BusinessException(T("Du darfst die Importregeln dieser Bibliothek nicht ändern.", "You may not change the import rules of this library."));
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
    /// "Aussortieren") and a rule that rejects or discards gives it that fate. As MatPhoto's <c>ImportService.ApplyRules</c>.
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
    /// album (named after today). An album the library has for a suggestion is found (<see cref="WithExisting"/>). <paramref name="folderAlbums"/> false: no
    /// folder names an album (the import folder: <c>Backup iPhone/2026/2026.12</c> are the folders of a backup, not albums).
    /// </summary>
    public static IReadOnlyList<ImportGroup> Suggest(IReadOnlyList<ImportItem> items, IReadOnlyList<AlbumRecord> albums, bool folderAlbums = true)
    {
        var groups = new List<ImportGroup>();
        var foldered = items.Select(item => (Item: item, Folder: folderAlbums ? AlbumNames.AlbumFolderOf(item.SourceFolder) : null)).Where(pair => pair.Folder is not null).ToList();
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
    /// folder. <paramref name="albums"/>: <see cref="AlbumService.List"/> read once by the caller (null: read now).
    /// </summary>
    public static IReadOnlyList<AlbumRecord> AlbumChoices(DateOnly? near, IReadOnlyList<AlbumRecord>? albums = null) =>
        [.. (albums ?? AlbumService.List())
            .Where(album => !LibraryLayout.IsYearFolder(album.Path) && !LibraryLayout.IsImportsPath(album.Path))
            .OrderBy(album => album.Date is { } date && near is { } day ? Math.Abs(date.DayNumber - day.DayNumber) : int.MaxValue)
            .ThenByDescending(album => album.Date ?? DateOnly.MinValue)
            .ThenBy(album => album.Path, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>
    /// Copies (or moves) the files the review imports into their albums: an album of the library a group was put into, else a new album at
    /// <see cref="ImportPlan.Into"/> (one of that name there already takes them). Moving empties the card: the files and their sidecars go, and the folders they
    /// left with nothing else in them. Discarded files go into a trash, never deleted for good (<see cref="DiscardAsync"/>); skipped files stay where they are.
    /// Within the library (<see cref="ImportPlan.InPlace"/>) the files are always moved, the files the library had already go into its trash after the run, and
    /// the folder of the device stays. <paramref name="handled"/> takes the source path of every file the run imported or discarded as it goes – a run stopped
    /// halfway leaves the rest to <see cref="Remaining"/>. Every import goes into this computer's history, also one stopped halfway.
    /// </summary>
    public static async Task<ImportResult> RunAsync(ImportPlan plan, bool move, IProgress<WorkProgress>? progress = null, CancellationToken cancellationToken = default,
        ISet<string>? handled = null)
    {
        var session = LibraryService.RequireSession();
        LibraryService.BindTo(session);
        session.EnsureWritable();
        if (plan.LibraryId != Guid.Empty && plan.LibraryId != session.Library.Id)
        {
            throw new BusinessException(T("Diese Prüfung gehört zu einer anderen Bibliothek. Lies die Quelle noch einmal ein.", "This review belongs to another library. Read the source again."));
        }

        move |= plan.InPlace;
        var chosen = plan.Groups.Where(group => group.Items.Any(group.Imports)).ToList();
        var discarding = plan.Groups.SelectMany(group => group.Items.Where(group.Discards)).ToList();
        if (chosen.Count == 0 && discarding.Count == 0 && !(plan.InPlace && plan.Duplicates.Any(item => item.IsDuplicate)))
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
        var cleaned = 0;
        var alreadyThere = 0;
        var failed = 0;

        // videos of Live Photos that did not follow their photo: told as failed, no file of the review of their own
        var videosFailed = 0;
        var errors = new List<string>();
        var albums = new List<string>();
        var photoIds = new List<long>();
        var left = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cameIn = new HashSet<string>(StringComparer.Ordinal);
        var cancelled = true;
        try
        {
            // discarded: not imported; moving, the file and its sidecars go into a trash (the card is emptied as with an import)
            foreach (var item in discarding)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new WorkProgress(done, total, item.FileName));
                try
                {
                    if (move && await DiscardAsync(session, plan, item, cancellationToken))
                    {
                        left.Add(Path.GetDirectoryName(item.SourcePath)!);
                    }

                    discarded++;
                    handled?.Add(item.SourcePath);
                    if (item.Live is { } live)
                    {
                        try
                        {
                            if (move)
                            {
                                await DiscardAsync(session, plan, live, CancellationToken.None);
                            }

                            handled?.Add(live.SourcePath);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            videosFailed++;
                            errors.Add($"{live.FileName}: {ex.Message}");
                        }
                    }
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
                var created = false;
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
                    (albumPath, created) = await AlbumService.OpenOrCreateForImportAsync(group.Date, group.Title, plan.Into, cancellationToken);
                }

                var importedHere = 0;
                var rejectHere = new List<long>();

                // the names Live Photos got here, for the RAW of the same name (it comes after them): the three stay together
                var liveNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (var item in group.Items.Where(group.Imports).OrderByDescending(item => item.Live is not null))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        progress?.Report(new WorkProgress(done, total, item.FileName));
                        try
                        {
                            var stem = Path.ChangeExtension(item.SourcePath, null);
                            var file = await session.Source.ImportFileAsync(session.Store, item.SourcePath, albumPath, move, item.IsDuplicate || item.TwinOf.Length > 0, cancellationToken,
                                isLivePhoto: item.Live is not null, name: liveNames.GetValueOrDefault(stem) is { } liveName ? liveName + Path.GetExtension(item.SourcePath) : null);
                            handled?.Add(item.SourcePath);
                            if (item.Live is { } live)
                            {
                                liveNames[stem] = Path.GetFileNameWithoutExtension(file.Path);
                                if (await ImportLiveVideoAsync(session, live, file.Path, move, errors))
                                {
                                    handled?.Add(live.SourcePath);
                                    cameIn.Add(live.SourcePath);
                                }
                                else
                                {
                                    videosFailed++;
                                }
                            }

                            if (file.AlreadyThere)
                            {
                                alreadyThere++;
                            }
                            else
                            {
                                imported++;
                                importedHere++;
                                cameIn.Add(item.SourcePath);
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
                }
                finally
                {
                    // an album this run made that took nothing (stopped at its first file, every file failed) goes again
                    if (created && importedHere == 0)
                    {
                        await RemoveEmptyAlbumAsync(session, albumPath);
                    }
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

                if (importedHere > 0 || (group.ExistingAlbumPath.Length == 0 && !created))
                {
                    albums.Add(albumPath);
                }

                LibraryService.RaiseChanged();
            }

            // within the library: what the library has already goes into its trash (a twin only when its first came in)
            if (plan.InPlace)
            {
                foreach (var item in plan.Duplicates.Where(item => item.IsDuplicate || cameIn.Contains(item.TwinOf)))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        if (await session.Source.TrashImportFileAsync(item.SourcePath, TrashPathOf(session, plan, item), cancellationToken))
                        {
                            cleaned++;
                            left.Add(Path.GetDirectoryName(item.SourcePath)!);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        errors.Add($"{item.FileName}: {ex.Message}");
                    }
                }
            }

            cancelled = false;
        }
        finally
        {
            if (left.Count > 0)
            {
                RemoveEmptyFolders(KeptFolderOf(session, plan), left, keepChildren: plan.InPlace);
            }

            if (imported + failed + alreadyThere + discarded > 0 || !cancelled)
            {
                AppStore.AddImportRun(new ImportRun
                {
                    LibraryId = session.Library.Id,
                    Date = AppClock.Now.LocalDateTime,
                    Source = plan.SourceFolder,
                    Moved = move,
                    Imported = imported,
                    Skipped = plan.FileCount - plan.Unreadable.Count - imported - failed - discarded,
                    Failed = failed + videosFailed + plan.Unreadable.Count,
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
        return new ImportResult(imported, plan.FileCount - plan.Unreadable.Count - imported - failed - discarded, failed + videosFailed + plan.Unreadable.Count,
            [.. albums.Distinct(StringComparer.OrdinalIgnoreCase)], errors, describedLater, alreadyThere)
        {
            Rejected = rejected,
            Discarded = discarded,
            Waiting = plan.Groups.Sum(group => group.Items.Count(group.Skips)),
            Cleaned = cleaned,
        };
    }

    /// <summary>
    /// The video of a Live Photo after its photo came in at <paramref name="photoPath"/>: into the same album under the photo's name. It is not stopped halfway (the
    /// photo is there already); one that cannot come stays in the source, and the errors say so.
    /// </summary>
    private static async Task<bool> ImportLiveVideoAsync(LibrarySession session, ImportItem video, string photoPath, bool move, List<string> errors)
    {
        try
        {
            await session.Source.ImportFileAsync(session.Store, video.SourcePath, LibraryLayout.ParentOf(photoPath), move, video.IsDuplicate || video.TwinOf.Length > 0,
                CancellationToken.None, name: Path.GetFileNameWithoutExtension(photoPath) + Path.GetExtension(video.FileName));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Platform.StorageException or HttpRequestException or BusinessException)
        {
            errors.Add($"{video.FileName}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// What is left of a review after a run that stopped halfway (cancelled, failed): the files <paramref name="handled"/> names are gone from their groups, groups
    /// left empty go – a second run imports nothing twice. The video of a Live Photo that did not come in with its photo is a file of its own then.
    /// </summary>
    public static ImportPlan Remaining(ImportPlan plan, IReadOnlySet<string> handled)
    {
        return handled.Count == 0 ? plan : plan with
        {
            Groups = [.. plan.Groups
                .Select(group => group.Items.Any(item => handled.Contains(item.SourcePath)) ? group with { Items = [.. group.Items.SelectMany(LeftOf)] } : group)
                .Where(group => group.Items.Count > 0)],
        };

        IEnumerable<ImportItem> LeftOf(ImportItem item) =>
            !handled.Contains(item.SourcePath) ? [item]
            : item.Live is { } live && !handled.Contains(live.SourcePath) ? [live with { Fate = item.Fate, FateChosen = item.FateChosen }]
            : [];
    }

    /// <summary>
    /// A file discarded by a moving import goes into a trash, never deleted for good: the library's own (a folder library – brought back it waits in the import
    /// folder), else the system's where there surely is one (a local drive, Finder's trash); else it stays where it is. True when it left its folder.
    /// </summary>
    private static async Task<bool> DiscardAsync(LibrarySession session, ImportPlan plan, ImportItem item, CancellationToken cancellationToken)
    {
        if (await session.Source.TrashImportFileAsync(item.SourcePath, TrashPathOf(session, plan, item), cancellationToken))
        {
            return true;
        }

        if (!Platform.FileSystemActions.TryTrash(item.SourcePath))
        {
            Log.Info($"Import: {item.FileName} was discarded and stays where it is (no trash there)");
            return false;
        }

        // its sidecars follow it (Adobe's only when no other file of that name shares it)
        var own = LibraryLayout.SidecarOf(item.SourcePath);
        var adobe = LibraryLayout.AdobeSidecarOf(item.SourcePath);
        if (File.Exists(own))
        {
            Platform.FileSystemActions.TryTrash(own);
        }

        if (File.Exists(adobe) && !Directory.EnumerateFiles(Path.GetDirectoryName(item.SourcePath)!, Path.GetFileNameWithoutExtension(item.SourcePath) + ".*")
                .Any(file => MediaFormats.IsMedia(Path.GetFileName(file))))
        {
            Platform.FileSystemActions.TryTrash(adobe);
        }

        return true;
    }

    /// <summary>
    /// Where a discarded file lies in the library's trash: a file of the import folder at its own path, a file of a card or folder under
    /// <c>Imports/&lt;its folder's name&gt;/…</c> – brought back, both wait in the import folder.
    /// </summary>
    private static string TrashPathOf(LibrarySession session, ImportPlan plan, ImportItem item)
    {
        if (plan.InPlace && session.Source.Root is { } root)
        {
            return LibraryLayout.ToLibrary(root, item.SourcePath);
        }

        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(plan.SourceFolder)));
        var relative = Path.GetRelativePath(plan.SourceFolder, item.SourcePath).Replace('\\', '/');
        return LibraryLayout.Join(LibraryLayout.Join(LibraryLayout.ImportsFolder, name.Length > 0 ? name : "Import"), relative);
    }

    /// <summary>
    /// The folder a moving import never removes: the source (a card, a folder is used again); within the library the import folder, whose folders of the devices
    /// stay too (<c>Imports/Backup Anna iPhone</c>, only the month folders emptied below it go).
    /// </summary>
    private static string KeptFolderOf(LibrarySession session, ImportPlan plan) =>
        plan.InPlace && session.Source.Root is { } root ? LibraryLayout.ToLocal(root, ImportsFolderOf(root, plan.SourceFolder)) : plan.SourceFolder;

    /// <summary>The import folder as it is spelled on disk (<c>imports</c> is it too), from a folder inside it.</summary>
    private static string ImportsFolderOf(string root, string folder) => LibraryLayout.ToLibrary(root, Path.GetFullPath(folder)).Split('/')[0];

    /// <summary>An album the run made and that took nothing goes again (only while nothing is in it).</summary>
    private static async Task RemoveEmptyAlbumAsync(LibrarySession session, string albumPath)
    {
        try
        {
            await session.Source.RemoveEmptyFolderAsync(session.Store, albumPath, CancellationToken.None);
            var parent = LibraryLayout.ParentOf(albumPath);
            if (LibraryLayout.IsYearFolder(parent) && !session.Store.Albums().Any(album => LibraryLayout.IsSameOrInside(album.Path, parent) && (album.PhotoCount > 0 || album.Path != parent)))
            {
                // the year folder made for it, when nothing else is in it now
                await session.Source.RemoveEmptyFolderAsync(session.Store, parent, CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Platform.StorageException or HttpRequestException)
        {
            Log.Info($"Import: the empty album {albumPath} stays ({ex.GetType().Name})");
        }
    }

    /// <summary>
    /// The open library's index held the import folder as albums when it was opened (a MatPhoto before the import folder read <c>Imports</c> as albums – also
    /// ones a person made there): its photos are no longer in the library's views but wait under "Wartet auf dich", which the import page says.
    /// </summary>
    public static bool ImportsLeftIndex => LibraryService.Session?.ImportsLeftIndex == true;

    /// <summary>"Wartet auf dich": what waits to be sorted in the open library (<see cref="Sources.IPhotoSource.ListWaitingAsync"/>); nothing when it cannot tell now.</summary>
    public static async Task<IReadOnlyList<WaitingImport>> WaitingAsync(CancellationToken cancellationToken = default) => await ReadWaitingAsync(cancellationToken) ?? [];

    /// <summary>"Wartet auf dich" as <see cref="WaitingAsync"/>, null when the library cannot tell now (a share away, MatPhoto not reachable).</summary>
    public static async Task<IReadOnlyList<WaitingImport>?> ReadWaitingAsync(CancellationToken cancellationToken = default) =>
        LibraryService.Session is { } session ? await ReadWaitingAsync(session, cancellationToken) : [];

    internal static async Task<IReadOnlyList<WaitingImport>?> ReadWaitingAsync(LibrarySession session, CancellationToken cancellationToken)
    {
        try
        {
            var rows = await session.Source.ListWaitingAsync(cancellationToken);
            var count = rows.Sum(row => row.Count);
            if (session.WaitingCount != count)
            {
                session.WaitingCount = count;
                WaitingChanged?.Invoke(null, EventArgs.Empty);
            }

            return rows;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Platform.StorageException or HttpRequestException)
        {
            Log.Info($"Import: what waits could not be read ({ex.GetType().Name})");
            return null;
        }
    }

    /// <summary>Counts what waits again, in the background (an import just took some of it).</summary>
    public static void CountWaiting() => _ = Task.Run(async () =>
    {
        try
        {
            await ReadWaitingAsync();
        }
        catch (Exception ex)
        {
            Log.Info($"Import: what waits could not be counted ({ex.GetType().Name})");
        }
    });

    /// <summary>How many photos and videos waited in the open library when it was looked at last (at the opening, then every minute): the line above Alle Fotos.</summary>
    public static int WaitingCount => LibraryService.Session?.WaitingCount ?? 0;

    /// <summary><see cref="WaitingCount"/> changed (on any thread).</summary>
    public static event EventHandler? WaitingChanged;

    /// <summary>
    /// Moves files of the review into another group (<paramref name="targetKey"/>). Every group touched is described again – its date, place and why – while a
    /// name the person gave (<see cref="ImportGroup.TitleEdited"/>) or an album of the library it goes into stays; a group left empty goes. A moved file keeps its
    /// own fate and rule; one without follows its new group.
    /// </summary>
    public static IReadOnlyList<ImportGroup> MoveItems(IReadOnlyList<ImportGroup> groups, IReadOnlyCollection<string> keys, string targetKey)
    {
        var target = groups.FirstOrDefault(group => group.Key == targetKey) ?? throw new BusinessException(AlbumGone, "Group");
        var there = target.Items.Select(item => item.SourcePath).ToHashSet(StringComparer.Ordinal);
        var moving = Pick(groups, keys).Where(item => !there.Contains(item.SourcePath)).ToList();
        if (moving.Count == 0)
        {
            return groups;
        }

        var paths = moving.Select(item => item.SourcePath).ToHashSet(StringComparer.Ordinal);
        return [.. groups
            .Select(group => group.Key == targetKey ? Redescribe(group, [.. group.Items, .. moving])
                : group.Items.Any(item => paths.Contains(item.SourcePath)) ? Redescribe(group, [.. group.Items.Where(item => !paths.Contains(item.SourcePath))])
                : group)
            .Where(group => group.Items.Count > 0)];
    }

    /// <summary>
    /// A new group of these files (a new album), right after the group of the first of them: named <paramref name="title"/> (kept as the person's), else after
    /// the date and place of its files. The groups they leave are described again; one left empty goes.
    /// </summary>
    public static IReadOnlyList<ImportGroup> NewGroup(IReadOnlyList<ImportGroup> groups, IReadOnlyCollection<string> keys, string? title = null)
    {
        var moving = Pick(groups, keys);
        if (moving.Count == 0)
        {
            throw new BusinessException(NoFileChosen, "Items");
        }

        var number = groups.Select(group => group.Key.StartsWith(ManualKey, StringComparison.Ordinal) && int.TryParse(group.Key[ManualKey.Length..], out var n) ? n : 0)
            .DefaultIfEmpty(0).Max() + 1;
        var created = Describe([.. Ordered(moving)], ImportReason.Time, ManualKey + number);
        if (title is { Length: > 0 } name)
        {
            created = created with { Title = AlbumNames.Clean(name), TitleEdited = true };
        }

        var paths = moving.Select(item => item.SourcePath).ToHashSet(StringComparer.Ordinal);
        var first = groups.First(group => group.Items.Any(item => paths.Contains(item.SourcePath))).Key;
        var result = new List<ImportGroup>();
        foreach (var group in groups)
        {
            var kept = group.Items.Any(item => paths.Contains(item.SourcePath)) ? Redescribe(group, [.. group.Items.Where(item => !paths.Contains(item.SourcePath))]) : group;
            if (kept.Items.Count > 0)
            {
                result.Add(kept);
            }

            if (group.Key == first)
            {
                result.Add(created);
            }
        }

        return result;
    }

    /// <summary>Every file of group <paramref name="fromKey"/> into group <paramref name="intoKey"/> (<see cref="MoveItems"/>); the first group goes.</summary>
    public static IReadOnlyList<ImportGroup> Merge(IReadOnlyList<ImportGroup> groups, string fromKey, string intoKey)
    {
        if (fromKey == intoKey)
        {
            throw new BusinessException(MergedIntoItself, "Group");
        }

        var from = groups.FirstOrDefault(group => group.Key == fromKey) ?? throw new BusinessException(AlbumGone, "Group");
        return MoveItems(groups, [.. from.Items.Select(item => item.SourcePath)], intoKey);
    }

    private static string AlbumGone => T("Dieses Album gibt es in der Prüfung nicht mehr.", "This album is no longer in the review.");

    private static string NoFileChosen => T("Wähle mindestens eine Datei.", "Choose at least one file.");

    private static string MergedIntoItself => T("Ein Album kann nicht mit sich selbst zusammengeführt werden.", "An album can’t be merged into itself.");

    /// <summary>The key of a group the person made (<see cref="NewGroup"/>): <c>manual:1</c>, <c>manual:2</c> …</summary>
    private const string ManualKey = "manual:";

    /// <summary>The files of the groups these keys name, in the order of the groups.</summary>
    private static List<ImportItem> Pick(IReadOnlyList<ImportGroup> groups, IReadOnlyCollection<string> keys)
    {
        var wanted = keys.ToHashSet(StringComparer.Ordinal);
        return [.. groups.SelectMany(group => group.Items).Where(item => wanted.Contains(item.SourcePath))];
    }

    private static IEnumerable<ImportItem> Ordered(IEnumerable<ImportItem> items) =>
        items.OrderBy(item => item.TakenDate).ThenBy(item => item.FileName, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A group with other files, described again: a group of times its date, place and why (a title the person gave, an album of the library stay); a folder
    /// keeps its name, the screenshots of a month and the files without a date their date and title.
    /// </summary>
    private static ImportGroup Redescribe(ImportGroup group, List<ImportItem> items)
    {
        if (items.Count == 0)
        {
            return group with { Items = [] };
        }

        var ordered = Ordered(items).ToList();
        var kept = group.TitleEdited || group.ExistingAlbumPath.Length > 0;

        // files without a date of their own name no day: the group keeps its date while none of its files has one
        var undated = ordered.All(item => item.DateSource == ImportDateSource.FileTime);
        var described = group.Reason switch
        {
            ImportReason.Folder when group.Key.StartsWith("folder:", StringComparison.Ordinal) => DescribeFolder(ordered, group.Key["folder:".Length..]),
            ImportReason.Screenshots or ImportReason.NoDate => group with { Place = Describe(ordered, group.Reason, group.Key).Place },
            _ => Describe(ordered, ImportReason.Time, group.Key),
        };
        return described with
        {
            Key = group.Key,
            Date = kept || undated ? group.Date : described.Date,
            Title = kept ? group.Title : described.Title,
            TitleEdited = group.TitleEdited,
            ExistingAlbumPath = group.ExistingAlbumPath,
            Fate = group.Fate,
            Items = ordered,
        };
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
            return item with { Error = ex.Message };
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
            DurationMs = metadata.DurationMs,
            ContentHash = hash,
            Latitude = metadata.Latitude,
            Longitude = metadata.Longitude,
            Place = place is null ? null : GeoPlaces.TownName(place),
            Country = place is null ? null : GeoPlaces.CountryName(place.CountryCode),
            City = place?.City,
            CountryCode = place?.CountryCode,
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
        // never a file of the import folder (an index of before may still hold it): it is no photo of the library
        var candidates = session.Store.WithSizes([.. readable.Select(item => item.Size).Distinct()]).Where(photo => !LibraryLayout.IsImportsPath(photo.Path)).ToList();
        var known = new Dictionary<(string Hash, long Size), string>();
        var unhashed = new List<PhotoRecord>();
        for (var index = 0; index < candidates.Count; index++)
        {
            var photo = candidates[index];
            var hash = photo.ContentHash;
            if (hash is null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new WorkProgress(index, candidates.Count, $"{DuplicatesProgress}: {photo.FileName}"));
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

    /// <summary>
    /// An album of files close in time: the date of its first photo with a date of its own (a file that has only its file time names no day; none: today, as
    /// <see cref="Suggest"/> names the files without a date) and the town (else the country) most of them were taken in.
    /// </summary>
    private static ImportGroup Describe(List<ImportItem> items, ImportReason reason, string key)
    {
        var dated = items.Where(item => item.DateSource != ImportDateSource.FileTime).ToList();
        var place = items.Where(item => item.Place is not null).GroupBy(item => item.Place).OrderByDescending(group => group.Count()).Select(group => group.Key).FirstOrDefault()
            ?? items.Where(item => item.Country is not null).GroupBy(item => item.Country).OrderByDescending(group => group.Count()).Select(group => group.Key).FirstOrDefault();
        return new ImportGroup
        {
            Key = key,
            Reason = place is not null && reason == ImportReason.Time ? ImportReason.Place : reason,
            Date = items.Count == 0 ? null : DateOnly.FromDateTime(dated.Count > 0 ? dated.Min(item => item.TakenDate) : AppClock.Today),
            Title = place ?? "",
            Place = place,
            Items = [.. items],
        };
    }

    /// <summary>
    /// The album the library has already for a suggestion (as MatPhoto's import finds it): for a folder the album of the same date and name; for photos close in
    /// time the album of that day with the same title, else the one album of that day (the photos of the phone join the album the photos of the camera of that
    /// day are in). A title that is a town matches by each of its names (<see cref="TitlesOf"/>): an import of before or of the program in the other language
    /// named the album otherwise. Screenshots and files without a date go into the one album of that day of their name in either language ("2026.05.01
    /// Bildschirmfotos" of a German program for an English one's "Screenshots", and back), never into another album of the day; without one the run makes the
    /// album of their name.
    /// </summary>
    private static ImportGroup WithExisting(ImportGroup group, IReadOnlyList<AlbumRecord> albums)
    {
        if (group.Date is null)
        {
            return group;
        }

        var titles = TitlesOf(group);
        var sameDay = albums.Where(album => album.Date == group.Date && !LibraryLayout.IsYearFolder(album.Path)).ToList();
        var named = sameDay.Where(album => titles.Contains(album.Title)).ToList();
        var anyOfTheDay = group.Reason is not (ImportReason.Folder or ImportReason.Screenshots or ImportReason.NoDate);
        var existing = named.Count == 1 ? named[0] : anyOfTheDay && named.Count == 0 && sameDay.Count == 1 ? sameDay[0] : null;
        return existing is null ? group : group with { ExistingAlbumPath = existing.Path, Title = existing.Title };
    }

    /// <summary>
    /// The titles an album of the library may carry for a group, case ignored: its own; where the import named it after a town (not a folder a person named) each
    /// name of that town – GeoNames' (Munich: what an import of before 16.12.2026 and an English program call it) and the German one (München: a German
    /// program) –; the screenshots of a month and the files without a date by the title of either language (<see cref="ScreenshotsTitle"/>,
    /// <see cref="UndatedTitle"/>).
    /// </summary>
    private static HashSet<string> TitlesOf(ImportGroup group)
    {
        var titles = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase) { group.Title };
        if (group.Reason is ImportReason.Screenshots or ImportReason.NoDate)
        {
            var (german, english) = group.Reason == ImportReason.Screenshots ? ScreenshotsTitles : UndatedTitles;
            titles.UnionWith([german, english]);
        }
        else if (group.Reason == ImportReason.Place && group.Place is { } place && place == group.Title)
        {
            foreach (var item in group.Items.Where(item => item.Place == place && item.City is not null && item.CountryCode is not null).DistinctBy(item => (item.CountryCode, item.City)))
            {
                titles.UnionWith(GeoPlaces.TownNames(item.CountryCode!, item.City!));
            }
        }

        return titles;
    }

    /// <summary>
    /// After a move: the folders below the source the files left that hold nothing else now (only what a system or a NAS leaves: <c>.DS_Store</c>, <c>Thumbs.db</c>,
    /// Synology's <c>@eaDir</c> folder …, as <c>IPhotoSource.RemoveEmptyFolderAsync</c> takes it) are removed with it, the deepest first, so their parents can
    /// follow. <paramref name="keptFolder"/> itself stays (a card, an inbox is used again), with <paramref name="keepChildren"/> the folders right in it too (the
    /// folders of the devices in the import folder).
    /// </summary>
    private static void RemoveEmptyFolders(string keptFolder, IEnumerable<string> left, bool keepChildren)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(keptFolder));
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in left)
        {
            for (var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                 path.Length > root.Length && path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                 path = Path.GetDirectoryName(path)!)
            {
                if (!(keepChildren && string.Equals(Path.GetDirectoryName(path), root, StringComparison.OrdinalIgnoreCase)))
                {
                    candidates.Add(path);
                }
            }
        }

        foreach (var folder in candidates.OrderByDescending(path => path.Length))
        {
            try
            {
                var directory = new DirectoryInfo(folder);
                var entries = directory.GetFileSystemInfos();
                if (entries.All(entry => MediaFormats.IsSystemLeftover(entry.Name)))
                {
                    if (directory.Attributes.HasFlag(FileAttributes.ReadOnly))
                    {
                        directory.Attributes &= ~FileAttributes.ReadOnly; // Windows marks a folder with a desktop.ini so, and does not delete it then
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

                    directory.Delete(recursive: false);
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

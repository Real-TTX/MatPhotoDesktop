using System.Globalization;
using System.Text.RegularExpressions;
using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Sources;

namespace MatPhoto.Core.Business;

/// <summary>
/// The import MatPhoto runs for a MatPhoto library (<see cref="IServerImports"/>): "Einsortieren" of a waiting folder starts it (or opens its open review), the
/// analysis and the run are MatPhoto's – asked every <see cref="ServerPollInterval"/> while it works –, the review is shown here as a plan with
/// <see cref="ImportPlan.Token"/>: edits are sent with <c>decide</c> (start false) before a move or merge, "Importieren" is <c>decide</c> with start, "Import
/// abbrechen" cancels it (the files wait again). The pictures of the review come from MatPhoto; "Zuletzt importiert" adds MatPhoto's history.
/// </summary>
public static partial class ImportService
{
    /// <summary>The long edge of the preview of the viewer of the review (a file of this computer).</summary>
    public const int PreviewEdge = 1600;

    /// <summary>MatPhoto's pictures of a review loaded at once.</summary>
    private static readonly SemaphoreSlim ServerPictureGate = new(6);

    /// <summary>What the review of a MatPhoto older than moving files, merging albums and skipping single files says (once).</summary>
    public static string ServerUpdateMessage => T("Zum Verschieben und Zusammenführen braucht MatPhoto ein Update.", "MatPhoto needs an update to move and merge.");

    /// <summary>How often an import MatPhoto works on is asked again.</summary>
    public static TimeSpan ServerPollInterval { get; internal set; } = TimeSpan.FromSeconds(2);

    /// <summary>How long a run that MatPhoto ended waits for its new photos in MatPhoto's change feed (its scan records them after the run).</summary>
    public static TimeSpan ServerArrivalPatience { get; internal set; } = TimeSpan.FromSeconds(60);

    /// <summary>The open library sorts its waiting folders on its server (MatPhoto): "Einsortieren" is <see cref="SortOnServerAsync"/>.</summary>
    public static bool SortsOnServer => LibraryService.Session?.Source is IServerImports;

    /// <summary>
    /// "Einsortieren" or "Weiter prüfen" of a row of "Wartet auf dich" of a MatPhoto library: MatPhoto's import of the folder – a new one, or the open review that
    /// holds its files – as it is now.
    /// </summary>
    public static async Task<ServerImport> SortOnServerAsync(WaitingImport row, CancellationToken cancellationToken = default)
    {
        var (session, server) = ServerSession();
        session.EnsureWritable();
        var token = await server.StartImportAsync(row, cancellationToken);
        try
        {
            return await server.GetImportAsync(token, cancellationToken);
        }
        catch (Platform.StorageException ex) when (ex.IsNotFound && row.Review is not null)
        {
            // the review went meanwhile (cancelled elsewhere, or its week was over): a new import of the folder
            return await server.GetImportAsync(await server.StartImportAsync(row with { Review = null }, cancellationToken), cancellationToken);
        }
    }

    /// <summary>MatPhoto's import as it is now.</summary>
    public static Task<ServerImport> ServerImportAsync(string token, CancellationToken cancellationToken = default) =>
        ServerSession().Server.GetImportAsync(token, cancellationToken);

    /// <summary>
    /// Asks MatPhoto every <see cref="ServerPollInterval"/> while it works on the import (gathers, analyses, imports), reporting how far it is; answers the import
    /// once it waits for the review or ended.
    /// </summary>
    public static async Task<ServerImport> WaitForServerAsync(string token, IProgress<WorkProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var (_, server) = ServerSession();
        while (true)
        {
            var import = await server.GetImportAsync(token, cancellationToken);
            progress?.Report(new WorkProgress(import.Done, import.Total, ""));
            if (!import.IsWorking)
            {
                return import;
            }

            await Task.Delay(ServerPollInterval, cancellationToken);
        }
    }

    /// <summary>Saves the review as <paramref name="plan"/> shows it ("Für später speichern", the page left): <c>decide</c> without start.</summary>
    public static Task<ServerImport> SaveOnServerAsync(ImportPlan plan, CancellationToken cancellationToken = default)
    {
        var (session, server) = ServerSession(plan);
        session.EnsureWritable();
        return server.DecideImportAsync(plan, start: false, cancellationToken);
    }

    /// <summary>
    /// Files of MatPhoto's review into another album (<paramref name="groupKey"/>) or – null – into a new album right after the album of the first, named
    /// <paramref name="title"/> (else as MatPhoto names it). What the review shows is saved first.
    /// </summary>
    public static async Task<ServerImport> MoveOnServerAsync(ImportPlan plan, IReadOnlyCollection<string> keys, string? groupKey, string? title = null,
        CancellationToken cancellationToken = default)
    {
        var (session, server) = ServerSession(plan);
        session.EnsureWritable();
        if (keys.Count == 0)
        {
            throw new BusinessException(NoFileChosen, "Items");
        }

        await server.DecideImportAsync(plan, start: false, cancellationToken);
        var name = title is { Length: > 0 } ? AlbumNames.Clean(title) : null;
        return await server.MoveImportItemsAsync(plan.Token!, [.. keys], groupKey, name, cancellationToken);
    }

    /// <summary>Every file of one album of MatPhoto's review into another; the first goes. What the review shows is saved first.</summary>
    public static async Task<ServerImport> MergeOnServerAsync(ImportPlan plan, string fromKey, string intoKey, CancellationToken cancellationToken = default)
    {
        var (session, server) = ServerSession(plan);
        session.EnsureWritable();
        if (fromKey == intoKey)
        {
            throw new BusinessException(MergedIntoItself, "Group");
        }

        await server.DecideImportAsync(plan, start: false, cancellationToken);
        return await server.MergeImportGroupsAsync(plan.Token!, fromKey, intoKey, cancellationToken);
    }

    /// <summary>"Import abbrechen": nothing is imported, the files wait again under "Wartet auf dich".</summary>
    public static Task CancelOnServerAsync(string token, CancellationToken cancellationToken = default) =>
        ServerSession().Server.CancelImportAsync(token, cancellationToken);

    /// <summary>
    /// "Importieren" of MatPhoto's review: the review as <paramref name="plan"/> shows it with start, then MatPhoto is asked until it is done; the new photos come
    /// into the index from MatPhoto's change feed, waited for until MatPhoto recorded them (<see cref="WaitForArrivalsAsync"/>). A run that failed answers what
    /// MatPhoto says as an error of the result.
    /// </summary>
    public static async Task<ImportResult> RunOnServerAsync(ImportPlan plan, IProgress<WorkProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var (session, server) = ServerSession(plan);
        session.EnsureWritable();
        var before = session.Store.Count(PhotoScope.Everything);
        var started = await server.DecideImportAsync(plan, start: true, cancellationToken);
        var import = started.IsWorking ? await WaitForServerAsync(started.Token, progress, cancellationToken) : started;
        switch (import.State)
        {
            case ServerImportState.Review:
                throw new BusinessException(T("MatPhoto hat den Import nicht gestartet.", "MatPhoto did not start the import."));
            case ServerImportState.Cancelled:
                throw new BusinessException(T("Der Import wurde abgebrochen.", "The import was canceled."));
        }

        await WaitForArrivalsAsync(session, before + import.ImportedHere, cancellationToken);
        var errors = import.Errors.ToList();
        if (import.State == ServerImportState.Failed)
        {
            errors.Insert(0, import.Message is { Length: > 0 } message ? message : T("MatPhoto konnte den Import nicht beenden.", "MatPhoto could not finish the import."));
        }

        return new ImportResult(import.Imported, import.Skipped, Math.Max(import.Failed, import.State == ServerImportState.Failed ? 1 : 0), import.Albums, errors)
        {
            Rejected = import.Rejected,
            Discarded = import.Discarded,
            Waiting = import.Waiting,
        };
    }

    /// <summary>
    /// MatPhoto says "done" before its scan has recorded the files the run moved (the scan it asks for afterwards): its change feed is asked every
    /// <see cref="ServerPollInterval"/> until the index has <paramref name="wanted"/> photos, at most <see cref="ServerArrivalPatience"/> – the rest comes with
    /// the next look at MatPhoto.
    /// </summary>
    private static async Task WaitForArrivalsAsync(LibrarySession session, int wanted, CancellationToken cancellationToken)
    {
        var patience = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                await LibraryService.PollAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or Platform.StorageException or HttpRequestException)
            {
                Log.Info($"Import: the new photos come with the next look at MatPhoto ({ex.GetType().Name})");
                return;
            }

            if (session.Store.Count(PhotoScope.Everything) >= wanted)
            {
                return;
            }

            if (patience.Elapsed >= ServerArrivalPatience)
            {
                Log.Info("Import: MatPhoto has not recorded every new photo yet; they come with the next look at MatPhoto");
                return;
            }

            await Task.Delay(ServerPollInterval, cancellationToken);
        }
    }

    /// <summary>
    /// "Zuletzt importiert": the imports of this computer into the open library and – a MatPhoto library – the imports MatPhoto ran for the account, newest first.
    /// </summary>
    public static async Task<IReadOnlyList<ImportRun>> HistoryAsync(int limit = 10, CancellationToken cancellationToken = default)
    {
        var runs = History(limit).ToList();
        if (LibraryService.Session is { Source: IServerImports server })
        {
            try
            {
                runs.AddRange(await server.ImportHistoryAsync(cancellationToken));
            }
            catch (Exception ex) when (ex is IOException or Platform.StorageException or HttpRequestException)
            {
                Log.Info($"Import: MatPhoto's history could not be read ({ex.GetType().Name})");
            }
        }

        return [.. runs.OrderByDescending(run => run.Date).Take(limit)];
    }

    /// <summary>
    /// The albums a group of a review can go into, the ones of the dates nearest to <paramref name="near"/> first: of the library (<see cref="AlbumChoices"/>), of
    /// MatPhoto's review its album choices of this library. <paramref name="albums"/>: <see cref="AlbumService.List"/> read once by the caller (null: read now).
    /// </summary>
    public static IReadOnlyList<string> AlbumChoicePaths(ImportPlan plan, DateOnly? near, IReadOnlyList<AlbumRecord>? albums = null) => plan.Token is null
        ? [.. AlbumChoices(near, albums).Select(album => album.Path)]
        : [.. plan.ServerAlbums
            .Where(album => !LibraryLayout.IsYearFolder(album.Path) && !LibraryLayout.IsImportsPath(album.Path))
            .OrderBy(album => album.Date is { } date && near is { } day ? Math.Abs(date.DayNumber - day.DayNumber) : int.MaxValue)
            .ThenByDescending(album => album.Date ?? DateOnly.MinValue)
            .ThenBy(album => album.Path, StringComparer.CurrentCultureIgnoreCase)
            .Select(album => album.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// Where a new album of MatPhoto's review goes: its name in the folder of "Neue Alben in" – where MatPhoto makes a folder per year in the one of its date, else
    /// of the year its name begins with ("2025 Screenshots"), without any year in none.
    /// </summary>
    public static string ServerAlbumPath(ImportGroup group, string into)
    {
        var folder = MatPhotoImports.ServerFolder(into);
        var name = AlbumNames.Compose(group.Date, group.Title, LibraryService.Current?.AlbumDateFormat ?? "yyyy.MM.dd");
        var year = !MatPhotoImports.InYears(into) ? "" : group.Date is { } date ? date.Year.ToString(CultureInfo.InvariantCulture) : LeadingYear().Match(name).Value;
        return LibraryLayout.Join(year.Length == 0 ? folder : LibraryLayout.Join(folder, year), name);
    }

    /// <summary>The year a name begins with, as MatPhoto reads it.</summary>
    [GeneratedRegex(@"^(?:19|20)\d{2}(?=$|[.\-_\s])")]
    private static partial Regex LeadingYear();

    /// <summary>
    /// The places of "Neue Alben in" of a review: of MatPhoto's review the top of the library, first a folder per year in it where MatPhoto makes them – and its
    /// target folder when no album lies there yet (the folder MatPhoto's import setting names, "Neu importiert"): offered under its path right after the top, so
    /// it stays the target unless the person chooses another.
    /// </summary>
    public static IReadOnlyList<AlbumPlace> IntoChoices(ImportPlan plan)
    {
        var places = AlbumService.MoveTargets().Where(place => plan.Token is null || !(place.Path.Length == 0 && LibraryService.Current?.UsesYearFolders == true)).ToList();
        if (plan.Token is not null && plan.ServerYears)
        {
            places.Insert(0, new AlbumPlace(MatPhotoImports.YearPart, AlbumService.TopLevelName + AlbumService.YearFolderNote, 0));
        }

        if (plan.Token is not null && plan.Into.Length > 0 && plan.Into != AlbumPlace.LibraryTopPath && !places.Any(place => place.Path.Equals(plan.Into, StringComparison.OrdinalIgnoreCase)))
        {
            places.Insert(Math.Min(1, places.Count), new AlbumPlace(plan.Into, MatPhotoImports.InYears(plan.Into) ? MatPhotoImports.ServerFolder(plan.Into) + AlbumService.YearFolderNote : plan.Into, 0));
        }

        return places;
    }

    /// <summary>A small picture of a file of the review: of this computer's file (<see cref="ThumbnailAsync(ImportItem, CancellationToken)"/>) or MatPhoto's.</summary>
    public static Task<byte[]?> ThumbnailAsync(ImportPlan plan, ImportItem item, CancellationToken cancellationToken = default) =>
        plan.Token is null ? ThumbnailAsync(item, cancellationToken) : ServerPictureAsync(plan, item, preview: false, cancellationToken);

    /// <summary>
    /// The picture of the viewer of the review: this computer's file at <see cref="PreviewEdge"/>, MatPhoto's preview (its thumbnail when it has none, or is older
    /// than the preview); null for a video or a file that cannot be read.
    /// </summary>
    public static async Task<byte[]?> PreviewAsync(ImportPlan plan, ImportItem item, CancellationToken cancellationToken = default)
    {
        if (plan.Token is not null)
        {
            return await ServerPictureAsync(plan, item, preview: true, cancellationToken) ?? await ServerPictureAsync(plan, item, preview: false, cancellationToken);
        }

        if (item.Kind != MediaKind.Photo)
        {
            return null;
        }

        return await Task.Run(() =>
        {
            try
            {
                return ThumbnailService.Render(item.SourcePath, DevelopSettings.Default, PreviewEdge);
            }
            catch (Exception ex) when (ex is Imaging.ImageDecodeException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }, cancellationToken);
    }

    private static async Task<byte[]?> ServerPictureAsync(ImportPlan plan, ImportItem item, bool preview, CancellationToken cancellationToken)
    {
        if (!item.HasThumbnail || (preview && !plan.ServerEdits) || LibraryService.Session is not { Source: IServerImports server } session || session.Library.Id != plan.LibraryId)
        {
            return null;
        }

        var key = $"{plan.LibraryId:N}|{plan.Token}|{item.SourcePath}|{(preview ? "preview" : "thumb")}";
        if (Thumbnails.TryGetValue(key, out var cached))
        {
            return cached;
        }

        // the slot is taken and given back on the thread pool (as ThumbnailAsync)
        return await Task.Run(async () =>
        {
            await ServerPictureGate.WaitAsync(cancellationToken);
            try
            {
                var jpeg = await server.GetImportPictureAsync(plan.Token!, item.SourcePath, preview, cancellationToken);
                if (jpeg is not null && !preview)
                {
                    if (Thumbnails.Count >= MaxThumbnails)
                    {
                        Thumbnails.Clear();
                    }

                    Thumbnails[key] = jpeg;
                }

                return jpeg;
            }
            catch (Exception ex) when (ex is IOException or Platform.StorageException or HttpRequestException or ObjectDisposedException)
            {
                // MatPhoto away, or the library closed meanwhile: the tile keeps its icon
                return null;
            }
            finally
            {
                ServerPictureGate.Release();
            }
        }, cancellationToken);
    }

    /// <summary>The open library and its server's import; <paramref name="plan"/>: a review of it (one of another library is refused).</summary>
    private static (LibrarySession Session, IServerImports Server) ServerSession(ImportPlan? plan = null)
    {
        var session = LibraryService.RequireSession();
        LibraryService.BindTo(session);
        if (session.Source is not IServerImports server)
        {
            throw new BusinessException(T("Diese Bibliothek sortiert MatPhoto Desktop selbst ein.", "MatPhoto Desktop sorts this library itself."));
        }

        if (plan is not null && (plan.Token is null || (plan.LibraryId != Guid.Empty && plan.LibraryId != session.Library.Id)))
        {
            throw new BusinessException(T("Diese Prüfung gehört zu einer anderen Bibliothek.", "This review belongs to another library."));
        }

        return (session, server);
    }
}

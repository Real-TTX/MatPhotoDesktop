using System.Globalization;
using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Platform;
using MatPhoto.Core.Sources;

namespace MatPhoto.Core.Business;

/// <summary>What the open library is doing.</summary>
public enum LibraryState
{
    /// <summary>No library is open (none defined, or none chosen).</summary>
    None = 0,
    Opening = 1,
    Scanning = 2,
    Ready = 3,

    /// <summary>The place cannot be reached (NAS off, signed out): the index still shows what it knew.</summary>
    Offline = 4,
}

public sealed record LibraryStatus(LibraryState State, string Message, WorkProgress? Progress = null);

/// <summary>What a person enters for a library (the page Bibliothek). A password or token of null keeps the one that is saved.</summary>
public sealed record LibraryInput
{
    public Guid? Id { get; init; }

    public string Name { get; init; } = "";

    public LibraryKind Kind { get; init; }

    public string FolderPath { get; init; } = "";

    public string ShareAddress { get; init; } = "";

    public string UserName { get; init; } = "";

    public string? Password { get; init; }

    public string ServerUrl { get; init; } = "";

    public string RemoteLibraryId { get; init; } = "";

    public string AccountName { get; init; } = "";

    /// <summary>The device token of MatPhoto (from the sign-in in the browser).</summary>
    public string? Token { get; init; }

    public bool UsesYearFolders { get; init; } = true;

    public string AlbumDateFormat { get; init; } = "yyyy.MM.dd";
}

/// <summary>
/// The libraries of this computer and the one that is open. Opening a library connects to its place, brings the index up to date (scan) and then looks for
/// changes of other computers every few seconds (<see cref="AppSettings.WatchIntervalSeconds"/>) and scans the whole library again every 15 minutes.
/// The definitions travel through the MatCloud (without passwords and tokens).
/// </summary>
public static class LibraryService
{
    private static readonly TimeSpan FullScanInterval = TimeSpan.FromMinutes(15);
    private static readonly Lock Gate = new();
    private static LibrarySession? _session;
    private static volatile LibraryStatus _status = new(LibraryState.None, T("Keine Bibliothek geöffnet", "No library open"));

    /// <summary>Another library was opened or the open one was closed (any thread).</summary>
    public static event EventHandler? CurrentChanged;

    /// <summary>Photos, albums or collections of the open library changed (a scan, another computer, an import) (any thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>The list of libraries changed (saved, deleted, from the cloud) (any thread).</summary>
    public static event EventHandler? ListChanged;

    public static event EventHandler<LibraryStatus>? StatusChanged;

    public static LibraryStatus Status => _status;

    public static Library? Current => _session?.Library;

    /// <summary>Photos, albums and collections can be changed in the open library.</summary>
    public static bool CanWrite => _session?.Source.CanWrite == true;

    /// <summary>The folder of the open library on this computer (null for MatPhoto).</summary>
    public static string? CurrentRoot => _session?.Source.Root;

    public static IReadOnlyList<Library> List() => AppStore.LoadLibraries();

    public static Library? Find(Guid id) => AppStore.FindLibrary(id, out var isDeleted) is { } library && !isDeleted ? library : null;

    /// <summary>The libraries with what this computer knows of them (numbers of the open one, the last scan).</summary>
    public static IReadOnlyList<LibrarySummary> Summaries()
    {
        var current = _session;
        return [.. List().Select(library =>
        {
            if (current?.Library.Id == library.Id)
            {
                var lastScan = DateTimeOffset.TryParse(current.Store.GetState("last-scan"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var when) ? when : (DateTimeOffset?)null;
                return new LibrarySummary(library, current.Store.Count(PhotoScope.All), current.Store.Albums().Count(album => album.PhotoCount > 0), lastScan, true);
            }

            return new LibrarySummary(library, -1, -1, null, false);
        })];
    }

    // ---- Create, change, delete ------------------------------------------------------------------------------------

    public static Library Save(LibraryInput input)
    {
        AccessPolicy.EnsureConfigurationEditable();
        AccessPolicy.EnsureLibraryKindAllowed(input.Kind);
        var existing = input.Id is { } id ? Find(id) ?? throw new BusinessException(T("Diese Bibliothek gibt es nicht mehr.", "This library no longer exists.")) : null;
        var name = input.Name.Trim();
        if (name.Length == 0)
        {
            throw new BusinessException(T("Gib der Bibliothek einen Namen.", "Give the library a name."), nameof(LibraryInput.Name));
        }

        if (name.Length > 80)
        {
            throw new BusinessException(T("Der Name ist zu lang (höchstens 80 Zeichen).", "The name is too long (at most 80 characters)."), nameof(LibraryInput.Name));
        }

        if (List().Any(library => library.Id != existing?.Id && library.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException(F("Eine Bibliothek „{0}“ gibt es schon.", "There is already a library “{0}”.", name), nameof(LibraryInput.Name));
        }

        if (!Enum.IsDefined(input.Kind))
        {
            throw new BusinessException(T("Diese Art von Bibliothek gibt es nicht.", "This kind of library doesn’t exist."), nameof(LibraryInput.Kind));
        }

        if (existing is not null && existing.Kind != input.Kind)
        {
            throw new BusinessException(T("Die Art einer Bibliothek lässt sich nicht ändern. Lege eine neue an.", "The kind of a library can’t be changed. Create a new one."), nameof(LibraryInput.Kind));
        }

        var folder = input.FolderPath.Trim();
        var share = input.ShareAddress.Trim();
        var server = input.ServerUrl.Trim().TrimEnd('/');
        string? secret = null;
        switch (input.Kind)
        {
            case LibraryKind.Folder:
                if (!Path.IsPathFullyQualified(folder))
                {
                    throw new BusinessException(T("Wähle einen Ordner (ein vollständiger Pfad, z. B. D:\\Fotos oder \\\\nas\\fotos).", "Choose a folder (a full path, e.g. D:\\Photos or \\\\nas\\photos)."), nameof(LibraryInput.FolderPath));
                }

                if (!Directory.Exists(folder))
                {
                    throw new BusinessException(F("Den Ordner „{0}“ gibt es nicht oder er ist nicht erreichbar.", "The folder “{0}” doesn’t exist or can’t be reached.", folder), nameof(LibraryInput.FolderPath));
                }

                break;
            case LibraryKind.NetworkShare:
                if (NetworkShares.Parse(share) is null)
                {
                    throw new BusinessException(T("Gib die Freigabe als \\\\server\\freigabe\\ordner oder smb://server/freigabe/ordner an.", "Enter the share as \\\\server\\share\\folder or smb://server/share/folder."), nameof(LibraryInput.ShareAddress));
                }

                secret = input.Password;
                break;
            case LibraryKind.MatPhoto:
                if (!Uri.TryCreate(server, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                {
                    throw new BusinessException(T("Gib die Adresse von MatPhoto an (https://…).", "Enter the address of MatPhoto (https://…)."), nameof(LibraryInput.ServerUrl));
                }

                if (input.RemoteLibraryId.Trim().Length == 0)
                {
                    throw new BusinessException(T("Melde dich bei MatPhoto an und wähle eine Bibliothek.", "Sign in to MatPhoto and choose a library."), nameof(LibraryInput.RemoteLibraryId));
                }

                if (existing is null && string.IsNullOrEmpty(input.Token))
                {
                    throw new BusinessException(T("Melde dich zuerst bei MatPhoto an.", "Sign in to MatPhoto first."), nameof(LibraryInput.ServerUrl));
                }

                secret = input.Token;
                break;
        }

        if (!input.AlbumDateFormat.Contains("yyyy", StringComparison.Ordinal))
        {
            throw new BusinessException(T("Das Datum der Alben braucht das Jahr (yyyy), z. B. yyyy.MM.dd.", "The date of the albums needs the year (yyyy), e.g. yyyy.MM.dd."), nameof(LibraryInput.AlbumDateFormat));
        }

        try
        {
            _ = new DateOnly(2023, 11, 9).ToString(input.AlbumDateFormat, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            throw new BusinessException(T("Dieses Datumsformat gibt es nicht.", "This date format doesn’t exist."), nameof(LibraryInput.AlbumDateFormat));
        }

        var now = AppClock.Now;
        var library = new Library
        {
            Id = existing?.Id ?? Guid.NewGuid(),
            Name = name,
            Kind = input.Kind,
            FolderPath = input.Kind == LibraryKind.Folder ? folder : "",
            ShareAddress = input.Kind == LibraryKind.NetworkShare ? share : "",
            UserName = input.Kind == LibraryKind.NetworkShare ? input.UserName.Trim() : "",
            ServerUrl = input.Kind == LibraryKind.MatPhoto ? server : "",
            RemoteLibraryId = input.Kind == LibraryKind.MatPhoto ? input.RemoteLibraryId.Trim() : "",
            AccountName = input.Kind == LibraryKind.MatPhoto ? input.AccountName.Trim() : "",
            HasSecret = secret is not null ? secret.Length > 0 : existing?.HasSecret ?? false,
            UsesYearFolders = input.UsesYearFolders,
            AlbumDateFormat = input.AlbumDateFormat,
            CreateDate = existing?.CreateDate ?? now,
            UpdateDate = now,
        };

        var protectedSecret = secret is null ? null : secret.Length == 0 ? "" : TokenStore.Save(SecretAccount(library.Id), secret);
        AppStore.SaveLibrary(library, protectedSecret);
        ListChanged?.Invoke(null, EventArgs.Empty);
        CloudSyncService.Kick();
        return library;
    }

    /// <summary>Removes a library from this computer and the cloud. The photos and everything in the library's folder stay where they are.</summary>
    public static void Delete(Guid id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var library = Find(id) ?? throw new BusinessException(T("Diese Bibliothek gibt es nicht mehr.", "This library no longer exists."));
        if (_session?.Library.Id == id)
        {
            Close();
        }

        TokenStore.Delete(SecretAccount(id));
        AppStore.DeleteLibrary(id, AppClock.Now, keepTombstone: CloudSyncService.IsConnected);
        ForgetIndex(id);
        if (SettingsService.Get().CurrentLibraryId == library.Id)
        {
            SettingsService.Remember(settings => settings with { CurrentLibraryId = null });
        }

        ListChanged?.Invoke(null, EventArgs.Empty);
        CloudSyncService.Kick();
    }

    // ---- Open, scan, watch -----------------------------------------------------------------------------------------

    /// <summary>
    /// Opens a library (null: the one of last time, else the first) and starts the scan and the watching in the background. False when there is no library;
    /// a place that cannot be reached leaves the library open with what its index knows (<see cref="LibraryState.Offline"/>).
    /// </summary>
    public static async Task<bool> OpenAsync(Guid? id = null, CancellationToken cancellationToken = default)
    {
        var libraries = List();
        var wanted = id ?? SettingsService.Get().CurrentLibraryId;
        var library = libraries.FirstOrDefault(item => item.Id == wanted) ?? libraries.FirstOrDefault();
        if (library is null)
        {
            Close();
            return false;
        }

        AccessPolicy.EnsureLibraryKindAllowed(library.Kind);
        if (library.HasSecret)
        {
            await TokenStore.UnlockAsync(SecretAccount(library.Id)); // Linux: a closed keyring asks for its password first, and the window goes on meanwhile
        }

        if (Volatile.Read(ref _session) is { } open && open.Library == library)
        {
            return true;
        }

        Close();
        var isLocked = library.HasSecret && TokenStore.IsLocked(SecretAccount(library.Id)); // nobody opened it: whatever the server says, the password was not read
        var source = CreateSource(library);
        var session = new LibrarySession(library, source);
        LibrarySession? previous;
        lock (Gate)
        {
            previous = _session;
            _session = session;
        }

        // another opening came in between (the cloud on its thread, the window): the later one stays open, and the other one is closed, never left open unseen
        previous?.Dispose();

        SettingsService.Remember(settings => settings with { CurrentLibraryId = library.Id });
        SetStatusWhileOpen(session, () => new LibraryStatus(LibraryState.Opening, F("„{0}“ wird geöffnet …", "Opening “{0}” …", library.Name)));
        CurrentChanged?.Invoke(null, EventArgs.Empty);

        try
        {
            await source.OpenAsync(cancellationToken);
            await session.ReloadCollectionsAsync(cancellationToken);
            SetStatusWhileOpen(session, () => new LibraryStatus(LibraryState.Ready, Ready(session)));
        }
        catch (Exception) when (!IsOpen(session))
        {
            // closed (or another library opened) while it opened: the close told everything
        }
        catch (StorageException ex)
        {
            SetStatusWhileOpen(session, () => new LibraryStatus(LibraryState.Offline, isLocked ? KeyringLocked : ex.Message));
        }

        // an index of before that read the import folder as albums: the first scan lets them go at once (its photos wait under "Wartet auf dich" now)
        try
        {
            if (session.Source.Root is not null && IsOpen(session) && session.Store.HoldsImportsFolder())
            {
                session.ImportsLeftIndex = true;
                session.Store.WantScan();
            }
        }
        catch (LibraryClosedException)
        {
            // closed (or another library opened) while it opened
        }

        // the first scan is decided with what the index says now, at the opening: what happens after it (a change, an import) does not start another one
        FirstScan firstScan;
        lock (Gate)
        {
            if (!IsOpen(session))
            {
                return _session is not null;
            }

            firstScan = FirstScanOf(session);
        }

        RaiseChanged();
        _ = Task.Run(() => WatchAsync(session, firstScan), CancellationToken.None);
        return true;
    }

    /// <summary>Closes the open library (the index stays for the next time).</summary>
    public static void Close()
    {
        LibrarySession? session;
        var closed = new LibraryStatus(LibraryState.None, T("Keine Bibliothek geöffnet", "No library open"));
        lock (Gate)
        {
            session = _session;
            if (session is null)
            {
                return;
            }

            // from here on nothing of the closed library sets the status or reads its index under the gate (SetStatusWhileOpen)
            _session = null;
            _status = closed;
        }

        session.Dispose();
        StatusChanged?.Invoke(null, closed);
        CurrentChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Checks the whole library now (new, changed and removed files); a scan that runs already is waited for first.</summary>
    public static Task<ScanResult> ScanAsync(CancellationToken cancellationToken = default) => ScanAsync(onlyIfNeverScanned: false, cancellationToken);

    /// <summary>
    /// The scan; <paramref name="onlyIfNeverScanned"/>: the first scan of a library that was never read – skipped when another scan (Neu einlesen, the import)
    /// read it meanwhile, so the library is not read twice right after it was opened.
    /// </summary>
    private static async Task<ScanResult> ScanAsync(bool onlyIfNeverScanned, CancellationToken cancellationToken)
    {
        var session = RequireSession();

        // the close of the library ends the scan, also while it waits or connects again (a NAS that does not answer)
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Stopping);
        try
        {
            await session.ScanGate.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException) when (!IsOpen(session))
        {
            return ScanResult.None;
        }

        try
        {
            if (!IsOpen(session))
            {
                return ScanResult.None; // another library was opened meanwhile
            }

            if (onlyIfNeverScanned && session.Store.GetState("last-scan") is not null)
            {
                return ScanResult.None;
            }

            if (_status.State == LibraryState.Offline)
            {
                await session.Source.OpenAsync(linked.Token);
                await session.ReloadCollectionsAsync(linked.Token);
            }

            SetStatusWhileOpen(session, () => new LibraryStatus(LibraryState.Scanning, T("Bibliothek wird geprüft …", "Checking the library …")));
            var wanted = session.Store.ScanWanted;
            var progress = new ScanProgress(session);
            ScanResult result;
            try
            {
                result = await session.Source.ScanAsync(session.Store, progress, linked.Token);
            }
            finally
            {
                // before the scan's last status (Ready, Offline): no report of it comes after
                progress.End();
            }

            session.Store.ScanAnswered(wanted);

            // the thumbnails of older developments and pictures leave this computer's cache
            await Task.Run(() => ThumbnailService.TrimThumbnails(session), linked.Token);
            await session.ReloadCollectionsAsync(linked.Token);
            if (SetStatusWhileOpen(session, () => new LibraryStatus(LibraryState.Ready, Ready(session))))
            {
                RaiseChanged();
            }

            return result;
        }
        catch (Exception) when (!IsOpen(session))
        {
            return ScanResult.None; // closed (or another library opened) while it read
        }
        catch (StorageException ex)
        {
            SetStatusWhileOpen(session, () => new LibraryStatus(LibraryState.Offline, ex.Message));
            throw new BusinessException(ex.Message);
        }
        finally
        {
            session.ScanGate.Release();
        }
    }

    /// <summary>
    /// Looks into the journals of the other computers now (the watch loop does it every few seconds); true when something changed. When the index needs the whole
    /// library read again (<see cref="CatalogStore.ScanWanted"/>: a folder is not where the lines put it), it is read now.
    /// </summary>
    public static async Task<bool> PollAsync(CancellationToken cancellationToken = default)
    {
        var session = RequireSession();
        var changed = await session.Source.PollChangesAsync(session.Store, cancellationToken);
        if (session.Store.ScanWanted is not null)
        {
            await ScanAsync(cancellationToken);
            return true;
        }

        if (!changed)
        {
            return false;
        }

        await session.ReloadCollectionsAsync(cancellationToken);
        RaiseChanged();
        return true;
    }

    /// <summary>The first scan of a library that was opened (<see cref="FirstScanOf"/>).</summary>
    private enum FirstScan
    {
        None = 0,

        /// <summary>The index was never read: read it, unless another scan (Neu einlesen, an import, the caller of OpenAsync) read it first.</summary>
        IfNeverScanned = 1,

        /// <summary><see cref="AppSettings.ScanOnStart"/>, an older MatPhoto read the developments of the index, or the index wants the library read again.</summary>
        Full = 2,
    }

    /// <summary>The first scan as the opening finds the index (read under the gate: the index is open).</summary>
    private static FirstScan FirstScanOf(LibrarySession session) =>
        SettingsService.Get().ScanOnStart || session.Store.DevelopOutdated || session.Store.ScanWanted is not null ? FirstScan.Full
            : session.Store.GetState("last-scan") is null ? FirstScan.IfNeverScanned
            : FirstScan.None;

    /// <summary>
    /// The loop of an open library: the first scan (<paramref name="firstScan"/>, decided at the opening), then the journals of other computers, then a full scan
    /// now and then. It ends when the library is closed – also when the close comes while it reads.
    /// </summary>
    private static async Task WatchAsync(LibrarySession session, FirstScan firstScan)
    {
        Unbind(); // the watching of this library follows its own session, never work it was started from
        var lastFullScan = DateTimeOffset.MinValue;
        // the timer of rejected photos looks at the first round after the opening, then every RejectedTrashInterval
        var lastRejectedPass = long.MinValue / 2;
        var lastWaitingLook = Environment.TickCount64;
        try
        {
            if (firstScan != FirstScan.None)
            {
                await TryScanAsync(onlyIfNeverScanned: firstScan == FirstScan.IfNeverScanned);
            }

            await TryLookAtWaitingAsync();

            lastFullScan = AppClock.UtcNow;
            while (!session.Stopping.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, SettingsService.Get().WatchIntervalSeconds)), session.Stopping);
                if (session.RejectedTrashDue || Environment.TickCount64 - lastRejectedPass > (long)RejectedTrashInterval.TotalMilliseconds)
                {
                    await TryTrashRejectedAsync();
                }

                // what an iPhone put into the import folder meanwhile
                if (Environment.TickCount64 - lastWaitingLook > (long)WaitingInterval.TotalMilliseconds)
                {
                    await TryLookAtWaitingAsync();
                    lastWaitingLook = Environment.TickCount64;
                }

                if (AppClock.UtcNow - lastFullScan > FullScanInterval || _status.State == LibraryState.Offline || session.Store.ScanWanted is not null)
                {
                    await TryScanAsync();
                    lastFullScan = AppClock.UtcNow;
                    continue;
                }

                try
                {
                    if (await session.Source.PollChangesAsync(session.Store, session.Stopping))
                    {
                        await session.ReloadCollectionsAsync(session.Stopping);
                        RaiseChanged();
                    }
                }
                catch (StorageException ex) when (IsOpen(session))
                {
                    SetStatusWhileOpen(session, () => new LibraryStatus(LibraryState.Offline, ex.Message));
                }
                catch (IOException ex) when (IsOpen(session))
                {
                    Log.Warning($"Watching {session.Library.Id}: {ex.Message}");
                }
                catch (System.Data.Common.DbException ex) when (IsOpen(session))
                {
                    // the index could not take a change: watching goes on, and the next round reads the library again in full
                    Log.Warning($"Watching {session.Library.Id}: the index refused a change ({ex.Message}); reading the library again");
                    lastFullScan = DateTimeOffset.MinValue;
                }
                catch (Exception ex) when (IsOpen(session) && ex is not OperationCanceledException)
                {
                    // anything else: written down, and watching goes on – a library that stopped being watched never came back by itself
                    Log.Error($"Watching {session.Library.Id}: a look into the journals failed", ex);
                }
            }
        }
        catch (Exception) when (!IsOpen(session))
        {
            // closed, also while it looked (its index closed under it)
        }
        catch (Exception ex)
        {
            Log.Error($"Watching {session.Library.Id} stopped", ex);
        }

        async Task TryLookAtWaitingAsync()
        {
            try
            {
                await ImportService.ReadWaitingAsync(session, session.Stopping);
            }
            catch (Exception ex) when (IsOpen(session) && ex is not OperationCanceledException)
            {
                Log.Error($"Watching {session.Library.Id}: a look at the import folder failed", ex);
            }
        }

        async Task TryScanAsync(bool onlyIfNeverScanned = false)
        {
            try
            {
                if (IsOpen(session))
                {
                    await ScanAsync(onlyIfNeverScanned, session.Stopping);
                }
            }
            catch (BusinessException)
            {
                // offline: the status says it
            }
            catch (Exception ex) when (IsOpen(session) && ex is not OperationCanceledException)
            {
                // written down, and watching goes on: the next round scans again
                Log.Error($"Watching {session.Library.Id}: a scan failed", ex);
            }
        }

        // the timer of "Abgelehnte nach … Tagen in den Papierkorb" (a folder library; MatPhoto's server does its own)
        async Task TryTrashRejectedAsync()
        {
            lastRejectedPass = Environment.TickCount64;
            session.RejectedTrashDue = false;
            try
            {
                if (IsOpen(session) && _status.State != LibraryState.Offline)
                {
                    await TrashService.TrashOutdatedRejectedAsync(session, session.Stopping);
                }
            }
            catch (BusinessException ex)
            {
                Log.Warning($"Watching {session.Library.Id}: rejected photos not trashed ({ex.Message})");
            }
            catch (Exception ex) when (IsOpen(session) && ex is not OperationCanceledException)
            {
                Log.Error($"Watching {session.Library.Id}: the trash of rejected photos failed", ex);
            }
        }
    }

    // ---- Abgelehnt -------------------------------------------------------------------------------------------------

    /// <summary>How often the computer that has a folder library open looks for rejected photos whose time is up (and at once after the setting changed).</summary>
    internal static readonly TimeSpan RejectedTrashInterval = TimeSpan.FromMinutes(10);

    /// <summary>How often the open library looks at what waits in the import folder (<see cref="ImportService.WaitingCount"/>).</summary>
    internal static readonly TimeSpan WaitingInterval = TimeSpan.FromMinutes(1);

    /// <summary>
    /// "Abgelehnte nach … Tagen in den Papierkorb" of a library as the form shows it: of the open library as its source has it (MatPhoto's own, shown only); of a
    /// folder library that is not open from its manifest when the folder can be reached; else null (a share that is not connected, MatPhoto not open).
    /// </summary>
    public static async Task<RejectedTrash?> RejectedTrashOfAsync(Guid libraryId, CancellationToken cancellationToken = default)
    {
        var locked = AccessPolicy.IsConfigurationLocked;
        if (Session is { } session && session.Library.Id == libraryId)
        {
            try
            {
                var setting = await session.Source.ReadRejectedTrashAsync(cancellationToken);
                return setting with { CanChange = setting.CanChange && !locked };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or StorageException or InvalidOperationException)
            {
                return null;
            }
        }

        if (Find(libraryId) is not { Kind: LibraryKind.Folder } library)
        {
            return null;
        }

        return await Task.Run(() =>
        {
            if (!Directory.Exists(library.FolderPath))
            {
                return null;
            }

            var manifest = LibraryFiles.ReadManifest(library.FolderPath);
            return manifest is { FormatVersion: > LibraryLayout.FormatVersion }
                ? new RejectedTrash(manifest.RejectedTrashDays, IsSetInMatPhoto: false, CanChange: false)
                : new RejectedTrash(manifest?.RejectedTrashDays ?? 0, IsSetInMatPhoto: false, CanChange: !locked);
        }, cancellationToken);
    }

    /// <summary>
    /// Changes "Abgelehnte nach … Tagen in den Papierkorb" of a library (0 off, 7, 30, 90): in the manifest of a folder library – the open one, or one whose folder
    /// can be reached –, so every computer trashes alike; the open library looks at once. MatPhoto's is set in MatPhoto.
    /// </summary>
    public static async Task SetRejectedTrashDaysAsync(Guid libraryId, int days, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        if (!RejectedTrash.Choices.Contains(days))
        {
            throw new BusinessException(T("Wähle aus: nie, nach 7, 30 oder 90 Tagen.", "Choose: never, after 7, 30 or 90 days."), "RejectedTrashDays");
        }

        if (Session is { } session && session.Library.Id == libraryId)
        {
            session.EnsureWritable();
            await session.Source.WriteRejectedTrashDaysAsync(days, cancellationToken);
            session.RejectedTrashDue = true;
            return;
        }

        var library = Find(libraryId) ?? throw new BusinessException(T("Diese Bibliothek gibt es nicht mehr.", "This library no longer exists."));
        if (library.Kind == LibraryKind.MatPhoto)
        {
            throw new BusinessException(T("Das stellst du in MatPhoto ein (Verwaltung › Speicher › die Bibliothek).", "You set this in MatPhoto (Administration › Storage › the library)."), "RejectedTrashDays");
        }

        if (library.Kind != LibraryKind.Folder || !Directory.Exists(library.FolderPath))
        {
            throw new BusinessException(T("Die Bibliothek ist gerade nicht erreichbar. Öffne sie, dann lässt sich das ändern.", "The library can’t be reached right now. Open it, then this can be changed."), "RejectedTrashDays");
        }

        try
        {
            await Task.Run(() => FolderSource.WriteRejectedTrashDays(library.FolderPath, library, days), cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BusinessException(T("Die Bibliothek kann nur gelesen werden.", "The library is read only."), "RejectedTrashDays");
        }
    }

    // ---- MatPhoto --------------------------------------------------------------------------------------------------

    /// <summary>
    /// The page of a library in MatPhoto's web UI ("In MatPhoto öffnen"): its albums, <c>/Albums?storage=&lt;id&gt;</c> (MatPhoto's Pages/Albums/Index – a library
    /// of the app API is a storage of MatPhoto, its id the storage's). Null for a library that is not in MatPhoto, has no valid address or while the
    /// policy DisableMatPhoto is on.
    /// </summary>
    public static string? WebUrl(Library library) => library.Kind == LibraryKind.MatPhoto ? MatPhotoWebUrl(library.ServerUrl, library.RemoteLibraryId) : null;

    /// <summary>
    /// The page of a library in MatPhoto's web UI from what the form has: the address typed and the library chosen (none chosen yet: every album of the server,
    /// <c>/Albums</c>). Null while the address is no http(s) address or the policy DisableMatPhoto is on.
    /// </summary>
    public static string? MatPhotoWebUrl(string serverUrl, string? remoteLibraryId)
    {
        if (MatPhotoWebBase(serverUrl) is not { } server)
        {
            return null;
        }

        var library = remoteLibraryId?.Trim() ?? "";
        return library.Length == 0 ? server + "/Albums" : server + "/Albums?storage=" + Uri.EscapeDataString(library);
    }

    /// <summary>The address of MatPhoto's web UI without a slash at its end (MatPhoto's pages lie under the address the app API is reached at); null: none.</summary>
    internal static string? MatPhotoWebBase(string serverUrl)
    {
        var server = serverUrl.Trim().TrimEnd('/');
        return AccessPolicy.IsLibraryKindAllowed(LibraryKind.MatPhoto) && Uri.TryCreate(server, UriKind.Absolute, out var uri) && uri.Scheme is ("http" or "https")
            && uri.Query.Length == 0 && uri.Fragment.Length == 0 ? server : null;
    }

    /// <summary>Starts the sign-in at a MatPhoto server: the person confirms the code in the browser.</summary>
    public static async Task<MatPhotoDeviceStart> StartMatPhotoSignInAsync(string serverUrl, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureLibraryKindAllowed(LibraryKind.MatPhoto);
        var url = serverUrl.Trim().TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new BusinessException(T("Gib die Adresse von MatPhoto an (https://…).", "Enter the address of MatPhoto (https://…)."), nameof(LibraryInput.ServerUrl));
        }

        using var client = MatPhotoClient.Create(url, null);
        try
        {
            return await client.StartDeviceSignInAsync($"{AppInfo.AboutName} auf {AppInfo.MachineName}", cancellationToken);
        }
        catch (StorageException ex)
        {
            throw new BusinessException(ex.Message, nameof(LibraryInput.ServerUrl));
        }
    }

    /// <summary>Waits until the person confirmed the code (or it expired) and returns the token and the account.</summary>
    public static async Task<MatPhotoDeviceToken> WaitForMatPhotoSignInAsync(string serverUrl, MatPhotoDeviceStart start, CancellationToken cancellationToken = default)
    {
        using var client = MatPhotoClient.Create(serverUrl.Trim().TrimEnd('/'), null);
        var until = AppClock.UtcNow.AddSeconds(Math.Max(30, start.ExpiresIn));
        while (AppClock.UtcNow < until)
        {
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(start.Interval, 1, 10)), cancellationToken);
            try
            {
                if (await client.PollDeviceSignInAsync(start.DeviceCode, cancellationToken) is { } token)
                {
                    return token;
                }
            }
            catch (StorageException ex)
            {
                throw new BusinessException(ex.Message);
            }
            catch (HttpRequestException)
            {
                // a short break of the network: ask again
            }
        }

        throw new BusinessException(T("Die Anmeldung ist abgelaufen. Bitte noch einmal.", "The sign-in has expired. Please try again."));
    }

    /// <summary>The libraries the account may see on the MatPhoto server.</summary>
    public static async Task<IReadOnlyList<MatPhotoLibraryDto>> ListMatPhotoLibrariesAsync(string serverUrl, string token, CancellationToken cancellationToken = default)
    {
        using var client = MatPhotoClient.Create(serverUrl.Trim().TrimEnd('/'), token);
        try
        {
            return await client.GetLibrariesAsync(cancellationToken);
        }
        catch (StorageException ex)
        {
            throw new BusinessException(ex.Message);
        }
    }

    // ---- For the other services and the cloud ----------------------------------------------------------------------

    /// <summary>
    /// The library of the work under way (<see cref="BindTo"/>): two libraries have the same ids in their indexes, so work that took ids, paths or albums from one
    /// library and asked for the open one later would change the photos of another library opened meanwhile – the titles and keywords the AI wrote after an
    /// import into the library opened while it described. Inside bound work <see cref="RequireSession"/> and <see cref="Session"/> answer the bound library only
    /// while it is the open one: once another opens, the work ends (<see cref="LibraryClosedException"/>, <see cref="Session"/> null).
    /// </summary>
    private static readonly AsyncLocal<LibrarySession?> BoundSession = new();

    internal static LibrarySession RequireSession()
    {
        if (BoundSession.Value is { } bound)
        {
            return IsOpen(bound) ? bound : throw new LibraryClosedException();
        }

        return _session ?? throw new BusinessException(T("Es ist keine Bibliothek geöffnet.", "No library is open."));
    }

    internal static LibrarySession? Session => BoundSession.Value is { } bound ? IsOpen(bound) ? bound : null : _session;

    /// <summary>
    /// Binds the rest of the calling async method – and everything it calls, awaits and starts – to <paramref name="session"/> (see <see cref="BoundSession"/>).
    /// Call it only inside an async method: its end gives the caller back what it had.
    /// </summary>
    internal static void BindTo(LibrarySession session) => BoundSession.Value = session;

    /// <summary>Work on the photos of <paramref name="session"/> is done: its answer is for the views of that library only, not of another one opened meanwhile.</summary>
    internal static void EnsureOpen(LibrarySession session)
    {
        if (!IsOpen(session))
        {
            throw new LibraryClosedException();
        }
    }

    /// <summary>Ends the binding for the rest of the calling async method: a worker of every library (the watching, the faces, the sync) started from bound work.</summary>
    internal static void Unbind() => BoundSession.Value = null;

    /// <summary>
    /// Runs work on photos chosen in <paramref name="library"/> (ids of the grid, the text of a field) in that library only: when another library is open now, or
    /// opens while the work runs, it ends with a <see cref="LibraryClosedException"/> and changes nothing of the other one.
    /// </summary>
    public static async Task RunInAsync(Guid library, Func<Task> work)
    {
        if (Volatile.Read(ref _session) is not { } session || session.Library.Id != library)
        {
            throw new LibraryClosedException();
        }

        BindTo(session);
        await work();
    }

    /// <summary>Tells the views that photos changed (after a change of this computer).</summary>
    internal static void RaiseChanged()
    {
        Changed?.Invoke(null, EventArgs.Empty);
        FaceService.Wake();
    }

    /// <summary>A library from the cloud (newer than the one here): saved without touching the secret of this computer.</summary>
    internal static void ApplyRemote(Library library)
    {
        var existing = AppStore.FindLibrary(library.Id, out _);
        AppStore.SaveLibrary(library with { HasSecret = existing?.HasSecret ?? false }, null, SyncState.Synced);
        ListChanged?.Invoke(null, EventArgs.Empty);
        if (_session?.Library.Id == library.Id)
        {
            _ = OpenAsync(library.Id);
        }
    }

    internal static void ApplyRemoteDelete(Guid id)
    {
        if (_session?.Library.Id == id)
        {
            Close();
        }

        TokenStore.Delete(SecretAccount(id));
        AppStore.DeleteLibrary(id, AppClock.Now, keepTombstone: false);
        ForgetIndex(id);
        ListChanged?.Invoke(null, EventArgs.Empty);
    }

    private static IPhotoSource CreateSource(Library library)
    {
        var secret = library.HasSecret ? TokenStore.Read(SecretAccount(library.Id), AppStore.ReadProtectedSecret(library.Id)) : null;
        var settings = SettingsService.Get();
        return library.Kind == LibraryKind.MatPhoto
            ? new MatPhotoSource(library, secret)
            : new FolderSource(library, SettingsService.DeviceId(), AppInfo.MachineName, settings.ShareThumbnails, secret);
    }

    private static string Ready(LibrarySession session)
    {
        var count = session.Store.Count(PhotoScope.All);
        return count == 1 ? T("1 Foto", "1 photo") : F("{0} Fotos", "{0} photos", Format.Count(count));
    }

    private static void ForgetIndex(Guid id)
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            var directory = AppPaths.LibraryDirectory(id);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Index of {id} could not be removed: {ex.Message}");
        }
    }

    private static string SecretAccount(Guid id) => $"library:{id:N}";

    private static string KeyringLocked => T("Schlüsselbund gesperrt – zum Entsperren die App neu starten", "Keyring locked – restart the app to unlock it");

    /// <summary>The library of this session is still the open one (it was not closed, and no other one was opened).</summary>
    private static bool IsOpen(LibrarySession session) => ReferenceEquals(Volatile.Read(ref _session), session);

    /// <summary>
    /// Sets the status of <paramref name="session"/> while it is the open library, else nothing (false): work that ends after a close or the opening of another library
    /// never overwrites their status. The status is made under the gate, which <see cref="Close"/> takes before it closes the index, so it may read the index.
    /// </summary>
    private static bool SetStatusWhileOpen(LibrarySession session, Func<LibraryStatus> status)
    {
        LibraryStatus next;
        lock (Gate)
        {
            if (!IsOpen(session))
            {
                return false;
            }

            next = status();
            _status = next;
        }

        StatusChanged?.Invoke(null, next);
        return true;
    }

    /// <summary>
    /// The progress of a scan in the status. It is reported on the thread of the scan – not posted like <see cref="Progress{T}"/>, whose report could come after the
    /// scan set its last status and say "Scanning" again over Ready or Offline (the copy of a development then asked a MatPhoto that cannot be reached). After
    /// <see cref="End"/> nothing is reported.
    /// </summary>
    private sealed class ScanProgress(LibrarySession session) : IProgress<WorkProgress>
    {
        private readonly Lock _gate = new();
        private bool _ended;

        public void Report(WorkProgress value)
        {
            lock (_gate)
            {
                if (!_ended)
                {
                    SetStatusWhileOpen(session, () => new LibraryStatus(LibraryState.Scanning,
                        value.Total > 0 ? F("{0} von {1} Fotos gelesen", "{0} of {1} photos read", Format.Count(value.Done), Format.Count(value.Total)) : T("Bibliothek wird geprüft …", "Checking the library …"), value));
                }
            }
        }

        public void End()
        {
            lock (_gate)
            {
                _ended = true;
            }
        }
    }
}

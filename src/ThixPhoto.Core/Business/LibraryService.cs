using System.Globalization;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Platform;
using ThixPhoto.Core.Sources;

namespace ThixPhoto.Core.Business;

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
/// The definitions travel through the ThixCloud (without passwords and tokens).
/// </summary>
public static class LibraryService
{
    private static readonly TimeSpan FullScanInterval = TimeSpan.FromMinutes(15);
    private static readonly Lock Gate = new();
    private static readonly SemaphoreSlim ScanGate = new(1, 1);
    private static LibrarySession? _session;
    private static LibraryStatus _status = new(LibraryState.None, "Keine Bibliothek geöffnet");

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
        var existing = input.Id is { } id ? Find(id) ?? throw new BusinessException("Diese Bibliothek gibt es nicht mehr.") : null;
        var name = input.Name.Trim();
        if (name.Length == 0)
        {
            throw new BusinessException("Gib der Bibliothek einen Namen.", nameof(LibraryInput.Name));
        }

        if (name.Length > 80)
        {
            throw new BusinessException("Der Name ist zu lang (höchstens 80 Zeichen).", nameof(LibraryInput.Name));
        }

        if (List().Any(library => library.Id != existing?.Id && library.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException($"Eine Bibliothek „{name}“ gibt es schon.", nameof(LibraryInput.Name));
        }

        if (!Enum.IsDefined(input.Kind))
        {
            throw new BusinessException("Diese Art von Bibliothek gibt es nicht.", nameof(LibraryInput.Kind));
        }

        if (existing is not null && existing.Kind != input.Kind)
        {
            throw new BusinessException("Die Art einer Bibliothek lässt sich nicht ändern. Lege eine neue an.", nameof(LibraryInput.Kind));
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
                    throw new BusinessException("Wähle einen Ordner (ein vollständiger Pfad, z. B. D:\\Fotos oder \\\\nas\\fotos).", nameof(LibraryInput.FolderPath));
                }

                if (!Directory.Exists(folder))
                {
                    throw new BusinessException($"Den Ordner „{folder}“ gibt es nicht oder er ist nicht erreichbar.", nameof(LibraryInput.FolderPath));
                }

                break;
            case LibraryKind.NetworkShare:
                if (NetworkShares.Parse(share) is null)
                {
                    throw new BusinessException("Gib die Freigabe als \\\\server\\freigabe\\ordner oder smb://server/freigabe/ordner an.", nameof(LibraryInput.ShareAddress));
                }

                secret = input.Password;
                break;
            case LibraryKind.MatPhoto:
                if (!Uri.TryCreate(server, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                {
                    throw new BusinessException("Gib die Adresse von MatPhoto an (https://…).", nameof(LibraryInput.ServerUrl));
                }

                if (input.RemoteLibraryId.Trim().Length == 0)
                {
                    throw new BusinessException("Melde dich bei MatPhoto an und wähle eine Bibliothek.", nameof(LibraryInput.RemoteLibraryId));
                }

                if (existing is null && string.IsNullOrEmpty(input.Token))
                {
                    throw new BusinessException("Melde dich zuerst bei MatPhoto an.", nameof(LibraryInput.ServerUrl));
                }

                secret = input.Token;
                break;
        }

        if (!input.AlbumDateFormat.Contains("yyyy", StringComparison.Ordinal))
        {
            throw new BusinessException("Das Datum der Alben braucht das Jahr (yyyy), z. B. yyyy.MM.dd.", nameof(LibraryInput.AlbumDateFormat));
        }

        try
        {
            _ = new DateOnly(2023, 11, 9).ToString(input.AlbumDateFormat, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            throw new BusinessException("Dieses Datumsformat gibt es nicht.", nameof(LibraryInput.AlbumDateFormat));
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
        var library = Find(id) ?? throw new BusinessException("Diese Bibliothek gibt es nicht mehr.");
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
        if (_session?.Library.Id == library.Id && _session.Library == library)
        {
            return true;
        }

        Close();
        var source = CreateSource(library);
        var session = new LibrarySession(library, source);
        lock (Gate)
        {
            _session = session;
        }

        SettingsService.Remember(settings => settings with { CurrentLibraryId = library.Id });
        SetStatus(new LibraryStatus(LibraryState.Opening, $"„{library.Name}“ wird geöffnet …"));
        CurrentChanged?.Invoke(null, EventArgs.Empty);

        try
        {
            await source.OpenAsync(cancellationToken);
            await session.ReloadCollectionsAsync(cancellationToken);
            SetStatus(new LibraryStatus(LibraryState.Ready, Ready(session)));
        }
        catch (StorageException ex)
        {
            SetStatus(new LibraryStatus(LibraryState.Offline, ex.Message));
        }

        Changed?.Invoke(null, EventArgs.Empty);
        _ = Task.Run(() => WatchAsync(session), CancellationToken.None);
        return true;
    }

    /// <summary>Closes the open library (the index stays for the next time).</summary>
    public static void Close()
    {
        LibrarySession? session;
        lock (Gate)
        {
            session = _session;
            _session = null;
        }

        if (session is null)
        {
            return;
        }

        session.Dispose();
        SetStatus(new LibraryStatus(LibraryState.None, "Keine Bibliothek geöffnet"));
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
        await ScanGate.WaitAsync(cancellationToken);
        try
        {
            if (!ReferenceEquals(_session, session))
            {
                return ScanResult.None; // another library was opened meanwhile
            }

            if (onlyIfNeverScanned && session.Store.GetState("last-scan") is not null)
            {
                return ScanResult.None;
            }

            if (_status.State == LibraryState.Offline)
            {
                await session.Source.OpenAsync(cancellationToken);
                await session.ReloadCollectionsAsync(cancellationToken);
            }

            var progress = new Progress<WorkProgress>(step => SetStatus(new LibraryStatus(LibraryState.Scanning,
                step.Total > 0 ? $"{Format.Count(step.Done)} von {Format.Count(step.Total)} Fotos gelesen" : "Bibliothek wird geprüft …", step)));
            SetStatus(new LibraryStatus(LibraryState.Scanning, "Bibliothek wird geprüft …"));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Stopping);
            var wanted = session.Store.ScanWanted;
            var result = await session.Source.ScanAsync(session.Store, progress, linked.Token);
            session.Store.ScanAnswered(wanted);

            // the thumbnails of older developments and pictures leave this computer's cache
            await Task.Run(() => ThumbnailService.TrimThumbnails(session), linked.Token);
            await session.ReloadCollectionsAsync(linked.Token);
            if (ReferenceEquals(_session, session))
            {
                SetStatus(new LibraryStatus(LibraryState.Ready, Ready(session)));
                Changed?.Invoke(null, EventArgs.Empty);
            }

            return result;
        }
        catch (StorageException ex)
        {
            SetStatus(new LibraryStatus(LibraryState.Offline, ex.Message));
            throw new BusinessException(ex.Message);
        }
        catch (OperationCanceledException) when (session.Stopping.IsCancellationRequested)
        {
            return ScanResult.None;
        }
        finally
        {
            ScanGate.Release();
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
        Changed?.Invoke(null, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// The loop of an open library: the first scan (also without <see cref="AppSettings.ScanOnStart"/> when the index was never read or an older ThixPhoto read
    /// its developments), then the journals of other computers, then a full scan now and then.
    /// </summary>
    private static async Task WatchAsync(LibrarySession session)
    {
        var lastFullScan = DateTimeOffset.MinValue;
        try
        {
            var developOutdated = session.Store.DevelopOutdated;
            if (SettingsService.Get().ScanOnStart || developOutdated || session.Store.GetState("last-scan") is null)
            {
                await TryScanAsync(onlyIfNeverScanned: !SettingsService.Get().ScanOnStart && !developOutdated);
            }

            lastFullScan = AppClock.UtcNow;
            while (!session.Stopping.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, SettingsService.Get().WatchIntervalSeconds)), session.Stopping);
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
                        Changed?.Invoke(null, EventArgs.Empty);
                    }
                }
                catch (StorageException ex)
                {
                    SetStatus(new LibraryStatus(LibraryState.Offline, ex.Message));
                }
                catch (IOException ex)
                {
                    Log.Warning($"Watching {session.Library.Id}: {ex.Message}");
                }
                catch (System.Data.Common.DbException ex)
                {
                    // the index could not take a change: watching goes on, and the next round reads the library again in full
                    Log.Warning($"Watching {session.Library.Id}: the index refused a change ({ex.Message}); reading the library again");
                    lastFullScan = DateTimeOffset.MinValue;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // closed
        }
        catch (Exception ex) when (ex is ObjectDisposedException)
        {
            // closed while it looked
        }

        async Task TryScanAsync(bool onlyIfNeverScanned = false)
        {
            try
            {
                if (ReferenceEquals(_session, session))
                {
                    await ScanAsync(onlyIfNeverScanned, session.Stopping);
                }
            }
            catch (BusinessException)
            {
                // offline: the status says it
            }
        }
    }

    // ---- MatPhoto --------------------------------------------------------------------------------------------------

    /// <summary>Starts the sign-in at a MatPhoto server: the person confirms the code in the browser.</summary>
    public static async Task<MatPhotoDeviceStart> StartMatPhotoSignInAsync(string serverUrl, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureLibraryKindAllowed(LibraryKind.MatPhoto);
        var url = serverUrl.Trim().TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new BusinessException("Gib die Adresse von MatPhoto an (https://…).", nameof(LibraryInput.ServerUrl));
        }

        using var client = MatPhotoClient.Create(url, null);
        try
        {
            return await client.StartDeviceSignInAsync($"ThixPhoto auf {AppInfo.MachineName}", cancellationToken);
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

        throw new BusinessException("Die Anmeldung ist abgelaufen. Bitte noch einmal.");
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

    internal static LibrarySession RequireSession() => _session ?? throw new BusinessException("Es ist keine Bibliothek geöffnet.");

    internal static LibrarySession? Session => _session;

    /// <summary>Tells the views that photos changed (after a change of this computer).</summary>
    internal static void RaiseChanged() => Changed?.Invoke(null, EventArgs.Empty);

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
        return count == 1 ? "1 Foto" : $"{Format.Count(count)} Fotos";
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

    private static void SetStatus(LibraryStatus status)
    {
        _status = status;
        StatusChanged?.Invoke(null, status);
    }
}

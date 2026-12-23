using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Sources;

namespace MatPhoto.Core.Business;

/// <summary>The library that is open: its definition, where its photos are (the source), its index on this computer and its collections.</summary>
internal sealed class LibrarySession : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _stopping;
    private readonly Lock _collectionsGate = new();
    private readonly SemaphoreSlim _marksGate = new(1, 1);
    private readonly List<AlbumStep> _steps = [];
    private IReadOnlyList<PhotoCollection> _collections = [];
    private long _collectionsVersion;
    private volatile bool _rejectedTrashDue;

    public LibrarySession(Library library, IPhotoSource source)
    {
        Library = library;
        Source = source;
        Store = new CatalogStore(Path.Combine(AppPaths.LibraryDirectory(library.Id), "index.db"));
        _stopping = _stop.Token;
    }

    public Library Library { get; }

    public IPhotoSource Source { get; }

    public CatalogStore Store { get; }

    /// <summary>Cancelled when the library is closed; it stays readable after the close (work that ends then still asks it).</summary>
    public CancellationToken Stopping => _stopping;

    /// <summary>The timer of rejected photos looks at once (its setting changed): the watch loop takes it at its next round.</summary>
    public bool RejectedTrashDue { get => _rejectedTrashDue; set => _rejectedTrashDue = value; }

    /// <summary>
    /// At the opening the index still held the import folder as albums (an index of a MatPhoto before it, <see cref="CatalogStore.HoldsImportsFolder"/>): the
    /// first scan lets them go at once, and the import page says once where those photos are now.
    /// </summary>
    public bool ImportsLeftIndex { get; set; }

    /// <summary>The photos and videos that waited in the import folder when it was looked at last (<see cref="ImportService.WaitingCount"/>).</summary>
    public int WaitingCount { get; set; }

    /// <summary>One scan of this library after the other (Neu einlesen, the watch loop, an import). Per library: a scan of a closed one never holds up the next.</summary>
    public SemaphoreSlim ScanGate { get; } = new(1, 1);

    public IReadOnlyList<PhotoCollection> Collections => Volatile.Read(ref _collections);

    /// <summary>
    /// Reads the collections of the library again (after a scan or a change of another computer). A change made here while it read wins: what was read before
    /// it is older than what this computer just wrote.
    /// </summary>
    public async Task ReloadCollectionsAsync(CancellationToken cancellationToken)
    {
        var version = Volatile.Read(ref _collectionsVersion);
        var collections = await Source.LoadCollectionsAsync(cancellationToken);
        lock (_collectionsGate)
        {
            if (_collectionsVersion == version)
            {
                _collections = collections;
            }
        }
    }

    public void SetCollections(IReadOnlyList<PhotoCollection> collections)
    {
        lock (_collectionsGate)
        {
            _collections = collections;
            _collectionsVersion++;
        }
    }

    /// <summary>So many changes of albums can be taken back, one after the other.</summary>
    private const int StepsKept = 20;

    /// <summary>The last change of albums made here that can be taken back ("Rückgängig"); they end with the session.</summary>
    public AlbumStep? LastStep
    {
        get
        {
            lock (_steps)
            {
                return _steps.LastOrDefault();
            }
        }
    }

    public AlbumStep KeepStep(AlbumStep step)
    {
        lock (_steps)
        {
            _steps.Add(step);
            if (_steps.Count > StepsKept)
            {
                _steps.RemoveAt(0);
            }
        }

        return step;
    }

    /// <summary>Takes a step to undo it; false when it was taken already (a second click) or is of another library.</summary>
    public bool TakeStep(AlbumStep step)
    {
        lock (_steps)
        {
            var index = _steps.FindIndex(known => ReferenceEquals(known, step));
            if (index >= 0)
            {
                _steps.RemoveAt(index);
            }

            return index >= 0;
        }
    }

    /// <summary>
    /// Runs one change of marks or development after the other: each reads what the one before wrote (three quick keys – 3, P, 9 – must give three stars,
    /// a heart and blue, not only the last of them).
    /// </summary>
    public async Task<T> ChangeOneByOneAsync<T>(Func<Task<T>> change, CancellationToken cancellationToken)
    {
        await _marksGate.WaitAsync(cancellationToken);
        try
        {
            return await change();
        }
        finally
        {
            _marksGate.Release();
        }
    }

    /// <summary>
    /// The photos a change starts from, as the index has them – a photo whose sidecar could not be read when it was indexed (<see cref="PhotoRecord.SidecarUnread"/>)
    /// is read first, so the change starts from what its file says and never writes the marks the index could not know over it. One that still cannot be read
    /// stops the change (an <see cref="IOException"/> with a German message).
    /// </summary>
    public async Task<List<PhotoRecord>> FindToChangeAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken)
    {
        var photos = Store.FindMany(ids);
        var unread = photos.Where(photo => photo.SidecarUnread).ToList();
        if (unread.Count == 0)
        {
            return photos;
        }

        // the next scan reads their time (and them) again
        var read = new List<(long Id, PhotoMarks Marks, DevelopSettings Develop, long SidecarModified)>();
        foreach (var photo in unread)
        {
            var sidecar = await Source.ReadMarksAsync(photo, cancellationToken);
            read.Add((photo.Id, sidecar.Marks, sidecar.Develop, CatalogStore.SidecarUnread));
        }

        Store.UpdateReadAgain(read);
        return Store.FindMany(ids);
    }

    /// <summary>Changes are allowed (checked by every service before it writes).</summary>
    public void EnsureWritable() => AccessPolicy.EnsureLibraryWritable(Source.CanWrite, Library.Name);

    public void Dispose()
    {
        _stop.Cancel();
        Source.Dispose();
        Store.Dispose();
        _stop.Dispose();
    }
}

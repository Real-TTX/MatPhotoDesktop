using MatPhoto.Core.Faces;
using MatPhoto.Core.Imaging;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Business;

/// <summary>
/// The recognition of faces in the background, on this computer (like MatPhoto's <c>FaceWorker</c>): after a scan, an import or a change from another computer
/// it brings the faces of the index in line with the face regions of the sidecars (always – the names Lightroom, digiKam, MatPhoto or another computer wrote show
/// without the recognition), and – while it is switched on (<see cref="AppSettings.FacesEnabled"/>) and its models are there – looks for the faces of the
/// photos it has not looked at (newest first, the photo upright and undeveloped, <see cref="FaceEngine.PictureEdge"/> pixels), groups the new faces into people
/// (<see cref="FaceGrouping"/>) and writes the names of the faces it put to a named person into their sidecars. The features of the faces stay in the index of
/// this computer; nothing of them goes into the library.
/// </summary>
public static class FaceService
{
    private const int Batch = 8;

    private static readonly Lock Gate = new();
    private static Task? _worker;
    private static bool _wanted;
    private static IFaceAnalyzer? _engine;

    /// <summary>The faces or people of the open library changed (the page Personen and the info panel read them again).</summary>
    public static event EventHandler? PeopleChanged;

    /// <summary>The look at the photos went on (the settings show how far it is).</summary>
    public static event EventHandler? Progressed;

    /// <summary>Stands in for <see cref="FaceEngine"/> in the tests (and the snapshots): a finder of faces without models.</summary>
    internal static IFaceAnalyzer? AnalyzerForTests { get; set; }

    /// <summary>The faces of a photo in the tests (in place of decoding it and asking the analyzer).</summary>
    internal static Func<PhotoRecord, IReadOnlyList<FoundFace>>? FindForTests { get; set; }

    /// <summary>The recognition is switched on (and not forbidden by the AI policy).</summary>
    public static bool IsEnabled => SettingsService.Get().FacesEnabled && !AccessPolicy.IsAiDisabled;

    /// <summary>It can look for faces on this computer: switched on, the models there and ONNX Runtime running.</summary>
    public static bool CanRecognize => IsEnabled && Analyzer() is { IsAvailable: true };

    /// <summary>The models are on this computer.</summary>
    public static bool ModelsThere => AnalyzerForTests is not null || FaceModels.AreThere;

    /// <summary>
    /// Switches the recognition on (downloading its models first, when they are missing) or off. Off keeps what was found; <paramref name="forget"/> also
    /// removes the faces and people the recognition found in the open library (the names in the sidecars stay).
    /// </summary>
    public static async Task SetEnabledAsync(bool enabled, IProgress<WorkProgress>? progress = null, bool forget = false, CancellationToken cancellationToken = default)
    {
        if (enabled)
        {
            AccessPolicy.EnsureAiAllowed();
            if (!ModelsThere)
            {
                await FaceModels.DownloadAsync(progress, cancellationToken);
            }

            lock (Gate)
            {
                _engine = null; // made again with the models
            }

            if (Analyzer() is not { IsAvailable: true })
            {
                throw new BusinessException(T("Die Gesichtserkennung läuft auf diesem Computer nicht (ONNX Runtime fehlt – auf einem Mac mit Intel-Prozessor gibt es sie nicht).", "Face recognition doesn’t run on this computer (ONNX Runtime is missing – there is none for a Mac with an Intel processor)."));
            }
        }

        SettingsService.Update(settings => settings with { FacesEnabled = enabled });
        if (!enabled && forget && LibraryService.Session is { } session)
        {
            session.Store.ForgetFaces();
            PeopleChanged?.Invoke(null, EventArgs.Empty);
        }

        Wake();
    }

    /// <summary>How far the recognition is in the open library.</summary>
    public static FaceStatus Status()
    {
        var numbers = LibraryService.Session?.Store.FaceNumbers() ?? (0, 0, 0, 0, 0);
        return new FaceStatus(IsEnabled, CanRecognize, numbers.Photos, numbers.Looked, numbers.Faces, numbers.People, numbers.Named);
    }

    /// <summary>Looks at once (the library changed: a scan, an import, another computer).</summary>
    public static void Wake()
    {
        lock (Gate)
        {
            _wanted = true;
            _worker ??= Task.Run(RunAsync);
        }
    }

    internal static void RaisePeopleChanged() => PeopleChanged?.Invoke(null, EventArgs.Empty);

    /// <summary>Waits until the background has nothing left to do (tests).</summary>
    internal static async Task WaitForBackgroundAsync()
    {
        while (true)
        {
            Task? worker;
            lock (Gate)
            {
                worker = _worker;
            }

            if (worker is null)
            {
                return;
            }

            await worker.ConfigureAwait(false);
        }
    }

    /// <summary>Forgets the engine (tests switch the stand-in).</summary>
    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _engine = null;
        }
    }

    private static IFaceAnalyzer? Analyzer()
    {
        if (AnalyzerForTests is { } fake)
        {
            return fake;
        }

        lock (Gate)
        {
            if (_engine is null && FaceModels.AreThere)
            {
                _engine = new FaceEngine(FaceModels.Folder);
            }

            return _engine;
        }
    }

    private static async Task RunAsync()
    {
        LibraryService.Unbind(); // a worker of every library: started from the work of one, it never stays with it
        while (true)
        {
            lock (Gate)
            {
                if (!_wanted)
                {
                    _worker = null;
                    return;
                }

                _wanted = false;
            }

            if (LibraryService.Session is not { } session)
            {
                continue;
            }

            try
            {
                await CycleAsync(session);
            }
            catch (LibraryClosedException)
            {
                // the library was closed meanwhile: the next one wakes it again
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // a share away for a moment, a file another program holds: the next change wakes it again
                Log.Warning($"Faces: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private static async Task CycleAsync(LibrarySession session)
    {
        LibraryService.BindTo(session);
        var token = session.Stopping;
        if (ApplyRegions(session))
        {
            PeopleChanged?.Invoke(null, EventArgs.Empty);
        }

        if (!CanRecognize || session.Source.Root is null)
        {
            return;
        }

        var analyzer = Analyzer()!;
        while (!token.IsCancellationRequested && ReferenceEquals(LibraryService.Session, session) && IsEnabled)
        {
            var photos = session.Store.PhotosToLook(Batch);
            if (photos.Count == 0)
            {
                break;
            }

            foreach (var photo in photos)
            {
                IReadOnlyList<FoundFace> found = [];
                var failed = false;
                try
                {
                    var path = FindForTests is null ? await session.Source.GetOriginalAsync(photo, token) : "";
                    found = FindForTests is { } find ? find(photo) : await Task.Run(() =>
                    {
                        using var picture = ImageDecoder.Decode(path, FaceEngine.PictureEdge);
                        return analyzer.Analyze(picture);
                    }, token);
                }
                catch (Exception ex) when (ex is ImageDecodeException or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    Log.Warning($"Faces: {photo.Path} could not be looked at ({ex.Message})");
                    failed = true;
                }

                session.Store.SaveLook(photo, found, failed);
            }

            await GroupAsync(session, token);
            Progressed?.Invoke(null, EventArgs.Empty);
            PeopleChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>Brings the faces in line with the regions of the sidecars that changed; true when there were any.</summary>
    internal static bool ApplyRegions(LibrarySession session)
    {
        var changed = session.Store.RegionsToApply();
        foreach (var (photoId, regions) in changed)
        {
            session.Store.ApplyRegions(photoId, regions);
        }

        return changed.Count > 0;
    }

    /// <summary>Groups the faces not grouped yet and names the faces that went to a named person in their sidecars.</summary>
    private static async Task GroupAsync(LibrarySession session, CancellationToken token)
    {
        var (all, pending, rejected) = session.Store.GroupingInput();
        if (pending.Count == 0)
        {
            return;
        }

        var changes = await Task.Run(() => FaceGrouping.Group(all, pending, rejected), token);
        var photos = session.Store.ApplyGrouping(changes, pending);
        if (photos.Count > 0 && session.Source.CanWrite)
        {
            await PeopleService.WriteRegionsAsync(session, photos, token);
        }
    }
}

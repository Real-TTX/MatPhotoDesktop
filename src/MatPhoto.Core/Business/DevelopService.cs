using SkiaSharp;
using MatPhoto.Core.Imaging;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Business;

/// <summary>A developed preview and its histogram.</summary>
public sealed record DevelopResult(SKBitmap Image, Histogram Histogram);

/// <summary>
/// The development of a photo as the photo view reads it (<see cref="DevelopService.ReadAsync"/>). <see cref="Doubt"/>: why the library could not confirm it now
/// (German, for the view) – what the index (or MatPhoto's older reading) has stands in, which may lack values (Lightroom's texture, split toning, noise
/// reduction), so no preset is made of it; null: the library confirmed it.
/// </summary>
public sealed record DevelopReading(DevelopSettings Settings, string? Doubt)
{
    public bool IsConfirmed => Doubt is null;
}

/// <summary>
/// The development of photos (Entwickeln): non-destructive – the settings go into the photo's XMP sidecar (Lightroom's names for the tone, MatPhoto's for
/// crop and turn), the file itself is never changed. Presets, copy and paste of settings, turning from the grid.
/// </summary>
public static class DevelopService
{
    /// <summary>Whether the library confirmed the development it answered (<see cref="ReadCurrentAsync"/>).</summary>
    private enum Confirmation
    {
        Confirmed = 0,

        /// <summary>A MatPhoto library that cannot be reached now: the index stands in.</summary>
        Offline = 1,

        /// <summary>MatPhoto could not read the photo's development (<c>developRead</c> false): its older reading stands in.</summary>
        Unread = 2,
    }

    /// <summary>The development of a photo as the index has it (see <see cref="GetAsync"/> for the one the library has).</summary>
    public static DevelopSettings Get(long id) => LibraryService.Session?.Store.DevelopOf(id) ?? DevelopSettings.Default;

    /// <summary>
    /// The development of a photo as the library has it (the exports): the index's – or, while the index still holds what an older MatPhoto read
    /// (<see cref="Infrastructure.CatalogStore.DevelopOutdated"/>, until the first scan read every sidecar again) or the photo's sidecar could not be read
    /// (<see cref="PhotoRecord.SidecarUnread"/>), the one of the photo's sidecar, so a change made from it keeps Lightroom's texture, split toning and noise
    /// reduction. A MatPhoto library is asked for the photo first (the index takes its answer): the index may still hold a reading the server has replaced since
    /// (its update read the sidecars again); a MatPhoto older than that call, or one that cannot be reached now, leaves the index's. "Entwicklung kopieren" reads
    /// with <see cref="GetToCopyAsync"/>, the photo view with <see cref="ReadAsync"/>.
    /// </summary>
    public static async Task<DevelopSettings> GetAsync(long id, CancellationToken cancellationToken = default) =>
        (await ReadCurrentAsync(id, cancellationToken)).Settings;

    /// <summary>
    /// "Entwicklung kopieren": the development as the library has it (<see cref="GetAsync"/>) – only one the library confirmed. A <see cref="BusinessException"/>
    /// when a MatPhoto library cannot be reached now or MatPhoto cannot read the photo's development (its answer is an older reading that may lack Lightroom's
    /// values, and a paste of it would write 0 over them); an error of the place when the read fails. A MatPhoto older than the call for one photo, and one that
    /// does not tell whether it read the development, leave it to the index, as before.
    /// </summary>
    public static async Task<DevelopSettings> GetToCopyAsync(long id, CancellationToken cancellationToken = default)
    {
        var (settings, confirmation) = await ReadCurrentAsync(id, cancellationToken);
        return confirmation switch
        {
            Confirmation.Offline => throw new BusinessException(T("MatPhoto ist gerade nicht erreichbar – Kopieren geht, sobald die Verbindung wieder steht.", "MatPhoto can’t be reached right now – copying works again once the connection is back.")),
            Confirmation.Unread => throw new BusinessException(
                T("Die Entwicklung dieses Fotos kann MatPhoto gerade nicht lesen – Kopieren geht, sobald MatPhoto sie wieder gelesen hat.",
                    "MatPhoto can’t read the development of this photo right now – copying works again once MatPhoto has read it.")),
            _ => settings,
        };
    }

    /// <summary>
    /// The photo view: the development as the library has it (<see cref="GetAsync"/>) – and when the library cannot confirm it now (a MatPhoto library that
    /// cannot be reached, MatPhoto cannot read the photo's development, the read fails), what the index has, with the reason
    /// (<see cref="DevelopReading.Doubt"/>): the view opens the photo anyway, but makes no preset of it until a later read confirms it.
    /// </summary>
    public static async Task<DevelopReading> ReadAsync(long id, CancellationToken cancellationToken = default)
    {
        try
        {
            var (settings, confirmation) = await ReadCurrentAsync(id, cancellationToken);
            return new DevelopReading(settings, confirmation switch
            {
                Confirmation.Offline => T("MatPhoto ist gerade nicht erreichbar – die Entwicklung kann unvollständig sein.", "MatPhoto can’t be reached right now – the development may be incomplete."),
                Confirmation.Unread => T("MatPhoto kann die Entwicklung dieses Fotos gerade nicht lesen – sie kann unvollständig sein.", "MatPhoto can’t read the development of this photo right now – it may be incomplete."),
                _ => null,
            });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Platform.StorageException)
        {
            Infrastructure.Log.Warning($"Development of photo {id}: {exception.Message}");
            return new DevelopReading(Get(id), F("Die Entwicklung konnte nicht gelesen werden ({0}) – sie kann unvollständig sein.", "The development could not be read ({0}) – it may be incomplete.", exception.Message));
        }
    }

    /// <summary>The development the library has (<see cref="GetAsync"/>) and whether it confirmed it.</summary>
    private static async Task<(DevelopSettings Settings, Confirmation Confirmation)> ReadCurrentAsync(long id, CancellationToken cancellationToken)
    {
        if (LibraryService.Session is not { } session || session.Store.Find(id) is not { } photo)
        {
            return (DevelopSettings.Default, Confirmation.Confirmed);
        }

        if (session.Source.Root is null)
        {
            // not while the server cannot be reached: the photo view would wait for it
            if (LibraryService.Status.State == LibraryState.Offline)
            {
                return (session.Store.DevelopOf(photo.Id), Confirmation.Offline);
            }

            // its answer counts (the index takes it where the photo still is: it may have moved or left meanwhile)
            if (await session.Source.RefreshAsync(session.Store, photo, cancellationToken) is { } answer)
            {
                if (answer.IsIndexed && session.Store.Find(id) is { } refreshed && refreshed != photo)
                {
                    LibraryService.RaiseChanged();
                }

                return (answer.Develop, answer.IsDevelopRead ? Confirmation.Confirmed : Confirmation.Unread);
            }
        }

        return (await CurrentAsync(session, photo, cancellationToken), Confirmation.Confirmed);
    }

    /// <summary>
    /// Saves the settings of one photo (after the sliders stopped). <paramref name="from"/>: the settings the view started from (what it last saved) – then only
    /// what the view changed goes onto the development the library has now, and what the view did not know of it stays (MatPhoto's answer told the index more
    /// than the view showed); a MatPhoto that keeps no development of the photo gets the settings as the view shows them (<see cref="DevelopEdit.Shown"/>).
    /// Without it the settings are taken as they are.
    /// </summary>
    public static Task SaveAsync(long id, DevelopSettings settings, DevelopSettings? from = null, CancellationToken cancellationToken = default) =>
        from is null
            ? ChangeAsync([id], _ => settings, cancellationToken)
            : ChangeAsync([id], current => current.With(Validate(settings).ChangesFrom(Validate(from))), Validate(settings), cancellationToken);

    public static Task ResetAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default) =>
        ChangeAsync(ids, _ => DevelopSettings.Default, cancellationToken);

    /// <summary>Pastes the tone of copied settings onto photos (their crop and turn stay).</summary>
    public static Task PasteAsync(IReadOnlyCollection<long> ids, DevelopSettings copied, CancellationToken cancellationToken = default) =>
        ChangeAsync(ids, settings => settings.WithToneOf(copied), cancellationToken);

    public static Task ApplyPresetAsync(IReadOnlyCollection<long> ids, Guid presetId, CancellationToken cancellationToken = default)
    {
        var preset = PresetService.FindDevelop(presetId) ?? throw new BusinessException(T("Diese Vorgabe gibt es nicht mehr.", "This preset no longer exists."));
        return PasteAsync(ids, preset.Settings, cancellationToken);
    }

    /// <summary>Turns photos by quarter turns as they are seen (positive: to the right); a crop stays on the same part of the photo.</summary>
    public static Task RotateAsync(IReadOnlyCollection<long> ids, int quarterTurns, CancellationToken cancellationToken = default) =>
        ChangeAsync(ids, settings => settings.Turned(quarterTurns), cancellationToken);

    /// <summary>
    /// Changes the development of photos: written into the library (sidecars, MatPhoto), then into the index – as the library stored it. A MatPhoto that did not
    /// keep what was changed (a version that does not know a tool yet) is a <see cref="BusinessException"/>; the index then says what MatPhoto has.
    /// </summary>
    public static Task ChangeAsync(IReadOnlyCollection<long> ids, Func<DevelopSettings, DevelopSettings> change, CancellationToken cancellationToken = default) =>
        ChangeAsync(ids, change, shown: null, cancellationToken);

    /// <summary>The change; <paramref name="shown"/>: the whole development the photo view shows after it (one photo), see <see cref="DevelopEdit.Shown"/>.</summary>
    private static async Task ChangeAsync(IReadOnlyCollection<long> ids, Func<DevelopSettings, DevelopSettings> change, DevelopSettings? shown,
        CancellationToken cancellationToken)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var incomplete = false;
        var changed = await session.ChangeOneByOneAsync(async () =>
        {
            var photos = await session.FindToChangeAsync(ids, cancellationToken);
            var changes = new List<(PhotoRecord Photo, PhotoMarks Marks, DevelopEdit? Develop)>();
            foreach (var photo in photos)
            {
                if (photo.Kind == MediaKind.Video)
                {
                    continue;
                }

                var current = await CurrentAsync(session, photo, cancellationToken);
                var next = Validate(change(current));
                if (next != current)
                {
                    changes.Add((photo, photo.Marks, new DevelopEdit(current, next, shown)));
                }
            }

            if (changes.Count == 0)
            {
                return false;
            }

            var written = await session.Source.WriteMarksAsync(changes, cancellationToken);
            session.Store.UpdateMarks(written);
            var sent = changes.ToDictionary(item => item.Photo.Id, item => item.Develop!);
            incomplete = written.Any(item => sent.TryGetValue(item.Id, out var develop) && !Keeps(item.Develop, develop));
            return true;
        }, cancellationToken);
        if (changed)
        {
            LibraryService.RaiseChanged();
        }

        if (incomplete)
        {
            throw new BusinessException(T("MatPhoto hat die Entwicklung nicht vollständig gespeichert – diese MatPhoto-Version kennt noch nicht jedes Werkzeug "
                + "(Verstärken, Struktur, Himmel, Farbstimmung …). Bitte MatPhoto aktualisieren.",
                "MatPhoto did not save the whole development – this version of MatPhoto doesn’t know every tool yet "
                + "(Enhance, Texture, Sky, Color grading …). Please update MatPhoto."));
        }
    }

    /// <summary>Develops the photo with these settings at the size of the develop view (from the photo as it is, kept in memory).</summary>
    public static async Task<DevelopResult> RenderAsync(PhotoRecord photo, DevelopSettings settings, CancellationToken cancellationToken = default)
    {
        var original = await ThumbnailService.GetBaseAsync(photo, cancellationToken);
        return await Task.Run(() =>
        {
            SKBitmap image;
            lock (original)
            {
                image = DevelopEngine.Render(original, Validate(settings));
            }

            return new DevelopResult(image, DevelopEngine.ComputeHistogram(image));
        }, cancellationToken);
    }

    /// <summary>The photo developed at its full size (zooming to 100 % and more), from the original.</summary>
    public static async Task<DevelopResult> RenderFullAsync(PhotoRecord photo, DevelopSettings settings, CancellationToken cancellationToken = default)
    {
        var original = await ThumbnailService.GetFullAsync(photo, cancellationToken);
        return await Task.Run(() =>
        {
            SKBitmap image;
            lock (original)
            {
                // newer settings or another photo stop it between its passes
                image = DevelopEngine.Render(original, Validate(settings), cancellationToken);
            }

            return new DevelopResult(image, DevelopEngine.ComputeHistogram(image));
        }, cancellationToken);
    }

    /// <summary>
    /// Whether the development a library stored keeps a change: putting what the change made on it again changes nothing that develops – compared as MatPhoto
    /// stores it, which keeps no development that develops nothing (it answers none for a split toning hue without its colour, a straightening of a thousandth
    /// of a degree or a colour noise reduction of 25), and leaving alone what the library has beyond the change.
    /// </summary>
    private static bool Keeps(DevelopSettings stored, DevelopEdit change)
    {
        static DevelopSettings Kept(DevelopSettings settings) => settings.IsDefault ? DevelopSettings.Default : settings;
        var valid = Validate(stored);
        return Kept(valid) == Kept(Validate(valid.With(change.To.ChangesFrom(change.From))));
    }

    /// <summary>
    /// The development the library has: the index's, or – in a folder library – the sidecar's while the index holds what an older MatPhoto read or the sidecar
    /// could not be read when the photo was indexed.
    /// </summary>
    private static async Task<DevelopSettings> CurrentAsync(LibrarySession session, PhotoRecord photo, CancellationToken cancellationToken)
    {
        if ((!session.Store.DevelopOutdated && !photo.SidecarUnread) || session.Source.Root is null)
        {
            return session.Store.DevelopOf(photo.Id);
        }

        var read = await session.Source.ReadMarksAsync(photo, cancellationToken);
        return Validate(read.Develop);
    }

    /// <summary>
    /// The settings within their ranges (a broken sidecar, a value of a newer program) and rounded as the sidecar and MatPhoto keep them: the sliders whole
    /// numbers, the exposure in hundredths, the straightening and the crop to five decimals – so the index says what the file says.
    /// </summary>
    public static DevelopSettings Validate(DevelopSettings settings)
    {
        static double Clamp(double value, double min, double max) => double.IsFinite(value) ? Math.Clamp(value, min, max) : 0;
        var left = Math.Round(Clamp(settings.CropLeft, 0, 0.99), 5);
        var top = Math.Round(Clamp(settings.CropTop, 0, 0.99), 5);
        return settings with
        {
            Exposure = Math.Round(Clamp(settings.Exposure, -5, 5), 2),
            Contrast = Math.Round(Clamp(settings.Contrast, -100, 100)),
            Highlights = Math.Round(Clamp(settings.Highlights, -100, 100)),
            Shadows = Math.Round(Clamp(settings.Shadows, -100, 100)),
            Whites = Math.Round(Clamp(settings.Whites, -100, 100)),
            Blacks = Math.Round(Clamp(settings.Blacks, -100, 100)),
            Temperature = Math.Round(Clamp(settings.Temperature, -100, 100)),
            Tint = Math.Round(Clamp(settings.Tint, -100, 100)),
            Vibrance = Math.Round(Clamp(settings.Vibrance, -100, 100)),
            Saturation = Math.Round(Clamp(settings.Saturation, -100, 100)),
            Clarity = Math.Round(Clamp(settings.Clarity, -100, 100)),
            Dehaze = Math.Round(Clamp(settings.Dehaze, -100, 100)),
            Sharpness = Math.Round(Clamp(settings.Sharpness, 0, 150)),
            Vignette = Math.Round(Clamp(settings.Vignette, -100, 100)),
            Enhance = Math.Round(Clamp(settings.Enhance, 0, 100)),
            Texture = Math.Round(Clamp(settings.Texture, -100, 100)),
            Sky = Math.Round(Clamp(settings.Sky, 0, 100)),
            GoldenHour = Math.Round(Clamp(settings.GoldenHour, 0, 100)),
            Foliage = Math.Round(Clamp(settings.Foliage, 0, 100)),
            Glow = Math.Round(Clamp(settings.Glow, 0, 100)),
            ShadowHue = Math.Round(Clamp(settings.ShadowHue, 0, 360)),
            ShadowSaturation = Math.Round(Clamp(settings.ShadowSaturation, 0, 100)),
            HighlightHue = Math.Round(Clamp(settings.HighlightHue, 0, 360)),
            HighlightSaturation = Math.Round(Clamp(settings.HighlightSaturation, 0, 100)),
            ToningBalance = Math.Round(Clamp(settings.ToningBalance, -100, 100)),
            Grain = Math.Round(Clamp(settings.Grain, 0, 100)),
            NoiseReduction = Math.Round(Clamp(settings.NoiseReduction, 0, 100)),
            ColorNoiseReduction = Math.Round(Clamp(settings.ColorNoiseReduction, 0, 100)),
            Rotation = ((settings.Rotation % 4) + 4) % 4,
            Angle = Math.Round(Clamp(settings.Angle, -45, 45), 5),
            CropLeft = left,
            CropTop = top,
            CropRight = Math.Round(Clamp(settings.CropRight, left + 0.01, 1), 5),
            CropBottom = Math.Round(Clamp(settings.CropBottom, top + 0.01, 1), 5),
        };
    }
}

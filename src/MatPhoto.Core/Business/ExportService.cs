using System.Globalization;
using ImageMagick;
using MatPhoto.Core.Imaging;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Business;

/// <summary>
/// Exports photos developed into a folder (JPEG, PNG or WebP, a size, a quality, names from a pattern, a watermark). The date, the camera and the place of
/// the original go along into a JPEG.
/// </summary>
public static class ExportService
{
    /// <param name="videoMode">What the videos become (null: the preset's <see cref="ExportPreset.VideoMode"/>).</param>
    public static async Task<ExportResult> ExportAsync(IReadOnlyCollection<long> ids, ExportPreset preset, string folder, IProgress<WorkProgress>? progress = null,
        CancellationToken cancellationToken = default, VideoExportMode? videoMode = null)
    {
        var session = LibraryService.RequireSession();
        LibraryService.BindTo(session);
        if (!Path.IsPathFullyQualified(folder))
        {
            throw new BusinessException(T("Wähle einen Ordner für den Export.", "Choose a folder for the export."), "Folder");
        }

        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BusinessException(F("In den Ordner „{0}“ kann nicht geschrieben werden.", "The folder “{0}” can’t be written to.", folder), "Folder");
        }

        var photos = session.Store.FindMany(ids).OrderBy(photo => photo.TakenDate).ToList();
        if (photos.Count == 0)
        {
            throw new BusinessException(T("Wähle Fotos oder Videos für den Export.", "Choose photos or videos for the export."));
        }

        var errors = new List<string>();
        var exported = 0;
        var videos = 0;
        for (var index = 0; index < photos.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var photo = photos[index];
            progress?.Report(new WorkProgress(index, photos.Count, photo.FileName));
            if (photo.Kind == MediaKind.Video)
            {
                try
                {
                    await VideoService.ExportAsync(photo, videoMode ?? preset.VideoMode, folder, FileNameOf(preset, photo, index + 1, photos.Count), cancellationToken);
                    exported++;
                    videos++;
                }
                catch (Exception ex) when (ex is BusinessException or IOException or UnauthorizedAccessException or Platform.StorageException or Video.VideoDecodeException)
                {
                    errors.Add($"{photo.FileName}: {ex.Message}");
                }

                continue;
            }

            try
            {
                var original = await session.Source.GetOriginalAsync(photo, cancellationToken);
                var develop = await DevelopService.GetAsync(photo.Id, cancellationToken);
                var name = FileNameOf(preset, photo, index + 1, photos.Count);
                var target = Sources.FolderSource.UniquePath(Path.Combine(folder, name + preset.Extension));
                var bytes = await Task.Run(() => Render(original, develop, preset), cancellationToken);
                await File.WriteAllBytesAsync(target, bytes, cancellationToken);
                exported++;
            }
            catch (Exception ex) when (ex is ImageDecodeException or IOException or UnauthorizedAccessException or Platform.StorageException or MagickException)
            {
                errors.Add($"{photo.FileName}: {ex.Message}");
            }
        }

        progress?.Report(new WorkProgress(photos.Count, photos.Count, ""));
        SettingsService.Remember(settings => settings with { ExportFolder = folder, ExportPresetId = preset.Id });
        return new ExportResult(exported, errors.Count, folder, errors) { Videos = videos };
    }

    /// <summary>
    /// Kopie im Album speichern: the photo as developed, at its full size, as a JPEG beside the original in its album ("IMG_2047 (bearbeitet).jpg") – a new photo of
    /// the library (with the date, camera and place of the original, and its stars, colour, keywords, title, description, author and copyright; not its flag) for
    /// programs that do not read the development. The original and its development stay.
    /// </summary>
    public static async Task<PhotoRecord> SaveCopyAsync(long id, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        LibraryService.BindTo(session);
        session.EnsureWritable();
        var photo = CatalogService.Find(id) ?? throw new BusinessException(T("Das Foto gibt es nicht mehr.", "The photo no longer exists."));
        if (photo.Kind != MediaKind.Photo)
        {
            throw new BusinessException(T("Von einem Video speichert MatPhoto keine Kopie.", "MatPhoto doesn’t save a copy of a video."));
        }

        var original = await session.Source.GetOriginalAsync(photo, cancellationToken);
        var develop = await DevelopService.GetAsync(id, cancellationToken);
        var preset = new ExportPreset { Format = ExportFormat.Jpeg, Quality = 92, LongEdge = 0 };
        var bytes = await Task.Run(() => Render(original, develop, preset), cancellationToken);
        var folder = Path.Combine(LinuxFiles.TemporaryFolder("matphoto-copy"), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(photo.FileName)} (bearbeitet).jpg");
        try
        {
            await File.WriteAllBytesAsync(file, bytes, cancellationToken);
            var path = (await session.Source.ImportFileAsync(session.Store, file, photo.AlbumPath, move: true, keepDuplicate: true, cancellationToken)).Path;
            LibraryService.RaiseChanged();
            var copy = session.Store.FindByPath(path) ?? throw new BusinessException(T("Die Kopie ist gespeichert, aber noch nicht im Verzeichnis – lies die Bibliothek neu ein.", "The copy is saved but not in the index yet – rescan the library."));

            // the copy is found like the original (stars, keywords, title …); a favourite or a rejected photo stays one photo
            await CatalogService.ChangeMarksAsync([copy.Id], _ => photo.Marks with { Flag = PhotoFlag.None }, cancellationToken);
            return session.Store.Find(copy.Id) ?? copy;
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the system cleans its temporary folder
            }
        }
    }

    /// <summary>The name of an exported file without its extension (the placeholders of <see cref="ExportPreset.FileNamePattern"/>).</summary>
    public static string FileNameOf(ExportPreset preset, PhotoRecord photo, int number, int total)
    {
        var digits = Math.Max(3, total.ToString(CultureInfo.InvariantCulture).Length);
        var name = preset.FileNamePattern
            .Replace("{name}", Path.GetFileNameWithoutExtension(photo.FileName), StringComparison.OrdinalIgnoreCase)
            .Replace("{album}", Files.LibraryLayout.NameOf(photo.AlbumPath), StringComparison.OrdinalIgnoreCase)
            .Replace("{date}", photo.TakenDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{n}", number.ToString(new string('0', digits), CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
        name = Files.AlbumNames.Clean(name);
        return name.Length == 0 ? Path.GetFileNameWithoutExtension(photo.FileName) : name;
    }

    /// <summary>The photo developed as <paramref name="preset"/> says (also the photo of an order for MatPixel).</summary>
    internal static byte[] Render(string original, DevelopSettings develop, ExportPreset preset)
    {
        using var decoded = ImageDecoder.Decode(original, 0);
        var developed = develop.IsDefault ? decoded.Copy() : DevelopEngine.Render(decoded, develop);
        using var fitted = ImageDecoder.Fit(developed, preset.LongEdge);
        ImageEncoder.DrawWatermark(fitted, preset.Watermark);
        var bytes = ImageEncoder.Encode(fitted, preset.Format, preset.Quality);
        return preset.Format == ExportFormat.Jpeg ? WithMetadata(bytes, original) : bytes;
    }

    /// <summary>The EXIF of the original (date, camera, lens, place) in the exported JPEG; upright, without the camera's small preview.</summary>
    private static byte[] WithMetadata(byte[] jpeg, string original)
    {
        if (!MagickSupport.IsAvailable)
        {
            return jpeg;
        }

        try
        {
            using var source = new MagickImage();
            source.Ping(original);
            var exif = source.GetExifProfile();
            if (exif is null)
            {
                return jpeg;
            }

            exif.SetValue(ExifTag.Orientation, (ushort)1);
            exif.RemoveThumbnail();
            exif.SetValue(ExifTag.Software, $"{AppInfo.ProductName} {AppInfo.Version}");

            // writing the JPEG with ImageMagick would encode it again: the profile goes into the bytes of Skia instead
            return InsertExif(jpeg, exif.ToByteArray()) ?? jpeg;
        }
        catch (MagickException)
        {
            return jpeg;
        }
    }

    /// <summary>Puts an EXIF segment (APP1) right after the start of a JPEG.</summary>
    internal static byte[]? InsertExif(byte[] jpeg, byte[]? exif)
    {
        if (exif is null || exif.Length == 0 || exif.Length > 65000 || jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            return null;
        }

        var header = "Exif\0\0"u8.ToArray();
        var payload = exif.AsSpan().StartsWith(header) ? exif : [.. header, .. exif];
        var length = payload.Length + 2;
        using var output = new MemoryStream(jpeg.Length + length + 4);
        output.Write(jpeg, 0, 2);
        output.WriteByte(0xFF);
        output.WriteByte(0xE1);
        output.WriteByte((byte)(length >> 8));
        output.WriteByte((byte)(length & 0xFF));
        output.Write(payload);
        output.Write(jpeg, 2, jpeg.Length - 2);
        return output.ToArray();
    }
}

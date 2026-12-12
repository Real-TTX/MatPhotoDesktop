using ImageMagick;
using SkiaSharp;
using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Business;

/// <summary>
/// A small library of drawn sample photos (landscapes in five albums, with EXIF dates, cameras and places, some marked and developed) for the snapshots of
/// the app, the self test and the tests. Drawn, not photographed: nothing of anybody's real life.
/// </summary>
public static class SamplePhotos
{
    private sealed record Scene(string Album, string Name, DateTime Taken, SKColor SkyTop, SKColor SkyBottom, SKColor Land, bool Water, bool Portrait,
        string Camera, double? Latitude = null, double? Longitude = null);

    private static readonly Scene[] Scenes =
    [
        new("2024/2024.07.14 Sommer am See", "IMG_2041.JPG", new(2024, 7, 14, 10, 12, 5), new(0x2B, 0x7B, 0xD8), new(0xA8, 0xD8, 0xF0), new(0x3E, 0x7D, 0x3A), true, false, "Canon EOS R6", 53.55, 10.0),
        new("2024/2024.07.14 Sommer am See", "IMG_2047.JPG", new(2024, 7, 14, 12, 40, 31), new(0x1F, 0x6F, 0xD0), new(0xB8, 0xE0, 0xF6), new(0x4A, 0x8A, 0x3C), true, false, "Canon EOS R6", 53.55, 10.0),
        new("2024/2024.07.14 Sommer am See", "IMG_2052.JPG", new(2024, 7, 14, 16, 5, 12), new(0x3A, 0x86, 0xD8), new(0xF0, 0xD8, 0xA0), new(0x52, 0x7A, 0x33), true, true, "Canon EOS R6", 53.55, 10.0),
        new("2024/2024.07.14 Sommer am See", "IMG_2060.JPG", new(2024, 7, 14, 20, 48, 2), new(0x3B, 0x2A, 0x6B), new(0xF5, 0x8A, 0x4B), new(0x2A, 0x3A, 0x2A), true, false, "Canon EOS R6", 53.55, 10.0),
        new("2024/2024.12.24 Weihnachten", "DSC_0815.JPG", new(2024, 12, 24, 15, 2, 44), new(0x8A, 0x9B, 0xB0), new(0xE8, 0xEC, 0xF2), new(0xF4, 0xF6, 0xFA), false, false, "NIKON Z 6"),
        new("2024/2024.12.24 Weihnachten", "DSC_0822.JPG", new(2024, 12, 24, 16, 30, 0), new(0x2E, 0x3A, 0x5C), new(0xA0, 0x8C, 0xB8), new(0xE6, 0xEA, 0xF4), false, true, "NIKON Z 6"),
        new("2024/2024.12.24 Weihnachten", "DSC_0830.JPG", new(2024, 12, 24, 17, 12, 9), new(0x1A, 0x22, 0x40), new(0x5A, 0x4A, 0x80), new(0xD8, 0xDE, 0xEE), false, false, "NIKON Z 6"),
        new("2025/2025.05.03 Wanderung im Harz", "P1050101.JPG", new(2025, 5, 3, 9, 1, 0), new(0x4A, 0x90, 0xD9), new(0xD4, 0xEA, 0xF8), new(0x2F, 0x6B, 0x2F), false, false, "FUJIFILM X-T5", 51.8, 10.6),
        new("2025/2025.05.03 Wanderung im Harz", "P1050117.JPG", new(2025, 5, 3, 11, 20, 0), new(0x5B, 0x9B, 0xE0), new(0xE2, 0xF0, 0xFA), new(0x35, 0x75, 0x30), false, true, "FUJIFILM X-T5", 51.8, 10.6),
        new("2025/2025.05.03 Wanderung im Harz", "P1050122.JPG", new(2025, 5, 3, 13, 45, 0), new(0x6A, 0xA0, 0xD8), new(0xF0, 0xF4, 0xE0), new(0x4B, 0x6E, 0x2A), false, false, "FUJIFILM X-T5", 51.8, 10.6),
        new("2025/2025.05.03 Wanderung im Harz", "P1050140.JPG", new(2025, 5, 3, 18, 10, 0), new(0x5A, 0x4C, 0x8A), new(0xF8, 0xB0, 0x70), new(0x2C, 0x45, 0x2A), false, false, "FUJIFILM X-T5", 51.8, 10.6),
        new("2025/2025.09.20 Hochzeit Lena und Tom", "IMG_5310.JPG", new(2025, 9, 20, 13, 0, 0), new(0x88, 0xB4, 0xE0), new(0xF6, 0xEE, 0xE0), new(0x6A, 0x8C, 0x4A), false, false, "Canon EOS R5"),
        new("2025/2025.09.20 Hochzeit Lena und Tom", "IMG_5322.JPG", new(2025, 9, 20, 14, 30, 0), new(0x9C, 0xC0, 0xE8), new(0xFF, 0xF4, 0xE6), new(0x7A, 0x96, 0x52), false, true, "Canon EOS R5"),
        new("2025/2025.09.20 Hochzeit Lena und Tom", "IMG_5371.JPG", new(2025, 9, 20, 19, 15, 0), new(0x4A, 0x3A, 0x70), new(0xF2, 0x9A, 0x6A), new(0x3A, 0x4A, 0x30), true, false, "Canon EOS R5"),
        new("2026/2026.03.08 Städtetrip Lissabon", "PXL_20260308_101500.jpg", new(2026, 3, 8, 10, 15, 0), new(0x3C, 0x8E, 0xE0), new(0xC8, 0xE6, 0xF8), new(0xD8, 0x9A, 0x6A), true, false, "Pixel 9 Pro", 38.71, -9.14),
        new("2026/2026.03.08 Städtetrip Lissabon", "PXL_20260308_143000.jpg", new(2026, 3, 8, 14, 30, 0), new(0x48, 0x98, 0xE6), new(0xE0, 0xF0, 0xFA), new(0xE0, 0xA8, 0x70), true, true, "Pixel 9 Pro", 38.71, -9.14),
        new("2026/2026.03.08 Städtetrip Lissabon", "PXL_20260308_191200.jpg", new(2026, 3, 8, 19, 12, 0), new(0x2C, 0x2C, 0x60), new(0xF0, 0x80, 0x58), new(0x9A, 0x60, 0x48), true, false, "Pixel 9 Pro", 38.71, -9.14),
    ];

    /// <summary>
    /// Writes the sample library into <paramref name="folder"/> (which may exist; the photos there are replaced). <paramref name="withPeople"/>: drawn people on the
    /// photos of the wedding, Christmas and Lisbon, named in their sidecars as MWG face regions (Lena, Tom, Oma Hilde) – the snapshots of the pages Personen.
    /// <paramref name="withVideo"/>: <see cref="VideoName"/> (3 s of H.263 + AMR, synthetic) in the hike in the Harz – the snapshots of the video view and the
    /// UI tests of videos; the other tests count 17 photos. <paramref name="stockPhotos"/> (only the snapshots): a folder of stock photos
    /// (`picsum-&lt;id&gt;.jpg`, <see cref="StockIds"/>) in place of the drawn scenes – the same names, EXIF, marks and developments; the people are
    /// then the faces on those photos (<see cref="StockPeopleOf"/>).
    /// </summary>
    public static void Write(string folder, int width = 1500, bool withPeople = false, bool withVideo = false, string? stockPhotos = null)
    {
        if (withVideo)
        {
            WriteVideo(Path.Combine(folder, VideoAlbum.Replace('/', Path.DirectorySeparatorChar), VideoName));
        }

        Directory.CreateDirectory(folder);
        for (var index = 0; index < Scenes.Length; index++)
        {
            var scene = Scenes[index];
            var album = Path.Combine(folder, scene.Album.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(album);
            var path = Path.Combine(album, scene.Name);
            var (w, h) = scene.Portrait ? (width * 2 / 3, width) : (width, width * 2 / 3);
            var stock = stockPhotos is null ? null : Path.Combine(stockPhotos, $"picsum-{StockIds[index]}.jpg");
            List<FaceRegion> people;
            SKBitmap drawn;
            if (stock is not null && File.Exists(stock))
            {
                drawn = Cover(stock, w, h);
                people = withPeople ? [.. StockPeopleOf(index)] : [];
            }
            else
            {
                drawn = Draw(scene, w, h, index);
                // the regions are 1.25 times as high as wide on the photo, whichever way it stands
                people = withPeople ? PeopleOf(index).Select(face => face with { Height = Math.Round(face.Width * 1.25 * w / h, 4) }).ToList() : [];
                DrawPeople(drawn, people);
            }

            using var bitmap = drawn;
            WriteJpeg(path, bitmap, scene);
            File.SetLastWriteTime(path, scene.Taken);
            var marks = MarksOf(index) with { Faces = people };
            var develop = DevelopOf(index);
            if (!marks.Equals(PhotoMarks.Empty) || !develop.IsDefault)
            {
                XmpSidecar.Write(path, marks, develop, (w, h));
            }
        }

        Directory.CreateDirectory(Path.Combine(folder, "2026", "2026.06.01 Neues Album"));
    }

    /// <summary>The sample video's album and name.</summary>
    public const string VideoAlbum = "2025/2025.05.03 Wanderung im Harz";

    public const string VideoName = "CLIP0001.3GP";

    /// <summary>The sample video (a copy of the shared fixture h263-amr.3gp) written to <paramref name="path"/>, dated in the hike.</summary>
    public static void WriteVideo(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var resource = typeof(SamplePhotos).Assembly.GetManifestResourceStream("MatPhoto.Core.Resources.Video.sample.3gp")!)
        using (var file = File.Create(path))
        {
            resource.CopyTo(file);
        }

        File.SetLastWriteTime(path, new DateTime(2025, 5, 3, 12, 5, 0));
    }

    /// <summary>Creates (or opens) a library "Beispielfotos" on the samples in <paramref name="folder"/> and opens it with a full scan.</summary>
    public static async Task<Library> CreateLibraryAsync(string folder, string name = "Beispielfotos")
    {
        if (!Directory.Exists(Path.Combine(folder, "2024")))
        {
            Write(folder);
        }

        var library = LibraryService.List().FirstOrDefault(item => item.Name == name)
            ?? LibraryService.Save(new LibraryInput { Name = name, Kind = LibraryKind.Folder, FolderPath = folder });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        return library;
    }

    private static PhotoMarks MarksOf(int index) => index switch
    {
        0 => new PhotoMarks { Rating = 4, Keywords = ["See", "Sommer"], Title = "Morgens am Steg" },
        1 => new PhotoMarks { Rating = 5, Flag = PhotoFlag.Pick, Label = ColorLabel.Green, Keywords = ["See", "Sommer"] },
        3 => new PhotoMarks { Rating = 5, Flag = PhotoFlag.Pick, Keywords = ["Sonnenuntergang"] },
        4 => new PhotoMarks { Rating = 2 },
        6 => new PhotoMarks { Rating = 3, Label = ColorLabel.Blue, Keywords = ["Winter|Schnee"] },
        7 => new PhotoMarks { Rating = 1, Flag = PhotoFlag.Reject },
        8 => new PhotoMarks { Rating = 4, Label = ColorLabel.Yellow, Keywords = ["Wandern", "Wald"] },
        10 => new PhotoMarks { Rating = 5, Flag = PhotoFlag.Pick, Label = ColorLabel.Red, Keywords = ["Sonnenuntergang", "Wandern"] },
        11 => new PhotoMarks { Rating = 3, Keywords = ["Hochzeit"] },
        13 => new PhotoMarks { Rating = 4, Flag = PhotoFlag.Pick, Keywords = ["Hochzeit", "Abend"] },
        14 => new PhotoMarks { Rating = 3, Label = ColorLabel.Purple, Keywords = ["Reise|Portugal|Lissabon"] },
        16 => new PhotoMarks { Rating = 4, Keywords = ["Reise|Portugal|Lissabon", "Abend"] },
        _ => PhotoMarks.Empty,
    };

    /// <summary>The people drawn on a photo, as the regions of their faces.</summary>
    private static IReadOnlyList<FaceRegion> PeopleOf(int index)
    {
        static FaceRegion Face(string name, double x, double y, double size) => new() { Name = name, X = x, Y = y, Width = size };
        return index switch
        {
            4 or 5 or 6 => [Face("Oma Hilde", 0.42 + index % 2 * 0.06, 0.34, 0.11)],
            11 or 13 => [Face("Lena", 0.3, 0.3, 0.1), Face("Tom", 0.56, 0.27, 0.1)],
            12 => [Face("Lena", 0.22, 0.32, 0.14), Face("Tom", 0.58, 0.3, 0.14)],
            14 or 16 => [Face("Lena", 0.45 + index % 4 * 0.03, 0.4, 0.09)],
            15 => [Face("Lena", 0.4, 0.38, 0.13)],
            _ => [],
        };
    }

    /// <summary>The stock photo of each scene for the snapshots (picsum.photos ids, Unsplash License; the files are src/MatPhoto/SnapshotPhotos).</summary>
    public static readonly int[] StockIds = [434, 1011, 1005, 399, 1025, 755, 659, 916, 823, 873, 839, 129, 1027, 64, 437, 670, 838];

    /// <summary>The faces on the stock photos, as their regions (left, top, width, height as shares of the photo).</summary>
    private static IReadOnlyList<FaceRegion> StockPeopleOf(int index)
    {
        static FaceRegion Face(string name, double x, double y, double width, double height) => new() { Name = name, X = x, Y = y, Width = width, Height = height };
        return index switch
        {
            12 => [Face("Lena", 0.37, 0.3, 0.37, 0.44)],
            13 => [Face("Sonja", 0.48, 0.34, 0.145, 0.28)],
            16 => [Face("Maya", 0.5, 0.32, 0.1, 0.125), Face("Mia", 0.44, 0.37, 0.063, 0.094)],
            _ => [],
        };
    }

    /// <summary>A photo scaled to cover <paramref name="width"/> × <paramref name="height"/>, cut in the middle.</summary>
    private static SKBitmap Cover(string path, int width, int height)
    {
        using var source = SKBitmap.Decode(path) ?? throw new InvalidDataException(path);
        var scale = Math.Max(width / (float)source.Width, height / (float)source.Height);
        var cutWidth = width / scale;
        var cutHeight = height / scale;
        var cut = SKRect.Create((source.Width - cutWidth) / 2, (source.Height - cutHeight) / 2, cutWidth, cutHeight);
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
        canvas.DrawBitmap(source, cut, SKRect.Create(0, 0, width, height), paint);
        return bitmap;
    }

    /// <summary>Draws a person under every face region: a head with hair, eyes and a smile, the shoulders below.</summary>
    private static void DrawPeople(SKBitmap bitmap, IReadOnlyList<FaceRegion> faces)
    {
        using var canvas = new SKCanvas(bitmap);
        var skins = new[] { new SKColor(0xF1, 0xC2, 0x9C), new SKColor(0xD9, 0xA0, 0x7A), new SKColor(0xF5, 0xD0, 0xB5) };
        var hairs = new[] { new SKColor(0x6B, 0x42, 0x26), new SKColor(0x2A, 0x22, 0x1C), new SKColor(0xC8, 0xC8, 0xCC) };
        var clothes = new[] { new SKColor(0xB8, 0x1F, 0x8A), new SKColor(0x23, 0x3A, 0x6B), new SKColor(0x5A, 0x7D, 0x4A) };
        foreach (var face in faces)
        {
            var kind = face.Name switch { "Tom" => 1, "Oma Hilde" => 2, _ => 0 };
            var w = (float)(face.Width * bitmap.Width);
            var h = (float)(face.Height * bitmap.Height);
            var cx = (float)(face.X * bitmap.Width) + w / 2;
            var cy = (float)(face.Y * bitmap.Height) + h / 2;
            using var paint = new SKPaint { IsAntialias = true };
            paint.Color = clothes[kind];
            canvas.DrawRoundRect(new SKRect(cx - w * 1.1f, cy + h * 0.6f, cx + w * 1.1f, cy + h * 2.6f), w * 0.5f, w * 0.5f, paint);
            paint.Color = hairs[kind];
            canvas.DrawOval(cx, cy - h * 0.12f, w * 0.56f, h * 0.52f, paint);
            paint.Color = skins[kind];
            canvas.DrawOval(cx, cy + h * 0.04f, w * 0.44f, h * 0.44f, paint);
            paint.Color = new SKColor(0x2A, 0x22, 0x1C);
            canvas.DrawCircle(cx - w * 0.16f, cy - h * 0.02f, w * 0.05f, paint);
            canvas.DrawCircle(cx + w * 0.16f, cy - h * 0.02f, w * 0.05f, paint);
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = Math.Max(1, w * 0.04f);
            paint.Color = new SKColor(0xA0, 0x40, 0x40);
            canvas.DrawArc(new SKRect(cx - w * 0.18f, cy + h * 0.02f, cx + w * 0.18f, cy + h * 0.26f), 20, 140, false, paint);
        }
    }

    private static DevelopSettings DevelopOf(int index) => index switch
    {
        1 => new DevelopSettings { Exposure = 0.3, Contrast = 15, Vibrance = 25, Clarity = 12 },
        3 => new DevelopSettings { Temperature = 20, Highlights = -30, Shadows = 25, Vignette = -25 },
        6 => new DevelopSettings { Grayscale = true, Contrast = 35, Clarity = 20 },
        10 => new DevelopSettings { Vibrance = 35, Dehaze = 15, CropLeft = 0.08, CropTop = 0.05, CropRight = 0.95, CropBottom = 0.92 },
        _ => DevelopSettings.Default,
    };

    private static SKBitmap Draw(Scene scene, int width, int height, int seed)
    {
        var random = new Random(seed * 7919 + 17);
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        var horizon = height * (scene.Water ? 0.55f : 0.6f);

        using (var sky = new SKPaint { Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, horizon), [scene.SkyTop, scene.SkyBottom], SKShaderTileMode.Clamp) })
        {
            canvas.DrawRect(0, 0, width, height, sky);
        }

        // the sun (or the moon) with a glow
        var sunX = width * (0.2f + (float)random.NextDouble() * 0.6f);
        var sunY = horizon * (0.25f + (float)random.NextDouble() * 0.45f);
        var sunRadius = Math.Min(width, height) * 0.06f;
        using (var glow = new SKPaint { Color = new SKColor(255, 240, 200, 90), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, sunRadius * 1.6f), IsAntialias = true })
        {
            canvas.DrawCircle(sunX, sunY, sunRadius * 2.2f, glow);
        }

        using (var sun = new SKPaint { Color = new SKColor(255, 246, 220), IsAntialias = true })
        {
            canvas.DrawCircle(sunX, sunY, sunRadius, sun);
        }

        // clouds
        using (var cloud = new SKPaint { Color = new SKColor(255, 255, 255, 120), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, height * 0.02f), IsAntialias = true })
        {
            for (var i = 0; i < 4; i++)
            {
                var cx = (float)random.NextDouble() * width;
                var cy = (float)random.NextDouble() * horizon * 0.5f;
                canvas.DrawOval(cx, cy, width * (0.08f + (float)random.NextDouble() * 0.1f), height * 0.025f, cloud);
            }
        }

        // three layers of hills, the far ones lighter
        for (var layer = 0; layer < 3; layer++)
        {
            var share = 0.55f + layer * 0.2f;
            var color = Mix(scene.Land, scene.SkyBottom, 0.55f - layer * 0.25f);
            using var path = new SKPath();
            var baseY = horizon - height * (0.12f - layer * 0.05f);
            path.MoveTo(0, height);
            path.LineTo(0, baseY);
            var steps = 6;
            for (var step = 0; step <= steps; step++)
            {
                var x = width * step / (float)steps;
                var y = baseY - height * (0.04f + (float)random.NextDouble() * 0.09f) * share;
                path.LineTo(x, y);
            }

            path.LineTo(width, height);
            path.Close();
            using var smooth = new SKPaint { Color = color, IsAntialias = true, PathEffect = SKPathEffect.CreateCorner(width / 10f) };
            canvas.DrawPath(path, smooth);
        }

        if (scene.Water)
        {
            using var water = new SKPaint
            {
                Shader = SKShader.CreateLinearGradient(new SKPoint(0, horizon), new SKPoint(0, height), [Mix(scene.SkyBottom, scene.SkyTop, 0.4f), Mix(scene.SkyTop, SKColors.Black, 0.35f)],
                    SKShaderTileMode.Clamp),
            };
            canvas.DrawRect(0, horizon, width, height - horizon, water);
            using var shine = new SKPaint { Color = new SKColor(255, 240, 210, 110), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 6), IsAntialias = true };
            for (var line = 0; line < 9; line++)
            {
                var y = horizon + (height - horizon) * (0.08f + line * 0.09f);
                var half = sunRadius * (1.2f - line * 0.08f);
                canvas.DrawRect(sunX - half, y, half * 2, 3 + line * 0.6f, shine);
            }
        }
        else
        {
            using var ground = new SKPaint { Color = Mix(scene.Land, SKColors.Black, 0.15f), IsAntialias = true };
            canvas.DrawRect(0, horizon + height * 0.08f, width, height, ground);

            // trees in the front
            using var tree = new SKPaint { Color = Mix(scene.Land, SKColors.Black, 0.45f), IsAntialias = true };
            for (var i = 0; i < 7; i++)
            {
                var x = (float)random.NextDouble() * width;
                var baseY = horizon + height * (0.1f + (float)random.NextDouble() * 0.25f);
                var size = height * (0.06f + (float)random.NextDouble() * 0.08f);
                using var triangle = new SKPath();
                triangle.MoveTo(x, baseY - size * 2.2f);
                triangle.LineTo(x - size * 0.7f, baseY);
                triangle.LineTo(x + size * 0.7f, baseY);
                triangle.Close();
                canvas.DrawPath(triangle, tree);
            }
        }

        return bitmap;
    }

    private static void WriteJpeg(string path, SKBitmap bitmap, Scene scene)
    {
        if (!Imaging.MagickSupport.IsAvailable)
        {
            // without ImageMagick (Intel Mac) the samples have no EXIF: their date is the time of the file
            File.WriteAllBytes(path, Imaging.ImageEncoder.Jpeg(bitmap, 88));
            return;
        }

        using var image = new MagickImage(Imaging.ImageEncoder.Jpeg(bitmap, 88));
        var exif = new ExifProfile();
        var make = scene.Camera.Split(' ')[0] switch { "Pixel" => "Google", var first => first };
        exif.SetValue(ExifTag.Make, make);
        exif.SetValue(ExifTag.Model, scene.Camera);
        exif.SetValue(ExifTag.DateTimeOriginal, scene.Taken.ToString("yyyy:MM:dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
        exif.SetValue(ExifTag.FNumber, new Rational((uint)(28 + scene.Name.Length % 5 * 10), 10));
        exif.SetValue(ExifTag.ExposureTime, new Rational(1, (uint)(125 * (1 + scene.Name.Length % 4))));
        exif.SetValue(ExifTag.ISOSpeedRatings, [(ushort)(100 * (1 + scene.Name.Length % 3))]);
        exif.SetValue(ExifTag.FocalLength, new Rational((uint)(24 + scene.Name.Length % 6 * 10), 1));
        if (scene.Latitude is { } latitude && scene.Longitude is { } longitude)
        {
            exif.SetValue(ExifTag.GPSLatitudeRef, latitude >= 0 ? "N" : "S");
            exif.SetValue(ExifTag.GPSLatitude, Degrees(Math.Abs(latitude)));
            exif.SetValue(ExifTag.GPSLongitudeRef, longitude >= 0 ? "E" : "W");
            exif.SetValue(ExifTag.GPSLongitude, Degrees(Math.Abs(longitude)));
        }

        image.SetProfile(exif);
        image.Quality = 88;
        image.Write(path, MagickFormat.Jpeg);
    }

    private static Rational[] Degrees(double value)
    {
        var degrees = Math.Floor(value);
        var minutes = Math.Floor((value - degrees) * 60);
        var seconds = Math.Round(((value - degrees) * 60 - minutes) * 60 * 100);
        return [new Rational((uint)degrees, 1), new Rational((uint)minutes, 1), new Rational((uint)seconds, 100)];
    }

    private static SKColor Mix(SKColor a, SKColor b, float share) => new(
        (byte)(a.Red + (b.Red - a.Red) * share),
        (byte)(a.Green + (b.Green - a.Green) * share),
        (byte)(a.Blue + (b.Blue - a.Blue) * share));
}

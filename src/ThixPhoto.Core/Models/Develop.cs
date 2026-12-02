namespace ThixPhoto.Core.Models;

/// <summary>
/// How a photo is developed – never in the file itself (non-destructive): the settings live in the photo's XMP sidecar. The tone and colour values use the
/// names and ranges of Adobe Camera Raw (<c>crs:Exposure2012</c>, <c>crs:Contrast2012</c> …), so Lightroom reads ThixPhoto's settings and ThixPhoto reads
/// Lightroom's (the look is ThixPhoto's own rendering). Crop, rotation and flip are ThixPhoto's (<c>thixphoto:</c>), relative to the photo as the camera
/// turned it.
/// </summary>
public sealed record DevelopSettings
{
    public static readonly DevelopSettings Default = new();

    /// <summary>Exposure in stops, −5 to +5.</summary>
    public double Exposure { get; init; }

    /// <summary>−100 to +100 (the same for every slider below unless it says otherwise).</summary>
    public double Contrast { get; init; }

    public double Highlights { get; init; }

    public double Shadows { get; init; }

    public double Whites { get; init; }

    public double Blacks { get; init; }

    /// <summary>White balance: colder (−) or warmer (+).</summary>
    public double Temperature { get; init; }

    /// <summary>White balance: greener (−) or more magenta (+).</summary>
    public double Tint { get; init; }

    public double Vibrance { get; init; }

    public double Saturation { get; init; }

    /// <summary>Local contrast of the mid tones.</summary>
    public double Clarity { get; init; }

    public double Dehaze { get; init; }

    /// <summary>0 to 150.</summary>
    public double Sharpness { get; init; }

    /// <summary>Darker (−) or lighter (+) corners.</summary>
    public double Vignette { get; init; }

    public bool Grayscale { get; init; }

    /// <summary>Quarter turns to the right (0 to 3).</summary>
    public int Rotation { get; init; }

    public bool FlipHorizontal { get; init; }

    /// <summary>Straightening in degrees, −45 to +45.</summary>
    public double Angle { get; init; }

    /// <summary>The crop as a share of the turned photo (0 to 1); the whole photo is 0, 0, 1, 1.</summary>
    public double CropLeft { get; init; }

    public double CropTop { get; init; }

    public double CropRight { get; init; } = 1;

    public double CropBottom { get; init; } = 1;

    public bool HasCrop => CropLeft > 0.0001 || CropTop > 0.0001 || CropRight < 0.9999 || CropBottom < 0.9999 || Math.Abs(Angle) > 0.001;

    public bool HasGeometry => HasCrop || Rotation != 0 || FlipHorizontal;

    public bool HasTone => Exposure != 0 || Contrast != 0 || Highlights != 0 || Shadows != 0 || Whites != 0 || Blacks != 0 || Temperature != 0 || Tint != 0
        || Vibrance != 0 || Saturation != 0 || Clarity != 0 || Dehaze != 0 || Sharpness != 0 || Vignette != 0 || Grayscale;

    public bool IsDefault => !HasTone && !HasGeometry;

    /// <summary>The tone and colour of these settings without crop and turn (what a preset carries and what "Einstellungen einfügen" pastes).</summary>
    public DevelopSettings ToneOnly() => this with { Rotation = 0, FlipHorizontal = false, Angle = 0, CropLeft = 0, CropTop = 0, CropRight = 1, CropBottom = 1 };

    /// <summary>The tone of <paramref name="tone"/> on the geometry of these settings.</summary>
    public DevelopSettings WithToneOf(DevelopSettings tone) => tone.ToneOnly() with
    {
        Rotation = Rotation,
        FlipHorizontal = FlipHorizontal,
        Angle = Angle,
        CropLeft = CropLeft,
        CropTop = CropTop,
        CropRight = CropRight,
        CropBottom = CropBottom,
    };

    /// <summary>A short fingerprint of the settings (empty for the default); thumbnails of a developed photo are kept per fingerprint.</summary>
    public string Stamp()
    {
        if (IsDefault)
        {
            return "";
        }

        var text = string.Join('|', Exposure, Contrast, Highlights, Shadows, Whites, Blacks, Temperature, Tint, Vibrance, Saturation, Clarity, Dehaze,
            Sharpness, Vignette, Grayscale, Rotation, FlipHorizontal, Angle, CropLeft, CropTop, CropRight, CropBottom);
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash, 0, 6).ToLowerInvariant();
    }
}

/// <summary>A develop preset: a named look (tone and colour) to put on photos with one click. Kept on this computer and in the ThixCloud.</summary>
public sealed record DevelopPreset
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = "";

    public string Group { get; init; } = "";

    public DevelopSettings Settings { get; init; } = DevelopSettings.Default;

    public DateTimeOffset CreateDate { get; init; }

    public DateTimeOffset UpdateDate { get; init; }
}

public enum ExportFormat
{
    Jpeg = 0,
    Png = 1,
    WebP = 2,
}

/// <summary>An export preset: format, size, quality and the names of the files (Exportieren, the ThixCloud).</summary>
public sealed record ExportPreset
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = "";

    public ExportFormat Format { get; init; } = ExportFormat.Jpeg;

    /// <summary>1 to 100 (JPEG and WebP).</summary>
    public int Quality { get; init; } = 90;

    /// <summary>The long edge in pixels; 0 keeps the size of the developed photo.</summary>
    public int LongEdge { get; init; }

    /// <summary>
    /// The name of each file: <c>{name}</c> the original name, <c>{album}</c> the album, <c>{date}</c> the day it was taken (<c>2023-11-09</c>),
    /// <c>{n}</c> the number in the export (<c>001</c>).
    /// </summary>
    public string FileNamePattern { get; init; } = "{name}";

    /// <summary>A text in the lower right corner (empty: none).</summary>
    public string Watermark { get; init; } = "";

    public DateTimeOffset CreateDate { get; init; }

    public DateTimeOffset UpdateDate { get; init; }

    public string Extension => Format switch
    {
        ExportFormat.Png => ".png",
        ExportFormat.WebP => ".webp",
        _ => ".jpg",
    };
}

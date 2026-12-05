using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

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

    /// <summary>The names of the settings in JSON (camelCase), as the index keeps them and MatPhoto's API takes them.</summary>
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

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

    /// <summary>Verstärken: the light, colour and detail the photo needs, found by ThixPhoto's analysis of the photo, with one slider (0 to 100).</summary>
    public double Enhance { get; init; }

    /// <summary>Struktur: fine detail – Lightroom's Texture (<c>crs:Texture</c>).</summary>
    public double Texture { get; init; }

    /// <summary>Himmel: a deeper, richer sky; the sky is found by its place, brightness, colour and smoothness (0 to 100).</summary>
    public double Sky { get; init; }

    /// <summary>Goldene Stunde: the warm light of the evening on the mid tones and the lights (0 to 100).</summary>
    public double GoldenHour { get; init; }

    /// <summary>Laub und Grün: fresher, richer greens and yellow-greens (0 to 100).</summary>
    public double Foliage { get; init; }

    /// <summary>Leuchten: a soft glow of the lights, the Orton effect (0 to 100).</summary>
    public double Glow { get; init; }

    /// <summary>Farbstimmung of the shadows (Lightroom's split toning): the hue, 0 to 360.</summary>
    public double ShadowHue { get; init; }

    /// <summary>0 to 100.</summary>
    public double ShadowSaturation { get; init; }

    /// <summary>Farbstimmung of the lights: the hue, 0 to 360.</summary>
    public double HighlightHue { get; init; }

    /// <summary>0 to 100.</summary>
    public double HighlightSaturation { get; init; }

    /// <summary>More of the shadows' colour (−) or of the lights' (+).</summary>
    public double ToningBalance { get; init; }

    /// <summary>Filmkorn, 0 to 100.</summary>
    public double Grain { get; init; }

    /// <summary>Rauschen entfernen: the noise of the brightness, 0 to 100 (<c>crs:LuminanceSmoothing</c>).</summary>
    public double NoiseReduction { get; init; }

    /// <summary>
    /// Farbrauschen entfernen, 0 to 100 (<c>crs:ColorNoiseReduction</c>). Lightroom and Camera Raw write 25 into the sidecar of every RAW they saw – their
    /// colour noise reduction of the raw data, which the camera's picture ThixPhoto develops from has had already – so 25 is the zero line: the engine removes
    /// colour noise only above it (<see cref="ColorNoiseAmount"/>: 26 a little, 100 fully), and 0 to 25 develop alike. The value is read and written as it is
    /// (Lightroom keeps its 25); only a value above 25 makes a photo developed (<see cref="HasCreativeTone"/>) and goes into its <see cref="Stamp"/>.
    /// </summary>
    public double ColorNoiseReduction { get; init; }

    /// <summary>How much colour noise the engine removes, 0 to 1: <see cref="ColorNoiseReduction"/> above <see cref="AdobeRawColorNoiseReduction"/>, over the rest of the range.</summary>
    [JsonIgnore]
    public double ColorNoiseAmount => Math.Max(0, ColorNoiseReduction - AdobeRawColorNoiseReduction) / (100 - AdobeRawColorNoiseReduction);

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

    [JsonIgnore]
    public bool HasCrop => CropLeft > 0.0001 || CropTop > 0.0001 || CropRight < 0.9999 || CropBottom < 0.9999 || Math.Abs(Angle) > 0.001;

    [JsonIgnore]
    public bool HasGeometry => HasCrop || Rotation != 0 || FlipHorizontal;

    [JsonIgnore]
    public bool HasTone => Exposure != 0 || Contrast != 0 || Highlights != 0 || Shadows != 0 || Whites != 0 || Blacks != 0 || Temperature != 0 || Tint != 0
        || Vibrance != 0 || Saturation != 0 || Clarity != 0 || Dehaze != 0 || Sharpness != 0 || Vignette != 0 || Grayscale || HasCreativeTone;

    /// <summary>One of the tools beyond Lightroom's basic panel is used (Verstärken, Himmel, Farbstimmung, Korn, Rauschen …); a colour noise reduction only above 25.</summary>
    [JsonIgnore]
    public bool HasCreativeTone => Enhance != 0 || Texture != 0 || Sky != 0 || GoldenHour != 0 || Foliage != 0 || Glow != 0 || ShadowSaturation != 0
        || HighlightSaturation != 0 || Grain != 0 || NoiseReduction != 0 || ColorNoiseAmount > 0;

    /// <summary>The settings develop the photo as it is (they may still hold values that change nothing, like Lightroom's colour noise reduction of 25).</summary>
    [JsonIgnore]
    public bool IsDefault => !HasTone && !HasGeometry;

    /// <summary>
    /// The settings of these that differ from <paramref name="from"/>, by their names in JSON: a change as MatPhoto's <c>PUT …/develop</c> takes it (what it
    /// leaves out keeps the value MatPhoto has).
    /// </summary>
    public JsonObject ChangesFrom(DevelopSettings from)
    {
        var before = from.ToJson();
        var changes = new JsonObject();
        foreach (var (name, value) in ToJson())
        {
            if (!JsonNode.DeepEquals(value, before[name]))
            {
                changes[name] = value?.DeepClone();
            }
        }

        return changes;
    }

    /// <summary>These settings with the ones <paramref name="changes"/> names (see <see cref="ChangesFrom"/>); a name these settings do not have is left out.</summary>
    public DevelopSettings With(JsonObject changes)
    {
        var settings = ToJson();
        foreach (var (name, value) in changes)
        {
            if (value is not null && settings.ContainsKey(name))
            {
                settings[name] = value.DeepClone();
            }
        }

        return settings.Deserialize<DevelopSettings>(Json) ?? this;
    }

    /// <summary>Every setting by its name in JSON: the whole development as MatPhoto's <c>PUT …/develop</c> takes it.</summary>
    public JsonObject ToJson() => JsonSerializer.SerializeToNode(this, Json)!.AsObject();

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

    /// <summary>
    /// Turned by quarter turns as the photo is seen (positive: to the right): the crop stays on the same part of the photo. The straightening stays as it is
    /// (it turns about the middle as the quarter turns do, and its enlargement is the same upright and across); with a mirror a turn to the right is a stored turn
    /// to the left, because the quarter turns come before the mirror.
    /// </summary>
    public DevelopSettings Turned(int quarters)
    {
        var result = this;
        for (var turn = 0; turn < ((quarters % 4) + 4) % 4; turn++)
        {
            result = result with
            {
                Rotation = (((result.Rotation + (result.FlipHorizontal ? 3 : 1)) % 4) + 4) % 4,
                CropLeft = 1 - result.CropBottom,
                CropTop = result.CropLeft,
                CropRight = 1 - result.CropTop,
                CropBottom = result.CropRight,
            };
        }

        return result;
    }

    /// <summary>Mirrored as the photo is seen: the crop mirrors with it, and the straightening turns the other way (the mirror comes before it).</summary>
    public DevelopSettings Mirrored() => this with
    {
        FlipHorizontal = !FlipHorizontal,
        Angle = Angle == 0 ? 0 : -Angle,
        CropLeft = 1 - CropRight,
        CropRight = 1 - CropLeft,
    };

    /// <summary>
    /// Lightroom's colour noise reduction of raw data: Lightroom and Camera Raw write <c>crs:ColorNoiseReduction="25"</c> into the sidecar of every RAW they saw.
    /// The zero line of <see cref="ColorNoiseReduction"/>.
    /// </summary>
    public const double AdobeRawColorNoiseReduction = 25;

    /// <summary>
    /// The revision of the engine's blur, part of the stamp of every development that uses a tool comparing with a blur (2: the blur goes on with the photo's
    /// edge pixels; before, it faded at the edges and clarity and dehaze drew a light frame into the thumbnails).
    /// </summary>
    private const string BlurRevision = "blur2";

    /// <summary>
    /// The revision of the engine's grain, foliage and noise reduction, part of the stamp of every development that uses one of them (2: the grain cells and
    /// the radii of the noise reduction follow the size of the photo before the crop, so a thumbnail looks like the export made small; Laub und Grün fades out
    /// towards the oranges; the colour noise is removed only above Lightroom's 25). MatPhoto's server renders them anew too.
    /// </summary>
    private const string EngineRevision = "engine2";

    /// <summary>
    /// A short fingerprint of the settings (empty when they develop nothing); thumbnails of a developed photo are kept per fingerprint. The stamps (and
    /// thumbnails) of photos developed before stay where the picture stays: the tools that came later count only when one is used – the colour noise reduction
    /// with what it removes above its zero line (<see cref="ColorNoiseAmount"/>: 0 to 25 develop alike, Lightroom's RAWs keep the stamp they had before
    /// ThixPhoto read their 25) – the tools that compare with a blur add <see cref="BlurRevision"/> (sharpening does not: its radius at the size of a
    /// thumbnail drew no frame), and grain, foliage and the noise reduction add <see cref="EngineRevision"/>.
    /// </summary>
    public string Stamp()
    {
        if (IsDefault)
        {
            return "";
        }

        var text = string.Join('|', Exposure, Contrast, Highlights, Shadows, Whites, Blacks, Temperature, Tint, Vibrance, Saturation, Clarity, Dehaze,
            Sharpness, Vignette, Grayscale, Rotation, FlipHorizontal, Angle, CropLeft, CropTop, CropRight, CropBottom);
        var colourNoise = Math.Max(0, ColorNoiseReduction - AdobeRawColorNoiseReduction);
        if (HasCreativeTone || ShadowHue != 0 || HighlightHue != 0 || ToningBalance != 0)
        {
            text += "|" + string.Join('|', Enhance, Texture, Sky, GoldenHour, Foliage, Glow, ShadowHue, ShadowSaturation, HighlightHue, HighlightSaturation,
                ToningBalance, Grain, NoiseReduction, colourNoise);
        }

        if (Clarity != 0 || Dehaze != 0 || Texture != 0 || Glow != 0 || NoiseReduction != 0 || colourNoise > 0)
        {
            text += "|" + BlurRevision;
        }

        if (Grain != 0 || Foliage != 0 || NoiseReduction != 0 || colourNoise > 0)
        {
            text += "|" + EngineRevision;
        }

        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash, 0, 6).ToLowerInvariant();
    }

    /// <summary>
    /// The way from these settings to <paramref name="target"/> (0: exactly these, 1: exactly the target) – the strength of a look. The geometry is the target's.
    /// Black and white fades through the saturation both ways: into it as the saturation goes down to −100 (it switches on at full strength), out of it as the
    /// saturation comes up from −100 (it switches off at once). The hue of a split toning turns the short way round from one set hue to the other; a hue whose
    /// colour is 0 does not count.
    /// </summary>
    public DevelopSettings Blend(DevelopSettings target, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        double Mix(double from, double to) => from + (to - from) * amount;
        double MixHue(double from, double fromSaturation, double to, double toSaturation)
        {
            if (amount <= 0)
            {
                return from;
            }

            if (amount >= 1 || fromSaturation <= 0)
            {
                return to;
            }

            if (toSaturation <= 0)
            {
                return from;
            }

            var turn = ((to - from) % 360 + 540) % 360 - 180;
            return ((from + turn * amount) % 360 + 360) % 360;
        }

        var fadesToGrey = target.Grayscale && !Grayscale && amount < 1;
        var fadesFromGrey = Grayscale && !target.Grayscale && amount > 0;
        return target with
        {
            Exposure = Mix(Exposure, target.Exposure),
            Contrast = Mix(Contrast, target.Contrast),
            Highlights = Mix(Highlights, target.Highlights),
            Shadows = Mix(Shadows, target.Shadows),
            Whites = Mix(Whites, target.Whites),
            Blacks = Mix(Blacks, target.Blacks),
            Temperature = Mix(Temperature, target.Temperature),
            Tint = Mix(Tint, target.Tint),
            Vibrance = Mix(Vibrance, target.Vibrance),
            Saturation = fadesToGrey ? Mix(Saturation, -100) : fadesFromGrey ? Mix(-100, target.Saturation) : Mix(Saturation, target.Saturation),
            Clarity = Mix(Clarity, target.Clarity),
            Dehaze = Mix(Dehaze, target.Dehaze),
            Sharpness = Mix(Sharpness, target.Sharpness),
            Vignette = Mix(Vignette, target.Vignette),
            Grayscale = !fadesToGrey && !fadesFromGrey && (amount >= 0.5 ? target.Grayscale : Grayscale),
            Enhance = Mix(Enhance, target.Enhance),
            Texture = Mix(Texture, target.Texture),
            Sky = Mix(Sky, target.Sky),
            GoldenHour = Mix(GoldenHour, target.GoldenHour),
            Foliage = Mix(Foliage, target.Foliage),
            Glow = Mix(Glow, target.Glow),
            ShadowHue = MixHue(ShadowHue, ShadowSaturation, target.ShadowHue, target.ShadowSaturation),
            ShadowSaturation = Mix(ShadowSaturation, target.ShadowSaturation),
            HighlightHue = MixHue(HighlightHue, HighlightSaturation, target.HighlightHue, target.HighlightSaturation),
            HighlightSaturation = Mix(HighlightSaturation, target.HighlightSaturation),
            ToningBalance = Mix(ToningBalance, target.ToningBalance),
            Grain = Mix(Grain, target.Grain),
            NoiseReduction = Mix(NoiseReduction, target.NoiseReduction),
            ColorNoiseReduction = Mix(ColorNoiseReduction, target.ColorNoiseReduction),
        };
    }
}

/// <summary>
/// A change of the development of a photo: the settings it was made from and the settings wanted. A library that keeps more of a development than ThixPhoto's
/// index knows (MatPhoto) takes only what changed (<see cref="DevelopSettings.ChangesFrom"/>) and keeps the rest. <paramref name="Shown"/>: the whole
/// development as the photo view shows it after the change, when it knows more than the index (a split toning hue it set before, which MatPhoto keeps without
/// answering it); null: <paramref name="To"/>.
/// </summary>
public sealed record DevelopEdit(DevelopSettings From, DevelopSettings To, DevelopSettings? Shown = null)
{
    /// <summary>The whole development the change wants, as the person sees it: what a library that keeps no development of the photo gets.</summary>
    public DevelopSettings Wanted => Shown ?? To;
}

/// <summary>
/// A look of ThixPhoto (Entwickeln › Looks, Schnellentwicklung): a named development in a group to put on photos with one click – and, in the develop view, with a
/// strength. Looks come with the program (<see cref="Business.LookService"/>); the person's own looks are the develop presets.
/// </summary>
public sealed record Look(string Key, string Name, string Group, string Description, DevelopSettings Settings);

/// <summary>What the analysis of a photo found: the brightness in steps (sRGB, 0 to 1), the shares of very dark and of burnt-out pixels, the mean colourfulness and the share of sky.</summary>
public sealed record ImageStatistics(double Median, double P01, double P10, double P90, double P99, double DarkShare, double BrightShare, double Saturation, double SkyShare);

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

/// <summary>What a video becomes in an export.</summary>
public enum VideoExportMode
{
    /// <summary>The file as it is.</summary>
    Original = 0,

    /// <summary>Its edit kept losslessly: from the keyframe at the start, turned in the header, without the sound when removed.</summary>
    LosslessEdit = 1,

    /// <summary>A frame-exact MP4 MatPhoto renders (MatPhoto libraries).</summary>
    ServerMp4 = 2,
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

    /// <summary>What the videos of an export become (an older client that does not know it: the original).</summary>
    public VideoExportMode VideoMode { get; init; }

    public DateTimeOffset CreateDate { get; init; }

    public DateTimeOffset UpdateDate { get; init; }

    public string Extension => Format switch
    {
        ExportFormat.Png => ".png",
        ExportFormat.WebP => ".webp",
        _ => ".jpg",
    };
}

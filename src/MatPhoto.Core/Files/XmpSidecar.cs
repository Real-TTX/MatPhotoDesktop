using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Files;

/// <summary>What a sidecar says about its photo (<see cref="Video"/>: what a person set on a video; always empty for a photo).</summary>
public sealed record SidecarContent(PhotoMarks Marks, DevelopSettings Develop)
{
    public VideoEdit Video { get; init; } = VideoEdit.Empty;
}

/// <summary>How reading the sidecar of a photo went.</summary>
public enum SidecarStatus
{
    /// <summary>The photo has no sidecar.</summary>
    None = 0,

    /// <summary>The sidecar was read.</summary>
    Read = 1,

    /// <summary>The sidecar is no XMP (broken, or half written by another program).</summary>
    Broken = 2,

    /// <summary>The sidecar is there but cannot be read now (another program holds it, no access, the share went away).</summary>
    Unreadable = 3,
}

/// <summary>
/// The XMP sidecar of a photo (<c>IMG_0001.JPG.xmp</c>): plain XML that Lightroom, Bridge, darktable, digiKam and MatPhoto read. MatPhoto writes only the
/// properties it owns and keeps everything else in the file as it was (a sidecar of Lightroom keeps its tone curve, its masks, its history):
/// <list type="bullet">
/// <item><c>xmp:Rating</c> (0–5; −1 = rejected, as Bridge writes it), <c>xmp:Label</c> (Red, Yellow, Green, Blue, Purple)</item>
/// <item><c>dc:subject</c> and <c>lr:hierarchicalSubject</c> (keywords, <c>Familie|Julius</c>), <c>dc:title</c>, <c>dc:description</c>, <c>dc:creator</c>, <c>dc:rights</c></item>
/// <item><c>crs:Exposure2012</c>, <c>crs:Contrast2012</c>, <c>crs:Highlights2012</c>, <c>crs:Shadows2012</c>, <c>crs:Whites2012</c>, <c>crs:Blacks2012</c>,
/// <c>crs:IncrementalTemperature</c>, <c>crs:IncrementalTint</c>, <c>crs:Vibrance</c>, <c>crs:Saturation</c>, <c>crs:Clarity2012</c>, <c>crs:Dehaze</c>,
/// <c>crs:Sharpness</c>, <c>crs:PostCropVignetteAmount</c>, <c>crs:ConvertToGrayscale</c>, <c>crs:Texture</c>, <c>crs:GrainAmount</c>, <c>crs:LuminanceSmoothing</c>,
/// <c>crs:ColorNoiseReduction</c>, <c>crs:SplitToningShadowHue|ShadowSaturation|HighlightHue|HighlightSaturation|Balance</c></item>
/// <item><c>thixphoto:Enhance</c>, <c>thixphoto:Sky</c>, <c>thixphoto:GoldenHour</c>, <c>thixphoto:Foliage</c>, <c>thixphoto:Glow</c> (MatPhoto's own tools)</item>
/// <item><c>thixphoto:Flag</c>, <c>thixphoto:RejectedAt</c> (the moment of the rejection, ISO 8601 UTC – only while rejected), <c>thixphoto:Rotation</c>, <c>thixphoto:FlipHorizontal</c>, <c>thixphoto:Angle</c>, <c>thixphoto:CropLeft|Top|Right|Bottom</c></item>
/// <item>of a video only: <c>thixphoto:TrimStart</c>, <c>thixphoto:TrimEnd</c>, <c>thixphoto:PosterTime</c> (decimal seconds) and <c>thixphoto:Mute</c>
/// (docs/FORMAT.md "Videos") – owned by a video edit alone: a change of marks or development leaves them as they are</item>
/// <item><c>mwg-rs:Regions</c>: the face regions (MWG, as Lightroom, digiKam and MatPhoto write them) with <c>mwg-rs:Name</c> and MatPhoto's
/// <c>thixphoto:NotNames</c>; only the regions of type <c>Face</c> are MatPhoto's – other regions stay as they are, and the element is only written again when the
/// faces changed</item>
/// </list>
/// </summary>
public static class XmpSidecar
{
    public static readonly XNamespace X = "adobe:ns:meta/";
    public static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    public static readonly XNamespace Xmp = "http://ns.adobe.com/xap/1.0/";
    public static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    public static readonly XNamespace Lr = "http://ns.adobe.com/lightroom/1.0/";
    public static readonly XNamespace Crs = "http://ns.adobe.com/camera-raw-settings/1.0/";
    /// <summary>
    /// MatPhoto's own properties (prefix <c>thixphoto</c>). It keeps the old product name for good (Matthix.Apps docs/NAMING.md): sidecars are read by
    /// every MatPhoto – the desktop app and the server – and by the files of years.
    /// </summary>
    public static readonly XNamespace Thix = "https://thixphoto.de/ns/1.0/";

    /// <summary>
    /// What MatPhoto 0.1.108 (and the nightlies of 11 December 2026) wrote by mistake in place of <see cref="Thix"/>. <see cref="Parse"/> reads it as
    /// <see cref="Thix"/> (it wins over the old value: only those versions wrote it, after the old one), so the next write puts the right namespace back.
    /// Never written.
    /// </summary>
    public static readonly XNamespace MisnamedThix = "https://matphoto.de/ns/1.0/";
    public static readonly XNamespace MwgRs = "http://www.metadataworkinggroup.com/schemas/regions/";
    public static readonly XNamespace StArea = "http://ns.adobe.com/xmp/sType/Area#";
    public static readonly XNamespace StDim = "http://ns.adobe.com/xap/1.0/sType/Dimensions#";
    private static readonly XNamespace XmlNs = XNamespace.Xml;

    private static readonly (string Name, Func<DevelopSettings, double> Get, Func<DevelopSettings, double, DevelopSettings> Set, double Min, double Max)[] ToneProperties =
    [
        ("Exposure2012", s => s.Exposure, (s, v) => s with { Exposure = v }, -5, 5),
        ("Contrast2012", s => s.Contrast, (s, v) => s with { Contrast = v }, -100, 100),
        ("Highlights2012", s => s.Highlights, (s, v) => s with { Highlights = v }, -100, 100),
        ("Shadows2012", s => s.Shadows, (s, v) => s with { Shadows = v }, -100, 100),
        ("Whites2012", s => s.Whites, (s, v) => s with { Whites = v }, -100, 100),
        ("Blacks2012", s => s.Blacks, (s, v) => s with { Blacks = v }, -100, 100),
        ("IncrementalTemperature", s => s.Temperature, (s, v) => s with { Temperature = v }, -100, 100),
        ("IncrementalTint", s => s.Tint, (s, v) => s with { Tint = v }, -100, 100),
        ("Vibrance", s => s.Vibrance, (s, v) => s with { Vibrance = v }, -100, 100),
        ("Saturation", s => s.Saturation, (s, v) => s with { Saturation = v }, -100, 100),
        ("Clarity2012", s => s.Clarity, (s, v) => s with { Clarity = v }, -100, 100),
        ("Dehaze", s => s.Dehaze, (s, v) => s with { Dehaze = v }, -100, 100),
        ("Sharpness", s => s.Sharpness, (s, v) => s with { Sharpness = v }, 0, 150),
        ("PostCropVignetteAmount", s => s.Vignette, (s, v) => s with { Vignette = v }, -100, 100),
        ("Texture", s => s.Texture, (s, v) => s with { Texture = v }, -100, 100),
        ("GrainAmount", s => s.Grain, (s, v) => s with { Grain = v }, 0, 100),
        ("LuminanceSmoothing", s => s.NoiseReduction, (s, v) => s with { NoiseReduction = v }, 0, 100),
        ("ColorNoiseReduction", s => s.ColorNoiseReduction, (s, v) => s with { ColorNoiseReduction = v }, 0, 100),
        ("SplitToningShadowHue", s => s.ShadowHue, (s, v) => s with { ShadowHue = v }, 0, 360),
        ("SplitToningShadowSaturation", s => s.ShadowSaturation, (s, v) => s with { ShadowSaturation = v }, 0, 100),
        ("SplitToningHighlightHue", s => s.HighlightHue, (s, v) => s with { HighlightHue = v }, 0, 360),
        ("SplitToningHighlightSaturation", s => s.HighlightSaturation, (s, v) => s with { HighlightSaturation = v }, 0, 100),
        ("SplitToningBalance", s => s.ToningBalance, (s, v) => s with { ToningBalance = v }, -100, 100),
    ];

    /// <summary>MatPhoto's own tools (Lightroom has none of them; it keeps them in the file and ignores them).</summary>
    private static readonly (string Name, Func<DevelopSettings, double> Get, Func<DevelopSettings, double, DevelopSettings> Set, double Min, double Max)[] OwnToneProperties =
    [
        ("Enhance", s => s.Enhance, (s, v) => s with { Enhance = v }, 0, 100),
        ("Sky", s => s.Sky, (s, v) => s with { Sky = v }, 0, 100),
        ("GoldenHour", s => s.GoldenHour, (s, v) => s with { GoldenHour = v }, 0, 100),
        ("Foliage", s => s.Foliage, (s, v) => s with { Foliage = v }, 0, 100),
        ("Glow", s => s.Glow, (s, v) => s with { Glow = v }, 0, 100),
    ];

    /// <summary>The values Adobe writes without a sign (they cannot be negative).</summary>
    private static readonly HashSet<string> UnsignedProperties =
    [
        "Sharpness", "GrainAmount", "LuminanceSmoothing", "ColorNoiseReduction", "SplitToningShadowHue", "SplitToningShadowSaturation", "SplitToningHighlightHue",
        "SplitToningHighlightSaturation", "Enhance", "Sky", "GoldenHour", "Foliage", "Glow",
    ];

    private static readonly (string Name, Func<DevelopSettings, double> Get, Func<DevelopSettings, double, DevelopSettings> Set, double Min, double Max, double Default)[] GeometryProperties =
    [
        ("Angle", s => s.Angle, (s, v) => s with { Angle = v }, -45, 45, 0),
        ("CropLeft", s => s.CropLeft, (s, v) => s with { CropLeft = v }, 0, 1, 0),
        ("CropTop", s => s.CropTop, (s, v) => s with { CropTop = v }, 0, 1, 0),
        ("CropRight", s => s.CropRight, (s, v) => s with { CropRight = v }, 0, 1, 1),
        ("CropBottom", s => s.CropBottom, (s, v) => s with { CropBottom = v }, 0, 1, 1),
    ];

    private static readonly string[] LabelNames = ["", "Red", "Yellow", "Green", "Blue", "Purple"];

    /// <summary>Reads the sidecar of a photo: MatPhoto's own (<c>IMG_0001.CR2.xmp</c>), else Adobe's (<c>IMG_0001.xmp</c>); null when there is none or it cannot be read.</summary>
    public static SidecarContent? Read(string photoPath) => Read(photoPath, out _);

    /// <summary>
    /// Reads the sidecar of a photo like <see cref="Read(string)"/> and says how it went: null with <see cref="SidecarStatus.None"/> is a photo without a
    /// sidecar, null with <see cref="SidecarStatus.Unreadable"/> or <see cref="SidecarStatus.Broken"/> one whose sidecar says something nobody could read now –
    /// what the index knows of it must stay.
    /// </summary>
    public static SidecarContent? Read(string photoPath, out SidecarStatus status)
    {
        var isVideo = MediaFormats.Of(photoPath)?.Kind == MediaKind.Video;
        foreach (var path in new[] { LibraryLayout.SidecarOf(photoPath), LibraryLayout.AdobeSidecarOf(photoPath) })
        {
            if (!File.Exists(path) || (path != LibraryLayout.SidecarOf(photoPath) && !LibraryLayout.MayUseAdobeSidecar(photoPath)))
            {
                continue;
            }

            try
            {
                var document = Parse(File.ReadAllText(path));
                status = SidecarStatus.Read;

                // a photo that has the video properties ignores them (reading rule 4)
                return new SidecarContent(ReadMarks(document), ReadDevelop(document)) { Video = isVideo ? ReadVideo(document) : VideoEdit.Empty };
            }
            catch (XmlException)
            {
                status = SidecarStatus.Broken;
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                status = SidecarStatus.Unreadable;
                return null;
            }
        }

        status = SidecarStatus.None;
        return null;
    }

    /// <summary>
    /// Writes the marks and the development of a photo into its sidecar, keeping every other property of the file. Atomic: a reader never sees half a file.
    /// <paramref name="size"/>: the photo's size upright, which face regions are written for (<c>mwg-rs:AppliedToDimensions</c>).
    /// </summary>
    /// <paramref name="video"/>: the edit of a video (null: its four properties stay as they are – a change of marks or development).
    public static void Write(string photoPath, PhotoMarks marks, DevelopSettings develop, (int Width, int Height)? size = null, VideoEdit? video = null)
    {
        var path = LibraryLayout.SidecarOf(photoPath);
        XDocument? existing = null;
        var source = LibraryLayout.ExistingSidecarOf(photoPath);
        if (source is not null)
        {
            try
            {
                existing = Parse(File.ReadAllText(source));
            }
            catch (XmlException)
            {
                // a broken file is replaced
            }
        }

        var text = Serialize(Update(existing, marks, develop, size, video));
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(temporary, text, new UTF8Encoding(false));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Reads XMP text (a sidecar or the packet of a file).</summary>
    public static XDocument Parse(string text)
    {
        var start = text.IndexOf('<');
        var document = XDocument.Parse(start > 0 ? text[start..] : text, LoadOptions.PreserveWhitespace);
        AdoptMisnamedNamespace(document);
        return document;
    }

    /// <summary>Turns every name in <see cref="MisnamedThix"/> into the same name in <see cref="Thix"/>; its value replaces an old one of that name.</summary>
    private static void AdoptMisnamedNamespace(XDocument document)
    {
        if (document.Root is not { } root)
        {
            return;
        }

        foreach (var element in root.DescendantsAndSelf().ToList())
        {
            foreach (var attribute in element.Attributes().ToList())
            {
                if (attribute.IsNamespaceDeclaration)
                {
                    if (attribute.Value == MisnamedThix.NamespaceName)
                    {
                        var prefix = attribute.Name.LocalName;
                        attribute.Remove();
                        if (prefix == "thixphoto")
                        {
                            element.SetAttributeValue(XNamespace.Xmlns + prefix, Thix.NamespaceName);
                        }
                    }

                    continue;
                }

                if (attribute.Name.Namespace == MisnamedThix)
                {
                    var value = attribute.Value;
                    attribute.Remove();
                    element.SetAttributeValue(Thix + attribute.Name.LocalName, value);
                }
            }

            if (element.Name.Namespace == MisnamedThix)
            {
                var name = Thix + element.Name.LocalName;
                foreach (var old in element.Parent?.Elements(name).ToList() ?? [])
                {
                    old.Remove();
                }

                element.Name = name;
            }
        }
    }

    public static PhotoMarks ReadMarks(XDocument document)
    {
        var descriptions = Descriptions(document).ToList();
        var ratingText = Simple(descriptions, Xmp + "Rating");
        var rating = double.TryParse(ratingText, NumberStyles.Float, CultureInfo.InvariantCulture, out var stars) && double.IsFinite(stars)
            ? (int)Math.Round(Math.Clamp(stars, -1, 5)) : 0;
        var flag = Simple(descriptions, Thix + "Flag") switch
        {
            "pick" => PhotoFlag.Pick,
            "reject" => PhotoFlag.Reject,
            "none" => PhotoFlag.None,
            _ => rating < 0 ? PhotoFlag.Reject : PhotoFlag.None,
        };

        var hierarchical = Array(descriptions, Lr + "hierarchicalSubject");
        var flat = Array(descriptions, Dc + "subject");
        var keywords = new List<string>(hierarchical);

        // a flat keyword that is a part of a hierarchical one is that one (Lightroom writes both)
        foreach (var keyword in flat)
        {
            if (!keywords.Any(known => known.Split('|').Contains(keyword, StringComparer.OrdinalIgnoreCase)))
            {
                keywords.Add(keyword);
            }
        }

        return new PhotoMarks
        {
            Rating = Math.Clamp(rating, 0, 5),
            Flag = flag,
            Label = LabelOf(Simple(descriptions, Xmp + "Label")),
            Keywords = [.. keywords.Where(keyword => keyword.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)],
            Title = Array(descriptions, Dc + "title").FirstOrDefault() ?? "",
            Caption = Array(descriptions, Dc + "description").FirstOrDefault() ?? "",
            Creator = Array(descriptions, Dc + "creator").FirstOrDefault() ?? "",
            Copyright = Array(descriptions, Dc + "rights").FirstOrDefault() ?? "",
            Faces = ReadFaces(descriptions),

            // the moment of the rejection counts only while the photo is rejected (another program may have taken the flag away and left it)
            RejectedAt = flag == PhotoFlag.Reject ? ParseMoment(Simple(descriptions, Thix + "RejectedAt")) : null,
        };
    }

    /// <summary>
    /// <c>thixphoto:RejectedAt</c>: ISO 8601 with its offset (<c>2026-12-09T10:15:00Z</c>), in UTC and whole seconds; anything else – also a time without an
    /// offset – is none, never an exception.
    /// </summary>
    public static DateTimeOffset? ParseMoment(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 40)
        {
            return null;
        }

        var trimmed = text.Trim();
        var hasOffset = trimmed.EndsWith('Z') || trimmed.EndsWith('z') || (trimmed.Length > 6 && trimmed[^6] is '+' or '-' && trimmed[^3] == ':');
        return hasOffset && DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var moment)
            ? PhotoMarks.WholeSeconds(moment)
            : null;
    }

    /// <summary>A moment as <c>thixphoto:RejectedAt</c> is written: <c>2026-12-09T10:15:00Z</c>.</summary>
    public static string FormatMoment(DateTimeOffset moment) => moment.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static DevelopSettings ReadDevelop(XDocument document)
    {
        var descriptions = Descriptions(document).ToList();
        var settings = DevelopSettings.Default;
        foreach (var (name, _, set, min, max) in ToneProperties)
        {
            if (Number(descriptions, Crs + name) is { } value)
            {
                settings = set(settings, Math.Clamp(value, min, max));
            }
        }

        foreach (var (name, _, set, min, max) in OwnToneProperties)
        {
            if (Number(descriptions, Thix + name) is { } value)
            {
                settings = set(settings, Math.Clamp(value, min, max));
            }
        }

        foreach (var (name, _, set, min, max, _) in GeometryProperties)
        {
            if (Number(descriptions, Thix + name) is { } value)
            {
                settings = set(settings, Math.Clamp(value, min, max));
            }
        }

        return settings with
        {
            Grayscale = string.Equals(Simple(descriptions, Crs + "ConvertToGrayscale"), "True", StringComparison.OrdinalIgnoreCase),
            Rotation = (int)(Number(descriptions, Thix + "Rotation") ?? 0) & 3,
            FlipHorizontal = string.Equals(Simple(descriptions, Thix + "FlipHorizontal"), "True", StringComparison.OrdinalIgnoreCase),
        };
    }

    /// <summary>
    /// The sidecar with these marks and this development: the properties MatPhoto owns are replaced, every other one stays. <paramref name="video"/>: the
    /// four video properties replaced in every form and every description (null: they stay byte for byte – they belong to a video edit alone).
    /// </summary>
    public static XDocument Update(XDocument? existing, PhotoMarks marks, DevelopSettings develop, (int Width, int Height)? size = null, VideoEdit? video = null)
    {
        var document = existing ?? NewDocument();
        var descriptions = Descriptions(document).ToList();
        if (descriptions.Count == 0)
        {
            var rdf = document.Descendants(Rdf + "RDF").FirstOrDefault();
            if (rdf is null)
            {
                document = NewDocument();
                rdf = document.Descendants(Rdf + "RDF").First();
            }

            rdf.Add(new XElement(Rdf + "Description", new XAttribute(Rdf + "about", "")));
            descriptions = Descriptions(document).ToList();
        }

        var owned = new List<XName> { Xmp + "Rating", Xmp + "Label", Dc + "subject", Lr + "hierarchicalSubject", Dc + "title", Dc + "description", Dc + "creator",
            Dc + "rights", Crs + "ConvertToGrayscale", Thix + "Flag", Thix + "RejectedAt", Thix + "Rotation", Thix + "FlipHorizontal" };
        owned.AddRange(ToneProperties.Select(property => Crs + property.Name));
        owned.AddRange(OwnToneProperties.Select(property => Thix + property.Name));
        owned.AddRange(GeometryProperties.Select(property => Thix + property.Name));
        foreach (var description in descriptions)
        {
            foreach (var name in owned)
            {
                description.Attribute(name)?.Remove();
                description.Elements(name).Remove();
            }
        }

        var target = descriptions[0];
        EnsureNamespace(target, "xmp", Xmp);
        EnsureNamespace(target, "dc", Dc);
        EnsureNamespace(target, "lr", Lr);
        EnsureNamespace(target, "crs", Crs);
        EnsureNamespace(target, "thixphoto", Thix);

        var rating = marks.Flag == PhotoFlag.Reject && marks.Rating == 0 ? -1 : marks.Rating;
        if (rating != 0)
        {
            target.SetAttributeValue(Xmp + "Rating", rating.ToString(CultureInfo.InvariantCulture));
        }

        if (marks.Label != ColorLabel.None)
        {
            target.SetAttributeValue(Xmp + "Label", LabelName(marks.Label));
        }

        if (marks.Flag != PhotoFlag.None)
        {
            target.SetAttributeValue(Thix + "Flag", marks.Flag == PhotoFlag.Pick ? "pick" : "reject");
        }

        if (marks.Flag == PhotoFlag.Reject && marks.RejectedAt is { } rejectedAt)
        {
            target.SetAttributeValue(Thix + "RejectedAt", FormatMoment(rejectedAt));
        }

        foreach (var (name, get, _, _, _) in ToneProperties)
        {
            var value = get(develop);
            if (value != 0)
            {
                target.SetAttributeValue(Crs + name, FormatNumber(Crs + name, value));
            }
        }

        foreach (var (name, get, _, _, _) in OwnToneProperties)
        {
            var value = get(develop);
            if (value != 0)
            {
                target.SetAttributeValue(Thix + name, FormatNumber(Thix + name, value));
            }
        }

        if (develop.Grayscale)
        {
            target.SetAttributeValue(Crs + "ConvertToGrayscale", "True");
        }

        if (develop.Rotation != 0)
        {
            target.SetAttributeValue(Thix + "Rotation", develop.Rotation.ToString(CultureInfo.InvariantCulture));
        }

        if (develop.FlipHorizontal)
        {
            target.SetAttributeValue(Thix + "FlipHorizontal", "True");
        }

        foreach (var (name, get, _, _, _, defaultValue) in GeometryProperties)
        {
            var value = get(develop);
            if (Math.Abs(value - defaultValue) > 0.00001)
            {
                target.SetAttributeValue(Thix + name, Math.Round(value, 5).ToString(CultureInfo.InvariantCulture));
            }
        }

        // keywords: the flat list for every program, the hierarchy for Lightroom
        if (marks.Keywords.Count > 0)
        {
            var flat = marks.Keywords.SelectMany(keyword => keyword.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            target.Add(ArrayElement(Dc + "subject", "Bag", flat));
            if (marks.Keywords.Any(keyword => keyword.Contains('|')))
            {
                target.Add(ArrayElement(Lr + "hierarchicalSubject", "Bag", marks.Keywords));
            }
        }

        AddAlternative(target, Dc + "title", marks.Title);
        AddAlternative(target, Dc + "description", marks.Caption);
        if (marks.Creator.Length > 0)
        {
            target.Add(ArrayElement(Dc + "creator", "Seq", [marks.Creator]));
        }

        AddAlternative(target, Dc + "rights", marks.Copyright);
        if (!ReadFaces(descriptions).SequenceEqual(marks.Faces))
        {
            WriteFaces(descriptions, target, marks.Faces, size);
        }

        if (video is not null)
        {
            WriteVideo(descriptions, target, video);
        }

        return document;
    }

    // ---- Videos ----------------------------------------------------------------------------------------------------

    /// <summary>The four properties of a video edit.</summary>
    private static readonly XName[] VideoProperties = [Thix + "TrimStart", Thix + "TrimEnd", Thix + "PosterTime", Thix + "Mute"];

    /// <summary>The largest time read: 24 h (more counts as absent).</summary>
    private const int MaxVideoMs = 86_400_000;

    /// <summary>
    /// What a person set on a video: <c>thixphoto:TrimStart</c>, <c>TrimEnd</c>, <c>PosterTime</c> in decimal seconds (strict: <see cref="ParseSeconds"/>) and
    /// <c>thixphoto:Mute</c> <c>True</c> – as attributes or elements of any description.
    /// </summary>
    public static VideoEdit ReadVideo(XDocument document)
    {
        var descriptions = Descriptions(document).ToList();
        return new VideoEdit
        {
            TrimStartMs = ParseSeconds(Simple(descriptions, Thix + "TrimStart")) ?? 0,
            TrimEndMs = ParseSeconds(Simple(descriptions, Thix + "TrimEnd")),
            PosterTimeMs = ParseSeconds(Simple(descriptions, Thix + "PosterTime")),
            Mute = string.Equals(Simple(descriptions, Thix + "Mute"), "True", StringComparison.OrdinalIgnoreCase),
        };
    }

    /// <summary>
    /// The strict number of the video properties – ONE rule in both apps, one table test (VideoFormatTests; MatPhoto has the same table): the trimmed text
    /// must match <c>^[0-9]{1,5}(\.[0-9]{1,9})?$</c> (leading zeros count as digits), rounded half away from zero to the millisecond; anything else – a sign,
    /// an exponent, NaN, a comma, nothing, more digits – and more than 86,400,000 ms count as absent (null). It never throws: five digits and nine decimals
    /// stay far inside a decimal.
    /// </summary>
    public static int? ParseSeconds(string? text)
    {
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value) || !SecondsPattern.IsMatch(value)
            || !decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds))
        {
            return null;
        }

        var milliseconds = Math.Round(seconds * 1000, MidpointRounding.AwayFromZero);
        return milliseconds > MaxVideoMs ? null : (int)milliseconds;
    }

    /// <summary>The text of a time of the video properties (after trimming; <c>\z</c>: no line break may follow, as in a JavaScript <c>$</c>).</summary>
    private static readonly System.Text.RegularExpressions.Regex SecondsPattern = new("^[0-9]{1,5}(\\.[0-9]{1,9})?\\z",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Milliseconds as the video properties write them: seconds with at most three decimals, trailing zeros dropped (<c>1.2</c>, <c>45</c>, <c>0.033</c>).</summary>
    public static string FormatSeconds(int milliseconds) => (Math.Max(0, milliseconds) / 1000m).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>The four video properties: gone from every description and form, then written as attributes of the first one when they say something.</summary>
    private static void WriteVideo(List<XElement> descriptions, XElement target, VideoEdit video)
    {
        foreach (var description in descriptions)
        {
            foreach (var name in VideoProperties)
            {
                description.Attribute(name)?.Remove();
                description.Elements(name).Remove();
            }
        }

        if (video.TrimStartMs > 0)
        {
            target.SetAttributeValue(Thix + "TrimStart", FormatSeconds(video.TrimStartMs));
        }

        if (video.TrimEndMs is { } end)
        {
            target.SetAttributeValue(Thix + "TrimEnd", FormatSeconds(end));
        }

        if (video.PosterTimeMs is { } poster)
        {
            target.SetAttributeValue(Thix + "PosterTime", FormatSeconds(poster));
        }

        if (video.Mute)
        {
            target.SetAttributeValue(Thix + "Mute", "True");
        }
    }

    // ---- Face regions (MWG) ----------------------------------------------------------------------------------------

    /// <summary>
    /// The face regions of a sidecar: <c>mwg-rs:Regions/mwg-rs:RegionList/rdf:Bag/rdf:li</c> of <c>mwg-rs:Type</c> Face whose <c>mwg-rs:Area</c> is normalized –
    /// its x and y are the centre of the region – turned into boxes from the top left. Properties may be attributes or elements (Lightroom writes both forms).
    /// The regions are taken relative to the photo upright (its EXIF orientation applied), as Lightroom and digiKam show them.
    /// </summary>
    public static IReadOnlyList<FaceRegion> ReadFaces(IEnumerable<XElement> descriptions)
    {
        var faces = new List<FaceRegion>();
        foreach (var item in RegionItems(descriptions))
        {
            if (!IsFace(item) || item.Element(MwgRs + "Area") is not { } area)
            {
                continue;
            }

            var unit = Value(area, StArea + "unit");
            if (unit is not null && !unit.Equals("normalized", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            double? Number(XName name) =>
                double.TryParse(Value(area, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
            if (Number(StArea + "x") is not { } cx || Number(StArea + "y") is not { } cy || Number(StArea + "w") is not { } w || Number(StArea + "h") is not { } h
                || w <= 0 || h <= 0)
            {
                continue;
            }

            w = Math.Min(w, 1);
            h = Math.Min(h, 1);
            var notNames = item.Element(Thix + "NotNames")?.Descendants(Rdf + "li").Select(li => li.Value.Trim()).Where(name => name.Length > 0).ToList() ?? [];
            faces.Add(new FaceRegion
            {
                X = Math.Round(Math.Clamp(cx - w / 2, 0, 1 - w), 4),
                Y = Math.Round(Math.Clamp(cy - h / 2, 0, 1 - h), 4),
                Width = Math.Round(w, 4),
                Height = Math.Round(h, 4),
                Name = (Value(item, MwgRs + "Name") ?? "").Trim(),
                NotNames = notNames,
            });
        }

        return faces;
    }

    /// <summary>The regions of the sidecar: each <c>rdf:li</c>, as the element that holds its properties.</summary>
    private static IEnumerable<XElement> RegionItems(IEnumerable<XElement> descriptions) =>
        descriptions.Select(description => description.Element(MwgRs + "Regions")).OfType<XElement>()
            .SelectMany(regions => (regions.Element(Rdf + "Description") ?? regions).Elements(MwgRs + "RegionList"))
            .SelectMany(list => list.Elements().Elements(Rdf + "li"))
            .Select(li => li.Element(Rdf + "Description") ?? li);

    private static bool IsFace(XElement item) => string.Equals(Value(item, MwgRs + "Type"), "Face", StringComparison.OrdinalIgnoreCase);

    /// <summary>A property of a struct: an attribute or an element.</summary>
    private static string? Value(XElement element, XName name) => element.Attribute(name)?.Value ?? element.Element(name)?.Value;

    /// <summary>The face regions written anew: the regions of other types and the dimensions they were made for stay, the faces are these.</summary>
    private static void WriteFaces(List<XElement> descriptions, XElement target, IReadOnlyList<FaceRegion> faces, (int Width, int Height)? size)
    {
        var others = new List<XElement>();
        XElement? dimensions = null;
        foreach (var regions in descriptions.Select(description => description.Element(MwgRs + "Regions")).OfType<XElement>().ToList())
        {
            var holder = regions.Element(Rdf + "Description") ?? regions;
            dimensions ??= holder.Element(MwgRs + "AppliedToDimensions");
            others.AddRange(holder.Elements(MwgRs + "RegionList").SelectMany(list => list.Elements().Elements(Rdf + "li"))
                .Where(li => !IsFace(li.Element(Rdf + "Description") ?? li)));
            regions.Remove();
        }

        if (faces.Count == 0 && others.Count == 0)
        {
            return;
        }

        EnsureNamespace(target, "mwg-rs", MwgRs);
        EnsureNamespace(target, "stArea", StArea);
        EnsureNamespace(target, "stDim", StDim);
        if (size is { Width: > 0, Height: > 0 } known)
        {
            dimensions = new XElement(MwgRs + "AppliedToDimensions", new XAttribute(StDim + "w", known.Width), new XAttribute(StDim + "h", known.Height),
                new XAttribute(StDim + "unit", "pixel"));
        }

        static string Format(double value) => Math.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);
        var items = others.Select(li => new XElement(li)).ToList();
        foreach (var face in faces)
        {
            var description = new XElement(Rdf + "Description");
            if (face.Name.Length > 0)
            {
                description.Add(new XAttribute(MwgRs + "Name", face.Name));
            }

            description.Add(new XAttribute(MwgRs + "Type", "Face"));
            description.Add(new XElement(MwgRs + "Area",
                new XAttribute(StArea + "x", Format(face.X + face.Width / 2)), new XAttribute(StArea + "y", Format(face.Y + face.Height / 2)),
                new XAttribute(StArea + "w", Format(face.Width)), new XAttribute(StArea + "h", Format(face.Height)), new XAttribute(StArea + "unit", "normalized")));
            if (face.NotNames.Count > 0)
            {
                description.Add(ArrayElement(Thix + "NotNames", "Bag", face.NotNames));
            }

            items.Add(new XElement(Rdf + "li", description));
        }

        target.Add(new XElement(MwgRs + "Regions", new XAttribute(Rdf + "parseType", "Resource"),
            dimensions is null ? null : new XElement(dimensions),
            new XElement(MwgRs + "RegionList", new XElement(Rdf + "Bag", items))));
    }

    /// <summary>The text of a sidecar, as Adobe writes it (an xpacket, indented).</summary>
    public static string Serialize(XDocument document)
    {
        var root = document.Root!;
        var settings = new XmlWriterSettings { OmitXmlDeclaration = true, Indent = true, IndentChars = " ", Encoding = new UTF8Encoding(false) };
        var builder = new StringBuilder();
        builder.Append("<?xpacket begin=\"﻿\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n");
        var clean = new XElement(root);
        foreach (var text in clean.DescendantNodes().OfType<XText>().Where(text => string.IsNullOrWhiteSpace(text.Value)).ToList())
        {
            text.Remove();
        }

        using (var writer = XmlWriter.Create(builder, settings))
        {
            clean.WriteTo(writer);
        }

        builder.Append("\n<?xpacket end=\"w\"?>\n");
        return builder.ToString().Replace("\r\n", "\n");
    }

    public static ColorLabel LabelOf(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "red" or "rot" => ColorLabel.Red,
        "yellow" or "gelb" => ColorLabel.Yellow,
        "green" or "grün" or "gruen" => ColorLabel.Green,
        "blue" or "blau" => ColorLabel.Blue,
        "purple" or "violett" or "lila" => ColorLabel.Purple,
        _ => ColorLabel.None,
    };

    public static string LabelName(ColorLabel label) => LabelNames[(int)label];

    private static XDocument NewDocument() => new(
        new XElement(X + "xmpmeta",
            new XAttribute(XNamespace.Xmlns + "x", X),
            new XAttribute(X + "xmptk", "MatPhoto"),
            new XElement(Rdf + "RDF",
                new XAttribute(XNamespace.Xmlns + "rdf", Rdf),
                new XElement(Rdf + "Description", new XAttribute(Rdf + "about", "")))));

    private static IEnumerable<XElement> Descriptions(XDocument document) => document.Descendants(Rdf + "Description");

    private static void EnsureNamespace(XElement element, string prefix, XNamespace ns)
    {
        if (element.GetNamespaceOfPrefix(prefix) is null && element.GetPrefixOfNamespace(ns) is null)
        {
            element.SetAttributeValue(XNamespace.Xmlns + prefix, ns.NamespaceName);
        }
    }

    /// <summary>A simple property: an attribute or an element of a description.</summary>
    private static string? Simple(IEnumerable<XElement> descriptions, XName name)
    {
        foreach (var description in descriptions)
        {
            if (description.Attribute(name) is { } attribute)
            {
                return attribute.Value.Trim();
            }

            if (description.Element(name) is { } element && !element.HasElements)
            {
                return element.Value.Trim();
            }
        }

        return null;
    }

    /// <summary>A number of a property – null for anything else, also NaN and infinity (a garbage value never reaches the development).</summary>
    private static double? Number(IEnumerable<XElement> descriptions, XName name) =>
        Simple(descriptions, name) is { } text && double.TryParse(text.TrimStart('+'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) ? value : null;

    /// <summary>The items of an array property (Bag, Seq, Alt), or a simple value as one item.</summary>
    private static List<string> Array(IEnumerable<XElement> descriptions, XName name)
    {
        foreach (var description in descriptions)
        {
            if (description.Element(name) is { } element)
            {
                var items = element.Descendants(Rdf + "li").Select(item => item.Value.Trim()).Where(item => item.Length > 0).ToList();
                if (items.Count == 0 && !element.HasElements && element.Value.Trim().Length > 0)
                {
                    items.Add(element.Value.Trim());
                }

                // an Alt: the default language first
                var alternative = element.Element(Rdf + "Alt")?.Elements(Rdf + "li").FirstOrDefault(item => (string?)item.Attribute(XmlNs + "lang") == "x-default");
                if (alternative is not null && alternative.Value.Trim().Length > 0)
                {
                    items.Remove(alternative.Value.Trim());
                    items.Insert(0, alternative.Value.Trim());
                }

                return items;
            }

            if (description.Attribute(name) is { } attribute && attribute.Value.Trim().Length > 0)
            {
                return [attribute.Value.Trim()];
            }
        }

        return [];
    }

    private static XElement ArrayElement(XName name, string kind, IEnumerable<string> items) =>
        new(name, new XElement(Rdf + kind, items.Select(item => new XElement(Rdf + "li", item))));

    private static void AddAlternative(XElement target, XName name, string value)
    {
        if (value.Length > 0)
        {
            target.Add(new XElement(name, new XElement(Rdf + "Alt", new XElement(Rdf + "li", new XAttribute(XmlNs + "lang", "x-default"), value))));
        }
    }

    /// <summary>Numbers as Adobe writes them: the exposure with a sign and two decimals, the sliders as whole numbers with a sign.</summary>
    private static string FormatNumber(XName name, double value)
    {
        if (name == Crs + "Exposure2012")
        {
            return value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);
        }

        if (UnsignedProperties.Contains(name.LocalName))
        {
            return Math.Round(value).ToString(CultureInfo.InvariantCulture);
        }

        return Math.Round(value).ToString("+0;-0;0", CultureInfo.InvariantCulture);
    }
}

using System.Text.RegularExpressions;
using SkiaSharp;
using MatPhoto.Core.Imaging;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Business;

/// <summary>
/// The looks of MatPhoto (Entwickeln › Looks, Schnellentwicklung): named developments in groups to put on a photo with one click and a strength; the ones that
/// suit a photo (by its keywords, title, description and album – as a person or the AI wrote them – and by what the analysis of the photo finds); and small
/// previews of a photo with every look. A look changes tone and colour only: the crop and turn of the photo stay.
/// </summary>
public static partial class LookService
{
    /// <summary>The group of the looks that suit the photo shown.</summary>
    public static string ForThisPhoto => T("Für dieses Foto", "For this photo");

    /// <summary>Words that only look like one of <see cref="Recommend"/>'s (Weihnachten is no night, Nachtisch no night, Gründung nothing green): left out.</summary>
    private static readonly string[] Misleading = ["weihnacht", "fastnacht", "fasnacht", "nachtisch", "gründ"];

    /// <summary>What separates words: everything that is no letter.</summary>
    [GeneratedRegex(@"[^\p{L}]+")]
    private static partial Regex WordPattern();

    public static IReadOnlyList<string> Groups => [T("Wesentlich", "Essentials"), T("Landschaft", "Landscape"), T("Stimmung", "Mood"), T("Film", "Film"), T("Schwarzweiß", "Black & white"), T("Porträt", "Portrait")];

    private static readonly Dictionary<bool, IReadOnlyList<Look>> Made = [];

    /// <summary>The looks, in the language in force (made once per language: never in the one that happened to be asked first).</summary>
    public static IReadOnlyList<Look> All
    {
        get
        {
            lock (Made)
            {
                return Made.TryGetValue(IsGerman, out var looks) ? looks : Made[IsGerman] = MakeLooks();
            }
        }
    }

    private static IReadOnlyList<Look> MakeLooks() =>
    [
        new("auto", T("Automatisch", "Auto"), T("Wesentlich", "Essentials"), T("Verstärken: Licht, Farbe und Details, wie das Foto sie braucht.", "Enhance: light, color and detail as the photo needs them."), new DevelopSettings { Enhance = 60 }),
        new("crisp", T("Klar und kräftig", "Crisp and vivid"), T("Wesentlich", "Essentials"), T("Mehr Kontrast, Struktur und Farbe.", "More contrast, texture and color."),
            new DevelopSettings { Enhance = 30, Contrast = 12, Texture = 20, Clarity = 8, Vibrance = 15 }),
        new("soft", T("Sanft", "Gentle"), T("Wesentlich", "Essentials"), T("Weiche Übergänge, helle Tiefen, ein zarter Schein.", "Smooth transitions, bright shadows, a delicate glow."),
            new DevelopSettings { Contrast = -15, Highlights = -20, Shadows = 20, Texture = -15, Glow = 12 }),
        new("brighten", T("Aufhellen", "Brighten"), T("Wesentlich", "Essentials"), T("Für zu dunkle Fotos: heller, ohne dass die Lichter ausbrennen.", "For photos that are too dark: brighter without blowing out the highlights."),
            new DevelopSettings { Exposure = 0.45, Shadows = 35, Highlights = -20, Vibrance = 8 }),

        new("dramatic-sky", T("Dramatischer Himmel", "Dramatic sky"), T("Landschaft", "Landscape"), T("Ein tieferer, satterer Himmel und mehr Struktur.", "A deeper, richer sky and more texture."),
            new DevelopSettings { Sky = 70, Contrast = 15, Dehaze = 12, Texture = 15, Vibrance = 10 }),
        new("golden-hour", T("Goldene Stunde", "Golden hour"), T("Landschaft", "Landscape"), T("Das warme Licht des Abends mit einem leichten Schein.", "The warm light of the evening with a slight glow."),
            new DevelopSettings { GoldenHour = 60, Glow = 15, Vibrance = 12, Shadows = 10 }),
        new("lush-green", T("Sattes Grün", "Lush green"), T("Landschaft", "Landscape"), T("Frisches Laub, grüne Wiesen und Wälder.", "Fresh leaves, green meadows and forests."),
            new DevelopSettings { Foliage = 65, Vibrance = 12, Texture = 12, Clarity = 6 }),
        new("clear-view", T("Klare Fernsicht", "Clear view"), T("Landschaft", "Landscape"), T("Dunst weg, klare Berge und Horizonte.", "Haze gone, clear mountains and horizons."),
            new DevelopSettings { Dehaze = 35, Sky = 30, Texture = 15, Contrast = 8 }),

        new("blue-hour", T("Blaue Stunde", "Blue hour"), T("Stimmung", "Mood"), T("Kühles, ruhiges Licht nach Sonnenuntergang.", "Cool, calm light after sunset."),
            new DevelopSettings { Temperature = -22, Exposure = -0.15, Contrast = 10, ShadowHue = 220, ShadowSaturation = 35, HighlightHue = 200, HighlightSaturation = 15 }),
        new("warm-evening", T("Warmer Abend", "Warm evening"), T("Stimmung", "Mood"), T("Warme Tiefen und goldene Lichter.", "Warm shadows and golden highlights."),
            new DevelopSettings { Temperature = 18, Glow = 10, ShadowHue = 25, ShadowSaturation = 25, HighlightHue = 42, HighlightSaturation = 30 }),
        new("cinema", T("Kino", "Cinema"), T("Stimmung", "Mood"), T("Blaugrüne Schatten, warme Haut – wie im Film.", "Teal shadows, warm skin – like in the movies."),
            new DevelopSettings { Contrast = 20, Saturation = -12, Blacks = -8, Vignette = -20, ShadowHue = 190, ShadowSaturation = 40, HighlightHue = 32, HighlightSaturation = 32 }),
        new("dreamy", T("Verträumt", "Dreamy"), T("Stimmung", "Mood"), T("Viel Schein, weiche Farben.", "Lots of glow, soft colors."),
            new DevelopSettings { Glow = 45, Contrast = -12, Highlights = -15, Saturation = -10, Texture = -15, HighlightHue = 330, HighlightSaturation = 12 }),
        new("winter-light", T("Winterlicht", "Winter light"), T("Stimmung", "Mood"), T("Klarer, kühler Schnee und ein frischer Himmel.", "Clear, cool snow and a fresh sky."),
            new DevelopSettings { Temperature = -15, Exposure = 0.2, Highlights = -25, Sky = 30, Vibrance = 10, HighlightHue = 205, HighlightSaturation = 10 }),

        new("analog", T("Analog", "Analog"), T("Film", "Film"), T("Weiche Schwärzen, leises Korn, gedeckte Farben.", "Soft blacks, subtle grain, muted colors."),
            new DevelopSettings { Grain = 30, Contrast = -6, Blacks = 25, Saturation = -15, ShadowHue = 200, ShadowSaturation = 15, HighlightHue = 45, HighlightSaturation = 15 }),
        new("instant", T("Sofortbild", "Instant"), T("Film", "Film"), T("Warm, flau und mit dunklen Ecken.", "Warm, faded and with dark corners."),
            new DevelopSettings { Grain = 18, Temperature = 15, Blacks = 30, Highlights = -20, Vignette = -25, Saturation = -10, Contrast = 8 }),
        new("summer-film", T("Sommerfilm", "Summer film"), T("Film", "Film"), T("Kräftige, warme Farben mit Korn.", "Vivid, warm colors with grain."),
            new DevelopSettings { Temperature = 12, Vibrance = 22, Grain = 15, Contrast = 10, HighlightHue = 50, HighlightSaturation = 18 }),

        new("bw-classic", T("Klassisch", "Classic"), T("Schwarzweiß", "Black & white"), T("Schwarzweiß mit klaren Tönen.", "Black and white with clear tones."), new DevelopSettings { Grayscale = true, Contrast = 20, Texture = 15 }),
        new("bw-hard", T("Hart", "Hard"), T("Schwarzweiß", "Black & white"), T("Tiefe Schwärzen, viel Struktur, Korn.", "Deep blacks, lots of texture, grain."),
            new DevelopSettings { Grayscale = true, Contrast = 50, Clarity = 30, Blacks = -20, Grain = 20 }),
        new("bw-soft", T("Weich", "Soft"), T("Schwarzweiß", "Black & white"), T("Helle, leuchtende Grautöne.", "Bright, glowing grays."),
            new DevelopSettings { Grayscale = true, Contrast = -10, Glow = 30, Highlights = -20, Shadows = 15 }),
        new("sepia", T("Sepia", "Sepia"), T("Schwarzweiß", "Black & white"), T("Warme Brauntöne wie auf alten Abzügen.", "Warm browns like on old prints."),
            new DevelopSettings { Grayscale = true, Contrast = 8, ShadowHue = 30, ShadowSaturation = 40, HighlightHue = 42, HighlightSaturation = 25 }),

        new("portrait-soft", T("Weiche Haut", "Smooth skin"), T("Porträt", "Portrait"), T("Feine Strukturen im ganzen Bild geglättet, warm und leuchtend.", "Fine textures smoothed across the whole picture, warm and glowing."),
            new DevelopSettings { Texture = -30, Clarity = -10, Temperature = 6, Glow = 12, Vibrance = 8 }),
        new("portrait-bright", T("Strahlend", "Radiant"), T("Porträt", "Portrait"), T("Hell und frisch, ein Hauch goldenes Licht.", "Bright and fresh, a touch of golden light."),
            new DevelopSettings { Exposure = 0.25, Shadows = 20, Highlights = -15, Vibrance = 12, Texture = -10, GoldenHour = 15 }),
    ];

    public static Look? Find(string key) => All.FirstOrDefault(look => look.Key == key);

    /// <summary>
    /// The settings of a photo with a look at a strength (0 to 1): from <paramref name="before"/> (what the photo had before the look) towards the look's tone on
    /// the photo's crop and turn.
    /// </summary>
    public static DevelopSettings Apply(DevelopSettings before, DevelopSettings look, double strength) =>
        DevelopService.Validate(before.Blend(before.WithToneOf(look), strength));

    /// <summary>Puts a look on photos at full strength (Schnellentwicklung, also many at once): its tone; the crop and turn of each photo stay.</summary>
    public static Task ApplyAsync(IReadOnlyCollection<long> ids, string key, CancellationToken cancellationToken = default)
    {
        var look = Find(key) ?? throw new BusinessException(T("Diesen Look gibt es nicht.", "This look doesn’t exist."));
        return DevelopService.ChangeAsync(ids, current => current.WithToneOf(look.Settings), cancellationToken);
    }

    /// <summary>
    /// The looks that suit a photo, the best first (at most four): by the words of its keywords, title, description and album (sunset → Goldene Stunde, forest →
    /// Sattes Grün …), then by what the analysis found (dark → Aufhellen, flat → Klar und kräftig, much sky → Dramatischer Himmel), and Automatisch.
    /// </summary>
    /// <remarks>
    /// The texts are cut into words (letters only: "Reise|Portugal|Lissabon", "2024/2024.12.24 Weihnachten"). A word of the lists below matches a whole word;
    /// <c>*see</c> also a German compound that ends with it (Badesee, Ostsee), <c>schnee*</c> also a word that starts with it (Schneemann; plurals like Wolken)
    /// – never the inside of a word (eis in Reise, nacht in Weihnachten, tree in street). The stars are set per word: no end for laub (Urlaub), eis (Kreis),
    /// berg (Nürnberg), moon (Honeymoon); no start for park (Parkplatz), meer (Meerschweinchen). Two words ("blaue stunde") match the two in a row.
    /// </remarks>
    public static IReadOnlyList<Look> Recommend(PhotoRecord photo, ImageStatistics? statistics)
    {
        var text = string.Join(' ', [.. photo.Marks.Keywords, photo.Marks.Title, photo.Marks.Caption, photo.AlbumPath]).ToLowerInvariant();
        var words = WordPattern().Split(text).Where(word => word.Length > 0 && !Misleading.Any(start => word.StartsWith(start, StringComparison.Ordinal))).ToArray();
        var line = " " + string.Join(' ', words) + " ";
        var keys = new List<string>();
        bool Matches(string word, string stem)
        {
            var compound = stem.StartsWith('*');
            var start = stem.EndsWith('*');
            stem = stem.Trim('*');
            return word == stem || (compound && word.EndsWith(stem, StringComparison.Ordinal)) || (start && word.StartsWith(stem, StringComparison.Ordinal));
        }

        bool Has(params string[] stems) => stems.Any(stem => stem.Contains(' ')
            ? line.Contains(" " + stem + " ", StringComparison.Ordinal)
            : words.Any(word => Matches(word, stem)));
        void Suggest(string key)
        {
            if (!keys.Contains(key))
            {
                keys.Add(key);
            }
        }

        if (Has("*sonnenuntergang*", "*sonnenuntergänge", "*sonnenaufgang*", "*sonnenaufgänge", "*abend*", "*dämmerung", "sunset*", "sunrise*", "golden*"))
        {
            Suggest("golden-hour");
            Suggest("warm-evening");
        }

        if (Has("*nacht*", "*nächte", "*mond*", "blaue stunde", "night*", "midnight", "moon*"))
        {
            Suggest("blue-hour");
        }

        if (Has("*schnee*", "*winter*", "eis", "*glatteis", "snow*"))
        {
            Suggest("winter-light");
        }

        if (Has("*porträt*", "portrait*", "*gesicht*", "person", "personen", "*menschen*", "*hochzeit*", "*familie*", "*kind", "kinder*", "*baby*", "face*",
                "wedding*"))
        {
            Suggest("portrait-soft");
            Suggest("portrait-bright");
        }

        if (Has("*wald*", "*wälder", "*baum*", "*bäume*", "*wiese*", "laub*", "*herbstlaub", "*grün*", "*garten*", "*park", "*parks", "forest*", "tree*",
                "meadow*"))
        {
            Suggest("lush-green");
        }

        if (Has("*himmel*", "*wolke*", "*see", "*meer", "meeres*", "*strand*", "*küste*", "berg*", "*landschaft*", "*horizont*", "sky", "skies", "cloud*", "sea",
                "seas", "lake*", "mountain*", "beach*"))
        {
            Suggest("dramatic-sky");
        }

        if (Has("*stadt*", "*städte*", "*straße*", "*strasse*", "*gebäude*", "*architektur*", "city*", "cities", "street*", "building*"))
        {
            Suggest("cinema");
        }

        if (statistics is { } found)
        {
            if (found.Median < 0.3)
            {
                Suggest("brighten");
            }

            if (found.P90 - found.P10 < 0.45)
            {
                Suggest("crisp");
            }

            if (found.SkyShare > 0.12)
            {
                Suggest("dramatic-sky");
            }
        }

        Suggest("auto");
        return [.. keys.Take(4).Select(key => Find(key)!)];
    }

    /// <summary>
    /// Small previews of a photo (long edge <paramref name="edge"/>) with each of <paramref name="looks"/> on its own crop and turn – the tone of the look
    /// instead of the photo's – and what the analysis of the photo found (for <see cref="Recommend"/>).
    /// </summary>
    public static async Task<LookPreviews> RenderPreviewsAsync(PhotoRecord photo, DevelopSettings current, IReadOnlyList<DevelopSettings> looks, int edge,
        CancellationToken cancellationToken = default)
    {
        var original = await ThumbnailService.GetBaseAsync(photo, cancellationToken);
        return await Task.Run(() =>
        {
            SKBitmap shaped;
            lock (original)
            {
                shaped = DevelopEngine.ApplyGeometry(original, DevelopService.Validate(current));
            }

            // Fit gives the same bitmap or a smaller one (and frees the big one)
            using var small = ImageDecoder.Fit(shaped, edge);
            var statistics = DevelopEngine.Analyze(small);
            var images = new List<SKBitmap>(looks.Count);
            foreach (var look in looks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                images.Add(DevelopEngine.Render(small, DevelopService.Validate(look.ToneOnly())));
            }

            return new LookPreviews(statistics, images);
        }, cancellationToken);
    }
}

/// <summary>The previews of a photo with looks (in their order) and what the analysis of the photo found.</summary>
public sealed record LookPreviews(ImageStatistics Statistics, IReadOnlyList<SKBitmap> Images);

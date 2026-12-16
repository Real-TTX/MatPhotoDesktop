using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace MatPhoto.Core.Infrastructure;

/// <summary>
/// A place of the world: a town and the region and country it lies in, by the names GeoNames gives them (English or the local name: <c>Munich</c>, <c>Bussolengo</c>) –
/// the names the index keeps (<c>City</c>) and the scopes of Entdecken name (<c>place:DE/Munich</c>). <see cref="GermanCity"/> and <see cref="GermanRegion"/>: the German
/// names, null when they are the same. What a person reads comes from <see cref="GeoPlaces.TownName(Place)"/>, <see cref="GeoPlaces.CountryName"/> and <see cref="GeoPlaces.PlaceName"/>.
/// </summary>
public sealed record Place(string City, string? Region, string CountryCode, string Country, double Latitude, double Longitude, string? GermanCity = null, string? GermanRegion = null);

/// <summary>
/// Finds the town nearest to a position, offline: the towns of 15,000 people or more of GeoNames (<c>Resources/Geo</c>, CC BY 4.0 – About names it), about
/// 32,000, kept in memory in cells of one degree. A port of MatPhoto's <c>GeoPlaces</c> on a COPY of its data (MatPhoto's <c>scripts/geonames.js</c> makes it;
/// <c>tools/geonames.js</c> writes the same here), so both apps name an import's albums after the same towns. Nothing is asked from another server: the places of the
/// photos never leave this computer.
/// <para>
/// What is kept stays as GeoNames names it (the index, the scopes, the search's matching); the name shown follows the language of the program when it is shown:
/// German in a German program (München, Bayern, Deutschland – the German names of GeoNames, a town without one keeps its name), English otherwise (Munich, Bavaria,
/// Germany). The search finds a town by both names (<see cref="TownsNamed"/>, <see cref="CountriesNamed"/>).
/// </para>
/// </summary>
public static class GeoPlaces
{
    /// <summary>Further than this from any town counts as "nowhere" (the sea, the mountains): no place.</summary>
    public const double MaxDistanceKm = 60;

    private static readonly Lazy<Index> Data = new(Load);
    private static readonly Lazy<SearchIndex> Search = new(MakeSearch);
    private static readonly Lazy<string> Stamp = new(MakeStamp);

    /// <summary>
    /// A fingerprint of what the index takes from the data: the name, position and country of every town (not the regions, not the German names, which are only
    /// shown). The index keeps the one its towns were found with and finds them again when it changed (<c>CatalogStore</c>): data with other towns – a newer dump
    /// of GeoNames – would otherwise leave the photos of before under the old towns and give the new ones the new.
    /// </summary>
    public static string DataStamp => Stamp.Value;

    /// <summary>How many towns the data has (the self test checks the resource survived the trimming).</summary>
    public static int TownCount => Data.Value.Cells.Values.Sum(list => list.Count);

    /// <summary>The town nearest to the position, or null when there is none within <see cref="MaxDistanceKm"/> (or the position is not on the earth).</summary>
    public static Place? Nearest(double latitude, double longitude)
    {
        if (double.IsNaN(latitude) || double.IsNaN(longitude) || latitude is < -90 or > 90 || longitude is < -180 or > 180 || (latitude == 0 && longitude == 0))
        {
            return null;
        }

        var index = Data.Value;
        Place? best = null;
        var bestKm = MaxDistanceKm;
        var row = (int)Math.Floor(latitude);
        var column = (int)Math.Floor(longitude);
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                var cx = column + dx;
                cx = cx < -180 ? cx + 360 : cx >= 180 ? cx - 360 : cx;
                if (!index.Cells.TryGetValue(Key(row + dy, cx), out var places))
                {
                    continue;
                }

                foreach (var place in places)
                {
                    var km = DistanceKm(latitude, longitude, place.Latitude, place.Longitude);
                    if (km < bestKm)
                    {
                        bestKm = km;
                        best = place;
                    }
                }
            }
        }

        return best;
    }

    /// <summary>The name of a town as the program shows it: German in a German program (München), else as GeoNames names it (Munich).</summary>
    public static string TownName(Place place) => CoreLanguage.IsGerman && place.GermanCity is { } german ? german : place.City;

    /// <summary>
    /// The name of a town the index keeps (<c>City</c> with its country, a scope <c>place:DE/Munich</c>) as the program shows it: German in a German program, else the
    /// name as it is – also for a town the data does not know (any more).
    /// </summary>
    public static string TownName(string countryCode, string city) =>
        CoreLanguage.IsGerman && Data.Value.GermanTowns.TryGetValue((countryCode, city), out var german) ? german : city;

    /// <summary>
    /// Every name a town the index keeps goes by: GeoNames' (Munich) and the German one (München), whatever the program speaks – the import finds an album an import
    /// of before or of the program in the other language named after it.
    /// </summary>
    public static IReadOnlyList<string> TownNames(string countryCode, string city) =>
        Data.Value.GermanTowns.TryGetValue((countryCode, city), out var german) ? [city, german] : [city];

    /// <summary>The name of the region of a town as the program shows it (Bayern, Bavaria), or null.</summary>
    public static string? RegionName(Place place) => CoreLanguage.IsGerman && place.GermanRegion is { } german ? german : place.Region;

    /// <summary>
    /// The name of a country as the program shows it: German in a German program (Deutschland), else English (Germany) – both from GeoNames; the code itself for a
    /// code it does not know. An import names its albums so too (an album of the import of a German program: <c>2026.05.03 Deutschland</c>).
    /// </summary>
    public static string CountryName(string code) =>
        Data.Value.Countries.TryGetValue(code, out var country) ? CoreLanguage.IsGerman && country.German is { } german ? german : country.Name : code;

    /// <summary>
    /// Town, region and country as the program shows them (<c>München, Bayern, Deutschland</c>); a region that names the town again is left out (<c>Hamburg, Deutschland</c>,
    /// not "Freie und Hansestadt Hamburg").
    /// </summary>
    public static string PlaceName(Place place)
    {
        var town = TownName(place);
        var region = RegionName(place);
        return region is { Length: > 0 } && !region.Contains(town, StringComparison.OrdinalIgnoreCase)
            ? $"{town}, {region}, {CountryName(place.CountryCode)}"
            : $"{town}, {CountryName(place.CountryCode)}";
    }

    /// <summary>
    /// The towns whose name – as GeoNames names it, or the German one – contains <paramref name="text"/> (case and accents ignored: "munchen" and "Köln" find
    /// München and Köln), each as the index keeps it with its country: <c>IT/Naples</c> (<see cref="TownKey"/>) – the search finds a town by the name the person
    /// reads, whatever the index keeps, and "Neapel" never finds Naples in Florida, which has no German name of its own (MatPhoto compares its <c>PlaceKey</c> so).
    /// Empty for an empty text.
    /// </summary>
    public static IReadOnlyCollection<string> TownsNamed(string text)
    {
        var folded = Fold(text.Trim());
        if (folded.Length == 0)
        {
            return [];
        }

        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var town in Search.Value.Towns)
        {
            if (town.Folded.Contains(folded, StringComparison.Ordinal) || (town.FoldedGerman?.Contains(folded, StringComparison.Ordinal) ?? false))
            {
                found.Add(TownKey(town.CountryCode, town.City));
            }
        }

        return found;
    }

    /// <summary>The codes of the countries whose English or German name contains <paramref name="text"/> (case and accents ignored): Deutschland and Germany find DE.</summary>
    public static IReadOnlyCollection<string> CountriesNamed(string text)
    {
        var folded = Fold(text.Trim());
        return folded.Length == 0 ? [] : [.. Search.Value.Countries.Where(country => country.Names.Any(name => name.Contains(folded, StringComparison.Ordinal))).Select(country => country.Code)];
    }

    /// <summary>A town as the index keeps it with its country (<c>DE/Munich</c>: <c>CountryCode || '/' || City</c>), what <see cref="TownsNamed"/> answers.</summary>
    public static string TownKey(string countryCode, string city) => countryCode + "/" + city;

    /// <summary>The great-circle distance in kilometres.</summary>
    public static double DistanceKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6371;
        var dLat = (lat2 - lat1) * Math.PI / 180;
        var dLon = (lon2 - lon1) * Math.PI / 180;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    /// <summary>Lower case without accents (ü → u, é → e; ß stays): what the search compares.</summary>
    private static string Fold(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }

    private static int Key(int row, int column) => (row + 90) * 360 + column + 180;

    private sealed record Country(string Name, string? German);

    private sealed record Index(Dictionary<int, List<Place>> Cells, Dictionary<string, Country> Countries, Dictionary<(string Country, string City), string> GermanTowns);

    private sealed record SearchTown(string CountryCode, string City, string Folded, string? FoldedGerman);

    private sealed record SearchCountry(string Code, string[] Names);

    private sealed record SearchIndex(List<SearchTown> Towns, List<SearchCountry> Countries);

    private static SearchIndex MakeSearch()
    {
        var index = Data.Value;
        var towns = index.Cells.Values.SelectMany(list => list).Select(place => (place.CountryCode, place.City, place.GermanCity)).Distinct()
            .Select(town => new SearchTown(town.CountryCode, town.City, Fold(town.City), town.GermanCity is null ? null : Fold(town.GermanCity))).ToList();
        var countries = index.Countries.Select(country => new SearchCountry(country.Key, country.Value.German is { } german ? [Fold(country.Value.Name), Fold(german)] : [Fold(country.Value.Name)])).ToList();
        return new SearchIndex(towns, countries);
    }

    /// <summary>SHA-256 of the first four columns of <c>cities.tsv.gz</c> (name, latitude, longitude, country code), one town per line; its first 16 hex digits.</summary>
    private static string MakeStamp()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var stream = typeof(GeoPlaces).Assembly.GetManifestResourceStream("MatPhoto.Core.Resources.Geo.cities.tsv.gz"))
        {
            if (stream is not null)
            {
                using var gzip = new GZipStream(stream, CompressionMode.Decompress);
                using var reader = new StreamReader(gzip);
                while (reader.ReadLine() is { } line)
                {
                    var parts = line.Split('\t');
                    if (parts.Length >= 4)
                    {
                        hash.AppendData(Encoding.UTF8.GetBytes(string.Join('\t', parts, 0, 4) + "\n"));
                    }
                }
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset())[..16];
    }

    /// <summary>
    /// Reads <c>countries.tsv</c> (code, name, German name) and <c>cities.tsv.gz</c> (name, latitude, longitude, country code, region, German name, German region): a
    /// German column is empty where the name says the same (also "Naples (Florida)" of Naples) – and missing in data of before it (the names as they are).
    /// </summary>
    private static Index Load()
    {
        static string? Column(string[] parts, int index) => parts.Length > index && parts[index].Length > 0 ? parts[index] : null;

        var assembly = typeof(GeoPlaces).Assembly;
        var countries = new Dictionary<string, Country>(StringComparer.OrdinalIgnoreCase);
        using (var stream = assembly.GetManifestResourceStream("MatPhoto.Core.Resources.Geo.countries.tsv"))
        {
            if (stream is not null)
            {
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    var parts = line.Split('\t');
                    if (parts.Length >= 2)
                    {
                        countries[parts[0]] = new Country(parts[1], Column(parts, 2));
                    }
                }
            }
        }

        var cells = new Dictionary<int, List<Place>>();
        var germanTowns = new Dictionary<(string Country, string City), string?>(); // "": no German name; null: towns of that name disagree
        using (var stream = assembly.GetManifestResourceStream("MatPhoto.Core.Resources.Geo.cities.tsv.gz"))
        {
            if (stream is not null)
            {
                using var gzip = new GZipStream(stream, CompressionMode.Decompress);
                using var reader = new StreamReader(gzip);
                while (reader.ReadLine() is { } line)
                {
                    var p = line.Split('\t');
                    if (p.Length < 5 || !double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
                        || !double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var lon))
                    {
                        continue;
                    }

                    var place = new Place(p[0], Column(p, 4), p[3], countries.TryGetValue(p[3], out var country) ? country.Name : p[3], lat, lon, Column(p, 5), Column(p, 6));
                    var key = Key((int)Math.Floor(lat), (int)Math.Floor(lon));
                    if (!cells.TryGetValue(key, out var list))
                    {
                        cells[key] = list = [];
                    }

                    list.Add(place);

                    // a name twice in a country whose towns have other German names (Pavlovsk: one is Pawlowsk, the other has none) keeps its name: the key does not tell which
                    var town = (place.CountryCode, place.City);
                    var german = place.GermanCity ?? "";
                    if (!germanTowns.TryAdd(town, german) && germanTowns[town] != german)
                    {
                        germanTowns[town] = null;
                    }
                }
            }
        }

        return new Index(cells, countries, germanTowns.Where(town => town.Value is { Length: > 0 }).ToDictionary(town => town.Key, town => town.Value!));
    }
}

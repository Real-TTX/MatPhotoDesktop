using System.Globalization;

namespace ThixPhoto.Core.Models;

/// <summary>
/// An automatic album of Entdecken, as a short text like MatPhoto's <c>MediaScope</c> (the same texts its pages and its app API use): <c>place:DE</c>,
/// <c>place:DE/Hamburg</c>, <c>camera:Canon EOS R6</c>, <c>year:2024</c>, or a type – <c>videos</c>, <c>screenshots</c>, <c>selfies</c>, <c>panoramas</c>,
/// <c>live</c>, <c>animated</c>, <c>raw</c>, <c>nodate</c>, <c>noplace</c>.
/// </summary>
public sealed record ExploreScope(string Kind, string? Value = null)
{
    public const string Place = "place";

    public const string Camera = "camera";

    public const string Year = "year";

    /// <summary>The automatic albums by type, in the order shown (MatPhoto's <c>MediaScope.TypeKinds</c>).</summary>
    public static readonly IReadOnlyList<string> TypeKinds = ["videos", "screenshots", "selfies", "panoramas", "live", "animated", "raw", "nodate", "noplace"];

    public bool IsType => TypeKinds.Contains(Kind);

    /// <summary>The country of a place (<c>DE</c>) and the town, if any.</summary>
    public (string Country, string? City) PlaceParts
    {
        get
        {
            var value = Value ?? "";
            var slash = value.IndexOf('/');
            return slash < 0 ? (value.ToUpperInvariant(), null) : (value[..slash].ToUpperInvariant(), value[(slash + 1)..]);
        }
    }

    /// <summary>The year of a year scope (0: none).</summary>
    public int YearValue => int.TryParse(Value, NumberStyles.None, CultureInfo.InvariantCulture, out var year) ? year : 0;

    public static ExploreScope ForPlace(string countryCode, string? city = null) => new(Place, city is null ? countryCode : $"{countryCode}/{city}");

    public static ExploreScope ForCamera(string model) => new(Camera, model);

    public static ExploreScope ForYear(int year) => new(Year, year.ToString(CultureInfo.InvariantCulture));

    /// <summary>Reads a scope as MatPhoto writes it; null for anything that is no automatic album.</summary>
    public static ExploreScope? Parse(string? text)
    {
        var value = (text ?? "").Trim();
        var colon = value.IndexOf(':');
        var kind = (colon < 0 ? value : value[..colon]).ToLowerInvariant();
        var rest = colon < 0 ? null : value[(colon + 1)..].Trim();
        return kind switch
        {
            Place when rest is { Length: >= 2 } && rest[..2].All(char.IsAsciiLetter) => new ExploreScope(kind, rest),
            Camera when !string.IsNullOrWhiteSpace(rest) => new ExploreScope(kind, rest),
            Year when int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year is >= 1800 and <= 2200 => ForYear(year),
            _ when colon < 0 && TypeKinds.Contains(kind) => new ExploreScope(kind),
            _ => null,
        };
    }

    public override string ToString() => Value is null ? Kind : $"{Kind}:{Value}";
}

/// <summary>A card of Entdecken: an automatic album with its number of photos and the photo on its cover (the newest of it; 0: none).</summary>
public sealed record ExploreCard(ExploreScope Scope, string Title, string? Subtitle, int Count, long CoverPhotoId);

/// <summary>The automatic albums of the open library (<c>ExploreService.Explore</c>), each list in the order shown.</summary>
public sealed record ExploreModel(
    IReadOnlyList<ExploreCard> Places,
    IReadOnlyList<ExploreCard> Countries,
    IReadOnlyList<ExploreCard> Types,
    IReadOnlyList<ExploreCard> Cameras,
    IReadOnlyList<ExploreCard> Years)
{
    public static readonly ExploreModel Empty = new([], [], [], [], []);

    /// <summary>Nothing to explore yet (MatPhoto's rule: no place, type, camera or year).</summary>
    public bool IsEmpty => Places.Count + Types.Count + Cameras.Count + Years.Count == 0;
}

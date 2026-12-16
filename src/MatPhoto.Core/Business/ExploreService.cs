using System.Globalization;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Business;

/// <summary>
/// Entdecken: the automatic albums of the open library, like MatPhoto's Explore (its <c>LibraryService.ExploreAsync</c>, the same cards, numbers and order) –
/// towns and countries (from the positions, offline: <see cref="GeoPlaces"/>), types (videos, screenshots, selfies …), cameras and years, each with its number of
/// photos and the newest of them as its cover; above them the people with the most photos. Everything from the index of this computer, so it is the same for a
/// folder, a share and MatPhoto – nothing is asked from a server. A card opens the grid with <see cref="PhotoScope.Explore"/>. A place's scope keeps the name of
/// GeoNames the index has (<c>place:PT/Lisbon</c>, as MatPhoto's); its card and grid show it in the language of the program (Lissabon, Portugal: <see cref="GeoPlaces"/>).
/// </summary>
public static class ExploreService
{
    /// <summary>The most towns (MatPhoto: 48, by their number of photos).</summary>
    public const int MaxTowns = 48;

    /// <summary>The most countries.</summary>
    public const int MaxCountries = 48;

    /// <summary>The most cameras (MatPhoto: 24).</summary>
    public const int MaxCameras = 24;

    /// <summary>The most people in the row on top (MatPhoto: 12, the most photos first).</summary>
    public const int MaxPeople = 12;

    private static readonly Dictionary<string, string> TypeTitles = new()
    {
        ["videos"] = T("Videos", "Videos"),
        ["screenshots"] = T("Bildschirmfotos", "Screenshots"),
        ["selfies"] = T("Selfies", "Selfies"),
        ["panoramas"] = T("Panoramen", "Panoramas"),
        ["live"] = T("Live Photos", "Live Photos"),
        ["animated"] = T("Animationen", "Animations"),
        ["raw"] = T("RAW-Fotos", "RAW photos"),
        ["nodate"] = T("Ohne Datum", "No date"),
        ["noplace"] = T("Ohne Ort", "No place"),
    };

    /// <summary>The automatic albums of the open library (none while no library is open); a type without photos is left out.</summary>
    public static ExploreModel Explore()
    {
        if (LibraryService.Session is not { } session)
        {
            return ExploreModel.Empty;
        }

        var groups = session.Store.ExploreGroups();
        return new ExploreModel(
            [.. groups.Towns.Take(MaxTowns).Select(town => new ExploreCard(ExploreScope.ForPlace(town.Key, town.Second), GeoPlaces.TownName(town.Key, town.Second!), GeoPlaces.CountryName(town.Key), town.Count, town.Cover))],
            [.. groups.Countries.Take(MaxCountries).Select(country => new ExploreCard(ExploreScope.ForPlace(country.Key), GeoPlaces.CountryName(country.Key), null, country.Count, country.Cover))],
            [.. groups.Types.Where(type => type.Count > 0).Select(type => new ExploreCard(new ExploreScope(type.Kind), TypeTitles[type.Kind], null, type.Count, type.Cover))],
            [.. groups.Cameras.Take(MaxCameras).Select(camera => new ExploreCard(ExploreScope.ForCamera(camera.Key), camera.Key, camera.Second, camera.Count, camera.Cover))],
            [.. groups.Years.Select(year => new ExploreCard(new ExploreScope(ExploreScope.Year, year.Key), year.Key, null, year.Count, year.Cover))]);
    }

    /// <summary>The people of the row on top: the ones with the most photos (named or not), at most <see cref="MaxPeople"/>.</summary>
    public static IReadOnlyList<PersonCard> People() =>
        [.. PeopleService.List().OrderByDescending(person => person.Photos).ThenBy(person => person.Name is null).Take(MaxPeople)];

    /// <summary>The title of an automatic album (the head of its grid): the town or the country, the camera, the year, the type.</summary>
    public static string TitleOf(ExploreScope scope) => scope.Kind switch
    {
        ExploreScope.Place => scope.PlaceParts.City is { } city ? GeoPlaces.TownName(scope.PlaceParts.Country, city) : GeoPlaces.CountryName(scope.PlaceParts.Country),
        ExploreScope.Camera => scope.Value ?? "",
        ExploreScope.Year => scope.YearValue.ToString(CultureInfo.InvariantCulture),
        _ => TypeTitles.GetValueOrDefault(scope.Kind, T("Entdecken", "Explore")),
    };

    /// <summary>What the head of its grid says below the title: the country of a town, else "Entdecken".</summary>
    public static string SubtitleOf(ExploreScope scope) =>
        scope.Kind == ExploreScope.Place && scope.PlaceParts.City is not null ? T("Entdecken", "Explore") + " · " + GeoPlaces.CountryName(scope.PlaceParts.Country) : T("Entdecken", "Explore");
}

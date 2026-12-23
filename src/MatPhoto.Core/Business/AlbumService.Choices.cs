using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Business;

/// <summary>Which album photos probably go into: the ones used last, the ones of the same days, the name of a new one.</summary>
public static partial class AlbumService
{
    /// <summary>How many albums "Zuletzt verwendet" shows.</summary>
    private const int RecentCount = 3;

    /// <summary>More of them are kept: one may be gone, or be the album the photos are in.</summary>
    private const int RecentKept = 10;

    /// <summary>How many albums of the same days are suggested.</summary>
    private const int SameDaysCount = 5;

    /// <summary>An album over more days than this says nothing about a day ("Verschiedenes").</summary>
    private const int SameDaysSpan = 14;

    /// <summary>State of the index: the albums photos went into last, newest first, one per line.</summary>
    private const string RecentKey = "recent-albums";

    /// <summary>
    /// The albums photos can move into, each once: those used last, those of the days of the photos, then all, newest first – without the album all of the photos
    /// lie in, and without year folders.
    /// </summary>
    public static IReadOnlyList<AlbumChoice> ChoicesFor(IReadOnlyCollection<long> ids)
    {
        if (LibraryService.Session is not { } session)
        {
            return [];
        }

        var photos = session.Store.FindMany(ids);
        var from = photos.Select(photo => photo.AlbumPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var albums = List().Where(album => album.Path.Length > 0 && !LibraryLayout.IsYearFolder(album.Path) && CanTakePhotos(album.Path) && session.Source.RefusedFolderName(album.Path) is null
            && !(from.Count == 1 && album.Path.Equals(from[0], StringComparison.OrdinalIgnoreCase))).ToList();
        var recent = Recent(session).Select(path => albums.Find(album => album.Path.Equals(path, StringComparison.OrdinalIgnoreCase))).OfType<AlbumRecord>().Take(RecentCount).ToList();
        var days = photos.Where(photo => !photo.Traits.HasFlag(PhotoTraits.Undated)).Select(photo => DateOnly.FromDateTime(photo.TakenDate)).ToHashSet();
        var sameDays = albums.Except(recent).Where(album => IsOfDays(album, days)).OrderByDescending(album => album.Date is { } date && days.Contains(date)).Take(SameDaysCount).ToList();
        return [.. recent.Select(album => new AlbumChoice(album, AlbumChoiceGroup.Recent)), .. sameDays.Select(album => new AlbumChoice(album, AlbumChoiceGroup.SameDays)),
            .. albums.Except(recent).Except(sameDays).Select(album => new AlbumChoice(album, AlbumChoiceGroup.All))];
    }

    private static bool IsOfDays(AlbumRecord album, HashSet<DateOnly> days)
    {
        if (album.Date is { } date && days.Contains(date))
        {
            return true;
        }

        return album is { FirstTaken: { } first, LastTaken: { } last } && (last - first).TotalDays <= SameDaysSpan
            && days.Any(day => day >= DateOnly.FromDateTime(first) && day <= DateOnly.FromDateTime(last));
    }

    /// <summary>
    /// The date and the title a new album of these photos probably gets, as an import names one: the day of the first photo that has a date, and the town most of
    /// them were taken in (no title when an album of that name is there already).
    /// </summary>
    public static (DateOnly? Date, string Title) SuggestFor(IReadOnlyCollection<long> ids)
    {
        var photos = LibraryService.Session?.Store.FindMany(ids) ?? [];
        var dated = photos.Where(photo => !photo.Traits.HasFlag(PhotoTraits.Undated)).ToList();
        DateOnly? date = dated.Count > 0 ? DateOnly.FromDateTime(dated.Min(photo => photo.TakenDate)) : null;
        var town = photos.Where(photo => photo is { Latitude: not null, Longitude: not null }).Select(photo => GeoPlaces.Nearest(photo.Latitude!.Value, photo.Longitude!.Value)).OfType<Place>()
            .GroupBy(place => GeoPlaces.TownName(place)).OrderByDescending(group => group.Count()).Select(group => group.Key).FirstOrDefault() ?? "";
        return (date, town.Length > 0 && Find(PlannedPath(null, date, town, null)) is null ? town : "");
    }

    /// <summary>The albums an album can be merged into: every one but itself, the ones inside it and the year folders; newest first.</summary>
    public static IReadOnlyList<AlbumRecord> MergeTargets(string path) =>
        [.. List().Where(album => album.Path.Length > 0 && !LibraryLayout.IsSameOrInside(album.Path, path) && !LibraryLayout.IsYearFolder(album.Path) && CanTakePhotos(album.Path)
            && LibraryService.Session?.Source.RefusedFolderName(album.Path) is null)];

    private static string[] Recent(LibrarySession session) => session.Store.GetState(RecentKey)?.Split('\n', StringSplitOptions.RemoveEmptyEntries) ?? [];

    /// <summary>Photos went into this album: it leads "Zuletzt verwendet".</summary>
    private static void RememberTarget(LibrarySession session, string path) =>
        session.Store.SetState(RecentKey, string.Join('\n', Recent(session).Where(known => !known.Equals(path, StringComparison.OrdinalIgnoreCase)).Prepend(path).Take(RecentKept)));

    /// <summary>An album got another name or place: "Zuletzt verwendet" knows it there.</summary>
    private static void FollowTargets(LibrarySession session, string from, string to)
    {
        var known = Recent(session);
        if (known.Any(path => LibraryLayout.IsSameOrInside(path, from)))
        {
            session.Store.SetState(RecentKey, string.Join('\n', known.Select(path => LibraryLayout.IsSameOrInside(path, from) ? to + path[from.Length..] : path)));
        }
    }
}

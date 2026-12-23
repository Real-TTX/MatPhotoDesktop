using System.Globalization;
using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Business;

/// <summary>
/// The albums of the open library. An album IS a folder with a human readable name (<c>2023/2023.11.09 Hochzeit Julius</c>): creating one makes the folder,
/// renaming renames it, moving it into another album moves the folder into that one's folder, deleting moves it into the trash – what a person sees on the NAS
/// is what MatPhoto shows. "Oberste Ebene" is the place of an album's date: its year folder when the library uses them, else the top of the library. In a library
/// with year folders the top of the library is a place of its own (<see cref="AlbumPlace.LibraryTopPath"/>): an album that lies there stays there.
/// </summary>
public static partial class AlbumService
{
    /// <summary>The name of the place of an album's date in the lists ("Oberste Ebene").</summary>
    public static string TopLevelName => T("Oberste Ebene", "Top level");

    /// <summary>What stands behind the name of a place where albums go into a folder per year.</summary>
    public static string YearFolderNote => T(" (Jahresordner)", " (year folder)");

    /// <summary>The name of the top of a library with year folders in the lists, where it is not "Oberste Ebene".</summary>
    public static string LibraryTopName => T("Bibliothek (ganz oben)", "Library (very top)");

    /// <summary>
    /// Every album, newest first – also one that holds only albums (whatever its name), or nothing yet. Left out without photos of their own: the top of the
    /// library and the year folders (<see cref="LibraryLayout.IsYearFolder"/>; no album gets such a name: <see cref="EnsureNoReservedFolder"/>) that hold albums. An
    /// empty year folder shows, in every library, so it can be deleted: the ones a move or a delete leaves empty go by themselves (<see cref="RemoveIfEmptyYearAsync"/>),
    /// but not one with a file of another program in it, one its own photos left, one emptied in Explorer.
    /// </summary>
    public static IReadOnlyList<AlbumRecord> List()
    {
        var session = LibraryService.Session;
        if (session is null)
        {
            return [];
        }

        var albums = session.Store.Albums();
        var parents = albums.Select(album => LibraryLayout.ParentOf(album.Path)).Where(path => path.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. albums
            .Where(album => !LibraryLayout.IsImportsPath(album.Path))
            .Where(album => album.PhotoCount > 0 || (album.Path.Length > 0 && !(LibraryLayout.IsYearFolder(album.Path) && parents.Contains(album.Path))))
            .OrderByDescending(album => album.Date ?? DateOnly.MinValue)
            .ThenBy(album => album.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public static AlbumRecord? Find(string path) => LibraryService.Session?.Store.Albums().FirstOrDefault(album => album.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    /// <summary>Every folder of the index by its path (what <see cref="Find"/> looks through), read once – for a page that looks up many.</summary>
    public static IReadOnlyDictionary<string, AlbumRecord> Index() =>
        (LibraryService.Session?.Store.Albums() ?? []).GroupBy(album => album.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

    /// <summary>The folder an album with this date and title gets: in <paramref name="parent"/>, else at "Oberste Ebene" (its year folder when the library uses them).</summary>
    public static string PathFor(DateOnly? date, string title, string? parent = null)
    {
        var library = LibraryService.Current ?? throw new BusinessException(T("Es ist keine Bibliothek geöffnet.", "No library is open."));
        var name = AlbumNames.Compose(date, title, library.AlbumDateFormat);
        if (name.Length == 0)
        {
            throw new BusinessException(T("Gib dem Album einen Namen oder ein Datum.", "Give the album a name or a date."), "Title");
        }

        return LibraryLayout.Join(parent ?? TopLevelOf(date), name);
    }

    /// <summary>The folder "Oberste Ebene" means for an album of this date: its year folder when the library uses them, else the top of the library ("").</summary>
    public static string TopLevelOf(DateOnly? date) =>
        LibraryService.Current is { UsesYearFolders: true } && date is { } day ? day.Year.ToString(CultureInfo.InvariantCulture) : "";

    /// <summary>The date in the name of an album (<c>2024.07.14 Sommer</c>, also with the day first: <c>14.07.2024 Sommer</c>); null without one.</summary>
    public static DateOnly? DateOf(string path) => AlbumNames.Parse(LibraryLayout.NameOf(path)).Date;

    /// <summary>
    /// Where an album lies, as its form and "Verschieben" show it: "" ("Oberste Ebene") when its folder is the place of the date in its name;
    /// <see cref="AlbumPlace.LibraryTopPath"/> when it lies at the top of a library with year folders (that is not "Oberste Ebene" there, also not for an album
    /// without a date: a new date leaves it there); else the folder it lies in (an album, a plain folder).
    /// </summary>
    public static string PlaceOf(string path)
    {
        var parent = LibraryLayout.ParentOf(path);
        if (parent.Length == 0 && LibraryService.Current is { UsesYearFolders: true })
        {
            return AlbumPlace.LibraryTopPath;
        }

        return parent.Equals(TopLevelOf(DateOf(path)), StringComparison.OrdinalIgnoreCase) ? "" : parent;
    }

    /// <summary>
    /// The folder a place (<see cref="MoveTargets"/>, <see cref="PlaceOf"/>) is for an album of <paramref name="date"/>: "Oberste Ebene" ("") the place of that
    /// date (its year folder, or the top), <see cref="AlbumPlace.LibraryTopPath"/> the top of the library (""), any other the folder itself.
    /// </summary>
    public static string FolderOf(string place, DateOnly? date) => place switch
    {
        "" => TopLevelOf(date),
        AlbumPlace.LibraryTopPath => "",
        _ => place,
    };

    /// <summary>
    /// The places an album can go to (<paramref name="path"/>; null: a new album), for "Liegt in" and "Verschieben": "Oberste Ebene" first, in a library with
    /// year folders then the top of the library ("Bibliothek (ganz oben)"), then every folder of the library in the order of the menu's tree (the newest first),
    /// with its depth – never the album itself or anything inside it, never a hidden or system folder (the library's own data and trash included).
    /// </summary>
    public static IReadOnlyList<AlbumPlace> MoveTargets(string? path = null)
    {
        var session = LibraryService.Session;
        if (session is null)
        {
            return [];
        }

        var places = new List<AlbumPlace> { new("", session.Library.UsesYearFolders ? TopLevelName + YearFolderNote : TopLevelName, 0) };
        if (session.Library.UsesYearFolders)
        {
            places.Add(new AlbumPlace(AlbumPlace.LibraryTopPath, LibraryTopName, 0));
        }

        var albums = session.Store.Albums();
        var dates = albums.GroupBy(album => album.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.First().Date, StringComparer.OrdinalIgnoreCase);
        var children = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in KnownFolders(albums))
        {
            // never the album itself or what is inside it; never a folder whose name the library does not take in a path (MatPhoto: one its scan found)
            if ((path is not null && LibraryLayout.IsSameOrInside(folder, path)) || session.Source.RefusedFolderName(folder) is not null)
            {
                continue;
            }

            var parent = LibraryLayout.ParentOf(folder);
            if (!children.TryGetValue(parent, out var list))
            {
                children[parent] = list = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            list.Add(folder);
        }

        DateOnly SortDate(string folder) => dates.GetValueOrDefault(folder) ?? DateOf(folder)
            ?? (LibraryLayout.IsYearFolder(folder) ? new DateOnly(Math.Clamp(int.Parse(folder, CultureInfo.InvariantCulture), 1, 9999), 1, 1) : DateOnly.MinValue);

        void Add(string parent, int depth)
        {
            if (!children.TryGetValue(parent, out var list))
            {
                return;
            }

            foreach (var folder in list.OrderByDescending(SortDate).ThenBy(LibraryLayout.NameOf, StringComparer.CurrentCultureIgnoreCase))
            {
                places.Add(new AlbumPlace(folder, LibraryLayout.NameOf(folder), depth));
                Add(folder, depth + 1);
            }
        }

        Add("", 0);
        return places;
    }

    /// <summary>
    /// Makes a new album (its folder): at "Oberste Ebene", at the top of the library (<see cref="AlbumPlace.LibraryTopPath"/>) or inside
    /// <paramref name="parent"/> (an album or another folder of the library).
    /// </summary>
    public static async Task<string> CreateAsync(DateOnly? date, string title, string? parent = null, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        if (IsFolderPlace(parent))
        {
            await EnsureFolderAsync(session, parent!, cancellationToken);
        }

        var path = PlannedPath(null, date, title, parent);
        EnsureNoReservedFolder(path, "Title");
        EnsureNamesTaken(session, path, "Title");
        if (IsTaken(session, path))
        {
            throw new BusinessException(F("Das Album „{0}“ gibt es dort schon.", "There is already an album “{0}” there.", LibraryLayout.NameOf(path)), "Title");
        }

        await session.Source.CreateAlbumAsync(session.Store, path, cancellationToken);
        LibraryService.RaiseChanged();
        return path;
    }

    /// <summary>
    /// Checks the place an import puts its new albums (<see cref="MoveTargets"/>: "" "Oberste Ebene", <see cref="AlbumPlace.LibraryTopPath"/>, else a folder): a
    /// folder must be there in the library now and take albums – a <see cref="BusinessException"/> at the field "Into" otherwise.
    /// </summary>
    public static async Task EnsureImportPlaceAsync(string into, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        if (IsFolderPlace(into))
        {
            try
            {
                await EnsureFolderAsync(session, into, cancellationToken);
            }
            catch (BusinessException exception)
            {
                throw new BusinessException(exception.Message, "Into");
            }
        }
    }

    /// <summary>
    /// The album an import puts a group into when it makes a new one: <paramref name="date"/> and <paramref name="title"/> at the place <paramref name="into"/>
    /// (checked before: <see cref="EnsureImportPlaceAsync"/>). An album of that name there already takes the photos (a second import of the same day); a new
    /// one is made. Returns its path and whether it was made now.
    /// </summary>
    public static async Task<(string Path, bool Created)> OpenOrCreateForImportAsync(DateOnly? date, string title, string into, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var path = PlannedPath(null, date, title, into);
        EnsureNoReservedFolder(path, "Title");
        if (Find(path) is not null || (session.Source.Root is { } root && Directory.Exists(LibraryLayout.ToLocal(root, path))))
        {
            return (path, false);
        }

        EnsureNamesTaken(session, path, "Title");
        await session.Source.CreateAlbumAsync(session.Store, path, cancellationToken);
        return (path, true);
    }

    /// <summary>
    /// Where the form of an album saves it (<see cref="RenameAsync"/>): the name of <paramref name="date"/> and <paramref name="title"/> at the place
    /// <paramref name="into"/> – null keeps the place (<see cref="PlaceOf"/>): an album at "Oberste Ebene" follows its date into the year folder of the new date,
    /// one at the top of a library with year folders or in another folder stays there; "" is "Oberste Ebene"; <see cref="AlbumPlace.LibraryTopPath"/> the top of
    /// the library; else a folder of the library. A new album (<paramref name="path"/> null) goes to "Oberste Ebene" unless a place is given.
    /// </summary>
    public static string PlannedPath(string? path, DateOnly? date, string title, string? into) =>
        PathFor(date, title, FolderOf(into ?? (path is null ? "" : PlaceOf(path)), date));

    /// <summary>
    /// Saves the name and the place of an album in ONE move of its folder (<see cref="PlannedPath"/> says where): a new date of an album at "Oberste Ebene" takes it
    /// into the year folder of that date, an album anywhere else keeps its place unless <paramref name="into"/> names another. Returns the new path.
    /// </summary>
    public static async Task<string> RenameAsync(string path, DateOnly? date, string title, string? into = null, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        var album = EnsureAlbum(session, path);
        if (IsFolderPlace(into))
        {
            await EnsureTargetAsync(session, path, into!, cancellationToken);
        }

        // a name taken where it goes is told at the field that made the change: the place when another was chosen, the date when only the date changed (also
        // when it takes the album into the year folder of the new date), else the title
        var newPath = PlannedPath(path, date, title, into);
        var kept = PlannedPath(path, date, title, null);
        var placeChosen = into is not null && !LibraryLayout.ParentOf(newPath).Equals(LibraryLayout.ParentOf(kept), StringComparison.OrdinalIgnoreCase);
        var onlyDate = date != album.Date && AlbumNames.Clean(title).Equals(album.Title, StringComparison.Ordinal);
        return KeepMove(session, path, await RelocateAsync(session, path, newPath, placeChosen ? "Parent" : onlyDate ? "Date" : "Title", cancellationToken));
    }

    /// <summary>
    /// Moves an album with everything in it (photos, sidecars, the albums inside it) into another folder: <paramref name="into"/> = a folder of the library (an
    /// album, a year folder …), "" for "Oberste Ebene" (the place of the date in its name) or <see cref="AlbumPlace.LibraryTopPath"/> for the top of the library.
    /// Nothing happens when it lies there already; a year folder itself stays where it is (<see cref="CanChange"/>). Returns the new path.
    /// </summary>
    public static async Task<string> MoveAsync(string path, string into, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        EnsureAlbum(session, path);
        if (IsFolderPlace(into))
        {
            await EnsureTargetAsync(session, path, into, cancellationToken);
        }

        return KeepMove(session, path, await RelocateAsync(session, path, LibraryLayout.Join(FolderOf(into, DateOf(path)), LibraryLayout.NameOf(path)), "Parent", cancellationToken));
    }

    /// <summary>An album has another name or place: "Rückgängig" can take it back.</summary>
    private static string KeepMove(LibrarySession session, string from, string to)
    {
        if (!to.Equals(from, StringComparison.Ordinal))
        {
            session.KeepStep(new AlbumStep { Albums = [(from, to)] });
        }

        return to;
    }

    /// <summary>
    /// Whether an album can go to a place now (the menu takes a dragged album only where it can go): one that can be changed (<see cref="CanChange"/>), not into
    /// itself, not inside itself, not where it lies, not into a folder whose name the library does not take in a path.
    /// </summary>
    public static bool CanMove(string path, string into)
    {
        if (!CanChange(path) || LibraryLayout.IsSameOrInside(into, path))
        {
            return false;
        }

        var folder = FolderOf(into, DateOf(path));
        return !folder.Equals(LibraryLayout.ParentOf(path), StringComparison.OrdinalIgnoreCase)
            && LibraryService.Session?.Source.RefusedFolderName(LibraryLayout.Join(folder, LibraryLayout.NameOf(path))) is null;
    }

    /// <summary>
    /// Whether an album can be renamed or moved now (its form, "Verschieben …", a drag in the menu): in a library that can be changed, never the top of the library
    /// and never a year folder (<see cref="LibraryLayout.IsYearFolder"/>) – listed when photos lie in it directly, it keeps its name and its place: moved into an
    /// album it could not come back, its name is no album's at the top –, never one whose path has a name the library does not take (MatPhoto: a folder its scan
    /// found with two spaces, a dot at the end …: its API finds no such album).
    /// </summary>
    public static bool CanChange(string path) =>
        LibraryService.CanWrite && path.Length > 0 && !LibraryLayout.IsYearFolder(path) && LibraryService.Session?.Source.RefusedFolderName(path) is null;

    /// <summary>What goes into the trash with an album: its photos and those of the albums inside it, and those albums (the trash takes the whole folder).</summary>
    public static AlbumContents ContentsOf(string path)
    {
        var inside = (LibraryService.Session?.Store.Albums() ?? []).Where(album => LibraryLayout.IsSameOrInside(album.Path, path)).ToList();
        return new AlbumContents(inside.Sum(album => album.PhotoCount),
            [.. inside.Select(album => album.Path).Where(album => !album.Equals(path, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase)]);
    }

    /// <summary>Moves an album with all its photos into the trash; a year folder it leaves empty goes, as after a move.</summary>
    public static async Task DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        AccessPolicy.EnsureDeleteAllowed();
        if (path.Length == 0)
        {
            throw new BusinessException(T("Die oberste Ebene der Bibliothek ist kein Album.", "The top level of the library is not an album."));
        }

        await session.Source.TrashAlbumAsync(session.Store, path, cancellationToken);
        await RemoveIfEmptyYearAsync(session, LibraryLayout.ParentOf(path), cancellationToken);
        LibraryService.RaiseChanged();
    }

    /// <summary>
    /// Whether photos can go into a folder of the library (a drop on it in the menu): an album or a folder of albums – never a year folder or the top of the
    /// library when no photos lie in it directly, they would be in no album; never the import folder or a hidden one.
    /// </summary>
    public static bool CanTakePhotos(string path) =>
        path.Length == 0 || LibraryLayout.IsYearFolder(path) ? List().Any(album => album.PhotoCount > 0 && album.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
            : path.Split('/').All(MediaFormats.IsScanned) && !LibraryLayout.IsImportsPath(path);

    /// <summary>
    /// The album photos move into is there now, whatever the index of this computer still knows: another computer may have renamed it or put it into the trash – a
    /// move would make it again, an album nobody wants with photos nobody finds.
    /// </summary>
    private static async Task EnsureTakesPhotosAsync(LibrarySession session, string albumPath, CancellationToken cancellationToken)
    {
        if (!CanTakePhotos(albumPath))
        {
            throw new BusinessException(LibraryLayout.IsYearFolder(albumPath)
                ? F("„{0}“ ist ein Jahr – bitte ein Album darin wählen.", "“{0}” is a year – please choose an album in it.", albumPath)
                : T("Dorthin können keine Fotos – bitte ein Album wählen.", "Photos can’t go there – please choose an album."));
        }

        if (albumPath.Length > 0 && !await session.Source.HasFolderAsync(session.Store, albumPath, cancellationToken))
        {
            throw new BusinessException(F("Das Album „{0}“ gibt es nicht mehr.", "The album “{0}” no longer exists.", LibraryLayout.NameOf(albumPath)));
        }
    }

    /// <summary>
    /// The move of an album's folder to <paramref name="newPath"/> (a new name, a new place or both – one move): refused when an album or folder of that name lies
    /// there already (a new case of the same name is none); the collections follow, a year folder the album left empty goes.
    /// </summary>
    private static async Task<string> RelocateAsync(LibrarySession session, string path, string newPath, string field, CancellationToken cancellationToken)
    {
        if (newPath.Equals(path, StringComparison.Ordinal))
        {
            return path;
        }

        EnsureNoReservedFolder(newPath, field);
        EnsureNamesTaken(session, newPath, field);
        if (newPath.Equals(path, StringComparison.OrdinalIgnoreCase) ? IsOtherSpellingThere(session, path, newPath) : IsTaken(session, newPath))
        {
            var parent = LibraryLayout.ParentOf(newPath);
            throw new BusinessException(parent.Length == 0
                ? F("Ein Album „{0}“ gibt es dort schon.", "There is already an album “{0}” there.", LibraryLayout.NameOf(newPath))
                : F("In „{0}“ liegt schon ein Album „{1}“.", "“{0}” already holds an album “{1}”.", LibraryLayout.NameOf(parent), LibraryLayout.NameOf(newPath)), field);
        }

        // from here to the end: a stop between the folder and the collections would leave them without its photos
        cancellationToken.ThrowIfCancellationRequested();
        await session.Source.RenameAlbumAsync(session.Store, path, newPath, CancellationToken.None);
        FollowTargets(session, path, newPath);
        await CollectionService.FollowAlbumAsync(path, newPath, CancellationToken.None);
        var left = LibraryLayout.ParentOf(path);
        if (!left.Equals(LibraryLayout.ParentOf(newPath), StringComparison.OrdinalIgnoreCase))
        {
            await RemoveIfEmptyYearAsync(session, left, CancellationToken.None);
        }

        LibraryService.RaiseChanged();
        return newPath;
    }

    /// <summary>
    /// A year folder that holds nothing any more (no photo, no album) goes – on disk only when nothing but what a system leaves by itself lies there
    /// (<see cref="MediaFormats.IsSystemLeftover"/>); the index forgets it. One that stays shows in the list (<see cref="List"/>), so it can be deleted.
    /// </summary>
    private static async Task RemoveIfEmptyYearAsync(LibrarySession session, string folder, CancellationToken cancellationToken)
    {
        if (!session.Library.UsesYearFolders || !LibraryLayout.IsYearFolder(folder))
        {
            return;
        }

        var inside = folder + "/";
        if (session.Store.Albums().Any(album => album.Path.Equals(folder, StringComparison.OrdinalIgnoreCase) ? album.PhotoCount > 0
                : album.Path.StartsWith(inside, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        try
        {
            await session.Source.RemoveEmptyFolderAsync(session.Store, folder, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the album moved; the empty folder only stays
            Log.Warning($"Albums: the empty year folder {folder} stays ({ex.GetType().Name})");
        }
    }

    /// <summary>
    /// The checks of an album that is renamed or moved: it is there, it is no year folder (<see cref="CanChange"/>), and the library takes the names of its path
    /// (<see cref="EnsureNamesTaken"/>).
    /// </summary>
    private static AlbumRecord EnsureAlbum(LibrarySession session, string path)
    {
        if (path.Length == 0)
        {
            throw new BusinessException(T("Die oberste Ebene der Bibliothek ist kein Album.", "The top level of the library is not an album."));
        }

        var album = Find(path) ?? throw new BusinessException(T("Dieses Album gibt es nicht mehr.", "This album no longer exists."));
        if (LibraryLayout.IsYearFolder(path))
        {
            throw new BusinessException(F("„{0}“ ist ein Jahresordner: Er behält seinen Namen und seinen Platz – verschiebe die Alben darin.", "“{0}” is a year folder: it keeps its name and its place – move the albums inside it.", path));
        }

        EnsureNamesTaken(session, path, null);
        return album;
    }

    /// <summary>The checks of a place an album goes to: a folder of the library that is there, not hidden, not the album itself and not inside it.</summary>
    private static async Task EnsureTargetAsync(LibrarySession session, string path, string into, CancellationToken cancellationToken)
    {
        if (into.Equals(path, StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException(T("Ein Album kann nicht in sich selbst liegen.", "An album can’t be inside itself."), "Parent");
        }

        if (LibraryLayout.IsSameOrInside(into, path))
        {
            throw new BusinessException(T("Ein Album kann nicht in ein Album, das in ihm liegt.", "An album can’t go into an album inside it."), "Parent");
        }

        await EnsureFolderAsync(session, into, cancellationToken);
    }

    /// <summary>
    /// A folder of the library albums can lie in – never a hidden or system folder, never the trash, never one whose name the library does not take in a path:
    /// one the library has now, whatever the index of this computer still knows (<see cref="Sources.IPhotoSource.HasFolderAsync"/>: on disk, MatPhoto's list of albums) –
    /// another computer may have put it into the trash, Explorer removed it: a move into it, a new album in it would make it again.
    /// </summary>
    private static async Task EnsureFolderAsync(LibrarySession session, string folder, CancellationToken cancellationToken)
    {
        if (folder.Split('/').Any(part => part.Length == 0 || !MediaFormats.IsScanned(part)) || LibraryLayout.IsImportsPath(folder))
        {
            throw new BusinessException(F("In „{0}“ können keine Alben liegen.", "“{0}” can’t hold albums.", LibraryLayout.NameOf(folder)), "Parent");
        }

        EnsureNamesTaken(session, folder, "Parent");
        if (!await session.Source.HasFolderAsync(session.Store, folder, cancellationToken))
        {
            throw new BusinessException(F("Den Ordner „{0}“ gibt es nicht mehr.", "The folder “{0}” no longer exists.", LibraryLayout.NameOf(folder)), "Parent");
        }
    }

    /// <summary>
    /// The library takes every folder name of the path (<see cref="Sources.IPhotoSource.RefusedFolderName"/>: MatPhoto only names it would give itself, a folder found on
    /// the NAS may have another) – else nothing is sent, and the field says why.
    /// </summary>
    private static void EnsureNamesTaken(LibrarySession session, string path, string? field)
    {
        if (session.Source.RefusedFolderName(path) is { } name)
        {
            throw new BusinessException(
                F("„{0}“ nimmt die Bibliothek nicht als Ordnernamen – keine zwei Leerzeichen hintereinander, kein Punkt oder Leerzeichen am Ende, der ganze Pfad höchstens 1000 Zeichen.",
                    "The library doesn’t take “{0}” as a folder name – no two spaces in a row, no period or space at the end, the whole path at most 1000 characters.", name),
                field);
        }
    }

    /// <summary>Whether an album or a folder (or a file) of this path is there: in the index, or on disk in a folder library.</summary>
    private static bool IsTaken(LibrarySession session, string path) =>
        KnownFolders(session.Store.Albums()).Contains(path)
        || (session.Source.Root is { } root && (Directory.Exists(LibraryLayout.ToLocal(root, path)) || File.Exists(LibraryLayout.ToLocal(root, path))));

    /// <summary>
    /// For a new case of an album's name (<c>Fest</c> → <c>fest</c>): whether a folder of exactly the new spelling lies beside it – on a share that tells the case
    /// apart they are two folders, and the album would run into the other one. MatPhoto refuses that itself.
    /// </summary>
    private static bool IsOtherSpellingThere(LibrarySession session, string path, string newPath)
    {
        if (session.Source.Root is not { } root)
        {
            return false;
        }

        try
        {
            var names = Directory.EnumerateFileSystemEntries(LibraryLayout.ToLocal(root, LibraryLayout.ParentOf(path))).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
            return names.Contains(LibraryLayout.NameOf(path)) && names.Contains(LibraryLayout.NameOf(newPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // the rename itself says what is wrong
        }
    }

    /// <summary>Every folder the index knows, with the folders above them (a MatPhoto library does not list its year folders), without the top and hidden ones.</summary>
    private static HashSet<string> KnownFolders(IEnumerable<AlbumRecord> albums)
    {
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var album in albums)
        {
            for (var folder = album.Path; folder.Length > 0; folder = LibraryLayout.ParentOf(folder))
            {
                if (folder.Split('/').All(MediaFormats.IsScanned) && !LibraryLayout.IsImportsPath(folder))
                {
                    folders.Add(folder);
                }
            }
        }

        return folders;
    }

    /// <summary>Whether a place names a folder of the library (an album, a plain folder) – not "Oberste Ebene", not the top of the library.</summary>
    private static bool IsFolderPlace(string? place) => place is { Length: > 0 } and not AlbumPlace.LibraryTopPath;

    /// <summary>
    /// A folder at the top named like a year IS a year folder – in every library, also one without year folders, whose folders found on the NAS may be years: no
    /// album goes there (holding albums it would vanish among them from the lists, and as a year folder it can neither be renamed nor moved). Nor the import
    /// folder (<see cref="LibraryLayout.ImportsFolder"/>): what waits there is no part of the library.
    /// </summary>
    private static void EnsureNoReservedFolder(string path, string field)
    {
        if (LibraryLayout.IsYearFolder(path))
        {
            throw new BusinessException(F("Ganz oben in der Bibliothek wäre „{0}“ ein Jahresordner – gib dem Album ein Datum oder einen anderen Titel.", "At the top of the library “{0}” would be a year folder – give the album a date or another title.", path), field);
        }

        // the import folder is no album and holds none (LibraryLayout.ImportsFolder)
        if (LibraryLayout.IsImportsPath(path))
        {
            throw new BusinessException(F("„{0}“ ist der Importordner der Bibliothek – gib dem Album einen anderen Namen.", "“{0}” is the library’s import folder – give the album another name.",
                LibraryLayout.ImportsFolder), field);
        }
    }
}

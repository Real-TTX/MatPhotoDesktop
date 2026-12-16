using SkiaSharp;
using MatPhoto.Core.Imaging;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Business;

/// <summary>
/// The people of the open library (the page Personen, the info panel, the person filter) – what MatPhoto's <c>PeopleService</c> does, with the sidecars as
/// the truth: a name is written into the sidecars of the photos its faces are on (MWG face regions, <see cref="FaceRegion"/>), so other computers, Lightroom,
/// digiKam and MatPhoto see it; people without a name and the features of the faces stay on this computer. A name joins people: two people with one name are one
/// person on every computer.
/// </summary>
public static class PeopleService
{
    /// <summary>The longest name.</summary>
    public const int MaxNameLength = 200;

    /// <summary>The most faces of nobody shown on a photo (the largest: a crowd behind is not worth naming).</summary>
    private const int UnknownShown = 6;

    /// <summary>The side of the round picture of a face.</summary>
    public const int FacePictureSize = 192;

    /// <summary>The people of the page Personen: named first, then the ones with the most photos (the ones worth naming).</summary>
    public static IReadOnlyList<PersonCard> List(string? search = null, PeopleFilter filter = PeopleFilter.All)
    {
        if (LibraryService.Session is not { } session)
        {
            return [];
        }

        IEnumerable<PersonCard> people = session.Store.People();
        people = filter switch
        {
            PeopleFilter.Named => people.Where(person => person.Name is not null),
            PeopleFilter.Unnamed => people.Where(person => person.Name is null),
            _ => people,
        };
        if (!string.IsNullOrWhiteSpace(search))
        {
            var text = search.Trim();
            people = people.Where(person => person.Name?.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true);
        }

        return [.. people.OrderBy(person => person.Name is null).ThenByDescending(person => person.Photos)
            .ThenBy(person => person.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(person => person.Id)];
    }

    public static PersonCard? Get(long personId) => List().FirstOrDefault(person => person.Id == personId);

    /// <summary>The named people, by name (the suggestions when a person is named, the person filter).</summary>
    public static IReadOnlyList<string> Names() =>
        [.. List(filter: PeopleFilter.Named).Select(person => person.Name!).Order(StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>The faces of a person, newest photo first.</summary>
    public static IReadOnlyList<PersonFace> FacesOf(long personId) =>
        LibraryService.Session?.Store.FacesOfPerson(personId).Select(face => new PersonFace(face.Id, face.PhotoId, face.Confirmed || face.InFile)).ToList() ?? [];

    /// <summary>The faces on a photo, left to right: the people on it (each once), then the largest faces of nobody yet.</summary>
    public static IReadOnlyList<PhotoPerson> OnPhoto(long photoId)
    {
        if (LibraryService.Session is not { } session)
        {
            return [];
        }

        var faces = session.Store.FacesOfPhoto(photoId).Where(face => !face.Ignored).ToList();
        var known = faces.Where(face => face.PersonId is not null).DistinctBy(face => face.PersonId);
        var unknown = faces.Where(face => face.PersonId is null && face.HasEmbedding).OrderByDescending(face => face.Width).Take(UnknownShown);
        return [.. known.Concat(unknown).OrderBy(face => face.X)
            .Select(face => new PhotoPerson(face.PersonId, face.PersonId is { } id ? session.Store.NameOf(id) : null, face.Id))];
    }

    /// <summary>
    /// Names a person (or takes the name away with an empty one). A name another person has already joins the two ("Dieselbe Person wie"): the answer is the
    /// person that stays. The faces of the person are named in their sidecars.
    /// </summary>
    public static async Task<long> RenameAsync(long personId, string? name, CancellationToken cancellationToken = default)
    {
        var session = RequireWritable();
        var clean = Clean(name);
        if (!session.Store.PersonExists(personId))
        {
            throw new BusinessException(T("Diese Person gibt es nicht mehr.", "This person no longer exists."));
        }

        if (clean is not null && session.Store.PersonOfName(clean) is { } other && other != personId)
        {
            return await MergeAsync(personId, other, cancellationToken);
        }

        var photos = PhotosOf(session, personId);
        session.Store.RenamePerson(personId, clean);
        await WriteRegionsAsync(session, photos, cancellationToken);
        Changed();
        return personId;
    }

    /// <summary>"Dieselbe Person wie": a person joins another one (the same person in two groups, a child and the grown-up). The answer is the person that stays.</summary>
    public static async Task<long> MergeAsync(long personId, long intoId, CancellationToken cancellationToken = default)
    {
        var session = RequireWritable();
        if (personId == intoId)
        {
            throw new BusinessException(T("Wähle eine andere Person.", "Choose another person."), "MergeInto");
        }

        if (!session.Store.PersonExists(personId) || !session.Store.PersonExists(intoId))
        {
            throw new BusinessException(T("Diese Person gibt es nicht mehr.", "This person no longer exists."));
        }

        var photos = PhotosOf(session, personId).Concat(PhotosOf(session, intoId)).Distinct().ToList();
        session.Store.MergePeople(personId, intoId);
        await WriteRegionsAsync(session, photos, cancellationToken);
        Changed();
        return intoId;
    }

    /// <summary>
    /// "Das ist …" / "Verschieben zu …": faces go to the person of the name (a name nobody has yet makes a new person) and stay there; the person they leave is
    /// never given them again. Answers the person.
    /// </summary>
    public static async Task<long> AssignAsync(IReadOnlyCollection<long> faceIds, string? name, CancellationToken cancellationToken = default)
    {
        var session = RequireWritable();
        var clean = Clean(name) ?? throw new BusinessException(T("Gib einen Namen ein.", "Enter a name."), "Name");
        var person = session.Store.EnsurePerson(clean);
        return await AssignAsync(session, faceIds, person, cancellationToken);
    }

    /// <summary>Faces go to a person of this computer (one without a name too).</summary>
    public static async Task<long> AssignToAsync(IReadOnlyCollection<long> faceIds, long personId, CancellationToken cancellationToken = default)
    {
        var session = RequireWritable();
        if (!session.Store.PersonExists(personId))
        {
            throw new BusinessException(T("Diese Person gibt es nicht mehr.", "This person no longer exists."));
        }

        return await AssignAsync(session, faceIds, personId, cancellationToken);
    }

    private static async Task<long> AssignAsync(LibrarySession session, IReadOnlyCollection<long> faceIds, long personId, CancellationToken cancellationToken)
    {
        var faces = session.Store.FacesById(faceIds);
        if (faces.Count == 0)
        {
            throw new BusinessException(T("Wähle mindestens ein Gesicht.", "Choose at least one face."));
        }

        session.Store.AssignFaces(faces.Select(face => face.Id).ToList(), personId, rejectFormer: true);
        await WriteRegionsAsync(session, faces.Select(face => face.PhotoId).Distinct().ToList(), cancellationToken);
        Changed();
        return personId;
    }

    /// <summary>"Nicht diese Person": the faces leave the person and are never put there again (a named person: on every computer). Answers how many left.</summary>
    public static async Task<int> RejectAsync(long personId, IReadOnlyCollection<long> faceIds, CancellationToken cancellationToken = default)
    {
        var session = RequireWritable();
        var faces = session.Store.FacesById(faceIds).Where(face => face.PersonId == personId).ToList();
        if (faces.Count == 0)
        {
            return 0;
        }

        session.Store.AssignFaces(faces.Select(face => face.Id).ToList(), null, rejectFormer: true);
        await WriteRegionsAsync(session, faces.Select(face => face.PhotoId).Distinct().ToList(), cancellationToken);
        Changed();
        return faces.Count;
    }

    /// <summary>Forgets a person (nobody worth naming): their faces stay without a person, are never grouped again, and their name leaves the sidecars.</summary>
    public static async Task ForgetAsync(long personId, CancellationToken cancellationToken = default)
    {
        var session = RequireWritable();
        var faces = session.Store.FacesOfPerson(personId);
        session.Store.IgnoreFaces(faces.Select(face => face.Id).ToList());
        await WriteRegionsAsync(session, faces.Select(face => face.PhotoId).Distinct().ToList(), cancellationToken);
        Changed();
    }

    /// <summary>The face that shows the person from now on (this computer).</summary>
    public static void SetCover(long personId, long faceId)
    {
        var session = LibraryService.RequireSession();
        if (!session.Store.FacesOfPerson(personId).Any(face => face.Id == faceId))
        {
            throw new BusinessException(T("Dieses Gesicht gehört nicht zu der Person.", "This face doesn’t belong to the person."));
        }

        session.Store.SetCover(personId, faceId);
        Changed();
    }

    /// <summary>
    /// The round picture of a face: the square around it (the face and half of it again on every side), cut out of the photo upright and undeveloped,
    /// <see cref="FacePictureSize"/> pixels, JPEG; kept on this computer. Null when the photo cannot be read.
    /// </summary>
    public static async Task<byte[]?> FacePictureAsync(long faceId, CancellationToken cancellationToken = default)
    {
        if (LibraryService.Session is not { } session || session.Store.FacesById([faceId]) is not [var face] || session.Store.Find(face.PhotoId) is not { } photo)
        {
            return null;
        }

        var key = $"{face.Id}-{photo.Size}-{photo.Modified.ToUnixTimeMilliseconds()}-{face.X:0.####}-{face.Y:0.####}-{face.Width:0.####}".Replace(',', '.');
        var file = Path.Combine(AppPaths.LibraryDirectory(session.Library.Id), "faces", key + ".jpg");
        if (File.Exists(file))
        {
            return await File.ReadAllBytesAsync(file, cancellationToken);
        }

        try
        {
            var path = await session.Source.GetOriginalAsync(photo, cancellationToken);
            var data = await Task.Run(() => Cut(path, face.X, face.Y, face.Width, face.Height), cancellationToken);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllBytesAsync(file, data, cancellationToken);
            return data;
        }
        catch (Exception ex) when (ex is ImageDecodeException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The square around a face, inside the picture.</summary>
    internal static byte[] Cut(string path, double x, double y, double width, double height)
    {
        using var picture = ImageDecoder.Decode(path, Faces.FaceEngine.PictureEdge);
        var w = (double)picture.Width;
        var h = (double)picture.Height;
        var side = Math.Min(Math.Max(width * w, height * h) * 1.6, Math.Min(w, h));
        var left = Math.Clamp((x + width / 2) * w - side / 2, 0, w - side);
        var top = Math.Clamp((y + height / 2) * h - side / 2, 0, h - side);
        using var face = new SKBitmap(FacePictureSize, FacePictureSize);
        using (var canvas = new SKCanvas(face))
        using (var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true })
        {
            canvas.DrawBitmap(picture, new SKRect((float)left, (float)top, (float)(left + side), (float)(top + side)), new SKRect(0, 0, FacePictureSize, FacePictureSize),
                paint);
        }

        return ImageEncoder.Jpeg(face, 85);
    }

    /// <summary>A name as it is kept: spaces trimmed and single, at most <see cref="MaxNameLength"/> characters; empty = no name.</summary>
    public static string? Clean(string? name)
    {
        var text = string.Join(' ', (name ?? "").Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        return text.Length == 0 ? null : text.Length > MaxNameLength ? text[..MaxNameLength] : text;
    }

    /// <summary>
    /// The face regions a photo's sidecar should have: every face of a named person, and every face a named person was rejected for (with those names), left to
    /// right.
    /// </summary>
    internal static IReadOnlyList<FaceRegion> WantedRegions(CatalogStore store, long photoId)
    {
        var faces = store.FacesOfPhoto(photoId).Where(face => !face.Ignored).ToList();
        var notNames = store.NotNamesOf(faces.Select(face => face.Id).ToList());
        var regions = new List<FaceRegion>();
        foreach (var face in faces)
        {
            var name = face.PersonId is { } person ? store.NameOf(person) ?? "" : "";
            var not = notNames.TryGetValue(face.Id, out var list) ? list.Where(each => !each.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList() : [];
            if (name.Length == 0 && not.Count == 0)
            {
                continue;
            }

            regions.Add(new FaceRegion
            {
                X = Math.Round(face.X, 4), Y = Math.Round(face.Y, 4), Width = Math.Round(face.Width, 4), Height = Math.Round(face.Height, 4), Name = name, NotNames = not,
            });
        }

        return regions;
    }

    /// <summary>
    /// Writes the face regions the photos should have into their sidecars (only the ones that differ), through the normal change of marks – the sidecar, a line
    /// of this computer's journal, the index; then the faces follow the regions written.
    /// </summary>
    internal static async Task WriteRegionsAsync(LibrarySession session, IReadOnlyCollection<long> photoIds, CancellationToken cancellationToken)
    {
        LibraryService.BindTo(session);
        if (photoIds.Count == 0)
        {
            return;
        }

        // what another computer wrote meanwhile comes in first, so it is not written over
        FaceService.ApplyRegions(session);
        var wanted = photoIds.ToDictionary(id => id, id => WantedRegions(session.Store, id));
        var changing = wanted.Where(item => session.Store.FacesOf(item.Key) is var now && !now.SequenceEqual(item.Value)).Select(item => item.Key).ToList();
        if (changing.Count == 0)
        {
            return;
        }

        await CatalogService.ChangeMarksOfEachAsync(changing, photo => photo.Marks with { Faces = wanted[photo.Id] }, cancellationToken);
        FaceService.ApplyRegions(session);
    }

    private static List<long> PhotosOf(LibrarySession session, long personId) =>
        [.. session.Store.FacesOfPerson(personId).Select(face => face.PhotoId).Distinct()];

    private static LibrarySession RequireWritable()
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        if (session.Source.Root is null)
        {
            throw new BusinessException(T("Die Personen einer MatPhoto-Bibliothek benennst du in MatPhoto.", "You name the people of a MatPhoto library in MatPhoto."));
        }

        return session;
    }

    private static void Changed()
    {
        FaceService.RaisePeopleChanged();
        LibraryService.RaiseChanged();
    }
}

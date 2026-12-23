namespace MatPhoto.Core.Models;

/// <summary>Photo or video.</summary>
public enum MediaKind
{
    Photo = 0,
    Video = 1,
}

/// <summary>The flag of a photo (like Lightroom's pick and reject): a favourite is picked, a rejected photo is a candidate for the trash.</summary>
public enum PhotoFlag
{
    None = 0,
    Pick = 1,
    Reject = 2,
}

/// <summary>The colour label of a photo (the five labels of Lightroom and Bridge, written as <c>xmp:Label</c>).</summary>
public enum ColorLabel
{
    None = 0,
    Red = 1,
    Yellow = 2,
    Green = 3,
    Blue = 4,
    Purple = 5,
}

/// <summary>
/// What only the file tells of a photo (read with its metadata, kept in the index): the types of Entdecken that no column of the index says by itself – MatPhoto's
/// rules (its <c>MediaTraits</c> and <c>DateSource</c>).
/// </summary>
[Flags]
public enum PhotoTraits
{
    None = 0,

    /// <summary>A screenshot: a photo whose metadata says so (iOS writes "Screenshot" into the XMP of the PNG), or a file named like one.</summary>
    Screenshot = 1,

    /// <summary>A picture that moves: a GIF with several frames or an animated WebP.</summary>
    Animated = 2,

    /// <summary>No date: neither the metadata, the file name nor the album's name had one – the time of the file stands in.</summary>
    Undated = 4,
}

/// <summary>What a person marks on a photo. Written into its XMP sidecar, so every computer and every program that reads XMP sees it.</summary>
public sealed record PhotoMarks
{
    public static readonly PhotoMarks Empty = new();

    /// <summary>0 (none) to 5 stars.</summary>
    public int Rating { get; init; }

    public PhotoFlag Flag { get; init; }

    public ColorLabel Label { get; init; }

    /// <summary>Keywords; a hierarchy is written with <c>|</c> (<c>Familie|Julius</c>).</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    public string Title { get; init; } = "";

    public string Caption { get; init; } = "";

    public string Creator { get; init; } = "";

    public string Copyright { get; init; } = "";

    /// <summary>The faces the sidecar names (MWG regions): the people on the photo, and the faces a person said are not someone (<see cref="FaceRegion"/>).</summary>
    public IReadOnlyList<FaceRegion> Faces { get; init; } = [];

    /// <summary>
    /// When the photo was rejected (UTC, whole seconds; <c>thixphoto:RejectedAt</c>): set in the write that turns the flag to <see cref="PhotoFlag.Reject"/>, kept
    /// while it stays so, gone when it leaves it. A reject without it (Lightroom's, or one of before) is rejected all the same but never goes into the trash by the
    /// timer of its library (docs/FORMAT.md "Abgelehnt").
    /// </summary>
    public DateTimeOffset? RejectedAt { get; init; }

    /// <summary>
    /// These marks as they are written after <paramref name="before"/>: a photo that becomes rejected is rejected from <paramref name="now"/> on (unless these
    /// marks say when already), one that stays rejected keeps the moment it had (also none), any other has none.
    /// </summary>
    public PhotoMarks RejectionFrom(PhotoMarks before, DateTimeOffset now) => Flag != PhotoFlag.Reject
        ? this with { RejectedAt = null }
        : before.Flag == PhotoFlag.Reject
            ? this with { RejectedAt = before.RejectedAt }
            : this with { RejectedAt = RejectedAt ?? WholeSeconds(now) };

    /// <summary>A moment as the sidecar keeps it: UTC, whole seconds.</summary>
    public static DateTimeOffset WholeSeconds(DateTimeOffset moment) => DateTimeOffset.FromUnixTimeSeconds(moment.ToUnixTimeSeconds());

    public bool Equals(PhotoMarks? other) =>
        other is not null && Rating == other.Rating && Flag == other.Flag && Label == other.Label && Title == other.Title && Caption == other.Caption
        && Creator == other.Creator && Copyright == other.Copyright && Keywords.SequenceEqual(other.Keywords, StringComparer.Ordinal)
        && Faces.SequenceEqual(other.Faces) && RejectedAt == other.RejectedAt;

    public override int GetHashCode() => HashCode.Combine(Rating, Flag, Label, Title, Caption, Keywords.Count);
}

/// <summary>A photo as the index of a library knows it (one row of the catalog on this computer; the files are the truth).</summary>
public sealed record PhotoRecord
{
    public long Id { get; init; }

    /// <summary>The path in the library with <c>/</c> (<c>2023/2023.11.09 Hochzeit/IMG_0001.JPG</c>); for MatPhoto the server's id as <c>matphoto:&lt;id&gt;</c>.</summary>
    public string Path { get; init; } = "";

    /// <summary>The album (folder) path, <c>""</c> for the top of the library.</summary>
    public string AlbumPath { get; init; } = "";

    public string FileName { get; init; } = "";

    public MediaKind Kind { get; init; }

    public bool IsRaw { get; init; }

    public long Size { get; init; }

    /// <summary>When the file was last written (UTC); with the size it says whether the file changed.</summary>
    public DateTimeOffset Modified { get; init; }

    /// <summary>When it was taken (the wall clock of the camera), or the time of the file.</summary>
    public DateTime TakenDate { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    public string? CameraMake { get; init; }

    public string? CameraModel { get; init; }

    public string? LensModel { get; init; }

    public double? FNumber { get; init; }

    public double? ExposureTime { get; init; }

    public int? Iso { get; init; }

    public double? FocalLength { get; init; }

    public double? Latitude { get; init; }

    public double? Longitude { get; init; }

    /// <summary>What only the file tells (a screenshot, an animation, no date); a MatPhoto library knows only the screenshots by their names.</summary>
    public PhotoTraits Traits { get; init; }

    public PhotoMarks Marks { get; init; } = PhotoMarks.Empty;

    /// <summary>The photo is shown developed (its development changes the picture: <see cref="EditStamp"/> is not empty).</summary>
    public bool IsEdited { get; init; }

    /// <summary>A short fingerprint of the development settings (empty: none); thumbnails are kept per fingerprint.</summary>
    public string EditStamp { get; init; } = "";

    /// <summary>For MatPhoto: the id on the server.</summary>
    public string? RemoteId { get; init; }

    /// <summary>
    /// For MatPhoto: the version of the pictures the server renders of the photo, as a number (0: a photo MatPhoto develops itself, or a MatPhoto that does not
    /// tell it). It changes whenever the server renders the photo anew (its development or its engine changed) – never with a mark –, so its thumbnails and
    /// previews are kept per version too.
    /// </summary>
    public long PictureVersion { get; init; }

    /// <summary>
    /// The sidecar could not be read when the photo was indexed (another program held it, the access was missing): the marks and the development the index has
    /// are not (all) what the file says. Every scan reads it again, and a change reads it first.
    /// </summary>
    public bool SidecarUnread { get; init; }

    /// <summary>
    /// The fingerprint of the file's content (<see cref="Files.ContentHash"/>), or null while nobody needed it: the import computes it when a file of the same
    /// size comes in and keeps it in the index; MatPhoto answers it with every photo; a scan that finds the file changed forgets it.
    /// </summary>
    public string? ContentHash { get; init; }

    /// <summary>
    /// What the video engine read from a video (null: a photo, or a video not read yet – its poster tile reads it). Kept per file: a file that changed forgets it.
    /// </summary>
    public VideoFacts? Video { get; init; }

    /// <summary>The length of a video when it is known (<see cref="Video"/>, or the server's for MatPhoto).</summary>
    public int? DurationMs { get; init; }

    /// <summary>What a person set on a video (range, poster, sound); <see cref="VideoEdit.Empty"/> for a photo.</summary>
    public VideoEdit VideoEdit { get; init; } = VideoEdit.Empty;

    /// <summary>The person's turn of a video in quarter turns clockwise (its development's <see cref="DevelopSettings.Rotation"/>): what its poster shows.</summary>
    public int VideoRotation { get; init; }

    /// <summary>The person's mirror of a video (<see cref="DevelopSettings.FlipHorizontal"/>).</summary>
    public bool VideoFlip { get; init; }

    /// <summary>The length a video shows (its range, §2.3 of the video format); null when not known.</summary>
    public int? ShownDurationMs
    {
        get
        {
            if (DurationMs is not { } duration || duration <= 0)
            {
                return null;
            }

            var (start, end) = VideoEdit.Range(duration);
            return end - start;
        }
    }

    /// <summary>The camera in words: the model, with the make in front when the model does not name it (<c>Canon EOS R6</c>, <c>NIKON Z 6</c>).</summary>
    public string Camera
    {
        get
        {
            var make = CameraMake?.Trim() ?? "";
            var model = CameraModel?.Trim() ?? "";
            if (model.Length == 0)
            {
                return make;
            }

            return make.Length == 0 || model.StartsWith(make.Split(' ')[0], StringComparison.OrdinalIgnoreCase) ? model : $"{make} {model}";
        }
    }
}

/// <summary>
/// An album: a folder of the library with photos in it (the album IS the folder; renaming it renames the folder). It may lie in another album, as a folder in a
/// folder.
/// </summary>
public sealed record AlbumRecord
{
    /// <summary>The folder path in the library (<c>2023/2023.11.09 Hochzeit</c>).</summary>
    public string Path { get; init; } = "";

    /// <summary>The folder name.</summary>
    public string Name { get; init; } = "";

    /// <summary>The date in the name (<c>2023.11.09</c>), or the date of the first photo.</summary>
    public DateOnly? Date { get; init; }

    /// <summary>The name without its date (<c>Hochzeit</c>).</summary>
    public string Title { get; init; } = "";

    public int PhotoCount { get; init; }

    public long CoverPhotoId { get; init; }

    public DateTime? FirstTaken { get; init; }

    public DateTime? LastTaken { get; init; }
}

/// <summary>Why the chooser of an album shows an album where it does.</summary>
public enum AlbumChoiceGroup
{
    /// <summary>Photos went into it last.</summary>
    Recent,

    /// <summary>It is of the days of the photos.</summary>
    SameDays,

    All,
}

/// <summary>An album photos can move into (<c>AlbumService.ChoicesFor</c>).</summary>
public sealed record AlbumChoice(AlbumRecord Album, AlbumChoiceGroup Group);

/// <summary>
/// A place an album can lie in (<c>AlbumService.MoveTargets</c>): "Oberste Ebene" (<see cref="Path"/> empty: where a new album of its date goes – its year folder
/// when the library uses them), the top of a library with year folders (<see cref="LibraryTopPath"/>) or a folder of the library (an album or a plain folder such
/// as a year), with its depth in the tree of folders.
/// </summary>
public sealed record AlbumPlace(string Path, string Name, int Depth)
{
    /// <summary>
    /// The key of the top of the library itself in a library with year folders – there it is not "Oberste Ebene", which means the year folder of an album's date.
    /// No folder of a library has this path.
    /// </summary>
    public const string LibraryTopPath = "/";

    /// <summary>"Oberste Ebene": the place of an album's date.</summary>
    public bool IsTopLevel => Path.Length == 0;

    /// <summary>The top of a library with year folders ("Bibliothek (ganz oben)"): not in a year folder.</summary>
    public bool IsLibraryTop => Path == LibraryTopPath;

    /// <summary>Its name, as a list shows it – what typing in a list of places looks for, and what a screen reader says.</summary>
    public override string ToString() => Name;
}

/// <summary>What an album holds (<c>AlbumService.ContentsOf</c>): every photo in it and in the albums inside it, and those albums (their paths, in the order of the tree).</summary>
public sealed record AlbumContents(int PhotoCount, IReadOnlyList<string> Albums);

/// <summary>The metadata of a file (all optional: a screenshot has no camera, a scan no date).</summary>
public sealed class PhotoMetadata
{
    public DateTime? TakenDate { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    /// <summary>The EXIF orientation (1 = as stored; 5 to 8 = turned by 90 degrees).</summary>
    public int Orientation { get; set; } = 1;

    public string? CameraMake { get; set; }

    public string? CameraModel { get; set; }

    public string? LensModel { get; set; }

    public double? FNumber { get; set; }

    public double? ExposureTime { get; set; }

    public int? Iso { get; set; }

    public double? FocalLength { get; set; }

    public double? Latitude { get; set; }

    public double? Longitude { get; set; }

    /// <summary>Marks the file carries itself (XMP written into the JPEG by a camera or another program).</summary>
    public PhotoMarks? EmbeddedMarks { get; set; }

    /// <summary>The software or a comment says it is a screenshot (iOS writes "Screenshot" into the XMP of the PNG).</summary>
    public bool SaysScreenshot { get; set; }

    /// <summary>How long a video is, as its header says (null: a photo, or the header does not say).</summary>
    public int? DurationMs { get; set; }

    /// <summary>The picture moves: a GIF with more than one frame, a WebP with an animation (what MatPhoto counts as "Animationen").</summary>
    public bool IsAnimated { get; set; }
}

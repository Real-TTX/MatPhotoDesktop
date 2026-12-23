namespace MatPhoto.Core.Models;

/// <summary>
/// A photo a move, a trash or a restore left where it is: its id in the index (0: it has none, a photo of the trash) and what a person reads
/// ("IMG_2041.JPG ist in einem anderen Programm geöffnet").
/// </summary>
public sealed record PhotoFailure(long Id, string Text);

/// <summary>
/// What a move, a trash or a restore did: how many of the photos asked for (the video of a Live Photo that went along is not counted) and those that stayed.
/// One photo that fails never stops the others.
/// </summary>
public sealed record PhotoChange(int Done, IReadOnlyList<PhotoFailure> Failed)
{
    public static readonly PhotoChange None = new(0, []);

    /// <summary>What else a person should know: a collection that could not be saved.</summary>
    public string? Note { get; init; }

    /// <summary>Photos of a move that lie in the album already.</summary>
    public int AlreadyThere { get; init; }

    /// <summary>A person stopped it ("Abbrechen"): what is not named stayed where it was.</summary>
    public bool IsStopped { get; init; }

    /// <summary>What takes it back ("Rückgängig"); null when nothing changed, or when it cannot be taken back.</summary>
    public AlbumStep? Undo { get; init; }

    /// <summary>The albums that lie somewhere else now (what an undo put back): the pages follow them.</summary>
    public IReadOnlyList<(string From, string To)> Albums { get; init; } = [];

    /// <summary>Which photos stayed and why, in one line: the first three reasons, and the note.</summary>
    public string Reasons
    {
        get
        {
            var texts = Failed.Select(failure => failure.Text).Distinct().ToList();
            return string.Join(" · ", texts.Take(3).Append(Note).OfType<string>()) + (texts.Count > 3 ? " …" : "");
        }
    }
}

/// <summary>A file that moved: where it was, where it is (paths of the library), and whether it was asked for (not the video a Live Photo took along).</summary>
internal readonly record struct MovedFile(string From, string To, bool IsAsked);

/// <summary>
/// One change of albums a person can take back while its library is open: photos moved into an album, an album moved, renamed or merged, a new album made from
/// chosen photos. It holds paths only – what lies elsewhere meanwhile stays there.
/// </summary>
public sealed record AlbumStep
{
    internal IReadOnlyList<MovedFile> Photos { get; init; } = [];

    internal IReadOnlyList<(string From, string To)> Albums { get; init; } = [];

    /// <summary>Folders it left empty or removed: made again when photos or albums go back into them and they are gone.</summary>
    internal IReadOnlyList<string> Emptied { get; init; } = [];

    /// <summary>The album it made: it goes again when nothing is left in it.</summary>
    internal string? Made { get; init; }

    /// <summary>How many photos go back (the progress).</summary>
    public int PhotoCount => Photos.Count(photo => photo.IsAsked);
}

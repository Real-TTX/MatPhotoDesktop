namespace ThixPhoto.Core.Models;

/// <summary>
/// A face on a photo as its sidecar keeps it (an MWG region, <c>mwg-rs:Regions</c>, which Lightroom, digiKam and MatPhoto read): where it is – relative to the
/// photo upright (its EXIF orientation applied) and before any development (crop, turn), 0 to 1 from the top left – who it is (<see cref="Name"/>, empty: nobody
/// named yet) and who it is not (<see cref="NotNames"/>, "Nicht diese Person": no computer puts the face to them again).
/// </summary>
public sealed record FaceRegion
{
    public double X { get; init; }

    public double Y { get; init; }

    public double Width { get; init; }

    public double Height { get; init; }

    /// <summary>The person's name; empty when the region only says who it is not.</summary>
    public string Name { get; init; } = "";

    /// <summary>The people this face is not (ThixPhoto's own <c>thixphoto:NotNames</c> in the region; other programs keep it or leave it).</summary>
    public IReadOnlyList<string> NotNames { get; init; } = [];

    public bool Equals(FaceRegion? other) =>
        other is not null && Same(X, other.X) && Same(Y, other.Y) && Same(Width, other.Width) && Same(Height, other.Height)
        && string.Equals(Name, other.Name, StringComparison.Ordinal) && NotNames.SequenceEqual(other.NotNames, StringComparer.Ordinal);

    public override int GetHashCode() => HashCode.Combine(Math.Round(X, 3), Math.Round(Y, 3), Name);

    /// <summary>How much two boxes overlap: their intersection over their union (0 to 1).</summary>
    public static double Overlap(double x1, double y1, double w1, double h1, double x2, double y2, double w2, double h2)
    {
        var w = Math.Min(x1 + w1, x2 + w2) - Math.Max(x1, x2);
        var h = Math.Min(y1 + h1, y2 + h2) - Math.Max(y1, y2);
        if (w <= 0 || h <= 0)
        {
            return 0;
        }

        var inter = w * h;
        return inter / (w1 * h1 + w2 * h2 - inter);
    }

    // the sidecar keeps four decimals: a region read back is the same region
    private static bool Same(double a, double b) => Math.Abs(a - b) < 0.0002;
}

/// <summary>A person on the page Personen: the name (null: not named yet), on how many photos, the face that shows them.</summary>
public sealed record PersonCard(long Id, string? Name, int Photos, long CoverFaceId);

/// <summary>A face of a person (the page of a person: move, "Nicht diese Person").</summary>
public sealed record PersonFace(long Id, long PhotoId, bool IsConfirmed);

/// <summary>A face on a photo (the info panel): of a person (a name or not yet), or of nobody yet.</summary>
public sealed record PhotoPerson(long? PersonId, string? Name, long FaceId);

/// <summary>What the page Personen lists.</summary>
public enum PeopleFilter
{
    All = 0,
    Named = 1,
    Unnamed = 2,
}

/// <summary>How far the recognition of faces is in the open library (the settings, the page Personen).</summary>
public sealed record FaceStatus(bool IsEnabled, bool CanRecognize, int Photos, int Looked, int Faces, int People, int Named);

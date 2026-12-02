namespace ThixPhoto.Core.Models;

/// <summary>
/// A photo in the trash of a library (<c>.thixphoto/trash/&lt;when&gt;/&lt;its path&gt;</c>; for MatPhoto its trash on the server). Nothing is deleted for good
/// until the trash is emptied.
/// </summary>
public sealed record TrashEntry
{
    /// <summary>The key of the entry (the path inside the trash, or the id on the MatPhoto server).</summary>
    public string Id { get; init; } = "";

    /// <summary>Where it was in the library (it goes back there).</summary>
    public string OriginalPath { get; init; } = "";

    public string FileName { get; init; } = "";

    public long Size { get; init; }

    public DateTimeOffset DeletedDate { get; init; }

    public MediaKind Kind { get; init; }
}

/// <summary>What a scan found.</summary>
public sealed record ScanResult(int Added, int Changed, int Removed, int Failed, int Total)
{
    public static readonly ScanResult None = new(0, 0, 0, 0, 0);

    public bool HasChanges => Added + Changed + Removed > 0;
}

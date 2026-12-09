namespace ThixPhoto.Core.Models;

/// <summary>Where the photos of a library live.</summary>
public enum LibraryKind
{
    /// <summary>A folder of this computer, an external drive or a share the system has mounted already (<c>\\nas\fotos</c>, <c>/Volumes/Fotos</c>).</summary>
    Folder = 0,

    /// <summary>A share of a NAS over SMB with its own sign-in: ThixPhoto connects it itself (Windows: a network connection, macOS: a mount).</summary>
    NetworkShare = 1,

    /// <summary>A MatPhoto server: the photos stay there, ThixPhoto reads and changes them through MatPhoto's API for apps.</summary>
    MatPhoto = 2,
}

/// <summary>
/// A photo library: a place where photos live in album folders with human readable names (<c>2023/2023.11.09 Hochzeit Julius/IMG_0001.JPG</c>) and the
/// library's own data in <c>.thixphoto/</c> beside them (see docs/FORMAT.md). Every computer that opens the same place sees the same library; the
/// definition travels through the ThixCloud (without the password, which stays protected on each computer).
/// </summary>
public sealed record Library
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = "";

    public LibraryKind Kind { get; init; }

    /// <summary><see cref="LibraryKind.Folder"/>: the folder (absolute path or UNC path).</summary>
    public string FolderPath { get; init; } = "";

    /// <summary><see cref="LibraryKind.NetworkShare"/>: the share as <c>\\server\share\path</c> or <c>smb://server/share/path</c>.</summary>
    public string ShareAddress { get; init; } = "";

    /// <summary><see cref="LibraryKind.NetworkShare"/>: the user name of the share (empty: as guest or with the sign-in of the system).</summary>
    public string UserName { get; init; } = "";

    /// <summary><see cref="LibraryKind.MatPhoto"/>: the address of the MatPhoto server.</summary>
    public string ServerUrl { get; init; } = "";

    /// <summary><see cref="LibraryKind.MatPhoto"/>: the library (storage) on the server.</summary>
    public string RemoteLibraryId { get; init; } = "";

    /// <summary><see cref="LibraryKind.MatPhoto"/>: the account the device signed in with (shown, not secret).</summary>
    public string AccountName { get; init; } = "";

    /// <summary>A password or a device token is kept for it on this computer (never in the cloud).</summary>
    public bool HasSecret { get; init; }

    /// <summary>Import new photos into year folders (<c>2023/2023.11.09 Hochzeit</c>) instead of the top of the library.</summary>
    public bool UsesYearFolders { get; init; } = true;

    /// <summary>The date pattern of new album names (<c>yyyy.MM.dd</c> like MatPhoto).</summary>
    public string AlbumDateFormat { get; init; } = "yyyy.MM.dd";

    public DateTimeOffset CreateDate { get; init; }

    public DateTimeOffset UpdateDate { get; init; }

    /// <summary>The place in words (the folder, the share, the server).</summary>
    public string Address => Kind switch
    {
        LibraryKind.Folder => FolderPath,
        LibraryKind.NetworkShare => ShareAddress,
        _ => ServerUrl,
    };
}

/// <summary>A library as the list of libraries shows it: the definition and what this computer knows about it now.</summary>
public sealed record LibrarySummary(Library Library, int PhotoCount, int AlbumCount, DateTimeOffset? LastScan, bool IsCurrent);

/// <summary>
/// "Abgelehnte nach … Tagen in den Papierkorb" of a library (<c>rejectedTrashDays</c>): 0 = off (the default), else the days after its rejection
/// (<see cref="PhotoMarks.RejectedAt"/>) a rejected photo goes into the trash – the same on every computer. A folder library keeps it in its manifest
/// (<c>.thixphoto/library.json</c>) and the computer that has it open trashes them; MatPhoto keeps it itself and trashes them on the server
/// (<see cref="IsSetInMatPhoto"/>: ThixPhoto shows it, never changes it). <see cref="CanChange"/>: this computer may change it now.
/// </summary>
public sealed record RejectedTrash(int Days, bool IsSetInMatPhoto, bool CanChange)
{
    /// <summary>The choices: off, a week, a month, three months.</summary>
    public static readonly IReadOnlyList<int> Choices = [0, 7, 30, 90];

    public bool IsOn => Days > 0;
}

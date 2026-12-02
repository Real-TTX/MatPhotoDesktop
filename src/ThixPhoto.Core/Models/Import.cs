namespace ThixPhoto.Core.Models;

/// <summary>A file the import found in the source (a memory card, a folder, a phone).</summary>
public sealed record ImportItem
{
    public string SourcePath { get; init; } = "";

    /// <summary>The folder it lies in, relative to the source (<c>DCIM/100CANON</c>).</summary>
    public string SourceFolder { get; init; } = "";

    public string FileName { get; init; } = "";

    public long Size { get; init; }

    public DateTime TakenDate { get; init; }

    public MediaKind Kind { get; init; }

    public bool IsRaw { get; init; }

    /// <summary>The library has this photo already (name, size and time taken): left out unless the person picks it.</summary>
    public bool IsDuplicate { get; init; }

    /// <summary>Chosen for the import.</summary>
    public bool IsSelected { get; init; } = true;
}

/// <summary>One album the import suggests: a day (or a folder a person named) with its photos; the person checks the name.</summary>
public sealed record ImportGroup
{
    public string Key { get; init; } = "";

    /// <summary>The date of the album name.</summary>
    public DateOnly? Date { get; init; }

    /// <summary>The title of the album name (empty: only the date).</summary>
    public string Title { get; init; } = "";

    /// <summary>An album the photos go into that exists already (its path), or empty for a new one.</summary>
    public string ExistingAlbumPath { get; init; } = "";

    public IReadOnlyList<ImportItem> Items { get; init; } = [];

    public int SelectedCount => Items.Count(item => item.IsSelected);
}

/// <summary>What the import found and suggests.</summary>
public sealed record ImportPlan
{
    public string SourceFolder { get; init; } = "";

    public IReadOnlyList<ImportGroup> Groups { get; init; } = [];

    public int FileCount => Groups.Sum(group => group.Items.Count);

    public int DuplicateCount => Groups.Sum(group => group.Items.Count(item => item.IsDuplicate));

    public long SelectedBytes => Groups.Sum(group => group.Items.Where(item => item.IsSelected).Sum(item => item.Size));
}

/// <summary>How far an import or an export is.</summary>
public sealed record WorkProgress(int Done, int Total, string Current)
{
    public double Fraction => Total == 0 ? 0 : (double)Done / Total;
}

/// <summary>What an import did (<see cref="DescribedLater"/>: photos the AI describes now in the background).</summary>
public sealed record ImportResult(int Imported, int Skipped, int Failed, IReadOnlyList<string> Albums, IReadOnlyList<string> Errors, int DescribedLater = 0);

/// <summary>What an export did.</summary>
public sealed record ExportResult(int Exported, int Failed, string Folder, IReadOnlyList<string> Errors);

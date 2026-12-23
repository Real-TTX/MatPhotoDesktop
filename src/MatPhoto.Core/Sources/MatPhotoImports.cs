using System.Globalization;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Sources;

/// <summary>
/// MatPhoto's import on the wire and the review of this app, both ways: <see cref="ToImport"/> makes a <see cref="ServerImport"/> with a plan of the review
/// (a group's key is MatPhoto's group id, a file's <see cref="ImportItem.SourcePath"/> its item id; a group switched off is <see cref="ImportFate.Skip"/>; the
/// name of a group split into its date and title), <see cref="ToDecision"/> the decisions MatPhoto takes from a plan.
/// </summary>
internal static class MatPhotoImports
{
    /// <summary>What <see cref="ImportItem.DuplicateOf"/> of a file MatPhoto left out as a duplicate says (MatPhoto does not tell which photo has it).</summary>
    public const string Duplicate = "MatPhoto";

    /// <summary>
    /// The import as the review shows it. A MatPhoto that sends no <c>canSkip</c> is older than the edits of 15.12.2026 (a file skipped, moved, albums merged, the
    /// preview): <see cref="ImportPlan.ServerEdits"/> stays off – the only sign of it (a route MatPhoto does not have answers 401 like an expired sign-in).
    /// </summary>
    public static ServerImport ToImport(MatPhotoImportDto import, Library library)
    {
        var remote = library.RemoteLibraryId;
        var albums = import.AlbumChoices
            .Where(choice => choice.Library == remote && choice.Id.Length > 0 && choice.Path.Length > 0)
            .Select(choice => new ServerAlbum(choice.Id, choice.Path, choice.Name.Length > 0 ? choice.Name : LibraryLayout.NameOf(choice.Path),
                choice.StartDate is { } start ? DateOnly.FromDateTime(start) : AlbumNames.Parse(LibraryLayout.NameOf(choice.Path)).Date))
            .ToList();
        foreach (var existing in import.Groups.Select(group => group.ExistingAlbum).OfType<MatPhotoAlbumRefDto>())
        {
            if (existing.Library == remote && existing.Id.Length > 0 && !albums.Any(album => album.Id == existing.Id))
            {
                albums.Add(new ServerAlbum(existing.Id, existing.Path, LibraryLayout.NameOf(existing.Path), AlbumNames.Parse(LibraryLayout.NameOf(existing.Path)).Date));
            }
        }

        var groups = import.Groups.OrderBy(group => group.Position).Select(group => ToGroup(group, remote)).ToList();
        var plan = new ImportPlan
        {
            LibraryId = library.Id,
            Token = import.Token,
            SourceFolder = import.Source.Path is { Length: > 0 } path ? path : import.Source.Name ?? "",
            InPlace = import.Inbox == true || import.InPlace,
            Into = PlaceOf(import.Target.Folder, library.UsesYearFolders, import.Target.YearFolders == true),
            ServerYears = import.Target.YearFolders is not null,
            Groups = groups,
            Duplicates = [.. import.Duplicates.Select(item => ToItem(item, null) with { DuplicateOf = Duplicate })],
            Unreadable = [.. import.Unreadable.Select(item => ToItem(item, null) is var read && read.Error.Length == 0 ? read with { Error = T("nicht lesbar", "unreadable") } : read)],
            CanSkip = import.CanSkip ?? true,
            ServerEdits = import.CanSkip is not null,
            ServerAlbums = albums,
        };

        // where the files of a done import went: as MatPhoto says it, an older one the album of a group, else the folder MatPhoto made of its name in the target
        // folder – never an album of another library (this library has no such album to open)
        var here = import.Groups.Where(group => !(group.ExistingAlbum is { } album && album.Library != remote)).ToList();
        var into = import.Albums is { } albumsMade
            ? albumsMade.Where(album => album.Library == remote && album.Path.Length > 0).Select(album => album.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : here
            .Where(group => group.Items.Any(item => item.State == "imported"))
            .Select(group => group.ExistingAlbum is { } album && album.Library == remote && album.Path.Length > 0
                ? album.Path
                : LibraryLayout.Join(import.Target.Folder.Trim('/'), AlbumNames.Clean(group.Name)))
            .Where(album => album.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new ServerImport
        {
            Token = import.Token,
            State = StateOf(import.State),
            Total = import.Total,
            Done = import.Done,
            Imported = import.Imported,
            ImportedHere = here.Sum(group => group.Items.Count(item => item.State == "imported")),
            Skipped = import.Skipped,
            Failed = import.Failed,
            Rejected = import.Rejected,
            Discarded = import.Discarded,
            Waiting = import.Waiting ?? 0,
            Message = import.Message,
            Albums = into,
            Errors = [.. import.Groups.SelectMany(group => group.Items).Where(item => item.State == "failed")
                .Select(item => item.Error is { Length: > 0 } error ? $"{item.FileName}: {error}" : item.FileName)],
            Plan = plan,
        };
    }

    /// <summary>
    /// The decisions of a review for <c>decide</c>: the target (this library, the folder of <see cref="ImportPlan.Into"/>), every album – its name only when the
    /// person changed it (<see cref="ImportGroup.TitleEdited"/>), whether it is imported (a skipped one is switched off and keeps its fate), the album of the
    /// library it goes into (none: a new folder) –, and the files whose fate or place in "Aussortieren" differs from MatPhoto's last answer
    /// (<paramref name="before"/>; null: every file).
    /// </summary>
    public static MatPhotoImportDecision ToDecision(ImportPlan plan, ImportPlan? before, Library library, bool start)
    {
        var ids = plan.ServerAlbums.GroupBy(album => album.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.First().Id, StringComparer.OrdinalIgnoreCase);
        var groups = new List<MatPhotoDecisionGroup>();
        foreach (var group in plan.Groups)
        {
            // an album of this library by its id, else the album of another library MatPhoto's review has (sent as it is), else null: a new folder
            var album = group.OtherLibraryAlbum?.Id;
            if (group.ExistingAlbumPath.Length > 0 && !ids.TryGetValue(group.ExistingAlbumPath, out album))
            {
                throw new BusinessException(F("Das Album „{0}“ kann diese Fotos nicht aufnehmen. Wähle ein anderes.", "The album “{0}” can’t take these photos. Choose another one.",
                    LibraryLayout.NameOf(group.ExistingAlbumPath)), "Album");
            }

            groups.Add(new MatPhotoDecisionGroup(group.Key, group.TitleEdited ? AlbumNames.Compose(group.Date, group.Title, library.AlbumDateFormat) : null,
                group.Fate != ImportFate.Skip, album, group.Fate == ImportFate.Skip ? null : FateText(group.Fate)));
        }

        var known = (before?.Groups ?? []).SelectMany(group => group.Items).GroupBy(item => item.SourcePath, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var items = plan.Groups.SelectMany(group => group.Items)
            .Where(item => before is null || !known.TryGetValue(item.SourcePath, out var was) || was.Fate != item.Fate || was.RuleDismissed != item.RuleDismissed)
            .Select(item => new MatPhotoDecisionItem(item.SourcePath, item.Fate is { } fate ? FateText(fate) : null, item.RuleIndex is null ? null : item.RuleDismissed))
            .ToList();
        return new MatPhotoImportDecision(new MatPhotoDecisionTarget(library.RemoteLibraryId, ServerFolder(plan.Into), plan.ServerYears ? InYears(plan.Into) : null), groups, items, start);
    }

    /// <summary>A row of "Wartet auf dich" from <c>import/waiting</c>: sorted by MatPhoto (no folder here), its open review "Weiter prüfen".</summary>
    public static WaitingImport ToWaiting(MatPhotoWaitingDto row) => new()
    {
        Key = row.Library + "|" + row.Path,
        Name = row.Name.Length > 0 ? row.Name : LibraryLayout.NameOf(row.Path),
        Count = row.Count,
        Bytes = row.Bytes,
        Path = row.Path,
        Storage = row.Library,
        Review = row.Review is { Length: > 0 } review ? review : null,
        Held = row.Held,
    };

    /// <summary>An import of MatPhoto's history as a run of "Zuletzt importiert": named after its folder when MatPhoto tells it, else after its storage.</summary>
    public static ImportRun ToRun(MatPhotoImportRowDto row, Guid libraryId) => new()
    {
        LibraryId = libraryId,
        Date = (row.FinishedDate ?? row.CreateDate).ToLocalTime().DateTime,
        Source = row.Path is { Length: > 0 } path && LibraryLayout.NameOf(path.Trim('/')) is { Length: > 0 } folder ? folder : row.Source,
        Moved = true,
        Imported = row.Imported,
        Skipped = row.Skipped,
        Failed = row.Failed,
        Cancelled = row.State == "cancelled",
        Token = row.Token,
    };

    /// <summary>A state of MatPhoto's import; one this app does not know counts as failed (nothing is asked again).</summary>
    public static ServerImportState StateOf(string state) =>
        Enum.TryParse<ServerImportState>(state, ignoreCase: true, out var known) && Enum.IsDefined(known) && !int.TryParse(state, out _) ? known : ServerImportState.Failed;

    /// <summary>
    /// "Neue Alben in" of a folder of MatPhoto's target: its top is "Oberste Ebene" – of a library with year folders the top itself
    /// (<see cref="AlbumPlace.LibraryTopPath"/>) –, and <paramref name="years"/> a folder per year in it (<see cref="YearPart"/>).
    /// </summary>
    public static string PlaceOf(string folder, bool usesYearFolders, bool years = false)
    {
        var path = folder.Trim('/');
        return years ? LibraryLayout.Join(path, YearPart) : path.Length == 0 && usesYearFolders ? AlbumPlace.LibraryTopPath : path;
    }

    /// <summary>The last part of a place where MatPhoto makes a folder per year.</summary>
    public const string YearPart = "{year}";

    /// <summary>Whether new albums of MatPhoto's review go into a folder per year at this place.</summary>
    public static bool InYears(string into) => into == YearPart || into.EndsWith("/" + YearPart, StringComparison.Ordinal);

    /// <summary>The folder MatPhoto's new albums go into for "Neue Alben in" (the top: ""), without the one per year.</summary>
    public static string ServerFolder(string into) => into == AlbumPlace.LibraryTopPath ? "" : (InYears(into) ? into[..^YearPart.Length] : into).Trim('/');

    public static string FateText(ImportFate fate) => fate switch
    {
        ImportFate.Reject => "reject",
        ImportFate.Discard => "discard",
        ImportFate.Skip => "skip",
        _ => "import",
    };

    public static ImportFate? FateOf(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "import" => ImportFate.Import,
        "reject" => ImportFate.Reject,
        "discard" => ImportFate.Discard,
        "skip" => ImportFate.Skip,
        _ => null,
    };

    /// <summary>
    /// An album of MatPhoto's review: named as MatPhoto names it – one that goes into an album of the library after that album, as the review shows it; one that
    /// goes into an album of another library keeps that album (<see cref="ImportGroup.OtherLibraryAlbum"/>).
    /// </summary>
    private static ImportGroup ToGroup(MatPhotoImportGroupDto group, string remote)
    {
        var existing = group.ExistingAlbum is { } album && album.Library == remote ? album.Path : "";
        var other = group.ExistingAlbum is { Id.Length: > 0 } foreign && foreign.Library != remote
            ? new ServerAlbum(foreign.Id, foreign.Path, LibraryLayout.NameOf(foreign.Path), AlbumNames.Parse(LibraryLayout.NameOf(foreign.Path)).Date)
            : null;
        var (date, title) = AlbumNames.Parse(existing.Length > 0 ? LibraryLayout.NameOf(existing) : group.Name);
        var fate = FateOf(group.Fate) is { } own && own != ImportFate.Skip ? own : ImportFate.Import;
        return new ImportGroup
        {
            Key = group.Id,
            Reason = group.Reason switch
            {
                "place" => ImportReason.Place,
                "folder" => ImportReason.Folder,
                "screenshots" => ImportReason.Screenshots,
                "nodate" => ImportReason.NoDate,
                _ => ImportReason.Time,
            },
            Date = date,
            Title = title,
            Place = group.Place,
            ExistingAlbumPath = existing,
            OtherLibraryAlbum = other,
            Fate = group.Include ? fate : ImportFate.Skip,
            Items = [.. group.Items.Select(item => ToItem(item, group.StartDate))],
        };
    }

    /// <summary>
    /// A file of MatPhoto's import. Its own fate holds in a skipped album (<see cref="ImportItem.FateChosen"/>) as MatPhoto runs it (its <c>ImportService.Imports</c>
    /// and <c>Discards</c>): a discard always – also the one a rule gave –, an import or a rejection only when it is not what its rule does.
    /// </summary>
    private static ImportItem ToItem(MatPhotoImportItemDto item, DateTime? fallback)
    {
        var fate = FateOf(item.Fate);
        var action = item.Rule is { } rule ? InboxRules.ActionOf(rule.Then) ?? InboxRuleAction.Suggest : (InboxRuleAction?)null;
        var ruleFate = action switch { InboxRuleAction.Reject => ImportFate.Reject, InboxRuleAction.Discard => ImportFate.Discard, _ => (ImportFate?)null };
        return new ImportItem
        {
            SourcePath = item.Id,
            FileName = item.FileName,
            Kind = item.Kind == "video" ? MediaKind.Video : MediaKind.Photo,
            TakenDate = item.TakenDate ?? fallback ?? default,
            DateSource = item.TakenDate is null ? ImportDateSource.FileTime : ImportDateSource.Metadata,
            Place = item.City,
            Error = item.Error ?? "",
            Fate = fate,
            FateChosen = fate is ImportFate.Skip or ImportFate.Discard || (fate is not null && (item.Rule is null || item.Rule.Dismissed || fate != ruleFate)),
            RuleIndex = item.Rule is null ? null : 0,
            RuleReason = item.Rule?.Reason ?? "",
            RuleAction = action,
            RuleDismissed = item.Rule?.Dismissed ?? false,
            HasThumbnail = item.HasThumb ?? true,
        };
    }
}

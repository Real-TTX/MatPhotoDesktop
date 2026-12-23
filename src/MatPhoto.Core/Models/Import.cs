namespace MatPhoto.Core.Models;

/// <summary>Where the time of a file of an import comes from – the grouping trusts only the first three.</summary>
public enum ImportDateSource
{
    /// <summary>EXIF or the QuickTime boxes of a video.</summary>
    Metadata = 0,

    /// <summary>The name of the file (<c>IMG_20231109_142233.jpg</c>).</summary>
    FileName = 1,

    /// <summary>The date in the name of the folder it lies in (<c>2023.11.09 Hochzeit</c>), at noon.</summary>
    Folder = 2,

    /// <summary>Only the time the file was written: no date of its own (a scan, a file a messenger made anew).</summary>
    FileTime = 3,
}

/// <summary>Why the import put files together into one album (as MatPhoto's import says it).</summary>
public enum ImportReason
{
    /// <summary>Taken close together in time.</summary>
    Time = 0,

    /// <summary>Close in time, and the photos have a place (the album is named after it).</summary>
    Place = 1,

    /// <summary>A folder a person named: one album, whatever the dates say.</summary>
    Folder = 2,

    /// <summary>The screenshots of a month.</summary>
    Screenshots = 3,

    /// <summary>The files without a date of their own.</summary>
    NoDate = 4,
}

/// <summary>
/// What becomes of a group or a file of the review (MatPhoto's docs/INBOX-RULES.md, its <c>ImportFate</c>): imported, imported but rejected, not imported
/// (discarded), or skipped – left where it is for now.
/// </summary>
public enum ImportFate
{
    Import = 0,

    /// <summary>Imported into its album with the flag "Abgelehnt": out of the memories, the timer of the library counts.</summary>
    Reject = 1,

    /// <summary>Not imported; when the import moves, the file goes into a trash (a folder library: its own), never deleted for good.</summary>
    Discard = 2,

    /// <summary>Not imported now: the file stays where it is (in the import folder it waits again under "Wartet auf dich").</summary>
    Skip = 3,
}

/// <summary>A file the import found in the source (a memory card, a folder, a phone).</summary>
public sealed record ImportItem
{
    public string SourcePath { get; init; } = "";

    /// <summary>The folder it lies in, relative to the source (<c>DCIM/100CANON</c>).</summary>
    public string SourceFolder { get; init; } = "";

    public string FileName { get; init; } = "";

    public long Size { get; init; }

    /// <summary>The time of the file's <see cref="ImportDateSource"/>: when it was taken, else the time it was written.</summary>
    public DateTime TakenDate { get; init; }

    public ImportDateSource DateSource { get; init; }

    public MediaKind Kind { get; init; }

    public bool IsRaw { get; init; }

    /// <summary>A screenshot (its name or what the file says): the screenshots of a month are one album.</summary>
    public bool IsScreenshot { get; init; }

    public string? CameraModel { get; init; }

    public double? Latitude { get; init; }

    public double? Longitude { get; init; }

    /// <summary>
    /// The town nearest to where it was taken (GeoNames), or null – named in the language of the program (München in a German program, Munich else: <c>GeoPlaces.TownName</c>), as
    /// the album the import suggests is named; MatPhoto's review: as MatPhoto names it. Shown and suggested only: the index and the XMP never take it.
    /// </summary>
    public string? Place { get; init; }

    /// <summary>The country it was taken in, named in the language of the program (Deutschland, Germany: <c>GeoPlaces.CountryName</c>), or null.</summary>
    public string? Country { get; init; }

    /// <summary>
    /// The town of <see cref="Place"/> as the index keeps it – GeoNames' name (Munich) with its country (<see cref="CountryCode"/>) –, or null (MatPhoto's review too):
    /// the album of that day an import named before is found by either name of the town ("2026.03.08 Lisbon" of an import of before 16.12.2026, "Lissabon" of a
    /// German one, "Lisbon" of an English one: <c>ImportService.Suggest</c>).
    /// </summary>
    public string? City { get; init; }

    /// <summary>The code of the country of <see cref="City"/> (DE), or null.</summary>
    public string? CountryCode { get; init; }

    /// <summary>The fingerprint of its content (<c>ContentHash</c>); empty when it could not be read.</summary>
    public string ContentHash { get; init; } = "";

    /// <summary>The photo of the library with the same content (its path in the library), or empty.</summary>
    public string DuplicateOf { get; init; } = "";

    /// <summary>The file of this import with the same content that comes in (its path in the source), or empty: twice on the card, it comes in once.</summary>
    public string TwinOf { get; init; } = "";

    /// <summary>Why it could not be read (the import leaves it out), or empty.</summary>
    public string Error { get; init; } = "";

    /// <summary>The library has this file already: <see cref="DuplicateOf"/> names the photo.</summary>
    public bool IsDuplicate => DuplicateOf.Length > 0;

    /// <summary>The size as shown (the EXIF turn applied), 0 when unknown: the shapes of the rules of the inbox.</summary>
    public int Width { get; init; }

    public int Height { get; init; }

    /// <summary>A fate of its own (null: as its group), given in the review or by a rule of the inbox.</summary>
    public ImportFate? Fate { get; init; }

    /// <summary>The person gave <see cref="Fate"/> in the review (not a rule): it holds also in a group that is skipped.</summary>
    public bool FateChosen { get; init; }

    /// <summary>The rule of the inbox that fits it (its place in <see cref="ImportPlan.Rules"/>), or null: the file is in "Aussortieren" unless <see cref="RuleDismissed"/>.</summary>
    public int? RuleIndex { get; init; }

    /// <summary>The words of that rule's reason ("Bildschirmfotos").</summary>
    public string RuleReason { get; init; } = "";

    public Files.InboxRuleAction? RuleAction { get; init; }

    /// <summary>Taken back out of "Aussortieren": imported as its group says.</summary>
    public bool RuleDismissed { get; init; }

    /// <summary>In "Aussortieren".</summary>
    public bool IsCleanup => RuleIndex is not null && !RuleDismissed;

    /// <summary>What the image model sees in the file (step 4), when a rule asks for it and the model works on this computer.</summary>
    public float[]? Embedding { get; init; }

    /// <summary>
    /// The video of a Live Photo, on its photo: one file of the review, imported, skipped or discarded with it, both under one name. Null: no Live Photo (or a
    /// review of MatPhoto's, which takes care of it itself).
    /// </summary>
    public ImportItem? Live { get; init; }

    /// <summary>The bytes that come in: the photo with its Live video.</summary>
    public long TotalSize => Size + (Live?.Size ?? 0);

    /// <summary>How long a video says it is, or null.</summary>
    public int? DurationMs { get; init; }

    /// <summary>False: MatPhoto has no thumbnail of this file of its import (<c>hasThumb</c>: it could not read it) – none is asked for.</summary>
    public bool HasThumbnail { get; init; } = true;
}

/// <summary>
/// One album the import suggests: files close in time and place, a folder a person named, the screenshots of a month or the files without a date – or one the
/// person made in the review (<c>ImportService.NewGroup</c>: the key <c>manual:&lt;n&gt;</c>).
/// </summary>
public sealed record ImportGroup
{
    /// <summary>What names the group in the review, also after files moved in or out (<c>time:…</c>, <c>folder:…</c>, <c>manual:2</c>, a server's group id).</summary>
    public string Key { get; init; } = "";

    public ImportReason Reason { get; init; }

    /// <summary>The date of the album name.</summary>
    public DateOnly? Date { get; init; }

    /// <summary>The title of the album name (empty: only the date).</summary>
    public string Title { get; init; } = "";

    /// <summary>The person typed <see cref="Title"/> (or chose an album): a change of its files keeps it instead of naming the group again.</summary>
    public bool TitleEdited { get; init; }

    /// <summary>The town (or country) most of its photos were taken in, or null.</summary>
    public string? Place { get; init; }

    /// <summary>An album the photos go into that exists already (its path), or empty for a new one.</summary>
    public string ExistingAlbumPath { get; init; } = "";

    /// <summary>
    /// An album of another library of the account MatPhoto's review put the group into (the web offers the albums of every library the person may change), or
    /// null: kept and sent as it is until the person picks another album here; the files go into that library.
    /// </summary>
    public ServerAlbum? OtherLibraryAlbum { get; init; }

    public IReadOnlyList<ImportItem> Items { get; init; } = [];

    /// <summary>What becomes of its files (a file may have a fate of its own); <see cref="ImportFate.Skip"/>: the group is skipped.</summary>
    public ImportFate Fate { get; init; }

    /// <summary>
    /// What becomes of a file of this group: its own fate, else the group's. In a group that is skipped only a fate the person gave the file holds – a rule's
    /// rejection or discard waits with the group.
    /// </summary>
    public ImportFate FateOf(ImportItem item) => item.Fate is { } own && (item.FateChosen || Fate != ImportFate.Skip) ? own : Fate;

    /// <summary>A file not imported and, when the import moves, put into a trash.</summary>
    public bool Discards(ImportItem item) => FateOf(item) == ImportFate.Discard;

    /// <summary>A file that comes into the library (with the fate import or reject).</summary>
    public bool Imports(ImportItem item) => FateOf(item) is ImportFate.Import or ImportFate.Reject;

    /// <summary>A file left where it is for now.</summary>
    public bool Skips(ImportItem item) => FateOf(item) == ImportFate.Skip;

    /// <summary>How many of its files come into the library.</summary>
    public int ImportCount => Items.Count(Imports);

    /// <summary>The towns (else countries) of its photos, the one with the most photos first – the place line of an album of the review.</summary>
    public IReadOnlyList<string> Places => [.. Items.Select(item => item.Place ?? item.Country).OfType<string>().GroupBy(place => place).OrderByDescending(group => group.Count()).Select(group => group.Key)];

    /// <summary>How many of its files have a place.</summary>
    public int LocatedCount => Items.Count(item => item.Place is not null || item.Country is not null);
}

/// <summary>What the import found and suggests.</summary>
public sealed record ImportPlan
{
    /// <summary>The library the plan was made for: a review of another library is dropped, never imported into the one opened meanwhile.</summary>
    public Guid LibraryId { get; init; }

    public string SourceFolder { get; init; } = "";

    /// <summary>
    /// The source lies in the import folder of the library (<see cref="Files.LibraryLayout.ImportsFolder"/>): the files are moved within the library, never
    /// copied; what is skipped waits there, what the library has already goes into its trash after the run.
    /// </summary>
    public bool InPlace { get; init; }

    /// <summary>
    /// Where the new albums go – a place of <c>AlbumService.MoveTargets</c>: "" "Oberste Ebene" (the year folder of an album's date), "/" the top of a
    /// library with year folders, else a folder (an album) of the library. Of MatPhoto's review a folder per year is part of it, as MatPhoto writes it
    /// (<c>{year}</c>, <c>Fotos/{year}</c>).
    /// </summary>
    public string Into { get; init; } = "";

    public IReadOnlyList<ImportGroup> Groups { get; init; } = [];

    /// <summary>The files left out because the library has them already, or because they came twice (the first comes in).</summary>
    public IReadOnlyList<ImportItem> Duplicates { get; init; } = [];

    /// <summary>The files that could not be read.</summary>
    public IReadOnlyList<ImportItem> Unreadable { get; init; } = [];

    /// <summary>Every file found: in the albums, left out as duplicates, unreadable.</summary>
    public int FileCount => Groups.Sum(group => group.Items.Count) + Duplicates.Count + Unreadable.Count;

    /// <summary>The files the library has already or that came twice (in the albums too when they are not skipped).</summary>
    public int DuplicateCount => Duplicates.Count + Groups.Sum(group => group.Items.Count(item => item.IsDuplicate || item.TwinOf.Length > 0));

    public long SelectedBytes => Groups.Sum(group => group.Items.Where(group.Imports).Sum(item => item.TotalSize));

    /// <summary>The rules of the inbox the analysis applied (the library's, or the default).</summary>
    public IReadOnlyList<Files.InboxRule> Rules { get; init; } = [];

    /// <summary>The files of "Aussortieren": a rule fits them and the person did not take them back out.</summary>
    public IReadOnlyList<ImportItem> Cleanup => [.. Groups.SelectMany(group => group.Items).Where(item => item.IsCleanup)];

    /// <summary>
    /// The import MatPhoto runs for this review (a MatPhoto library: <c>import/{token}</c>), null for an import of this computer. Its keys are MatPhoto's ids (a
    /// group's <see cref="ImportGroup.Key"/>, a file's <see cref="ImportItem.SourcePath"/>); every edit goes to MatPhoto.
    /// </summary>
    public string? Token { get; init; }

    /// <summary>False: a file not imported is gone afterwards (an upload into MatPhoto's own volume) – no file is skipped, an album is "Nicht importieren".</summary>
    public bool CanSkip { get; init; } = true;

    /// <summary>
    /// MatPhoto's review takes the edits of 15.12.2026 (a file skipped, files moved, albums merged, the preview of a file). False for an older MatPhoto: its albums
    /// are switched on and off, named and put into albums only.
    /// </summary>
    public bool ServerEdits { get; init; } = true;

    /// <summary>MatPhoto puts new albums into a folder per year when it is told to (since 23.12.2026): "Neue Alben in" offers both.</summary>
    public bool ServerYears { get; init; }

    /// <summary>The albums of the library a group of MatPhoto's review can go into (MatPhoto's <c>albumChoices</c> of this library, with their ids).</summary>
    public IReadOnlyList<ServerAlbum> ServerAlbums { get; init; } = [];

    /// <summary>Files can be skipped one by one: they stay where they are (MatPhoto: only an import that knows it).</summary>
    public bool SkipsFiles => CanSkip && (Token is null || ServerEdits);

    /// <summary>Files can be moved between albums and albums merged (MatPhoto: only an import that knows it).</summary>
    public bool MovesFiles => Token is null || ServerEdits;
}

/// <summary>An album of a MatPhoto library an album of MatPhoto's review may go into: its id there, its path, its name and date.</summary>
public sealed record ServerAlbum(string Id, string Path, string Name, DateOnly? Date);

/// <summary>Where an import MatPhoto runs is (its <c>state</c>).</summary>
public enum ServerImportState
{
    /// <summary>The files are being gathered (an upload).</summary>
    Collecting = 0,

    Analyzing = 1,

    /// <summary>It waits for the person's decisions.</summary>
    Review = 2,

    Importing = 3,

    Done = 4,

    Failed = 5,

    Cancelled = 6,
}

/// <summary>
/// An import MatPhoto runs for a MatPhoto library ("Wartet auf dich" → "Einsortieren"): its state, how far it is, what it did and – in review – its albums as a
/// plan of the review (<see cref="ImportPlan.Token"/>).
/// </summary>
public sealed record ServerImport
{
    public string Token { get; init; } = "";

    public ServerImportState State { get; init; }

    /// <summary>The files read (analysing) or imported (importing) of <see cref="Total"/>.</summary>
    public int Done { get; init; }

    public int Total { get; init; }

    public int Imported { get; init; }

    /// <summary>Of <see cref="Imported"/>, the files that came into this library (not into an album of another library): what its change feed brings.</summary>
    public int ImportedHere { get; init; }

    /// <summary>Not imported: duplicates, skipped and discarded files.</summary>
    public int Skipped { get; init; }

    public int Failed { get; init; }

    public int Rejected { get; init; }

    public int Discarded { get; init; }

    /// <summary>The files of a done import that still wait in the import folder (skipped, switched off, not readable).</summary>
    public int Waiting { get; init; }

    /// <summary>What MatPhoto says of a failed import, or null.</summary>
    public string? Message { get; init; }

    /// <summary>The albums of the library its files went into (paths; a done import).</summary>
    public IReadOnlyList<string> Albums { get; init; } = [];

    /// <summary>The files that failed, each with why ("IMG_1.HEIC: …").</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    public ImportPlan Plan { get; init; } = new();

    /// <summary>
    /// MatPhoto works on it: it is asked again every <c>ImportService.ServerPollInterval</c>. Not an upload still under way (<see cref="ServerImportState.Collecting"/>):
    /// the browser that sends it starts its analysis, nothing here waits for it or cancels it.
    /// </summary>
    public bool IsWorking => State is ServerImportState.Analyzing or ServerImportState.Importing;
}

/// <summary>How far an import or an export is.</summary>
public sealed record WorkProgress(int Done, int Total, string Current)
{
    public double Fraction => Total == 0 ? 0 : (double)Done / Total;
}

/// <summary>
/// What an import did (<see cref="DescribedLater"/>: photos the AI describes now in the background; <see cref="AlreadyThere"/>: files the library turned out
/// to have already while they were imported – MatPhoto keeps one copy of a file).
/// </summary>
public sealed record ImportResult(int Imported, int Skipped, int Failed, IReadOnlyList<string> Albums, IReadOnlyList<string> Errors, int DescribedLater = 0, int AlreadyThere = 0)
{
    /// <summary>Of <see cref="Imported"/>, the files imported rejected (the fate Ablehnen).</summary>
    public int Rejected { get; init; }

    /// <summary>Files not imported because they were discarded (moved: into a trash).</summary>
    public int Discarded { get; init; }

    /// <summary>Of <see cref="Skipped"/>, the files the review skipped: they stay where they are (in the import folder they wait again).</summary>
    public int Waiting { get; init; }

    /// <summary>Files the library had already that went into its trash after an import within the library.</summary>
    public int Cleaned { get; init; }
}

/// <summary>
/// A folder that waits to be sorted ("Wartet auf dich" on the import page): a folder below the import folder of a folder library
/// (<c>Imports/Backup Anna iPhone</c>), or a row of MatPhoto's <c>GET import/waiting</c> for the open library.
/// </summary>
public sealed record WaitingImport
{
    /// <summary>What names the row (a folder library: the path of the folder; MatPhoto: its storage and path).</summary>
    public string Key { get; init; } = "";

    /// <summary>The name shown ("Backup Anna iPhone").</summary>
    public string Name { get; init; } = "";

    /// <summary>The photos and videos that wait in it.</summary>
    public int Count { get; init; }

    public long Bytes { get; init; }

    /// <summary>The folder on this computer (a folder library): "Einsortieren" analyses it here. Null when the server sorts it (MatPhoto).</summary>
    public string? LocalPath { get; init; }

    /// <summary>The path of the folder in the library or its storage (<c>Imports/Backup Anna iPhone</c>).</summary>
    public string Path { get; init; } = "";

    /// <summary>The storage of the folder in MatPhoto (its id); null for a folder library.</summary>
    public string? Storage { get; init; }

    /// <summary>An open review that holds files of this folder (MatPhoto's token): "Weiter prüfen" opens it. Null: none.</summary>
    public string? Review { get; init; }

    /// <summary>The files that review holds.</summary>
    public int Held { get; init; }
}

/// <summary>
/// One import of this computer into a library (the history of the import page, kept in this computer's database): when, from where, what came in and where to.
/// </summary>
public sealed record ImportRun
{
    public long Id { get; init; }

    public Guid LibraryId { get; init; }

    public DateTime Date { get; init; }

    /// <summary>The folder the files came from.</summary>
    public string Source { get; init; } = "";

    public bool Moved { get; init; }

    public int Imported { get; init; }

    /// <summary>Files not imported: not chosen, or the library had them.</summary>
    public int Skipped { get; init; }

    public int Failed { get; init; }

    /// <summary>The albums the files went into (paths in the library).</summary>
    public IReadOnlyList<string> Albums { get; init; } = [];

    /// <summary>The import was stopped before its end.</summary>
    public bool Cancelled { get; init; }

    /// <summary>An import MatPhoto ran (<c>import/history</c>), null for one of this computer.</summary>
    public string? Token { get; init; }
}

/// <summary>A file an import put into a library: its path there, and whether the library had it already (MatPhoto answers the photo that has it).</summary>
public sealed record ImportedFile(string Path, bool AlreadyThere = false);

/// <summary>What an export did.</summary>
public sealed record ExportResult(int Exported, int Failed, string Folder, IReadOnlyList<string> Errors)
{
    /// <summary>Of <see cref="Exported"/>, the videos.</summary>
    public int Videos { get; init; }
}

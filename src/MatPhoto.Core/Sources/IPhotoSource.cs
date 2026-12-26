using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Video;

namespace MatPhoto.Core.Sources;

/// <summary>
/// A picture of a photo the server rendered (JPEG). <see cref="IsUndeveloped"/>: the server could not develop the photo now and sent the picture without its
/// development (MatPhoto: <c>X-MatPhoto-Picture: undeveloped</c>, <c>Cache-Control: no-store</c>) – it is shown, never kept, and asked for again next time.
/// </summary>
internal sealed record ServerPicture(byte[] Jpeg, bool IsUndeveloped);

/// <summary>
/// A library's answer for one photo (<see cref="IPhotoSource.RefreshAsync"/>): the development it has now; <see cref="IsDevelopRead"/> false when it could not
/// read that development (MatPhoto: <c>developRead</c> false – a reading of an older MatPhoto it could not refresh, or a sidecar it cannot read at all), so
/// nothing is copied from it; <see cref="IsIndexed"/>: the index took the answer.
/// </summary>
internal sealed record PhotoAnswer(DevelopSettings Develop, bool IsDevelopRead, bool IsIndexed);

/// <summary>
/// What a move, a trash or a restore did in a library: how many of the photos asked for (<see cref="PhotoChange.Done"/>), every file that is somewhere else now
/// (paths of the library; also the video of a Live Photo that went along) and the photos that stayed.
/// </summary>
internal sealed record SourceChange(int Done, IReadOnlyList<(string From, string To)> Files, IReadOnlyList<PhotoFailure> Failed)
{
    public PhotoChange Result => new(Done, Failed);
}

/// <summary>
/// A picture another program made of a photo (MatPixel), for the library: <see cref="File"/> – on this computer, named as the copy shall be, with the facts of the
/// original in it and the marks it takes over in the sidecar beside it –, <see cref="Bare"/> the bytes the program wrote.
/// <see cref="Original"/>: the photo it was made of (null: gone); <see cref="Copy"/>: the photo an earlier picture became, as MatPhoto left it (null: none, gone, or
/// written by somebody else since); <see cref="AlbumPath"/>: where a new one goes; <see cref="MayTrash"/>: photos may go into the trash here (a library that cannot
/// replace a photo then leaves only the new copy).
/// </summary>
internal sealed record EditedPicture(string File, byte[] Bare, PhotoRecord? Original, PhotoRecord? Copy, string AlbumPath, bool MayTrash);

/// <summary>Where the picture is now; <see cref="IsNew"/> false when it took the place of the copy – under another ending: <see cref="MovedFrom"/>, its path before.</summary>
internal sealed record EditedSaved(string Path, bool IsNew)
{
    public string? MovedFrom { get; init; }
}

/// <summary>
/// Where the photos of a library live and how MatPhoto reaches them: a folder (this computer, a drive, a NAS share) or a MatPhoto server. The business layer
/// talks only to this; it never knows whether a photo is a file or a record on a server.
/// </summary>
internal interface IPhotoSource : IDisposable
{
    Library Library { get; }

    /// <summary>The folder of the library on this computer (a folder library), null for MatPhoto.</summary>
    string? Root { get; }

    /// <summary>Where thumbnails are kept (the library's own cache folder or one on this computer).</summary>
    string CacheDirectory { get; }

    /// <summary>Whether photos and albums can be changed (a read-only share, a MatPhoto viewer).</summary>
    bool CanWrite { get; }

    /// <summary>Connects (mounts the share, checks the server) and makes the library's own folder when it is new.</summary>
    Task OpenAsync(CancellationToken cancellationToken);

    /// <summary>Brings the index up to date with the whole library.</summary>
    Task<ScanResult> ScanAsync(CatalogStore store, IProgress<WorkProgress>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Takes what other computers changed since the last call (the journals, the change feed of MatPhoto); true when something changed. An
    /// <see cref="IOException"/> when the library could not be seen while it looked: nothing was taken out of the index, the same changes come again.
    /// </summary>
    Task<bool> PollChangesAsync(CatalogStore store, CancellationToken cancellationToken);

    /// <summary>A file of the photo on this computer that can be decoded: the file itself, or a download of the original (MatPhoto).</summary>
    Task<string> GetOriginalAsync(PhotoRecord photo, CancellationToken cancellationToken);

    /// <summary>The library's videos get their posters made on this computer (a folder library); MatPhoto renders its own, like its photos' pictures.</summary>
    bool MakesVideoPosters { get; }

    /// <summary>
    /// A frame-exact MP4 of the video with its edit, rendered by the server (MatPhoto's <c>render</c>), downloaded to a file of this computer; null when the library
    /// cannot render (a folder library).
    /// </summary>
    Task<string?> RenderVideoAsync(PhotoRecord photo, IProgress<WorkProgress>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// A file of the video the system's player can open: a folder library's file itself; MatPhoto's <c>play</c> (its H.264 rendition of a 3GP, else the
    /// original), the original from a MatPhoto without the video API.
    /// </summary>
    Task<string> GetPlayableAsync(PhotoRecord photo, IProgress<WorkProgress>? progress, CancellationToken cancellationToken);

    /// <summary>The library takes video edits (a MatPhoto older than the video API does not).</summary>
    bool CanEditVideos { get; }

    /// <summary>
    /// Where the video engine reads a video from: a function that opens it on the thread that reads it (engine rule 1). A folder library: the file itself,
    /// read without blocking a move. MatPhoto: its original – up to 64 MB downloaded once, above read through HTTP ranges (<see cref="HttpRangeStream"/>).
    /// </summary>
    Task<Func<VideoInput>> OpenVideoAsync(PhotoRecord photo, IProgress<WorkProgress>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Writes what a person set on a video – the edit with the turn and mirror – into the library (a folder library: the four video properties and the turn
    /// into the sidecar, every other property kept; MatPhoto: <c>PUT …/video</c> with the fields that changed). Answers what the library has now.
    /// A sidecar that cannot be read now is never written over (<see cref="IOException"/>).
    /// </summary>
    Task<VideoEditWritten> WriteVideoEditAsync(CatalogStore store, PhotoRecord photo, VideoEditChange change, CancellationToken cancellationToken);

    /// <summary>
    /// A rendered picture the server has (MatPhoto: its thumbnail or preview); null when the source has none and the photo is decoded here. It may be the
    /// undeveloped picture the server sent because it could not develop the photo now (<see cref="ServerPicture.IsUndeveloped"/>): shown, never kept.
    /// </summary>
    Task<ServerPicture?> GetServerPreviewAsync(PhotoRecord photo, bool thumbnail, CancellationToken cancellationToken);

    /// <summary>The marks and the development of a photo as the source has them now (an <see cref="IOException"/> when its sidecar cannot be read now).</summary>
    Task<SidecarContent> ReadMarksAsync(PhotoRecord photo, CancellationToken cancellationToken);

    /// <summary>
    /// Asks the library for one photo, where the library answers for one photo by itself (MatPhoto: it reads the photo's sidecar first when its record is older
    /// than its reading of sidecars), and puts the answer into the index onto the row of the photo – only while that row is still where it was when the library
    /// was asked, so a photo moved, trashed or deleted meanwhile never comes back; a photo the library moved before the index learned it moves with its row (its
    /// id stays). Null when the library does not answer for one photo: a folder library (its sidecar is read where the index may not know it), a MatPhoto older
    /// than that call, a photo it does not know.
    /// </summary>
    Task<PhotoAnswer?> RefreshAsync(CatalogStore store, PhotoRecord photo, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the marks and the development of photos (sidecars or the server); a development of null stays as the library has it (a change of marks only).
    /// A sidecar writes the development wanted (<see cref="DevelopEdit.To"/>); MatPhoto gets only what changed, so it keeps what the index does not know.
    /// Returns what the index should remember: the marks and the development as the library keeps them now, the sidecar times (MatPhoto: the versions of its
    /// pictures).
    /// </summary>
    Task<IReadOnlyList<(long Id, PhotoMarks Marks, DevelopSettings Develop, long SidecarModified)>> WriteMarksAsync(
        IReadOnlyList<(PhotoRecord Photo, PhotoMarks Marks, DevelopEdit? Develop)> changes, CancellationToken cancellationToken);

    /// <summary>
    /// Whether a folder albums can go into is there now – asked of the library itself, not of the index, which may still know a folder another computer put into
    /// the trash meanwhile (a move or a new album would make it again): a folder library looks on disk; MatPhoto lists its albums (a folder is there when it is
    /// an album or lies above one), and the index takes that list.
    /// </summary>
    Task<bool> HasFolderAsync(CatalogStore store, string folderPath, CancellationToken cancellationToken);

    /// <summary>
    /// The first folder name of an album path the library does not take in a path it is sent (MatPhoto: only a name it would give itself – none with two spaces
    /// in a row, a dot or a space at the end, which a folder found on the NAS may have – of any length, in a path of at most 1000 characters); null when it takes
    /// the path.
    /// </summary>
    string? RefusedFolderName(string albumPath);

    Task CreateAlbumAsync(CatalogStore store, string albumPath, CancellationToken cancellationToken);

    /// <summary>
    /// Renames an album or moves it into another folder – in one move of its folder, with everything in it (photos, sidecars, the albums inside it). A folder
    /// library makes a missing year folder above the new place – and removes it again when the album then does not move; any other missing folder there is a
    /// <see cref="BusinessException"/> (it went meanwhile).
    /// </summary>
    Task RenameAlbumAsync(CatalogStore store, string albumPath, string newAlbumPath, CancellationToken cancellationToken);

    /// <summary>
    /// A folder that holds nothing any more (a year folder a move left empty) goes: a folder library deletes it only when nothing but what a system leaves by
    /// itself lies in it on disk (<see cref="MediaFormats.IsSystemLeftover"/>: that goes with it; else it stays, and the index keeps it); MatPhoto keeps its
    /// folders (it lists no folder without photos as an album) and the index forgets it.
    /// </summary>
    Task RemoveEmptyFolderAsync(CatalogStore store, string folderPath, CancellationToken cancellationToken);

    /// <summary>
    /// An album that holds nothing any more (its photos went into another one) goes: a folder library as <see cref="RemoveEmptyFolderAsync"/>; MatPhoto, which
    /// lists an empty album, puts it into its trash – only while it has no photo in it or in an album inside.
    /// </summary>
    Task RemoveEmptyAlbumAsync(CatalogStore store, string albumPath, CancellationToken cancellationToken);

    /// <summary>
    /// Moves photos into another album that is there (with their sidecars; a Live Photo with its video, both under one name); a name that is taken there gets
    /// " (2)". A photo that cannot move now stays and is named in the answer, the others move. <paramref name="progress"/>: how many are done; a cancelled move
    /// throws nothing, it stops and answers what moved until then.
    /// </summary>
    Task<SourceChange> MovePhotosAsync(CatalogStore store, IReadOnlyList<PhotoRecord> photos, string albumPath, IProgress<int>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Puts moved photos back to where they were (<c>Path</c>: that path of the library; its album is there), as <see cref="MovePhotosAsync"/>: a folder library
    /// gives each its old name back when it is free, MatPhoto only its album.
    /// </summary>
    Task<SourceChange> PutBackAsync(CatalogStore store, IReadOnlyList<(PhotoRecord Photo, string Path)> photos, IProgress<int>? progress, CancellationToken cancellationToken);

    /// <summary>Moves photos into the trash of the library (a Live Photo with its video); one that cannot go now stays and is named in the answer.</summary>
    Task<SourceChange> TrashPhotosAsync(CatalogStore store, IReadOnlyList<PhotoRecord> photos, CancellationToken cancellationToken);

    /// <summary>
    /// "Abgelehnte nach … Tagen in den Papierkorb" as the library has it now: a folder library reads its manifest (another computer may have changed it; a manifest
    /// that cannot be read is off), MatPhoto answers what <c>GET libraries</c> said at the opening (<see cref="RejectedTrash.IsSetInMatPhoto"/>: its server
    /// trashes them).
    /// </summary>
    Task<RejectedTrash> ReadRejectedTrashAsync(CancellationToken cancellationToken);

    /// <summary>Changes it (a folder library: in its manifest, every other entry kept); MatPhoto refuses (<see cref="BusinessException"/>: it is set there).</summary>
    Task WriteRejectedTrashDaysAsync(int days, CancellationToken cancellationToken);

    /// <summary>
    /// The rules of the inbox of the library (MatPhoto's docs/INBOX-RULES.md): a folder library's <c>.thixphoto/inbox-rules.json</c> (none, or one that cannot be read:
    /// the default), MatPhoto's <c>GET libraries/{id}/inbox-rules</c> (an older MatPhoto without it: the default, not changeable).
    /// </summary>
    Task<InboxRuleSet> ReadInboxRulesAsync(CancellationToken cancellationToken);

    /// <summary>Saves them (null: back to the default). A rule MatPhoto refuses is a <see cref="BusinessException"/> on its field.</summary>
    Task WriteInboxRulesAsync(IReadOnlyList<InboxRule>? rules, CancellationToken cancellationToken);

    /// <summary>Moves an album with everything in it into the trash.</summary>
    Task TrashAlbumAsync(CatalogStore store, string albumPath, CancellationToken cancellationToken);

    Task<IReadOnlyList<TrashEntry>> ListTrashAsync(CancellationToken cancellationToken);

    /// <summary>Brings photos back out of the trash (a Live Photo with its video); one that cannot come now stays there and is named in the answer.</summary>
    Task<SourceChange> RestoreAsync(CatalogStore store, IReadOnlyList<TrashEntry> entries, CancellationToken cancellationToken);

    /// <summary>Deletes what is in the trash for good.</summary>
    Task EmptyTrashAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Puts a file into an album (copy or move) with its sidecar (<c>IMG.JPG.xmp</c>, else Adobe's <c>IMG.xmp</c>, beside it) and its file time; returns its path in
    /// the library. Moving takes the file and its sidecar out of the source. A library that keeps one copy of a file (MatPhoto) may answer the photo it has
    /// already (<see cref="ImportedFile.AlreadyThere"/>; nothing written, the source stays) unless <paramref name="keepDuplicate"/> – the person chose a file the
    /// library has. The halves of a Live Photo get one name: <paramref name="isLivePhoto"/> – the photo of one: only a name no other file of the album has, whatever
    /// its ending –, then its video with <paramref name="name"/>, the name the photo got.
    /// </summary>
    Task<ImportedFile> ImportFileAsync(CatalogStore store, string sourcePath, string albumPath, bool move, bool keepDuplicate, CancellationToken cancellationToken,
        bool isLivePhoto = false, string? name = null);

    /// <summary>
    /// Puts a picture another program made of a photo into the library: a new photo in the album (a name that is taken gets " (2)"), or in the place of the copy an
    /// earlier picture became – that keeps its marks. MatPhoto does it itself (<c>POST …/media/{id}/edited</c>: it names the copy and takes over the facts from its
    /// original); an older one without that call gets an upload. An <see cref="IOException"/>, a <see cref="Platform.StorageException"/>: not now, later.
    /// </summary>
    Task<EditedSaved> SaveEditedAsync(CatalogStore store, EditedPicture picture, CancellationToken cancellationToken);

    /// <summary>
    /// Puts a file an import discards (with its sidecar) into the trash of the library under <paramref name="trashPath"/> – a path of the import folder, so
    /// brought back it waits there again. False when the library keeps no files of an import in a trash (MatPhoto): the import then uses the system's trash
    /// where there surely is one, else leaves the file.
    /// </summary>
    Task<bool> TrashImportFileAsync(string sourcePath, string trashPath, CancellationToken cancellationToken);

    /// <summary>
    /// What waits to be sorted ("Wartet auf dich"), source-independent: a folder library lists the folders below its import folder with their photos and videos
    /// (<see cref="WaitingImport.LocalPath"/>: analysed on this computer); MatPhoto answers its <c>GET import/waiting</c> for this library (rows with
    /// <see cref="WaitingImport.Storage"/>, <see cref="WaitingImport.Review"/> – sorted on the server).
    /// </summary>
    Task<IReadOnlyList<WaitingImport>> ListWaitingAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<PhotoCollection>> LoadCollectionsAsync(CancellationToken cancellationToken);

    Task SaveCollectionAsync(PhotoCollection collection, CancellationToken cancellationToken);

    Task DeleteCollectionAsync(Guid id, CancellationToken cancellationToken);
}

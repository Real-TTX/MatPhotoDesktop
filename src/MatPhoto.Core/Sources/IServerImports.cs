using MatPhoto.Core.Models;

namespace MatPhoto.Core.Sources;

/// <summary>
/// A library whose server sorts its import folders itself (MatPhoto's import, docs/MATPHOTO-API.md "The import of a MatPhoto library"): "Einsortieren" starts
/// MatPhoto's import of a waiting folder, its review is MatPhoto's (<see cref="ImportPlan.Token"/>) and every edit goes there. A MatPhoto older than an edit
/// (move, merge, preview: a bare 404) turns <see cref="ImportPlan.ServerEdits"/> off for the imports after it.
/// </summary>
internal interface IServerImports
{
    /// <summary>Starts the import of a waiting folder (always moved, within the library) – or answers the open review that holds its files.</summary>
    Task<string> StartImportAsync(WaitingImport row, CancellationToken cancellationToken);

    Task<ServerImport> GetImportAsync(string token, CancellationToken cancellationToken);

    /// <summary>The thumbnail or the preview of a file of the import; null when MatPhoto has none (also an older MatPhoto without the preview).</summary>
    Task<byte[]?> GetImportPictureAsync(string token, string item, bool preview, CancellationToken cancellationToken);

    /// <summary>
    /// The review as <paramref name="plan"/> shows it: the target, every album (its name only when the person changed it), the files whose fate changed since
    /// MatPhoto's last answer. <paramref name="start"/>: the import runs. A refusal is a <see cref="BusinessException"/> on its field (nothing saved).
    /// </summary>
    Task<ServerImport> DecideImportAsync(ImportPlan plan, bool start, CancellationToken cancellationToken);

    /// <summary>Files into another album of the review – or (<paramref name="group"/> null) into a new one, named <paramref name="name"/> or as MatPhoto names it.</summary>
    Task<ServerImport> MoveImportItemsAsync(string token, IReadOnlyList<string> items, string? group, string? name, CancellationToken cancellationToken);

    Task<ServerImport> MergeImportGroupsAsync(string token, string group, string into, CancellationToken cancellationToken);

    /// <summary>Cancels an import that does not run: nothing is imported, the files wait again.</summary>
    Task CancelImportAsync(string token, CancellationToken cancellationToken);

    /// <summary>The imports MatPhoto ran for the account that ended (done, failed, cancelled), newest first.</summary>
    Task<IReadOnlyList<ImportRun>> ImportHistoryAsync(CancellationToken cancellationToken);
}

using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace ThixPhoto.Dialogs;

/// <summary>The folder dialog of the system (Explorer, Finder) for a local folder: the library, the import, the export.</summary>
internal static class FolderPicker
{
    /// <summary>Tests answer instead of the dialog of the system (null: cancelled).</summary>
    internal static Func<string, string?>? AnswerForTests { get; set; }

    public static async Task<string?> PickAsync(Control owner, string title, string? start = null)
    {
        if (AnswerForTests is { } answer)
        {
            return answer(title);
        }

        if (TopLevel.GetTopLevel(owner)?.StorageProvider is not { CanPickFolder: true } storage)
        {
            return null;
        }

        IStorageFolder? startFolder = null;
        if (!string.IsNullOrWhiteSpace(start) && Directory.Exists(start))
        {
            startFolder = await storage.TryGetFolderFromPathAsync(start);
        }

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, SuggestedStartLocation = startFolder, AllowMultiple = false });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }
}

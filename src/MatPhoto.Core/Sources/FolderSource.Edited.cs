using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Sources;

/// <summary>A picture another program made of a photo goes into the library: as a new photo beside it, later in the place of that copy.</summary>
internal sealed partial class FolderSource
{
    public Task<EditedSaved> SaveEditedAsync(CatalogStore store, EditedPicture picture, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        EnsureWritable();
        var root = RootOrThrow;
        if (picture.Copy is { } copy && ReplaceCopy(store, root, copy, picture.File) is { } replaced)
        {
            return replaced;
        }

        // the album is asked of a library that can be seen; one the index has for a photo that is there, but the disk has not, moved meanwhile: the index learns it first
        if (!HasFolder(LibraryLayout.ToLocal(root, picture.AlbumPath)) && picture.Original is not null)
        {
            throw new IOException(F("Das Album „{0}“ ist gerade nicht da.", "The album “{0}” is not there right now.", LibraryLayout.NameOf(picture.AlbumPath)));
        }

        var saved = await ImportFileAsync(store, picture.File, picture.AlbumPath, move: false, keepDuplicate: true, cancellationToken);
        return new EditedSaved(saved.Path, IsNew: true);
    }, cancellationToken);

    /// <summary>
    /// Puts the picture in the place of the copy – its sidecar and with it its marks stay –; null when the copy is gone or somebody else wrote it since: that file is
    /// never replaced. Another kind of picture (JPEG, PNG) brings another ending: the copy then moves to its new name.
    /// </summary>
    private EditedSaved? ReplaceCopy(CatalogStore store, string root, PhotoRecord copy, string file)
    {
        var local = LibraryLayout.ToLocal(root, copy.Path);
        var there = new FileInfo(local);
        if (!there.Exists)
        {
            EnsureLibraryVisible(root);
            return null;
        }

        if (there.Length != copy.Size || Milliseconds(there.LastWriteTimeUtc) != copy.Modified.ToUnixTimeMilliseconds())
        {
            return null;
        }

        // a later time than before, also where a share only knows every other second: every thumbnail is kept under the time of its file
        var earliest = there.LastWriteTimeUtc.AddSeconds(2);
        var written = File.GetLastWriteTimeUtc(file);
        var extension = Path.GetExtension(file);
        var isSameKind = extension.Equals(Path.GetExtension(local), StringComparison.OrdinalIgnoreCase);
        var target = isSameKind ? local : UniquePath(Path.ChangeExtension(local, extension));
        var temporary = target + ".importing";
        File.Copy(file, temporary, overwrite: true);
        File.SetLastWriteTimeUtc(temporary, written < earliest ? earliest : written);
        FileSwap.Replace(temporary, target);
        if (isSameKind)
        {
            Journal([Entry(JournalChange.Photo, copy.Path)]);
            IndexWritten(() => Reindex(store, [copy.Path]), copy.Path);
            return new EditedSaved(copy.Path, IsNew: false);
        }

        MoveMarksOf(local, target);
        var path = LibraryLayout.ToLibrary(root, target);
        Journal([Entry(JournalChange.Moved, path, copy.Path)]);
        IndexWritten(() =>
        {
            store.Move(copy.Path, path, copy.AlbumPath, LibraryLayout.NameOf(path));
            Reindex(store, [path]);
        }, path);
        return new EditedSaved(path, IsNew: false) { MovedFrom = copy.Path };
    }

    /// <summary>The file is written: an index that closed meanwhile learns it with the next scan.</summary>
    private static void IndexWritten(Action index, string path)
    {
        try
        {
            index();
        }
        catch (LibraryClosedException)
        {
            Log.Info($"The new picture of {path} comes into the index with the next scan");
        }
    }

    /// <summary>The sidecar goes with the copy to its new name, then the old file goes; when one of the two is held, everything is as before and the error reaches the caller.</summary>
    private static void MoveMarksOf(string from, string to)
    {
        var (old, now) = (LibraryLayout.SidecarOf(from), LibraryLayout.SidecarOf(to));
        var moved = false;
        try
        {
            if (File.Exists(old))
            {
                FileSwap.Move(old, now, overwrite: true);
                moved = true;
            }

            File.Delete(from);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (moved)
            {
                FileSwap.Move(now, old);
            }

            File.Delete(to);
            throw;
        }
    }
}

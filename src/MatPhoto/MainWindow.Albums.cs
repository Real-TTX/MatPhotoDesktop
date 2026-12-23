using Avalonia.Controls;
using MatDesktop;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;
using MatPhoto.Core.Platform;
using MatPhoto.Dialogs;
using MatPhoto.Pages;

namespace MatPhoto;

/// <summary>
/// What a person does with albums, wherever they start it (the grid, the menu, the page Alben): photos into an album or a new one, an album moved, merged or put into
/// the trash. One change at a time, with its progress and "Abbrechen" when it takes a while; at its end a message with "Rückgängig" (also Ctrl/Cmd+Z).
/// </summary>
public partial class MainWindow
{
    /// <summary>A change that is done sooner shows no progress.</summary>
    private static readonly TimeSpan ProgressAfter = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan ProgressEvery = TimeSpan.FromMilliseconds(200);

    private CancellationTokenSource? _changeStop;
    private Task? _change;

    /// <summary>The message line the progress shows in: it goes from there when another page is shown meanwhile.</summary>
    private InfoBar? _progressLine;

    /// <summary>Photos or albums move now: the next move waits until they are there.</summary>
    internal bool IsChangingAlbums => _changeStop is not null;

    /// <summary>
    /// Runs a change of albums in the library it is about, one after the other; an album renamed while photos go into it would come again under its old name.
    /// <paramref name="photos"/>: how many move (the progress).
    /// </summary>
    internal async Task ChangeAlbumsAsync(Guid library, int photos, Func<IProgress<int>, CancellationToken, Task> change)
    {
        if (_changeStop is not null)
        {
            throw new BusinessException(T("Es werden noch Fotos verschoben.", "Photos are still being moved."));
        }

        using var stop = _changeStop = new CancellationTokenSource();
        var progress = new CountedProgress();
        try
        {
            _photos.UpdateActions();
            var run = _change = LibraryService.RunInAsync(library, () => change(progress, stop.Token));
            await Task.WhenAny(run, Task.Delay(ProgressAfter));
            while (!run.IsCompleted)
            {
                ShowProgress(progress.Done, photos, stop);
                await Task.WhenAny(run, Task.Delay(ProgressEvery));
            }

            await run;
        }
        finally
        {
            _changeStop = null;
            _change = null;
            _progressLine?.Hide();
            _progressLine = null;
            _photos.UpdateActions();
        }
    }

    private void ShowProgress(int done, int photos, CancellationTokenSource stop)
    {
        var line = MessageLine;
        if (line != _progressLine)
        {
            _progressLine?.Hide();
        }

        _progressLine = line;
        if (stop.IsCancellationRequested)
        {
            line?.Show(T("Wird angehalten …", "Stopping …"), InfoSeverity.Info);
        }
        else if (photos == 0)
        {
            line?.Show(T("Wird verschoben …", "Moving …"), InfoSeverity.Info);
        }
        else
        {
            line?.Show(F("{0} von {1} Fotos verschoben …", "Moved {0} of {1} photos …", Formats.Count(done), Formats.Count(photos)), InfoSeverity.Info,
                new InfoAction(T("Abbrechen", "Cancel"), "x", stop.Cancel));
        }
    }

    /// <summary>Something here would be lost or cut off when MatPhoto ended by itself now (an automatic update waits for its next check).</summary>
    internal bool IsAtWork => IsChangingAlbums || (_import.IsValueCreated && _import.Value.HasSortedReview);

    /// <summary>
    /// Before every end of MatPhoto: asks when a sorted review would be lost (not with <paramref name="ask"/> false: an update that was started), then lets the move
    /// under way write its journal and the collections. False: the person stays.
    /// </summary>
    internal async Task<bool> MayEndAsync(bool ask = true)
    {
        if (ask && !await MayDropReviewAsync())
        {
            return false;
        }

        await StopChangeAsync();
        return true;
    }

    /// <summary>MatPhoto ends: what moves now stops after the photo under way, and the journal gets its lines.</summary>
    private async Task StopChangeAsync()
    {
        if (_change is { } change)
        {
            _changeStop?.Cancel();
            await Task.WhenAny(change, Task.Delay(TimeSpan.FromSeconds(10)));
        }
    }

    /// <summary>A change with its error on the page shown; false when it did not happen.</summary>
    private async Task<bool> TryAsync(Func<Task> change)
    {
        try
        {
            await change();
            return true;
        }
        catch (LibraryClosedException)
        {
            // another library was opened: nothing of this change went there
        }
        catch (BusinessException exception)
        {
            ShowInfo(exception.Message, InfoSeverity.Error);
        }
        catch (OperationCanceledException)
        {
            ShowInfo(T("Abgebrochen.", "Canceled."), InfoSeverity.Info);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or StorageException)
        {
            ShowInfo(F("Das ging nicht: {0}", "That didn’t work: {0}", exception.Message), InfoSeverity.Error);
        }

        return false;
    }

    private void ShowChange(PhotoChange change, string text) =>
        ShowInfo(text, change.Failed.Count > 0 || change.Note is not null ? InfoSeverity.Warning : change.Undo is null ? InfoSeverity.Info : InfoSeverity.Success, UndoActionOf(change.Undo));

    private InfoAction? UndoActionOf(AlbumStep? step) => step is null ? null : new InfoAction(T("Rückgängig", "Undo"), "undo", () => _ = UndoAlbumsAsync(step));

    // ---------------------------------------------------------------------------------------------------------------- photos

    /// <summary>Photos into an album (a drop in the menu, "Verschieben nach …"); <paramref name="library"/>: the one the photos are of.</summary>
    internal Task MovePhotosAsync(Guid library, IReadOnlyList<long> ids, string album) => TryAsync(async () =>
    {
        var change = PhotoChange.None;
        await ChangeAlbumsAsync(library, ids.Count, async (progress, stop) => change = await AlbumService.MovePhotosAsync(ids, album, progress, stop));
        _photos.Reload();
        ShowChange(change, MovedPhotosText(change, LibraryLayout.NameOf(album)));
    });

    internal static string MovedPhotosText(PhotoChange change, string album) =>
        change is { Done: 0, Failed.Count: 0 } ? change.AlreadyThere switch
        {
            0 => T("Nichts verschoben.", "Nothing moved."),
            1 => F("Das Foto liegt schon in „{0}“.", "The photo is already in “{0}”.", album),
            _ => F("Die Fotos liegen schon in „{0}“.", "The photos are already in “{0}”.", album),
        }
        : PhotosPage.ChangeText(change, count => count == 1 ? F("1 Foto nach „{0}“ verschoben", "Moved 1 photo to “{0}”", album)
            : F("{0} Fotos nach „{1}“ verschoben", "Moved {0} photos to “{1}”", Formats.Count(count), album));

    /// <summary>"Neues Album aus Auswahl": the form of a new album with the date and the town of these photos; saving it moves them into it.</summary>
    internal void ShowNewAlbumForm(Guid library, IReadOnlyList<long> ids)
    {
        _albumForm.Value.Load(library, ids);
        Push(_albumForm.Value);
    }

    /// <summary>Makes an album and moves photos into it; the path is null when none could move (the album does not stay then).</summary>
    internal async Task<(string? Path, PhotoChange Change)> CreateAlbumAsync(Guid library, IReadOnlyList<long> ids, DateOnly? date, string title, string? parent)
    {
        (string? Path, PhotoChange Change) made = (null, PhotoChange.None);
        await ChangeAlbumsAsync(library, ids.Count, async (progress, stop) => made = await AlbumService.CreateWithPhotosAsync(ids, date, title, parent, progress, stop));
        return made;
    }

    /// <summary>What <see cref="CreateAlbumAsync"/> did, on the page shown.</summary>
    internal void ShowCreated((string? Path, PhotoChange Change) made)
    {
        _photos.Reload();
        ShowChange(made.Change, made.Path is not { } path
            ? made.Change.Failed.Count > 0 ? F("Kein neues Album: {0}.", "No new album: {0}.", made.Change.Reasons) : T("Nichts verschoben.", "Nothing moved.")
            : PhotosPage.ChangeText(made.Change, count => count == 1 ? F("1 Foto liegt im neuen Album „{0}“", "1 photo is in the new album “{0}”", LibraryLayout.NameOf(path))
                : F("{0} Fotos liegen im neuen Album „{1}“", "{0} photos are in the new album “{1}”", Formats.Count(count), LibraryLayout.NameOf(path))));
    }

    /// <summary>A new album of the name typed in "Verschieben nach …", at the place of its date.</summary>
    internal Task CreateAlbumFromPickerAsync(Guid library, IReadOnlyList<long> ids, DateOnly? date, string title) => TryAsync(async () => ShowCreated(await CreateAlbumAsync(library, ids, date, title, null)));

    // ---------------------------------------------------------------------------------------------------------------- albums

    /// <summary>What a person can do with an album: its menu in the sidebar, "…" beside its title. Nothing for a year folder, which keeps its name and place.</summary>
    internal IReadOnlyList<Control> AlbumMenu(string path)
    {
        if (!AlbumService.CanChange(path))
        {
            return [];
        }

        MenuItem Item(string text, string icon, Action act)
        {
            var item = new MenuItem { Header = text, Icon = new MatIcon { Icon = icon, Size = 16 } };
            item.Click += (_, _) => act();
            return item;
        }

        var trash = Item(T("In den Papierkorb", "Move to trash"), "trash", () => _ = TrashAlbumAsync(path));
        trash.IsEnabled = !AccessPolicy.IsDeleteDisabled;
        return
        [
            Item(T("Umbenennen", "Rename"), "edit", () => ShowAlbumForm(path)),
            Item(T("Verschieben nach …", "Move to …"), "folder", () => _ = MoveAlbumAsync(path)),
            Item(T("Zusammenführen mit …", "Merge into …"), "merge-cells", () => _ = MergeAlbumAsync(path)),
            Item(T("Neues Album", "New album"), "plus", () => ShowAlbumForm(null, path)),
            new Separator(),
            trash,
        ];
    }

    /// <summary>"Verschieben nach …" of an album: into another album or folder, or to "Oberste Ebene".</summary>
    internal async Task MoveAlbumAsync(string path)
    {
        if (AlbumService.Find(path) is not { } album)
        {
            return;
        }

        var library = OpenLibrary; // the question is about this one, whatever the tray opens meanwhile
        var choices = AlbumsPage.MoveChoices(album);
        var first = choices.FirstOrDefault(choice => AlbumService.CanMove(album.Path, choice.Key))?.Key;
        if (await ChooseDialog.ShowAsync(this, F("„{0}“ verschieben – wohin?", "Move “{0}” – where to?", album.Name), T("Verschieben", "Move"), choices, first) is { } into)
        {
            await MoveAlbumToAsync(album.Path, into, library);
        }
    }

    /// <summary>
    /// An album into another album or folder ("" = "Oberste Ebene"): it moves there – or nothing happens and the page says why. The photos of the album shown follow
    /// it, also under the photo view of one of them (going back shows them at the new place).
    /// </summary>
    private Task MoveAlbumToAsync(string album, string into, Guid library) => TryAsync(async () =>
    {
        var moved = album;
        await ChangeAlbumsAsync(library, 0, async (_, stop) => moved = await AlbumService.MoveAsync(album, into, stop));
        if (moved != album)
        {
            FollowAlbum(album, moved);
        }

        ShowInfo(AlbumsPage.MovedText(album, moved), moved == album ? InfoSeverity.Info : InfoSeverity.Success, moved == album ? null : UndoActionOf(AlbumService.LastStep));
    });

    /// <summary>"Zusammenführen mit …": the photos and albums of an album go into the one chosen, and the empty album goes.</summary>
    internal async Task MergeAlbumAsync(string path)
    {
        var (name, library) = (LibraryLayout.NameOf(path), OpenLibrary);
        var entries = AlbumService.MergeTargets(path).Select(album => AlbumsPage.EntryOf(album)).ToList();
        if (await ChooseDialog.ShowAsync(this, F("„{0}“ zusammenführen mit …", "Merge “{0}” into …", name), T("Zusammenführen", "Merge"), entries, selectedKey: "") is not { Length: > 0 } into)
        {
            return;
        }

        await TryAsync(async () =>
        {
            var change = PhotoChange.None;
            await ChangeAlbumsAsync(library, AlbumService.ContentsOf(path).PhotoCount, async (progress, stop) => change = await AlbumService.MergeAsync(path, into, progress, stop));
            var isGone = IsGone(path);
            if (isGone)
            {
                LeaveForm();
                FollowAlbum(path, into);
            }

            _photos.Reload();
            ShowChange(change, isGone ? F("„{0}“ ist mit „{1}“ zusammengeführt.", "“{0}” is merged into “{1}”.", name, LibraryLayout.NameOf(into)) : MovedPhotosText(change, LibraryLayout.NameOf(into)));
        });
    }

    /// <summary>"In den Papierkorb" of an album, after a question that names what goes with it.</summary>
    internal async Task TrashAlbumAsync(string path)
    {
        var contents = AlbumService.ContentsOf(path);
        var (name, library) = (LibraryLayout.NameOf(path), OpenLibrary);
        if (!await AlbumsPage.AskTrashAsync(this, path))
        {
            return;
        }

        await TryAsync(async () =>
        {
            await ChangeAlbumsAsync(library, 0, (_, _) => AlbumService.DeleteAsync(path));
            LeaveGoneAlbum();
            ShowInfo(contents is { PhotoCount: 0, Albums.Count: 0 } ? F("„{0}“ ist entfernt.", "“{0}” is removed.", name) : F("„{0}“ ist im Papierkorb.", "“{0}” is in the trash.", name), InfoSeverity.Success);
        });
    }

    /// <summary>"Rückgängig" and Ctrl/Cmd+Z: the last change of albums goes back.</summary>
    internal Task UndoAlbumsAsync(AlbumStep step) => TryAsync(async () =>
    {
        var change = PhotoChange.None;
        await ChangeAlbumsAsync(OpenLibrary, step.PhotoCount, async (progress, stop) => change = await AlbumService.UndoAsync(step, progress, stop));
        foreach (var (from, to) in change.Albums)
        {
            FollowAlbum(from, to);
        }

        LeaveGoneAlbum();
        _photos.Reload();
        ShowInfo(PhotosPage.ChangeText(change, count => count switch
        {
            0 when change.Failed.Count > 0 => T("0 Fotos zurückgelegt", "Put back 0 photos"),
            0 => T("Rückgängig gemacht", "Undone"),
            1 => T("1 Foto ist wieder in seinem Album", "1 photo is back in its album"),
            _ => F("{0} Fotos sind wieder in ihrem Album", "{0} photos are back in their album", Formats.Count(count)),
        }), change.Failed.Count > 0 ? InfoSeverity.Warning : InfoSeverity.Success, UndoActionOf(change.Undo));
    });


    private static Guid OpenLibrary => LibraryService.Current?.Id ?? Guid.Empty;

    private static bool IsGone(string album) => album.Length > 0 && !AlbumService.List().Any(known => LibraryLayout.IsSameOrInside(known.Path, album));

    /// <summary>The album shown is gone (merged, undone, in the trash): Alle Fotos instead of an empty page; its form goes too.</summary>
    private void LeaveGoneAlbum()
    {
        LeaveForm();
        if (PageHost.Content == _photos && _photos.Query is { Scope: PhotoScope.Album } query && IsGone(query.AlbumPath))
        {
            ShowPhotos(PhotoScope.All);
        }
    }

    private void LeaveForm()
    {
        if (_albumForm.IsValueCreated && PageHost.Content == _albumForm.Value && _albumForm.Value.AlbumPath is { } path && IsGone(path))
        {
            GoBack();
        }
    }

    /// <summary>The photos done so far, told by the thread that moves them.</summary>
    private sealed class CountedProgress : IProgress<int>
    {
        private int _done;

        public int Done => Volatile.Read(ref _done);

        public void Report(int value) => Volatile.Write(ref _done, value);
    }
}

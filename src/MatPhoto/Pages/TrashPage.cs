using Avalonia.Controls;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;
using MatPhoto.Dialogs;

namespace MatPhoto.Pages;

/// <summary>
/// The trash of the library (<c>.thixphoto/trash</c>, for MatPhoto its trash): what was deleted, from where and when. Wiederherstellen puts it back where it was;
/// Papierkorb leeren deletes for good (after a question).
/// </summary>
public sealed class TrashPage : UserControl
{
    private readonly PageFrame _frame = new(T("Papierkorb", "Trash"), T("Gelöschte Fotos bleiben hier, bis du den Papierkorb leerst – auf jedem Computer der Bibliothek derselbe.", "Deleted photos stay here until you empty the trash – the same on every computer of the library."));
    private readonly EntryList<TrashEntry> _list;
    private readonly Button _restore = Ui.Button("restore", T("Wiederherstellen", "Restore"), "MatButton.Primary");
    private readonly Button _empty = Ui.Button("trash", T("Papierkorb leeren", "Empty trash"), "MatButton.Danger");
    private IReadOnlyList<TrashEntry> _entries = [];

    public TrashPage()
    {
        _list = new EntryList<TrashEntry>(T("Im Papierkorb suchen", "Search the trash"), T("Papierkorb", "Trash"), () => _entries,
            (entry, search) => EntryList<TrashEntry>.Has(entry.OriginalPath, search), entry => entry.Id, pageSize: 100);
        var sort = _list.Toolbar.AddChoice(T("Sortierung", "Sort"), [T("Zuletzt gelöscht", "Last deleted"), T("Name", "Name"), T("Größe", "Size")], 170);
        _list.Arrange = entries => sort.SelectedIndex switch
        {
            1 => entries.OrderBy(entry => entry.FileName, StringComparer.CurrentCultureIgnoreCase),
            2 => entries.OrderByDescending(entry => entry.Size),
            _ => entries.OrderByDescending(entry => entry.DeletedDate),
        };
        _list.Table.List.SelectionMode = SelectionMode.Multiple;
        _list.Table
            .AddColumn(T("Datei", "File"), "2*", entry => DataTable<TrashEntry>.TextCell(entry.FileName, isStrong: true))
            .AddColumn(T("Ursprünglicher Ort", "Original location"), "3*", entry => DataTable<TrashEntry>.TextCell(entry.OriginalPath, "Mat.TextMuted"))
            .AddColumn(T("Größe", "Size"), "110", entry => DataTable<TrashEntry>.TextCell(Formats.Bytes(entry.Size)), alignRight: true)
            .AddColumn(T("Gelöscht", "Deleted"), "170", entry => DataTable<TrashEntry>.TextCell(Formats.When(entry.DeletedDate), "Mat.TextMuted"));
        _list.Table.EmptyText = T("Der Papierkorb ist leer.", "The trash is empty.");
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _restore.Click += async (_, _) =>
        {
            var chosen = _list.Table.List.SelectedItems?.OfType<TrashEntry>().ToList() ?? [];
            await RunAsync(async () =>
            {
                var change = await TrashService.RestoreAsync(chosen);
                return (PhotosPage.ChangeText(change, count => count == 1 ? T("1 Foto ist zurück an seinem Ort", "1 photo is back in its place") : F("{0} Fotos sind zurück an ihrem Ort", "{0} photos are back in their place", Formats.Count(count))),
                    change.Failed.Count > 0 ? InfoSeverity.Warning : InfoSeverity.Success);
            });
        };
        _empty.Click += async (_, _) =>
        {
            if (await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Papierkorb leeren?", "Empty the trash?"),
                    F("{0} Dateien ({1}) werden endgültig gelöscht – für alle Computer der Bibliothek. Das lässt sich nicht rückgängig machen.", "{0} files ({1}) will be deleted for good – for every computer of the library. This can’t be undone.", Formats.Count(_entries.Count), Formats.Bytes(_entries.Sum(entry => entry.Size))),
                    T("Endgültig löschen", "Delete for good"), isDestructive: true))
            {
                await RunAsync(async () =>
                {
                    await TrashService.EmptyAsync();
                    return (T("Der Papierkorb ist leer.", "The trash is empty."), InfoSeverity.Success);
                });
            }
        };
        ActionBar.SetSeparated(_empty, true);
        // a page of Alle Fotos (its "…")
        _frame.SetBack(T("Alle Fotos", "All photos"), () => Ui.MainOf(this)?.GoBack());
        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _frame.SetFooter(new ActionBar { Children = { _restore, _empty } }, _list.Pager);
        Content = _frame;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, () => _ = LoadAsync());
    }

    internal DataTable<TrashEntry> Table => _list.Table;

    public async Task LoadAsync()
    {
        try
        {
            _entries = await TrashService.ListAsync();
        }
        catch (Exception exception) when (exception is BusinessException or IOException or Core.Platform.StorageException)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
            _entries = [];
        }

        _list.Refresh();
        UpdateActions();
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(() => _ = LoadAsync());

    private void UpdateActions()
    {
        var canWrite = LibraryService.CanWrite;
        _restore.IsEnabled = canWrite && _list.Table.List.SelectedItems?.Count > 0;
        _empty.IsEnabled = canWrite && _entries.Count > 0 && !AccessPolicy.IsDeleteDisabled;
    }

    private async Task RunAsync(Func<Task<(string Text, InfoSeverity Severity)>> action)
    {
        _frame.Message.Hide();
        try
        {
            var (text, severity) = await action();
            _frame.Message.Show(text, severity);
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException or Core.Platform.StorageException)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }

        await LoadAsync();
    }
}

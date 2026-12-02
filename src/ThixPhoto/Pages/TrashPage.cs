using Avalonia.Controls;
using ThixPhoto.Controls;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Models;
using ThixPhoto.Dialogs;

namespace ThixPhoto.Pages;

/// <summary>
/// The trash of the library (<c>.thixphoto/trash</c>, for MatPhoto its trash): what was deleted, from where and when. Wiederherstellen puts it back where it was;
/// Papierkorb leeren deletes for good (after a question).
/// </summary>
public sealed class TrashPage : UserControl
{
    private readonly PageFrame _frame = new("Papierkorb", "Gelöschte Fotos bleiben hier, bis du den Papierkorb leerst – auf jedem Computer der Bibliothek derselbe.");
    private readonly EntryList<TrashEntry> _list;
    private readonly Button _restore = Ui.Button("restore", "Wiederherstellen", "MatButton.Primary");
    private readonly Button _empty = Ui.Button("trash", "Papierkorb leeren", "MatButton.Danger");
    private IReadOnlyList<TrashEntry> _entries = [];

    public TrashPage()
    {
        _list = new EntryList<TrashEntry>("Im Papierkorb suchen", "Papierkorb", () => _entries,
            (entry, search) => EntryList<TrashEntry>.Has(entry.OriginalPath, search), entry => entry.Id, pageSize: 100);
        var sort = _list.Toolbar.AddChoice("Sortierung", ["Zuletzt gelöscht", "Name", "Größe"], 170);
        _list.Arrange = entries => sort.SelectedIndex switch
        {
            1 => entries.OrderBy(entry => entry.FileName, StringComparer.CurrentCultureIgnoreCase),
            2 => entries.OrderByDescending(entry => entry.Size),
            _ => entries.OrderByDescending(entry => entry.DeletedDate),
        };
        _list.Table.List.SelectionMode = SelectionMode.Multiple;
        _list.Table
            .AddColumn("Datei", "2*", entry => DataTable<TrashEntry>.TextCell(entry.FileName, isStrong: true))
            .AddColumn("Ursprünglicher Ort", "3*", entry => DataTable<TrashEntry>.TextCell(entry.OriginalPath, "Mat.TextMuted"))
            .AddColumn("Größe", "110", entry => DataTable<TrashEntry>.TextCell(Formats.Bytes(entry.Size)), alignRight: true)
            .AddColumn("Gelöscht", "170", entry => DataTable<TrashEntry>.TextCell(Formats.When(entry.DeletedDate), "Mat.TextMuted"));
        _list.Table.EmptyText = "Der Papierkorb ist leer.";
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _restore.Click += async (_, _) =>
        {
            var chosen = _list.Table.List.SelectedItems?.OfType<TrashEntry>().ToList() ?? [];
            await RunAsync(() => TrashService.RestoreAsync(chosen), chosen.Count == 1 ? "1 Foto ist zurück an seinem Ort." : $"{chosen.Count} Fotos sind zurück an ihrem Ort.");
        };
        _empty.Click += async (_, _) =>
        {
            if (await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Papierkorb leeren?",
                    $"{Formats.Count(_entries.Count)} Dateien ({Formats.Bytes(_entries.Sum(entry => entry.Size))}) werden endgültig gelöscht – für alle Computer der Bibliothek. Das lässt sich nicht rückgängig machen.",
                    "Endgültig löschen", isDestructive: true))
            {
                await RunAsync(() => TrashService.EmptyAsync(), "Der Papierkorb ist leer.");
            }
        };
        ActionBar.SetSeparated(_empty, true);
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

    private async Task RunAsync(Func<Task> action, string success)
    {
        _frame.Message.Hide();
        try
        {
            await action();
            _frame.Message.Show(success, InfoSeverity.Success);
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException or Core.Platform.StorageException)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }

        await LoadAsync();
    }
}

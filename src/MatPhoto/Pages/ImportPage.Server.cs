using Avalonia.Controls;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Dialogs;

namespace MatPhoto.Pages;

/// <summary>
/// MatPhoto's import of a MatPhoto library in this page: "Einsortieren" / "Weiter prüfen" open it, MatPhoto is asked every two seconds while it gathers, analyses
/// or imports (not after the page went – MatPhoto goes on), its review is the review of this page (<see cref="ImportPlan.Token"/>): every edit of an album or a
/// file is sent with the next move or merge, "Für später speichern" and when the page goes; moves, new albums and merges are MatPhoto's; "Importieren" starts
/// it and waits for its result; "Import abbrechen" cancels it (the files wait again).
/// </summary>
public sealed partial class ImportPage
{
    /// <summary>
    /// Opens MatPhoto's import <paramref name="open"/> answers: asked until it waits for the review (or ended) with its progress, then shown. "Abbrechen" of the
    /// progress cancels it in MatPhoto (the files wait again). <paramref name="quiet"/>: the review shown stays until the answer (no progress for a moment).
    /// </summary>
    private Task OpenServerAsync(Func<CancellationToken, Task<ServerImport>> open, string? message = null, bool quiet = false) => Track(OpenAsync(open, message, quiet));

    /// <summary>MatPhoto's review shown again as MatPhoto has it now (back on the page – after its save –, after a refusal, an older MatPhoto).</summary>
    private Task ReopenServerAsync(string token, string? message = null) =>
        OpenServerAsync(async cancellation =>
        {
            await _serverSave;
            return await ImportService.ServerImportAsync(token, cancellation);
        }, message, quiet: true);

    private Task Track(Task task)
    {
        ServerDone = task;
        return task;
    }

    private async Task OpenAsync(Func<CancellationToken, Task<ServerImport>> open, string? message, bool quiet)
    {
        if (_running is not null)
        {
            return;
        }

        _waiting?.Cancel();
        var running = _running = new CancellationTokenSource();
        _serverWork = true;
        _cancelAsked = false;
        if (!quiet)
        {
            _frame.Message.Hide();
            ShowProgress(T("Wird analysiert …", "Analysing …"));
        }

        // the work ends before the page shows what came of it (the list of what waits is read only while nothing runs)
        void Ended()
        {
            _serverWork = false;
            if (ReferenceEquals(_running, running))
            {
                _running = null;
            }
        }

        string? token = null;
        try
        {
            var import = await open(running.Token);
            token = import.Token;
            if (import.IsWorking)
            {
                var importing = import.State == ServerImportState.Importing;
                var verb = importing ? T("Wird importiert", "Importing") : T("Wird analysiert", "Analysing");
                ShowProgress($"{verb} …", cancellable: !importing);
                ShowServerWork(new WorkProgress(import.Done, import.Total, ""), verb);
                import = await ImportService.WaitForServerAsync(import.Token, new Progress<WorkProgress>(work => ShowServerWork(work, verb)), running.Token);
            }

            Ended();
            ShowServerImport(import, message);
        }
        catch (OperationCanceledException)
        {
            Ended();
            ShowSources();
            if (_cancelAsked && token is not null)
            {
                // "Abbrechen" while MatPhoto analyses: the import is cancelled there, its files wait again
                await CancelQuietlyAsync(token);
                _frame.Message.Show(Cancelled, InfoSeverity.Info);
                WaitingLoaded = LoadWaitingAsync();
            }
        }
        catch (LibraryClosedException)
        {
            Ended();
            ShowSources();
        }
        catch (Exception exception)
        {
            if (exception is not (BusinessException or Core.Platform.StorageException or HttpRequestException or IOException))
            {
                Log.Error("Import: MatPhoto's import could not be opened", exception);
            }

            Ended();
            ShowSources();
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            Ended();
            running.Dispose();
        }
    }

    /// <summary>MatPhoto's import as it is now: its review, or what became of it.</summary>
    private void ShowServerImport(ServerImport import, string? message = null)
    {
        switch (import.State)
        {
            case ServerImportState.Review when import.Plan.LibraryId == LibraryService.Current?.Id:
                StartReview(import.Plan);
                _serverChanged = false;
                if (message is not null)
                {
                    _frame.Message.Show(message, InfoSeverity.Error);
                }
                else if (!import.Plan.ServerEdits && _updateSaid.Add(import.Token))
                {
                    _frame.Message.Show(ImportService.ServerUpdateMessage, InfoSeverity.Info);
                }

                break;
            case ServerImportState.Failed:
                ShowSources();
                _frame.Message.Show(import.Message is { Length: > 0 } failed ? failed : T("MatPhoto konnte den Import nicht beenden.", "MatPhoto could not finish the import."), InfoSeverity.Error);
                break;
            case ServerImportState.Cancelled:
                ShowSources();
                _frame.Message.Show(Cancelled, InfoSeverity.Info);
                break;
            case ServerImportState.Done:
                ShowSources();
                _frame.Message.Show(F("{0} importiert", "{0} imported", Formats.Count(import.Imported)) + (import.Waiting > 0 ? " · " + StillWaiting(import.Waiting) : ""), InfoSeverity.Success);
                break;
            default:
                ShowSources();
                break;
        }
    }

    /// <summary>"Importieren" of MatPhoto's review: the review with start, then MatPhoto asked until it is done; a refusal leaves the review as it is.</summary>
    private Task RunOnServerAsync() => Track(RunServerAsync());

    private async Task RunServerAsync()
    {
        var plan = _plan! with { Groups = [.. _groups], Into = Into };
        var token = plan.Token!;
        var running = _running = new CancellationTokenSource();
        _serverWork = true;
        _cancelAsked = false;
        ShowProgress(T("Wird importiert …", "Importing …"), cancellable: false);
        void Ended()
        {
            _serverWork = false;
            if (ReferenceEquals(_running, running))
            {
                _running = null;
            }
        }

        string? reopen = null;
        try
        {
            var result = await ImportService.RunOnServerAsync(plan, new Progress<WorkProgress>(work => ShowServerWork(work, T("Wird importiert", "Importing"))), running.Token);
            Ended();
            ShowResult(result, plan);
        }
        catch (OperationCanceledException)
        {
            // the page went: MatPhoto imports on, "Zuletzt importiert" shows it
            Ended();
            _plan = null;
            ShowSources();
        }
        catch (LibraryClosedException)
        {
            Ended();
            ShowSources();
        }
        catch (BusinessException exception) when (exception.Field is not null)
        {
            // refused (an album without a name, nothing chosen): nothing was saved, the review stays as the person left it
            Ended();
            StartReview(plan);
            _serverChanged = true;
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
        catch (Exception exception)
        {
            if (exception is not (BusinessException or Core.Platform.StorageException or HttpRequestException or IOException))
            {
                Log.Error("Import: MatPhoto's run failed", exception);
            }

            // the import is no longer in review (another device started it), or MatPhoto went away: as MatPhoto has it now
            Ended();
            reopen = exception.Message;
        }
        finally
        {
            Ended();
            running.Dispose();
        }

        if (reopen is not null)
        {
            await OpenAsync(cancellation => ImportService.ServerImportAsync(token, cancellation), reopen, quiet: false);
        }
    }

    /// <summary>"Für später speichern": the review is saved in MatPhoto and waits under "Wartet auf dich" ("Weiter prüfen").</summary>
    private Task SaveForLaterAsync() => Track(SaveForLater());

    private async Task SaveForLater()
    {
        if (_plan is not { Token: not null } plan || _running is not null || _serverBusy)
        {
            return;
        }

        try
        {
            await ImportService.SaveOnServerAsync(plan with { Groups = [.. _groups], Into = Into });
            _serverChanged = false;
            ShowSources();
            _frame.Message.Show(T("Für später gespeichert.", "Saved for later."), InfoSeverity.Success);
        }
        catch (Exception exception) when (exception is BusinessException or Core.Platform.StorageException or HttpRequestException or IOException)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    /// <summary>"Import abbrechen" (asked first): nothing is imported, the files wait again.</summary>
    private Task AbortServerAsync() => Track(AbortServer());

    private async Task AbortServer()
    {
        if (_plan is not { Token: { } token } plan || _running is not null || _serverBusy)
        {
            return;
        }

        var where = plan.InPlace ? T("Die Dateien bleiben unter „Wartet auf dich“.", "The files stay under “Waiting for you”.") : T("Die Dateien bleiben, wo sie sind.", "The files stay where they are.");
        if (!await ConfirmDialog.AskAsync(TopLevel.GetTopLevel(this) as Window, T("Import abbrechen?", "Cancel the import?"), where, T("Import abbrechen", "Cancel import")))
        {
            return;
        }

        try
        {
            await ImportService.CancelOnServerAsync(token);
            _serverChanged = false;
            ShowSources();
            _frame.Message.Show(Cancelled, InfoSeverity.Info);
        }
        catch (Exception exception) when (exception is BusinessException or Core.Platform.StorageException or HttpRequestException or IOException)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private static string Cancelled => T("Der Import wurde abgebrochen.", "The import was canceled.");

    /// <summary>The page went with edits MatPhoto was not sent: they are saved (what fails is only logged – the review reopens as MatPhoto has it).</summary>
    private static async Task SaveQuietlyAsync(ImportPlan plan)
    {
        try
        {
            await ImportService.SaveOnServerAsync(plan);
        }
        catch (Exception exception) when (exception is BusinessException or LibraryClosedException or Core.Platform.StorageException or HttpRequestException or IOException)
        {
            Log.Info($"Import: the review of MatPhoto could not be saved when the page went ({exception.Message})");
        }
    }

    private static async Task CancelQuietlyAsync(string token)
    {
        try
        {
            await ImportService.CancelOnServerAsync(token);
        }
        catch (Exception exception) when (exception is BusinessException or LibraryClosedException or Core.Platform.StorageException or HttpRequestException or IOException)
        {
            Log.Info($"Import: MatPhoto's import could not be cancelled ({exception.Message})");
        }
    }

    /// <summary>
    /// A move, a new album or a merge of MatPhoto's review: the review is saved first, then the edit; MatPhoto's answer replaces the albums – only the cards it
    /// changed are built again.
    /// </summary>
    private void EditOnServer(Func<ImportPlan, CancellationToken, Task<ServerImport>> edit, Action? after = null) => Track(EditOnServerAsync(edit, after));

    private async Task EditOnServerAsync(Func<ImportPlan, CancellationToken, Task<ServerImport>> edit, Action? after)
    {
        if (_plan is not { Token: { } token } plan || _running is not null || _serverBusy)
        {
            return;
        }

        // the review takes no other edit while MatPhoto answers (its answer replaces the albums): nothing is changed, saved, imported or cancelled meanwhile
        SetServerBusy(true);
        try
        {
            var answer = await edit(plan with { Groups = [.. _groups], Into = Into }, CancellationToken.None);
            if (_plan?.Token != token)
            {
                return;
            }

            if (answer.State != ServerImportState.Review)
            {
                ShowServerImport(answer);
                return;
            }

            ApplyServerAnswer(answer);
            after?.Invoke();
        }
        catch (BusinessException exception) when (exception.Field is null)
        {
            // the import is no longer in review (another device started or cancelled it): as MatPhoto has it now
            SetServerBusy(false);
            await OpenAsync(cancellation => ImportService.ServerImportAsync(token, cancellation), exception.Message, quiet: true);
        }
        catch (LibraryClosedException)
        {
            ShowSources();
        }
        catch (Exception exception) when (exception is BusinessException or Core.Platform.StorageException or HttpRequestException or IOException)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            if (_serverBusy)
            {
                SetServerBusy(false);
            }
        }
    }

    /// <summary>
    /// While MatPhoto answers a move, a new album or a merge: the cards, "Aussortieren", the bar of the chosen photos, the actions of the viewer, "Neue Alben in"
    /// and the foot are off (a change made meanwhile would be replaced by the answer, a run would start from what is no longer so).
    /// </summary>
    private void SetServerBusy(bool busy)
    {
        _serverBusy = busy;
        _reviewPanel.IsEnabled = !busy;
        _selectionBar.IsEnabled = !busy;
        _viewerActions.IsEnabled = !busy;
        _into.IsEnabled = !busy && LibraryService.CanWrite;
        _later.IsEnabled = _abort.IsEnabled = !busy && LibraryService.CanWrite;
        ShowSummary();
    }

    /// <summary>MatPhoto's answer to an edit: its albums (an album it left as it was keeps its card), "Neue Alben in" as chosen here.</summary>
    private void ApplyServerAnswer(ServerImport answer)
    {
        _plan = answer.Plan with { Into = Into };
        _serverChanged = false;
        var before = _groups.ToDictionary(group => group.Key, StringComparer.Ordinal);
        ApplyEdit(() => [.. answer.Plan.Groups.Select(group => before.TryGetValue(group.Key, out var old) && SameGroup(old, group) ? old : group)]);
    }

    /// <summary>The same album with the same files and fates (its card can stay).</summary>
    private static bool SameGroup(ImportGroup old, ImportGroup now) =>
        old.Key == now.Key && old.Reason == now.Reason && old.Date == now.Date && old.Title == now.Title && old.TitleEdited == now.TitleEdited && old.Place == now.Place
        && old.ExistingAlbumPath == now.ExistingAlbumPath && old.OtherLibraryAlbum == now.OtherLibraryAlbum && old.Fate == now.Fate && old.Items.SequenceEqual(now.Items);
}

using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;
using MatPhoto.Dialogs;

namespace MatPhoto;

/// <summary>"In MatPixel öffnen" (the menu of the grid, the bar of the photo view) and what comes back: a message, the copy chosen where its album shows.</summary>
public partial class MainWindow
{
    private bool _isOpeningInMatPixel;

    /// <summary>Tests: the last opening, with its question.</summary>
    internal Task OpeningInMatPixel { get; private set; } = Task.CompletedTask;

    /// <summary>Opens photos of the library a view shows in MatPixel, one call at a time; without a MatPixel that can take them it says how to get it.</summary>
    internal Task OpenInMatPixelAsync(Guid library, IReadOnlyList<long> ids) =>
        _isOpeningInMatPixel || ids.Count == 0 ? OpeningInMatPixel : OpeningInMatPixel = OpenOrOfferMatPixelAsync(library, ids);

    private async Task OpenOrOfferMatPixelAsync(Guid library, IReadOnlyList<long> ids)
    {
        _isOpeningInMatPixel = true;
        try
        {
            if (await Task.Run(() => MatPixelService.State) is var state && state != MatPixelState.Ready)
            {
                await OfferMatPixelAsync(state);
                return;
            }

            ShowInfo(ids.Count == 1 ? T("Das Foto wird in MatPixel geöffnet …", "Opening the photo in MatPixel …")
                : F("{0} Fotos werden in MatPixel geöffnet …", "Opening {0} photos in MatPixel …", Formats.Count(ids.Count)), InfoSeverity.Info);
            await TryAsync(async () =>
            {
                await LibraryService.RunInAsync(library, () => MatPixelService.OpenAsync(ids));
                ShowInfo(T("In MatPixel geöffnet.", "Opened in MatPixel."), InfoSeverity.Success);
            });
        }
        finally
        {
            _isOpeningInMatPixel = false;
        }
    }

    private async Task OfferMatPixelAsync(MatPixelState state)
    {
        var withLauncher = await Task.Run(() => MatPixelService.HasLauncher);
        var (title, message) = state == MatPixelState.TooOld
            ? (T("MatPixel ist zu alt", "MatPixel is too old"), withLauncher ? T("Aktualisiere MatPixel mit MatLauncher.", "Update MatPixel with MatLauncher.")
                : T("Lade die neue Version von MatPixel herunter.", "Download the new version of MatPixel."))
            : (T("MatPixel fehlt auf diesem Computer", "MatPixel is not on this computer"), withLauncher ? T("Installiere MatPixel mit MatLauncher.", "Install MatPixel with MatLauncher.")
                : T("Lade MatPixel herunter und installiere es.", "Download MatPixel and install it."));
        if (await ConfirmDialog.AskAsync(this, title, message, withLauncher ? T("MatLauncher öffnen", "Open MatLauncher") : T("Herunterladen", "Download"))
            && !(withLauncher && MatPixelService.ShowInLauncher()))
        {
            Ui.OpenExternal(MatPixelService.ReleasesAddress);
        }
    }

    private void OnCopyTaken(object? sender, MatPixelCopy copy) => Ui.Post(() =>
    {
        if (LibraryService.Current?.Id != copy.Library)
        {
            return;
        }

        if (PageHost.Content == _photos)
        {
            _photos.ShowCopy(copy);
        }

        if (_develop.IsValueCreated)
        {
            _develop.Value.ShowCopy(copy);
        }

        ShowInfo(copy.IsNew ? F("Kopie liegt in „{0}“.", "The copy is in “{0}”.", copy.Place)
            : F("Kopie in „{0}“ aktualisiert.", "The copy in “{0}” is up to date.", copy.Place), InfoSeverity.Success);
    });

    private void OnCopyRefused(object? sender, string message) => Ui.Post(() => ShowInfo(message, InfoSeverity.Error));
}

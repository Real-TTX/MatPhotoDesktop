using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MatDesktop;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;

namespace MatPhoto.Dialogs;

/// <summary>
/// Exports the chosen photos developed: a preset (format, size, quality, names, watermark – edited under Vorgaben) and a folder; the progress and the result show
/// in the dialog. A running export can be cancelled.
/// </summary>
internal sealed class ExportDialog : MatWindow
{
    private readonly IReadOnlyList<long> _ids;
    private readonly ComboBox _preset = new() { MinWidth = 300, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
    private readonly TextBox _folder = new();
    private readonly ComboBox _videos = new() { MinWidth = 300, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
    private readonly int _videoCount;
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _progress = new() { Maximum = 1, IsVisible = false };
    private readonly TextBlock _progressText = new() { IsVisible = false };
    private readonly InfoBar _message = new();
    private readonly Button _export = Ui.Button("export", T("Exportieren", "Export"), "MatButton.Primary");
    private readonly Button _close = Ui.Button("x", T("Abbrechen", "Cancel"));
    private readonly Button _openFolder = Ui.Button("folder-open", T("Ordner öffnen", "Open folder"));
    private readonly FormFields _fields = new();
    private CancellationTokenSource? _running;

    private ExportDialog(IReadOnlyList<long> ids)
    {
        _ids = ids;
        Title = T("Exportieren", "Export");
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");
        _progress.Themed("MatProgress");
        _progressText.Themed("MatText.Muted");
        _openFolder.IsVisible = false;
        AutomationProperties.SetName(_preset, T("Vorgabe", "Preset"));
        AutomationProperties.SetName(_folder, T("Ordner", "Folder"));

        // what the videos become – only when there are any; "Als MP4" only where MatPhoto renders
        _videoCount = CatalogService.FindMany([.. ids]).Count(photo => photo.Kind == MediaKind.Video);
        var modes = new List<(VideoExportMode Mode, string Text)> { (VideoExportMode.Original, "Original"), (VideoExportMode.LosslessEdit, T("Gekürzt, gedreht und ohne Ton – verlustfrei", "Trimmed, rotated and without sound – lossless")) };
        if (LibraryService.Current?.Kind == LibraryKind.MatPhoto)
        {
            modes.Add((VideoExportMode.ServerMp4, T("Als MP4 (von MatPhoto umgewandelt)", "As MP4 (converted by MatPhoto)")));
        }

        _videoModes = modes;
        _videos.ItemsSource = modes.Select(mode => mode.Text).ToList();
        AutomationProperties.SetName(_videos, "Videos");
        var presets = PresetService.ListExport();
        var settings = SettingsService.Get();
        _preset.ItemsSource = presets.Select(preset => preset.Name).ToList();
        var chosen = presets.ToList().FindIndex(preset => preset.Id == settings.ExportPresetId);
        _preset.SelectedIndex = presets.Count == 0 ? -1 : Math.Max(0, chosen);
        _preset.SelectionChanged += (_, _) =>
        {
            ShowSummary();
            _videos.SelectedIndex = Math.Max(0, _videoModes.FindIndex(mode => mode.Mode == (Preset?.VideoMode ?? VideoExportMode.Original)));
        };
        _videos.SelectedIndex = Math.Max(0, _videoModes.FindIndex(mode => mode.Mode == (Preset?.VideoMode ?? VideoExportMode.Original)));
        _folder.Text = settings.ExportFolder.Length > 0 ? settings.ExportFolder : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "MatPhoto Export");

        var browse = Ui.Button("folder-open", T("Durchsuchen …", "Browse …"));
        browse.Click += async (_, _) =>
        {
            if (await FolderPicker.PickAsync(this, T("Exportordner wählen", "Choose export folder"), _folder.Text) is { } folder)
            {
                _folder.Text = folder;
            }
        };
        _export.IsDefault = true;
        _export.Click += async (_, _) => await ExportAsync();
        _close.IsCancel = true;
        _close.Click += (_, _) =>
        {
            if (_running is not null)
            {
                _running.Cancel();
                return;
            }

            Close();
        };
        _openFolder.Click += (_, _) => Ui.OpenExternal(_folder.Text ?? "");

        var folderRow = new DockPanel { Children = { Ui.Docked(browse, Dock.Right), _folder } };
        browse.Margin = new Thickness(8, 0, 0, 0);
        var heading = new TextBlock { Text = F("{0} exportieren", "Export {0}", Counted(ids.Count - _videoCount, _videoCount)), FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 14) };
        Content = new StackPanel
        {
            Margin = new Thickness(24, 22),
            Spacing = 4,
            Children =
            {
                heading,
                _message,
                _fields.Add("Preset", T("Vorgabe", "Preset"), _preset, T("Format, Größe, Qualität, Dateinamen und Wasserzeichen – unter Vorgaben › Export anpassen.", "Format, size, quality, file names and watermark – change them under Presets › Export.")),
                _fields.Add("Folder", T("Ordner", "Folder"), folderRow),
                VideoField(),
                _summary,
                _progress,
                _progressText,
                new ActionBar { Margin = new Thickness(0, 16, 0, 0), Children = { _export, _openFolder, _close } },
            },
        };
        ShowSummary();
        Opened += (_, _) => Current = this;
        Closed += (_, _) =>
        {
            _running?.Cancel();
            Current = Current == this ? null : Current;
        };
    }

    private readonly List<(VideoExportMode Mode, string Text)> _videoModes;

    /// <summary>"3 Fotos, 2 Videos" (only what there is).</summary>
    internal static string Counted(int photos, int videos)
    {
        var parts = new List<string>();
        if (photos > 0 || videos == 0)
        {
            parts.Add(photos == 1 ? T("1 Foto", "1 photo") : F("{0} Fotos", "{0} photos", Formats.Count(photos)));
        }

        if (videos > 0)
        {
            parts.Add(videos == 1 ? T("1 Video", "1 video") : F("{0} Videos", "{0} videos", Formats.Count(videos)));
        }

        return string.Join(", ", parts);
    }

    internal ComboBox VideoModes => _videos;

    private Control VideoField()
    {
        var field = _fields.Add("Videos", T("Videos", "Videos"), _videos, T("Ein MP4 von MatPhoto schneidet genau aufs Bild; die verlustfreie Kopie beginnt beim Schlüsselbild vor dem Anfang.", "An MP4 from MatPhoto cuts to the exact frame; the lossless copy starts at the keyframe before the start."));
        field.IsVisible = _videoCount > 0;
        return field;
    }

    /// <summary>The dialog shown now (tests).</summary>
    internal static ExportDialog? Current { get; private set; }

    internal TextBox FolderBox => _folder;

    internal Task RunForTestsAsync() => ExportAsync();

    public static async Task ShowAsync(Window owner, IReadOnlyList<long> ids)
    {
        var dialog = new ExportDialog(ids);
        await dialog.ShowDialog(owner);
    }

    private ExportPreset? Preset => _preset.SelectedIndex >= 0 && _preset.SelectedIndex < PresetService.ListExport().Count ? PresetService.ListExport()[_preset.SelectedIndex] : null;

    private void ShowSummary()
    {
        if (Preset is not { } preset)
        {
            _summary.Text = T("Es gibt keine Exportvorgabe – lege unter Vorgaben eine an.", "There is no export preset – create one under Presets.");
            return;
        }

        var size = preset.LongEdge > 0 ? F("lange Kante {0} px", "long edge {0} px", preset.LongEdge) : T("volle Größe", "full size");
        var quality = preset.Format == ExportFormat.Png ? "" : F(", Qualität {0}", ", quality {0}", preset.Quality);
        var watermark = preset.Watermark.Length > 0 ? F(", Wasserzeichen „{0}“", ", watermark “{0}”", preset.Watermark) : "";
        _summary.Text = F("{0}, {1}{2}{3}. Dateiname: {4}{5}", "{0}, {1}{2}{3}. File name: {4}{5}", preset.Format.ToString().ToUpperInvariant(), size, quality, watermark, preset.FileNamePattern, preset.Extension);
        _summary.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
    }

    private async Task ExportAsync()
    {
        if (_running is not null || Preset is not { } preset)
        {
            return;
        }

        _fields.Clear();
        _message.Hide();
        _running = new CancellationTokenSource();
        _export.IsEnabled = _preset.IsEnabled = _folder.IsEnabled = false;
        _progress.IsVisible = _progressText.IsVisible = true;
        _close.Content = new IconLabel { Icon = "x", Text = T("Abbrechen", "Cancel") };
        try
        {
            var progress = new Progress<WorkProgress>(work =>
            {
                _progress.Value = work.Fraction;
                _progressText.Text = work.Current.Length > 0 ? F("{0} von {1}: {2}", "{0} of {1}: {2}", work.Done + 1, work.Total, work.Current) : T("Fertig", "Done");
            });
            var mode = _videos.SelectedIndex >= 0 && _videos.SelectedIndex < _videoModes.Count ? _videoModes[_videos.SelectedIndex].Mode : preset.VideoMode;
            var result = await ExportService.ExportAsync(_ids, preset, (_folder.Text ?? "").Trim(), progress, _running.Token, mode);
            var text = F("{0} exportiert", "{0} exported", Counted(result.Exported - result.Videos, result.Videos));
            if (result.Failed > 0)
            {
                _message.Show(F("{0}, {1} nicht: {2}", "{0}, {1} not: {2}", text, result.Failed, string.Join(" · ", result.Errors.Take(3))), InfoSeverity.Warning);
            }
            else
            {
                _message.Show(F("{0} nach {1}.", "{0} to {1}.", text, result.Folder), InfoSeverity.Success);
            }

            _openFolder.IsVisible = true;
            _close.Content = new IconLabel { Icon = "check", Text = T("Schließen", "Close") };
        }
        catch (OperationCanceledException)
        {
            _message.Show(T("Der Export wurde abgebrochen.", "The export was canceled."), InfoSeverity.Info);
        }
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _message.Show(exception.Message, InfoSeverity.Error);
            }
        }
        finally
        {
            _running.Dispose();
            _running = null;
            _export.IsEnabled = _preset.IsEnabled = _folder.IsEnabled = true;
            _progress.IsVisible = _progressText.IsVisible = false;
        }
    }
}

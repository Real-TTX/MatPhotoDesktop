using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;
using MatDesktop;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;

namespace MatPhoto.Pages;

/// <summary>
/// The editing of the video view: Kürzen, Drehen/Spiegeln, Ton entfernen, Titelbild – shown at once (the player plays the range, the view turns, the sound
/// goes), written 600 ms after the last change (a handle when it is let go) into the library, one save after the other and each from what was written last
/// (only what the view changed goes onto what the library has), never onto the next video; an undo/redo history of (edit, turn, mirror); another computer's
/// change is taken while nothing waits to be saved.
/// </summary>
public sealed partial class VideoPage
{
    private readonly VideoEditPanel _panel = new();
    private readonly ToggleButton _panelToggle = new() { Content = new IconLabel { Icon = "sliders", Text = T("Bearbeiten", "Edit") } };
    private readonly Button _undo = IconButton(new MatIcon { Icon = "undo", Size = 18 }, F("Rückgängig ({0}+Z)", "Undo ({0}+Z)", Ui.CommandKey.Name));
    private readonly Button _redo = IconButton(new MatIcon { Icon = "redo", Size = 18 }, F("Wiederholen ({0}+Y)", "Redo ({0}+Y)", Ui.CommandKey.Name));
    private readonly Button _turnLeft = IconButton(Ui.TurnIcon(right: false, 18), F("Nach links drehen ({0}+←)", "Rotate left ({0}+←)", Ui.CommandKey.Name));
    private readonly Button _turnRight = IconButton(Ui.TurnIcon(right: true, 18), F("Nach rechts drehen ({0}+→)", "Rotate right ({0}+→)", Ui.CommandKey.Name));
    private readonly ToggleButton _mirror = new() { Content = new MatIcon { Icon = "columns", Size = 18 }, Padding = new Thickness(8, 6), MinHeight = 34 };
    private readonly Button _posterButton = IconButton(new MatIcon { Icon = "image", Size = 18 }, T("Als Titelbild (T)", "Set as poster frame (T)"));
    private readonly Button _stillButton = IconButton(new MatIcon { Icon = "save", Size = 18 }, T("Standbild speichern", "Save still"));
    private readonly Button _copyButton = IconButton(new MatIcon { Icon = "save-as", Size = 18 }, T("Kopie speichern", "Save a copy"));

    /// <summary>The last "Standbild speichern" or "Kopie speichern" (tests wait for it).</summary>
    internal Task Saving { get; private set; } = Task.CompletedTask;

    internal Button StillButton => _stillButton;

    internal Button CopyButton => _copyButton;
    private readonly Border _saveChip = new() { Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _saveText = new() { FontSize = MatTokens.Type.FsSm };
    private readonly Border _side = new() { Width = 320, BorderThickness = new Thickness(1, 0, 0, 0) };
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly List<(VideoEdit Edit, int Rotation, bool Flip)> _history = [];
    private static bool _isPanelOpen;
    private VideoEdit _edit = VideoEdit.Empty;
    private int _rotation;
    private bool _flip;
    private VideoEdit _savedEdit = VideoEdit.Empty;
    private int _savedRotation;
    private bool _savedFlip;
    private int _historyIndex = -1;
    private string? _mergeKey;
    private bool _isShowingMirror;

    /// <summary>Counts the videos shown: a save that started on one never lands on another.</summary>
    private int _editVersion;

    /// <summary>The save under way (completed: none); the next one waits for it.</summary>
    private Task _saving = Task.CompletedTask;

    /// <summary>A change is being written (the end of a UI test waits for it).</summary>
    internal bool IsSaving => !_saving.IsCompleted;

    internal VideoEditPanel EditPanel => _panel;

    internal ToggleButton PanelToggle => _panelToggle;

    internal Button UndoButton => _undo;

    internal string SaveState => _saveText.Text ?? "";

    /// <summary>The edit the view shows (tests).</summary>
    internal (VideoEdit Edit, int Rotation, bool Flip) ShownEdit => (_edit, _rotation, _flip);

    private bool HasUnsaved => (_edit, _rotation, _flip) != (_savedEdit, _savedRotation, _savedFlip);

    private Control BuildEditing()
    {
        _undo.Click += (_, _) => Undo(-1);
        _redo.Click += (_, _) => Undo(1);
        _turnLeft.Click += (_, _) => Turn(-1);
        _turnRight.Click += (_, _) => Turn(1);
        _mirror.Themed("MatRibbon.Toggle");
        ToolTip.SetTip(_mirror, T("Spiegeln", "Flip"));
        AutomationProperties.SetName(_mirror, T("Spiegeln", "Flip"));
        _mirror.IsCheckedChanged += (_, _) =>
        {
            if (!_isShowingMirror && (_mirror.IsChecked == true) != _flip)
            {
                Change(_edit, _rotation, _mirror.IsChecked == true, null);
            }
        };
        _posterButton.Click += (_, _) => PosterHere();
        _stillButton.Click += (_, _) => Saving = SaveStillAsync();
        _copyButton.Click += (_, _) => Saving = SaveCopyAsync();
        ToolTip.SetTip(_stillButton, T("Das Bild, das gerade zu sehen ist, als Foto ins Album legen", "Put the frame shown now into the album as a photo"));
        ToolTip.SetTip(_copyButton, T("Das Video gekürzt, gedreht und ohne Ton als neue Datei ins Album legen – verlustfrei, ab dem Schlüsselbild vor dem Anfang",
            "Put the video trimmed, rotated and without sound into the album as a new file – lossless, from the keyframe before the start"));
        _panelToggle.IsChecked = _isPanelOpen;
        _panelToggle.IsCheckedChanged += (_, _) => ShowPanel(_panelToggle.IsChecked == true);
        ToolTip.SetTip(_panelToggle, T("Kürzen, Drehen, Ton und Titelbild zeigen oder ausblenden (E)", "Show or hide trim, rotate, sound and poster frame (E)"));
        AutomationProperties.SetName(_panelToggle, T("Bearbeiten", "Edit"));
        _saveChip.Child = _saveText;
        _saveChip.Use(Border.BackgroundProperty, "Mat.Surface2");
        AutomationProperties.SetName(_saveChip, T("Gespeichert", "Saved"));
        _saveTimer.Tick += async (_, _) =>
        {
            _saveTimer.Stop();
            await FlushAsync();
        };

        _panel.Changed += (_, change) => Change(change.Edit, change.Rotation, change.Flip, change.MergeKey);
        _panel.Released += async (_, _) =>
        {
            _mergeKey = null;
            await FlushAsync();
        };
        _panel.HereRequested += (_, start) => Here(start);
        _panel.PosterRequested += (_, _) => PosterHere();
        _panel.TurnRequested += (_, delta) => Turn(delta);
        _side.Child = _panel;
        _side.Use(Border.BorderBrushProperty, "Mat.Border");
        _side.Use(Border.BackgroundProperty, "Mat.NavBg");
        _side.IsVisible = _isPanelOpen;
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _undo, _redo, Separator(), _turnLeft, _turnRight, _mirror, _posterButton, _stillButton, _copyButton, Separator(), _saveChip, new Border { Width = 4 }, _panelToggle },
        };
    }

    /// <summary>A video's edit as the index has it, into the view (another video, an undo of everything, another computer's change).</summary>
    private void LoadEdit(PhotoRecord video)
    {
        _editVersion++;
        _saveTimer.Stop();
        _edit = _savedEdit = video.VideoEdit;
        _rotation = _savedRotation = video.VideoRotation;
        _flip = _savedFlip = video.VideoFlip;
        _history.Clear();
        _history.Add((_edit, _rotation, _flip));
        _historyIndex = 0;
        _mergeKey = null;
        var canWrite = LibraryService.CanWrite;
        _panel.Lock(canWrite ? VideoService.EditBlockedReason() : T("Diese Bibliothek kann hier nicht geändert werden.", "This library cannot be changed here."));
        _undo.IsEnabled = _redo.IsEnabled = false;
        _turnLeft.IsEnabled = _turnRight.IsEnabled = _mirror.IsEnabled = _posterButton.IsEnabled = canWrite && VideoService.EditBlockedReason() is null;
        _stillButton.IsEnabled = _copyButton.IsEnabled = canWrite;
        ShowEdit();
    }

    /// <summary>The facts of the opened video into the panel (its length, frame rate and sound).</summary>
    private void ShowEditFacts(VideoFacts? facts)
    {
        _panel.SetVideo(facts, _video is { } video ? VideoService.EditFooter(video) : "");
        _panel.Show(_edit, _rotation, _flip);
    }

    private void Change(VideoEdit edit, int rotation, bool flip, string? mergeKey)
    {
        if (_video is null || !IsOwnLibrary || (edit, rotation, flip) == (_edit, _rotation, _flip))
        {
            return;
        }

        _edit = edit;
        _rotation = ((rotation % 4) + 4) % 4;
        _flip = flip;

        // one drag of a handle is one step of the history
        if (mergeKey is not null && mergeKey == _mergeKey && _historyIndex == _history.Count - 1)
        {
            _history[_historyIndex] = (_edit, _rotation, _flip);
        }
        else
        {
            _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
            _history.Add((_edit, _rotation, _flip));
            _historyIndex = _history.Count - 1;
        }

        _mergeKey = mergeKey;
        ShowEdit();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void Undo(int delta)
    {
        var index = _historyIndex + delta;
        if (index < 0 || index >= _history.Count)
        {
            return;
        }

        _historyIndex = index;
        (_edit, _rotation, _flip) = _history[index];
        _mergeKey = null;
        ShowEdit();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void Turn(int delta)
    {
        // a turn as seen: with the mirror on, a turn to the right is one to the left of the picture before its mirror (DevelopSettings.Turned)
        var turned = (DevelopSettings.Default with { Rotation = _rotation, FlipHorizontal = _flip }).Turned(delta);
        Change(_edit, turned.Rotation, turned.FlipHorizontal, null);
    }

    /// <summary>"Anfang hier" / "Ende hier": the frame shown starts the range, or is its last frame.</summary>
    private void Here(bool start)
    {
        if (_controller.Player is not { Facts: { } facts } player)
        {
            return;
        }

        var duration = Math.Max(1, facts.DurationMs);
        var (from, to) = _edit.Range(duration);
        var frame = facts.FrameRate > 0 ? 1000 / facts.FrameRate : 40;
        var position = player.PositionMs;
        var edit = start
            ? _edit with { TrimStartMs = Math.Clamp(position, 0, Math.Max(0, to - VideoEdit.MinRangeMs)) }
            : _edit with { TrimEndMs = Math.Max(from + VideoEdit.MinRangeMs, (int)Math.Round(position + frame)) is var end && end >= duration ? null : end };
        Change(edit, _rotation, _flip, null);
    }

    /// <summary>"Als Titelbild": the frame shown.</summary>
    private void PosterHere()
    {
        if (_controller.Player is { } player)
        {
            Change(_edit with { PosterTimeMs = player.PositionMs }, _rotation, _flip, null);
        }
    }

    /// <summary>The edit on the screen: the range the player plays, the turn of the view, the sound, the panel, the length, the history and save state.</summary>
    private void ShowEdit()
    {
        _panel.Show(_edit, _rotation, _flip);
        _isShowingMirror = true;
        _mirror.IsChecked = _flip;
        _isShowingMirror = false;
        _undo.IsEnabled = _historyIndex > 0;
        _redo.IsEnabled = _historyIndex < _history.Count - 1;
        var facts = _controller.Player?.Facts ?? _video?.Video;
        _view.SetTurn((facts?.FileQuarters ?? 0) + _rotation, _flip);
        if (_controller.Player is { } player && facts is { DurationMs: > 0 })
        {
            var (start, end) = _edit.Range(facts.DurationMs);
            if ((start, end) != player.Range)
            {
                player.SetRange(start, end);
            }

            player.SetMuted(_edit.Mute || _sessionMuted);
            _transport.ShowNoSound(_edit.Mute && facts.HasAudio ? T("Ton entfernt – unter „Bearbeiten“ wieder einschalten", "Sound removed – turn it back on under “Edit”") : facts.HasAudio ? null : T("Dieses Video hat keinen Ton", "This video has no sound"));
        }

        ShowFacts(facts);
        ShowSaveState();
    }

    private void ShowSaveState()
    {
        _saveText.Text = IsSaving ? T("Wird gespeichert …", "Saving …") : HasUnsaved ? T("Nicht gespeichert", "Not saved") : T("Gespeichert", "Saved");
        _saveChip.IsVisible = LibraryService.CanWrite;
    }

    private void ShowPanel(bool open)
    {
        _isPanelOpen = open;
        _panelToggle.IsChecked = open;
        _side.IsVisible = open && !_isFullScreen;
    }

    /// <summary>
    /// Writes what the view changed – into the library of the video, never another's –, after the save before it; what a save brings back counts only for its
    /// video.
    /// </summary>
    public async Task FlushAsync()
    {
        _saveTimer.Stop();
        while (!_saving.IsCompleted)
        {
            await _saving;
        }

        if (_video is not { } video || !HasUnsaved || !LibraryService.CanWrite || !IsOwnLibrary)
        {
            ShowSaveState();
            return;
        }

        var sent = (_edit, _rotation, _flip);
        var change = new VideoEditChange(_edit, _rotation, _flip, _savedEdit, _savedRotation, _savedFlip);
        var version = _editVersion;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _saving = done.Task;
        ShowSaveState();
        try
        {
            var written = await VideoService.SaveEditAsync(video.Id, change);
            if (version == _editVersion)
            {
                (_savedEdit, _savedRotation, _savedFlip) = sent;

                // the library had more than the view (another computer changed another field meanwhile): shown when the view did not change on
                var library = (written.Edit, ((written.Develop.Rotation % 4) + 4) % 4, written.Develop.FlipHorizontal);
                if (library != sent && (_edit, _rotation, _flip) == sent)
                {
                    (_edit, _rotation, _flip) = (_savedEdit, _savedRotation, _savedFlip) = library;
                    ShowEdit();
                }
            }
        }
        catch (BusinessException exception)
        {
            if (version == _editVersion)
            {
                ShowNote(exception.Message);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Core.Platform.StorageException)
        {
            if (version == _editVersion)
            {
                ShowNote(F("Die Änderung konnte nicht gespeichert werden: {0}", "The change could not be saved: {0}", exception.Message));
            }
        }
        finally
        {
            done.TrySetResult();
            ShowSaveState();
        }
    }

    /// <summary>Another computer (or the grid) changed the library: the edit of the video shown is taken when nothing here waits to be saved.</summary>
    private void OnLibraryChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_video is not { } video || HasUnsaved || IsSaving || !IsOwnLibrary || CatalogService.Find(video.Id) is not { } fresh)
        {
            return;
        }

        if ((fresh.VideoEdit, fresh.VideoRotation, fresh.VideoFlip) != (_edit, _rotation, _flip))
        {
            _video = fresh;
            (_edit, _rotation, _flip) = (_savedEdit, _savedRotation, _savedFlip) = (fresh.VideoEdit, fresh.VideoRotation, fresh.VideoFlip);
            _history.Add((_edit, _rotation, _flip));
            _historyIndex = _history.Count - 1;
            ShowEdit();
        }
    });

    /// <summary>"Standbild speichern": the frame shown into the album as a photo.</summary>
    private async Task SaveStillAsync()
    {
        if (_video is not { } video || _controller.Player is not { } player || !IsOwnLibrary)
        {
            return;
        }

        try
        {
            // the turn and mirror shown – also one the save of the edit has not written yet
            var still = await VideoService.SaveFrameAsync(video.Id, player.PositionMs, _rotation, _flip);
            ShowNote(F("Standbild „{0}“ gespeichert.", "Still “{0}” saved.", still.FileName));
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException or Core.Platform.StorageException
                                              or Core.Video.VideoDecodeException)
        {
            ShowNote(F("Das Standbild konnte nicht gespeichert werden: {0}", "The still could not be saved: {0}", exception.Message));
        }
    }

    /// <summary>"Kopie speichern": the edit as a lossless copy beside the video; the note says where it really starts when a keyframe moved it.</summary>
    private async Task SaveCopyAsync()
    {
        if (_video is not { } video || !IsOwnLibrary)
        {
            return;
        }

        try
        {
            await FlushAsync();
            var (copy, cut) = await VideoService.SaveCopyAsync(video.Id);
            var (start, _) = _edit.Range(_controller.Player?.Facts?.DurationMs ?? video.DurationMs ?? 0);
            ShowNote(cut.StartMs < start - 1
                ? F("Kopie gespeichert. Sie beginnt beim Schlüsselbild bei {0} – genau schneiden kann MatPhoto noch nicht.", "Copy saved. It starts at the keyframe at {0} – MatPhoto cannot cut to the exact frame yet.", Formats.VideoTimeExact(cut.StartMs))
                : F("Kopie „{0}“ gespeichert.", "Copy “{0}” saved.", copy.FileName));
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException or Core.Platform.StorageException
                                              or Core.Video.VideoDecodeException)
        {
            ShowNote(F("Die Kopie konnte nicht gespeichert werden: {0}", "The copy could not be saved: {0}", exception.Message));
        }
    }

    private static Control Separator()
    {
        var line = new Border { Width = 1, Height = 22, Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center };
        line.Use(Border.BackgroundProperty, "Mat.Border");
        return line;
    }
}

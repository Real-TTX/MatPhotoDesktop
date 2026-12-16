using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MatDesktop;
using MatPhoto.Core.Models;

namespace MatPhoto.Controls;

/// <summary>
/// The panel "Bearbeiten" of the video view (the video format's four properties and the turn): Kürzen – the range on a timeline of the whole video with the
/// handles "Anfang des Ausschnitts" and "Ende des Ausschnitts" (sliders: an arrow is a frame, Shift+arrow a second) and the playhead, the fields "Anfang" and
/// "Ende" (<c>m:ss,fff</c>), "Anfang hier (I)", "Ende hier (O)", "Zurücksetzen" –, Drehen und spiegeln, Ton ("Ton entfernen"), Titelbild ("Aktuelles Bild als
/// Titelbild (T)", "Automatisch"), and at its foot where the changes are kept and "Alles zurücksetzen". It only shows and asks: <see cref="Changed"/> tells
/// the page the edit the person made (a handle while it is dragged, with a key to merge the history).
/// </summary>
public sealed class VideoEditPanel : Border
{
    private readonly Slider _start = new() { Minimum = 0, Maximum = 1 };
    private readonly Slider _end = new() { Minimum = 0, Maximum = 1 };
    private readonly Border _playhead = new() { Width = 2, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
    private readonly Border _range = new() { Height = 6, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(3), IsHitTestVisible = false };
    private readonly Panel _track = new() { Height = 14, Margin = new Thickness(0, 2, 0, 2) };
    private readonly TextBox _startText = new() { MinWidth = 96 };
    private readonly TextBox _endText = new() { MinWidth = 96 };
    private readonly ToggleSwitch _mute = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _flip = new() { OnContent = "", OffContent = "" };
    private readonly TextBlock _muteNote = new() { FontSize = MatTokens.Type.FsSm, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Image _poster = new() { Stretch = Stretch.Uniform, MaxHeight = 120, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _posterText = new() { FontSize = MatTokens.Type.FsSm };
    private readonly TextBlock _footer = new() { FontSize = MatTokens.Type.FsSm, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _locked = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly StackPanel _tools = new() { Spacing = 14 };
    private VideoEdit _edit = VideoEdit.Empty;
    private int _rotation;
    private bool _isFlipped;
    private int _durationMs = 1;
    private double _frameMs = 40;
    private bool _isSetting;

    public VideoEditPanel()
    {
        Padding = new Thickness(14, 12, 12, 12);
        AutomationProperties.SetName(_start, T("Anfang des Ausschnitts", "Start of the trim"));
        AutomationProperties.SetName(_end, T("Ende des Ausschnitts", "End of the trim"));
        AutomationProperties.SetName(_startText, T("Anfang", "Start"));
        AutomationProperties.SetName(_endText, T("Ende", "End"));
        AutomationProperties.SetName(_mute, T("Ton entfernen", "Remove sound"));
        AutomationProperties.SetName(_flip, T("Spiegeln", "Flip"));
        _playhead.Use(Border.BackgroundProperty, "Mat.Accent");
        _range.Use(Border.BackgroundProperty, "Mat.AccentSoftStrong");
        var rail = new Border { Height = 6, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(3) }.Use(Border.BackgroundProperty, "Mat.Surface2");
        _track.Children.Add(rail);
        _track.Children.Add(_range);
        _track.Children.Add(_playhead);
        _track.SizeChanged += (_, _) => ShowTrack();
        foreach (var slider in new[] { _start, _end })
        {
            slider.PropertyChanged += (_, e) =>
            {
                if (e.Property == RangeBase.ValueProperty && !_isSetting)
                {
                    OnHandle(slider == _start);
                }
            };
            slider.AddHandler(KeyDownEvent, (_, e) => StepHandle(slider, e), Avalonia.Interactivity.RoutingStrategies.Tunnel);
            slider.AddHandler(PointerReleasedEvent, (_, _) => Released?.Invoke(this, EventArgs.Empty), Avalonia.Interactivity.RoutingStrategies.Tunnel,
                handledEventsToo: true);
        }

        _startText.KeyDown += (_, e) => CommitOnEnter(e, start: true);
        _endText.KeyDown += (_, e) => CommitOnEnter(e, start: false);
        _startText.LostFocus += (_, _) => Commit(start: true);
        _endText.LostFocus += (_, _) => Commit(start: false);
        StartHere = Ui.Button("chevron-right", T("Anfang hier (I)", "Start here (I)"));
        EndHere = Ui.Button("chevron-left", T("Ende hier (O)", "End here (O)"));
        var resetRange = Ui.Button("restore", T("Zurücksetzen", "Reset"));
        StartHere.Click += (_, _) => HereRequested?.Invoke(this, true);
        EndHere.Click += (_, _) => HereRequested?.Invoke(this, false);
        resetRange.Click += (_, _) => Raise(_edit with { TrimStartMs = 0, TrimEndMs = null }, _rotation, _isFlipped);
        AutomationProperties.SetName(resetRange, T("Ausschnitt zurücksetzen", "Reset trim"));

        var turnLeft = Ui.Button("refresh", T("Nach links drehen", "Rotate left"));
        turnLeft.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Ui.TurnIcon(right: false, 16), new TextBlock { Text = T("Links", "Left") } } };
        var turnRight = Ui.Button("refresh", T("Nach rechts drehen", "Rotate right"));
        turnRight.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Ui.TurnIcon(right: true, 16), new TextBlock { Text = T("Rechts", "Right") } } };
        AutomationProperties.SetName(turnLeft, T("Nach links drehen", "Rotate left"));
        AutomationProperties.SetName(turnRight, T("Nach rechts drehen", "Rotate right"));
        turnLeft.Click += (_, _) => TurnRequested?.Invoke(this, -1);
        turnRight.Click += (_, _) => TurnRequested?.Invoke(this, 1);
        _flip.IsCheckedChanged += (_, _) =>
        {
            if (!_isSetting)
            {
                Raise(_edit, _rotation, _flip.IsChecked == true);
            }
        };
        _mute.IsCheckedChanged += (_, _) =>
        {
            if (!_isSetting)
            {
                Raise(_edit with { Mute = _mute.IsChecked == true }, _rotation, _isFlipped);
            }
        };

        PosterHere = Ui.Button("image", T("Aktuelles Bild als Titelbild (T)", "Current frame as poster frame (T)"));
        var automatic = Ui.Button("restore", T("Automatisch", "Automatic"));
        PosterHere.Click += (_, _) => PosterRequested?.Invoke(this, EventArgs.Empty);
        automatic.Click += (_, _) => Raise(_edit with { PosterTimeMs = null }, _rotation, _isFlipped);
        AutomationProperties.SetName(automatic, T("Titelbild automatisch", "Automatic poster frame"));
        var resetAll = Ui.Button("restore", T("Alles zurücksetzen", "Reset all"));
        resetAll.Click += (_, _) => Raise(VideoEdit.Empty, 0, false);

        _muteNote.Themed("MatText.Muted");
        _posterText.Themed("MatText.Muted");
        _footer.Themed("MatText.Muted");
        _tools.Children.Add(Group(T("Kürzen", "Trim"),
            Label(T("Anfang", "Start")), _start, _track, Label(T("Ende", "End")), _end,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Field(T("Anfang", "Start"), _startText), Field(T("Ende", "End"), _endText) } },
            new WrapPanel { Children = { Spaced(StartHere), Spaced(EndHere), Spaced(resetRange) } }));
        _tools.Children.Add(Group(T("Drehen und spiegeln", "Rotate and flip"),
            new WrapPanel { Children = { Spaced(turnLeft), Spaced(turnRight) } },
            Row(T("Spiegeln", "Flip"), _flip)));
        _tools.Children.Add(Group(T("Ton", "Sound"), Row(T("Ton entfernen", "Remove sound"), _mute), _muteNote));
        _tools.Children.Add(Group(T("Titelbild", "Poster frame"), _poster, _posterText, new WrapPanel { Children = { Spaced(PosterHere), Spaced(automatic) } }));
        _tools.Children.Add(_footer);
        _tools.Children.Add(resetAll);
        _locked.Themed("MatText.Muted");
        Child = new ScrollViewer { Content = new StackPanel { Spacing = 12, Children = { _locked, _tools } }, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    public Button StartHere { get; }

    public Button EndHere { get; }

    public Button PosterHere { get; }

    public Slider StartHandle => _start;

    public Slider EndHandle => _end;

    public TextBox StartText => _startText;

    public TextBox EndText => _endText;

    public ToggleSwitch MuteSwitch => _mute;

    public ToggleSwitch FlipSwitch => _flip;

    /// <summary>What the panel says instead of its tools (a library that cannot be changed; null: the tools show).</summary>
    public string? LockedText => _locked.IsVisible ? _locked.Text : null;

    /// <summary>A change: the edit, turn and mirror now, and a key that merges the steps of one drag in the history (null: a step of its own).</summary>
    public event EventHandler<(VideoEdit Edit, int Rotation, bool Flip, string? MergeKey)>? Changed;

    /// <summary>A handle was let go (its change is saved then).</summary>
    public event EventHandler? Released;

    /// <summary>"Anfang hier" (true) or "Ende hier" (false): the page knows the frame shown.</summary>
    public event EventHandler<bool>? HereRequested;

    /// <summary>"Aktuelles Bild als Titelbild".</summary>
    public event EventHandler? PosterRequested;

    /// <summary>A quarter turn to the left (−1) or right (+1).</summary>
    public event EventHandler<int>? TurnRequested;

    /// <summary>The video the panel edits: its length and frame rate, and whether it has sound.</summary>
    public void SetVideo(VideoFacts? facts, string footer)
    {
        _durationMs = Math.Max(1, facts?.DurationMs ?? 1);
        _frameMs = facts?.FrameRate is > 0 and var rate ? 1000 / rate : 40;
        _isSetting = true;
        foreach (var slider in new[] { _start, _end })
        {
            slider.Maximum = _durationMs;
            slider.SmallChange = _frameMs;
            slider.LargeChange = 1000;
        }

        _isSetting = false;
        var hasSound = facts?.HasAudio ?? true;
        _mute.IsEnabled = hasSound;
        _muteNote.Text = hasSound ? "" : T("Dieses Video hat keinen Ton", "This video has no sound");
        _muteNote.IsVisible = !hasSound;
        _footer.Text = footer;
    }

    /// <summary>The library cannot be changed here (<paramref name="why"/>): the tools go, the reason shows; null: the tools show.</summary>
    public void Lock(string? why)
    {
        _locked.Text = why ?? "";
        _locked.IsVisible = why is not null;
        _tools.IsVisible = why is null;
    }

    /// <summary>Shows an edit (a video opened, an undo, another computer's change) without telling it back.</summary>
    public void Show(VideoEdit edit, int rotation, bool flip)
    {
        _edit = edit;
        _rotation = rotation;
        _isFlipped = flip;
        var (start, end) = edit.Range(_durationMs);
        _isSetting = true;
        _start.Value = start;
        _end.Value = Math.Min(end, _durationMs);
        _mute.IsChecked = edit.Mute;
        _flip.IsChecked = flip;
        _isSetting = false;
        _startText.Text = Formats.VideoTimeExact(start);
        _endText.Text = Formats.VideoTimeExact(Math.Min(end, _durationMs));
        _posterText.Text = edit.PosterTimeMs is { } poster ? F("Titelbild bei {0}", "Poster frame at {0}", Formats.VideoTimeExact(poster)) : T("Titelbild: automatisch", "Poster frame: automatic");
        ShowTrack();
    }

    /// <summary>The frame shown (the playhead on the trim timeline).</summary>
    public void ShowPosition(int positionMs)
    {
        _position = positionMs;
        ShowTrack();
    }

    /// <summary>The poster as the tile shows it.</summary>
    public void ShowPoster(Bitmap? poster) => _poster.Source = poster;

    private int _position;

    private void ShowTrack()
    {
        var width = _track.Bounds.Width;
        if (width <= 0)
        {
            return;
        }

        var (start, end) = _edit.Range(_durationMs);
        end = Math.Min(end, _durationMs);
        _range.Margin = new Thickness(width * start / _durationMs, 0, 0, 0);
        _range.Width = Math.Max(2, width * (end - start) / _durationMs);
        _playhead.Margin = new Thickness(Math.Clamp(width * _position / _durationMs, 0, width - 2), 0, 0, 0);
    }

    private int Snap(double ms) => (int)Math.Round(Math.Round(ms / _frameMs) * _frameMs);

    private void OnHandle(bool start)
    {
        var startMs = Snap(_start.Value);
        var endMs = Snap(_end.Value);
        if (start && startMs > endMs - VideoEdit.MinRangeMs)
        {
            startMs = Math.Max(0, endMs - VideoEdit.MinRangeMs);
        }
        else if (!start && endMs < startMs + VideoEdit.MinRangeMs)
        {
            endMs = Math.Min(_durationMs, startMs + VideoEdit.MinRangeMs);
        }

        var edit = _edit with { TrimStartMs = startMs, TrimEndMs = endMs >= _durationMs ? null : endMs };
        Raise(edit, _rotation, _isFlipped, start ? "trim-start" : "trim-end");
    }

    /// <summary>An arrow moves a handle by a frame, Shift+arrow by a second.</summary>
    private void StepHandle(Slider slider, KeyEventArgs e)
    {
        var step = e.Key switch
        {
            Key.Left or Key.Down => -1,
            Key.Right or Key.Up => 1,
            _ => 0,
        };
        if (step == 0)
        {
            return;
        }

        e.Handled = true;
        slider.Value = Math.Clamp(slider.Value + step * (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 1000 : _frameMs), 0, _durationMs);
        Released?.Invoke(this, EventArgs.Empty);
    }

    private void CommitOnEnter(KeyEventArgs e, bool start)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Commit(start);
        }
    }

    /// <summary>A time typed (<c>0:01,200</c>, <c>1,2</c>, <c>1:02:03,5</c>): snapped to a frame and taken; one that cannot be read shows the value again.</summary>
    private void Commit(bool start)
    {
        var box = start ? _startText : _endText;
        if (ParseTime(box.Text) is not { } typed)
        {
            Show(_edit, _rotation, _isFlipped);
            return;
        }

        var (currentStart, currentEnd) = _edit.Range(_durationMs);
        var value = Math.Clamp(Snap(typed), 0, _durationMs);
        var edit = start
            ? _edit with { TrimStartMs = Math.Min(value, currentEnd - VideoEdit.MinRangeMs) }
            : _edit with { TrimEndMs = value >= _durationMs ? null : Math.Max(value, currentStart + VideoEdit.MinRangeMs) };
        if (edit != _edit)
        {
            Raise(edit, _rotation, _isFlipped);
            Released?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            Show(_edit, _rotation, _isFlipped);
        }
    }

    /// <summary>A time as people type it: <c>m:ss,fff</c>, <c>h:mm:ss,fff</c> or seconds (<c>1,2</c>, <c>1.2</c>); null when it is none.</summary>
    internal static int? ParseTime(string? text)
    {
        var parts = (text ?? "").Trim().Replace(',', '.').Split(':');
        if (parts.Length is 0 or > 3 || parts.Any(part => part.Length == 0))
        {
            return null;
        }

        double total = 0;
        for (var index = 0; index < parts.Length; index++)
        {
            if (!double.TryParse(parts[index], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || (index < parts.Length - 1 && parts[index].Contains('.')))
            {
                return null;
            }

            total = total * 60 + value;
        }

        return total > 86_400 ? null : (int)Math.Round(total * 1000);
    }

    private void Raise(VideoEdit edit, int rotation, bool flip, string? mergeKey = null)
    {
        Show(edit, rotation, flip);
        Changed?.Invoke(this, (edit, rotation, flip, mergeKey));
    }

    private static Control Group(string title, params Control[] children)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(Ui.Text(title, "MatText.SectionTitle"));
        foreach (var child in children)
        {
            panel.Children.Add(child);
        }

        return panel;
    }

    private static Control Label(string text) => Ui.Text(text, "MatText.Muted", MatTokens.Type.FsSm);

    private static Control Field(string label, TextBox box) => new StackPanel { Spacing = 2, Children = { Label(label), box } };

    private static Control Row(string label, Control control)
    {
        var row = new DockPanel();
        row.Children.Add(Ui.Docked(control, Dock.Right));
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private static Control Spaced(Control control)
    {
        control.Margin = new Thickness(0, 0, 6, 6);
        return control;
    }
}

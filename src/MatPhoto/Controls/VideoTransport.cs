using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MatDesktop;
using MatPhoto.Core.Video;

namespace MatPhoto.Controls;

/// <summary>
/// The transport bar of the video page: "Abspielen"/"Pause", the time "0:12 / 0:44", the "Zeitleiste" over the range (a frame of the seek strip and its time
/// over it while the pointer hovers), "Einzelbild zurück"/"vor", "Schleife", "Lautstärke", "Ton aus"/"Ton an", "Vollbild". It only shows and asks: the page
/// does what is asked (<see cref="SeekRequested"/> while dragging and when released …).
/// </summary>
public sealed class VideoTransport : Border
{
    private readonly Slider _timeline = new() { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center, MinWidth = 160 };
    private readonly TextBlock _time = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = MatTokens.Type.FsSm, MinWidth = 86, TextAlignment = TextAlignment.Center };
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 1, Value = 1, Width = 90, VerticalAlignment = VerticalAlignment.Center, SmallChange = 0.05, LargeChange = 0.2 };
    private readonly Image _hoverImage = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _hoverTime = new() { FontSize = MatTokens.Type.FsSm, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Popup _hover = new() { Placement = PlacementMode.Top, IsLightDismissEnabled = false };
    private (int Start, int End) _range = (0, 1);
    private bool _isSetting;
    private bool _isDragging;
    private StripSheet? _strip;
    private Bitmap? _stripBitmap;

    public VideoTransport()
    {
        Padding = new Thickness(10, 4);
        PlayButton = Button(new MatIcon { Icon = "play", Size = 18, IsFilled = true }, T("Abspielen (Leertaste)", "Play (Space)"));
        FrameBack = Button(Ui.VideoIcon("video-frame-back"), T("Einzelbild zurück (,)", "Previous frame (,)"));
        FrameForward = Button(Ui.VideoIcon("video-frame-forward"), T("Einzelbild vor (.)", "Next frame (.)"));
        Loop = new ToggleButton { Content = Ui.VideoIcon("video-loop"), Padding = new Thickness(8, 6), MinHeight = 34 }.Themed("MatRibbon.Toggle");
        ToolTip.SetTip(Loop, T("Schleife", "Loop"));
        AutomationProperties.SetName(Loop, T("Schleife", "Loop"));
        Mute = new ToggleButton { Content = Ui.VideoIcon("video-sound"), Padding = new Thickness(8, 6), MinHeight = 34 }.Themed("MatRibbon.Toggle");
        FullScreen = Button(Ui.VideoIcon("video-fullscreen"), T("Vollbild (F11)", "Full screen (F11)"));
        AutomationProperties.SetName(_timeline, T("Zeitleiste", "Timeline"));
        AutomationProperties.SetName(_volume, T("Lautstärke", "Volume"));
        AutomationProperties.SetName(_time, T("Zeit", "Time"));
        ToolTip.SetTip(_volume, T("Lautstärke", "Volume"));

        PlayButton.Click += (_, _) => PlayRequested?.Invoke(this, EventArgs.Empty);
        FrameBack.Click += (_, _) => StepRequested?.Invoke(this, -1);
        FrameForward.Click += (_, _) => StepRequested?.Invoke(this, 1);
        FullScreen.Click += (_, _) => FullScreenRequested?.Invoke(this, EventArgs.Empty);
        Loop.IsCheckedChanged += (_, _) =>
        {
            if (!_isSetting)
            {
                LoopChanged?.Invoke(this, Loop.IsChecked == true);
            }
        };
        Mute.IsCheckedChanged += (_, _) =>
        {
            ShowMute();
            if (!_isSetting)
            {
                MuteChanged?.Invoke(this, Mute.IsChecked == true);
            }
        };
        _volume.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty && !_isSetting)
            {
                VolumeChanged?.Invoke(this, (float)_volume.Value);
            }
        };

        // while dragging: keyframes, only the latest; released: exact
        _timeline.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty && !_isSetting)
            {
                SeekRequested?.Invoke(this, (TimeOf(_timeline.Value), !_isDragging));
            }
        };
        _timeline.AddHandler(PointerPressedEvent, (_, _) => _isDragging = true, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _timeline.AddHandler(PointerReleasedEvent, (_, _) =>
        {
            _isDragging = false;
            SeekRequested?.Invoke(this, (TimeOf(_timeline.Value), true));
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel | Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        _timeline.PointerMoved += (_, e) => ShowHover(e.GetPosition(_timeline).X);
        _timeline.PointerExited += (_, _) => _hover.IsOpen = false;

        var hoverCard = new Border
        {
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = new StackPanel { Spacing = 2, Children = { _hoverImage, _hoverTime } },
        };
        hoverCard.Use(Border.BackgroundProperty, "Mat.Surface");
        hoverCard.Use(Border.BorderBrushProperty, "Mat.Border");
        _hover.Child = hoverCard;
        _hover.PlacementTarget = _timeline;

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { PlayButton, FrameBack, FrameForward, _time } };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { Loop, Mute, _volume, FullScreen } };
        var dock = new DockPanel();
        dock.Children.Add(Ui.Docked(left, Dock.Left));
        dock.Children.Add(Ui.Docked(right, Dock.Right));
        dock.Children.Add(new Panel { Margin = new Thickness(10, 0), Children = { _timeline, _hover } });
        Child = dock;
        ShowMute();
        ShowPlaying(false);
    }

    public Button PlayButton { get; }

    public Button FrameBack { get; }

    public Button FrameForward { get; }

    public ToggleButton Loop { get; }

    public ToggleButton Mute { get; }

    public Button FullScreen { get; }

    public Slider Timeline => _timeline;

    public Slider Volume => _volume;

    public string TimeText => _time.Text ?? "";

    public event EventHandler? PlayRequested;

    public event EventHandler<int>? StepRequested;

    /// <summary>A time asked for, and whether it is to be exact (released) or a keyframe (dragging).</summary>
    public event EventHandler<(int Ms, bool Exact)>? SeekRequested;

    public event EventHandler<bool>? LoopChanged;

    public event EventHandler<bool>? MuteChanged;

    public event EventHandler<float>? VolumeChanged;

    public event EventHandler? FullScreenRequested;

    /// <summary>The range the timeline spans.</summary>
    public void SetRange(int startMs, int endMs) => _range = (startMs, Math.Max(startMs + 1, endMs));

    /// <summary>Shows the time (not while the person drags the timeline).</summary>
    public void ShowPosition(int positionMs)
    {
        var length = _range.End - _range.Start;
        var shown = Math.Clamp(positionMs - _range.Start, 0, length);
        _time.Text = $"{Formats.VideoTime(shown)} / {Formats.VideoTime(length, isLength: true)}";
        AutomationProperties.SetItemStatus(_timeline, F("{0} von {1}", "{0} of {1}", Formats.VideoTime(shown), Formats.VideoTime(length, isLength: true)));
        if (_isDragging)
        {
            return;
        }

        _isSetting = true;
        _timeline.Value = length <= 0 ? 0 : shown / (double)length;
        _isSetting = false;
    }

    public void ShowPlaying(bool playing)
    {
        PlayButton.Content = new MatIcon { Icon = playing ? "pause" : "play", Size = 18, IsFilled = true };
        var text = playing ? T("Pause (Leertaste)", "Pause (Space)") : T("Abspielen (Leertaste)", "Play (Space)");
        ToolTip.SetTip(PlayButton, text);
        AutomationProperties.SetName(PlayButton, playing ? T("Pause", "Pause") : T("Abspielen", "Play"));
    }

    public void ShowLoop(bool loop)
    {
        _isSetting = true;
        Loop.IsChecked = loop;
        _isSetting = false;
    }

    public void ShowMuted(bool muted)
    {
        _isSetting = true;
        Mute.IsChecked = muted;
        _isSetting = false;
        ShowMute();
    }

    public void ShowVolume(float volume)
    {
        _isSetting = true;
        _volume.Value = volume;
        _isSetting = false;
    }

    /// <summary>The video's sound cannot be heard: the edit removed it (<paramref name="why"/>) or it has none.</summary>
    public void ShowNoSound(string? why)
    {
        Mute.IsEnabled = _volume.IsEnabled = why is null;
        if (why is not null)
        {
            ToolTip.SetTip(Mute, why);
            Mute.Content = Ui.VideoIcon("video-mute");
        }
        else
        {
            ShowMute();
        }
    }

    /// <summary>The seek strip of the video (a frame over the timeline while the pointer is on it).</summary>
    /// <remarks>The transport takes the strip: its sheet is disposed once it is a bitmap here, the bitmap before it too.</remarks>
    public void ShowStrip(StripSheet? strip)
    {
        _strip = strip;
        _hover.IsOpen = false;
        _hoverImage.Source = null;
        _stripBitmap?.Dispose();
        _stripBitmap = null;
        if (strip is null)
        {
            return;
        }

        // the engine's sheet is BGRA, the bitmap of Avalonia is made from RGBA
        using (strip)
        using (var rgba = strip.Sheet.Copy(SkiaSharp.SKColorType.Rgba8888))
        {
            _stripBitmap = PhotoImages.ToBitmap(rgba);
        }
    }

    private void ShowMute()
    {
        var muted = Mute.IsChecked == true;
        Mute.Content = Ui.VideoIcon(muted ? "video-mute" : "video-sound");
        var text = muted ? T("Ton an (M)", "Sound on (M)") : T("Ton aus (M)", "Sound off (M)");
        ToolTip.SetTip(Mute, text);
        AutomationProperties.SetName(Mute, muted ? T("Ton an", "Sound on") : T("Ton aus", "Sound off"));
    }

    private int TimeOf(double fraction) => _range.Start + (int)Math.Round(Math.Clamp(fraction, 0, 1) * (_range.End - _range.Start));

    private void ShowHover(double x)
    {
        if (_timeline.Bounds.Width <= 0)
        {
            return;
        }

        var fraction = Math.Clamp(x / _timeline.Bounds.Width, 0, 1);
        var time = TimeOf(fraction);
        _hoverTime.Text = Formats.VideoTime(time - _range.Start);
        if (_strip is { Count: > 0 } strip && _stripBitmap is { } sheet)
        {
            var index = 0;
            for (var tile = 0; tile < strip.Count; tile++)
            {
                if (Math.Abs(strip.TimesMs[tile] - time) < Math.Abs(strip.TimesMs[index] - time))
                {
                    index = tile;
                }
            }

            _hoverImage.Source = new CroppedBitmap(sheet, new PixelRect(index % strip.Columns * strip.TileWidth, index / strip.Columns * strip.TileHeight, strip.TileWidth, strip.TileHeight));
            _hoverImage.Width = strip.TileWidth;
            _hoverImage.Height = strip.TileHeight;
            _hoverImage.IsVisible = true;
        }
        else
        {
            _hoverImage.IsVisible = false;
        }

        _hover.HorizontalOffset = x - _timeline.Bounds.Width / 2;
        _hover.IsOpen = true;
    }

    private static Button Button(Control icon, string tip)
    {
        var button = new Button { Content = icon, Padding = new Thickness(8, 6) }.Themed("MatButton.Ghost");
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip.Split(" (")[0]);
        return button;
    }
}

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;
using MatPhoto.Core.Video.Playback;

namespace MatPhoto.Pages;

/// <summary>
/// The video view (beside the photo view, built like it): the video as large as the window allows – its poster at once, then the first frame of its range –, a
/// slim bar above (back, the items before and after, the name), the transport bar below the picture, the marks and the facts at the foot and the filmstrip of
/// the view (photos and videos; a photo opens the photo view in this place). Click = play/pause, double-click or F11 = Vollbild, Esc ends Vollbild first.
/// Keys: Space/K play/pause, J/L −5/+5 s, , . a frame back/on, Home/End the start/end of the range, M Ton aus, ← → the item before/after, F "Nur das Video",
/// 0–5, P, X, U, 6–9 the marks; the panel "Bearbeiten" (E, VideoPage.Edit.cs): I/O Anfang/Ende hier, T Titelbild, Strg/⌘+← → turn, Strg/⌘+Z/Y undo/redo.
/// When the engine is missing or cannot read the video, the page says so and offers the system's player.
/// </summary>
public sealed partial class VideoPage : UserControl
{
    private readonly VideoView _view = new();
    private readonly VideoController _controller;
    private readonly VideoTransport _transport = new();
    private readonly TextBlock _name = new() { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
    private readonly TextBlock _detail = new() { FontSize = MatTokens.Type.FsSm, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
    private readonly TextBlock _facts = new() { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _length = new() { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center };
    private readonly RatingStars _rating = new(16);
    private readonly FlagButtons _flag = new();
    private readonly LabelPicker _label = new();
    private readonly Button _previous = IconButton(new MatIcon { Icon = "chevron-left", Size = 18 }, T("Vorheriges (←)", "Previous (←)"));
    private readonly Button _next = IconButton(new MatIcon { Icon = "chevron-right", Size = 18 }, T("Nächstes (→)", "Next (→)"));
    private readonly ToggleButton _filmstripToggle = new() { Content = new MatIcon { Icon = "footer", Size = 18 }, Padding = new Thickness(8, 6), MinHeight = 34 };
    private readonly ListBox _filmstrip = new() { Height = 78 };
    private readonly Border _filmstripHost = new() { Margin = new Thickness(12, 0, 12, 10) };
    private readonly DockPanel _top = new() { Margin = new Thickness(10, 8, 12, 8) };
    private readonly DockPanel _bottom = new() { Margin = new Thickness(14, 6, 12, 6) };
    private readonly Border _stageFrame = new() { Margin = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(10), ClipToBounds = true };
    private readonly StackPanel _message = new() { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 520, IsVisible = false };
    private readonly TextBlock _messageText = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly StackPanel _messageButtons = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _status = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
    private readonly Border _note = new() { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(16, 14, 16, 0), Padding = new Thickness(14, 8), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
    private readonly TextBlock _noteText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _soundOnly = new() { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private static bool _isFilmstripOpen = true;
    private static bool _sessionMuted;
    private static float _sessionVolume = 1;
    private IReadOnlyList<PhotoRecord> _items = [];
    private PhotoRecord? _video;
    private Guid? _videoLibrary;
    private MainWindow? _main;
    private bool _isSelecting;
    private bool _isFullScreen;
    private WindowState _stateBeforeFullScreen;
    private int _loadVersion;

    /// <summary>The player of MatPhoto's rendition was tried for the video shown.</summary>
    private bool _triedRendition;

    /// <summary>Cancels what the video shown started (the opening of its player, its strip, its poster): another video, leaving the page.</summary>
    private CancellationTokenSource _loading = new();

    /// <summary>A single click waits this long for a second one: a double click goes to full screen without playing first.</summary>
    private readonly DispatcherTimer _clickTimer = new() { Interval = TimeSpan.FromMilliseconds(280) };

    /// <summary>The range the strip of the timeline was made for.</summary>
    private (int Start, int End) _stripRange;

    public VideoPage()
    {
        _controller = new VideoController(_view);
        this.Use(BackgroundProperty, "Mat.Surface");
        _detail.Themed("MatText.Muted");
        _facts.Themed("MatText.Muted");
        _length.Themed("MatText.Muted");
        _status.Themed("MatText.Muted");
        Content = BuildLayout();
        Focusable = true;

        _controller.Changed += (_, _) => ShowState();
        _transport.PlayRequested += (_, _) => TogglePlay();
        _transport.StepRequested += (_, frames) => _controller.Player?.Step(frames);
        _transport.SeekRequested += (_, seek) => _controller.Player?.Seek(seek.Ms, seek.Exact);
        _transport.LoopChanged += (_, loop) => _controller.Player?.SetLoop(loop);
        _transport.MuteChanged += (_, muted) => SetMuted(muted);
        _transport.VolumeChanged += (_, volume) =>
        {
            _sessionVolume = volume;
            _controller.Player?.SetVolume(volume);
        };
        _transport.FullScreenRequested += (_, _) => ToggleFullScreen();
        _rating.Changed += (_, rating) => _ = MarkAsync(ids => CatalogService.SetRatingAsync(ids, rating));
        _flag.Changed += (_, flag) => _ = MarkAsync(ids => CatalogService.SetFlagAsync(ids, flag));
        _label.Changed += (_, label) => _ = MarkAsync(ids => CatalogService.SetLabelAsync(ids, label));
        _clickTimer.Tick += (_, _) =>
        {
            _clickTimer.Stop();
            TogglePlay();
        };
        _view.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(_view).Properties.IsLeftButtonPressed)
            {
                return;
            }

            // one click plays or pauses once it is clear it is not the first of two; two go to full screen and leave the playing as it was
            if (e.ClickCount >= 2)
            {
                _clickTimer.Stop();
                ToggleFullScreen();
            }
            else
            {
                _clickTimer.Stop();
                _clickTimer.Start();
            }
        };
        _view.SizeChanged += (_, _) => _controller.ViewResized(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        Ui.WhileShown(this, () => LibraryService.Changed += OnLibraryChanged, () => LibraryService.Changed -= OnLibraryChanged, () => { });
        AddHandler(KeyDownEvent, OnKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AttachedToVisualTree += (_, _) =>
        {
            _main = Ui.MainOf(this);
            _main?.SetPhotoOnly(!_isFilmstripOpen);
            if (_main is not null)
            {
                _main.PropertyChanged += OnWindowProperty;
            }

            // back from a page pushed over this one (a form): the video shown is opened again
            Dispatcher.UIThread.Post(() =>
            {
                if (_video is { } video && _controller.Player is null && Opening.IsCompleted && Message is null && IsOwnLibrary
                    && TopLevel.GetTopLevel(this) is not null)
                {
                    Opening = ShowVideoAsync(CatalogService.Find(video.Id) ?? video);
                }
            });
        };
        DetachedFromVisualTree += (_, _) =>
        {
            LeaveFullScreen();
            _clickTimer.Stop();
            if (_main is not null)
            {
                _main.PropertyChanged -= OnWindowProperty;
            }

            _main?.SetPhotoOnly(false);
            _main = null;
            Leave();
        };
        ShowFilmstrip(_isFilmstripOpen);
    }

    public PhotoRecord? Video => _video;

    /// <summary>The session's sound as it starts (tests: one test's volume is not the next one's).</summary>
    internal static void ResetSessionForTests()
    {
        _sessionMuted = false;
        _sessionVolume = 1;
        _isFilmstripOpen = true;
        _isPanelOpen = false;
    }

    internal VideoView View => _view;

    internal VideoTransport Transport => _transport;

    internal IVideoPlayer? Player => _controller.Player;

    internal ListBox Filmstrip => _filmstrip;

    /// <summary>What the stage says instead of the video (null: nothing).</summary>
    internal string? Message => _message.IsVisible ? _messageText.Text : null;

    /// <summary>The buttons of that message ("Mit dem Player des Systems öffnen", "Erneut versuchen").</summary>
    internal IReadOnlyList<Button> MessageButtons => _messageButtons.Children.OfType<Button>().ToList();

    /// <summary>The note over the video ("Kein Audiogerät …"; null: none).</summary>
    internal string? Note => _note.IsVisible ? _noteText.Text : null;

    internal string Facts => _facts.Text ?? "";

    internal string Length => _length.Text ?? "";

    internal bool IsFullScreen => _isFullScreen;

    /// <summary>The last opening of a video (tests wait for it).</summary>
    internal Task Opening { get; private set; } = Task.CompletedTask;

    /// <summary>Opens a video of the view; the filmstrip shows the view (photos and videos).</summary>
    public void Load(long videoId, IReadOnlyList<PhotoRecord> items)
    {
        _items = items;
        _isSelecting = true;
        _filmstrip.ItemsSource = items;
        _isSelecting = false;
        if ((items.FirstOrDefault(each => each.Id == videoId) ?? CatalogService.Find(videoId)) is { } video)
        {
            Opening = ShowVideoAsync(video);
        }

        Dispatcher.UIThread.Post(() => Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>Says over the video what the window did meanwhile (an album dragged in the menu).</summary>
    internal void ShowMessage(string message, InfoSeverity severity) => ShowNote(message);

    /// <summary>The page is left for another library: the player stops and what the view changed is written into the library before it closes.</summary>
    public async Task LeaveAsync()
    {
        Leave();
        await FlushAsync();
    }

    /// <summary>The page is left (another page, another library, the window): the player stops.</summary>
    public void Leave()
    {
        _loadVersion++;
        _loading.Cancel();
        _controller.Close();

        // what the view changed is written – into the library of the video
        _ = FlushAsync();
    }

    /// <summary>The window went to the tray (or was hidden otherwise): the video pauses.</summary>
    private void OnWindowProperty(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty && e.NewValue is false && _controller.Player is { State: PlayerState.Playing } player)
        {
            player.Pause();
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- layout

    private Control BuildLayout()
    {
        var back = IconButton(new MatIcon { Icon = "back", Size = 18 }, T("Zurück zum Raster (Esc)", "Back to the grid (Esc)"));
        back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _previous.Click += (_, _) => Step(-1);
        _next.Click += (_, _) => Step(1);
        _filmstripToggle.Themed("MatRibbon.Toggle");
        ToolTip.SetTip(_filmstripToggle, T("Filmstreifen zeigen oder ausblenden", "Show or hide the filmstrip"));
        AutomationProperties.SetName(_filmstripToggle, T("Filmstreifen", "Filmstrip"));
        _filmstripToggle.IsCheckedChanged += (_, _) => ShowFilmstrip(_filmstripToggle.IsChecked == true);

        _top.Children.Add(Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { back, _previous, _next } }, Dock.Left));
        _top.Children.Add(Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { BuildEditing(), _filmstripToggle } }, Dock.Right));
        _top.Children.Add(new StackPanel { Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Children = { _name, _detail } });

        // the stage: the video with what the page says over it
        _stageFrame.Use(Border.BackgroundProperty, "Mat.Bg2");
        _messageText.Themed("MatText.Muted");
        _message.Children.Add(new MatIcon { Icon = "play", Size = 40, HorizontalAlignment = HorizontalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextFaint"));
        _message.Children.Add(_messageText);
        _message.Children.Add(_messageButtons);
        _note.Use(Border.BackgroundProperty, "Mat.Surface");
        _note.Use(Border.BorderBrushProperty, "Mat.Border");
        _note.Child = _noteText;
        _soundOnly.Child = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Ui.VideoIcon("video-sound", 56).Use(MatIcon.ForegroundProperty, "Mat.TextMuted"),
                new TextBlock { Text = T("Nur Ton", "Sound only"), HorizontalAlignment = HorizontalAlignment.Center }.Themed("MatText.Muted"),
            },
        };
        _stageFrame.Child = new Panel { Children = { _view, _soundOnly, _status, _message, _note } };
        AutomationProperties.SetName(_stageFrame, "Video");

        // below the picture: the transport bar, then the marks and the facts
        _bottom.Children.Add(Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, VerticalAlignment = VerticalAlignment.Center, Children = { _facts, _length } }, Dock.Right));
        _bottom.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, VerticalAlignment = VerticalAlignment.Center, Children = { _rating, _flag, _label } });

        _filmstrip.Themed("MatList");
        _filmstrip.ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Horizontal });
        _filmstrip.ItemTemplate = new FuncDataTemplate<PhotoRecord>((photo, _) => photo is null ? new Panel() : new FilmstripTile(photo), supportsRecycling: false);
        ScrollViewer.SetHorizontalScrollBarVisibility(_filmstrip, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(_filmstrip, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(_filmstrip, T("Filmstreifen", "Filmstrip"));
        _filmstrip.SelectionChanged += (_, _) =>
        {
            if (!_isSelecting && _filmstrip.SelectedItem is PhotoRecord item && item.Id != _video?.Id && IsOwnLibrary)
            {
                Open(item);
            }
        };
        _filmstripHost.Child = _filmstrip;

        var left = new DockPanel();
        left.Children.Add(Ui.Docked(_filmstripHost, Dock.Bottom));
        left.Children.Add(Ui.Docked(_bottom, Dock.Bottom));
        left.Children.Add(Ui.Docked(_transport, Dock.Bottom));
        left.Children.Add(_stageFrame);
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        body.Children.Add(left);
        body.Children.Add(Ui.Cell(_side, 0, 1));
        var page = new DockPanel();
        page.Children.Add(Ui.Docked(_top, Dock.Top));
        page.Children.Add(body);
        return page;
    }

    private bool IsOwnLibrary => _videoLibrary is not null && LibraryService.Current?.Id == _videoLibrary;

    // ---------------------------------------------------------------------------------------------------------------- a video

    private async Task ShowVideoAsync(PhotoRecord video)
    {
        var load = ++_loadVersion;
        await _loading.CancelAsync();
        _loading.Dispose();
        _loading = new CancellationTokenSource();
        var cancel = _loading.Token;
        _controller.Close();

        // what was changed on the video before is written first – into its library
        await FlushAsync();
        if (load != _loadVersion)
        {
            return;
        }

        _video = video;
        _videoLibrary = LibraryService.Current?.Id;
        _stripRange = default;
        _view.Clear();
        LoadEdit(video);
        _soundOnly.IsVisible = false;
        _note.IsVisible = false;
        HideMessage();
        _name.Text = video.FileName;
        _detail.Text = $"{video.TakenDate.ToString("g", Formats.Culture)} · {video.AlbumPath}";
        ShowMarks();
        ShowFacts(video.Video);
        _isSelecting = true;
        _filmstrip.SelectedItem = _items.FirstOrDefault(each => each.Id == video.Id);
        if (_filmstrip.SelectedItem is not null)
        {
            _filmstrip.ScrollIntoView(_filmstrip.SelectedItem);
        }

        _isSelecting = false;
        _transport.ShowLoop(false);
        _transport.ShowMuted(_sessionMuted);
        _transport.ShowVolume(_sessionVolume);
        _transport.ShowNoSound(null);
        _transport.ShowStrip(null);
        _transport.SetRange(0, video.ShownDurationMs ?? 1);
        _transport.ShowPosition(0);
        _transport.IsEnabled = false;

        if (!VideoService.IsAvailable)
        {
            ShowMessage(F("Die Videowiedergabe ist auf diesem Computer nicht verfügbar ({0}).", "Video playback is not available on this computer ({0}).", VideoService.UnavailableReason), SystemPlayerButton());
            return;
        }

        if (VideoService.HasCrashed(video))
        {
            var retry = Ui.Button("refresh", T("Erneut versuchen", "Try again"));
            retry.Click += (_, _) =>
            {
                VideoService.Retry(video.Id);
                Opening = ShowVideoAsync(CatalogService.Find(video.Id) ?? video);
            };
            ShowMessage(T("MatPhoto wurde beim Lesen dieses Videos beendet.", "MatPhoto quit while reading this video."), retry, SystemPlayerButton());
            return;
        }

        // the poster at once (the tile's, larger), then the first frame of the range
        _status.Text = T("Lädt …", "Loading …");
        _status.IsVisible = true;
        _view.ShowPoster(PhotoImages.Cached(video));
        _triedRendition = false;
        await OpenPlayerAsync(video, load, cancel, rendition: false);
    }

    /// <summary>
    /// Opens the player of the video shown – of its original, or of MatPhoto's rendition (<c>play</c>) after the engine could not play the original – and the
    /// larger poster meanwhile.
    /// </summary>
    private async Task OpenPlayerAsync(PhotoRecord video, int load, CancellationToken cancel, bool rendition)
    {
        var progress = new Progress<WorkProgress>(step =>
        {
            if (load == _loadVersion && step.Total > 0)
            {
                _status.Text = F("Video wird geladen … {0}", "Loading video … {0}", Formats.Percent(step.Done / (double)step.Total));
            }
        });
        try
        {
            var poster = rendition ? Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(null) : PhotoImages.PreviewAsync(video, cancel);
            await _controller.OpenAsync(video, progress, cancel, rendition);
            if (load != _loadVersion)
            {
                return;
            }

            ShowState();
            var large = await poster;
            if (large is not null && load == _loadVersion && !_view.ShowsFrame)
            {
                _view.ShowPoster(large, owned: true);
            }
            else
            {
                large?.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            // another video, or the page was left
        }
        catch (BusinessException exception)
        {
            if (load == _loadVersion)
            {
                ShowMessage(exception.Message, SystemPlayerButton());
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Core.Platform.StorageException)
        {
            if (load == _loadVersion)
            {
                ShowMessage(F("Das Video kann nicht gelesen werden: {0}", "The video cannot be read: {0}", exception.Message), SystemPlayerButton());
            }
        }
    }

    /// <summary>What the player says, on the page: the state, the time, the facts, a failure.</summary>
    private void ShowState()
    {
        if (_controller.Player is not { } player || _video is not { } video)
        {
            return;
        }

        switch (player.State)
        {
            case PlayerState.Opening:
                return;
            case PlayerState.Failed when !_triedRendition && VideoService.HasRendition:
                // the engine cannot play the original: MatPhoto's rendition of it
                _triedRendition = true;
                Opening = OpenPlayerAsync(video, _loadVersion, _loading.Token, rendition: true);
                return;
            case PlayerState.Failed:
                _status.IsVisible = false;
                _transport.IsEnabled = false;
                ShowMessage(player.Error ?? T("MatPhoto kann dieses Video nicht abspielen.", "MatPhoto cannot play this video."), SystemPlayerButton());
                return;
        }

        if (_transport.IsEnabled == false)
        {
            // opened: the facts of the file, the range, the strip
            _status.IsVisible = false;
            _transport.IsEnabled = true;
            var facts = player.Facts;
            ShowEditFacts(facts);
            ShowEdit();
            _controller.ViewResized(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
            _soundOnly.IsVisible = facts is { HasVideo: false };
            player.SetVolume(_sessionVolume);
            if (facts is { HasAudio: true } && !_edit.Mute && player.NoAudioDevice)
            {
                ShowNote(T("Kein Audiogerät – das Video läuft ohne Ton.", "No audio device – the video plays without sound."));
            }
        }

        // the strip of the timeline follows the range (not while a handle is dragged)
        if (player.Range != _stripRange && _mergeKey is null && player.Range.EndMs < int.MaxValue)
        {
            _stripRange = player.Range;
            _ = ShowStripAsync(video, player.Range.StartMs, player.Range.EndMs, _loading.Token);
        }

        _panel.ShowPosition(player.PositionMs);
        var (start, end) = player.Range;
        _transport.SetRange(start, end);
        _transport.ShowPosition(player.PositionMs);
        _transport.ShowPlaying(player.State == PlayerState.Playing);
        _transport.ShowLoop(player.IsLooping);
    }

    private async Task ShowStripAsync(PhotoRecord video, int startMs, int endMs, CancellationToken cancellationToken)
    {
        try
        {
            var strip = await VideoService.StripAsync(video, startMs, endMs, cancellationToken);
            if (_video?.Id == video.Id && !cancellationToken.IsCancellationRequested)
            {
                _transport.ShowStrip(strip);
            }
            else
            {
                strip?.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            // another video, or the page was left
        }
    }

    private void ShowFacts(VideoFacts? facts)
    {
        if (facts is null || facts.Failed)
        {
            _facts.Text = "";
            _length.Text = "";
            return;
        }

        var parts = new List<string>();
        if (facts.HasVideo)
        {
            parts.Add($"{facts.Width} × {facts.Height}");
            parts.Add(FfmpegVideoPlayer.CodecName(facts.VideoCodec!));
        }

        if (facts.HasAudio)
        {
            parts.Add(FfmpegVideoPlayer.CodecName(facts.AudioCodec!));
        }

        if (facts.FrameRate > 0)
        {
            parts.Add($"{facts.FrameRate.ToString("0.##", Formats.Culture)} fps");
        }

        _facts.Text = string.Join(" · ", parts);
        var (start, end) = (_video?.VideoEdit ?? VideoEdit.Empty).Range(facts.DurationMs);
        var shown = Formats.VideoTime(end - start, isLength: true);
        _length.Text = end - start < facts.DurationMs ? F("Länge {0} (gekürzt, Original {1})", "Length {0} (trimmed, original {1})", shown, Formats.VideoTime(facts.DurationMs, isLength: true)) : F("Länge {0}", "Length {0}", shown);
    }

    private void ShowMarks()
    {
        if (_video is null)
        {
            return;
        }

        _rating.Rating = _video.Marks.Rating;
        _flag.Flag = _video.Marks.Flag;
        _label.Label = _video.Marks.Label;
        _rating.IsEnabled = _flag.IsEnabled = _label.IsEnabled = LibraryService.CanWrite;
    }

    private async Task MarkAsync(Func<IReadOnlyCollection<long>, Task> change)
    {
        if (_video is not { } video || !LibraryService.CanWrite || !IsOwnLibrary)
        {
            return;
        }

        try
        {
            await change([video.Id]);
            if (_video?.Id == video.Id)
            {
                _video = CatalogService.Find(video.Id) ?? video;
                ShowMarks();
            }
        }
        catch (BusinessException exception)
        {
            ShowNote(exception.Message);
        }
    }

    private void ShowMessage(string text, params Button[] buttons)
    {
        _status.IsVisible = false;
        _messageText.Text = text;
        _messageButtons.Children.Clear();
        foreach (var button in buttons)
        {
            _messageButtons.Children.Add(button);
        }

        _message.IsVisible = true;
    }

    private void HideMessage()
    {
        _message.IsVisible = false;
        _messageButtons.Children.Clear();
    }

    private void ShowNote(string text)
    {
        _noteText.Text = text;
        _note.IsVisible = true;
    }

    /// <summary>"Mit dem Player des Systems öffnen": the file (a MatPhoto library: its original downloaded) in the program the system plays videos with.</summary>
    private Button SystemPlayerButton()
    {
        var button = Ui.Button("external", T("Mit dem Player des Systems öffnen", "Open in the system player"));
        button.Click += async (_, _) =>
        {
            if (_video is not { } video || !IsOwnLibrary)
            {
                return;
            }

            try
            {
                Ui.OpenExternal(await VideoService.SystemPlayerFileAsync(video));
            }
            catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException or Core.Platform.StorageException)
            {
                ShowNote(exception.Message);
            }
        };
        return button;
    }

    // ---------------------------------------------------------------------------------------------------------------- play, step, full screen

    private void TogglePlay()
    {
        if (_controller.Player is not { State: not (PlayerState.Opening or PlayerState.Failed) } player)
        {
            return;
        }

        if (player.State == PlayerState.Playing)
        {
            player.Pause();
        }
        else
        {
            player.Play();
        }
    }

    private void SetMuted(bool muted)
    {
        _sessionMuted = muted;
        _controller.Player?.SetMuted(muted || _edit.Mute);
        _transport.ShowMuted(muted);
    }

    private void SeekBy(int milliseconds)
    {
        if (_controller.Player is { State: not (PlayerState.Opening or PlayerState.Failed) } player)
        {
            var (start, end) = player.Range;
            player.Seek(Math.Clamp(player.PositionMs + milliseconds, start, Math.Max(start, end - 1)));
        }
    }

    private void ToggleFullScreen()
    {
        if (_isFullScreen)
        {
            LeaveFullScreen();
            return;
        }

        if (Ui.MainOf(this) is not { } main)
        {
            return;
        }

        _isFullScreen = true;
        _stateBeforeFullScreen = main.WindowState;
        main.WindowState = WindowState.FullScreen;
        main.SetPhotoOnly(true);
        _top.IsVisible = _bottom.IsVisible = _filmstripHost.IsVisible = _side.IsVisible = false;
        _stageFrame.Margin = new Thickness(0);
        _stageFrame.CornerRadius = new CornerRadius(0);
    }

    private void LeaveFullScreen()
    {
        if (!_isFullScreen)
        {
            return;
        }

        _isFullScreen = false;
        var main = _main ?? Ui.MainOf(this);
        if (main is not null)
        {
            main.WindowState = _stateBeforeFullScreen;
            main.SetPhotoOnly(!_isFilmstripOpen);
        }

        _top.IsVisible = _bottom.IsVisible = true;
        _filmstripHost.IsVisible = _isFilmstripOpen;
        _side.IsVisible = _isPanelOpen;
        _stageFrame.Margin = new Thickness(12, 0, 12, 0);
        _stageFrame.CornerRadius = new CornerRadius(10);
    }

    private void ShowFilmstrip(bool open)
    {
        _isFilmstripOpen = open;
        _filmstripHost.IsVisible = open && !_isFullScreen;
        _filmstripToggle.IsChecked = open;
        _main?.SetPhotoOnly(!open);
    }

    /// <summary>The item before or after in the view: a video here, a photo in the photo view in this place.</summary>
    private void Step(int delta)
    {
        if (_video is null || _items.Count == 0 || !IsOwnLibrary)
        {
            return;
        }

        var index = _items.ToList().FindIndex(each => each.Id == _video.Id);
        var next = Math.Clamp(index + delta, 0, _items.Count - 1);
        if (next != index)
        {
            Open(_items[next]);
        }
    }

    private void Open(PhotoRecord item)
    {
        if (item.Kind == MediaKind.Video)
        {
            Opening = ShowVideoAsync(item);
            return;
        }

        // a photo: the photo view takes this place (the same list, the same filmstrip)
        Leave();
        Ui.MainOf(this)?.ShowItem(item.Id, _items, replace: true);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox || e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            return;
        }

        // a focused slider (the timeline, the volume) or button keeps its own keys: the arrows move it, Space and Enter press it
        if (e.Source is RangeBase or Button or ToggleButton && e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Space or Key.Enter or Key.Home or Key.End
                or Key.PageUp or Key.PageDown)
        {
            return;
        }

        var command = e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier);
        if (command)
        {
            var handled = true;
            switch (e.Key)
            {
                case Key.Z:
                    Undo(-1);
                    break;
                case Key.Y:
                    Undo(1);
                    break;
                case Key.Left when _turnLeft.IsEnabled:
                    Turn(-1);
                    break;
                case Key.Right when _turnRight.IsEnabled:
                    Turn(1);
                    break;
                default:
                    handled = false;
                    break;
            }

            e.Handled = handled;
            return;
        }

        var player = _controller.Player;
        switch (e.Key)
        {
            case Key.Space or Key.K:
                TogglePlay();
                break;
            case Key.J:
                SeekBy(-5000);
                break;
            case Key.L:
                SeekBy(5000);
                break;
            case Key.OemComma:
                player?.Step(-1);
                break;
            case Key.OemPeriod:
                player?.Step(1);
                break;
            case Key.Home:
                player?.Seek(player.Range.StartMs);
                break;
            case Key.End:
                if (player is not null)
                {
                    player.Seek(Math.Max(player.Range.StartMs, player.Range.EndMs - 1));
                }

                break;
            case Key.M:
                SetMuted(!_sessionMuted);
                break;
            case Key.Left:
                Step(-1);
                break;
            case Key.Right:
                Step(1);
                break;
            case Key.F11:
                ToggleFullScreen();
                break;
            case Key.Escape when _isFullScreen:
                LeaveFullScreen();
                break;
            case Key.F:
                ShowFilmstrip(!_isFilmstripOpen);
                break;
            case Key.E:
                ShowPanel(!_isPanelOpen);
                break;
            case Key.I when _posterButton.IsEnabled:
                Here(start: true);
                break;
            case Key.O when _posterButton.IsEnabled:
                Here(start: false);
                break;
            case Key.T when _posterButton.IsEnabled:
                PosterHere();
                break;
            default:
                Func<IReadOnlyCollection<long>, Task>? change = e.Key switch
                {
                    >= Key.D0 and <= Key.D5 => ids => CatalogService.SetRatingAsync(ids, e.Key - Key.D0),
                    Key.D6 => ids => CatalogService.SetLabelAsync(ids, ColorLabel.Red),
                    Key.D7 => ids => CatalogService.SetLabelAsync(ids, ColorLabel.Yellow),
                    Key.D8 => ids => CatalogService.SetLabelAsync(ids, ColorLabel.Green),
                    Key.D9 => ids => CatalogService.SetLabelAsync(ids, ColorLabel.Blue),
                    Key.P => ids => CatalogService.SetFlagAsync(ids, PhotoFlag.Pick),
                    Key.X => ids => CatalogService.SetFlagAsync(ids, PhotoFlag.Reject),
                    Key.U => ids => CatalogService.SetFlagAsync(ids, PhotoFlag.None),
                    _ => null,
                };
                if (change is null)
                {
                    return;
                }

                _ = MarkAsync(change);
                break;
        }

        e.Handled = true;
    }

    private static Button IconButton(Control icon, string tip)
    {
        var button = new Button { Content = icon, Padding = new Thickness(8, 6) }.Themed("MatButton.Ghost");
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip.Split(" (")[0]);
        return button;
    }
}

/// <summary>A photo or a video in the filmstrip of the photo and the video view: its thumbnail, a video with a play badge.</summary>
internal sealed class FilmstripTile : Border
{
    private readonly PhotoRecord _photo;
    private readonly Image _image = new() { Stretch = Stretch.UniformToFill };
    private CancellationTokenSource? _loading;

    public FilmstripTile(PhotoRecord photo)
    {
        _photo = photo;
        Width = 64;
        Height = 64;
        CornerRadius = new CornerRadius(6);
        ClipToBounds = true;
        var panel = new Panel { Children = { _image } };
        if (photo.Kind == MediaKind.Video)
        {
            panel.Children.Add(new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)),
                Child = new MatIcon { Icon = "play", Size = 11, IsFilled = true, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) },
            });
        }

        Child = panel;
        this.Use(BackgroundProperty, "Mat.Surface2");
        AutomationProperties.SetName(this, photo.FileName);
        ToolTip.SetTip(this, photo.FileName);
    }

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _image.Source = PhotoImages.Cached(_photo);
        if (_image.Source is not null)
        {
            return;
        }

        var loading = _loading = new CancellationTokenSource();
        try
        {
            var bitmap = await PhotoImages.ThumbnailAsync(_photo, loading.Token);
            if (!loading.IsCancellationRequested)
            {
                _image.Source = bitmap;
            }
        }
        catch (OperationCanceledException)
        {
            // scrolled away
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _loading?.Cancel();
        base.OnDetachedFromVisualTree(e);
    }
}

using Avalonia.Threading;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Video.Playback;

namespace ThixPhoto.Controls;

/// <summary>
/// The player of the video page, between its thread and the UI: the player's events come on its thread and are posted to the UI – only the newest frame and one
/// state change are ever waiting, what they replace is dropped (a frame given back at once) –, never invoked, so the UI never waits for the player and the player
/// never for the UI. <see cref="Close"/> stops the player on the thread pool (2 s at most) – on leaving the page, a library switch, the window closing.
/// </summary>
public sealed class VideoController
{
    private static int _open;
    private readonly VideoView _view;
    private readonly Lock _gate = new();
    private IVideoPlayer? _player;
    private VideoFrame? _waiting;
    private bool _framePosted;
    private bool _statePosted;
    private int _version;

    public VideoController(VideoView view) => _view = view;

    /// <summary>Players opened and not stopped yet (the end of a UI test waits until none is left).</summary>
    internal static int OpenForTests => Volatile.Read(ref _open);

    /// <summary>The state, the position or the facts changed (on the UI thread).</summary>
    public event EventHandler? Changed;

    /// <summary>A frame was shown (on the UI thread).</summary>
    public event EventHandler? FrameShown;

    public IVideoPlayer? Player => _player;

    /// <summary>Opens the player of a video (the one before is closed); false when it could not be made (the message is the exception's).</summary>
    public async Task OpenAsync(PhotoRecord video, IProgress<WorkProgress>? progress = null, CancellationToken cancellationToken = default, bool rendition = false)
    {
        Close();
        var version = ++_version;
        var player = await VideoService.CreatePlayerAsync(video, progress, cancellationToken, rendition);
        if (version != _version)
        {
            // another video (or none) was asked for meanwhile
            Interlocked.Increment(ref _open);
            Stop(player);
            return;
        }

        Interlocked.Increment(ref _open);
        _player = player;
        player.FrameReady += OnFrame;
        player.StateChanged += OnState;
        var (width, height) = _view.WantedFrameSize(Avalonia.Controls.TopLevel.GetTopLevel(_view)?.RenderScaling ?? 1);
        if (width > 0 && height > 0)
        {
            player.SetViewSize(width, height);
        }

        player.Open();
    }

    /// <summary>The view's size changed: frames are made for it.</summary>
    public void ViewResized(double scaling)
    {
        var (width, height) = _view.WantedFrameSize(scaling);
        if (width > 0 && height > 0)
        {
            _player?.SetViewSize(width, height);
        }
    }

    /// <summary>Stops the player (on the thread pool) and forgets it; what it still posts is dropped.</summary>
    public void Close()
    {
        _version++;
        if (_player is not { } player)
        {
            return;
        }

        _player = null;
        player.FrameReady -= OnFrame;
        player.StateChanged -= OnState;
        lock (_gate)
        {
            _waiting?.Release();
            _waiting = null;
        }

        Stop(player);
    }

    private static void Stop(IVideoPlayer player) =>
        _ = Task.Run(async () =>
        {
            try
            {
                await player.StopAsync();
            }
            finally
            {
                Interlocked.Decrement(ref _open);
            }
        });

    private void OnFrame(object? sender, VideoFrame frame)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(sender, _player))
            {
                frame.Release();
                return;
            }

            // only the newest frame waits for the UI
            _waiting?.Release();
            _waiting = frame;
            if (_framePosted)
            {
                return;
            }

            _framePosted = true;
        }

        Dispatcher.UIThread.Post(ShowWaiting, DispatcherPriority.Render);
    }

    private void ShowWaiting()
    {
        VideoFrame? frame;
        lock (_gate)
        {
            _framePosted = false;
            frame = _waiting;
            _waiting = null;
        }

        if (frame is null)
        {
            return;
        }

        try
        {
            _view.ShowFrame(frame);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            Log.Warning($"Video: a frame could not be shown: {exception.Message}");
        }
        finally
        {
            frame.Release();
        }

        FrameShown?.Invoke(this, EventArgs.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnState(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(sender, _player) || _statePosted)
            {
                return;
            }

            _statePosted = true;
        }

        Dispatcher.UIThread.Post(() =>
        {
            lock (_gate)
            {
                _statePosted = false;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        });
    }
}

using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Video.Playback;

/// <summary>
/// A player without an engine for the UI tests and the snapshots: it answers every command at once on the caller's thread and draws its frames itself (a
/// gradient that moves with the time, at the display size of its facts). <see cref="Advance"/> plays on; <see cref="Commands"/> says what it was asked.
/// </summary>
public sealed class FakeVideoPlayer : IVideoPlayer
{
    private readonly VideoEdit _edit;
    private readonly string? _failure;
    private (int Start, int End) _range;

    public FakeVideoPlayer(VideoFacts facts, VideoEdit? edit = null, string? failure = null, bool noAudioDevice = false)
    {
        Facts = facts;
        _edit = edit ?? VideoEdit.Empty;
        _failure = failure;
        NoAudioDevice = noAudioDevice;
        _range = _edit.Range(facts.DurationMs);
    }

    public event EventHandler<VideoFrame>? FrameReady;

    public event EventHandler? StateChanged;

    public PlayerState State { get; private set; } = PlayerState.Opening;

    public string? Error { get; private set; }

    public VideoFacts? Facts { get; }

    public int PositionMs { get; private set; }

    public (int StartMs, int EndMs) Range => _range;

    public bool HasSound => Facts?.HasAudio == true && !_edit.Mute;

    public bool NoAudioDevice { get; }

    public bool IsLooping { get; private set; }

    public bool IsMuted { get; private set; }

    public float Volume { get; private set; } = 1;

    public bool IsStopped { get; private set; }

    public (int Width, int Height) ViewSize { get; private set; }

    public PlayerDiagnostics Diagnostics => new(FramesShown, 0, 0, HasSound);

    public int FramesShown { get; private set; }

    /// <summary>Every command in order (<c>Play</c>, <c>Seek 1200 exact</c> …).</summary>
    public List<string> Commands { get; } = [];

    private int FrameMs => Facts?.FrameRate is > 0 and var rate ? (int)Math.Round(1000 / rate) : 40;

    public void Open()
    {
        Commands.Add("Open");
        if (_failure is not null)
        {
            Error = _failure;
            SetState(PlayerState.Failed);
            return;
        }

        PositionMs = _range.Start;
        Show();
        SetState(PlayerState.Ready);
    }

    public void Play()
    {
        Commands.Add("Play");
        if (State is PlayerState.Failed or PlayerState.Playing)
        {
            return;
        }

        if (State == PlayerState.Ended || PositionMs >= _range.End - FrameMs)
        {
            PositionMs = _range.Start;
            Show();
        }

        SetState(PlayerState.Playing);
    }

    public void Pause()
    {
        Commands.Add("Pause");
        if (State == PlayerState.Playing)
        {
            SetState(PlayerState.Paused);
        }
    }

    public void Seek(int ms, bool exact = true)
    {
        Commands.Add($"Seek {ms}{(exact ? " exact" : "")}");
        PositionMs = Math.Clamp(ms, _range.Start, Math.Max(_range.Start, _range.End - 1)) / FrameMs * FrameMs;
        Show();
        if (State == PlayerState.Ended)
        {
            SetState(PlayerState.Paused);
        }
        else
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Step(int frames)
    {
        Commands.Add($"Step {frames}");
        PositionMs = Math.Clamp(PositionMs + frames * FrameMs, _range.Start, Math.Max(_range.Start, _range.End - FrameMs));
        Show();
        SetState(PlayerState.Paused);
    }

    public void SetRange(int startMs, int endMs)
    {
        Commands.Add($"Range {startMs}-{endMs}");
        _range = (startMs, endMs);
        if (PositionMs < startMs || PositionMs >= endMs)
        {
            PositionMs = PositionMs < startMs ? startMs : Math.Max(startMs, endMs - FrameMs);
            Show();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetMuted(bool muted)
    {
        Commands.Add($"Mute {muted}");
        IsMuted = muted;
    }

    public void SetVolume(float volume)
    {
        Commands.Add($"Volume {volume:0.##}");
        Volume = volume;
    }

    public void SetLoop(bool loop)
    {
        Commands.Add($"Loop {loop}");
        IsLooping = loop;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetViewSize(int width, int height) => ViewSize = (width, height);

    public Task StopAsync()
    {
        IsStopped = true;
        return Task.CompletedTask;
    }

    /// <summary>Plays on for a while (only while playing): frames on the way, the end of the range (or the loop).</summary>
    public void Advance(int milliseconds)
    {
        var target = PositionMs + milliseconds;
        while (State == PlayerState.Playing && PositionMs < target)
        {
            var next = PositionMs + FrameMs;
            if (next >= _range.End)
            {
                if (IsLooping)
                {
                    PositionMs = _range.Start;
                    target -= _range.End - _range.Start;
                    Show();
                    continue;
                }

                SetState(PlayerState.Ended);
                return;
            }

            PositionMs = next;
            Show();
        }
    }

    private void Show()
    {
        var (width, height) = Facts is { Width: > 0, Height: > 0 } facts
            ? facts.FileQuarters % 2 == 1 ? (facts.Height, facts.Width) : (facts.Width, facts.Height)
            : (176, 144);
        var frame = new VideoFrame(width, height) { TimeMs = PositionMs };
        var shift = PositionMs / 20;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = (y * width + x) * 4;
                frame.Pixels[index] = (byte)(120 + y * 100 / height);
                frame.Pixels[index + 1] = (byte)((x + shift) * 160 / width % 160 + 40);
                frame.Pixels[index + 2] = (byte)(200 - y * 120 / height);
                frame.Pixels[index + 3] = 255;
            }
        }

        FramesShown++;
        FrameReady?.Invoke(this, frame);
    }

    private void SetState(PlayerState state)
    {
        State = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}

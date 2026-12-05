using System.Collections.Concurrent;
using FFmpeg.AutoGen;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Video.Playback;

/// <summary>
/// The player (the ffplay model): ONE thread of its own ("ThixPhoto video") demuxes, decodes picture and sound and presents. The sound is the master clock – what
/// the device has played (<see cref="IAudioOutput.PlayedFrames"/>) –, the wall clock (<see cref="IPlaybackClock"/>) stands in when there is no sound, the edit
/// removes it, no device opens or the device goes away. A frame more than 1.5 frame durations behind the clock is dropped; an earlier one waits for its time.
/// Commands go through a queue and wake the thread; seeks while dragging go to keyframes and only the latest one is done. Everything native – the reader,
/// the scaler, the sound output – is made and freed on the player's thread: <see cref="StopAsync"/> only asks it to end and waits (2 s); a thread that hangs in
/// a read is given up and frees nothing under anyone.
/// </summary>
public sealed unsafe class FfmpegVideoPlayer : IVideoPlayer
{
    private const int MaxEdge = 2560;
    private const int PoolSize = 4;

    private readonly Func<VideoInput> _open;
    private readonly VideoEdit _edit;
    private readonly IPlaybackClock _clock;
    private readonly Func<IAudioOutput?> _audioFactory;
    private readonly Func<IDisposable>? _guard;
    private readonly ConcurrentQueue<Command> _commands = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly ConcurrentBag<VideoFrame> _pool = [];
    private readonly SemaphoreSlim _poolFree = new(PoolSize);
    private readonly Queue<IntPtr> _pending = new();
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Thread? _thread;
    private volatile bool _stop;
    private volatile PlayerState _state = PlayerState.Opening;
    private volatile int _position;
    private VideoInput? _input;
    private MediaReader? _reader;
    private FrameScaler? _scaler;
    private IAudioOutput? _audio;
    private (int Start, int End) _range;
    private bool _eof;
    private bool _loop;
    private bool _muted;
    private float _volume = 1;
    private (int Width, int Height) _view = (MaxEdge, MaxEdge);
    private double? _audioBaseMs;
    private bool _audioStale;

    /// <summary>The sound ran out before the picture (a shorter sound track): the wall clock plays on until the next seek.</summary>
    private bool _audioDry;
    private double? _drySince;
    private double _wallBaseMs;
    private double _wallStartSeconds;
    private int _shown;
    private int _dropped;
    private double _maxDrift;

    /// <param name="open">Opens the video (on the player's thread).</param>
    /// <param name="edit">The edit: its range is played, and its sound is left out when it removes it.</param>
    /// <param name="clock">The wall clock (tests: <see cref="ManualClock"/>).</param>
    /// <param name="audio">Makes the sound output on the player's thread (null or an exception: none – the wall clock plays).</param>
    /// <param name="guard">Held while the video is opened (the crash guard).</param>
    public FfmpegVideoPlayer(Func<VideoInput> open, VideoEdit edit, IPlaybackClock? clock = null, Func<IAudioOutput?>? audio = null, Func<IDisposable>? guard = null)
    {
        _guard = guard;
        _open = open;
        _edit = edit;
        _clock = clock ?? WallClock.Instance;
        _audioFactory = audio ?? OpenAlAudioOutput.TryCreate;
        _range = (edit.TrimStartMs, edit.TrimEndMs ?? int.MaxValue);
    }

    public event EventHandler<VideoFrame>? FrameReady;

    public event EventHandler? StateChanged;

    public PlayerState State => _state;

    public string? Error { get; private set; }

    public VideoFacts? Facts { get; private set; }

    public int PositionMs => _position;

    public (int StartMs, int EndMs) Range => _range;

    public bool HasSound { get; private set; }

    public bool NoAudioDevice { get; private set; }

    public bool IsLooping => _loop;

    public PlayerDiagnostics Diagnostics => new(_shown, _dropped, _maxDrift, _audio is { IsLost: false });

    /// <summary>The player's thread has ended (tests).</summary>
    internal Task Ended => _ended.Task;

    public void Open()
    {
        if (_thread is not null)
        {
            return;
        }

        for (var index = 0; index < PoolSize; index++)
        {
            _pool.Add(new VideoFrame(1, 1, ReturnFrame));
        }

        _thread = new Thread(Run) { IsBackground = true, Name = "ThixPhoto video" };
        _thread.Start();
    }

    public void Play() => Send(new Command(CommandKind.Play));

    public void Pause() => Send(new Command(CommandKind.Pause));

    public void Seek(int ms, bool exact = true) => Send(new Command(CommandKind.Seek, ms, Exact: exact));

    public void Step(int frames) => Send(new Command(CommandKind.Step, frames));

    public void SetRange(int startMs, int endMs) => Send(new Command(CommandKind.Range, startMs, endMs));

    public void SetMuted(bool muted) => Send(new Command(CommandKind.Mute, muted ? 1 : 0));

    public void SetVolume(float volume) => Send(new Command(CommandKind.Volume, (int)Math.Round(Math.Clamp(volume, 0, 1) * 1000)));

    public void SetLoop(bool loop) => Send(new Command(CommandKind.Loop, loop ? 1 : 0));

    public void SetViewSize(int width, int height) => Send(new Command(CommandKind.View, width, height));

    public Task StopAsync()
    {
        _stop = true;
        _wake.Release();
        return _thread is null ? Task.CompletedTask : PlayerStop.WaitAsync(_ended.Task, () => _input?.Abandon());
    }

    private void Send(Command command)
    {
        _commands.Enqueue(command);
        _wake.Release();
    }

    // ---------------------------------------------------------------------------------------------------------------- the player's thread

    private void Run()
    {
        try
        {
            using (_guard?.Invoke())
            {
                OpenOnThread();
            }

            while (!_stop)
            {
                RunCommands();
                if (_stop)
                {
                    break;
                }

                if (_state == PlayerState.Playing)
                {
                    PlayStep();
                }
                else
                {
                    _audio?.Pump();
                    _wake.Wait(250);
                }
            }
        }
        catch (Exception exception) when (exception is VideoDecodeException or BusinessException or InvalidOperationException or IOException
                                              or UnauthorizedAccessException or NotSupportedException or DllNotFoundException)
        {
            if (!_stop)
            {
                Log.Warning($"Video: {exception.Message}");
                Error = Facts?.VideoCodec is { } codec ? $"ThixPhoto kann dieses Video nicht abspielen ({CodecName(codec)})." : "ThixPhoto kann dieses Video nicht abspielen.";
                SetState(PlayerState.Failed);
            }
        }
        finally
        {
            FreeOnThread();
            if (_shown > 0)
            {
                Log.Info($"Video: {_shown} frames shown, {_dropped} dropped, drift up to {_maxDrift:0} ms ({(HasSound && !NoAudioDevice ? "sound clock" : "wall clock")})");
            }

            _ended.TrySetResult();
        }
    }

    private void OpenOnThread()
    {
        VideoSupport.EnsureAvailable();
        _input = _open();
        _input.Deadline = null;
        var probe = new MediaReader(_input, withAudio: !_edit.Mute, threads: 0);
        _reader = probe;
        Facts = probe.Facts;
        var duration = Facts.DurationMs > 0 ? Facts.DurationMs : int.MaxValue;
        _range = _edit.Range(duration);
        _scaler = new FrameScaler();
        HasSound = probe.HasAudio;
        if (HasSound)
        {
            try
            {
                _audio = _audioFactory();
            }
            catch (Exception exception) when (exception is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
            {
                Log.Warning($"Video: no sound output ({exception.Message})");
                _audio = null;
            }

            NoAudioDevice = _audio is null || !_audio.HasDevice;
            _audio?.SetVolume(_volume);
        }

        if (!probe.HasVideo && !probe.HasAudio)
        {
            throw new VideoDecodeException("no picture and no sound");
        }

        SeekOnThread(_range.Start, exact: true);
        SetState(PlayerState.Ready);
    }

    private void FreeOnThread()
    {
        ClearPending();
        _audio?.Dispose();
        _audio = null;
        _scaler?.Dispose();
        _scaler = null;
        _reader?.Dispose();
        _reader = null;
        _input?.Dispose();
    }

    private void RunCommands()
    {
        var batch = new List<Command>();
        while (_commands.TryDequeue(out var command))
        {
            batch.Add(command);
        }

        // while dragging only the latest seek counts
        var lastSeek = batch.FindLastIndex(command => command.Kind == CommandKind.Seek);
        for (var index = 0; index < batch.Count && !_stop; index++)
        {
            var command = batch[index];
            if (command.Kind == CommandKind.Seek && index != lastSeek)
            {
                continue;
            }

            Do(command);
        }
    }

    private void Do(Command command)
    {
        switch (command.Kind)
        {
            case CommandKind.Play:
                if (_state is PlayerState.Failed or PlayerState.Opening or PlayerState.Playing)
                {
                    return;
                }

                if (_state == PlayerState.Ended || _position >= _range.End - FrameMs || _audioStale)
                {
                    SeekOnThread(_state == PlayerState.Ended || _position >= _range.End - FrameMs ? _range.Start : _position, exact: true);
                }

                StartClock();
                SetState(PlayerState.Playing);
                break;
            case CommandKind.Pause:
                if (_state == PlayerState.Playing)
                {
                    PauseClock();
                    SetState(PlayerState.Paused);
                }

                break;
            case CommandKind.Seek:
                if (_state is PlayerState.Failed or PlayerState.Opening)
                {
                    return;
                }

                var playing = _state == PlayerState.Playing;
                SeekOnThread(Math.Clamp(command.A, _range.Start, Math.Max(_range.Start, _range.End - 1)), command.Exact);
                if (playing)
                {
                    StartClock();
                }
                else if (_state == PlayerState.Ended)
                {
                    SetState(PlayerState.Paused);
                }

                break;
            case CommandKind.Step:
                if (_state is PlayerState.Failed or PlayerState.Opening)
                {
                    return;
                }

                if (_state == PlayerState.Playing)
                {
                    PauseClock();
                }

                StepOnThread(command.A);
                SetState(PlayerState.Paused);
                break;
            case CommandKind.Range:
                _range = (Math.Max(0, command.A), Math.Max(command.A + 1, command.B));
                if (_position < _range.Start || _position >= _range.End)
                {
                    SeekOnThread(_position < _range.Start ? _range.Start : Math.Max(_range.Start, _range.End - 1), exact: true);
                    if (_state == PlayerState.Playing)
                    {
                        StartClock();
                    }
                }

                StateChanged?.Invoke(this, EventArgs.Empty);
                break;
            case CommandKind.Mute:
                _muted = command.A != 0;
                _audio?.SetMuted(_muted);
                break;
            case CommandKind.Volume:
                _volume = command.A / 1000f;
                _audio?.SetVolume(_volume);
                break;
            case CommandKind.Loop:
                _loop = command.A != 0;
                StateChanged?.Invoke(this, EventArgs.Empty);
                break;
            case CommandKind.View:
                _view = (Math.Clamp(command.A, 16, MaxEdge), Math.Clamp(command.B, 16, MaxEdge));
                break;
        }
    }

    private double FrameMs => _reader?.FrameMs ?? 40;

    private bool UsesAudioClock => _audio is { IsLost: false } && _audioBaseMs is not null && !_audioDry;

    /// <summary>The time heard (or the wall clock's), in ms.</summary>
    private double ClockMs()
    {
        if (UsesAudioClock)
        {
            return _audioBaseMs!.Value + _audio!.PlayedFrames * 1000.0 / IAudioOutput.Rate;
        }

        return _state == PlayerState.Playing ? _wallBaseMs + (_clock.Seconds - _wallStartSeconds) * 1000 : _wallBaseMs;
    }

    private void StartClock()
    {
        _wallBaseMs = _position;
        _wallStartSeconds = _clock.Seconds;
        _audio?.Play();
    }

    private void PauseClock()
    {
        _wallBaseMs = ClockMs();
        _audio?.Pause();
    }

    /// <summary>One turn of playing: sound into the device, the next frame shown, dropped or waited for, the end of the range.</summary>
    private void PlayStep()
    {
        Refill();
        _audio?.Pump();
        var reader = _reader!;
        if (!UsesAudioClock && _audio is { IsLost: true })
        {
            // the device went away: on with the wall clock from where the sound was
            _wallBaseMs = _position;
            _wallStartSeconds = _clock.Seconds;
            _audio.Dispose();
            _audio = null;
            NoAudioDevice = true;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        if (UsesAudioClock && _audio!.QueuedFrames <= 0 && reader.QueuedAudioChunks == 0)
        {
            _drySince ??= _clock.Seconds;
            if (_clock.Seconds - _drySince > 0.25 || _eof)
            {
                _wallBaseMs = ClockMs();
                _wallStartSeconds = _clock.Seconds;
                _audioDry = true;
            }
        }
        else
        {
            _drySince = null;
        }

        var now = ClockMs();
        if (!reader.HasVideo)
        {
            _position = (int)Math.Min(now, _range.End);
            if (now >= _range.End || (_eof && (_audio is null || _audio.QueuedFrames <= 0) && reader.QueuedAudioChunks == 0))
            {
                EndOfRange();
                return;
            }

            StateChanged?.Invoke(this, EventArgs.Empty);
            _wake.Wait(40);
            return;
        }

        if (_pending.Count == 0)
        {
            if (_eof)
            {
                if (_audio is { QueuedFrames: > 0 } && !_audio.IsLost)
                {
                    _wake.Wait(20);
                    return;
                }

                EndOfRange();
            }

            return;
        }

        var frame = (AVFrame*)_pending.Peek();
        var time = reader.TimeMs(frame);
        if (double.IsNaN(time))
        {
            time = _position + FrameMs;
        }

        if (time >= _range.End - 1)
        {
            EndOfRange();
            return;
        }

        if (time < now - 1.5 * FrameMs && _pending.Count > 1)
        {
            _pending.Dequeue();
            MediaReader.Free(frame);
            _dropped++;
            return;
        }

        if (time > now + 2)
        {
            _wake.Wait(TimeSpan.FromMilliseconds(Math.Clamp(time - now, 1, 10)));
            return;
        }

        _maxDrift = Math.Max(_maxDrift, Math.Abs(now - time));
        _pending.Dequeue();
        try
        {
            Present(frame, time);
        }
        finally
        {
            MediaReader.Free(frame);
        }
    }

    /// <summary>Decodes ahead: a few frames, and sound for half a second.</summary>
    private void Refill()
    {
        var reader = _reader!;
        while (!_eof && !_stop && (_pending.Count < 3 || (_audio is not null && _audio.QueuedFrames < IAudioOutput.Rate / 2 && _pending.Count < 12)))
        {
            if (reader.HasVideo)
            {
                var frame = reader.NextVideoFrame();
                if (frame is null)
                {
                    _eof = true;
                }
                else
                {
                    _pending.Enqueue((IntPtr)frame);
                }
            }
            else if (!reader.ReadAudio())
            {
                _eof = true;
            }

            TakeSound();
            if (!reader.HasVideo && (_audio is null || _audio.QueuedFrames >= IAudioOutput.Rate / 2))
            {
                break;
            }
        }

        TakeSound();
    }

    /// <summary>The sound decoded so far into the output (the clock's start is the time of its first sample after a seek).</summary>
    private void TakeSound()
    {
        var reader = _reader!;
        while (reader.TryTakeAudio(out var chunk))
        {
            if (_audio is null || chunk.EndMs <= _range.Start)
            {
                continue;
            }

            _audioBaseMs ??= chunk.StartMs;
            _audio.Queue(chunk.Samples);
        }
    }

    private void EndOfRange()
    {
        if (_loop)
        {
            SeekOnThread(_range.Start, exact: true);
            StartClock();
            return;
        }

        PauseClock();
        _audio?.Flush();
        _audioStale = true;
        SetState(PlayerState.Ended);
    }

    /// <summary>To a time: the decoders and the sound emptied, the frame there shown.</summary>
    private void SeekOnThread(int ms, bool exact)
    {
        var reader = _reader!;
        ClearPending();
        _audio?.Flush();
        _audioBaseMs = null;
        _audioStale = false;
        _eof = false;
        _audioDry = false;
        _drySince = null;
        reader.AudioFloorMs = exact ? ms : double.NegativeInfinity;
        if (ms > 0 || _position > 0 || _shown > 0)
        {
            reader.SeekTo(ms);
        }

        if (!reader.HasVideo)
        {
            reader.AudioFloorMs = ms;
            _position = ms;
            _wallBaseMs = ms;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var frame = VideoFrames.DecodeTo(reader, ms, exact);
        if (frame is null)
        {
            _eof = true;
            return;
        }

        try
        {
            var time = reader.TimeMs(frame);
            time = double.IsNaN(time) ? ms : time;
            if (!exact)
            {
                // the keyframe's sound and on
                reader.AudioFloorMs = time;
            }

            Present(frame, time);
            _wallBaseMs = time;
        }
        finally
        {
            MediaReader.Free(frame);
        }
    }

    /// <summary>One frame on (decoded next) or back (the frame before the one shown: from the keyframe before it).</summary>
    private void StepOnThread(int frames)
    {
        var reader = _reader!;
        if (!reader.HasVideo)
        {
            return;
        }

        if (frames > 0)
        {
            for (var step = 0; step < frames; step++)
            {
                AVFrame* next;
                if (_pending.Count > 0)
                {
                    next = (AVFrame*)_pending.Dequeue();
                }
                else
                {
                    next = _eof ? null : reader.NextVideoFrame();
                }

                if (next is null)
                {
                    _eof = true;
                    break;
                }

                try
                {
                    var time = reader.TimeMs(next);
                    if (time >= _range.End - 1)
                    {
                        break;
                    }

                    Present(next, time);
                }
                finally
                {
                    MediaReader.Free(next);
                }
            }
        }
        else
        {
            var target = _position;
            for (var step = 0; step < -frames && target > _range.Start; step++)
            {
                target = Before(target);
            }
        }

        // the sound goes on from the frame shown when it plays again
        _audioStale = true;
        _wallBaseMs = _position;
    }

    /// <summary>Shows the last frame before <paramref name="ms"/> (VFR: whatever its time); its time.</summary>
    private int Before(int ms)
    {
        var reader = _reader!;
        ClearPending();
        _eof = false;
        var seekTo = Math.Max(_range.Start, ms - 1);
        reader.SeekTo(seekTo);
        AVFrame* last = null;
        while (reader.NextVideoFrame() is var frame && frame is not null)
        {
            var time = reader.TimeMs(frame);
            if (time >= ms - 0.5)
            {
                // the frame shown before: next when stepping forward again
                _pending.Enqueue((IntPtr)frame);
                break;
            }

            MediaReader.Free(last);
            last = frame;
        }

        if (last is null)
        {
            // the first frame of the range
            return ms;
        }

        try
        {
            var time = reader.TimeMs(last);
            if (time < _range.Start - 1)
            {
                return ms;
            }

            Present(last, time);
            return _position;
        }
        finally
        {
            MediaReader.Free(last);
        }
    }

    /// <summary>A decoded frame into a frame of the pool, out to the view.</summary>
    private void Present(AVFrame* frame, double time)
    {
        _position = (int)Math.Round(time);
        if (FrameReady is null || !_poolFree.Wait(100) || !_pool.TryTake(out var target))
        {
            // the view has not given its frames back (it is gone or busy): this one is not shown
            _dropped++;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var facts = Facts!;
        var (width, height) = MediaReader.DisplaySize(frame->width, frame->height, facts.SarNum, facts.SarDen);
        var (viewWidth, viewHeight) = facts.FileQuarters % 2 == 1 ? (_view.Height, _view.Width) : _view;
        var scale = Math.Min(1, Math.Min(viewWidth / (double)width, viewHeight / (double)height));
        scale = Math.Min(scale, MaxEdge / (double)Math.Max(width, height));
        target.Resize(Math.Max(2, (int)Math.Round(width * scale)), Math.Max(2, (int)Math.Round(height * scale)));
        target.TimeMs = _position;
        target.Take();
        fixed (byte* pixels = target.Pixels)
        {
            _scaler!.Convert(frame, target.Width, target.Height, pixels, target.Stride);
        }

        _shown++;
        FrameReady.Invoke(this, target);
    }

    private void ReturnFrame(VideoFrame frame)
    {
        _pool.Add(frame);
        _poolFree.Release();
    }

    private void ClearPending()
    {
        while (_pending.TryDequeue(out var frame))
        {
            MediaReader.Free((AVFrame*)frame);
        }
    }

    private void SetState(PlayerState state)
    {
        _state = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A codec as people know it (<c>H.263</c>, <c>AMR-NB</c>).</summary>
    public static string CodecName(string codec) => codec switch
    {
        "h263" => "H.263",
        "h264" => "H.264",
        "hevc" => "HEVC",
        "mpeg4" => "MPEG-4",
        "mjpeg" => "Motion-JPEG",
        "vp8" => "VP8",
        "vp9" => "VP9",
        "av1" => "AV1",
        "wmv1" or "wmv2" or "wmv3" => "WMV",
        "vc1" => "VC-1",
        "prores" => "ProRes",
        "amr_nb" => "AMR-NB",
        "amr_wb" => "AMR-WB",
        "aac" => "AAC",
        "mp3" => "MP3",
        "ac3" => "AC-3",
        "eac3" => "E-AC-3",
        "opus" => "Opus",
        "vorbis" => "Vorbis",
        "wmav1" or "wmav2" => "WMA",
        "flac" => "FLAC",
        "alac" => "ALAC",
        _ when codec.StartsWith("pcm_", StringComparison.Ordinal) => "PCM",
        _ => codec.ToUpperInvariant(),
    };

    private enum CommandKind
    {
        Play,
        Pause,
        Seek,
        Step,
        Range,
        Mute,
        Volume,
        Loop,
        View,
    }

    private readonly record struct Command(CommandKind Kind, int A = 0, int B = 0, bool Exact = true);
}

/// <summary>The end of a player waited for on the thread pool, never on the caller's thread, at most 2 s.</summary>
internal static class PlayerStop
{
    public static async Task WaitAsync(Task ended, Action abandon)
    {
        var first = await Task.Run(() => Task.WhenAny(ended, Task.Delay(TimeSpan.FromSeconds(2)))).ConfigureAwait(false);
        if (first != ended)
        {
            // a thread that hangs in a read is given up: it frees what it has when the read returns
            abandon();
            Log.Warning("Video: the player did not end in time; its thread is given up");
        }
    }
}

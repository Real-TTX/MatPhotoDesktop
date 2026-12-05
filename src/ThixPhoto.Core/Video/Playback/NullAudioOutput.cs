namespace ThixPhoto.Core.Video.Playback;

/// <summary>
/// A sound output without a device: it "plays" its queue by a clock (the tests' <see cref="ManualClock"/>, the wall clock when the computer has no sound
/// device), so the player keeps its timing. UI tests and runners never open a real device.
/// </summary>
public sealed class NullAudioOutput(IPlaybackClock clock, bool hasDevice = false) : IAudioOutput
{
    private long _queued;
    private long _playedBefore;
    private double? _playingSince;

    public bool HasDevice => hasDevice;

    public bool IsLost { get; set; }

    public long PlayedFrames => Math.Min(_queued, _playedBefore + (_playingSince is { } since ? (long)((clock.Seconds - since) * IAudioOutput.Rate) : 0));

    public long QueuedFrames => _queued - PlayedFrames;

    /// <summary>Every sample queued since the start (tests).</summary>
    public long TotalQueued { get; private set; }

    public float Volume { get; private set; } = 1;

    public bool Muted { get; private set; }

    public void Queue(short[] samples)
    {
        _queued += samples.Length / 2;
        TotalQueued += samples.Length / 2;
    }

    public void Pump()
    {
    }

    public void Play() => _playingSince ??= clock.Seconds;

    public void Pause()
    {
        _playedBefore = PlayedFrames;
        _playingSince = null;
    }

    public void Flush()
    {
        var playing = _playingSince is not null;
        _queued = 0;
        _playedBefore = 0;
        _playingSince = playing ? clock.Seconds : null;
    }

    public void SetVolume(float volume) => Volume = volume;

    public void SetMuted(bool muted) => Muted = muted;

    public void Dispose()
    {
    }
}

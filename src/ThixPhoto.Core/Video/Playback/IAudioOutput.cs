namespace ThixPhoto.Core.Video.Playback;

/// <summary>
/// Where the player's sound goes: 48 kHz stereo 16 bit, queued by the player and played by the device. Its played time is the player's master clock. Every call
/// comes from the player's thread.
/// </summary>
public interface IAudioOutput : IDisposable
{
    public const int Rate = 48000;

    /// <summary>A real device plays (false: the sound is counted, not heard).</summary>
    bool HasDevice { get; }

    /// <summary>The device went away (unplugged): the player goes on with the wall clock.</summary>
    bool IsLost { get; }

    /// <summary>Frames (samples per channel) played since the last <see cref="Flush"/>, the device's latency taken off: what is heard now. Never goes back.</summary>
    long PlayedFrames { get; }

    /// <summary>Frames queued and not played yet.</summary>
    long QueuedFrames { get; }

    /// <summary>Queues interleaved stereo samples.</summary>
    void Queue(short[] samples);

    /// <summary>Moves queued sound into the device; called often by the player's loop.</summary>
    void Pump();

    void Play();

    void Pause();

    /// <summary>Drops everything queued; <see cref="PlayedFrames"/> starts at 0 again (a seek).</summary>
    void Flush();

    /// <summary>0–1; 0 with <see cref="SetMuted"/>.</summary>
    void SetVolume(float volume);

    void SetMuted(bool muted);
}

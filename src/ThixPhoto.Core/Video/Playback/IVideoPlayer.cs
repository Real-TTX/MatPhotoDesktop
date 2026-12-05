using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Video.Playback;

/// <summary>Where a player is.</summary>
public enum PlayerState
{
    /// <summary>The video is being opened (the page shows its poster and a spinner).</summary>
    Opening,

    /// <summary>The first frame of the range is shown, paused.</summary>
    Ready,

    Playing,

    Paused,

    /// <summary>The end of the range was reached (without loop): paused there; Play starts at the range start again.</summary>
    Ended,

    /// <summary>The video cannot be played (<see cref="IVideoPlayer.Error"/>).</summary>
    Failed,
}

/// <summary>
/// A picture of the player: BGRA pixels, straight from the decoder at the size the view asked for (the SAR applied, NOT turned – the view turns), with its time.
/// It belongs to the player's pool: whoever takes it gives it back with <see cref="Release"/> once its pixels are copied (a frame never given back is a frame
/// the player cannot use again – the pool is small).
/// </summary>
public sealed class VideoFrame
{
    private readonly Action<VideoFrame>? _release;
    private int _released;

    public VideoFrame(int width, int height, Action<VideoFrame>? release = null)
    {
        _release = release;
        Resize(width, height);
    }

    public int Width { get; private set; }

    public int Height { get; private set; }

    public int Stride => Width * 4;

    public byte[] Pixels { get; private set; } = [];

    /// <summary>The time of the frame in ms (second 0 = the first frame shown).</summary>
    public int TimeMs { get; internal set; }

    /// <summary>Gives the frame back to its player.</summary>
    public void Release()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0)
        {
            _release?.Invoke(this);
        }
    }

    internal void Take() => Volatile.Write(ref _released, 0);

    internal void Resize(int width, int height)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        if (Pixels.Length != Width * Height * 4)
        {
            Pixels = new byte[Width * Height * 4];
        }
    }
}

/// <summary>What a player saw (the log, the drift acceptance check).</summary>
public sealed record PlayerDiagnostics(int ShownFrames, int DroppedFrames, double MaxDriftMs, bool AudioClock);

/// <summary>
/// The player of the video page: a video opened, played, paused, sought, stepped frame by frame, within a range, looped, with volume and the session's mute.
/// Commands return at once – the player works on a thread of its own and tells what happened through its events, which come on THAT thread (the UI posts them
/// to itself, dropping what is outdated, and never waits for the player). <see cref="StopAsync"/> ends it within a moment (2 s at most; a thread that hangs in a
/// read is given up and frees nothing under it).
/// </summary>
public interface IVideoPlayer
{
    PlayerState State { get; }

    /// <summary>Why the video cannot be played (German, for the page), with <see cref="PlayerState.Failed"/>.</summary>
    string? Error { get; }

    /// <summary>What the engine read (null until opened).</summary>
    VideoFacts? Facts { get; }

    /// <summary>The time shown, in ms.</summary>
    int PositionMs { get; }

    /// <summary>The range played (start, end exclusive), in ms.</summary>
    (int StartMs, int EndMs) Range { get; }

    /// <summary>The video has sound that is played (it has a sound track, and the edit does not remove it).</summary>
    bool HasSound { get; }

    /// <summary>No sound device could be opened: the video runs without sound ("Kein Audiogerät").</summary>
    bool NoAudioDevice { get; }

    bool IsLooping { get; }

    PlayerDiagnostics Diagnostics { get; }

    /// <summary>A new picture (on the player's thread); the receiver releases it.</summary>
    event EventHandler<VideoFrame>? FrameReady;

    /// <summary>The state or the facts changed (on the player's thread).</summary>
    event EventHandler? StateChanged;

    /// <summary>Opens the video and shows the frame at the range start (state Ready or Failed).</summary>
    void Open();

    void Play();

    void Pause();

    /// <summary>Goes to a time: exact (the first frame at it, when released) or to the keyframe before it (while dragging – only the latest one is done).</summary>
    void Seek(int ms, bool exact = true);

    /// <summary>One frame forward (+1) or back (−1); pauses.</summary>
    void Step(int frames);

    /// <summary>The range played (the edit's Anfang and Ende).</summary>
    void SetRange(int startMs, int endMs);

    /// <summary>The session's mute (M): the sound goes silent, its clock goes on.</summary>
    void SetMuted(bool muted);

    /// <summary>0–1.</summary>
    void SetVolume(float volume);

    void SetLoop(bool loop);

    /// <summary>The size the view shows the picture at (pixels, the picture unturned): frames are made at most that large (and at most 2560 on the long edge).</summary>
    void SetViewSize(int width, int height);

    /// <summary>Ends the player: its thread frees what it opened. Waits at most 2 s, on the thread pool.</summary>
    Task StopAsync();
}

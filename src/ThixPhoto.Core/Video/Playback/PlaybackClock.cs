using System.Diagnostics;

namespace ThixPhoto.Core.Video.Playback;

/// <summary>A monotonic time in seconds: the player's wall clock when there is no sound, and the time a <see cref="NullAudioOutput"/> plays by.</summary>
public interface IPlaybackClock
{
    double Seconds { get; }
}

/// <summary>The real time.</summary>
public sealed class WallClock : IPlaybackClock
{
    public static readonly WallClock Instance = new();

    private readonly long _start = Stopwatch.GetTimestamp();

    public double Seconds => Stopwatch.GetElapsedTime(_start).TotalSeconds;
}

/// <summary>A time the test moves (<see cref="Advance"/>): the player is deterministic with it.</summary>
public sealed class ManualClock : IPlaybackClock
{
    private long _ticks;

    public double Seconds => Interlocked.Read(ref _ticks) / (double)TimeSpan.TicksPerSecond;

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);

    public void Advance(int milliseconds) => Advance(TimeSpan.FromMilliseconds(milliseconds));
}

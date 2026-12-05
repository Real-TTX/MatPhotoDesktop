using System.Collections.Concurrent;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Video;
using ThixPhoto.Core.Video.Playback;

namespace ThixPhoto.Tests;

/// <summary>
/// The player (<see cref="FfmpegVideoPlayer"/>) with a <see cref="ManualClock"/> and a <see cref="NullAudioOutput"/> that plays by it: frames in order, the
/// range and its end, the loop, frame steps (also VFR), seeks while playing and while dragging, many openings and stops, a stop from its own event, a read that
/// hangs, no sound device, sound only. OpenAL itself runs with its <c>null</c> driver (no speakers on a runner).
/// </summary>
public sealed class PlayerTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly ManualClock _clock = new();
    private readonly ConcurrentQueue<int> _frames = new();
    private readonly List<FfmpegVideoPlayer> _players = [];

    public void Dispose()
    {
        foreach (var player in _players)
        {
            player.StopAsync().GetAwaiter().GetResult();
        }

        _data.Dispose();
    }

    [VideoFact]
    public async Task It_opens_on_the_first_frame_and_plays_the_frames_in_order_by_the_sound()
    {
        var player = await OpenAsync("h264-aac.mov");
        Assert.Equal(PlayerState.Ready, player.State);
        Assert.Equal([0], _frames.ToArray());
        Assert.True(player.HasSound);
        Assert.False(player.NoAudioDevice);
        Assert.Equal((0, 3000), player.Range);

        player.Play();
        await PlayForAsync(player, 1000);

        var times = _frames.ToArray();
        Assert.Equal(times.Order(), times);
        Assert.Equal(times.Distinct().Count(), times.Length);
        Assert.InRange(player.PositionMs, 900, 1060);
        Assert.InRange(times.Length, 20, 27);
        Assert.True(player.Diagnostics.AudioClock);

        player.Pause();
        await WaitAsync(() => player.State == PlayerState.Paused);
        var paused = player.PositionMs;
        _clock.Advance(500);
        await Task.Delay(100);
        Assert.Equal(paused, player.PositionMs);
    }

    [VideoFact]
    public async Task The_range_of_the_edit_is_played_and_ends_paused_then_starts_again_at_its_start()
    {
        var player = await OpenAsync("h264-aac.mov", new VideoEdit { TrimStartMs = 1000, TrimEndMs = 2000 });
        Assert.Equal((1000, 2000), player.Range);
        Assert.Equal(1000, player.PositionMs);

        player.Play();
        await PlayForAsync(player, 1400, until: () => player.State == PlayerState.Ended);
        Assert.Equal(PlayerState.Ended, player.State);
        Assert.InRange(_frames.Max(), 1920, 1999);

        _frames.Clear();
        player.Play();
        await WaitAsync(() => player.State == PlayerState.Playing);
        Assert.Equal(1000, _frames.First());
    }

    [VideoFact]
    public async Task The_end_of_the_range_comes_when_the_clock_reaches_it_not_a_frame_before()
    {
        var player = await OpenAsync("h264-aac.mov", new VideoEdit { TrimStartMs = 1000, TrimEndMs = 1500 });
        player.Play();

        // the last frame of the range (1.48 s) is on the screen before the clock reaches 1.5 s – the range is not over yet
        await PlayForAsync(player, 490);
        await Task.Delay(150);
        Assert.Equal(PlayerState.Playing, player.State);
        Assert.InRange(_frames.Max(), 1440, 1480);
        await PlayForAsync(player, 200, until: () => player.State == PlayerState.Ended);
        Assert.Equal(PlayerState.Ended, player.State);
        Assert.Equal(1480, _frames.Max());
    }

    [VideoFact]
    public async Task A_view_that_throws_or_leaves_while_playing_never_ends_the_player()
    {
        var player = new FfmpegVideoPlayer(() => VideoFixtures.Open("h264-aac.mov"), VideoEdit.Empty, _clock, () => new NullAudioOutput(_clock, hasDevice: true));
        _players.Add(player);
        var frames = 0;
        EventHandler<VideoFrame> throwing = (_, _) =>
        {
            frames++;
            throw new InvalidOperationException("a broken view");
        };
        player.FrameReady += throwing;
        player.StateChanged += (_, _) => throw new InvalidOperationException("a broken view");
        player.Open();
        await WaitAsync(() => player.State == PlayerState.Ready);
        player.Play();

        // the view goes and comes back on another thread while frames are being shown
        using var stop = new CancellationTokenSource();
        var churn = Task.Run(() =>
        {
            EventHandler<VideoFrame> handler = (_, frame) => frame.Release();
            while (!stop.IsCancellationRequested)
            {
                player.FrameReady += handler;
                player.FrameReady -= handler;
            }
        });
        await PlayForAsync(player, 1500);
        await stop.CancelAsync();
        await churn;

        Assert.Equal(PlayerState.Playing, player.State);
        Assert.False(player.Ended.IsCompleted);
        Assert.True(frames > 10);
    }

    [VideoFact]
    public async Task The_loop_goes_back_to_the_start_of_the_range()
    {
        var player = await OpenAsync("h264-aac.mov", new VideoEdit { TrimStartMs = 1000, TrimEndMs = 1600 });
        player.SetLoop(true);
        player.Play();
        await PlayForAsync(player, 1000);

        var times = _frames.ToArray();
        Assert.Contains(times.Skip(1), time => time == 1000);
        Assert.All(times, time => Assert.InRange(time, 1000, 1599));
        Assert.Equal(PlayerState.Playing, player.State);
    }

    [VideoFact]
    public async Task Frame_steps_go_one_frame_on_and_back_also_with_a_variable_frame_rate()
    {
        var player = await OpenAsync("h264-aac.mov");
        foreach (var (step, expected) in new[] { (1, 40), (1, 80), (-1, 40), (-1, 0), (-1, 0) })
        {
            player.Step(step);
            await WaitAsync(() => player.PositionMs == expected && player.State == PlayerState.Paused);
        }

        var vfr = await OpenAsync("h264-vfr.mp4");
        vfr.Seek(600);
        await WaitAsync(() => vfr.PositionMs == 600);
        foreach (var (step, expected) in new[] { (-1, 480), (-1, 400), (1, 480), (1, 600), (1, 680) })
        {
            vfr.Step(step);
            await WaitAsync(() => vfr.PositionMs == expected, $"step {step} to {expected}, at {vfr.PositionMs}");
        }
    }

    [VideoFact]
    public async Task A_seek_while_playing_starts_anew_there_and_dragging_goes_to_keyframes()
    {
        var player = await OpenAsync("h264-aac.mov");
        player.Play();
        await PlayForAsync(player, 300);
        player.Seek(2000);
        await WaitAsync(() => player.PositionMs >= 2000);
        _frames.Clear();
        await PlayForAsync(player, 400);
        Assert.All(_frames, time => Assert.InRange(time, 2000, 2500));

        player.Pause();
        player.Seek(1777, exact: false);
        await WaitAsync(() => player.PositionMs == 1200, $"at {player.PositionMs}");
        player.Seek(1777);
        await WaitAsync(() => player.PositionMs == 1800, $"at {player.PositionMs}");
    }

    [VideoFact]
    public async Task Fifty_openings_and_stops_end_every_thread()
    {
        for (var round = 0; round < 50; round++)
        {
            var player = new FfmpegVideoPlayer(() => VideoFixtures.Open("h263-amr.3gp"), VideoEdit.Empty, _clock, () => new NullAudioOutput(_clock));
            player.FrameReady += (_, frame) => frame.Release();
            player.Open();
            if (round % 2 == 0)
            {
                await WaitAsync(() => player.State == PlayerState.Ready);
                player.Play();
            }

            // StopAsync gives a thread 2 s before it lets it go; every thread ends all the same (a busy runner may take longer)
            await player.StopAsync();
            await player.Ended.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [VideoFact]
    public async Task A_stop_from_the_players_own_event_does_not_wait_for_itself()
    {
        var player = new FfmpegVideoPlayer(() => VideoFixtures.Open("h264-aac.mov"), VideoEdit.Empty, _clock, () => new NullAudioOutput(_clock));
        Task? stopping = null;
        player.FrameReady += (_, frame) =>
        {
            frame.Release();
            stopping ??= player.StopAsync();
        };
        player.Open();

        await WaitAsync(() => stopping is not null);
        await stopping!.WaitAsync(TimeSpan.FromSeconds(5));
        await player.Ended.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [VideoFact]
    public async Task A_stop_while_a_read_hangs_returns_and_frees_nothing_under_the_thread()
    {
        using var release = new ManualResetEventSlim();
        var bytes = await File.ReadAllBytesAsync(VideoFixtures.Path("h264-aac.mov"));
        var player = new FfmpegVideoPlayer(() => VideoInput.FromStream(new HangingStream(bytes, release), "hangs.mov"), VideoEdit.Empty, _clock,
            () => new NullAudioOutput(_clock));
        player.Open();
        await Task.Delay(200);
        Assert.Equal(PlayerState.Opening, player.State);

        var started = DateTime.UtcNow;
        await player.StopAsync();
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
        Assert.False(player.Ended.IsCompleted);

        // the read returns: the thread frees what it opened and ends
        release.Set();
        await player.Ended.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [VideoFact]
    public async Task Without_a_sound_device_the_video_plays_by_the_wall_clock_and_says_so()
    {
        var player = await OpenAsync("h264-aac.mov", audio: () => throw new InvalidOperationException("no device"));
        Assert.True(player.NoAudioDevice);
        player.Play();
        await PlayForAsync(player, 600);
        Assert.InRange(player.PositionMs, 500, 660);
        Assert.False(player.Diagnostics.AudioClock);

        // the edit removes the sound: no sound, no question of a device
        var muted = await OpenAsync("h264-aac.mov", new VideoEdit { Mute = true });
        Assert.False(muted.HasSound);
        Assert.False(muted.NoAudioDevice);
    }

    [VideoFact]
    public async Task A_sound_without_a_picture_plays_and_ends()
    {
        var player = await OpenAsync("amr-audio-only.3gp");
        Assert.True(player.HasSound);
        Assert.Null(player.Facts!.VideoCodec);
        player.Play();
        // no frames: steps of 100 ms (the sound's turns wait 40 ms each)
        await PlayForAsync(player, 2500, until: () => player.State == PlayerState.Ended, stepMs: 100);
        Assert.Equal(PlayerState.Ended, player.State);
        Assert.Empty(_frames);
    }

    [VideoFact]
    public async Task OpenAl_plays_through_its_null_driver_and_its_clock_goes_on_and_never_back()
    {
        Environment.SetEnvironmentVariable("ALSOFT_DRIVERS", "null");
        var output = await Task.Factory.StartNew(OpenAlAudioOutput.TryCreate, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.True(output is not null, OpenAlAudioOutput.Problem);
        using (output)
        {
            output.Queue(new short[IAudioOutput.Rate * 2]);
            output.Play();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var played = new List<long>();
            for (var turn = 0; turn < 40; turn++)
            {
                output.Pump();
                played.Add(output.PlayedFrames);
                await Task.Delay(10);
            }

            // it goes on, never back, and never faster than the time that passed (a busy runner may take longer than 40 × 10 ms)
            var elapsed = watch.ElapsedMilliseconds;
            Assert.Equal(played.Order(), played);
            Assert.True(played[^1] > IAudioOutput.Rate / 20, $"played {played[^1]}");
            Assert.True(played[^1] <= (elapsed + 100) * IAudioOutput.Rate / 1000, $"played {played[^1]} in {elapsed} ms");
            output.Flush();
            Assert.Equal(0, output.PlayedFrames);

            // the device was opened again meanwhile: this output calls nothing any more (its ids may be another output's) and counts as lost
            OpenAl.NewGenerationForTests();
            output.Pump();
            Assert.True(output.IsLost);
        }
    }

    private async Task<FfmpegVideoPlayer> OpenAsync(string fixture, VideoEdit? edit = null, Func<IAudioOutput?>? audio = null)
    {
        _frames.Clear();
        var player = new FfmpegVideoPlayer(() => VideoFixtures.Open(fixture), edit ?? VideoEdit.Empty, _clock, audio ?? (() => new NullAudioOutput(_clock, hasDevice: true)));
        _players.Add(player);
        player.FrameReady += (_, frame) =>
        {
            _frames.Enqueue(frame.TimeMs);
            frame.Release();
        };
        player.Open();
        await WaitAsync(() => player.State is PlayerState.Ready or PlayerState.Failed);
        Assert.Equal(PlayerState.Ready, player.State);
        return player;
    }

    /// <summary>
    /// Moves the clock on in steps of 20 ms once the player plays, each time waiting until its thread has turned on the new time. Nothing moves the
    /// ManualClock meanwhile, so a busy machine only makes it slower, never different: what is asserted is the media time, not how fast it went.
    /// </summary>
    private async Task PlayForAsync(FfmpegVideoPlayer player, int milliseconds, Func<bool>? until = null, int stepMs = 20)
    {
        await WaitAsync(() => player.State is PlayerState.Playing or PlayerState.Ended or PlayerState.Failed, "the player did not start");
        for (var elapsed = 0; elapsed < milliseconds && until?.Invoke() != true;)
        {
            var step = Math.Min(stepMs, milliseconds - elapsed);
            _clock.Advance(step);
            elapsed += step;
            await TurnedAsync(player);
        }
    }

    /// <summary>
    /// Waits (10 s at most) until the player's thread made three turns more – at least two whole ones after the clock moved, which show the frame that is
    /// due (one at most: a frame lasts longer than a step) – or stopped playing.
    /// </summary>
    private static async Task TurnedAsync(FfmpegVideoPlayer player)
    {
        var turns = player.Turns;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (player.State == PlayerState.Playing && player.Turns < turns + 3 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(1);
        }
    }

    /// <summary>Waits for a state of the player (10 s at most: a busy runner may be slow, the state comes all the same).</summary>
    private static async Task WaitAsync(Func<bool> condition, string? what = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(5);
        }

        Assert.True(condition(), what ?? "the player did not get there");
    }

    /// <summary>A stream that gives its first 4 KB and then hangs until released.</summary>
    private sealed class HangingStream(byte[] bytes, ManualResetEventSlim release) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position >= 4096)
            {
                release.Wait();
            }

            return base.Read(buffer, offset, Math.Min(count, (int)Math.Max(1, 4096 - Position)));
        }
    }
}

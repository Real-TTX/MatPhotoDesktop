using MatPhoto.Core.Models;
using MatPhoto.Core.Video.Playback;

namespace MatPhoto.Tests;

/// <summary>
/// The sound of the player is the sound of the file: what <see cref="FfmpegVideoPlayer"/> hands its output (48 kHz stereo, what OpenAL plays) is recorded
/// and its tone measured – the 3GPs of old phones (AMR-NB at 8 kHz, AAC at 22 kHz, mono) like the others. A decoder that is missing or a resampler that turns
/// the sound into silence or noise fails here, not only at the speakers.
/// </summary>
public sealed class SoundTests : IDisposable
{
    private readonly ManualClock _clock = new();
    private readonly List<FfmpegVideoPlayer> _players = [];

    public void Dispose()
    {
        foreach (var player in _players)
        {
            player.StopAsync().GetAwaiter().GetResult();
        }
    }

    [VideoTheory]
    [InlineData("h263-amr.3gp", "amr_nb", 440, 0.1)] // the quiet tone under its beeps of 1000 Hz
    [InlineData("amr-audio-only.3gp", "amr_nb", 440, 0.5)]
    [InlineData("h263-aac.3gp", "aac", 440, 0.5)]
    [InlineData("mpeg4-amr.3gp", "amr_nb", 880, 0.5)]
    [InlineData("h264-aac.mov", "aac", 440, 0.5)]
    public async Task The_sound_of_a_video_reaches_the_output_as_its_tone(string fixture, string codec, int hertz, double share)
    {
        var output = new RecordingAudioOutput(_clock);
        var player = new FfmpegVideoPlayer(() => VideoFixtures.Open(fixture), VideoEdit.Empty, _clock, () => output);
        _players.Add(player);
        player.FrameReady += (_, frame) => frame.Release();
        player.Open();
        await WaitAsync(() => player.State is PlayerState.Ready or PlayerState.Failed);
        Assert.Equal(PlayerState.Ready, player.State);
        Assert.True(player.HasSound);
        Assert.Equal(codec, player.Facts!.AudioCodec);

        player.Play();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (player.State != PlayerState.Ended && output.Recorded.Count < IAudioOutput.Rate * 2 * 3 / 2 && DateTime.UtcNow < deadline)
        {
            _clock.Advance(20);
            await Task.Delay(2);
        }

        // at least 1.5 s of sound (stereo samples), both channels the same mono tone
        var samples = output.Recorded.ToArray();
        Assert.True(samples.Length >= IAudioOutput.Rate * 3, $"{samples.Length / 2} frames of sound");
        var left = new double[IAudioOutput.Rate];
        var right = new double[IAudioOutput.Rate];
        var start = IAudioOutput.Rate / 4;
        for (var i = 0; i < left.Length; i++)
        {
            left[i] = samples[(start + i) * 2] / 32768.0;
            right[i] = samples[(start + i) * 2 + 1] / 32768.0;
        }

        var rms = Math.Sqrt(left.Average(x => x * x));
        Assert.True(rms > 0.02, $"the sound is silent (RMS {rms:0.0000})");
        Assert.Equal(rms, Math.Sqrt(right.Average(x => x * x)), 3);

        // the tone of the file carries a large part of the energy (a wrong rate or layout would move it or turn it into noise)
        var tone = Goertzel(left, hertz) / Energy(left);
        var octave = Goertzel(left, hertz * 2) / Energy(left);
        Assert.True(tone > share, $"{hertz} Hz has {tone:P0} of the sound");
        Assert.True(tone > octave * 4, $"{hertz} Hz {tone:P0}, {hertz * 2} Hz {octave:P0}");
    }

    /// <summary>The share of the power at <paramref name="hertz"/> (one bin of a DFT over the whole window, normalized like <see cref="Energy"/>).</summary>
    private static double Goertzel(double[] x, double hertz)
    {
        var w = 2 * Math.PI * hertz / IAudioOutput.Rate;
        var coefficient = 2 * Math.Cos(w);
        double s1 = 0, s2 = 0;
        foreach (var value in x)
        {
            var s0 = value + coefficient * s1 - s2;
            s2 = s1;
            s1 = s0;
        }

        var power = s1 * s1 + s2 * s2 - coefficient * s1 * s2;
        return 2 * power / x.Length;
    }

    private static double Energy(double[] x) => x.Sum(v => v * v);

    private static async Task WaitAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(5);
        }
    }

    /// <summary>A <see cref="NullAudioOutput"/> with a device that keeps every sample queued (also over the flush at the end).</summary>
    private sealed class RecordingAudioOutput(IPlaybackClock clock) : IAudioOutput
    {
        private readonly NullAudioOutput _inner = new(clock, hasDevice: true);
        private readonly List<short> _recorded = [];

        public List<short> Recorded
        {
            get
            {
                lock (_recorded)
                {
                    return [.. _recorded];
                }
            }
        }

        public bool HasDevice => true;

        public bool IsLost => false;

        public long PlayedFrames => _inner.PlayedFrames;

        public long QueuedFrames => _inner.QueuedFrames;

        public void Queue(short[] samples)
        {
            lock (_recorded)
            {
                _recorded.AddRange(samples);
            }

            _inner.Queue(samples);
        }

        public void Pump() => _inner.Pump();

        public void Play() => _inner.Play();

        public void Pause() => _inner.Pause();

        public void Flush() => _inner.Flush();

        public void SetVolume(float volume) => _inner.SetVolume(volume);

        public void SetMuted(bool muted) => _inner.SetMuted(muted);

        public void Dispose() => _inner.Dispose();
    }
}

using System.Diagnostics;
using System.Globalization;
using System.Text;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Video;
using ThixPhoto.Core.Video.Playback;

namespace ThixPhoto.Tests;

/// <summary>
/// The A/V sync by measurement, not by ear – only with <c>THIXPHOTO_VIDEO_SYNC=&lt;folder&gt;</c> and run alone (OpenAL's device is opened once per process):
/// OpenAL Soft writes what it plays into a WAV file (its <c>wave</c> driver, in real time), the player plays <c>h263-amr.3gp</c> by the real clock, and the
/// report compares when each white flash frame was handed to the view with when its beep went out (both are at 0.6 s, 1.6 s, 2.6 s of the fixture).
/// <c>THIXPHOTO_VIDEO_SAMPLE=&lt;file&gt;</c> plays another file the same way (the research's <c>sample-h263-amr.3gp</c>) and reports its sound.
/// </summary>
public sealed class VideoSyncReport
{
    [VideoFact]
    public async Task The_flashes_of_the_picture_and_the_beeps_of_the_sound_go_out_together()
    {
        var folder = Environment.GetEnvironmentVariable("THIXPHOTO_VIDEO_SYNC");
        if (string.IsNullOrEmpty(folder))
        {
            return;
        }

        Directory.CreateDirectory(folder);
        var wave = Path.Combine(folder, "sync.wav");
        var config = Path.Combine(folder, "alsoft.ini");
        await File.WriteAllTextAsync(config, $"[general]\ndrivers=wave\n[wave]\nfile={wave.Replace('\\', '/')}\n");
        Environment.SetEnvironmentVariable("ALSOFT_CONF", config);
        Environment.SetEnvironmentVariable("ALSOFT_DRIVERS", null);
        var report = new StringBuilder();

        var flashes = await PlayAsync(VideoFixtures.Path("h263-amr.3gp"), report);
        var opened = OpenAl.OpenedAt;
        var (rate, samples) = ReadWave(wave);
        var beeps = Onsets(rate, samples, threshold: 0.3);
        report.AppendLine(CultureInfo.InvariantCulture, $"device opened at {Ms(opened):0.0} ms; {samples.Length / (double)rate:0.00} s recorded");
        report.AppendLine(CultureInfo.InvariantCulture, $"flash frames handed to the view (wall ms): {string.Join(", ", flashes.Select(flash => $"{flash.Wall:0}@{flash.Media}"))}");
        var beepWall = beeps.Select(seconds => Ms(opened) + seconds * 1000).ToList();
        report.AppendLine(CultureInfo.InvariantCulture, $"beeps heard (wall ms): {string.Join(", ", beepWall.Select(ms => ms.ToString("0", CultureInfo.InvariantCulture)))}");
        var offsets = flashes.Select(flash => beepWall.Count == 0 ? double.NaN : beepWall.MinBy(beep => Math.Abs(beep - flash.Wall)) - flash.Wall).ToList();
        report.AppendLine(CultureInfo.InvariantCulture, $"sound minus picture (ms): {string.Join(", ", offsets.Select(offset => offset.ToString("0", CultureInfo.InvariantCulture)))}");

        if (Environment.GetEnvironmentVariable("THIXPHOTO_VIDEO_SAMPLE") is { Length: > 0 } sample)
        {
            var before = ReadWave(wave).Samples.Length;
            await PlayAsync(sample, report);
            var after = ReadWave(wave).Samples;
            var played = after[before..];
            var loud = played.Count(value => Math.Abs(value) > 0.01) / (double)rate;
            var peak = played.Length == 0 ? 0 : played.Max(Math.Abs);
            report.AppendLine(CultureInfo.InvariantCulture, $"{Path.GetFileName(sample)}: {loud:0.00} s of sound above 1 %, peak {peak:0.000}");
        }

        await File.WriteAllTextAsync(Path.Combine(folder, "sync-report.txt"), report.ToString());
        Assert.Equal(3, flashes.Count);
        Assert.Equal(3, beeps.Count);
        Assert.All(offsets, offset => Assert.InRange(offset, -80, 80));
    }

    /// <summary>
    /// The real sound device of this computer – only with <c>THIXPHOTO_VIDEO_DEVICE=&lt;video file&gt;</c> and alone: the player plays the file through OpenAL's
    /// default device by the real clock; the report says which device, whether the sound's clock ran (what the device took) and the picture's drift.
    /// </summary>
    [VideoFact]
    public async Task The_sound_device_of_this_computer_plays_a_video()
    {
        if (Environment.GetEnvironmentVariable("THIXPHOTO_VIDEO_DEVICE") is not { Length: > 0 } file)
        {
            return;
        }

        Environment.SetEnvironmentVariable("ALSOFT_DRIVERS", null);
        var report = new StringBuilder();
        var started = Stopwatch.GetTimestamp();
        await PlayAsync(file, report);
        report.AppendLine(CultureInfo.InvariantCulture, $"device \"{OpenAl.DeviceName}\", problem {OpenAlAudioOutput.Problem ?? "none"}, wall {Stopwatch.GetElapsedTime(started).TotalSeconds:0.00} s");
        await File.WriteAllTextAsync(Path.ChangeExtension(file, ".device-report.txt"), report.ToString());
    }

    private static double Ms(long timestamp) => timestamp * 1000.0 / Stopwatch.Frequency;

    private static async Task<List<(double Wall, int Media)>> PlayAsync(string file, StringBuilder report)
    {
        var flashes = new List<(double Wall, int Media)>();
        var player = new FfmpegVideoPlayer(() => VideoInput.FromFile(file), VideoEdit.Empty);
        var wasBright = false;
        player.FrameReady += (_, frame) =>
        {
            var now = Ms(Stopwatch.GetTimestamp());
            long sum = 0;
            for (var index = 0; index < frame.Pixels.Length; index += 4)
            {
                sum += frame.Pixels[index] + frame.Pixels[index + 1] + frame.Pixels[index + 2];
            }

            var bright = sum / (frame.Pixels.Length / 4.0) / 3 > 240;
            if (bright && !wasBright)
            {
                flashes.Add((now, frame.TimeMs));
            }

            wasBright = bright;
            frame.Release();
        };
        player.Open();
        for (var wait = 0; wait < 500 && player.State == PlayerState.Opening; wait++)
        {
            await Task.Delay(10);
        }

        player.Play();
        for (var wait = 0; wait < 1500 && player.State != PlayerState.Ended && player.State != PlayerState.Failed; wait++)
        {
            await Task.Delay(10);
        }

        report.AppendLine(CultureInfo.InvariantCulture,
            $"{Path.GetFileName(file)}: {player.State}, sound {player.HasSound}, no device {player.NoAudioDevice}, {player.Diagnostics}");
        await player.StopAsync();
        await Task.Delay(300);
        return flashes;
    }

    /// <summary>The samples of a WAV file OpenAL is still writing (its header sizes may be zero): the first channel, as −1…1.</summary>
    private static (int Rate, float[] Samples) ReadWave(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        var rate = BitConverter.ToInt32(bytes, 24);
        var channels = BitConverter.ToInt16(bytes, 22);
        var bits = BitConverter.ToInt16(bytes, 34);
        var data = 12;
        while (data + 8 <= bytes.Length && Encoding.ASCII.GetString(bytes, data, 4) != "data")
        {
            data += 8 + BitConverter.ToInt32(bytes, data + 4);
        }

        data += 8;
        var frame = channels * bits / 8;
        var count = (bytes.Length - data) / frame;
        var samples = new float[count];
        for (var index = 0; index < count; index++)
        {
            var offset = data + index * frame;
            samples[index] = bits switch
            {
                8 => (bytes[offset] - 128) / 128f,
                16 => BitConverter.ToInt16(bytes, offset) / 32768f,
                32 => BitConverter.ToSingle(bytes, offset),
                _ => 0,
            };
        }

        return (rate, samples);
    }

    /// <summary>Where the sound gets loud (the beeps), in seconds from the start of the recording.</summary>
    private static List<double> Onsets(int rate, float[] samples, double threshold)
    {
        var window = rate / 200;
        var onsets = new List<double>();
        var loud = false;
        var maxRms = 0.0;
        var rms = new List<double>();
        for (var start = 0; start + window <= samples.Length; start += window)
        {
            var sum = 0.0;
            for (var index = start; index < start + window; index++)
            {
                sum += samples[index] * samples[index];
            }

            rms.Add(Math.Sqrt(sum / window));
            maxRms = Math.Max(maxRms, rms[^1]);
        }

        for (var index = 0; index < rms.Count; index++)
        {
            var isLoud = rms[index] > maxRms * threshold * 1.5;
            if (isLoud && !loud)
            {
                onsets.Add(index * window / (double)rate);
            }

            loud = isLoud;
        }

        return onsets;
    }
}

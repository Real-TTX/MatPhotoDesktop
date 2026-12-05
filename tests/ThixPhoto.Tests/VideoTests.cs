using System.Security.Cryptography;
using SkiaSharp;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Video;

namespace ThixPhoto.Tests;

/// <summary>
/// The video engine (FFmpeg through FFmpeg.AutoGen) against the shared fixtures: loading, probe, exact frames, SAR, rotation, colours, interlacing, the strip,
/// broken files, the input (umlauts, sharing, deadline, watchdog), FFmpeg's log and the crash guard. The rules of <see cref="VideoEdit"/> need no engine.
/// </summary>
public sealed class VideoTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose()
    {
        VideoCrashGuard.ResetForTests();
        _data.Dispose();
    }

    // ---- the rules of the format (no engine) --------------------------------------------------------------------------

    [Theory]
    [InlineData(0, null, null, 6000, 0, 6000, 1000)]
    [InlineData(0, null, null, 2000, 0, 2000, 0)]
    [InlineData(0, null, null, 2001, 0, 2001, 1000)]
    [InlineData(1000, 4000, 2500, 6000, 1000, 4000, 2500)]
    [InlineData(1000, 4000, 4000, 6000, 1000, 4000, 2000)]
    [InlineData(1000, 2500, null, 6000, 1000, 2500, 1000)]
    [InlineData(1000, 9000, null, 6000, 1000, 6000, 2000)]
    [InlineData(5990, 9000, null, 6000, 0, 6000, 1000)]
    [InlineData(1000, 1099, null, 6000, 0, 6000, 1000)]
    [InlineData(1000, 1100, null, 6000, 1000, 1100, 1000)]
    [InlineData(7000, null, 500, 6000, 0, 6000, 500)]
    public void The_range_and_the_poster_follow_the_reading_rules(int start, int? end, int? poster, int duration, int rangeStart, int rangeEnd, int posterMs)
    {
        var edit = new VideoEdit { TrimStartMs = start, TrimEndMs = end, PosterTimeMs = poster };

        Assert.Equal((rangeStart, rangeEnd), edit.Range(duration));
        Assert.Equal(posterMs, edit.PosterMs(duration));
    }

    [Fact]
    public void The_licences_of_the_video_natives_ship_inside_the_program_with_the_release_of_their_source()
    {
        var names = VideoLicenses.Texts().Select(license => license.Name).ToList();
        Assert.Contains("FFmpeg-COPYING.LGPLv2.1", names);
        Assert.Contains("OpenAL-Soft-COPYING", names);
        Assert.Contains("zlib-LICENSE", names);
        Assert.Contains("FFmpeg.AutoGen-LICENSE", names);
        Assert.All(VideoLicenses.Texts(), license => Assert.True(license.Text.Length > 200, license.Name));
        Assert.Equal("video-natives-n9.1-2", VideoLicenses.ReleaseTag);
        Assert.EndsWith("/releases/tag/video-natives-n9.1-2", VideoLicenses.ReleaseUrl, StringComparison.Ordinal);
        Assert.Contains("THIXPHOTO_VIDEO_LIBS", VideoLicenses.Notice, StringComparison.Ordinal);
        Assert.Contains("LGPL 2.1", VideoLicenses.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public void The_stamp_of_a_video_is_empty_unedited_and_changes_with_every_edit()
    {
        Assert.Equal("", VideoEdit.Empty.Stamp(0, false));
        Assert.Equal("", VideoEdit.Empty.Stamp(4, false));
        var stamps = new[]
        {
            VideoEdit.Empty.Stamp(1, false),
            VideoEdit.Empty.Stamp(0, true),
            new VideoEdit { Mute = true }.Stamp(0, false),
            new VideoEdit { TrimStartMs = 1000 }.Stamp(0, false),
            new VideoEdit { TrimEndMs = 1000 }.Stamp(0, false),
            new VideoEdit { PosterTimeMs = 1000 }.Stamp(0, false),
        };
        Assert.All(stamps, stamp => Assert.Equal(12, stamp.Length));
        Assert.Equal(stamps.Length, stamps.Distinct().Count());
    }

    [Fact]
    public void The_fixtures_are_the_shared_bytes()
    {
        foreach (var line in File.ReadAllLines(VideoFixtures.Path("SHA256SUMS")).Where(line => line.Length > 0))
        {
            var hash = line[..64];
            var name = line[64..].TrimStart(' ', '*');
            Assert.Equal(hash, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(VideoFixtures.Path(name)))));
            Assert.True(new FileInfo(VideoFixtures.Path(name)).Length <= 300 * 1024, name);
        }

        // the sample video of the app is the fixture h263-amr.3gp
        var sample = Path.Combine(_data.Folder, "sample", ThixPhoto.Core.Business.SamplePhotos.VideoName);
        ThixPhoto.Core.Business.SamplePhotos.WriteVideo(sample);
        Assert.Equal(File.ReadAllBytes(VideoFixtures.Path("h263-amr.3gp")), File.ReadAllBytes(sample));
    }

    // ---- loading -----------------------------------------------------------------------------------------------------

    [VideoFact]
    public void The_engine_is_FFmpeg_of_major_63_under_the_LGPL()
    {
        Assert.True(VideoSupport.IsAvailable, VideoSupport.Error);
        Assert.Null(VideoSupport.Error);
        Assert.StartsWith("LGPL", VideoSupport.License, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(VideoSupport.LibraryFolder!, VideoSupport.FileName("avformat", VideoSupport.Major))));
        Assert.Equal(VideoSupport.Major, (int)(FFmpeg.AutoGen.ffmpeg.avformat_version() >> 16));
    }

    [Fact]
    public void The_libraries_are_looked_for_first_where_the_variable_says_then_in_the_data_folder_then_beside_the_program()
    {
        var candidates = VideoSupport.Candidates().ToList();
        var own = Environment.GetEnvironmentVariable("THIXPHOTO_VIDEO_LIBS");
        var data = candidates.IndexOf(Path.Combine(AppPaths.DataDirectory, "video-libs"));
        Assert.Equal(string.IsNullOrEmpty(own) ? 0 : 1, data);
        Assert.Contains(AppContext.BaseDirectory, candidates);
        Assert.Contains(candidates, folder => folder.EndsWith(Path.Combine("runtimes", System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier, "native"), StringComparison.Ordinal));
        Assert.True(data < candidates.IndexOf(AppContext.BaseDirectory));
    }

    // ---- probe ------------------------------------------------------------------------------------------------------

    [VideoFact]
    public void The_probe_reads_length_display_size_rotation_codecs_and_start_of_every_fixture()
    {
        var expected = new (string File, int Duration, int Width, int Height, int Quarters, string? Video, string? Audio)[]
        {
            ("h263-amr.3gp", 3000, 176, 144, 0, "h263", "amr_nb"),
            ("h263v1-sar1211.3gp", 2000, 192, 144, 0, "h263", "amr_nb"),
            ("mjpeg-pcm.avi", 2000, 320, 180, 0, "mjpeg", "pcm_u8"),
            ("h264-aac.mov", 3000, 320, 180, 0, "h264", "aac"),
            ("h264-rot-90.mp4", 1000, 180, 320, 1, "h264", "aac"),
            ("h264-rot90.mp4", 1000, 180, 320, 3, "h264", "aac"),
            ("h264-rot180.mp4", 1000, 320, 180, 2, "h264", "aac"),
            ("h264-noaudio.mp4", 1000, 320, 180, 0, "h264", null),
            ("amr-audio-only.3gp", 2000, 0, 0, 0, null, "amr_nb"),
            ("wmv2-wma2.wmv", 2092, 320, 240, 0, "wmv2", "wmav2"),
            ("h264-interlaced.mts", 2005, 320, 180, 0, "h264", "ac3"),
            ("vp8-opus-noduration.webm", 2000, 320, 180, 0, "vp8", "opus"),
        };
        foreach (var (file, duration, width, height, quarters, video, audio) in expected)
        {
            using var input = VideoFixtures.Open(file);
            var facts = VideoProbe.Read(input);
            Assert.False(facts.Failed, $"{file}: {facts.Error}");
            Assert.InRange(facts.DurationMs, duration - 70, duration + 70);
            Assert.Equal((width, height, quarters), (facts.Width, facts.Height, facts.FileQuarters));
            Assert.Equal(video, facts.VideoCodec);
            Assert.Equal(audio, facts.AudioCodec);
        }

        using (var phone = VideoFixtures.Open("h263v1-sar1211.3gp"))
        {
            var facts = VideoProbe.Read(phone);
            Assert.Equal((176, 144, 12, 11), (facts.CodedWidth, facts.CodedHeight, facts.SarNum, facts.SarDen));
            Assert.Equal(15, facts.FrameRate);
            Assert.Equal(8000, facts.AudioSampleRate);
        }

        using (var mts = VideoFixtures.Open("h264-interlaced.mts"))
        {
            var facts = VideoProbe.Read(mts);
            Assert.InRange(facts.StartTimeMs, 1400, 1500);
            Assert.True(facts.Interlaced);
        }
    }

    [VideoFact]
    public void A_broken_or_empty_file_fails_with_a_reason_and_FFmpeg_says_why_in_the_log()
    {
        VideoLog.ResetLimitForTests();
        var written = VideoLog.Written;
        foreach (var file in new[] { "truncated.mov", "empty.mp4" })
        {
            using var input = VideoFixtures.Open(file);
            var facts = VideoProbe.Read(input);
            Assert.True(facts.Failed, file);
            Assert.False(string.IsNullOrEmpty(facts.Error));
            using var again = VideoFixtures.Open(file);
            Assert.Throws<VideoDecodeException>(() => VideoFrames.Read(again, 0, 100));
        }

        Assert.True(VideoLog.Written > written);
        Assert.Contains(Directory.GetFiles(AppPaths.LogDirectory).SelectMany(File.ReadAllLines), line => line.Contains("FFmpeg:", StringComparison.Ordinal));
    }

    // ---- frames -----------------------------------------------------------------------------------------------------

    [VideoFact]
    public void An_exact_seek_lands_on_the_first_frame_at_the_time_minus_a_millisecond()
    {
        // H.264 with keyframes at 0, 1.2 and 2.4 s: every position decodes forward from the keyframe before it
        foreach (var at in new[] { 0, 333, 520, 999, 1200, 1230, 1777, 2950 })
        {
            using var input = VideoFixtures.Open("h264-aac.mov");
            using var frame = VideoFrames.Read(input, at, 0, out var frameMs);
            var expected = (int)Math.Ceiling((at - 1) / 40.0) * 40;
            Assert.Equal(Math.Max(0, expected), frameMs);
        }

        // a time behind the last frame gives the last frame (a poster after the end)
        using (var late = VideoFixtures.Open("h264-aac.mov"))
        using (VideoFrames.Read(late, 10_000, 0, out var lastMs))
        {
            Assert.Equal(2960, lastMs);
        }
    }

    [VideoFact]
    public void Variable_frame_rates_keep_their_times()
    {
        using var input = VideoFixtures.Open("h264-vfr.mp4");
        var times = VideoFrames.ListFrames(input).Select(frame => (int)Math.Round(frame.TimeMs)).ToList();

        Assert.Equal([0, 40, 80, 120, 160, 200, 240, 280, 320, 360, 400, 480, 600, 680, 800, 880, 1000, 1080, 1200, 1280], times);
        using var seek = VideoFixtures.Open("h264-vfr.mp4");
        using (VideoFrames.Read(seek, 500, 0, out var frameMs))
        {
            Assert.Equal(600, frameMs);
        }
    }

    [VideoFact]
    public void Second_zero_is_the_first_frame_shown_whatever_the_container_starts_with()
    {
        // WMV: the format starts at 0, its video at 0.046 s
        using (var wmv = VideoFixtures.Open("wmv2-wma2.wmv"))
        {
            Assert.InRange(VideoFrames.ListFrames(wmv)[0].TimeMs, 40, 50);
        }

        // MTS: the muxer's start of about 1.47 s is not counted
        using (var mts = VideoFixtures.Open("h264-interlaced.mts"))
        {
            Assert.InRange(VideoFrames.ListFrames(mts)[0].TimeMs, 0, 10);
        }
    }

    [VideoFact]
    public void Interlaced_pictures_come_out_deinterlaced()
    {
        Assert.True(VideoSupport.CanDeinterlace);
        using var input = VideoFixtures.Open("h264-interlaced.mts");
        var frames = VideoFrames.ListFrames(input);

        Assert.InRange(frames.Count, 48, 52);
        Assert.All(frames, frame => Assert.False(frame.Interlaced));
        Assert.Equal(frames.Select(frame => frame.TimeMs).Order(), frames.Select(frame => frame.TimeMs));
    }

    [VideoFact]
    public void The_SAR_widens_the_picture_of_a_phone()
    {
        using var input = VideoFixtures.Open("h263v1-sar1211.3gp");
        using var picture = VideoFrames.Read(input, 0, 0);

        Assert.Equal((192, 144), (picture.Width, picture.Height));
    }

    [VideoFact]
    public void The_files_own_rotation_stands_the_picture_upright()
    {
        // the left column of the coded test picture is red: it ends up at the top when the file says "turn right", at the bottom for "turn left"
        foreach (var (file, edge) in new[] { ("h264-rot-90.mp4", "top"), ("h264-rot90.mp4", "bottom"), ("h264-rot180.mp4", "right"), ("h264-noaudio.mp4", "left") })
        {
            using var input = VideoFixtures.Open(file);
            using var picture = VideoFrames.Read(input, 0, 0);
            var points = new Dictionary<string, (int X, int Y)>
            {
                ["top"] = (picture.Width / 2, 4),
                ["bottom"] = (picture.Width / 2, picture.Height - 4),
                ["left"] = (4, picture.Height / 2),
                ["right"] = (picture.Width - 4, picture.Height / 2),
            };
            foreach (var (name, (x, y)) in points)
            {
                var pixel = picture.GetPixel(x, y);
                var red = pixel.Red > 200 && pixel.Green < 30 && pixel.Blue < 30;
                Assert.True(red == (name == edge), $"{file} {name}: {pixel}");
            }
        }
    }

    [VideoFact]
    public void Colours_follow_the_matrix_and_range_of_the_file()
    {
        // the top half of both is 0xC04020: BT.709 limited (H.264) and BT.601 full range (MJPEG); read as BT.601 limited both would be off by far more
        foreach (var file in new[] { "h264-aac.mov", "mjpeg-pcm.avi" })
        {
            using var input = VideoFixtures.Open(file);
            using var picture = VideoFrames.Read(input, 500, 0);
            var pixel = picture.GetPixel(160, 40);
            Assert.InRange(pixel.Red, 0xC0 - 6, 0xC0 + 6);
            Assert.InRange(pixel.Green, 0x40 - 6, 0x40 + 6);
            Assert.InRange(pixel.Blue, 0x20 - 6, 0x20 + 6);
        }
    }

    [VideoFact]
    public void The_strip_has_its_count_of_upright_frames_in_ten_columns()
    {
        using var input = VideoFixtures.Open("h264-rot-90.mp4");
        using var strip = VideoFrames.Strip(input, 0, 0, count: 25, height: 90);

        Assert.Equal(25, strip.Count);
        Assert.Equal((51, 90), (strip.TileWidth, strip.TileHeight));
        Assert.Equal((510, 270), (strip.Sheet.Width, strip.Sheet.Height));
        Assert.Equal(strip.TimesMs.Order(), strip.TimesMs);
        Assert.InRange(strip.TimesMs[0], 0, 40);
        Assert.InRange(strip.TimesMs[^1], 920, 1000);
    }

    [VideoFact]
    public void The_sound_is_decoded_to_48_kHz_stereo_and_an_audio_only_file_has_no_picture()
    {
        using (var input = VideoFixtures.Open("h263-amr.3gp"))
        {
            var (start, samples) = VideoFrames.ReadSound(input);
            Assert.InRange(start, 0, 30);
            Assert.InRange(samples.Length / 2 / 48.0, 2900, 3100);
            var rms = Math.Sqrt(samples.Average(sample => (double)sample * sample)) / short.MaxValue;
            Assert.True(20 * Math.Log10(rms) > -40, $"RMS {rms}");
        }

        using var memo = VideoFixtures.Open("amr-audio-only.3gp");
        Assert.InRange(VideoFrames.ReadSound(memo).Samples.Length / 2 / 48.0, 1900, 2100);
        using var again = VideoFixtures.Open("amr-audio-only.3gp");
        Assert.Throws<VideoDecodeException>(() => VideoFrames.Read(again, 0, 100));
    }

    // ---- the input ----------------------------------------------------------------------------------------------------

    [VideoFact]
    public void A_path_with_umlauts_is_read_and_the_file_can_be_moved_and_deleted_while_it_is_open()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_data.Folder, "Ürlaub äöü ß")).FullName;
        var path = Path.Combine(folder, "Clip é 1.3gp");
        File.Copy(VideoFixtures.Path("h263-amr.3gp"), path);

        using (var input = VideoInput.FromFile(path))
        {
            Assert.InRange(VideoProbe.Read(input).DurationMs, 2950, 3050);
        }

        using var open = VideoInput.FromFile(path);
        Assert.False(VideoProbe.Read(open).Failed);
        var moved = Path.Combine(folder, "verschoben.3gp");
        File.Move(path, moved);
        File.Delete(moved);
        Assert.False(File.Exists(moved));
    }

    [VideoFact]
    public void The_callbacks_survive_the_garbage_collector()
    {
        using var input = VideoFixtures.Open("h264-aac.mov");
        for (var round = 0; round < 3; round++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            using var picture = VideoFrames.Read(input, 400 * round, 64);
            Assert.True(picture.Width > 0);
        }

        using var broken = VideoFixtures.Open("truncated.mov");
        GC.Collect();
        Assert.True(VideoProbe.Read(broken).Failed);
    }

    [VideoFact]
    public async Task A_read_that_hangs_is_given_up_by_the_watchdog_and_its_thread_ends_by_itself()
    {
        using var release = new ManualResetEventSlim();
        var bytes = await File.ReadAllBytesAsync(VideoFixtures.Path("h264-aac.mov"));
        var abandoned = VideoWork.Abandoned;

        var started = DateTime.UtcNow;
        await Assert.ThrowsAsync<VideoDecodeException>(() => VideoWork.RunAsync(
            () => VideoInput.FromStream(new HangingStream(bytes, release), "hangs.mov"), VideoProbe.Read, TimeSpan.FromMilliseconds(300)));

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
        Assert.Equal(abandoned + 1, VideoWork.Abandoned);
        release.Set();
        for (var wait = 0; wait < 100 && VideoWork.Abandoned > abandoned; wait++)
        {
            await Task.Delay(50);
        }

        Assert.Equal(abandoned, VideoWork.Abandoned);

        // a read that answers is not stopped
        var facts = await VideoWork.RunAsync(() => VideoFixtures.Open("h263-amr.3gp"), VideoProbe.Read, VideoWork.BackgroundDeadline);
        Assert.Equal(176, facts.Width);
    }

    [VideoFact]
    public async Task A_cancelled_read_stops()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => VideoWork.RunAsync(() => VideoFixtures.Open("h264-aac.mov"),
            input => VideoFrames.Read(input, 2000, 100), VideoWork.BackgroundDeadline, cancel.Token));
    }

    // ---- the crash guard ----------------------------------------------------------------------------------------------

    [Fact]
    public void A_video_that_ended_ThixPhoto_twice_is_not_decoded_again_by_itself_and_a_clean_end_counts_nothing()
    {
        var library = Guid.NewGuid();
        const string path = "2007/2007.05.01 Handy/CLIP0001.3GP";

        // a kill while it is read: the next start counts it once
        _ = VideoCrashGuard.Enter(library, path);
        VideoCrashGuard.ResetForTests();
        Assert.False(VideoCrashGuard.IsCrashed(library, path));

        // a clean end while it is read counts nothing
        _ = VideoCrashGuard.Enter(library, path);
        VideoCrashGuard.CleanExit();
        VideoCrashGuard.ResetForTests();
        Assert.False(VideoCrashGuard.IsCrashed(library, path));

        // a read that ended normally counts nothing either
        VideoCrashGuard.Enter(library, path).Dispose();
        VideoCrashGuard.ResetForTests();
        Assert.False(VideoCrashGuard.IsCrashed(library, path));

        // the second crash marks it
        _ = VideoCrashGuard.Enter(library, path);
        VideoCrashGuard.ResetForTests();
        Assert.True(VideoCrashGuard.IsCrashed(library, path));
        Assert.False(VideoCrashGuard.IsCrashed(Guid.NewGuid(), path));

        VideoCrashGuard.Forgive(library, path);
        VideoCrashGuard.ResetForTests();
        Assert.False(VideoCrashGuard.IsCrashed(library, path));

        // after a clean end nothing is written any more (a decode that still starts then ends with the app)
        VideoCrashGuard.CleanExit();
        using (VideoCrashGuard.Enter(library, path))
        {
            Assert.False(File.Exists(Path.Combine(AppPaths.DataDirectory, "video-guard.txt")));
        }
    }

    [VideoFact]
    public async Task The_watchdog_counts_the_opening_and_gives_up_an_input_opened_after_it()
    {
        using var release = new ManualResetEventSlim();
        VideoInput? late = null;
        var started = DateTime.UtcNow;
        await Assert.ThrowsAsync<VideoDecodeException>(() => VideoWork.RunAsync(() =>
        {
            // the opening of a file on a share that hangs
            release.Wait();
            return late = VideoFixtures.Open("h264-aac.mov");
        }, VideoProbe.Read, TimeSpan.FromMilliseconds(200)));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(8));

        release.Set();
        for (var wait = 0; wait < 100 && late is null; wait++)
        {
            await Task.Delay(20);
        }

        Assert.NotNull(late);
        Assert.True(late.IsStopped);
    }

    [VideoFact]
    public void A_sound_that_changes_its_channels_midway_is_decoded_through()
    {
        // AC-3 5.1 for a second, then 2.0 (an MTS of a camcorder)
        using var input = VideoFixtures.Open("ac3-layout-change.mts");
        var (_, samples) = VideoFrames.ReadSound(input);
        Assert.InRange(samples.Length / 2 / 48.0, 1700, 2200);
    }

    /// <summary>A stream that gives its first 4 KB and then hangs until released (a share that went away).</summary>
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

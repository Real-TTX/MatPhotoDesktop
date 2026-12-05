using ThixPhoto.Core.Business;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Video;

namespace ThixPhoto.Tests;

/// <summary>
/// The lossless copy (VideoRemux: the container kept, the keyframe at the start, the sound removed, the turn in the header, the date and place kept, what it
/// refuses), "Kopie speichern", "Standbild speichern" and the export of videos.
/// </summary>
public sealed class VideoExportTests : IDisposable
{
    private const string Album = "2024/2024.06.01 Videos";
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [VideoFact]
    public void A_trimmed_3gp_stays_a_3gp_and_starts_at_the_keyframe_before_its_start()
    {
        var output = Out("trim.3gp");
        VideoCut cut;
        using (var input = VideoFixtures.Open("h263-amr.3gp"))
        {
            cut = VideoRemux.Write(input, output, new VideoEdit { TrimStartMs = 1200, TrimEndMs = 2500 }, 0, false, 3000);

            // a keyframe of the 3GP at or before 1.2 s (the encoder puts one after the flash of 0.6 s)
            Assert.InRange(cut.StartMs, 1, 1200);
            Assert.Equal(2500, cut.EndMs);
        }

        using var copy = VideoInput.FromFile(output);
        var facts = VideoProbe.Read(copy);
        Assert.False(facts.Failed, facts.Error);
        Assert.StartsWith("mov", facts.Container, StringComparison.Ordinal);
        Assert.Equal(("h263", "amr_nb"), (facts.VideoCodec, facts.AudioCodec));
        Assert.InRange(facts.DurationMs, 2500 - cut.StartMs - 70, 2500 - cut.StartMs + 70);
    }

    [VideoFact]
    public void The_sound_goes_the_turn_is_written_and_an_avi_and_an_mts_are_copied_too()
    {
        var muted = Out("muted.mov");
        using (var input = VideoFixtures.Open("h264-aac.mov"))
        {
            VideoRemux.Write(input, muted, new VideoEdit { Mute = true }, 0, false, 3000);
        }

        using (var copy = VideoInput.FromFile(muted))
        {
            Assert.Null(VideoProbe.Read(copy).AudioCodec);
        }

        foreach (var (fixture, turn, expected) in new[] { ("h264-noaudio.mp4", 1, 1), ("h264-rot-90.mp4", 1, 2), ("h264-rot90.mp4", 1, 0), ("h264-noaudio.mp4", 3, 3) })
        {
            var turned = Out($"turned-{fixture}-{turn}.mp4");
            using (var input = VideoFixtures.Open(fixture))
            {
                VideoRemux.Write(input, turned, VideoEdit.Empty, turn, false, 1000);
            }

            using var copy = VideoInput.FromFile(turned);
            Assert.Equal(expected, VideoProbe.Read(copy).FileQuarters);
        }

        var avi = Out("trim.avi");
        using (var input = VideoFixtures.Open("mjpeg-pcm.avi"))
        {
            VideoRemux.Write(input, avi, new VideoEdit { TrimStartMs = 500, TrimEndMs = 1500 }, 0, false, 2000);
        }

        using (var copy = VideoInput.FromFile(avi))
        {
            Assert.InRange(VideoProbe.Read(copy).DurationMs, 900, 1100);
        }

        Assert.Equal(".mkv", VideoRemux.OutputExtension("00001.MTS"));
        var mkv = Out("camcorder.mkv");
        using (var input = VideoFixtures.Open("h264-interlaced.mts"))
        {
            VideoRemux.Write(input, mkv, new VideoEdit { TrimStartMs = 500 }, 0, false, 2005);
        }

        using (var copy = VideoInput.FromFile(mkv))
        {
            var mkvFacts = VideoProbe.Read(copy);
            Assert.True(!mkvFacts.Failed, mkvFacts.Error);
            Assert.Equal("h264", mkvFacts.VideoCodec);
        }
    }

    [VideoFact]
    public void What_cannot_be_copied_losslessly_says_so()
    {
        Assert.Equal("WMV-Videos kann ThixPhoto noch nicht verlustfrei kürzen.", Assert.Throws<BusinessException>(() => VideoRemux.OutputExtension("x.wmv")).Message);
        using (var input = VideoFixtures.Open("h264-aac.mov"))
        {
            Assert.Equal("Ein gespiegeltes Video kann ThixPhoto noch nicht verlustfrei speichern.",
                Assert.Throws<BusinessException>(() => VideoRemux.Write(input, Out("flip.mov"), VideoEdit.Empty, 0, true, 3000)).Message);
        }

        using (var input = VideoFixtures.Open("mjpeg-pcm.avi"))
        {
            Assert.Equal("Gedreht speichern kann ThixPhoto nur MP4-, MOV- und 3GP-Videos verlustfrei.",
                Assert.Throws<BusinessException>(() => VideoRemux.Write(input, Out("turn.avi"), VideoEdit.Empty, 1, false, 2000)).Message);
        }
    }

    [VideoFact]
    public async Task The_copy_in_the_album_keeps_the_date_the_place_and_the_marks_but_the_flag()
    {
        await OpenAsync(("h264-meta.mov", "MVI_0001.MOV"));
        var video = TestData.Photo("MVI_0001.MOV");
        Assert.Equal(2007, video.TakenDate.Year);
        await CatalogService.SetRatingAsync([video.Id], 4);
        await CatalogService.SetFlagAsync([video.Id], PhotoFlag.Pick);
        await VideoService.SaveEditAsync(video.Id, new VideoEditChange(new VideoEdit { TrimStartMs = 700, Mute = true }, 1, false, VideoEdit.Empty, 0, false));

        var (copy, cut) = await VideoService.SaveCopyAsync(video.Id);

        Assert.Equal("MVI_0001 (bearbeitet).mov", copy.FileName);
        Assert.Equal(480, cut.StartMs);
        Assert.Equal(video.TakenDate, copy.TakenDate);
        Assert.Equal(video.Latitude, copy.Latitude);
        Assert.Equal((4, PhotoFlag.None), (copy.Marks.Rating, copy.Marks.Flag));
        using var input = VideoInput.FromFile(LibraryLayout.ToLocal(Folder, copy.Path));
        var facts = VideoProbe.Read(input);
        Assert.Equal((1, (string?)null), (facts.FileQuarters, facts.AudioCodec));
        Assert.True(copy.VideoEdit.IsDefault);
    }

    [VideoFact]
    public async Task A_still_is_a_photo_of_the_album_at_the_time_of_its_frame()
    {
        await OpenAsync(("h264-meta.mov", "MVI_0002.MOV"));
        var video = TestData.Photo("MVI_0002.MOV");
        await CatalogService.SetRatingAsync([video.Id], 3);

        var still = await VideoService.SaveFrameAsync(video.Id, 1200);

        Assert.Equal("MVI_0002 (Standbild 00-01).jpg", still.FileName);
        Assert.Equal(MediaKind.Photo, still.Kind);
        Assert.Equal(Album, still.AlbumPath);
        Assert.Equal((320, 180), (still.Width, still.Height));
        Assert.Equal(3, still.Marks.Rating);
        if (Core.Imaging.MagickSupport.IsAvailable)
        {
            Assert.Equal(video.TakenDate.AddMilliseconds(1200).AddTicks(-(video.TakenDate.AddMilliseconds(1200).Ticks % TimeSpan.TicksPerSecond)), still.TakenDate);
            Assert.Equal(video.Latitude!.Value, still.Latitude!.Value, 3);
        }

        // a second still at the same second gets a name of its own
        var again = await VideoService.SaveFrameAsync(video.Id, 1500);
        Assert.NotEqual(still.FileName, again.FileName);
    }

    [VideoFact]
    public async Task An_export_takes_videos_as_originals_or_as_lossless_copies()
    {
        await OpenAsync(("h263-amr.3gp", "CLIP0001.3GP"), ("h264-aac.mov", "MVI_0003.MOV"));
        var clip = TestData.Photo("CLIP0001.3GP");
        var mov = TestData.Photo("MVI_0003.MOV");
        await VideoService.SaveEditAsync(mov.Id, new VideoEditChange(new VideoEdit { TrimStartMs = 1300 }, 0, false, VideoEdit.Empty, 0, false));
        var preset = new ExportPreset { Name = "Test" };

        var originals = Path.Combine(_data.Folder, "export-original");
        var result = await ExportService.ExportAsync([clip.Id, mov.Id], preset, originals);
        Assert.Equal((2, 2, 0), (result.Exported, result.Videos, result.Failed));
        Assert.Equal(await File.ReadAllBytesAsync(VideoFixtures.Path("h264-aac.mov")), await File.ReadAllBytesAsync(Path.Combine(originals, "MVI_0003.MOV")));

        var edited = Path.Combine(_data.Folder, "export-edited");
        result = await ExportService.ExportAsync([clip.Id, mov.Id], preset, edited, videoMode: VideoExportMode.LosslessEdit);
        Assert.Equal((2, 0), (result.Exported, result.Failed));

        // the unedited one is the original, the edited one starts at its keyframe (1.2 s)
        Assert.Equal(await File.ReadAllBytesAsync(VideoFixtures.Path("h263-amr.3gp")), await File.ReadAllBytesAsync(Path.Combine(edited, "CLIP0001.3GP")));
        using var input = VideoInput.FromFile(Path.Combine(edited, "MVI_0003.mov"));
        Assert.InRange(VideoProbe.Read(input).DurationMs, 1800 - 80, 1800 + 80);

        // MatPhoto's MP4 cannot come from a folder library: said per video, the others go on
        result = await ExportService.ExportAsync([clip.Id], preset, Path.Combine(_data.Folder, "export-mp4"), videoMode: VideoExportMode.ServerMp4);
        Assert.Equal((0, 1), (result.Exported, result.Failed));
    }

    [VideoFact]
    public void The_end_is_cut_by_decode_time_so_no_frame_loses_the_one_it_is_predicted_from()
    {
        using (var input = VideoFixtures.Open("h264-aac.mov"))
        {
            // the fixture has B-frames (x264's default): a frame shown earlier is decoded later
            var packets = VideoRemux.VideoPackets(input);
            Assert.Contains(packets.Zip(packets.Skip(1)), pair => pair.Second.Pts < pair.First.Pts);
        }

        using var whole = VideoFixtures.Open("h264-aac.mov");
        var source = VideoRemux.VideoPackets(whole).Select(packet => packet.Size).ToList();
        for (var end = 500; end <= 900; end += 40)
        {
            var output = Out($"end-{end}.mov");
            using (var input = VideoFixtures.Open("h264-aac.mov"))
            {
                VideoRemux.Write(input, output, new VideoEdit { TrimEndMs = end }, 0, false, 3000);
            }

            // the copy is a run of the original in decode order: nothing in between left out
            using var copy = VideoInput.FromFile(output);
            var sizes = VideoRemux.VideoPackets(copy).Select(packet => packet.Size).ToList();
            Assert.True(sizes.Count > 0 && sizes.SequenceEqual(source.Take(sizes.Count)), $"end {end}: {string.Join(",", sizes)} / {string.Join(",", source)}");
            Assert.InRange(sizes.Count, end / 40, end / 40 + 4);
        }
    }

    [VideoFact]
    public void A_read_that_fails_midway_leaves_no_copy()
    {
        var output = Out("broken.mov");
        var bytes = File.ReadAllBytes(VideoFixtures.Path("h264-aac.mov"));
        using var input = VideoInput.FromStream(new FailingStream(bytes, failFrom: bytes.Length * 6 / 10), "MVI_0001.MOV");

        Assert.Throws<VideoDecodeException>(() => VideoRemux.Write(input, output, VideoEdit.Empty with { TrimStartMs = 1300 }, 0, false, 3000));

        Assert.False(File.Exists(output));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(output)!, "*.part"));
    }

    [VideoFact]
    public async Task A_still_takes_the_turn_shown_also_before_it_is_saved()
    {
        await OpenAsync(("h264-meta.mov", "MVI_0004.MOV"));
        var video = TestData.Photo("MVI_0004.MOV");

        var still = await VideoService.SaveFrameAsync(video.Id, 500, rotation: 1, flip: false);

        Assert.Equal((180, 320), (still.Width, still.Height));
        Assert.Equal(0, TestData.Photo("MVI_0004.MOV").VideoRotation);
    }

    /// <summary>A file whose bytes from <paramref name="failFrom"/> on cannot be read (a share that goes away while the copy is made: the header is read).</summary>
    private sealed class FailingStream(byte[] bytes, long failFrom) : MemoryStream(bytes, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position >= failFrom)
            {
                throw new IOException("Der Netzwerkpfad wurde nicht gefunden.");
            }

            return base.Read(buffer, offset, (int)Math.Min(count, failFrom - Position));
        }

        public override int Read(Span<byte> buffer)
        {
            var rented = new byte[buffer.Length];
            var read = Read(rented, 0, rented.Length);
            rented.AsSpan(0, read).CopyTo(buffer);
            return read;
        }
    }

    private string Folder => Path.Combine(_data.Folder, "Bibliothek");

    private string Out(string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_data.Folder, "out")).FullName;
        return Path.Combine(folder, name);
    }

    private async Task OpenAsync(params (string Fixture, string Name)[] files)
    {
        var album = Path.Combine(Folder, Album.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(album);
        foreach (var (fixture, name) in files)
        {
            File.Copy(VideoFixtures.Path(fixture), Path.Combine(album, name));
        }

        await TestData.OpenFolderAsync(Folder);
        foreach (var (_, name) in files)
        {
            // the facts (the length) come with the poster
            await ThumbnailService.GetThumbnailAsync(TestData.Photo(name));
        }
    }
}

using Microsoft.Data.Sqlite;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Imaging;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Video;

namespace ThixPhoto.Tests;

/// <summary>
/// Videos in a folder library: the poster tile (the engine's frame of the poster rule, turned like the sidecar says, in the shared cache), the facts kept per
/// file, its key, the slots (a video never takes one of the photos', a read that hangs gives its slot back), a broken file and one that crashed ThixPhoto,
/// a second computer using the shared poster, the index of schema 6.
/// </summary>
public sealed class VideoLibraryTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose()
    {
        VideoService.InputForTests = null;
        VideoService.Deadline = VideoWork.BackgroundDeadline;
        VideoCrashGuard.ResetForTests();
        _data.Dispose();
    }

    [VideoFact]
    public async Task A_video_gets_a_poster_tile_and_its_facts_with_it()
    {
        await OpenAsync(("h263-amr.3gp", "CLIP0001.3GP"), ("h263v1-sar1211.3gp", "CLIP0002.3GP"));

        var clip = TestData.Photo("CLIP0001.3GP");
        Assert.Null(clip.Video);
        var jpeg = await ThumbnailService.GetThumbnailAsync(clip);
        Assert.NotNull(jpeg);
        using (var tile = SkiaSharp.SKBitmap.Decode(jpeg))
        {
            Assert.Equal((176, 144), (tile.Width, tile.Height));
        }

        clip = TestData.Photo("CLIP0001.3GP");
        Assert.Equal(3000, clip.DurationMs);
        Assert.Equal((176, 144, "h263", "amr_nb"), (clip.Video!.Width, clip.Video.Height, clip.Video.VideoCodec, clip.Video.AudioCodec));
        Assert.Equal(3000, clip.ShownDurationMs);
        Assert.Equal("", clip.EditStamp);

        // a phone's H.263 is shown wide (SAR 12:11)
        using var phone = SkiaSharp.SKBitmap.Decode(await ThumbnailService.GetThumbnailAsync(TestData.Photo("CLIP0002.3GP")));
        Assert.Equal((192, 144), (phone.Width, phone.Height));

        // the poster lies in the library's shared cache
        var key = ThumbnailService.KeyOf(clip, ThumbnailCache.ThumbnailEdge, shared: true);
        Assert.True(File.Exists(ThumbnailCache.PathOf(LibraryLayout.CacheDirectory(Folder), key)));
    }

    [VideoFact]
    public async Task The_turn_of_the_sidecar_turns_the_poster_and_makes_the_video_edited()
    {
        var path = await OpenAsync(("h264-noaudio.mp4", "turned.mp4"));
        XmpSidecar.Write(path, PhotoMarks.Empty, DevelopSettings.Default with { Rotation = 1 });
        await LibraryService.ScanAsync();

        var video = TestData.Photo("turned.mp4");
        Assert.Equal(1, video.VideoRotation);
        Assert.NotEqual("", video.EditStamp);
        using var tile = SkiaSharp.SKBitmap.Decode(await ThumbnailService.GetThumbnailAsync(video));
        Assert.Equal((180, 320), (tile.Width, tile.Height));
    }

    [Fact]
    public void The_poster_key_changes_with_turn_mirror_range_and_poster_but_not_with_the_sound_or_the_length()
    {
        var video = new PhotoRecord { Path = "2007/Handy/CLIP0001.3GP", Kind = MediaKind.Video, Size = 1000, Modified = DateTimeOffset.FromUnixTimeSeconds(1) };
        string Key(PhotoRecord record) => ThumbnailService.KeyOf(record, ThumbnailCache.ThumbnailEdge, shared: true);
        var plain = Key(video);

        Assert.Equal(plain, Key(video with { VideoEdit = new VideoEdit { Mute = true } }));
        Assert.Equal(plain, Key(video with { DurationMs = 6000, Video = new VideoFacts { DurationMs = 6000 } }));
        var changed = new[]
        {
            Key(video with { VideoRotation = 1 }),
            Key(video with { VideoFlip = true }),
            Key(video with { VideoEdit = new VideoEdit { TrimStartMs = 1000 } }),
            Key(video with { VideoEdit = new VideoEdit { TrimEndMs = 4000 } }),
            Key(video with { VideoEdit = new VideoEdit { PosterTimeMs = 2500 } }),
        };
        Assert.DoesNotContain(plain, changed);
        Assert.Equal(changed.Length, changed.Distinct().Count());
    }

    [Fact]
    public async Task Development_values_of_Lightroom_on_a_video_do_not_make_it_edited()
    {
        var path = await OpenAsync(("h264-noaudio.mp4", "lightroom.mp4"));
        XmpSidecar.Write(path, PhotoMarks.Empty, DevelopSettings.Default with { Exposure = 1.5, Contrast = 20 });
        await LibraryService.ScanAsync();

        var video = TestData.Photo("lightroom.mp4");
        Assert.Equal("", video.EditStamp);
        Assert.False(video.IsEdited);
        Assert.Equal(1.5, LibraryService.RequireSession().Store.DevelopOf(video.Id).Exposure);
    }

    [VideoFact]
    public async Task A_poster_in_this_computers_cache_survives_the_trimming_and_a_second_computer_uses_the_shared_poster_without_reading_the_video()
    {
        SettingsService.Update(settings => settings with { ShareThumbnails = false });
        await OpenAsync(("h264-aac.mov", "local.mov"));
        var video = TestData.Photo("local.mov");
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(video));
        var session = LibraryService.RequireSession();
        var local = session.Source.CacheDirectory;
        Assert.StartsWith(AppPaths.DataDirectory, local, StringComparison.OrdinalIgnoreCase);
        foreach (var file in Directory.GetFiles(local, "*.jpg", SearchOption.AllDirectories))
        {
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-1));
        }

        ThumbnailService.TrimThumbnails(session);
        Assert.Single(Directory.GetFiles(local, "*.jpg", SearchOption.AllDirectories));

        // shared: made by anna-pc, found by ben-pc without the engine reading the file
        _data.UseComputer("anna-pc-shared");
        await TestData.OpenFolderAsync(Folder, "Geteilt");
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(TestData.Photo("local.mov")));
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(Folder, "Geteilt");
        var reads = 0;
        VideoService.InputForTests = _ =>
        {
            reads++;
            return null;
        };
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(TestData.Photo("local.mov")));
        Assert.Equal(0, reads);
    }

    [VideoFact]
    public async Task A_broken_video_keeps_its_icon_and_is_not_read_again_until_it_changes()
    {
        var path = await OpenAsync(("truncated.mov", "broken.mov"), ("amr-audio-only.3gp", "memo.3gp"));
        var reads = 0;
        VideoService.InputForTests = photo =>
        {
            reads++;
            var file = LibraryLayout.ToLocal(Folder, photo.Path);
            return () => VideoInput.FromFile(file);
        };

        Assert.Null(await ThumbnailService.GetThumbnailAsync(TestData.Photo("broken.mov")));
        var broken = TestData.Photo("broken.mov");
        Assert.True(broken.Video!.Failed);
        Assert.Null(broken.DurationMs);
        Assert.Null(await ThumbnailService.GetThumbnailAsync(broken));
        Assert.Equal(1, reads);

        // a sound without a picture: its facts, no poster, not failed
        Assert.Null(await ThumbnailService.GetThumbnailAsync(TestData.Photo("memo.3gp")));
        var memo = TestData.Photo("memo.3gp");
        Assert.False(memo.Video!.Failed);
        Assert.Null(memo.Video.VideoCodec);
        Assert.Equal(2000, memo.DurationMs);

        // known as a sound without a picture: not read again for its tile
        var readsBefore = reads;
        Assert.Null(await ThumbnailService.GetThumbnailAsync(memo));
        Assert.Equal(readsBefore, reads);

        // the file changed: read again (its length is gone with its facts until then)
        File.Copy(VideoFixtures.Path("h264-noaudio.mp4"), path, overwrite: true);
        await LibraryService.ScanAsync();
        Assert.Null(TestData.Photo("broken.mov").Video);
        Assert.Null(TestData.Photo("broken.mov").DurationMs);
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(TestData.Photo("broken.mov")));
        Assert.False(TestData.Photo("broken.mov").Video!.Failed);

        // "Erneut versuchen" forgets a failure
        LibraryService.RequireSession().Store.SetVideoFacts(broken.Id, VideoFacts.Failure("x"), TestData.Photo("broken.mov").Size, TestData.Photo("broken.mov").Modified);
        Assert.True(TestData.Photo("broken.mov").Video!.Failed);
        VideoService.Retry(broken.Id);
        Assert.Null(TestData.Photo("broken.mov").Video);
    }

    [VideoFact]
    public async Task A_video_that_crashed_ThixPhoto_twice_is_not_read_by_itself()
    {
        await OpenAsync(("h264-aac.mov", "crash.mov"));
        var video = TestData.Photo("crash.mov");
        var library = LibraryService.RequireSession().Library.Id;
        for (var crash = 0; crash < VideoCrashGuard.CrashesToFail; crash++)
        {
            _ = VideoCrashGuard.Enter(library, video.Path);
            VideoCrashGuard.ResetForTests();
        }

        Assert.True(VideoService.HasCrashed(video));
        Assert.Null(await ThumbnailService.GetThumbnailAsync(video));
        Assert.Null(TestData.Photo("crash.mov").Video);

        VideoService.Retry(video.Id);
        Assert.False(VideoService.HasCrashed(video));
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(video));
    }

    [VideoFact]
    public async Task Videos_that_hang_never_take_the_photos_slots_and_give_their_own_back()
    {
        await OpenAsync(Enumerable.Range(1, 30).Select(index => ("h264-aac.mov", $"clip{index:00}.mov")).ToArray());
        File.WriteAllBytes(Path.Combine(Folder, "2024", "foto.png"), SamplePng());
        await LibraryService.ScanAsync();
        using var release = new ManualResetEventSlim();
        VideoService.Deadline = TimeSpan.FromSeconds(1);
        VideoService.InputForTests = _ => () => VideoInput.FromStream(new HangingStream(release), "hangs.mov");

        var videos = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.Where(photo => photo.Kind == MediaKind.Video).ToList();
        var tiles = videos.Select(video => ThumbnailService.GetThumbnailAsync(video)).ToList();

        // the photo comes at once while thirty videos wait for their one slot
        var photo = ThumbnailService.GetThumbnailAsync(TestData.Photo("foto.png"));
        Assert.Same(photo, await Task.WhenAny(photo, Task.Delay(TimeSpan.FromSeconds(10))));
        Assert.NotNull(await photo);

        // a hanging read is given up after its deadline, its slot comes back, and the video is not marked as broken (tried again next time)
        var any = Task.WhenAny(tiles);
        Assert.Same(any, await Task.WhenAny(any, Task.Delay(TimeSpan.FromSeconds(10))));
        var first = await any;
        Assert.Null(await first);
        Assert.Null(TestData.Photo(videos[tiles.IndexOf(first)].FileName).Video);
        release.Set();
        await Task.WhenAll(tiles);
        Assert.Equal(ThumbnailService.SlotCount, ThumbnailService.FreeSlots);
    }

    [VideoFact]
    public async Task An_index_an_older_ThixPhoto_set_back_to_schema_5_opens_again_with_its_video_columns()
    {
        await OpenAsync(("h264-aac.mov", "schema.mov"));
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(TestData.Photo("schema.mov")));
        var library = LibraryService.Current!;
        var index = Path.Combine(AppPaths.LibraryDirectory(library.Id), "index.db");
        LibraryService.Close();

        // an older ThixPhoto opened it: it set the version back and kept the columns (it knows none of them)
        using (var connection = new SqliteConnection($"Data Source={index};Pooling=false"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 5";
            command.ExecuteNonQuery();
        }

        await LibraryService.OpenAsync(library.Id);
        var video = TestData.Photo("schema.mov");
        Assert.Equal(3000, video.DurationMs);
        Assert.Equal("h264", video.Video?.VideoCodec);
    }

    [VideoFact]
    public async Task A_share_away_for_a_moment_keeps_nothing_and_an_error_of_the_engine_keeps_the_video_as_broken()
    {
        await OpenAsync(("h264-aac.mov", "nas.mov"));
        var video = TestData.Photo("nas.mov");
        var bytes = await File.ReadAllBytesAsync(VideoFixtures.Path("h264-aac.mov"));

        // the share goes away after the first bytes: no failure kept, no poster kept (a wrong last frame would be the shared poster)
        VideoService.InputForTests = _ => () => VideoInput.FromStream(new BrokenStream(bytes), "nas.mov");
        Assert.Null(await ThumbnailService.GetThumbnailAsync(video));
        Assert.Null(TestData.Photo("nas.mov").Video);
        var cache = LibraryLayout.CacheDirectory(Folder);
        Assert.True(!Directory.Exists(cache) || Directory.GetFiles(cache, "*.jpg", SearchOption.AllDirectories).Length == 0);

        // back: the poster comes
        VideoService.InputForTests = null;
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(video));

        // anything else that goes wrong in the engine keeps it as broken (not read again until it changes)
        var other = await OpenAnotherAsync("h264-noaudio.mp4", "odd.mp4");
        VideoService.InputForTests = _ => () => throw new InvalidOperationException("odd");
        Assert.Null(await ThumbnailService.GetThumbnailAsync(other));
        Assert.True(TestData.Photo("odd.mp4").Video!.Failed);
    }

    [VideoFact]
    public async Task A_video_that_never_answers_is_given_up_after_two_tries_until_it_changes_or_is_tried_again()
    {
        await OpenAsync(("h264-aac.mov", "hangs.mov"));
        var video = TestData.Photo("hangs.mov");
        using var release = new ManualResetEventSlim();
        var reads = 0;
        VideoService.Deadline = TimeSpan.FromMilliseconds(200);
        VideoService.InputForTests = _ =>
        {
            reads++;
            return () => VideoInput.FromStream(new HangingStream(release), "hangs.mov");
        };

        for (var turn = 0; turn < 4; turn++)
        {
            Assert.Null(await ThumbnailService.GetThumbnailAsync(video));
        }

        Assert.Equal(VideoService.TimeoutsToGiveUp, reads);
        Assert.Null(TestData.Photo("hangs.mov").Video);
        Assert.Equal(ThumbnailService.SlotCount, ThumbnailService.FreeSlots);

        VideoService.Retry(video.Id);
        Assert.Null(await ThumbnailService.GetThumbnailAsync(video));
        Assert.Equal(VideoService.TimeoutsToGiveUp + 1, reads);
        release.Set();
    }

    [VideoFact]
    public async Task A_poster_asked_for_with_an_older_record_is_made_and_kept_for_the_record_the_index_has()
    {
        var path = await OpenAsync(("h264-noaudio.mp4", "stale.mp4"));
        var stale = TestData.Photo("stale.mp4");
        XmpSidecar.Write(path, PhotoMarks.Empty, DevelopSettings.Default with { Rotation = 1 });
        await LibraryService.ScanAsync();
        var fresh = TestData.Photo("stale.mp4");

        using var tile = SkiaSharp.SKBitmap.Decode(await ThumbnailService.GetThumbnailAsync(stale));
        Assert.Equal((180, 320), (tile.Width, tile.Height));
        var cache = LibraryLayout.CacheDirectory(Folder);
        Assert.True(File.Exists(ThumbnailCache.PathOf(cache, ThumbnailService.KeyOf(fresh, ThumbnailCache.ThumbnailEdge, shared: true))));
        Assert.False(File.Exists(ThumbnailCache.PathOf(cache, ThumbnailService.KeyOf(stale, ThumbnailCache.ThumbnailEdge, shared: true))));
    }

    [VideoFact]
    public async Task The_strip_is_made_over_the_range_and_a_strip_that_cannot_be_read_is_made_again()
    {
        await OpenAsync(("h264-aac.mov", "strip.mov"));
        var video = TestData.Photo("strip.mov");
        using (var strip = await VideoService.StripAsync(video, 1000, 2000))
        {
            Assert.NotNull(strip);
            Assert.Equal(VideoService.StripCount, strip.Count);
            Assert.All(strip.TimesMs, time => Assert.InRange(time, 1000, 1999));
        }

        var folder = Path.Combine(AppPaths.LibraryDirectory(LibraryService.Current!.Id), "strips");
        foreach (var file in Directory.GetFiles(folder, "*.txt"))
        {
            await File.WriteAllTextAsync(file, "12 x 3");
        }

        using var again = await VideoService.StripAsync(video, 1000, 2000);
        Assert.NotNull(again);
        Assert.Equal(VideoService.StripCount, again.Count);
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
    }

    [VideoFact]
    public async Task An_index_upgraded_again_makes_the_turn_of_its_videos_again()
    {
        var path = await OpenAsync(("h264-noaudio.mp4", "turned.mp4"));
        XmpSidecar.Write(path, PhotoMarks.Empty, DevelopSettings.Default with { Rotation = 3, FlipHorizontal = true });
        await LibraryService.ScanAsync();
        var library = LibraryService.Current!;
        var index = Path.Combine(AppPaths.LibraryDirectory(library.Id), "index.db");
        LibraryService.Close();

        // an older ThixPhoto turned it without knowing the column, and set the version back
        using (var connection = new SqliteConnection($"Data Source={index};Pooling=false"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE Photo SET VideoEdit = NULL; PRAGMA user_version = 5";
            command.ExecuteNonQuery();
        }

        await LibraryService.OpenAsync(library.Id);
        var video = TestData.Photo("turned.mp4");
        Assert.Equal((3, true), (video.VideoRotation, video.VideoFlip));
        Assert.NotEqual("", video.EditStamp);
    }

    private string Folder => Path.Combine(_data.Folder, "Bibliothek");

    /// <summary>One more fixture into the open library (scanned).</summary>
    private async Task<PhotoRecord> OpenAnotherAsync(string fixture, string name)
    {
        File.Copy(VideoFixtures.Path(fixture), Path.Combine(Folder, "2024", "2024.06.01 Videos", name));
        await LibraryService.ScanAsync();
        return TestData.Photo(name);
    }

    /// <summary>Copies fixtures into an album of a new folder library and opens it; the path of the first copy.</summary>
    private async Task<string> OpenAsync(params (string Fixture, string Name)[] files)
    {
        var album = Path.Combine(Folder, "2024", "2024.06.01 Videos");
        Directory.CreateDirectory(album);
        foreach (var (fixture, name) in files)
        {
            File.Copy(VideoFixtures.Path(fixture), Path.Combine(album, name));
        }

        await TestData.OpenFolderAsync(Folder);
        return Path.Combine(album, files[0].Name);
    }

    private static byte[] SamplePng()
    {
        using var bitmap = new SkiaSharp.SKBitmap(64, 48);
        bitmap.Erase(SkiaSharp.SKColors.CornflowerBlue);
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        return image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100).ToArray();
    }

    /// <summary>A stream that gives its first 4 KB, then fails as a share that went away does.</summary>
    private sealed class BrokenStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position >= 4096)
            {
                throw new IOException("Der Netzwerkpfad wurde nicht gefunden.");
            }

            return base.Read(buffer, offset, Math.Min(count, (int)(4096 - Position)));
        }
    }

    /// <summary>A stream whose reads hang until released (a share that went away).</summary>
    private sealed class HangingStream(ManualResetEventSlim release) : MemoryStream(new byte[1024])
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            release.Wait();
            return 0;
        }
    }
}

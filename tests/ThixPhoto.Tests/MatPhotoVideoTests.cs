using System.Net;
using System.Net.Http.Headers;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Platform;
using ThixPhoto.Core.Sources;
using ThixPhoto.Core.Video;

namespace ThixPhoto.Tests;

/// <summary>
/// Videos of a MatPhoto library against <see cref="FakeMatPhoto"/> (docs/MATPHOTO-API.md "Videos"): the <c>video</c> of an answer in the index (one mapping
/// for every answer), <c>PUT …/video</c> with only what changed, a MatPhoto older than the video API, the originals downloaded once or read through ranges,
/// <c>play</c> and <c>render</c> with 202 and 422, a Viewer.
/// </summary>
public sealed class MatPhotoVideoTests : IDisposable
{
    private const string Album = "2024/2024.06.01 Videos";
    private readonly TestData _data = new();
    private readonly FakeMatPhoto _server = new();

    public MatPhotoVideoTests()
    {
        MatPhotoClient.HandlerFactory = () => _server;
    }

    public void Dispose() => _data.Dispose();

    private static MatPhotoVideoDto Facts => new()
    {
        DurationMs = 3000,
        Width = 320,
        Height = 180,
        FrameRate = 25,
        VideoCodec = "h264",
        AudioCodec = "aac",
        Play = "direct",
    };

    [Fact]
    public async Task A_video_comes_with_its_length_edit_turn_and_facts_and_a_star_keeps_its_turn()
    {
        _server.AddVideo("10", Album, "MVI_0001.MOV", Original, Facts with { TrimStartMs = 500, TrimEndMs = 2500, PosterTimeMs = 1200, Mute = true, Rotation = 1 });
        await OpenAsync();

        var video = TestData.Photo("MVI_0001.MOV");
        Assert.Equal(MediaKind.Video, video.Kind);
        Assert.Equal(3000, video.DurationMs);
        Assert.Equal(new VideoEdit { TrimStartMs = 500, TrimEndMs = 2500, PosterTimeMs = 1200, Mute = true }, video.VideoEdit);
        Assert.Equal((1, false), (video.VideoRotation, video.VideoFlip));
        Assert.Equal(("h264", "aac", 320), (video.Video!.VideoCodec, video.Video.AudioCodec, video.Video.Width));
        Assert.True(video.IsEdited);
        Assert.Null(VideoService.EditBlockedReason());

        // the answer to the marks has no development for a video: the turn stays
        await CatalogService.SetRatingAsync([video.Id], 4);
        Assert.Equal((4, 1), (TestData.Photo("MVI_0001.MOV").Marks.Rating, TestData.Photo("MVI_0001.MOV").VideoRotation));

        // another device's edit through the change feed
        _server.EditFromElsewhere("10", each => each with { TrimEndMs = null, FlipHorizontal = true });
        Assert.True(await LibraryService.PollAsync());
        video = TestData.Photo("MVI_0001.MOV");
        Assert.Equal((null, true, 1), (video.VideoEdit.TrimEndMs, video.VideoFlip, video.VideoRotation));
    }

    [Fact]
    public async Task An_edit_sends_only_what_changed_and_null_clears_the_end()
    {
        _server.AddVideo("10", Album, "MVI_0001.MOV", Original, Facts with { TrimEndMs = 2500 });
        await OpenAsync();
        var video = TestData.Photo("MVI_0001.MOV");
        var edit = video.VideoEdit;

        await VideoService.SaveEditAsync(video.Id, new VideoEditChange(edit with { TrimStartMs = 700 }, 0, false, edit, 0, false));
        await VideoService.SaveEditAsync(video.Id, new VideoEditChange(edit with { TrimStartMs = 700, TrimEndMs = null }, 0, false, edit with { TrimStartMs = 700 }, 0, false));
        await VideoService.SaveEditAsync(video.Id, new VideoEditChange(VideoEdit.Empty, 3, true, VideoEdit.Empty, 0, false));

        Assert.Equal(["{\"trimStartMs\":700}", "{\"trimEndMs\":null}", "{\"rotation\":3,\"flipHorizontal\":true}"],
            _server.VideoBodies.Select(body => body.ToJsonString()));
        var stored = _server.Video("10");
        Assert.Equal((700, (int?)null, 3, true), (stored.TrimStartMs, stored.TrimEndMs, stored.Rotation, stored.FlipHorizontal));
        video = TestData.Photo("MVI_0001.MOV");
        Assert.Equal((700, (int?)null, 3, true), (video.VideoEdit.TrimStartMs, video.VideoEdit.TrimEndMs, video.VideoRotation, video.VideoFlip));
        Assert.DoesNotContain(_server.Requests, request => request.EndsWith("/media/10/develop", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_range_under_a_tenth_of_a_second_is_refused_here_and_by_matphoto()
    {
        _server.AddVideo("10", Album, "MVI_0001.MOV", Original, Facts);
        await OpenAsync();
        var video = TestData.Photo("MVI_0001.MOV");

        var refused = await Assert.ThrowsAsync<BusinessException>(() => VideoService.SaveEditAsync(video.Id,
            new VideoEditChange(new VideoEdit { TrimStartMs = 1000, TrimEndMs = 1050 }, 0, false, VideoEdit.Empty, 0, false)));
        Assert.Empty(_server.VideoBodies);
        Assert.Contains("0,1", refused.Message, StringComparison.Ordinal);

        // what reaches MatPhoto anyway gets its 400 with the field
        using var client = MatPhotoClient.Create("https://photo.example.com", FakeMatPhoto.Token);
        var end = await Assert.ThrowsAsync<BusinessException>(() => client.PutVideoAsync(FakeMatPhoto.LibraryId, "10", new() { ["trimEndMs"] = 50 }, default));
        var mute = await Assert.ThrowsAsync<BusinessException>(() => client.PutVideoAsync(FakeMatPhoto.LibraryId, "10", new() { ["mute"] = null }, default));
        Assert.Equal(("trimEndMs", "mute"), (end.Field, mute.Field));
    }

    [Fact]
    public async Task An_older_matphoto_plays_the_original_and_says_editing_needs_an_update()
    {
        _server.VideoApi = false;
        _server.AddVideo("10", Album, "MVI_0001.MOV", Original, Facts);
        await OpenAsync();
        var video = TestData.Photo("MVI_0001.MOV");
        Assert.Null(video.DurationMs);

        Assert.Equal("Zum Bearbeiten von Videos braucht MatPhoto ein Update.", VideoService.EditBlockedReason());
        var refused = await Assert.ThrowsAsync<BusinessException>(() => VideoService.SaveEditAsync(video.Id,
            new VideoEditChange(new VideoEdit { Mute = true }, 0, false, VideoEdit.Empty, 0, false)));
        Assert.Equal("Zum Bearbeiten von Videos braucht MatPhoto ein Update.", refused.Message);
        Assert.Equal(Original, await File.ReadAllBytesAsync(await VideoService.SystemPlayerFileAsync(video)));

        var result = await ExportService.ExportAsync([video.Id], new ExportPreset { Name = "Test" }, Path.Combine(_data.Folder, "mp4"), videoMode: VideoExportMode.ServerMp4);
        Assert.Equal((0, 1), (result.Exported, result.Failed));
    }

    [Fact]
    public async Task A_matphoto_updated_back_or_without_the_put_says_so_at_the_edit()
    {
        _server.AddVideo("10", Album, "MVI_0001.MOV", Original, Facts);
        await OpenAsync();
        var video = TestData.Photo("MVI_0001.MOV");

        // the video came with its video API; PUT …/video then answers 404 (another MatPhoto behind the same address)
        _server.VideoApi = false;
        var refused = await Assert.ThrowsAsync<BusinessException>(() => VideoService.SaveEditAsync(video.Id,
            new VideoEditChange(new VideoEdit { Mute = true }, 0, false, VideoEdit.Empty, 0, false)));
        Assert.Equal("Zum Bearbeiten von Videos braucht MatPhoto ein Update.", refused.Message);
        Assert.Equal("Zum Bearbeiten von Videos braucht MatPhoto ein Update.", VideoService.EditBlockedReason());
    }

    [Fact]
    public async Task A_viewer_cannot_edit_a_video()
    {
        _server.CanWrite = false;
        _server.AddVideo("10", Album, "MVI_0001.MOV", Original, Facts);
        await OpenAsync();
        var video = TestData.Photo("MVI_0001.MOV");

        await Assert.ThrowsAsync<BusinessException>(() => VideoService.SaveEditAsync(video.Id,
            new VideoEditChange(new VideoEdit { Mute = true }, 0, false, VideoEdit.Empty, 0, false)));
        Assert.Empty(_server.VideoBodies);
    }

    [Fact]
    public async Task An_original_is_downloaded_once_to_disk_and_the_downloads_keep_their_limit()
    {
        _server.AddVideo("10", Album, "MVI_0001.MOV", Original, Facts);
        _server.AddVideo("11", Album, "MVI_0002.MOV", Original, Facts);
        await OpenAsync();
        var source = LibraryService.RequireSession().Source;
        var first = TestData.Photo("MVI_0001.MOV");

        // the tile, the player and an export at once: one download, one file
        var paths = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(() => source.GetOriginalAsync(first, default))));
        Assert.Single(paths.Distinct());
        Assert.Equal([null], _server.Ranges);
        Assert.Equal(Original, await File.ReadAllBytesAsync(paths[0]));
        var folder = Path.GetDirectoryName(paths[0])!;
        Assert.Empty(Directory.GetFiles(folder, "*.part"));

        // a second one over the limit: the one read longest ago goes
        MatPhotoSource.DownloadLimit = Original.Length + 10;
        File.SetLastAccessTimeUtc(paths[0], DateTime.UtcNow.AddHours(-1));
        var second = await source.GetOriginalAsync(TestData.Photo("MVI_0002.MOV"), default);
        Assert.True(File.Exists(second));
        Assert.False(File.Exists(paths[0]));
    }

    [Fact]
    public async Task Play_and_render_wait_while_matphoto_prepares_them_and_say_when_it_failed()
    {
        _server.AddVideo("10", Album, "CLIP0001.3GP", Original, Facts with { TrimStartMs = 500, Play = "browser" });
        _server.PrepareRounds = 2;
        await OpenAsync();
        var video = TestData.Photo("CLIP0001.3GP");

        // the system player gets MatPhoto's MP4
        var playable = await VideoService.SystemPlayerFileAsync(video);
        Assert.EndsWith("-play.mp4", playable, StringComparison.Ordinal);
        Assert.Equal(Suffixed("play"), await File.ReadAllBytesAsync(playable));
        Assert.Equal(3, _server.Requests.Count(request => request == "GET libraries/7/media/10/play"));
        Assert.True(VideoService.HasRendition);

        var folder = Path.Combine(_data.Folder, "mp4");
        var result = await ExportService.ExportAsync([video.Id], new ExportPreset { Name = "Test" }, folder, videoMode: VideoExportMode.ServerMp4);
        Assert.Equal((1, 0), (result.Exported, result.Failed));
        Assert.Equal(Suffixed("render"), await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(folder))));

        // a rendition MatPhoto could not make: its message
        _server.RenditionFails = true;
        var source = LibraryService.RequireSession().Source;
        var failed = await Assert.ThrowsAsync<BusinessException>(() => source.RenderVideoAsync(video with { EditStamp = "other" }, null, default));
        Assert.Equal("Das Video konnte nicht umgewandelt werden.", failed.Message);
    }

    [Fact]
    public async Task A_range_stream_keeps_one_response_for_reading_on_and_opens_another_for_a_seek_back()
    {
        _server.AddVideo("10", Album, "MVI_0001.MOV", Original, Facts);
        using var client = Client(FakeMatPhoto.Token);
        await using var stream = await HttpRangeStream.OpenAsync(client, Address, default);
        Assert.Equal(Original.Length, stream.Length);

        var read = await Task.Run(() =>
        {
            var buffer = new byte[1000];
            stream.ReadExactly(buffer);

            // a small step forward reads on in the same response
            stream.Seek(5000, SeekOrigin.Current);
            stream.ReadExactly(buffer);
            var opened = stream.Opened;

            // back to the start: a new response, then everything to the end
            stream.Position = 0;
            var all = new MemoryStream();
            stream.CopyTo(all);
            return (opened, all.ToArray());
        });

        Assert.Equal(1, read.opened);
        Assert.Equal(Original, read.Item2);
        Assert.Equal([0L, 0L], _server.Ranges);
        Assert.Equal(0, _server.WithoutToken);
    }

    [Fact]
    public async Task A_range_stream_fails_as_io_when_the_server_stops_sending_or_the_sign_in_is_gone()
    {
        MatPhotoClient.IdleTimeout = TimeSpan.FromMilliseconds(300);
        using var stalling = new HttpClient(new StallingServer());
        await using var stream = await HttpRangeStream.OpenAsync(stalling, new Uri("https://photo.example.com/file"), default);
        var stopped = await Task.Run(() => Assert.Throws<IOException>(() => stream.ReadExactly(new byte[10])));
        Assert.Equal("MatPhoto sendet nicht weiter.", stopped.Message);

        _server.AddVideo("10", Album, "MVI_0001.MOV", Original, Facts);
        using var signedOut = Client(null);
        var gone = await Assert.ThrowsAsync<StorageException>(() => HttpRangeStream.OpenAsync(signedOut, Address, default));
        Assert.Equal(StorageErrorKind.Authentication, gone.Kind);
    }

    [Fact]
    public async Task A_video_matphoto_has_not_read_yet_comes_with_nulls_and_the_library_opens()
    {
        // MatPhoto sends null for what it does not know yet (not probed, no ffmpeg): frameRate, durationMs, width, height, the codecs
        _server.AddVideo("10", Album, "MVI_0001.MOV", Original, new MatPhotoVideoDto { Play = "pending" });
        _server.AddVideo("11", Album, "VOICE.M4A.3GP", Original, Facts with { VideoCodec = null, FrameRate = null, Width = null, Height = null, DurationMs = 4000 });
        await OpenAsync();

        var unknown = TestData.Photo("MVI_0001.MOV");
        Assert.Equal(((int?)null, (VideoFacts?)null, VideoEdit.Empty), (unknown.DurationMs, unknown.Video, unknown.VideoEdit));
        var sound = TestData.Photo("VOICE.M4A.3GP");
        Assert.Equal((4000, false, 0.0), (sound.DurationMs, sound.Video!.HasVideo, sound.Video.FrameRate));
        Assert.Equal(5, CatalogService.Count(PhotoScope.All));
    }

    [Fact]
    public async Task A_video_gone_from_matphoto_says_so_and_leaves_editing_on_for_the_others()
    {
        _server.AddVideo("10", Album, "MVI_0001.MOV", Original, Facts);
        _server.AddVideo("11", Album, "MVI_0002.MOV", Original, Facts with { Mute = true, VideoCodec = null });
        await OpenAsync();
        var video = TestData.Photo("MVI_0001.MOV");

        _server.RemoveFromElsewhere("10");
        var gone = await Assert.ThrowsAsync<BusinessException>(() => VideoService.SaveEditAsync(video.Id,
            new VideoEditChange(new VideoEdit { Mute = true }, 0, false, VideoEdit.Empty, 0, false)));
        Assert.Equal("Dieses Video gibt es nicht mehr.", gone.Message);
        Assert.Null(VideoService.EditBlockedReason());
        var source = LibraryService.RequireSession().Source;
        Assert.Equal("Dieses Video gibt es nicht mehr.", (await Assert.ThrowsAsync<BusinessException>(() => source.RenderVideoAsync(video, null, default))).Message);
        Assert.Equal("Dieses Video gibt es nicht mehr.", (await Assert.ThrowsAsync<BusinessException>(() => source.GetPlayableAsync(video, null, default))).Message);

        // a sound alone with its sound removed: MatPhoto renders nothing (its bare 404) – no update is needed for that
        var silent = await Assert.ThrowsAsync<BusinessException>(() => source.RenderVideoAsync(TestData.Photo("MVI_0002.MOV"), null, default));
        Assert.Contains("kein Bild", silent.Message, StringComparison.Ordinal);
        Assert.Null(VideoService.EditBlockedReason());
    }

    [Fact]
    public async Task A_storage_away_a_moment_and_a_long_queue_are_waited_for_and_a_preparation_that_stands_still_given_up()
    {
        _server.AddVideo("10", Album, "CLIP0001.3GP", Original, Facts with { Play = "browser" });
        _server.AddVideo("11", Album, "CLIP0002.3GP", Original, Facts with { Play = "browser" });
        await OpenAsync();
        var video = TestData.Photo("CLIP0001.3GP");
        var source = LibraryService.RequireSession().Source;

        // 503 { state: "unavailable" } with Retry-After: asked again, like a 202
        _server.UnavailableRounds = 2;
        Assert.Equal(Suffixed("play"), await File.ReadAllBytesAsync(await source.GetPlayableAsync(video, null, default)));

        // the progress stands but the place in the queue moves: that is progress
        MatPhotoClient.PreparationPatience = TimeSpan.FromMilliseconds(100);
        _server.PrepareDelay = TimeSpan.FromMilliseconds(60);
        (_server.ProgressStands, _server.QueueMoves, _server.PrepareRounds) = (true, true, 5);
        Assert.Equal(Suffixed("render"), await File.ReadAllBytesAsync((await source.RenderVideoAsync(video, null, default))!));

        // nothing moves at all: given up with a message
        _server.QueueMoves = false;
        var stands = await Assert.ThrowsAsync<StorageException>(() => source.RenderVideoAsync(TestData.Photo("CLIP0002.3GP"), null, default));
        Assert.Contains("nicht fertig", stands.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_play_says_what_came_and_names_the_file_after_it()
    {
        _server.AddVideo("10", Album, "MVI_0001.MOV", Original, Facts with { Play = "direct" });
        await OpenAsync();

        // the original of a video every browser plays (sent as video/mp4): it keeps its extension
        var playable = await VideoService.SystemPlayerFileAsync(TestData.Photo("MVI_0001.MOV"));
        Assert.EndsWith("-play.MOV", playable, StringComparison.Ordinal);
        Assert.Equal(Original, await File.ReadAllBytesAsync(playable));
    }

    [Fact]
    public async Task A_server_that_never_answers_holds_nothing_for_longer_than_the_idle_timeout()
    {
        _server.AddVideo("10", Album, "MVI_0001.MOV", Original, Facts);
        await OpenAsync();
        var video = TestData.Photo("MVI_0001.MOV");
        var source = LibraryService.RequireSession().Source;
        MatPhotoClient.IdleTimeout = TimeSpan.FromMilliseconds(300);
        _server.HoldFiles = new TaskCompletionSource();

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var first = await Assert.ThrowsAsync<StorageException>(() => source.GetOriginalAsync(video, default));
        Assert.Equal("MatPhoto antwortet nicht.", first.Message);

        // the lock of the download was given back: the next one is not stuck behind it
        await Assert.ThrowsAsync<StorageException>(() => source.GetOriginalAsync(video, default));
        using var client = Client(FakeMatPhoto.Token);
        await Assert.ThrowsAsync<StorageException>(() => HttpRangeStream.OpenAsync(client, Address, default));
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        _server.HoldFiles.SetResult();
    }

    [Fact]
    public async Task A_range_read_ends_with_the_input_that_reads_it()
    {
        // the idle timeout is long: what ends the read is the input's cancel
        using var stalling = new HttpClient(new StallingServer());
        var stream = await HttpRangeStream.OpenAsync(stalling, new Uri("https://photo.example.com/file"), default);
        using var input = VideoInput.FromStream(stream, "file.mp4");
        Assert.False(stream.StopWhen!());
        using var cancel = new CancellationTokenSource();
        input.Cancellation = cancel.Token;
        cancel.CancelAfter(300);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var stopped = await Task.Run(() => Assert.Throws<IOException>(() => stream.ReadExactly(new byte[10])));
        Assert.Equal("Das Lesen des Videos wurde beendet.", stopped.Message);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    [VideoFact]
    public async Task A_large_original_is_read_through_ranges_with_its_frames_and_a_seek()
    {
        MatPhotoSource.StreamAbove = 0;
        _server.AddVideo("10", Album, "MVI_0001.MOV", Original, Facts);
        await OpenAsync();
        var video = TestData.Photo("MVI_0001.MOV");
        var source = LibraryService.RequireSession().Source;

        var open = await source.OpenVideoAsync(video, null, default);
        var (width, later) = await Task.Run(() =>
        {
            using var input = open();
            using var first = VideoFrames.Read(input, 0, 0);
            using var again = open();
            using var frame = VideoFrames.Read(again, 2400, 0, out var at);
            return (first.Width, at);
        });

        Assert.Equal(320, width);
        Assert.InRange(later, 2300, 2450);

        // nothing downloaded whole, no request without the token in its header
        Assert.DoesNotContain(null, _server.Ranges);
        Assert.InRange(_server.Ranges.Count, 2, 20);
        Assert.Equal(0, _server.WithoutToken);
        Assert.DoesNotContain(_server.Requests, request => request.Contains("token", StringComparison.OrdinalIgnoreCase));
    }

    private static byte[] Original { get; } = File.ReadAllBytes(VideoFixtures.Path("h264-aac.mov"));

    /// <summary>What the fake sends as a rendition: the original with the name of the request behind it.</summary>
    private static byte[] Suffixed(string kind) => [.. Original, .. System.Text.Encoding.ASCII.GetBytes(kind)];

    private static Uri Address => new("https://photo.example.com/api/apps/v1/libraries/7/media/10/original");

    private HttpClient Client(string? token)
    {
        var client = new HttpClient(_server, disposeHandler: false);
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    private static async Task OpenAsync()
    {
        var library = LibraryService.Save(new LibraryInput
        {
            Name = "Familie",
            Kind = LibraryKind.MatPhoto,
            ServerUrl = "https://photo.example.com",
            RemoteLibraryId = FakeMatPhoto.LibraryId,
            AccountName = "anna@example.com",
            Token = FakeMatPhoto.Token,
        });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
    }

    /// <summary>A server that tells the length and then sends nothing.</summary>
    private sealed class StallingServer : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var answer = request.Method == HttpMethod.Head
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) }
                : new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new StreamContent(new Stalling()) };
            answer.Content.Headers.ContentLength = 1000;
            return Task.FromResult(answer);
        }
    }

    private sealed class Stalling : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => 0; set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

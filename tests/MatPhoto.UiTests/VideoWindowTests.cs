using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;
using MatPhoto.Core.Video.Playback;
using MatPhoto.Core.Sources;
using MatPhoto.Pages;
using MatPhoto.Tests;

namespace MatPhoto.UiTests;

/// <summary>
/// The video view against a <see cref="FakeVideoPlayer"/> (no engine, no sound device): the tile with its length, opening from the grid, stepping between photos
/// and videos, the transport bar and the keys, full screen, a library switch, a video that cannot be played, no engine, light and dark. Every test ends with
/// every player stopped (<see cref="VideoController.OpenForTests"/>).
/// </summary>
public sealed class VideoWindowTests : IDisposable
{
    private static readonly VideoFacts Facts = new()
    {
        DurationMs = 3000, CodedWidth = 176, CodedHeight = 144, Width = 176, Height = 144, FrameRate = 15, VideoCodec = "h263", AudioCodec = "amr_nb",
        AudioChannels = 1, AudioSampleRate = 8000, Container = "mov,mp4,m4a,3gp,3g2,mj2",
    };

    private readonly TestData _data = new();
    private readonly List<FakeVideoPlayer> _players = [];

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public async Task The_tile_of_a_video_shows_its_length_and_enter_opens_the_video_view()
    {
        var (window, video) = await OpenAsync();
        window.PhotosPage.Grid.Select(video.Id);
        await TestData.UntilAsync(() => window.PhotosPage.Grid.GetVisualDescendants().OfType<PhotoTile>().Any(each => each.Photo.Id == video.Id), "the video's tile on the screen");
        var tile = window.PhotosPage.Grid.GetVisualDescendants().OfType<PhotoTile>().Single(each => each.Photo.Id == video.Id);
        Assert.True(Shows(tile, "0:03"));

        Press(window.PhotosPage.Grid, Key.Enter);
        var page = await VideoPageAsync(window, video);

        Assert.Equal(PlayerState.Ready, page.Player!.State);
        Assert.Equal("CLIP0001.3GP", page.Video!.FileName);
        Assert.Equal("176 × 144 · H.263 · AMR-NB · 15 fps", page.Facts);
        Assert.Equal("Länge 0:03", page.Length);
        Assert.Equal("0:00 / 0:03", page.Transport.TimeText);
        await TestData.UntilAsync(() => page.View.ShowsFrame, "the first frame");
        Assert.Contains(page.Filmstrip.Items.OfType<PhotoRecord>(), item => item.Kind == MediaKind.Photo);

        // Esc: back to the grid, the player stopped
        Press(page, Key.Escape);
        await TestData.SettleAsync();
        Assert.IsType<PhotosPage>(window.CurrentPage);
        Assert.True(_players[0].IsStopped);
    }

    [AvaloniaFact]
    public async Task The_keys_and_the_transport_bar_play_pause_seek_step_loop_and_mute()
    {
        var (window, video) = await OpenAsync();
        window.ShowDevelop(video.Id, window.PhotosPage.Grid.Photos);
        var page = await VideoPageAsync(window, video);
        var player = _players[^1];

        Press(page, Key.Space);
        Assert.Equal(PlayerState.Playing, player.State);
        player.Advance(1000);
        await TestData.UntilAsync(() => page.Transport.TimeText == "0:01 / 0:03", "the time while playing");
        Assert.Equal("Pause", Avalonia.Automation.AutomationProperties.GetName(page.Transport.PlayButton));
        Press(page, Key.K);
        Assert.Equal(PlayerState.Paused, player.State);

        Press(page, Key.L);
        Press(page, Key.J);
        Press(page, Key.OemPeriod);
        Press(page, Key.OemComma);
        Press(page, Key.Home);
        Press(page, Key.End);
        Assert.Equal(["Open", "Mute False", "Volume 1", "Play", "Pause", "Seek 2999 exact", "Seek 0 exact", "Step 1", "Step -1", "Seek 0 exact", "Seek 2999 exact"],
            player.Commands);

        // the transport bar: loop, frame steps, the timeline, mute
        page.Transport.Loop.IsChecked = true;
        Assert.True(player.IsLooping);
        page.Transport.FrameForward.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("Step 1", player.Commands[^1]);
        page.Transport.Timeline.Value = 0.5;
        Assert.Equal("Seek 1500 exact", player.Commands[^1]);
        Press(page, Key.M);
        Assert.True(player.IsMuted);
        Assert.True(page.Transport.Mute.IsChecked);
        Press(page, Key.M);
        Assert.False(player.IsMuted);

        // at the end without loop: paused there
        page.Transport.Loop.IsChecked = false;
        Press(page, Key.Space);
        player.Advance(5000);
        await TestData.UntilAsync(() => player.State == PlayerState.Ended, "the end of the video");
    }

    [AvaloniaFact]
    public async Task Stepping_goes_from_a_photo_to_the_video_and_back_in_the_same_list()
    {
        var (window, video) = await OpenAsync();
        var items = window.PhotosPage.Grid.Photos;
        var index = items.ToList().FindIndex(each => each.Id == video.Id);
        var before = items[index - 1];
        Assert.Equal(MediaKind.Photo, before.Kind);

        window.ShowDevelop(before.Id, items);
        await TestData.UntilAsync(() => window.DevelopPage.Photo?.Id == before.Id, "the photo before the video");
        await window.DevelopPage.Showing;
        Press(window.DevelopPage, Key.Right);
        var page = await VideoPageAsync(window, video);
        Assert.Same(page, window.CurrentPage);

        Press(page, Key.Left);
        await TestData.UntilAsync(() => window.CurrentPage is DevelopPage { Photo: { } shown } && shown.Id == before.Id, "the photo view again");
        await TestData.UntilAsync(() => VideoController.OpenForTests == 0, "the player stopped");
        Assert.True(_players[0].IsStopped);

        // going back leads to the grid, not through the views
        window.GoBack();
        Assert.IsType<PhotosPage>(window.CurrentPage);
    }

    [AvaloniaFact]
    public async Task Full_screen_comes_with_F11_or_a_double_click_and_Esc_leaves_it_first()
    {
        var (window, video) = await OpenAsync();
        window.ShowDevelop(video.Id, window.PhotosPage.Grid.Photos);
        var page = await VideoPageAsync(window, video);

        Press(page, Key.F11);
        Assert.True(page.IsFullScreen);
        Assert.Equal(WindowState.FullScreen, window.WindowState);
        Assert.True(window.IsSidebarCollapsed);
        Press(page, Key.Escape);
        await TestData.SettleAsync();
        Assert.False(page.IsFullScreen);
        Assert.NotEqual(WindowState.FullScreen, window.WindowState);
        Assert.Same(page, window.CurrentPage);
    }

    [AvaloniaFact]
    public async Task A_library_switch_takes_the_view_away_and_stops_the_player()
    {
        var (window, video) = await OpenAsync();
        var other = LibraryService.Save(new LibraryInput { Name = "Andere", Kind = LibraryKind.Folder, FolderPath = Directory.CreateDirectory(Path.Combine(_data.Folder, "Andere")).FullName });
        window.ShowDevelop(video.Id, window.PhotosPage.Grid.Photos);
        await VideoPageAsync(window, video);

        await window.OpenLibraryAsync(other.Id);
        await TestData.SettleAsync();
        Assert.IsType<PhotosPage>(window.CurrentPage);
        await TestData.UntilAsync(() => VideoController.OpenForTests == 0, "the player stopped");
        Assert.True(_players[0].IsStopped);
    }

    [AvaloniaFact]
    public async Task A_video_that_cannot_be_played_and_a_computer_without_the_engine_offer_the_systems_player()
    {
        var (window, video) = await OpenAsync(failure: "MatPhoto kann dieses Video nicht abspielen (H.263).");
        window.ShowDevelop(video.Id, window.PhotosPage.Grid.Photos);
        var page = window.VideoPage;
        await TestData.UntilAsync(() => page.Message is not null, "the message");
        Assert.Equal("MatPhoto kann dieses Video nicht abspielen (H.263).", page.Message);
        var open = Assert.Single(page.MessageButtons);
        open.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => _data.Opened.Count == 1, "the system's player");
        Assert.EndsWith("CLIP0001.3GP", _data.Opened[0], StringComparison.Ordinal);

        window.GoBack();
        await TestData.SettleAsync();
        VideoService.AvailableForTests = false;
        window.ShowDevelop(video.Id, window.PhotosPage.Grid.Photos);
        await TestData.UntilAsync(() => page.Message is not null, "the message");
        Assert.Equal("Die Videowiedergabe ist auf diesem Computer nicht verfügbar (die Video-Bibliotheken fehlen).", page.Message);
        Assert.Single(page.MessageButtons);

        // photos are not touched by it
        Assert.Equal(16, window.PhotosPage.Grid.Photos.Count(item => item.Kind == MediaKind.Photo)); // the rejected one is no memory
    }

    [AvaloniaFact]
    public async Task Without_a_sound_device_the_view_says_so_and_a_turned_file_stands_upright()
    {
        var turned = Facts with { CodedWidth = 320, CodedHeight = 180, Width = 180, Height = 320, FileQuarters = 1 };
        var (window, video) = await OpenAsync(facts: turned, noAudioDevice: true);
        window.ShowDevelop(video.Id, window.PhotosPage.Grid.Photos);
        var page = await VideoPageAsync(window, video);

        await TestData.UntilAsync(() => page.Note is not null, "the note");
        Assert.Equal("Kein Audiogerät – das Video läuft ohne Ton.", page.Note);
        Assert.Equal(1, page.View.Quarters);
        Assert.Equal(90, page.View.Rotation!.Angle);
        await TestData.UntilAsync(() => page.View.ShowsFrame, "the first frame");
        Assert.Equal(new Avalonia.PixelSize(320, 180), page.View.FrameSize);
    }

    [AvaloniaFact]
    public async Task Back_from_a_form_the_video_opens_again_hidden_it_pauses_and_full_screen_is_not_remembered()
    {
        var (window, video) = await OpenAsync();
        window.ShowDevelop(video.Id, window.PhotosPage.Grid.Photos);
        var page = await VideoPageAsync(window, video);

        // a form over the view, and back
        window.ShowAlbumForm(SamplePhotos.VideoAlbum);
        await TestData.SettleAsync();
        await TestData.UntilAsync(() => VideoController.OpenForTests == 0, "the player stopped under the form");
        window.GoBack();
        await TestData.UntilAsync(() => page.Player is { State: PlayerState.Ready } && _players.Count == 2, "the video opened again");

        // to the tray while playing: it pauses
        Press(page, Key.Space);
        Assert.Equal(PlayerState.Playing, _players[^1].State);
        window.Hide();
        await TestData.SettleAsync();
        Assert.Equal(PlayerState.Paused, _players[^1].State);
        window.Show();
        await TestData.SettleAsync();

        // full screen is for the moment: the window starts again as it was
        Press(page, Key.F11);
        await TestData.SettleAsync();
        Assert.NotEqual("FullScreen", SettingsService.Get().WindowMode);
        Press(page, Key.F11);
        await TestData.SettleAsync();
        Assert.False(page.IsFullScreen);
    }

    [AvaloniaFact]
    public async Task A_focused_timeline_keeps_its_arrows_and_a_focused_button_its_space()
    {
        var (window, video) = await OpenAsync();
        window.ShowDevelop(video.Id, window.PhotosPage.Grid.Photos);
        var page = await VideoPageAsync(window, video);
        var player = _players[^1];

        Press(page.Transport.Timeline, Key.Right);
        Press(page.Transport.Volume, Key.Left);
        Press(page.Transport.FrameForward, Key.Space);
        await TestData.SettleAsync();
        Assert.Same(page, window.CurrentPage);
        Assert.Equal(video.Id, page.Video!.Id);
        Assert.DoesNotContain("Play", player.Commands);
    }

    [AvaloniaFact]
    public async Task The_panel_trims_turns_mutes_and_sets_the_poster_into_the_xmp_file_with_undo()
    {
        var (window, video) = await OpenAsync();
        window.ShowDevelop(video.Id, window.PhotosPage.Grid.Photos);
        var page = await VideoPageAsync(window, video);
        var player = _players[^1];
        var sidecar = Path.Combine(_data.Folder, "Familienfotos", video.Path.Replace('/', Path.DirectorySeparatorChar));
        Press(page, Key.E);
        Assert.True(page.PanelToggle.IsChecked);
        Assert.Null(page.EditPanel.LockedText);

        // I at the frame shown near 1 s, O near 2 s (the end after that frame), T near 1.5 s (the fake player shows frames of 67 ms)
        player.Seek(1000);
        Press(page, Key.I);
        player.Seek(2000);
        Press(page, Key.O);
        player.Seek(1500);
        Press(page, Key.T);
        await page.FlushAsync();
        var edit = Core.Files.XmpSidecar.Read(sidecar)!.Video;
        Assert.Equal(938, edit.TrimStartMs);
        Assert.Equal(2010, edit.TrimEndMs);
        Assert.Equal(1474, edit.PosterTimeMs);
        Assert.Contains($"Range {edit.TrimStartMs}-{edit.TrimEndMs}", player.Commands);
        Assert.Equal("Gespeichert", page.SaveState);

        // turned right with the mirror on: as seen (DevelopSettings.Turned)
        page.EditPanel.FlipSwitch.IsChecked = true;
        Press(page, Key.Right, Ui.CommandKey.Modifier);
        Assert.Equal((3, true), (page.ShownEdit.Rotation, page.ShownEdit.Flip));
        Assert.Equal(270, page.View.Rotation!.Angle);
        page.EditPanel.MuteSwitch.IsChecked = true;
        Assert.True(player.IsMuted);
        await page.FlushAsync();
        var written = Core.Files.XmpSidecar.Read(sidecar)!;
        Assert.Equal((3, true, true), (written.Develop.Rotation, written.Develop.FlipHorizontal, written.Video.Mute));
        Assert.Equal((3, true), (CatalogService.Find(video.Id)!.VideoRotation, CatalogService.Find(video.Id)!.VideoFlip));

        // undo: the sound back, written
        Press(page, Key.Z, Ui.CommandKey.Modifier);
        Assert.False(page.ShownEdit.Edit.Mute);
        await page.FlushAsync();
        Assert.False(Core.Files.XmpSidecar.Read(sidecar)!.Video.Mute);

        // a time typed into the field
        page.EditPanel.StartText.Text = "0:00,500";
        page.EditPanel.StartText.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = page.EditPanel.StartText });
        await page.FlushAsync();
        Assert.Equal(467, Core.Files.XmpSidecar.Read(sidecar)!.Video.TrimStartMs);
    }

    [AvaloniaFact]
    public async Task The_video_view_opens_in_light_and_dark()
    {
        var (window, video) = await OpenAsync();
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Avalonia.Application.Current!.RequestedThemeVariant = theme;
            window.ShowDevelop(video.Id, window.PhotosPage.Grid.Photos);
            await VideoPageAsync(window, video);
            await TestData.SettleAsync();
            Assert.NotNull(window.CaptureRenderedFrame());
            window.GoBack();
            await TestData.SettleAsync();
        }

        Avalonia.Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
    }

    [VideoFact]
    public async Task With_the_engine_the_grid_gets_the_poster_and_the_real_player_plays_into_the_view()
    {
        await _data.OpenSamplesAsync(withVideo: true);
        var clock = new ManualClock();
        FfmpegVideoPlayer? real = null;
        VideoService.PlayerFactory = (photo, _) =>
        {
            var file = Path.Combine(_data.Folder, "Familienfotos", photo.Path.Replace('/', Path.DirectorySeparatorChar));
            // never a real sound device in a UI test
            return real = new FfmpegVideoPlayer(() => Core.Video.VideoInput.FromFile(file), photo.VideoEdit, clock, () => new NullAudioOutput(clock, hasDevice: true));
        };
        var window = await TestData.WindowAsync();
        await TestData.UntilAsync(() => window.PhotosPage.Grid.Photos.Count == 17, "16 photos (the rejected one is no memory) and the video in the grid");
        var video = window.PhotosPage.Grid.Photos.Single(item => item.Kind == MediaKind.Video);
        Assert.NotNull(await ThumbnailService.GetThumbnailAsync(video));
        Assert.Equal(3000, CatalogService.Find(video.Id)!.DurationMs);

        window.ShowDevelop(video.Id, window.PhotosPage.Grid.Photos);
        var page = await VideoPageAsync(window, CatalogService.Find(video.Id)!);
        await TestData.UntilAsync(() => page.View.ShowsFrame && page.View.FrameTimeMs == 0, "the first frame of the engine");
        Assert.Equal("176 × 144 · H.263 · AMR-NB · 15 fps", page.Facts);

        Press(page, Key.Space);

        // the clock moves only after the player's thread turned on its last time: a busy machine makes it slower, never different (GitHub's Intel Mac was at 933 ms after 30 s)
        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (page.View.FrameTimeMs < 1000 && DateTime.UtcNow < deadline)
        {
            clock.Advance(40);
            var turns = real!.Turns;
            while (real.State == PlayerState.Playing && real.Turns < turns + 3 && DateTime.UtcNow < deadline)
            {
                await TestData.SettleAsync(1);
            }

            await TestData.SettleAsync(1);
        }

        Assert.InRange(page.View.FrameTimeMs, 1000, 1400);
        Assert.Equal(PlayerState.Playing, real!.State);
        window.GoBack();
        await TestData.UntilAsync(() => VideoController.OpenForTests == 0, "the player stopped");
        await real.Ended;
    }

    [VideoFact]
    public async Task With_the_engine_a_still_and_a_copy_go_into_the_album()
    {
        await _data.OpenSamplesAsync(withVideo: true);
        var clock = new ManualClock();
        VideoService.PlayerFactory = (photo, _) =>
        {
            var file = Path.Combine(_data.Folder, "Familienfotos", photo.Path.Replace('/', Path.DirectorySeparatorChar));
            return new FfmpegVideoPlayer(() => Core.Video.VideoInput.FromFile(file), photo.VideoEdit, clock, () => new NullAudioOutput(clock, hasDevice: true));
        };
        var window = await TestData.WindowAsync();
        await TestData.UntilAsync(() => window.PhotosPage.Grid.Photos.Count == 17, "16 photos (the rejected one is no memory) and the video in the grid");
        var video = window.PhotosPage.Grid.Photos.Single(item => item.Kind == MediaKind.Video);
        window.ShowDevelop(video.Id, window.PhotosPage.Grid.Photos);
        var page = await VideoPageAsync(window, video);
        page.Player!.Seek(1200);
        await TestData.UntilAsync(() => page.Player.PositionMs >= 1133, "the frame of 1.2 s");

        page.StillButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await page.Saving;
        page.CopyButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await page.Saving;

        var album = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Album, AlbumPath = SamplePhotos.VideoAlbum }).Items;
        Assert.Contains(album, item => item.FileName == "CLIP0001 (Standbild 00-01).jpg" && item.Kind == MediaKind.Photo);
        Assert.Contains(album, item => item.FileName == "CLIP0001 (bearbeitet).3gp" && item.Kind == MediaKind.Video);
        Assert.Equal("Kopie „CLIP0001 (bearbeitet).3gp“ gespeichert.", page.Note);
        Assert.Equal("1 Foto, 2 Videos", Dialogs.ExportDialog.Counted(1, 2));
        Assert.Equal("3 Fotos", Dialogs.ExportDialog.Counted(3, 0));
    }

    [AvaloniaFact]
    public async Task In_a_matphoto_library_a_video_the_engine_cannot_play_comes_from_its_rendition_and_an_older_matphoto_locks_the_edit()
    {
        var server = new FakeMatPhoto();
        server.AddVideo("10", "2024/2024.06.01 Videos", "CLIP0001.3GP", new byte[4000], new MatPhotoVideoDto
        {
            DurationMs = 3000, Width = 176, Height = 144, FrameRate = 15, VideoCodec = "h263", AudioCodec = "amr_nb", Play = "browser",
        });
        Core.Sources.MatPhotoClient.HandlerFactory = () => server;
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
        VideoService.AvailableForTests = true;
        var opened = new List<bool>();
        VideoService.PlayerFactory = (photo, rendition) =>
        {
            opened.Add(rendition);
            var player = new FakeVideoPlayer(Facts, photo.VideoEdit, rendition ? null : "Der Codec dieses Videos fehlt.");
            _players.Add(player);
            return player;
        };
        var window = await TestData.WindowAsync();
        await TestData.UntilAsync(() => window.PhotosPage.Grid.Photos.Count == 4, "three photos and the video");
        var video = window.PhotosPage.Grid.Photos.Single(item => item.Kind == MediaKind.Video);
        Assert.Equal("0:03", Formats.VideoTime(video.ShownDurationMs ?? 0));

        window.ShowDevelop(video.Id, window.PhotosPage.Grid.Photos);
        await TestData.UntilAsync(() => opened.Count == 2 && window.VideoPage.Player is { State: PlayerState.Ready }, "the rendition's player");
        var page = await VideoPageAsync(window, video);
        Assert.Equal([false, true], opened);
        Assert.Null(page.Message);
        Assert.Null(page.EditPanel.LockedText);
        Assert.Equal("Das Original bleibt unverändert. MatPhoto speichert die Änderungen.", VideoService.EditFooter(video));
        window.GoBack();
        await TestData.UntilAsync(() => VideoController.OpenForTests == 0, "the player stopped");

        // a MatPhoto older than the video API: the panel says why it is locked
        server.VideoApi = false;
        server.EditFromElsewhere("10", each => each);
        await LibraryService.PollAsync();
        window.ShowDevelop(video.Id, window.PhotosPage.Grid.Photos);
        page = await VideoPageAsync(window, video);
        Assert.Equal("Zum Bearbeiten von Videos braucht MatPhoto ein Update.", page.EditPanel.LockedText);
    }

    /// <summary>The samples with the sample video (its facts in the index as the engine would read them) and a window; the players are fakes.</summary>
    private async Task<(MainWindow Window, PhotoRecord Video)> OpenAsync(string? failure = null, VideoFacts? facts = null, bool noAudioDevice = false)
    {
        await _data.OpenSamplesAsync(withVideo: true);
        var video = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.Single(item => item.Kind == MediaKind.Video);
        LibraryService.RequireSession().Store.SetVideoFacts(video.Id, facts ?? Facts, video.Size, video.Modified);
        VideoService.AvailableForTests = true;
        VideoService.PlayerFactory = (photo, _) =>
        {
            var player = new FakeVideoPlayer(facts ?? Facts, photo.VideoEdit, failure, noAudioDevice);
            _players.Add(player);
            return player;
        };
        var window = await TestData.WindowAsync();
        await TestData.UntilAsync(() => window.PhotosPage.Grid.Photos.Count == 17, "16 photos (the rejected one is no memory) and the video in the grid");
        await TestData.SettleAsync();
        return (window, CatalogService.Find(video.Id)!);
    }

    private static async Task<VideoPage> VideoPageAsync(MainWindow window, PhotoRecord video)
    {
        await TestData.UntilAsync(() => window.CurrentPage is VideoPage { Video: { } shown, Player: { State: not PlayerState.Opening } } && shown.Id == video.Id,
            "the video in the video view");
        await window.VideoPage.Opening;
        await TestData.SettleAsync();
        return window.VideoPage;
    }

    private static bool Shows(Control control, string text) => control.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == text && block.IsEffectivelyVisible);

    private static void Press(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = target });
}

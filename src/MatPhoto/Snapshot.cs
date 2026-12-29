using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using MatDesktop;
using SkiaSharp;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Pages;

namespace MatPhoto;

/// <summary>
/// "MatPhoto --snapshot &lt;folder&gt;": draws the windows of MatPhoto into PNG files without a screen (Avalonia headless with Skia, the
/// real windows, themes and fonts of the machine), in light and dark, at 1x and their natural size – the pictures of docs/images and of
/// MatLauncher's store, in MatDesktop's look. It works in a temporary data folder (Program sets it) with the drawn sample photos of
/// <see cref="SamplePhotos"/> (five albums, marks, developments, two collections) and two more libraries that are not opened (a share of
/// the NAS, MatPhoto), with a pinned clock, version 1.0.0 on the release channel and a fixed computer name. No real drive, tray icon,
/// registry value, network or update check is touched.
/// </summary>
internal static class Snapshot
{
    public const string Argument = "--snapshot";

    /// <summary>"--language en" draws the pictures in English (German without it).</summary>
    public const string LanguageArgument = "--language";

    /// <summary>What every picture shows as version, channel and computer.</summary>
    public const string Version = "1.0.0";

    public const string Channel = "release";

    public const string MachineName = "ANNA-PC";

    /// <summary>"Now" in every picture (local time): Thursday, 12 November 2026, 14:32.</summary>
    public static readonly DateTimeOffset Moment = new(new DateTime(2026, 11, 12, 14, 32, 0, DateTimeKind.Local));

    private const string ProgramFolder = @"C:\Users\Anna\AppData\Local\Programs\MatPhoto";
    private const string DataFolder = @"C:\Users\Anna\AppData\Local\MatPhoto";
    private const string CloudAddress = "https://cloud.example.com";

    /// <summary>The folder of the card the import shows, on every machine.</summary>
    private const string CardShownAs = @"E:\DCIM";

    private const string PhoneShownAs = @"D:\Handy";

    /// <summary>The folder of the sample library the library form names, on every machine.</summary>
    private const string LibraryShownAs = @"D:\Fotos\Familienfotos";

    private static readonly string[] Themes = ["light", "dark"];

    private static readonly string[] SettingsTabs = [SettingsPage.GeneralTab, SettingsPage.LibraryTab, SettingsPage.ImportTab, SettingsPage.PresetsTab, SettingsPage.AiTab, SettingsPage.PeopleTab, SettingsPage.CloudTab, SettingsPage.UpdatesTab, SettingsPage.AdvancedTab];

    private static readonly string[] ThemedPictures =
    [
        "setup-welcome", "setup-options", "setup-progress", "setup-finish", "setup-update", "setup-uninstall",
        "main-photos", "main-album", "main-favorites", "main-develop", "main-develop-enhance", "main-develop-looks", "main-develop-compare", "main-develop-crop", "main-viewer", "main-video", "main-albums", "main-album-form", "main-explore", "main-people", "main-person", "main-collections", "main-collection-form",
        "main-import", "main-import-review", "main-import-sort", "main-import-viewer", "main-import-cleanup", "main-libraries", "main-library-form", "main-library-connection", "main-library-import", "main-preset-form",
        "main-export-preset-form", "main-trash", "main-rejected",
        .. SettingsTabs.Select(tab => $"main-settings-{tab}"),
        "main-about", "main-folded", "toast",
    ];

    /// <summary>Every file a snapshot writes (the tray icons are the same in both themes).</summary>
    public static IReadOnlyList<string> FileNames { get; } =
    [
        .. ThemedPictures.SelectMany(name => Themes.Select(theme => $"{name}-{theme}.png")),
        "tray-icon-windows.png", "tray-icon-windows-running.png", "tray-icon-macos.png", "tray-icon-macos-running.png",
    ];

    /// <summary>True while the pictures are drawn.</summary>
    public static bool IsDrawing { get; private set; }

    /// <summary>The command: sets Avalonia up headless, draws every picture into the folder, ends with 0 (all written) or 1.</summary>
    public static int Run(string[] args)
    {
        var index = Array.IndexOf(args, Argument);
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"Usage: MatPhoto {Argument} <folder>");
            return 2;
        }

        var folder = Path.GetFullPath(args[index + 1]);
        // the pictures are German (docs/images) unless "--language en" asks for the English ones, whatever the language of the machine
        var language = Array.IndexOf(args, LanguageArgument) is var at and >= 0 && at + 1 < args.Length ? MatDesktop.MatLanguage.Normalize(args[at + 1]) ?? MatDesktop.MatLanguage.German : MatDesktop.MatLanguage.German;
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        AvaloniaSynchronizationContext.InstallIfNeeded();
        App.ApplyLanguage(language);

        int exitCode;
        try
        {
            var report = Render(folder);
            foreach (var file in report.Written)
            {
                Console.WriteLine($"written  {Path.Combine(folder, file)}");
            }

            foreach (var (file, reason) in report.Skipped)
            {
                Console.WriteLine($"skipped  {file}: {reason}");
            }

            exitCode = report.Written.Count + report.Skipped.Count == FileNames.Count ? 0 : 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Snapshot failed: {exception}");
            exitCode = 1;
        }

        // The temporary data folder goes again.
        Database.Close();
        try
        {
            Directory.Delete(AppPaths.DataDirectory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return exitCode;
    }

    /// <summary>
    /// Draws every picture into <paramref name="folder"/> (Avalonia must run headless, the data folder must be a fresh
    /// one: the command and the UI tests take care of both). Existing files of the same names are replaced.
    /// </summary>
    public static SnapshotReport Render(string folder)
    {
        Directory.CreateDirectory(folder);
        var report = new SnapshotReport();
        var previousTheme = Application.Current!.RequestedThemeVariant;
        using (Isolate())
        {
            CreateSamples();
            foreach (var theme in Themes)
            {
                Application.Current.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                RenderSetup(folder, theme, report);
                RenderMainWindow(folder, theme, report);
                RenderToast(folder, theme, report);
            }

            RenderTrayIcons(folder, report);
        }

        Application.Current.RequestedThemeVariant = previousTheme;
        return report;
    }

    private static void RenderSetup(string folder, string theme, SnapshotReport report)
    {
        foreach (var page in Enum.GetValues<SetupSnapshotPage>())
        {
            var name = $"setup-{page.ToString().ToLowerInvariant()}";
            if (!OperatingSystem.IsWindows())
            {
                report.Skipped.Add(($"{name}-{theme}.png", "the setup assistant exists on Windows only (macOS: the app bundle and the dmg)"));
                continue;
            }

            RenderSetupPage(folder, $"{name}-{theme}.png", page, report);
        }
    }

    /// <summary>
    /// One page of the setup with fixed values (MatSetupWindow, MatPhotoSetup.Create): nothing is installed, removed or asked
    /// from the system. Progress shows the steps of an installation two thirds along (the running bar would show wherever its
    /// animation happens to be), Finish the end of one that worked.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RenderSetupPage(string folder, string file, SetupSnapshotPage page, SnapshotReport report)
    {
        // An update brings 1.0.0 over 0.9.0; the uninstall removes the installed 1.0.0.
        var installed = page == SetupSnapshotPage.Update ? "0.9.0" : Version;
        var hold = new TaskCompletionSource();
        var window = Setup.MatPhotoSetup.Create(page == SetupSnapshotPage.Uninstall, page == SetupSnapshotPage.Update, installed, ProgramFolder, async run =>
        {
            if (page != SetupSnapshotPage.Progress)
            {
                return;
            }

            run.Progress.Report(new MatSetupReport($"Installiere MatPhoto nach {ProgramFolder}", MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport("Programmdatei kopiert", MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport("Startmenü-Eintrag angelegt", MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport("Autostart bei der Windows-Anmeldung eingerichtet", MatSetupStepState.Running, 65));
            await hold.Task;
        });
        window.Show();
        Settle(window);
        if (page == SetupSnapshotPage.Options)
        {
            window.GoTo(MatSetupStepKind.Options);
        }
        else if (page is SetupSnapshotPage.Progress or SetupSnapshotPage.Finish)
        {
            _ = window.RunAsync();
        }

        Settle(window);
        Save(window, folder, file, report);
        hold.TrySetResult();
        Settle(window);
        window.Close();
    }

    /// <summary>
    /// The video view: the sample video of the hike paused on its first frame, the transport bar, the facts – drawn by the engine (without a sound device); a
    /// computer without the video libraries skips it.
    /// </summary>
    private static void RenderVideo(MainWindow window, string folder, string theme, SnapshotReport report)
    {
        if (!VideoService.IsAvailable)
        {
            report.Skipped.Add(($"main-video-{theme}.png", $"no video engine here ({VideoService.UnavailableReason}); MATPHOTO_VIDEO_LIBS=<folder>"));
            return;
        }

        VideoService.PlayerFactory = (photo, _) =>
        {
            var file = Path.Combine(AppPaths.DataDirectory, "Familienfotos", photo.Path.Replace('/', Path.DirectorySeparatorChar));
            return new Core.Video.Playback.FfmpegVideoPlayer(() => Core.Video.VideoInput.FromFile(file), photo.VideoEdit,
                audio: () => new Core.Video.Playback.NullAudioOutput(Core.Video.Playback.WallClock.Instance, hasDevice: true));
        };
        try
        {
            window.ShowPhotos(PhotoScope.All);
            Settle(window, waitLonger: true);
            var video = window.PhotosPage.Grid.Photos.First(photo => photo.Kind == MediaKind.Video);
            window.ShowDevelop(video.Id, window.PhotosPage.Grid.Photos);
            Wait(window.VideoPage.Opening);
            for (var round = 0; round < 100 && !(window.VideoPage.View.ShowsFrame && window.VideoPage.Player?.State == Core.Video.Playback.PlayerState.Ready); round++)
            {
                Settle(window);
            }

            Settle(window, waitLonger: true);
            Save(window, folder, $"main-video-{theme}.png", report);
            window.GoBack();
            Settle(window);
        }
        finally
        {
            VideoService.PlayerFactory = null;
        }
    }

    /// <summary>The stock photos of the snapshots (src/MatPhoto/SnapshotPhotos of the repository the program runs from), or null: the drawn samples.</summary>
    private static string? StockPhotosFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var folder = Path.Combine(directory.FullName, "src", "MatPhoto", "SnapshotPhotos");
            if (Directory.Exists(folder))
            {
                return folder;
            }
        }

        return null;
    }

    /// <summary>The sample library "Familienfotos" (opened, read, its thumbnails made), two collections and two libraries that stay closed.</summary>
    private static void CreateSamples()
    {
        // the setting Language is the one the pictures are drawn in (the row shows it chosen, without "Restart now")
        SettingsService.Update(settings => settings with { Language = MatDesktop.MatLanguage.Setting });
        PresetService.EnsureDefaults();

        // the local AI as it is usually set up: Ollama with a model that sees pictures and one for the search by meaning
        AiService.Save(new AiSettings { IsEnabled = true, VisionModel = "gemma3:12b", EmbeddingModel = "embeddinggemma", DescribesImports = true });
        var folder = Path.Combine(AppPaths.DataDirectory, "Familienfotos");
        SamplePhotos.Write(folder, withPeople: true, withVideo: true, stockPhotos: StockPhotosFolder());
        Wait(SamplePhotos.CreateLibraryAsync(folder, "Familienfotos"));
        Wait(FaceService.WaitForBackgroundAsync());
        LibraryService.Save(new LibraryInput { Name = "Archiv auf der NAS", Kind = LibraryKind.NetworkShare, ShareAddress = @"\\nas\fotos\Archiv", UserName = "anna" });
        LibraryService.Save(new LibraryInput
        {
            Name = "Fotos in MatPhoto",
            Kind = LibraryKind.MatPhoto,
            ServerUrl = "https://photo.example.com",
            RemoteLibraryId = "1",
            AccountName = "anna@example.com",
            Token = "snapshot",
        });
        var photos = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items;
        var best = Wait(CollectionService.SaveAsync(null, "Beste Bilder", "Für das Fotobuch 2025", null));
        Wait(CollectionService.AddAsync(best.Id, [.. photos.Where(photo => photo.Marks.Rating >= 4).Select(photo => photo.Id)]));
        Wait(CollectionService.SaveAsync(null, "Fünf Sterne", "", new PhotoFilter { MinRating = 5 }));
        foreach (var photo in photos)
        {
            Wait(ThumbnailService.GetThumbnailAsync(photo));
        }

        // what waits in the import folder (an iPhone's backup on the NAS, a web upload): "Wartet auf dich"
        CreateWaiting(folder);

        // an import of this computer for "Zuletzt importiert"
        AppStore.AddImportRun(new ImportRun
        {
            LibraryId = LibraryService.Current!.Id,
            Date = Moment.LocalDateTime.AddDays(-3).AddHours(-2),
            Source = CardShownAs,
            Imported = 11,
            Skipped = 2,
            Albums = ["2025/2025.05.03 Wanderung im Harz", "2025/2025.09.20 Hochzeit Lena und Tom"],
        }, 50);
    }

    /// <summary>
    /// A card for the review of an import: the photos of the samples taken again (other files of the same days and places) and two the library has already.
    /// </summary>
    private static string CreateCard()
    {
        var card = Path.Combine(AppPaths.DataDirectory, "Karte");
        var camera = Path.Combine(card, "DCIM", "100CANON");
        Directory.CreateDirectory(camera);
        var library = Path.Combine(AppPaths.DataDirectory, "Familienfotos");
        var index = 0;
        foreach (var file in CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.Select(photo => Path.Combine(library, photo.Path)).Order(StringComparer.Ordinal))
        {
            var bytes = File.ReadAllBytes(file);
            var again = index++ % 8 == 0 ? bytes : [.. bytes, .. "2"u8.ToArray()];
            var target = Path.Combine(camera, Path.GetFileName(file));
            File.WriteAllBytes(target, again);
            File.SetLastWriteTime(target, File.GetLastWriteTime(file));
        }

        return card;
    }

    /// <summary>
    /// The import folder of the sample library (<c>Imports</c>, never read as albums): the backup of Anna's iPhone in its month folders and an upload of the web –
    /// photos of the samples taken again.
    /// </summary>
    private static void CreateWaiting(string library)
    {
        var photos = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.Where(photo => photo.Kind == MediaKind.Photo).OrderBy(photo => photo.Path, StringComparer.Ordinal).ToList();
        var targets = new[] { Path.Combine(library, "Imports", "Backup Anna iPhone", "2026", "2026.11"), Path.Combine(library, "Imports", "2026.11.10 Anna Web") };
        for (var index = 0; index < photos.Count; index++)
        {
            var target = targets[index % 3 == 2 ? 1 : 0];
            Directory.CreateDirectory(target);
            var file = Path.Combine(library, photos[index].Path.Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllBytes(Path.Combine(target, Path.GetFileName(file)), [.. File.ReadAllBytes(file), .. "4"u8.ToArray()]);
        }
    }

    /// <summary>A phone's folder for "Aussortieren": photos of the samples, a screenshot, two receipts WhatsApp sent (tall).</summary>
    private static string CreatePhone()
    {
        var phone = Path.Combine(AppPaths.DataDirectory, "Handy");
        if (Directory.Exists(phone))
        {
            Directory.Delete(phone, recursive: true);
        }

        Directory.CreateDirectory(Path.Combine(phone, "WhatsApp Images"));
        var library = Path.Combine(AppPaths.DataDirectory, "Familienfotos");
        foreach (var file in CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.Select(photo => Path.Combine(library, photo.Path)).Order(StringComparer.Ordinal).Take(4))
        {
            var bytes = File.ReadAllBytes(file);
            File.WriteAllBytes(Path.Combine(phone, Path.GetFileName(file)), [.. bytes, .. "3"u8.ToArray()]);
        }

        Paper(Path.Combine(phone, "Screenshot_20261112-091500.png"), 590, 1278, new SKColor(245, 245, 250), SKEncodedImageFormat.Png);
        Paper(Path.Combine(phone, "WhatsApp Images", "IMG-20261112-WA0001.jpg"), 600, 1500, new SKColor(250, 248, 240), SKEncodedImageFormat.Jpeg);
        Paper(Path.Combine(phone, "WhatsApp Images", "IMG-20261112-WA0002.jpg"), 620, 1500, new SKColor(246, 244, 236), SKEncodedImageFormat.Jpeg);
        return phone;
    }

    /// <summary>A drawn screenshot or receipt: lines of text as bars.</summary>
    private static void Paper(string path, int width, int height, SKColor colour, SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(colour);
            using var bar = new SKPaint { Color = new SKColor(120, 120, 120) };
            canvas.DrawRect(60, 40, width - 120, 40, new SKPaint { Color = format == SKEncodedImageFormat.Png ? new SKColor(184, 31, 138) : new SKColor(60, 60, 60) });
            for (var y = 120; y < height - 120; y += 46)
            {
                canvas.DrawRect(60, y, 200 + (y * 7 % 300), 14, bar);
                canvas.DrawRect(width - 130, y, 70, 14, bar);
            }
        }

        using var data = bitmap.Encode(format, 90);
        File.WriteAllBytes(path, data.ToArray());
    }

    /// <summary>The tab "Verbessern" of a photo with a look of the row below it, compared with the photo before; the photo is left as it was.</summary>
    private static void RenderEnhance(MainWindow window, PhotoRecord photo, string folder, string theme, SnapshotReport report)
    {
        window.ShowDevelop(photo.Id, window.PhotosPage.Grid.Photos);
        Settle(window, waitLonger: true);
        var page = window.DevelopPage;
        Wait(page.Showing);
        var before = page.Settings;
        page.LookStrip.Tiles.First(tile => tile.Choice.Key == "look:golden-hour").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        page.CompareToggle.IsChecked = true;
        Settle(window, waitLonger: true);
        Wait(page.Rendering);
        Wait(page.FlushAsync());
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-develop-enhance-{theme}.png", report);
        page.CompareToggle.IsChecked = false;
        Wait(DevelopService.SaveAsync(photo.Id, before, page.Settings));
        window.GoBack();
    }

    private static void RenderMainWindow(string folder, string theme, SnapshotReport report)
    {
        var settings = SettingsService.Get();
        var window = new MainWindow();
        window.ShowFromTray();
        window.Width = settings.WindowWidth;
        window.Height = settings.WindowHeight;

        // Fotos: the grid with the panel, one photo chosen; an album; the favourites
        window.ShowPhotos(PhotoScope.All);
        Settle(window, waitLonger: true);
        var grid = window.PhotosPage.Grid;
        var chosen = grid.Photos.First(photo => photo.FileName == "P1050140.JPG");
        grid.Select(chosen.Id);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-photos-{theme}.png", report);

        window.ShowPhotos(PhotoScope.Album, "2024/2024.07.14 Sommer am See");
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-album-{theme}.png", report);

        window.ShowPhotos(PhotoScope.Favorites);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-favorites-{theme}.png", report);

        // Abgelehnt: the rejected photos, not dimmed here, with "Alle in den Papierkorb"
        window.ShowPhotos(PhotoScope.Rejected);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-rejected-{theme}.png", report);

        // Verbessern: the lake with the look "Goldene Stunde", before | after
        window.ShowPhotos(PhotoScope.All);
        Settle(window, waitLonger: true);
        var develop = window.DevelopPage;
        RenderEnhance(window, window.PhotosPage.Grid.Photos.First(photo => photo.FileName == "IMG_2047.JPG"), folder, theme, report);

        // Entwickeln: the sunset of the Harz, developed, with all tools
        window.ShowPhotos(PhotoScope.All);
        Settle(window, waitLonger: true);
        develop.Tabs.SelectedItem = develop.EditTab;
        window.ShowDevelop(chosen.Id, window.PhotosPage.Grid.Photos);
        Settle(window, waitLonger: true);
        Wait(develop.Rendering);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-develop-{theme}.png", report);

        // the looks drawn on the photo, the ones for this photo first
        develop.Tabs.SelectedItem = develop.LooksTab;
        Settle(window, waitLonger: true);
        Wait(develop.LooksShown);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-develop-looks-{theme}.png", report);
        develop.Tabs.SelectedItem = develop.EditTab;

        // before | after
        develop.CompareToggle.IsChecked = true;
        Settle(window, waitLonger: true);
        Wait(develop.Rendering);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-develop-compare-{theme}.png", report);
        develop.CompareToggle.IsChecked = false;

        // the crop frame on the photo
        develop.StartCrop();
        Settle(window, waitLonger: true);
        Wait(develop.Rendering);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-develop-crop-{theme}.png", report);
        develop.EndCrop(apply: false);
        Settle(window, waitLonger: true);
        Wait(develop.Rendering);

        // the viewer: the photo only
        develop.ShowPanels(panel: false, filmstrip: false);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-viewer-{theme}.png", report);
        develop.ShowPanels(panel: true, filmstrip: true);
        Settle(window);
        RenderVideo(window, folder, theme, report);

        window.ShowAlbums();
        Settle(window);
        Save(window, folder, $"main-albums-{theme}.png", report);
        window.ShowAlbumForm("2025/2025.05.03 Wanderung im Harz");
        Settle(window);
        Save(window, folder, $"main-album-form-{theme}.png", report);

        // Entdecken: the people on top, the towns and countries of the positions, the types, the years and the cameras – each with the newest photo
        window.ShowExplore();
        WaitUntil(window, () => window.ExplorePage.Shown is not null);
        Wait(window.ExplorePage.Covers);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-explore-{theme}.png", report);

        // Personen: a part of Entdecken – "Alle anzeigen": the people the sidecars name, and Lena with her faces
        window.ShowPeople();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-people-{theme}.png", report);
        window.ShowPerson(PeopleService.List().First(person => person.Name == "Lena").Id);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-person-{theme}.png", report);
        window.GoBack();

        window.ShowCollections();
        Settle(window);
        Save(window, folder, $"main-collections-{theme}.png", report);
        window.ShowCollectionForm(CollectionService.List().First(collection => collection.IsSmart).Id);
        Settle(window);
        Save(window, folder, $"main-collection-form-{theme}.png", report);

        window.ShowImport();
        Wait(window.ImportPage.WaitingLoaded);
        Settle(window);
        Save(window, folder, $"main-import-{theme}.png", report);
        var plan = Wait(ImportService.AnalyzeAsync(CreateCard()));
        window.ImportPage.ShowPlan(plan with { SourceFolder = CardShownAs });
        Wait(window.ImportPage.PicturesLoaded);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-import-review-{theme}.png", report);
        window.ImportPage.ShowSources();

        // "Einsortieren" of the iPhone's backup: within the library, no "Dateien"; two photos chosen (the bar), one skipped
        Wait(window.ImportPage.WaitingLoaded);
        Wait(window.ImportPage.SortAsync(window.ImportPage.Waiting.Single(row => row.Name.StartsWith("Backup", StringComparison.Ordinal))));
        Wait(window.ImportPage.PicturesLoaded);
        var sorted = window.ImportPage.Groups.SelectMany(group => group.Items).Select(item => item.SourcePath).ToList();
        window.ImportPage.SetFates([sorted[0]], ImportFate.Skip);
        window.ImportPage.Select(sorted[1], Avalonia.Input.KeyModifiers.None);
        window.ImportPage.Select(sorted[2], Avalonia.Input.KeyModifiers.Control);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-import-sort-{theme}.png", report);

        // the viewer of the review: a photo large with its album and the actions
        window.ImportPage.ClearSelection();
        window.ImportPage.OpenViewer(sorted[1]);
        Wait(window.ImportPage.ViewerLoaded);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-import-viewer-{theme}.png", report);
        window.ImportPage.CloseViewer();
        window.ImportPage.ShowSources();

        // the import rules: "Aussortieren" of a phone's folder – its screenshot suggested, the receipts WhatsApp sent discarded by a rule – and a photo rejected
        Wait(ImportService.SaveRulesAsync([new InboxRule { Kinds = ["screenshots"] }, new InboxRule { Name = "Kassenzettel", Sources = ["WhatsApp"], Aspects = ["tall"], Then = InboxRuleAction.Discard }]));
        var phone = Wait(ImportService.AnalyzeAsync(CreatePhone()));
        window.ImportPage.ShowPlan(phone with { SourceFolder = PhoneShownAs });
        Wait(window.ImportPage.PicturesLoaded);
        window.ImportPage.SetFate(phone.Groups.SelectMany(group => group.Items).First(item => !item.IsCleanup).SourcePath, ImportFate.Reject);
        if (window.ImportPage.Cleanup is { } cleanup)
        {
            cleanup.IsExpanded = true;
            Settle(window, waitLonger: true);
            cleanup.BringIntoView();
        }

        Settle(window, waitLonger: true);
        Save(window, folder, $"main-import-cleanup-{theme}.png", report);
        window.ImportPage.ShowSources();

        window.ShowLibraries();
        window.LibrariesPage.ShowAddressAs(LibraryService.Current!.Id, LibraryShownAs);
        Settle(window);
        Save(window, folder, $"main-libraries-{theme}.png", report);
        window.ShowLibraryForm(LibraryService.List().First(library => library.Kind == LibraryKind.NetworkShare).Id);
        Settle(window);
        Save(window, folder, $"main-library-form-{theme}.png", report);
        window.LibraryForm.Tabs.SelectedIndex = 1;
        Settle(window);
        Save(window, folder, $"main-library-connection-{theme}.png", report);
        window.ShowLibraryForm(LibraryService.Current!.Id);
        Wait(window.LibraryForm.InboxRulesLoaded);
        window.LibraryForm.Tabs.SelectedItem = window.LibraryForm.ImportTab;
        window.LibraryForm.ShowAddressAs(LibraryShownAs);
        Settle(window);
        Save(window, folder, $"main-library-import-{theme}.png", report);

        // the forms of the presets, opened from the tab Vorgaben of the settings (drawn with the other tabs below)
        window.ShowPresets();
        Settle(window);
        window.ShowDevelopPresetForm(PresetService.ListDevelop()[0].Id, null);
        Settle(window);
        Save(window, folder, $"main-preset-form-{theme}.png", report);
        window.ShowExportPresetForm(PresetService.ListExport()[0].Id);
        Settle(window);
        Save(window, folder, $"main-export-preset-form-{theme}.png", report);

        window.ShowTrash();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-trash-{theme}.png", report);

        // Einstellungen, every tab: Cloud with the address typed
        var settingsPage = window.SettingsPage;
        settingsPage.ServerUrlBox.Text = CloudAddress;
        foreach (var tab in SettingsTabs)
        {
            window.ShowSettings(tab);

            // the data folder of a typical installation, not the temporary one of the pictures
            settingsPage.DataFolderRow.Description = OperatingSystem.IsMacOS() ? "/Users/anna/Library/Application Support/MatPhoto" : DataFolder;
            Settle(window);
            Save(window, folder, $"main-settings-{tab}-{theme}.png", report);
        }

        // The about page tells this machine's system and folder: the pictures show a typical installation instead.
        window.ShowAbout();
        var about = (AboutPage)window.CurrentPage!;
        about.SystemText.Text = OperatingSystem.IsMacOS()
            ? $"macOS 15.5 ({UpdateService.PlatformKey}), .NET 10.0.0"
            : $"Microsoft Windows 10.0.26100 ({UpdateService.PlatformKey}), .NET 10.0.0";
        about.DataText.Text = OperatingSystem.IsMacOS() ? "/Users/anna/Library/Application Support/MatPhoto" : DataFolder;
        about.VideoText.Text = T("FFmpeg 9.1 (LGPL version 2.1 or later) – mitgeliefert", "FFmpeg 9.1 (LGPL version 2.1 or later) – included");
        about.VideoLicenseText.Text = Core.Video.VideoLicenses.NoticeFor(about.DataText.Text);
        Settle(window);
        Save(window, folder, $"main-about-{theme}.png", report);

        window.ShowPhotos(PhotoScope.All);
        window.ToggleSidebar();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-folded-{theme}.png", report);
        window.ToggleSidebar();
        Settle(window);

        window.IsExiting = true;
        window.Close();
    }

    private static void RenderToast(string folder, string theme, SnapshotReport report)
    {
        var toast = MatNotification.Show("Bibliothek nicht erreichbar", "„Archiv auf der NAS“ antwortet nicht – MatPhoto zeigt, was es kennt, und öffnet sie wieder, sobald die NAS da ist.", isWarning: true);
        Settle(toast);
        Save(toast, folder, $"toast-{theme}.png", report);
        toast.Close();
        Settle(toast);
    }

    /// <summary>
    /// The tray / menu bar icons at 64 px, as MatDesktop draws them (TRAY-02): the mark with the dot of the state – ready green,
    /// running in the accent – and on macOS the template image.
    /// </summary>
    private static void RenderTrayIcons(string folder, SnapshotReport report)
    {
        foreach (var (template, platform) in new[] { (false, "windows"), (true, "macos") })
        {
            foreach (var running in new[] { false, true })
            {
                var name = running ? $"tray-icon-{platform}-running.png" : $"tray-icon-{platform}.png";
                var state = running ? MatState.Custom("Liest „Familienfotos“ ein …", "--mat-accent", MatStateMark.Dot) : MatState.Running;
                using var mark = Tray.TrayIcon.Mark(template);
                File.WriteAllBytes(Path.Combine(folder, name), MatTrayIcons.Png(mark, state, template));
                report.Written.Add(name);
            }
        }
    }

    /// <summary>Runs the dispatcher until the task is done (the business layer continues on the UI thread).</summary>
    private static void Wait(Task task)
    {
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        task.GetAwaiter().GetResult();
    }

    /// <summary>Runs the dispatcher until <paramref name="done"/> (work on the thread pool that posts back), at most 30 s.</summary>
    private static void WaitUntil(TopLevel topLevel, Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!done() && DateTime.UtcNow < until)
        {
            Settle(topLevel);
        }
    }

    private static T Wait<T>(Task<T> task)
    {
        Wait((Task)task);
        return task.Result;
    }

    /// <summary>Lets the dispatcher, the layout and the render timer run; longer for the background image decoding and animations.</summary>
    private static void Settle(TopLevel topLevel, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 40 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 40 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        topLevel.UpdateLayout();
    }

    private static void Save(TopLevel topLevel, string folder, string name, SnapshotReport report)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = topLevel.CaptureRenderedFrame() ?? throw new InvalidOperationException($"{name}: no frame was rendered");
        frame.Save(Path.Combine(folder, name));
        report.Written.Add(name);
    }

    /// <summary>Pins clock, version and computer name and keeps tokens, policies and autostart in memory.</summary>
    private static IDisposable Isolate()
    {
        IsDrawing = true;
        AppClock.Pin(Moment);
        AppInfo.Pin(Version, Channel, buildNumber: 0, MachineName);
        AutostartService.UseInMemoryEntry(true);
        TokenStore.UseMemoryForTests(true);
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        return new Restore(() =>
        {
            AccessPolicy.UsePolicyReaderForTests(null);
            TokenStore.UseMemoryForTests(false);
            AutostartService.UseInMemoryEntry(null);
            AppInfo.Pin(null);
            AppClock.Pin(null);
            IsDrawing = false;
        });
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}

/// <summary>What a snapshot wrote (file names) and what it left out, with the reason.</summary>
internal sealed class SnapshotReport
{
    public List<string> Written { get; } = [];

    public List<(string File, string Reason)> Skipped { get; } = [];
}

/// <summary>The pages of the setup that "MatPhoto --snapshot" draws (setup-welcome ... setup-uninstall).</summary>
internal enum SetupSnapshotPage
{
    Welcome,
    Options,
    Progress,
    Finish,
    Update,
    Uninstall,
}

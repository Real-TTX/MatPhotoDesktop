using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using MatCloud.Contract;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto;

/// <summary>
/// "MatPhoto.exe --self-test &lt;report file&gt;": the published program checks itself – everything trimming or single-file packaging could break silently: JSON of
/// settings, sync and update manifest, SQLite (presets, the index of a library), the native imaging (Skia, ImageMagick with its EXIF, MetadataExtractor), the XMP
/// sidecars, a develop and an export, the local AI (against a service in the process), the protected token store, Windows shortcuts (COM), the video engine (FFmpeg
/// and OpenAL Soft as shipped: the sample video probed, decoded, its poster, the video view) and every window of the app with its bindings (from the sample photos).
/// It runs in a fresh temporary data folder (Program sets it), never touches the user's data, writes a report and ends with exit code 0 (all passed) or 1. CI runs it
/// on every Windows build and on the macOS apps (x64 on its runner, arm64 on an Apple-Silicon runner); what a platform does not have (Magick and ONNX Runtime on an
/// Intel Mac, shortcuts and the setup off Windows, a sound device on a runner) is said in the report, not failed.
/// </summary>
internal static class SelfTest
{
    public const string Argument = "--self-test";

    public static async Task<int> RunAsync(string reportPath)
    {
        // the checks read German texts and the German samples, also on an English runner of CI
        App.ApplyLanguage(MatDesktop.MatLanguage.German);
        var report = new StringBuilder($"MatPhoto {AppInfo.Version} self test, data folder {AppPaths.DataDirectory}{Environment.NewLine}");
        var failures = 0;

        async Task Check(string name, Func<Task<string>> check)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var note = await check();
                report.AppendLine($"ok    {name} ({watch.ElapsedMilliseconds} ms){(note.Length > 0 ? " – " + note : "")}");
            }
            catch (Exception exception)
            {
                failures++;
                report.AppendLine($"FAIL  {name}: {exception}");
            }
        }

        await Check("settings (JSON)", () =>
        {
            SettingsService.Update(settings => settings with { ThumbnailSize = 240, Theme = ThemeChoice.Dark, WatchIntervalSeconds = 60 });
            SettingsStore.Reset();
            var read = SettingsService.Get();
            Ensure(read is { ThumbnailSize: 240, Theme: ThemeChoice.Dark, WatchIntervalSeconds: 60 }, "settings did not survive a save");
            return Task.FromResult("");
        });

        await Check("update manifest (JSON)", () =>
        {
            const string json = """{"version":"0.1.9-20261115","channel":"release","buildNumber":9,"setup":"MatPhotoSetup.exe","sha256":"AB","packages":{"win-x64":{"file":"MatPhotoSetup.exe","sha256":"AB"}}}""";
            var manifest = new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") }.Content
                .ReadFromJsonAsync<UpdateManifest>().GetAwaiter().GetResult();
            Ensure(manifest is { BuildNumber: 9 } && UpdateService.PackageFor(manifest, "win-x64")?.File == "MatPhotoSetup.exe", "manifest not read");
            return Task.FromResult("");
        });

        await Check("MatCloud contract (JSON)", () =>
        {
            var now = DateTimeOffset.UtcNow;
            var item = new SyncItemDto { Collection = "libraries", Key = Guid.NewGuid().ToString("D"), Data = "{\"name\":\"x\"}", UpdatedAt = now, Revision = 3 };
            var json = JsonSerializer.Serialize(new SyncChangeSet([item], 3, false), CloudContract.Json);
            var back = JsonSerializer.Deserialize<SyncChangeSet>(json, CloudContract.Json);
            Ensure(back is { Latest: 3 } && back.Items[0].Key == item.Key, "change set not read back");
            Ensure(CloudApps.Find(CloudApps.Photo) is not null, "app id missing in the contract");
            return Task.FromResult("");
        });

        await Check("presets (SQLite)", () =>
        {
            PresetService.EnsureDefaults();
            Ensure(PresetService.ListDevelop().Count >= 6 && PresetService.ListExport().Count >= 3, "the presets of MatPhoto are missing");
            return Task.FromResult($"{PresetService.ListDevelop().Count} develop, {PresetService.ListExport().Count} export presets");
        });

        var samples = Path.Combine(AppPaths.DataDirectory, "Beispielfotos");
        await Check("library (imaging, EXIF, XMP, index)", async () =>
        {
            SamplePhotos.Write(samples, width: 900, withVideo: true);
            await SamplePhotos.CreateLibraryAsync(samples);
            var photos = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.Where(item => item.Kind == MediaKind.Photo).ToList();
            Ensure(photos.Count == 17, $"{photos.Count} photos read instead of 17");
            var favourite = photos.First(photo => photo.FileName == "IMG_2047.JPG");
            Ensure(favourite.Marks is { Rating: 5, Flag: PhotoFlag.Pick, Label: ColorLabel.Green } && favourite.IsEdited, "the marks of the XMP file are missing");

            // the sample photos get their EXIF from ImageMagick, which has no library for Intel Macs
            var exif = Core.Imaging.MagickSupport.IsAvailable;
            Ensure(!exif || (favourite.Camera == "Canon EOS R6" && favourite.Latitude is > 53 and < 54), "the EXIF of the photo is missing");
            await CatalogService.SetRatingAsync([favourite.Id], 3);
            Ensure(XmpSidecar.Read(Path.Combine(samples, favourite.Path.Replace('/', Path.DirectorySeparatorChar)))?.Marks.Rating == 3, "the rating is not in the XMP file");
            return $"{photos.Count} photos, {AlbumService.List().Count} albums{(exif ? "" : ", no EXIF: no ImageMagick on this platform")}";
        });

        await Check("thumbnail, develop, looks, export", async () =>
        {
            var photo = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.First(each => each.IsEdited && each.Kind == MediaKind.Photo);
            var thumbnail = await ThumbnailService.GetThumbnailAsync(photo);
            Ensure(thumbnail is { Length: > 1000 }, "no thumbnail");
            var result = await DevelopService.RenderAsync(photo, DevelopService.Get(photo.Id) with { Exposure = 0.5 });
            Ensure(result.Image.Width > 100 && result.Histogram.Luminance.Sum() > 0, "nothing developed");
            result.Image.Dispose();

            // every tool of the looks at once (noise, sky mask, toning, glow, grain …)
            var look = await DevelopService.RenderAsync(photo, LookService.Find("cinema")!.Settings with
            {
                Enhance = 40, Sky = 60, GoldenHour = 30, Foliage = 30, Glow = 20, Texture = 15, Grain = 20, NoiseReduction = 30, ColorNoiseReduction = 30,
            });
            Ensure(look.Image.Width > 100, "the look was not developed");
            look.Image.Dispose();
            var folder = Path.Combine(AppPaths.DataDirectory, "Export");
            var export = await ExportService.ExportAsync([photo.Id], PresetService.ListExport()[0], folder);
            Ensure(export.Exported == 1 && Directory.GetFiles(folder).Length == 1, $"export failed: {string.Join(", ", export.Errors)}");
            return $"{thumbnail!.Length} bytes thumbnail, {new FileInfo(Directory.GetFiles(folder)[0]).Length} bytes export";
        });

        await Check("local AI (OpenAI API, describe, search by meaning)", async () =>
        {
            // a service in the process: the self test needs no model, and nothing leaves the computer
            AiClient.HandlerFactory = () => SelfTestAi.Instance;
            AiService.Save(new AiSettings { IsEnabled = true, VisionModel = "gemma3", EmbeddingModel = "embeddinggemma" });
            var check = await AiService.CheckAsync(AiService.Settings);
            Ensure(check is { HasVisionModel: true, HasEmbeddingModel: true }, "the models of the service were not read");
            var photo = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.First(each => each.FileName == "IMG_2052.JPG");
            var result = await AiService.DescribeAsync([photo.Id]);
            Ensure(result.Described == 1, $"not described: {string.Join(", ", result.Errors)}");
            Ensure(CatalogService.Find(photo.Id)!.Marks.Caption == "Ein See im Sommer.", "the description is not in the marks");
            var found = await AiService.SearchAsync(new PhotoQuery { Filter = new PhotoFilter { Search = "Wasser" } });
            Ensure(found.Any(each => each.Id == photo.Id), "the search by meaning did not find the photo");
            return $"{check.Models.Count} models, {found.Count} found by meaning";
        });

        await Check("places (GeoNames, content hash)", () =>
        {
            Ensure(Core.Infrastructure.GeoPlaces.TownCount > 30000, "the towns of GeoNames are missing");
            Ensure(Core.Infrastructure.GeoPlaces.Nearest(53.55, 10.0)?.City == "Hamburg", "Hamburg not found");
            Ensure(Core.Infrastructure.GeoPlaces.Nearest(48.14, 11.58) is { City: "Munich", GermanCity: "München", GermanRegion: "Bayern" }, "the German names of GeoNames are missing");
            using var bytes = new MemoryStream("abc"u8.ToArray());
            Ensure(Core.Files.ContentHash.Of(bytes, MediaKind.Photo) == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", "SHA-256 differs");
            return Task.FromResult($"{Core.Infrastructure.GeoPlaces.TownCount} towns");
        });

        await Check("faces (ONNX Runtime, MWG regions, people)", async () =>
        {
            // ONNX Runtime has no library for Intel Macs: there the recognition says it is not available
            var runtime = OperatingSystem.IsMacOS() && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64
                ? "no ONNX Runtime on an Intel Mac"
                : $"ONNX Runtime {Microsoft.ML.OnnxRuntime.OrtEnv.Instance().GetVersionString()}";
            var photo = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.First(each => each.FileName == "IMG_2047.JPG");
            var local = Path.Combine(LibraryService.CurrentRoot!, photo.Path.Replace('/', Path.DirectorySeparatorChar));
            var sidecar = XmpSidecar.Read(local)!;
            XmpSidecar.Write(local, sidecar.Marks with { Faces = [new FaceRegion { Name = "Lena", X = 0.4, Y = 0.3, Width = 0.1, Height = 0.12 }] }, sidecar.Develop,
                (photo.Width, photo.Height));
            await LibraryService.ScanAsync();
            await FaceService.WaitForBackgroundAsync();
            Ensure(PeopleService.List().Any(person => person.Name == "Lena"), "the name in the sidecar is no person");
            Ensure(CatalogService.Query(new PhotoQuery { Filter = new PhotoFilter { Person = "Lena" } }).TotalCount == 1, "the person filter does not find the photo");
            Ensure(await PeopleService.FacePictureAsync(PeopleService.List()[0].CoverFaceId) is { Length: > 0 }, "no picture of the face");
            return runtime;
        });

        await Check("video (FFmpeg, OpenAL Soft)", async () =>
        {
            Ensure(Core.Video.VideoSupport.IsAvailable, $"the video engine is not there: {Core.Video.VideoSupport.Error}");
            Ensure(Core.Video.VideoSupport.License.StartsWith("LGPL", StringComparison.Ordinal), $"licence {Core.Video.VideoSupport.License}");
            var licences = Core.Video.VideoLicenses.Texts();
            Ensure(licences.Any(licence => licence.Name == "FFmpeg-COPYING.LGPLv2.1") && licences.Any(licence => licence.Name == "OpenAL-Soft-COPYING"),
                "the licence texts of the video natives are not in the program");

            // the embedded sample (H.263 + AMR in 3GP): probed, a frame and the sound decoded – on a thread of the engine, never the UI's
            var file = Path.Combine(AppPaths.DataDirectory, "sample.3gp");
            await using (var resource = typeof(SamplePhotos).Assembly.GetManifestResourceStream("MatPhoto.Core.Resources.Video.sample.3gp")!)
            await using (var target = File.Create(file))
            {
                await resource.CopyToAsync(target);
            }

            var (facts, width, samples) = await Task.Run(() =>
            {
                using var probe = Core.Video.VideoInput.FromFile(file);
                var read = Core.Video.VideoProbe.Read(probe);
                using var input = Core.Video.VideoInput.FromFile(file);
                using var frame = Core.Video.VideoFrames.Read(input, 1000, 0);
                using var audio = Core.Video.VideoInput.FromFile(file);
                var (_, sound) = Core.Video.VideoFrames.ReadSound(audio);
                return (read, frame.Width, sound.Length);
            });
            Ensure(facts is { Failed: false, VideoCodec: "h263", AudioCodec: "amr_nb", DurationMs: > 2800 and < 3200 }, $"the sample was read as {facts.VideoCodec}/{facts.AudioCodec}, {facts.DurationMs} ms, {facts.Error}");
            Ensure(width == 176, $"a frame of {width} px instead of 176");
            Ensure(samples > 48000, $"{samples} samples of sound");

            // the poster of the sample video of the library
            var video = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.Single(item => item.Kind == MediaKind.Video);
            var poster = await ThumbnailService.GetThumbnailAsync(video);
            Ensure(poster is { Length: > 500 }, "no poster of the video");
            Ensure(CatalogService.Find(video.Id)!.DurationMs is > 2800 and < 3200, "the length of the video is not in the index");

            // the sound device: a runner has none – said, not failed
            var device = await Task.Run(Core.Video.Playback.OpenAl.EnsureDevice);
            var sound = device ? $"sound through \"{Core.Video.Playback.OpenAl.DeviceName}\"" : $"WARNING kein Audiogerät ({Core.Video.Playback.OpenAl.Problem})";
            return $"FFmpeg {Core.Video.VideoSupport.Version} ({Core.Video.VideoSupport.License}) from {Core.Video.VideoSupport.LibraryFolder}, {licences.Count} licence texts, "
                + $"{facts.Width}x{facts.Height} {facts.VideoCodec}/{facts.AudioCodec} {facts.DurationMs} ms, {samples} samples, poster {poster!.Length} bytes, {sound}";
        });

        await Check("install options (installer.json, arguments)", () =>
        {
            Ensure(InstallerOptions.Config is { Autostart: not null, DesktopShortcut: not null, AutomaticUpdates: not null, MinimizeToTray: not null }, "installer.json not read");
            var request = InstallerOptions.Parse([InstallerOptions.QuietArgument, "--autostart=no", "--desktop-shortcut=yes", "--minimize-to-tray=yes"]);
            Ensure(request is { Action: SetupAction.Install, Choices: { Autostart: false, DesktopShortcut: true, MinimizeToTray: true } }, "arguments not read");
            return Task.FromResult("");
        });

        await Check("token store", () =>
        {
            var stored = TokenStore.Save("self-test", "geheim");
            Ensure(TokenStore.Read("self-test", stored) == "geheim", "token not read back");
            TokenStore.Delete("self-test");
            return Task.FromResult("");
        });

        if (OperatingSystem.IsWindows())
        {
            await Check("shortcut (COM)", () =>
            {
                var link = Path.Combine(AppPaths.DataDirectory, "MatPhoto.lnk");
                Core.Platform.Windows.ShellLink.Write(link, App.ExecutablePath, AppPaths.DataDirectory, "Selbsttest", App.ExecutablePath);
                Ensure(File.Exists(link) && new FileInfo(link).Length > 0, "no .lnk written");
                return Task.FromResult("");
            });
        }

        await Check("windows and bindings", async () =>
        {
            var window = new MainWindow();
            window.ShowFromTray();
            window.ShowPhotos(PhotoScope.All);
            await Settle(30);
            Ensure(window.PhotosPage.Grid.Photos.Count == 17, $"the grid shows {window.PhotosPage.Grid.Photos.Count} photos and videos instead of 17 (18 without the rejected one)");
            var firstPhoto = window.PhotosPage.Grid.Photos.First(item => item.Kind == MediaKind.Photo);
            window.PhotosPage.Grid.Select(firstPhoto.Id);
            await Settle();
            window.ShowDevelop(firstPhoto.Id, window.PhotosPage.Grid.Photos);
            await Settle(30);
            await window.DevelopPage.Rendering;
            window.GoBack();
            await Settle();

            // the video view with the real player (no sound device on a runner: the wall clock)
            var video = window.PhotosPage.Grid.Photos.Single(item => item.Kind == MediaKind.Video);
            window.ShowDevelop(video.Id, window.PhotosPage.Grid.Photos);
            await Settle(30);
            await window.VideoPage.Opening;
            for (var round = 0; round < 100 && !window.VideoPage.View.ShowsFrame && window.VideoPage.Message is null; round++)
            {
                await Settle(1);
            }

            Ensure(window.VideoPage.View.ShowsFrame, $"the video view shows no frame{(window.VideoPage.Message is { } message ? ": " + message : "")}");
            window.GoBack();
            await Settle();
            window.ShowPhotos(PhotoScope.Album, AlbumService.List()[0].Path);
            await Settle();
            window.ShowAlbums();
            await Settle();
            Ensure(window.AlbumsPage.Table.ItemCount > 0, "no album listed");
            window.ShowAlbumForm(AlbumService.List()[0].Path);
            await Settle();
            window.ShowExplore();
            await Settle();
            window.ShowExplore(ExploreScope.ForYear(AlbumService.List()[0].Date?.Year ?? 2024));
            await Settle();
            window.ShowPeople();
            await Settle();
            window.ShowPerson(PeopleService.List()[0].Id);
            await Settle();
            window.ShowCollections();
            await Settle();
            window.ShowCollectionForm(null);
            await Settle();
            window.ShowImport();
            await Settle();
            window.ShowLibraries();
            await Settle();
            Ensure(window.LibrariesPage.Table.ItemCount == 1, "no library listed");
            window.ShowLibraryForm(LibraryService.Current!.Id);
            await Settle();
            window.ShowPresets();
            await Settle();
            window.ShowDevelopPresetForm(null, null);
            await Settle();
            window.ShowExportPresetForm(null);
            await Settle();
            window.ShowTrash();
            await Settle();
            window.ShowRejected();
            await Settle();
            window.ShowSettings();
            await Settle();
            window.ShowAbout();
            await Settle();
            if (OperatingSystem.IsWindows())
            {
                var setup = Setup.MatPhotoSetup.Create(isUninstall: false, InstallService.IsInstalled, InstallService.InstalledVersion, InstallService.ProgramFolder, _ => Task.CompletedTask);
                setup.Show();
                await Settle();
                setup.Close();
            }

            ProblemReports.WriteHang(TimeSpan.FromSeconds(9), withDump: false);
            Dialogs.ProblemReportDialog.ShowUnseen()?.Close();
            window.IsExiting = true;
            window.Close();
            return "";
        });

        report.AppendLine(failures == 0 ? "PASSED" : $"FAILED ({failures})");
        await File.WriteAllTextAsync(reportPath, report.ToString(), Encoding.UTF8);

        // The temporary data folder goes again (unless the report was written into it).
        Database.Close();
        if (!Path.GetFullPath(reportPath).StartsWith(Path.GetFullPath(AppPaths.DataDirectory), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.Delete(AppPaths.DataDirectory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return failures == 0 ? 0 : 1;
    }

    /// <summary>An OpenAI-compatible service in the process: two models, one description, vectors by one concept (water).</summary>
    private sealed class SelfTestAi : HttpMessageHandler
    {
        public static readonly SelfTestAi Instance = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            string json;
            if (path.EndsWith("/models", StringComparison.Ordinal))
            {
                json = """{"data":[{"id":"gemma3:12b"},{"id":"embeddinggemma:latest"}]}""";
            }
            else if (path.EndsWith("/chat/completions", StringComparison.Ordinal))
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
                var picture = body["messages"]![0]!["content"]![1]!["image_url"]!["url"]!.GetValue<string>();
                Ensure(picture.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal), "no picture sent");
                const string answer = """Gern: {"title": "Badesee", "description": "Ein See im Sommer.", "keywords": ["See", "Wasser"]}""";
                json = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = answer } }) }.ToJsonString();
            }
            else
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
                var texts = body["input"]!.AsArray().Select(text => text!.GetValue<string>()).ToList();
                json = new JsonObject
                {
                    ["data"] = new JsonArray([.. texts.Select((text, index) => (JsonNode?)new JsonObject
                    {
                        ["index"] = index,
                        ["embedding"] = new JsonArray(text.Contains("See", StringComparison.OrdinalIgnoreCase) || text.Contains("Wasser", StringComparison.OrdinalIgnoreCase) ? 1f : 0f, 0.1f),
                    })]),
                }.ToJsonString();
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task Settle(int rounds = 10)
    {
        for (var round = 0; round < rounds; round++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await Task.Delay(30);
        }
    }
}

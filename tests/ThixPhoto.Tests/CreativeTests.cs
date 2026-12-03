using SkiaSharp;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Imaging;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Tests;

/// <summary>
/// The tools beyond Lightroom's basic panel (like Luminar's): each does what its name says, they go into the XMP file with Adobe's names where Adobe has them, the
/// looks put them on (with a strength, for many photos at once, the ones for a photo first), the AI assistant moves the sliders after a wish, and "Kopie speichern"
/// lays a developed JPEG beside the original.
/// </summary>
public sealed class CreativeTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public void Golden_hour_warms_glow_brightens_and_split_toning_tints_the_shadows()
    {
        using var grey = Solid(new SKColor(128, 128, 128));
        using var golden = DevelopEngine.Render(grey, new DevelopSettings { GoldenHour = 80 });
        Assert.True(Pixel(golden).Red > Pixel(golden).Blue + 20);

        using var glow = DevelopEngine.Render(grey, new DevelopSettings { Glow = 80 });
        Assert.True(Luma(glow) > Luma(grey) + 10);

        using var dark = Solid(new SKColor(50, 50, 50));
        using var toned = DevelopEngine.Render(dark, new DevelopSettings { ShadowHue = 220, ShadowSaturation = 80 });
        Assert.True(Pixel(toned).Blue > Pixel(toned).Red + 10, "blue shadows");

        // also on black and white: sepia
        using var sepia = DevelopEngine.Render(dark, new DevelopSettings { Grayscale = true, ShadowHue = 30, ShadowSaturation = 80 });
        Assert.True(Pixel(sepia).Red > Pixel(sepia).Blue + 5);
    }

    [Fact]
    public void The_sky_deepens_a_blue_top_and_leaves_the_ground_and_foliage_freshens_green()
    {
        using var landscape = new SKBitmap(new SKImageInfo(240, 160, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(landscape))
        {
            canvas.DrawRect(0, 0, 240, 80, new SKPaint { Color = new SKColor(120, 170, 230) });
            canvas.DrawRect(0, 80, 240, 80, new SKPaint { Color = new SKColor(90, 130, 60) });
        }

        using var sky = DevelopEngine.Render(landscape, new DevelopSettings { Sky = 100 });
        var top = sky.GetPixel(120, 15);
        var before = landscape.GetPixel(120, 15);
        Assert.True(top.Blue - top.Red > before.Blue - before.Red + 8, "a richer blue");
        Assert.True(top.Red + top.Green < before.Red + before.Green, "a little darker");
        Assert.Equal(landscape.GetPixel(120, 150), sky.GetPixel(120, 150));

        using var foliage = DevelopEngine.Render(landscape, new DevelopSettings { Foliage = 100 });
        var leaf = foliage.GetPixel(120, 150);
        var green = landscape.GetPixel(120, 150);
        Assert.True(leaf.Green - leaf.Blue > green.Green - green.Blue + 8);
    }

    [Fact]
    public void Grain_is_the_same_every_time_noise_reduction_smooths_and_texture_adds_detail()
    {
        using var grey = Solid(new SKColor(128, 128, 128), 120, 80);
        using var grained = DevelopEngine.Render(grey, new DevelopSettings { Grain = 80 });
        using var again = DevelopEngine.Render(grey, new DevelopSettings { Grain = 80 });
        Assert.True(Spread(grained) > 3);
        Assert.Equal(grained.Bytes, again.Bytes);

        using var smoothed = DevelopEngine.Render(grained, new DevelopSettings { NoiseReduction = 100 });
        Assert.True(Spread(smoothed) < Spread(grained) * 0.7);

        using var pattern = Stripes();
        using var detailed = DevelopEngine.Render(pattern, new DevelopSettings { Texture = 80 });
        using var softened = DevelopEngine.Render(pattern, new DevelopSettings { Texture = -80 });
        Assert.True(Spread(detailed) > Spread(pattern));
        Assert.True(Spread(softened) < Spread(pattern));
    }

    [Fact]
    public void Enhance_brightens_a_dark_photo_and_leaves_snow_bright()
    {
        using var dark = Solid(new SKColor(40, 40, 45));
        using var lighter = DevelopEngine.Render(dark, new DevelopSettings { Enhance = 100 });
        Assert.True(Luma(lighter) > Luma(dark) + 15);

        using var snow = Solid(new SKColor(232, 236, 240));
        using var enhanced = DevelopEngine.Render(snow, new DevelopSettings { Enhance = 100 });
        Assert.True(Luma(enhanced) > Luma(snow) - 8, "snow stays bright");
    }

    [Fact]
    public void The_new_tools_go_into_the_xmp_file_with_adobes_names_and_come_back()
    {
        var folder = Path.Combine(_data.Folder, "xmp");
        Directory.CreateDirectory(folder);
        var photo = Path.Combine(folder, "IMG_0001.JPG");
        File.WriteAllBytes(photo, [0xFF, 0xD8, 0xFF, 0xD9]);
        var develop = new DevelopSettings
        {
            Enhance = 40, Texture = 20, Sky = 70, GoldenHour = 30, Foliage = 50, Glow = 15, ShadowHue = 220, ShadowSaturation = 35, HighlightHue = 42,
            HighlightSaturation = 25, ToningBalance = -10, Grain = 25, NoiseReduction = 30, ColorNoiseReduction = 20,
        };

        XmpSidecar.Write(photo, PhotoMarks.Empty, develop);

        var text = File.ReadAllText(LibraryLayout.SidecarOf(photo));
        foreach (var expected in new[]
                 {
                     "crs:Texture=\"+20\"", "crs:GrainAmount=\"25\"", "crs:LuminanceSmoothing=\"30\"", "crs:ColorNoiseReduction=\"20\"", "crs:SplitToningShadowHue=\"220\"",
                     "crs:SplitToningShadowSaturation=\"35\"", "crs:SplitToningHighlightHue=\"42\"", "crs:SplitToningHighlightSaturation=\"25\"",
                     "crs:SplitToningBalance=\"-10\"", "thixphoto:Enhance=\"40\"", "thixphoto:Sky=\"70\"", "thixphoto:GoldenHour=\"30\"", "thixphoto:Foliage=\"50\"",
                     "thixphoto:Glow=\"15\"",
                 })
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }

        Assert.Equal(develop, XmpSidecar.Read(photo)!.Develop);
        Assert.True(develop.HasTone && develop.HasCreativeTone);

        // the stamp of a photo developed before these tools stays (its thumbnails stay valid)
        var old = new DevelopSettings { Exposure = 0.5 };
        Assert.Equal(old.Stamp(), (old with { ShadowHue = 0 }).Stamp());
        Assert.NotEqual(old.Stamp(), (old with { Grain = 10 }).Stamp());
    }

    [Fact]
    public void A_look_fades_with_its_strength_and_black_and_white_fades_in_through_the_saturation()
    {
        var before = new DevelopSettings { Exposure = 0.5, Contrast = 10, CropLeft = 0.1, CropRight = 0.9 };
        var look = LookService.Find("golden-hour")!.Settings;

        Assert.Equal(before, LookService.Apply(before, look, 0));
        var full = LookService.Apply(before, look, 1);
        Assert.Equal((look.GoldenHour, look.Glow, 0.0, 0.1, 0.9), (full.GoldenHour, full.Glow, full.Exposure, full.CropLeft, full.CropRight));
        var half = LookService.Apply(before, look, 0.5);
        Assert.Equal((30.0, 0.25), (half.GoldenHour, half.Exposure));

        var blackAndWhite = LookService.Find("bw-classic")!.Settings;
        var faded = LookService.Apply(before, blackAndWhite, 0.5);
        Assert.False(faded.Grayscale);
        Assert.Equal(-50, faded.Saturation);
        Assert.True(LookService.Apply(before, blackAndWhite, 1).Grayscale);
    }

    [Fact]
    public void Every_look_is_valid_renders_and_the_ones_for_a_photo_follow_its_words_and_its_light()
    {
        using var photo = Solid(new SKColor(120, 140, 160), 60, 40);
        foreach (var look in LookService.All)
        {
            Assert.Equal(look.Settings, DevelopService.Validate(look.Settings));
            Assert.Contains(look.Group, LookService.Groups);
            using var rendered = DevelopEngine.Render(photo, look.Settings);
            Assert.Equal((60, 40), (rendered.Width, rendered.Height));
        }

        Assert.Equal(LookService.All.Count, LookService.All.Select(look => look.Key).Distinct().Count());
        PhotoRecord Photo(params string[] keywords) => new() { FileName = "a.jpg", AlbumPath = "2024/2024.07.14 Ausflug", Marks = new PhotoMarks { Keywords = keywords } };
        Assert.Equal("golden-hour", LookService.Recommend(Photo("Sonnenuntergang", "See"), null)[0].Key);
        Assert.Equal("winter-light", LookService.Recommend(Photo("Schnee"), null)[0].Key);
        Assert.Equal("lush-green", LookService.Recommend(Photo("Wald"), null)[0].Key);
        var dark = new ImageStatistics(0.18, 0.01, 0.05, 0.35, 0.5, 0.3, 0, 0.1, 0);
        Assert.Equal(["brighten", "crisp", "auto"], LookService.Recommend(Photo(), dark).Select(look => look.Key));
        Assert.True(LookService.Recommend(Photo("Sonnenuntergang", "Wald", "Schnee", "Stadt", "Hochzeit"), dark).Count <= 4);
    }

    [Fact]
    public async Task A_look_goes_on_many_photos_at_once_and_keeps_their_crop()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var lake = TestData.Photo("IMG_2047.JPG");
        var forest = TestData.Photo("P1050117.JPG");
        await DevelopService.SaveAsync(forest.Id, new DevelopSettings { CropLeft = 0.2, Rotation = 1 });

        await LookService.ApplyAsync([lake.Id, forest.Id], "dramatic-sky");

        Assert.Equal(70, DevelopService.Get(lake.Id).Sky);
        var developed = DevelopService.Get(forest.Id);
        Assert.Equal((70.0, 0.2, 1), (developed.Sky, developed.CropLeft, developed.Rotation));
        Assert.Equal(70, XmpSidecar.Read(Path.Combine(folder, forest.Path.Replace('/', Path.DirectorySeparatorChar)))!.Develop.Sky);
        await Assert.ThrowsAsync<BusinessException>(() => LookService.ApplyAsync([lake.Id], "no-such-look"));

        var previews = await LookService.RenderPreviewsAsync(lake, DevelopSettings.Default, [.. LookService.All.Take(3).Select(look => look.Settings)], 120);
        Assert.Equal(3, previews.Images.Count);
        Assert.All(previews.Images, image => Assert.True(Math.Max(image.Width, image.Height) <= 120));
        foreach (var image in previews.Images)
        {
            image.Dispose();
        }
    }

    [Fact]
    public async Task The_assistant_moves_the_sliders_after_a_wish_and_never_the_crop()
    {
        await TestData.OpenFolderAsync(_data.Samples());
        var ai = new FakeAi();
        AiClient.HandlerFactory = () => ai;
        AiService.Save(new AiSettings { IsEnabled = true, VisionModel = "gemma3" });
        ai.Answer = prompt => prompt.Contains("You edit this photo", StringComparison.Ordinal)
            ? "Klar:\n```json\n{\"changes\": {\"Temperature\": 25, \"sky\": \"40\", \"Exposure\": 9, \"CropLeft\": 0.5, \"Unknown\": 3}, \"note\": \"Wärmer und ein satterer Himmel.\"}\n```"
            : null;
        var photo = TestData.Photo("IMG_2047.JPG");
        var current = new DevelopSettings { Contrast = 10, CropLeft = 0.1 };

        var adjustment = await AiService.AdjustAsync(photo, current, "wärmer und den Himmel betonen");

        Assert.Equal((25.0, 40.0, 5.0, 10.0, 0.1), (adjustment.Settings.Temperature, adjustment.Settings.Sky, adjustment.Settings.Exposure, adjustment.Settings.Contrast,
            adjustment.Settings.CropLeft));
        Assert.Equal(["Belichtung +5,00", "Temperatur +25", "Himmel +40"], adjustment.Changes);
        Assert.Equal("Wärmer und ein satterer Himmel.", adjustment.Note);
        var prompt = ai.Prompts.Single();
        Assert.Contains("wärmer und den Himmel betonen", prompt, StringComparison.Ordinal);
        Assert.Contains("GoldenHour (Goldene Stunde): 0 … 100, now 0", prompt, StringComparison.Ordinal);
        Assert.Contains("Contrast (Kontrast): -100 … 100, now 10", prompt, StringComparison.Ordinal);

        ai.Answer = _ => "{\"changes\": {}, \"note\": \"Das Foto ist schon gut.\"}";
        Assert.Contains("schon gut", (await Assert.ThrowsAsync<BusinessException>(() => AiService.AdjustAsync(photo, current, "besser"))).Message, StringComparison.Ordinal);
        Assert.Equal("Wish", (await Assert.ThrowsAsync<BusinessException>(() => AiService.AdjustAsync(photo, current, "  "))).Field);
    }

    [Fact]
    public async Task A_copy_lies_beside_the_original_as_a_new_photo_and_the_original_stays()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var photo = TestData.Photo("IMG_2052.JPG");
        var original = Path.Combine(folder, photo.Path.Replace('/', Path.DirectorySeparatorChar));
        var bytes = File.ReadAllBytes(original);
        await DevelopService.SaveAsync(photo.Id, new DevelopSettings { GoldenHour = 60, CropRight = 0.5 });

        var copy = await ExportService.SaveCopyAsync(photo.Id);

        Assert.Equal("IMG_2052 (bearbeitet).jpg", copy.FileName);
        Assert.Equal(photo.AlbumPath, copy.AlbumPath);
        Assert.True(DevelopService.Get(copy.Id).IsDefault, "the copy is developed already: it has no development of its own");
        Assert.Equal(18, CatalogService.Count(PhotoScope.All));
        Assert.Equal(bytes, File.ReadAllBytes(original));
        using var developed = ImageDecoder.Decode(Path.Combine(folder, copy.Path.Replace('/', Path.DirectorySeparatorChar)), 0);
        using var source = ImageDecoder.Decode(original, 0);
        Assert.InRange(developed.Width, source.Width / 2 - 2, source.Width / 2 + 2);
        Assert.Equal("IMG_2052 (bearbeitet) (2).jpg", (await ExportService.SaveCopyAsync(photo.Id)).FileName);
    }

    private static SKBitmap Solid(SKColor colour, int width = 40, int height = 40)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        bitmap.Erase(colour);
        return bitmap;
    }

    private static SKBitmap Stripes()
    {
        var bitmap = new SKBitmap(new SKImageInfo(120, 80, SKColorType.Rgba8888, SKAlphaType.Premul));
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                var value = (byte)(x / 2 % 2 == 0 ? 110 : 150);
                bitmap.SetPixel(x, y, new SKColor(value, value, value));
            }
        }

        return bitmap;
    }

    private static SKColor Pixel(SKBitmap bitmap) => bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);

    private static double Luma(SKBitmap bitmap)
    {
        var pixel = Pixel(bitmap);
        return 0.2126 * pixel.Red + 0.7152 * pixel.Green + 0.0722 * pixel.Blue;
    }

    /// <summary>The standard deviation of the brightness in the middle (away from the edges).</summary>
    private static double Spread(SKBitmap bitmap)
    {
        var values = new List<double>();
        for (var y = bitmap.Height / 4; y < bitmap.Height * 3 / 4; y++)
        {
            for (var x = bitmap.Width / 4; x < bitmap.Width * 3 / 4; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                values.Add(0.2126 * pixel.Red + 0.7152 * pixel.Green + 0.0722 * pixel.Blue);
            }
        }

        var mean = values.Average();
        return Math.Sqrt(values.Average(value => (value - mean) * (value - mean)));
    }
}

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
        // 1600 px: grain of one pixel at its full strength
        using var grey = Solid(new SKColor(128, 128, 128), 1600, 160);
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
    public void Noise_reduction_and_grain_look_the_same_at_every_size()
    {
        // a red jacket in front of green leaves, developed at 2000 px and made smaller, against the same developed at 500 px (a thumbnail): fixed radii of
        // 8 px let the red bleed into the green on the thumbnail
        using var large = new SKBitmap(new SKImageInfo(2000, 1000, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(large))
        {
            canvas.DrawRect(0, 0, 1000, 1000, new SKPaint { Color = new SKColor(200, 40, 40) });
            canvas.DrawRect(1000, 0, 1000, 1000, new SKPaint { Color = new SKColor(40, 160, 40) });
        }

        var smoothing = new DevelopSettings { NoiseReduction = 100, ColorNoiseReduction = 100 };
        using var small = Shrink(large, 4);
        using var largeDeveloped = DevelopEngine.Render(large, smoothing);
        using var shrunk = Shrink(largeDeveloped, 4);
        using var smallDeveloped = DevelopEngine.Render(small, smoothing);
        for (var x = 230; x < 270; x++)
        {
            var expected = shrunk.GetPixel(x, 125);
            var actual = smallDeveloped.GetPixel(x, 125);
            Assert.True(Math.Abs(expected.Red - actual.Red) <= 12 && Math.Abs(expected.Green - actual.Green) <= 12 && Math.Abs(expected.Blue - actual.Blue) <= 12,
                $"x {x}: {expected} made smaller, {actual} developed small");
        }

        // grain: the cells sit at the same places of the photo at every size, and below 1600 px a pixel holds several of them, as when a photo is made smaller
        var grain = new DevelopSettings { Grain = 100 };
        using var grey = Solid(new SKColor(128, 128, 128), 3200, 320);
        using var greyHalf = Solid(new SKColor(128, 128, 128), 1600, 160);
        using var greyQuarter = Solid(new SKColor(128, 128, 128), 800, 80);
        using var grained = DevelopEngine.Render(grey, grain);
        using var grainedHalf = DevelopEngine.Render(greyHalf, grain);
        using var grainedQuarter = DevelopEngine.Render(greyQuarter, grain);
        using var halved = Shrink(grained, 2);
        var differences = new List<int>();
        for (var x = 400; x < 1200; x++)
        {
            differences.Add(Math.Abs(halved.GetPixel(x, 80).Red - grainedHalf.GetPixel(x, 80).Red));
        }

        Assert.True(differences.Average() < 1.5, $"the grain of 3200 px made smaller is the grain of 1600 px (mean difference {differences.Average():0.00})");
        using var quartered = Shrink(grained, 4);
        Assert.InRange(Spread(grainedQuarter) / Spread(quartered), 0.75, 1.33);
    }

    [Fact]
    public void Foliage_goes_over_from_yellow_green_into_orange_without_an_edge()
    {
        // from yellow-green (hue about 85°) over yellow (60°, red as large as green) into orange: a step of the red never jumps (it was 23 levels in blue)
        var foliage = new DevelopSettings { Foliage = 100 };
        SKColor Developed(int red)
        {
            using var source = Solid(new SKColor((byte)red, 204, 38), 4, 4);
            using var developed = DevelopEngine.Render(source, foliage);
            return Pixel(developed);
        }

        var previous = Developed(130);
        for (var red = 131; red <= 230; red++)
        {
            var next = Developed(red);
            Assert.True(Math.Abs(next.Red - previous.Red) <= 4 && Math.Abs(next.Green - previous.Green) <= 4 && Math.Abs(next.Blue - previous.Blue) <= 4,
                $"red {red - 1} → {red}: {previous} → {next}");
            previous = next;
        }

        var orange = Developed(230);
        Assert.True(Math.Abs(orange.Red - 230) <= 1 && Math.Abs(orange.Green - 204) <= 1 && Math.Abs(orange.Blue - 38) <= 1, $"orange stays as it was: {orange}");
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
    public void A_look_on_a_toned_or_black_and_white_photo_starts_where_the_photo_was_and_goes_there_without_a_jump()
    {
        var warm = LookService.Apply(new DevelopSettings { Exposure = 0.3, CropLeft = 0.1 }, LookService.Find("warm-evening")!.Settings, 1);
        var cinema = LookService.Find("cinema")!.Settings;

        // 0 % is the photo as it was (its warm shadows were teal at 0 %), 100 % the look
        Assert.Equal(warm, LookService.Apply(warm, cinema, 0));
        Assert.Equal(warm.WithToneOf(cinema), LookService.Apply(warm, cinema, 1));

        // the hue of the toning turns the short way: 25° → 190° through yellow and green, 220° → 30° over 0°, not back through green
        var half = LookService.Apply(warm, cinema, 0.5);
        Assert.Equal((108.0, 32.0, 37.0, 31.0), (half.ShadowHue, half.ShadowSaturation, half.HighlightHue, half.HighlightSaturation));
        var blue = LookService.Apply(DevelopSettings.Default, LookService.Find("blue-hour")!.Settings, 1);
        Assert.Equal(305, LookService.Apply(blue, LookService.Find("sepia")!.Settings, 0.5).ShadowHue);
        Assert.Equal(348, LookService.Apply(blue, LookService.Find("sepia")!.Settings, 0.75).ShadowHue);

        // towards a look without toning the hue stays and only its colour fades; from a photo without toning the look's hue comes in at once (its colour from 0)
        var plain = LookService.Apply(warm, LookService.Find("crisp")!.Settings, 0.5);
        Assert.Equal((25.0, 12.0), (plain.ShadowHue, plain.ShadowSaturation));
        var toned = LookService.Apply(DevelopSettings.Default, cinema, 0.25);
        Assert.Equal((190.0, 10.0), (toned.ShadowHue, toned.ShadowSaturation));

        // black and white to colour fades through the saturation from −100, as colour to black and white goes there
        var grey = new DevelopSettings { Grayscale = true, Contrast = 35 };
        var winter = LookService.Find("winter-light")!.Settings;
        Assert.Equal(grey, LookService.Apply(grey, winter, 0));
        var part = LookService.Apply(grey, winter, 0.4);
        Assert.Equal((false, -60.0), (part.Grayscale, part.Saturation));
        Assert.Equal(grey.WithToneOf(winter), LookService.Apply(grey, winter, 1));
        Assert.Equal((false, -74.0), (LookService.Apply(new DevelopSettings { Grayscale = true }, cinema, 0.3).Grayscale,
            LookService.Apply(new DevelopSettings { Grayscale = true }, cinema, 0.3).Saturation));

        // drawn: at 1 % the photo is still grey and the colour comes in step by step, also across 50 %
        using var red = Solid(new SKColor(200, 80, 60));
        int Colour(double strength)
        {
            using var developed = DevelopEngine.Render(red, LookService.Apply(grey, winter, strength));
            var pixel = Pixel(developed);
            return Math.Max(pixel.Red, Math.Max(pixel.Green, pixel.Blue)) - Math.Min(pixel.Red, Math.Min(pixel.Green, pixel.Blue));
        }

        Assert.True(Colour(0.01) <= 3, $"1 %: {Colour(0.01)}");
        Assert.True(Math.Abs(Colour(0.51) - Colour(0.49)) <= 6, $"49 %: {Colour(0.49)}, 51 %: {Colour(0.51)}");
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
    public void The_looks_for_a_photo_go_by_whole_words_and_the_ends_of_compounds_never_the_inside_of_a_word()
    {
        PhotoRecord In(string album, params string[] keywords) => new() { FileName = "a.jpg", AlbumPath = album, Marks = new PhotoMarks { Keywords = keywords } };
        PhotoRecord Described(string caption) => new() { FileName = "a.jpg", Marks = new PhotoMarks { Caption = caption } };
        string[] For(PhotoRecord photo) => [.. LookService.Recommend(photo, null).Select(look => look.Key)];

        // the samples' city trip: Reise holds "eis" but is no winter, and Städtetrip is a city
        var lisbon = For(In("2026/2026.03.08 Städtetrip Lissabon", "Reise|Portugal|Lissabon"));
        Assert.DoesNotContain("winter-light", lisbon);
        Assert.Equal("cinema", lisbon[0]);
        Assert.Equal(["auto"], For(In("2024/2024.12.24 Weihnachten")));
        Assert.Equal(["auto"], For(In("", "Weihnacht", "Weihnachtsbaum", "Fasnacht", "Nachtisch")));
        Assert.DoesNotContain("lush-green", For(Described("A quiet street in the old town")));
        Assert.Equal(["auto"], For(In("2025/2025.08.01 Urlaub", "Kreis", "Preis", "Gleis", "Honeymoon", "Surface", "Parkplatz", "Meerschweinchen")));
        Assert.Equal(["auto"], For(In("2025/2025.06.14 Nürnberg", "Heidelberg")));

        // whole words, the end of a compound (Badesee, Sommernacht), the start of one (Schneelandschaft, Wolken, Trees) and two words in a row
        Assert.Equal("dramatic-sky", For(In("", "Badesee"))[0]);
        Assert.Equal("dramatic-sky", For(In("", "Ostsee"))[0]);
        Assert.Equal("dramatic-sky", For(In("", "Wolken"))[0]);
        Assert.Equal("winter-light", For(In("", "Schneelandschaft"))[0]);
        Assert.Equal("winter-light", For(In("", "Eis"))[0]);
        Assert.Equal("lush-green", For(In("", "Nadelwald"))[0]);
        Assert.Equal("lush-green", For(In("", "Herbstlaub"))[0]);
        Assert.Equal("blue-hour", For(In("", "Sommernacht"))[0]);
        Assert.Equal("blue-hour", For(In("", "Blaue Stunde"))[0]);
        Assert.Equal("golden-hour", For(In("2024/2024.08.02 Sommerabend am Meer"))[0]);
        Assert.Equal(["lush-green", "dramatic-sky", "auto"], For(Described("Tall trees by a lake.")));
        Assert.Equal("cinema", For(In("", "Altstadt"))[0]);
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
        Assert.Equal(["Belichtung 0,00 → +5,00", "Temperatur 0 → +25", "Himmel 0 → 40"], adjustment.Changes);
        Assert.Equal(new Dictionary<string, double> { ["Exposure"] = 5, ["Temperature"] = 25, ["Sky"] = 40 }, adjustment.Values);
        Assert.Equal("Wärmer und ein satterer Himmel.", adjustment.Note);
        var prompt = ai.Prompts.Single();
        Assert.Contains("wärmer und den Himmel betonen", prompt, StringComparison.Ordinal);
        Assert.Contains("GoldenHour (Goldene Stunde): 0 … 100, now 0", prompt, StringComparison.Ordinal);
        Assert.Contains("Contrast (Kontrast): -100 … 100, now 10", prompt, StringComparison.Ordinal);
        Assert.Contains("Grayscale (Schwarzweiß): true or false, now false", prompt, StringComparison.Ordinal);

        ai.Answer = _ => "{\"changes\": {}, \"note\": \"Das Foto ist schon gut.\"}";
        Assert.Contains("schon gut", (await Assert.ThrowsAsync<BusinessException>(() => AiService.AdjustAsync(photo, current, "besser"))).Message, StringComparison.Ordinal);
        Assert.Equal("Wish", (await Assert.ThrowsAsync<BusinessException>(() => AiService.AdjustAsync(photo, current, "  "))).Field);
    }

    [Fact]
    public void The_answer_of_the_assistant_goes_on_the_settings_of_when_it_arrives_and_only_what_it_changed()
    {
        // asked with contrast 10; while the model thought, the person brightened, put on black and white, raised the contrast and turned the photo
        var asked = new DevelopSettings { Contrast = 10, CropLeft = 0.1 };
        var adjustment = AiService.ParseAdjustment("{\"changes\": {\"Temperature\": 25, \"Contrast\": 10, \"Sky\": 40}}", asked);
        var now = asked with { Exposure = 1, Grayscale = true, Contrast = 30, Rotation = 1, CropLeft = 0.2, ShadowHue = 30, ShadowSaturation = 40 };

        Assert.Equal(new Dictionary<string, double> { ["Temperature"] = 25, ["Sky"] = 40 }, adjustment.Values);
        Assert.Equal(now with { Temperature = 25, Sky = 40 }, AiService.ApplyAdjustment(now, adjustment));
        Assert.Equal(now with { Temperature = 25, Sky = 40 }, AiService.ApplyAdjustment(now with { Temperature = -50 }, adjustment));
    }

    [Fact]
    public void The_assistant_switches_black_and_white_and_its_list_says_from_what_to_what()
    {
        var colour = new DevelopSettings { Contrast = 40, Exposure = 0.5 };
        var blackAndWhite = AiService.ParseAdjustment("{\"changes\": {\"Grayscale\": true, \"Contrast\": 20, \"Exposure\": -0.3, \"ShadowHue\": 220, \"ShadowSaturation\": 30}}",
            colour);
        Assert.True(blackAndWhite.Settings.Grayscale);
        Assert.Equal(["Belichtung +0,50 → -0,30", "Kontrast +40 → +20", "Schwarzweiß an", "Farbton der Tiefen 0° → 220°", "Farbe der Tiefen 0 → 30"],
            blackAndWhite.Changes);
        Assert.True(AiService.ApplyAdjustment(colour, blackAndWhite).Grayscale);

        var back = AiService.ParseAdjustment("{\"changes\": {\"Schwarzweiß\": \"nein\", \"Temperature\": 15}}", new DevelopSettings { Grayscale = true });
        Assert.False(back.Settings.Grayscale);
        Assert.Equal(["Temperatur 0 → +15", "Schwarzweiß aus"], back.Changes);
        Assert.Equal(0, back.Values["Grayscale"]);
        Assert.Equal(["Schwarzweiß an"], AiService.ParseAdjustment("{\"Grayscale\": 1}", DevelopSettings.Default).Changes);
        Assert.Contains("Grayscale (Schwarzweiß): true or false, now true", AiService.AdjustPrompt(new DevelopSettings { Grayscale = true }, "Farbe", "de"),
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_assistant_reads_json_that_is_a_little_off_and_says_in_german_when_it_cannot()
    {
        var current = new DevelopSettings { Contrast = 10 };

        // a '+' before the numbers (a '+' in the note stays), comments, commas at the end, a decimal comma in a text, a second suggestion after the first
        var signed = AiService.ParseAdjustment("{\"changes\": {\"Temperature\": +20, \"Vibrance\": +10}, \"note\": \"Wärmer: +20.\"}", current);
        Assert.Equal((20.0, 10.0, "Wärmer: +20."), (signed.Settings.Temperature, signed.Settings.Vibrance, signed.Note));
        var commented = AiService.ParseAdjustment(
            "```json\n{\n  \"changes\": {\n    \"Exposure\": \"0,5\", // etwas heller\n    \"Contrast\": \"+25\",\n  },\n  /* warum */ \"note\": \"Heller.\",\n}\n```", current);
        Assert.Equal((0.5, 25.0, "Heller."), (commented.Settings.Exposure, commented.Settings.Contrast, commented.Note));
        var two = AiService.ParseAdjustment("{\"changes\": {\"Sky\": 30}} Oder kräftiger: {\"changes\": {\"Sky\": 80}}", current);
        Assert.Equal(30, two.Settings.Sky);

        // broken or missing JSON: a German message, never the parser's
        Assert.Contains("versuch es noch einmal", Assert.Throws<BusinessException>(() => AiService.ParseAdjustment("{\"changes\": [", current)).Message,
            StringComparison.Ordinal);
        Assert.Contains("keine Werte", Assert.Throws<BusinessException>(() => AiService.ParseAdjustment("Ich würde es wärmer machen.", current)).Message,
            StringComparison.Ordinal);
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

    /// <summary>The photo made smaller by a whole factor, each pixel the mean of the ones it covers (as a photo is shown smaller).</summary>
    private static SKBitmap Shrink(SKBitmap bitmap, int factor) =>
        bitmap.Resize(new SKImageInfo(bitmap.Width / factor, bitmap.Height / factor, SKColorType.Rgba8888, SKAlphaType.Premul), SKFilterQuality.Medium);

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

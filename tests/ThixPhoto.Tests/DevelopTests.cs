using SkiaSharp;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Imaging;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Tests;

/// <summary>The development: every slider does what its name says, geometry turns and crops, and the original is never touched.</summary>
public sealed class DevelopTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public void The_local_tools_leave_a_flat_photo_flat_to_its_edges()
    {
        // a blur that faded to transparent at the edges drew a light frame with every tool that compares with it
        using var source = Gray(128, 200, 120);
        DevelopEngine.ApplyTexture(source, 0.8, 3);
        DevelopEngine.ApplyLocalContrast(source, 0.6, 20);
        DevelopEngine.ApplyGlow(source, 0.5, 15);
        // the radii of a photo of 4000 px: the fine blur is computed exactly, the wide one by Skia
        DevelopEngine.ApplyNoiseReduction(source, 0.8, 0.8, 1);
        Assert.Equal(source.GetPixel(100, 60), source.GetPixel(0, 0));
        Assert.Equal(source.GetPixel(100, 60), source.GetPixel(199, 119));
    }

    [Fact]
    public void Exposure_brightens_and_darkens()
    {
        using var source = Gray(100, 60, 120);
        using var brighter = DevelopEngine.Render(source, new DevelopSettings { Exposure = 1 });
        using var darker = DevelopEngine.Render(source, new DevelopSettings { Exposure = -1 });
        Assert.True(Luma(brighter) > Luma(source) + 30);
        Assert.True(Luma(darker) < Luma(source) - 20);
    }

    [Fact]
    public void Black_and_white_has_no_colour_left_and_temperature_warms()
    {
        using var source = Colour(new SKColor(200, 80, 60));
        using var gray = DevelopEngine.Render(source, new DevelopSettings { Grayscale = true });
        var pixel = gray.GetPixel(10, 10);
        Assert.True(Math.Abs(pixel.Red - pixel.Green) <= 1 && Math.Abs(pixel.Green - pixel.Blue) <= 1);

        using var neutral = Gray(128, 40, 40);
        using var warm = DevelopEngine.Render(neutral, new DevelopSettings { Temperature = 60 });
        var warmPixel = warm.GetPixel(10, 10);
        Assert.True(warmPixel.Red > warmPixel.Blue + 10);
    }

    [Fact]
    public void Quarter_turns_swap_the_sides_and_the_crop_takes_its_share()
    {
        using var source = Gray(128, 300, 200);
        using var turned = DevelopEngine.Render(source, new DevelopSettings { Rotation = 1 });
        Assert.Equal((200, 300), (turned.Width, turned.Height));

        using var cropped = DevelopEngine.Render(source, new DevelopSettings { CropLeft = 0.25, CropRight = 0.75, CropTop = 0, CropBottom = 0.5 });
        Assert.InRange(cropped.Width, 148, 152);
        Assert.InRange(cropped.Height, 98, 102);
    }

    [Fact]
    public void Turning_and_mirroring_keep_the_crop_and_the_straightening_on_the_same_part_of_the_photo()
    {
        using var source = Gradient(120, 80);
        foreach (var settings in new[]
                 {
                     new DevelopSettings { CropLeft = 0, CropRight = 0.5, Angle = 3 },
                     new DevelopSettings { CropLeft = 0.1, CropTop = 0.2, CropRight = 0.7, CropBottom = 0.9, Angle = -4, FlipHorizontal = true },
                     new DevelopSettings { CropLeft = 0.3, CropTop = 0, CropRight = 1, CropBottom = 0.6, Rotation = 1 },
                 })
        {
            Assert.Equal(settings, DevelopService.Validate(settings.Turned(4)));
            Assert.Equal(settings, DevelopService.Validate(settings.Turned(1).Turned(-1)));
            Assert.Equal(settings, DevelopService.Validate(settings.Mirrored().Mirrored()));

            using var developed = DevelopEngine.ApplyGeometry(source, settings);
            using var turned = DevelopEngine.ApplyGeometry(source, settings.Turned(1));
            using var expectedTurn = TurnedRight(developed);
            Assert.True(Difference(expectedTurn, turned) < 2, $"turned to the right: the same part of the photo ({settings})");

            using var mirrored = DevelopEngine.ApplyGeometry(source, settings.Mirrored());
            using var expectedMirror = MirroredOf(developed);
            Assert.True(Difference(expectedMirror, mirrored) < 2, $"mirrored: the same part, straightened the same way ({settings})");
        }
    }

    [Fact]
    public void The_histogram_counts_every_pixel()
    {
        using var source = Gray(128, 50, 40);
        var histogram = DevelopEngine.ComputeHistogram(source);
        Assert.True(histogram.Luminance[127] + histogram.Luminance[128] + histogram.Luminance[129] > 0);
        Assert.Equal(0, histogram.Luminance[0]);
    }

    [Fact]
    public void Values_out_of_range_are_brought_back()
    {
        var valid = DevelopService.Validate(new DevelopSettings { Exposure = 9, Contrast = -400, Sharpness = -5, Rotation = -1, Angle = 90, CropLeft = 0.8, CropRight = 0.2, Clarity = double.NaN });
        Assert.Equal(5, valid.Exposure);
        Assert.Equal(-100, valid.Contrast);
        Assert.Equal(0, valid.Sharpness);
        Assert.Equal(3, valid.Rotation);
        Assert.Equal(45, valid.Angle);
        Assert.True(valid.CropRight > valid.CropLeft);
        Assert.Equal(0, valid.Clarity);
    }

    [Fact]
    public async Task Developing_a_photo_changes_only_its_sidecar_and_the_thumbnail_follows()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var photo = TestData.Photo("IMG_2041.JPG");
        var file = Path.Combine(folder, photo.Path.Replace('/', Path.DirectorySeparatorChar));
        var original = File.ReadAllBytes(file);
        var before = await ThumbnailService.GetThumbnailAsync(photo);

        await DevelopService.SaveAsync(photo.Id, new DevelopSettings { Exposure = 1.5, Grayscale = true });
        await DevelopService.RotateAsync([photo.Id], 1);
        var developed = TestData.Photo("IMG_2041.JPG");
        var after = await ThumbnailService.GetThumbnailAsync(developed);

        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.True(developed.IsEdited);
        Assert.Equal(1, DevelopService.Get(photo.Id).Rotation);
        Assert.NotEqual(before, after);
        using var thumbnail = SKBitmap.Decode(after);
        Assert.True(thumbnail.Height > thumbnail.Width, "turned once, the landscape photo stands upright");

        await DevelopService.ResetAsync([photo.Id]);
        Assert.False(TestData.Photo("IMG_2041.JPG").IsEdited);
    }

    [Fact]
    public async Task A_preset_changes_the_look_but_keeps_the_crop()
    {
        await TestData.OpenFolderAsync(_data.Samples());
        PresetService.EnsureDefaults();
        var photo = TestData.Photo("P1050140.JPG");
        var crop = DevelopService.Get(photo.Id);
        var warm = PresetService.ListDevelop().Single(preset => preset.Name == "Warm");

        await DevelopService.ApplyPresetAsync([photo.Id], warm.Id);

        var after = DevelopService.Get(photo.Id);
        Assert.Equal(25, after.Temperature);
        Assert.Equal(0, after.Vibrance - 10);
        Assert.Equal((crop.CropLeft, crop.CropRight), (after.CropLeft, after.CropRight));
    }

    private static SKBitmap Gray(byte value, int width, int height) => Colour(new SKColor(value, value, value), width, height);

    private static SKBitmap Colour(SKColor colour, int width = 40, int height = 40)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        bitmap.Erase(colour);
        return bitmap;
    }

    /// <summary>Red grows to the right, green downwards: every part of the photo has its own colour.</summary>
    private static SKBitmap Gradient(int width, int height)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, new SKColor((byte)(x * 255 / (width - 1)), (byte)(y * 255 / (height - 1)), 128));
            }
        }

        return bitmap;
    }

    private static SKBitmap TurnedRight(SKBitmap source)
    {
        var turned = new SKBitmap(new SKImageInfo(source.Height, source.Width, SKColorType.Rgba8888, SKAlphaType.Premul));
        for (var y = 0; y < source.Height; y++)
        {
            for (var x = 0; x < source.Width; x++)
            {
                turned.SetPixel(source.Height - 1 - y, x, source.GetPixel(x, y));
            }
        }

        return turned;
    }

    private static SKBitmap MirroredOf(SKBitmap source)
    {
        var mirrored = new SKBitmap(new SKImageInfo(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        for (var y = 0; y < source.Height; y++)
        {
            for (var x = 0; x < source.Width; x++)
            {
                mirrored.SetPixel(source.Width - 1 - x, y, source.GetPixel(x, y));
            }
        }

        return mirrored;
    }

    /// <summary>The mean difference of red and green inside the pictures (their outer pixels left out: the edge of a straightened photo is sampled).</summary>
    private static double Difference(SKBitmap expected, SKBitmap actual)
    {
        Assert.InRange(actual.Width, expected.Width - 1, expected.Width + 1);
        Assert.InRange(actual.Height, expected.Height - 1, expected.Height + 1);
        double sum = 0;
        var count = 0;
        for (var y = 2; y < Math.Min(expected.Height, actual.Height) - 2; y++)
        {
            for (var x = 2; x < Math.Min(expected.Width, actual.Width) - 2; x++)
            {
                var (a, b) = (expected.GetPixel(x, y), actual.GetPixel(x, y));
                sum += Math.Abs(a.Red - b.Red) + Math.Abs(a.Green - b.Green);
                count++;
            }
        }

        return sum / (2 * count);
    }

    private static double Luma(SKBitmap bitmap)
    {
        var pixel = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
        return 0.2126 * pixel.Red + 0.7152 * pixel.Green + 0.0722 * pixel.Blue;
    }
}

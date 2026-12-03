using SkiaSharp;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Imaging;

/// <summary>
/// Develops a photo with its <see cref="DevelopSettings"/> – never the file, always a copy in memory (preview, thumbnail, export). The order is the one of
/// Lightroom: turn, straighten and crop; noise reduction; then white balance and exposure (linear light); then the tone curve on the brightness (whites, blacks,
/// highlights, shadows, contrast), colour (vibrance, saturation, foliage, sky, black and white, golden hour, split toning) and the vignette; then texture and
/// clarity (local contrast), glow, sharpening and grain. Verstärken adds what the analysis of the photo asks for to the sliders before the tone.
/// </summary>
public static class DevelopEngine
{
    private const int CurveSteps = 4096;
    private const float CurveRange = 1.5f;
    private const int MaskEdge = 192;

    /// <summary>
    /// The long edge the radii of the noise reduction are made for (a 12-megapixel photo): a render gets radii in proportion to the long edge of the whole
    /// photo it is made from (before the crop), so a thumbnail, the preview, the full size and an export are smoothed alike, cropped or not.
    /// </summary>
    private const float NoiseEdge = 4000f;

    /// <summary>The grain has cells of 1/<see cref="GrainCells"/> of the long edge: the same grain at every size.</summary>
    private const float GrainCells = 1600f;

    /// <summary>Below this sigma a blur changes no pixel visibly (its neighbours weigh less than 0.4 %).</summary>
    private const float SmallestBlur = 0.3f;

    /// <summary>Up to this sigma <see cref="ExactBlur"/> computes the blur itself; from here on Skia's is close enough.</summary>
    private const float ExactBlurLimit = 3f;

    private static readonly float[] SrgbToLinear = BuildSrgbToLinear();
    private static readonly byte[] LinearToSrgb = BuildLinearToSrgb();

    /// <summary>A developed copy of <paramref name="source"/> (which stays as it is).</summary>
    public static SKBitmap Render(SKBitmap source, DevelopSettings settings) => Render(source, settings, CancellationToken.None);

    /// <summary>A developed copy of <paramref name="source"/>; <paramref name="cancellationToken"/> stops it between its passes (a full-size develop takes its time).</summary>
    public static SKBitmap Render(SKBitmap source, DevelopSettings settings, CancellationToken cancellationToken)
    {
        var result = ApplyGeometry(source, settings);
        if (!settings.HasTone)
        {
            return result;
        }

        try
        {
            return RenderTone(source, result, settings, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            result.Dispose();
            throw;
        }
    }

    private static SKBitmap RenderTone(SKBitmap source, SKBitmap result, DevelopSettings settings, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var longEdge = Math.Max(result.Width, result.Height);
        if (settings.NoiseReduction > 0.5 || settings.ColorNoiseAmount > 0)
        {
            // the noise is as large as the pixels of the photo: its radii follow the photo before the crop, so a crop does not weaken them
            ApplyNoiseReduction(result, settings.NoiseReduction / 100.0, settings.ColorNoiseAmount, Math.Max(source.Width, source.Height) / NoiseEdge);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var tone = settings.Enhance > 0.5 ? Enhanced(settings, Analyze(result)) : settings;
        var sky = tone.Sky > 0.5 ? SkyMask(result) : null;
        ApplyTone(result, tone, sky);
        cancellationToken.ThrowIfCancellationRequested();
        if (Math.Abs(tone.Texture) > 0.5)
        {
            ApplyTexture(result, tone.Texture / 100.0, Math.Max(0.8f, longEdge / 500f));
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (Math.Abs(tone.Clarity) > 0.5 || Math.Abs(tone.Dehaze) > 0.5)
        {
            ApplyLocalContrast(result, tone.Clarity / 100.0 + Math.Max(0, tone.Dehaze) / 300.0, longEdge / 60f);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (tone.Glow > 0.5)
        {
            ApplyGlow(result, tone.Glow / 100.0, longEdge / 45f);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (tone.Sharpness > 0.5)
        {
            ApplySharpening(result, tone.Sharpness / 150.0 * 1.4, Math.Max(0.6f, longEdge / 2600f));
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (tone.Grain > 0.5)
        {
            // below 1600 px a pixel holds several cells: their mean is weaker, as when the photo is made smaller
            var cell = longEdge / GrainCells;
            ApplyGrain(result, tone.Grain / 100.0 * Math.Min(1, cell), Math.Max(1, cell));
        }

        return result;
    }

    /// <summary>
    /// Looks at a photo: the brightness in steps, how much is very dark and very bright, how colourful it is and how much sky it has (a sample of up to about
    /// 60 000 pixels).
    /// </summary>
    public static unsafe ImageStatistics Analyze(SKBitmap bitmap)
    {
        var histogram = new int[256];
        var step = Math.Max(1, (int)Math.Sqrt((double)bitmap.Width * bitmap.Height / 60_000));
        var pixels = (byte*)bitmap.GetPixels();
        var rowBytes = bitmap.RowBytes;
        long count = 0, dark = 0, bright = 0;
        double saturation = 0;
        for (var y = 0; y < bitmap.Height; y += step)
        {
            var row = pixels + y * rowBytes;
            for (var x = 0; x < bitmap.Width; x += step)
            {
                var pixel = row + x * 4;
                var luma = (pixel[0] * 54 + pixel[1] * 183 + pixel[2] * 19) >> 8;
                histogram[luma]++;
                count++;
                dark += luma < 30 ? 1 : 0;
                bright += luma > 250 ? 1 : 0;
                saturation += (Math.Max(pixel[0], Math.Max(pixel[1], pixel[2])) - Math.Min(pixel[0], Math.Min(pixel[1], pixel[2]))) / 255.0;
            }
        }

        double Percentile(double share)
        {
            var wanted = share * count;
            long sum = 0;
            for (var index = 0; index < 256; index++)
            {
                sum += histogram[index];
                if (sum >= wanted)
                {
                    return index / 255.0;
                }
            }

            return 1;
        }

        var mask = SkyMask(bitmap);
        return new ImageStatistics(Percentile(0.5), Percentile(0.01), Percentile(0.1), Percentile(0.9), Percentile(0.99), (double)dark / count, (double)bright / count,
            saturation / count, mask.Values.Average());
    }

    /// <summary>
    /// Verstärken: what the analysis asks for, added to the sliders and scaled by <see cref="DevelopSettings.Enhance"/> – light towards a balanced middle, dark
    /// parts lifted and bright ones held back, the tones spread, more colour where there is little (vibrance spares what is colourful already, like skin), some
    /// texture and clarity.
    /// </summary>
    public static DevelopSettings Enhanced(DevelopSettings settings, ImageStatistics statistics)
    {
        var amount = Math.Clamp(settings.Enhance / 100.0, 0, 1);
        var median = Math.Max(0.01, SrgbToLinear[(int)Math.Round(statistics.Median * 255)]);
        // dark photos get brighter; bright ones (snow, a beach) stay bright and only lose light where it burns out
        var exposure = statistics.Median < 0.42
            ? Math.Clamp(Math.Log2(0.18 / median) * 0.45, 0, 0.9)
            : -Math.Clamp((statistics.BrightShare - 0.03) * 3, 0, 0.3);
        var shadows = 45 * Math.Clamp(statistics.DarkShare * 3 + Math.Max(0, 0.3 - statistics.Median) * 2, 0, 1);
        var highlights = -45 * Math.Clamp(statistics.BrightShare * 6 + Math.Max(0, statistics.P99 - 0.985) * 20, 0, 1);
        var whites = Math.Clamp((0.96 - statistics.P99) * 120, 0, 30);
        // deeper blacks only for a bright, flat (hazy) photo: a dark one needs its shadows
        var blacks = statistics.Median >= 0.3 ? -Math.Clamp((statistics.P01 - 0.03) * 150, 0, 25) : 0;
        var contrast = Math.Clamp((0.55 - (statistics.P90 - statistics.P10)) * 60, 0, 20);
        var vibrance = Math.Clamp(35 - statistics.Saturation * 100, 5, 35);
        return settings with
        {
            Exposure = Math.Clamp(settings.Exposure + exposure * amount, -5, 5),
            Shadows = Math.Clamp(settings.Shadows + shadows * amount, -100, 100),
            Highlights = Math.Clamp(settings.Highlights + highlights * amount, -100, 100),
            Whites = Math.Clamp(settings.Whites + whites * amount, -100, 100),
            Blacks = Math.Clamp(settings.Blacks + blacks * amount, -100, 100),
            Contrast = Math.Clamp(settings.Contrast + contrast * amount, -100, 100),
            Vibrance = Math.Clamp(settings.Vibrance + vibrance * amount, -100, 100),
            Texture = Math.Clamp(settings.Texture + 10 * amount, -100, 100),
            Clarity = Math.Clamp(settings.Clarity + 10 * amount, -100, 100),
        };
    }

    /// <summary>
    /// Where the sky is, 0 to 1, small (<see cref="MaskEdge"/> pixels on the long edge) and soft: bright, smooth parts in the upper half, blue ones most – the
    /// evening sky too, not the sea below it.
    /// </summary>
    public static unsafe SkyArea SkyMask(SKBitmap bitmap)
    {
        var scale = Math.Min(1.0, (double)MaskEdge / Math.Max(bitmap.Width, bitmap.Height));
        var width = Math.Max(2, (int)Math.Round(bitmap.Width * scale));
        var height = Math.Max(2, (int)Math.Round(bitmap.Height * scale));
        using var small = bitmap.Resize(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul), SKFilterQuality.Medium);
        var pixels = (byte*)small.GetPixels();
        var rowBytes = small.RowBytes;
        var luma = new float[width * height];
        var blue = new float[width * height];
        for (var y = 0; y < height; y++)
        {
            var row = pixels + y * rowBytes;
            for (var x = 0; x < width; x++)
            {
                var pixel = row + x * 4;
                luma[y * width + x] = (pixel[0] * 0.2126f + pixel[1] * 0.7152f + pixel[2] * 0.0722f) / 255f;
                blue[y * width + x] = (pixel[2] - pixel[0]) / 255f;
            }
        }

        var mask = new float[width * height];
        for (var y = 0; y < height; y++)
        {
            var place = 1 - (float)SmoothStep(0.3, 0.72, (double)y / height);
            for (var x = 0; x < width; x++)
            {
                var index = y * width + x;
                var gradient = Math.Abs(luma[y * width + Math.Min(width - 1, x + 1)] - luma[y * width + Math.Max(0, x - 1)])
                    + Math.Abs(luma[Math.Min(height - 1, y + 1) * width + x] - luma[Math.Max(0, y - 1) * width + x]);
                var smooth = 1 - (float)SmoothStep(0.03, 0.14, gradient);
                var lightness = (float)SmoothStep(0.18, 0.5, luma[index]);
                var colour = Math.Clamp(blue[index] * 4 + 0.45f, 0.45f, 1f);
                mask[index] = place * smooth * lightness * colour;
            }
        }

        BoxBlur(mask, width, height, 3);
        BoxBlur(mask, width, height, 3);
        return new SkyArea(mask, width, height);
    }

    /// <summary>
    /// Rauschen entfernen: brightness noise smoothed where the photo has no edge, colour noise taken from a wide blur (the brightness stays);
    /// <paramref name="luminance"/> and <paramref name="colour"/> 0 to 1 (<see cref="DevelopSettings.ColorNoiseAmount"/>). The radii are 0.6 to 2 and 2 to 8
    /// pixels times <paramref name="scale"/> (the long edge of the photo before the crop, at the size of the render, / <see cref="NoiseEdge"/>).
    /// </summary>
    public static unsafe void ApplyNoiseReduction(SKBitmap bitmap, double luminance, double colour, double scale)
    {
        var fineSigma = (float)((0.6 + 1.4 * luminance) * scale);
        var wideSigma = (float)((2 + 6 * colour) * scale);
        using var fine = luminance > 0 && fineSigma >= SmallestBlur ? ExactBlur(bitmap, fineSigma) : null;
        using var wide = colour > 0 && wideSigma >= SmallestBlur ? ExactBlur(bitmap, wideSigma) : null;
        if (fine is null && wide is null)
        {
            return;
        }

        var threshold = (float)(0.025 + 0.06 * luminance);
        var strength = (float)luminance;
        var chroma = (float)colour;
        var pixels = (byte*)bitmap.GetPixels();
        var finePixels = fine is null ? null : (byte*)fine.GetPixels();
        var widePixels = wide is null ? null : (byte*)wide.GetPixels();
        var rowBytes = bitmap.RowBytes;
        var width = bitmap.Width;
        Parallel.For(0, bitmap.Height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                var offset = y * rowBytes + x * 4;
                var pixel = pixels + offset;
                float r = pixel[0] / 255f, g = pixel[1] / 255f, b = pixel[2] / 255f;
                if (finePixels is not null)
                {
                    var blur = finePixels + offset;
                    float br = blur[0] / 255f, bg = blur[1] / 255f, bb = blur[2] / 255f;
                    var difference = Math.Abs(0.2126f * (r - br) + 0.7152f * (g - bg) + 0.0722f * (b - bb));
                    var weight = strength * (1 - (float)SmoothStep(threshold, threshold * 2.5, difference));
                    r += (br - r) * weight;
                    g += (bg - g) * weight;
                    b += (bb - b) * weight;
                }

                if (widePixels is not null)
                {
                    var blur = widePixels + offset;
                    float wr = blur[0] / 255f, wg = blur[1] / 255f, wb = blur[2] / 255f;
                    var luma = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    var wideLuma = 0.2126f * wr + 0.7152f * wg + 0.0722f * wb;
                    r = luma + (r - luma) + ((wr - wideLuma) - (r - luma)) * chroma;
                    g = luma + (g - luma) + ((wg - wideLuma) - (g - luma)) * chroma;
                    b = luma + (b - luma) + ((wb - wideLuma) - (b - luma)) * chroma;
                }

                pixel[0] = ToByte(r);
                pixel[1] = ToByte(g);
                pixel[2] = ToByte(b);
            }
        });
    }

    /// <summary>Struktur: the fine detail (a small radius), spared in the deepest shadows and the brightest lights; below zero it softens.</summary>
    public static void ApplyTexture(SKBitmap bitmap, double amount, float radius)
    {
        using var blurred = Blur(bitmap, radius);
        var strength = (float)(amount > 0 ? amount * 1.6 : amount * 0.9);
        Combine(bitmap, blurred, (value, blur) =>
        {
            var centred = 2 * value - 1;
            return value + strength * (value - blur) * (1 - centred * centred * centred * centred);
        });
    }

    /// <summary>Leuchten: a wide, soft copy of the lights laid over the photo (screen), the Orton effect.</summary>
    public static unsafe void ApplyGlow(SKBitmap bitmap, double amount, float radius)
    {
        using var blurred = Blur(bitmap, radius);
        var strength = (float)(amount * 0.55);
        var pixels = (byte*)bitmap.GetPixels();
        var blurPixels = (byte*)blurred.GetPixels();
        var rowBytes = bitmap.RowBytes;
        var width = bitmap.Width;
        Parallel.For(0, bitmap.Height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                var offset = y * rowBytes + x * 4;
                var pixel = pixels + offset;
                var blur = blurPixels + offset;
                var light = (blur[0] * 0.2126f + blur[1] * 0.7152f + blur[2] * 0.0722f) / 255f;
                var weight = strength * (0.35f + 0.65f * (float)SmoothStep(0.3, 1.0, light));
                for (var channel = 0; channel < 3; channel++)
                {
                    var value = pixel[channel] / 255f;
                    var glow = blur[channel] / 255f * weight;
                    pixel[channel] = ToByte(1 - (1 - value) * (1 - glow));
                }
            }
        });
    }

    /// <summary>
    /// Filmkorn: the same grain for the same photo (no random numbers), strongest in the mid tones, cells of <paramref name="cell"/> pixels (at least 1; a
    /// fraction makes cells of the two whole sizes around it, so the cells sit at the same places of the photo at every size).
    /// </summary>
    public static unsafe void ApplyGrain(SKBitmap bitmap, double amount, float cell)
    {
        cell = Math.Max(1, cell);
        var strength = (float)(amount * 0.09);
        var pixels = (byte*)bitmap.GetPixels();
        var rowBytes = bitmap.RowBytes;
        var width = bitmap.Width;
        Parallel.For(0, bitmap.Height, y =>
        {
            var row = pixels + y * rowBytes;
            var cellY = (int)(y / cell);
            for (var x = 0; x < width; x++)
            {
                var pixel = row + x * 4;
                var luma = (pixel[0] * 0.2126f + pixel[1] * 0.7152f + pixel[2] * 0.0722f) / 255f;
                var cellX = (int)(x / cell);
                var noise = (Noise(cellX, cellY) + Noise(cellX + 7919, cellY + 104729)) * 0.5f;
                var delta = noise * strength * (0.35f + 2.6f * luma * (1 - luma)) * 255f;
                pixel[0] = (byte)Math.Clamp(pixel[0] + delta, 0, 255);
                pixel[1] = (byte)Math.Clamp(pixel[1] + delta, 0, 255);
                pixel[2] = (byte)Math.Clamp(pixel[2] + delta, 0, 255);
            }
        });
    }

    /// <summary>Turns, mirrors, straightens and crops (a copy, even when nothing changes).</summary>
    public static SKBitmap ApplyGeometry(SKBitmap source, DevelopSettings settings)
    {
        var quarter = settings.Rotation & 3;
        var turnedWidth = quarter % 2 == 1 ? source.Height : source.Width;
        var turnedHeight = quarter % 2 == 1 ? source.Width : source.Height;

        var left = Math.Clamp(settings.CropLeft, 0, 1);
        var top = Math.Clamp(settings.CropTop, 0, 1);
        var right = Math.Clamp(settings.CropRight, left + 0.01, 1);
        var bottom = Math.Clamp(settings.CropBottom, top + 0.01, 1);
        var width = Math.Max(1, (int)Math.Round((right - left) * turnedWidth));
        var height = Math.Max(1, (int)Math.Round((bottom - top) * turnedHeight));

        var output = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()));
        using var canvas = new SKCanvas(output);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
        canvas.Clear(SKColors.White);
        canvas.Translate((float)(-left * turnedWidth), (float)(-top * turnedHeight));
        canvas.Translate(turnedWidth / 2f, turnedHeight / 2f);
        if (Math.Abs(settings.Angle) > 0.001)
        {
            // straightened: turned about the middle and enlarged so that no corner is empty
            var radians = Math.Abs(settings.Angle) * Math.PI / 180;
            var cos = Math.Cos(radians);
            var sin = Math.Sin(radians);
            var fill = Math.Max((turnedWidth * cos + turnedHeight * sin) / turnedWidth, (turnedWidth * sin + turnedHeight * cos) / turnedHeight);
            canvas.RotateDegrees((float)settings.Angle);
            canvas.Scale((float)fill);
        }

        if (settings.FlipHorizontal)
        {
            canvas.Scale(-1, 1);
        }

        canvas.RotateDegrees(90 * quarter);
        canvas.Translate(-source.Width / 2f, -source.Height / 2f);
        canvas.DrawBitmap(source, 0, 0, paint);
        return output;
    }

    /// <summary>The tone curve on the brightness (0 to <see cref="CurveRange"/>), as a table.</summary>
    public static float[] BuildCurve(DevelopSettings settings)
    {
        var blackPoint = -settings.Blacks / 100.0 * 0.08;
        var whitePoint = 1 - settings.Whites / 100.0 * 0.15;
        var highlights = settings.Highlights / 100.0;
        var shadows = settings.Shadows / 100.0;
        var contrast = Math.Clamp(settings.Contrast / 100.0 * 0.5 + settings.Dehaze / 100.0 * 0.12, -0.5, 0.5);
        var shoulder = settings.Exposure > 0 || settings.Highlights < 0 || settings.Whites > 0;

        var curve = new float[(int)(CurveSteps * CurveRange) + 1];
        for (var index = 0; index < curve.Length; index++)
        {
            var value = index / (double)CurveSteps;
            value = (value - blackPoint) / (whitePoint - blackPoint);

            if (highlights != 0)
            {
                var weight = SmoothStep(0.45, 1.0, value);
                value += highlights < 0 ? highlights * 0.28 * weight * value : highlights * 0.25 * weight * Math.Max(0, 1.05 - value);
            }

            if (shadows != 0)
            {
                var weight = 1 - SmoothStep(0.0, 0.55, value);
                value += shadows > 0 ? shadows * 0.25 * weight * Math.Max(0, 1 - value) : shadows * 0.3 * weight * Math.Max(0, value);
            }

            if (shoulder && value > 0.9)
            {
                value = 0.9 + 0.1 * Math.Tanh((value - 0.9) / 0.1);
            }

            value = Math.Clamp(value, 0, 1);
            if (contrast != 0)
            {
                var centred = 2 * value - 1;
                value += contrast * (value - 0.5) * (1 - centred * centred);
            }

            curve[index] = (float)Math.Clamp(value, 0, 1);
        }

        return curve;
    }

    /// <summary>White balance, exposure, tone curve, colour (with foliage, sky, golden hour and split toning) and vignette, in place.</summary>
    public static unsafe void ApplyTone(SKBitmap bitmap, DevelopSettings settings, SkyArea? sky = null)
    {
        var curve = BuildCurve(settings);
        var exposure = (float)Math.Pow(2, settings.Exposure);
        var temperature = settings.Temperature / 100.0;
        var tint = settings.Tint / 100.0;
        var redGain = 1 + 0.25 * temperature + 0.05 * tint;
        var greenGain = 1 - 0.18 * tint;
        var blueGain = 1 - 0.25 * temperature + 0.05 * tint;
        var norm = 0.2126 * redGain + 0.7152 * greenGain + 0.0722 * blueGain;
        var red = (float)(redGain / norm * exposure);
        var green = (float)(greenGain / norm * exposure);
        var blue = (float)(blueGain / norm * exposure);
        var haze = (float)(settings.Dehaze / 100.0 * 0.05);
        var saturation = (float)Math.Max(0, 1 + settings.Saturation / 100.0 + Math.Max(0, settings.Dehaze) / 100.0 * 0.2);
        var vibrance = (float)(settings.Vibrance / 100.0);
        var grayscale = settings.Grayscale;
        var vignette = (float)(settings.Vignette / 100.0 * 0.8);
        var foliage = (float)(settings.Foliage / 100.0);
        var skyAmount = sky is null ? 0f : (float)(settings.Sky / 100.0);
        var golden = (float)(settings.GoldenHour / 100.0);
        var shadowTint = HueTint(settings.ShadowHue);
        var highlightTint = HueTint(settings.HighlightHue);
        var shadowToning = (float)(settings.ShadowSaturation / 100.0 * 0.22);
        var highlightToning = (float)(settings.HighlightSaturation / 100.0 * 0.22);
        var pivot = (float)(0.5 - 0.25 * settings.ToningBalance / 100.0);
        var width = bitmap.Width;
        var height = bitmap.Height;
        var centreX = width / 2f;
        var centreY = height / 2f;
        var pixels = (byte*)bitmap.GetPixels();
        var rowBytes = bitmap.RowBytes;

        Parallel.For(0, height, y =>
        {
            var row = pixels + y * rowBytes;
            var dy = (y - centreY) / centreY;
            for (var x = 0; x < width; x++)
            {
                var pixel = row + x * 4;
                var r = SrgbToLinear[pixel[0]] * red;
                var g = SrgbToLinear[pixel[1]] * green;
                var b = SrgbToLinear[pixel[2]] * blue;
                if (haze != 0)
                {
                    r = (r - haze) / (1 - haze);
                    g = (g - haze) / (1 - haze);
                    b = (b - haze) / (1 - haze);
                }

                var rs = ToSrgb(r);
                var gs = ToSrgb(g);
                var bs = ToSrgb(b);

                // the curve on the brightness keeps the hue
                var luminance = 0.2126f * rs + 0.7152f * gs + 0.0722f * bs;
                var curved = Curve(curve, luminance);
                if (luminance > 0.002f)
                {
                    var factor = curved / luminance;
                    rs *= factor;
                    gs *= factor;
                    bs *= factor;
                }
                else
                {
                    rs += curved - luminance;
                    gs += curved - luminance;
                    bs += curved - luminance;
                }

                var grey = 0.299f * rs + 0.587f * gs + 0.114f * bs;
                if (grayscale)
                {
                    rs = gs = bs = grey;
                }
                else if (saturation != 1 || vibrance != 0)
                {
                    var max = Math.Max(rs, Math.Max(gs, bs));
                    var min = Math.Min(rs, Math.Min(gs, bs));
                    var chroma = Math.Clamp(max - min, 0, 1);
                    var amount = Math.Max(0, saturation * (1 + vibrance * (1 - chroma) * (vibrance > 0 ? 1 - chroma : 1)));
                    rs = grey + (rs - grey) * amount;
                    gs = grey + (gs - grey) * amount;
                    bs = grey + (bs - grey) * amount;
                }

                if (foliage != 0 && !grayscale)
                {
                    // greens and yellow-greens (hue 60° to 165°, fully from 80° to 130°): more colour, a little lighter. The weight is 0 at 60°, where green stops
                    // being the largest channel, so yellows go over into oranges without an edge
                    var max = Math.Max(rs, Math.Max(gs, bs));
                    var min = Math.Min(rs, Math.Min(gs, bs));
                    var chroma = max - min;
                    if (chroma > 0.03f && max == gs)
                    {
                        var hue = 120f + 60f * (bs - rs) / chroma;
                        var weight = foliage * (float)(SmoothStep(60, 80, hue) * (1 - SmoothStep(130, 165, hue))) * (float)SmoothStep(0.03, 0.15, chroma);
                        var leaf = 0.299f * rs + 0.587f * gs + 0.114f * bs;
                        rs = leaf + (rs - leaf) * (1 + 0.65f * weight) + 0.035f * weight - 0.03f * weight * Math.Max(0, rs - bs);
                        gs = leaf + (gs - leaf) * (1 + 0.65f * weight) + 0.045f * weight;
                        bs = leaf + (bs - leaf) * (1 + 0.65f * weight) + 0.02f * weight;
                    }
                }

                if (skyAmount != 0)
                {
                    // the sky deeper and richer: more colour, a little darker where it is bright
                    var weight = sky!.Sample((float)x / width, (float)y / height) * skyAmount;
                    if (weight > 0.002f)
                    {
                        var air = 0.299f * rs + 0.587f * gs + 0.114f * bs;
                        var darken = 1 - 0.32f * weight * (float)SmoothStep(0.2, 0.95, air);
                        rs = (air + (rs - air) * (1 + 0.75f * weight)) * darken;
                        gs = (air + (gs - air) * (1 + 0.75f * weight)) * darken;
                        bs = (air + (bs - air) * (1 + 0.75f * weight)) * darken + 0.02f * weight * (bs > rs ? 1 : 0);
                    }
                }

                if (golden != 0)
                {
                    // the warm light of the evening: most in the mid tones and the lights
                    var light = 0.2126f * rs + 0.7152f * gs + 0.0722f * bs;
                    var weight = golden * (0.3f + 0.7f * (float)SmoothStep(0.1, 0.85, light));
                    rs += 0.09f * weight;
                    gs += 0.035f * weight;
                    bs -= 0.07f * weight;
                }

                if (shadowToning != 0 || highlightToning != 0)
                {
                    // split toning: the colour of the shadows below the pivot, the colour of the lights above it (also on black and white: sepia)
                    var light = 0.2126f * rs + 0.7152f * gs + 0.0722f * bs;
                    var shadowWeight = shadowToning * (1 - (float)SmoothStep(0.02, pivot + 0.3, light));
                    var highlightWeight = highlightToning * (float)SmoothStep(pivot - 0.3, 0.98, light);
                    rs += shadowTint.R * shadowWeight + highlightTint.R * highlightWeight;
                    gs += shadowTint.G * shadowWeight + highlightTint.G * highlightWeight;
                    bs += shadowTint.B * shadowWeight + highlightTint.B * highlightWeight;
                }

                if (vignette != 0)
                {
                    var dx = (x - centreX) / centreX;
                    var distance = MathF.Sqrt((dx * dx + dy * dy) / 2);
                    var weight = (float)SmoothStep(0.3, 1.0, distance) * vignette;
                    if (weight < 0)
                    {
                        rs *= 1 + weight;
                        gs *= 1 + weight;
                        bs *= 1 + weight;
                    }
                    else
                    {
                        rs += (1 - rs) * weight;
                        gs += (1 - gs) * weight;
                        bs += (1 - bs) * weight;
                    }
                }

                pixel[0] = ToByte(rs);
                pixel[1] = ToByte(gs);
                pixel[2] = ToByte(bs);
                pixel[3] = 255;
            }
        });
    }

    /// <summary>Local contrast: the difference to a wide blur, strongest in the mid tones (clarity; a little for dehaze).</summary>
    public static void ApplyLocalContrast(SKBitmap bitmap, double amount, float radius)
    {
        using var blurred = Blur(bitmap, radius);
        var strength = (float)(amount * 0.9);
        Combine(bitmap, blurred, (value, blur) =>
        {
            var centred = 2 * value - 1;
            return value + strength * (value - blur) * (1 - centred * centred) * 2;
        });
    }

    /// <summary>Unsharp masking with a small radius.</summary>
    public static void ApplySharpening(SKBitmap bitmap, double amount, float radius)
    {
        using var blurred = Blur(bitmap, radius);
        var strength = (float)amount;
        Combine(bitmap, blurred, (value, blur) => value + strength * (value - blur));
    }

    /// <summary>The share of pixels in each of 256 steps per channel and for the brightness (every pixel or a sample of the large ones).</summary>
    public static unsafe Histogram ComputeHistogram(SKBitmap bitmap)
    {
        var red = new int[256];
        var green = new int[256];
        var blue = new int[256];
        var luminance = new int[256];
        var step = Math.Max(1, (int)Math.Sqrt((double)bitmap.Width * bitmap.Height / 250_000));
        var pixels = (byte*)bitmap.GetPixels();
        var rowBytes = bitmap.RowBytes;
        for (var y = 0; y < bitmap.Height; y += step)
        {
            var row = pixels + y * rowBytes;
            for (var x = 0; x < bitmap.Width; x += step)
            {
                var pixel = row + x * 4;
                red[pixel[0]]++;
                green[pixel[1]]++;
                blue[pixel[2]]++;
                luminance[(pixel[0] * 54 + pixel[1] * 183 + pixel[2] * 19) >> 8]++;
            }
        }

        return new Histogram(red, green, blue, luminance);
    }

    /// <summary>
    /// A blurred copy. At the edges the photo goes on as it ends: it is first drawn into a frame that repeats its outermost pixels (a blur of the photo alone
    /// fades to transparent at the edges, and every tool that compares with the blur would draw a light frame).
    /// </summary>
    private static SKBitmap Blur(SKBitmap bitmap, float sigma)
    {
        var pad = (int)Math.Ceiling(sigma * 3) + 2;
        var info = new SKImageInfo(bitmap.Width + 2 * pad, bitmap.Height + 2 * pad, bitmap.ColorType, bitmap.AlphaType);
        using var padded = new SKBitmap(info);
        using (var canvas = new SKCanvas(padded))
        using (var shader = SKShader.CreateBitmap(bitmap, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, SKMatrix.CreateTranslation(pad, pad)))
        using (var paint = new SKPaint { Shader = shader })
        {
            canvas.DrawRect(0, 0, info.Width, info.Height, paint);
        }

        var blurred = new SKBitmap(bitmap.Info);
        using var target = new SKCanvas(blurred);
        using var filter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
        using var blurPaint = new SKPaint { ImageFilter = filter };
        target.DrawBitmap(padded, -pad, -pad, blurPaint);
        return blurred;
    }

    /// <summary>
    /// A blurred copy whose radius is exact also when it is small. Skia leaves a sigma below 0.8 out and rounds the others in steps (0.8 to 1.3 all blur like
    /// 1.1), so a radius that shrinks with the render would jump; below <see cref="ExactBlurLimit"/> the Gaussian is computed here – rows, then columns, the
    /// edge pixels repeated – and from there on Skia's is close enough.
    /// </summary>
    private static unsafe SKBitmap ExactBlur(SKBitmap bitmap, float sigma)
    {
        if (sigma >= ExactBlurLimit)
        {
            return Blur(bitmap, sigma);
        }

        var radius = (int)Math.Ceiling(sigma * 3);
        var kernel = new float[2 * radius + 1];
        for (var k = -radius; k <= radius; k++)
        {
            kernel[k + radius] = MathF.Exp(-k * k / (2 * sigma * sigma));
        }

        var total = kernel.Sum();
        for (var index = 0; index < kernel.Length; index++)
        {
            kernel[index] /= total;
        }

        var width = bitmap.Width;
        var height = bitmap.Height;
        using var rows = new SKBitmap(bitmap.Info);
        var blurred = new SKBitmap(bitmap.Info);
        var source = (byte*)bitmap.GetPixels();
        var middle = (byte*)rows.GetPixels();
        var target = (byte*)blurred.GetPixels();
        var sourceRowBytes = bitmap.RowBytes;
        var middleRowBytes = rows.RowBytes;
        var targetRowBytes = blurred.RowBytes;
        var taps = kernel.Length;
        Parallel.For(0, height, y =>
        {
            // the pixels each tap reads, as offsets from the pixel (near the edges the first and the last pixel repeated)
            var inside = stackalloc int[taps];
            var edge = stackalloc int[taps];
            for (var tap = 0; tap < taps; tap++)
            {
                inside[tap] = (tap - radius) * 4;
            }

            var input = source + y * sourceRowBytes;
            var output = middle + y * middleRowBytes;
            for (var x = 0; x < width; x++)
            {
                var offsets = inside;
                if (x < radius || x >= width - radius)
                {
                    for (var tap = 0; tap < taps; tap++)
                    {
                        edge[tap] = (Math.Clamp(x + tap - radius, 0, width - 1) - x) * 4;
                    }

                    offsets = edge;
                }

                BlurPixel(input + x * 4, offsets, kernel, output + x * 4);
            }
        });
        Parallel.For(0, height, y =>
        {
            var offsets = stackalloc int[taps];
            for (var tap = 0; tap < taps; tap++)
            {
                offsets[tap] = Math.Clamp(y + tap - radius, 0, height - 1) * middleRowBytes;
            }

            var output = target + y * targetRowBytes;
            for (var x = 0; x < width; x++)
            {
                BlurPixel(middle + x * 4, offsets, kernel, output + x * 4);
            }
        });
        return blurred;
    }

    /// <summary>One pixel of <see cref="ExactBlur"/>: the weighted sum of the pixels at <paramref name="offsets"/> from <paramref name="origin"/> (alpha stays).</summary>
    private static unsafe void BlurPixel(byte* origin, int* offsets, float[] kernel, byte* output)
    {
        float r = 0, g = 0, b = 0;
        for (var tap = 0; tap < kernel.Length; tap++)
        {
            var pixel = origin + offsets[tap];
            var weight = kernel[tap];
            r += pixel[0] * weight;
            g += pixel[1] * weight;
            b += pixel[2] * weight;
        }

        output[0] = (byte)Math.Min(255f, r + 0.5f);
        output[1] = (byte)Math.Min(255f, g + 0.5f);
        output[2] = (byte)Math.Min(255f, b + 0.5f);
        output[3] = origin[offsets[kernel.Length / 2] + 3];
    }

    private static unsafe void Combine(SKBitmap bitmap, SKBitmap blurred, Func<float, float, float> combine)
    {
        var pixels = (byte*)bitmap.GetPixels();
        var blurPixels = (byte*)blurred.GetPixels();
        var rowBytes = bitmap.RowBytes;
        var width = bitmap.Width;
        Parallel.For(0, bitmap.Height, y =>
        {
            var row = pixels + y * rowBytes;
            var blurRow = blurPixels + y * blurred.RowBytes;
            for (var x = 0; x < width; x++)
            {
                var pixel = row + x * 4;
                var blur = blurRow + x * 4;
                var value = (pixel[0] * 0.2126f + pixel[1] * 0.7152f + pixel[2] * 0.0722f) / 255f;
                var blurValue = (blur[0] * 0.2126f + blur[1] * 0.7152f + blur[2] * 0.0722f) / 255f;
                var delta = (combine(value, blurValue) - value) * 255f;
                pixel[0] = (byte)Math.Clamp(pixel[0] + delta, 0, 255);
                pixel[1] = (byte)Math.Clamp(pixel[1] + delta, 0, 255);
                pixel[2] = (byte)Math.Clamp(pixel[2] + delta, 0, 255);
            }
        });
    }

    /// <summary>The colour of a hue as offsets that leave the brightness about as it is (red, green, blue).</summary>
    private static (float R, float G, float B) HueTint(double hue)
    {
        var h = ((hue % 360) + 360) % 360 / 60.0;
        var x = (float)(1 - Math.Abs(h % 2 - 1));
        var (r, g, b) = (int)h switch
        {
            0 => (1f, x, 0f),
            1 => (x, 1f, 0f),
            2 => (0f, 1f, x),
            3 => (0f, x, 1f),
            4 => (x, 0f, 1f),
            _ => (1f, 0f, x),
        };
        var mean = 0.2126f * r + 0.7152f * g + 0.0722f * b;
        return (r - mean, g - mean, b - mean);
    }

    /// <summary>A box blur of a small mask, in place (rows, then columns).</summary>
    private static void BoxBlur(float[] values, int width, int height, int radius)
    {
        var line = new float[Math.Max(width, height)];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                float sum = 0;
                var count = 0;
                for (var k = Math.Max(0, x - radius); k <= Math.Min(width - 1, x + radius); k++, count++)
                {
                    sum += values[y * width + k];
                }

                line[x] = sum / count;
            }

            Array.Copy(line, 0, values, y * width, width);
        }

        for (var x = 0; x < width; x++)
        {
            for (var y = 0; y < height; y++)
            {
                float sum = 0;
                var count = 0;
                for (var k = Math.Max(0, y - radius); k <= Math.Min(height - 1, y + radius); k++, count++)
                {
                    sum += values[k * width + x];
                }

                line[y] = sum / count;
            }

            for (var y = 0; y < height; y++)
            {
                values[y * width + x] = line[y];
            }
        }
    }

    /// <summary>A number from −1 to 1 for a place (a hash: the same place gives the same number).</summary>
    private static float Noise(int x, int y)
    {
        var hash = (uint)(x * 374761393 + y * 668265263);
        hash = (hash ^ (hash >> 13)) * 1274126177;
        hash ^= hash >> 16;
        return (hash & 0xFFFF) / 32767.5f - 1;
    }

    private static float Curve(float[] curve, float value)
    {
        if (value <= 0)
        {
            return curve[0];
        }

        var position = value * CurveSteps;
        var index = (int)position;
        if (index >= curve.Length - 1)
        {
            return curve[^1];
        }

        var fraction = position - index;
        return curve[index] + (curve[index + 1] - curve[index]) * fraction;
    }

    /// <summary>Linear light to sRGB (0 to 4 in steps of 1/4096; above 1 it goes on, the curve rolls it off).</summary>
    private static float ToSrgb(float linear)
    {
        if (linear <= 0)
        {
            return 0;
        }

        if (linear >= 1)
        {
            return 1.055f * MathF.Pow(linear, 1 / 2.4f) - 0.055f;
        }

        return LinearToSrgb[(int)(linear * 4095)] / 255f + (LinearToSrgbFraction(linear));
    }

    private static float LinearToSrgbFraction(float linear)
    {
        // between two steps of the table: linear interpolation (the table is in bytes, enough for the screen)
        var position = linear * 4095;
        var index = (int)position;
        if (index >= 4095)
        {
            return 0;
        }

        return (LinearToSrgb[index + 1] - LinearToSrgb[index]) / 255f * (position - index);
    }

    private static byte ToByte(float value) => (byte)Math.Clamp((int)(value * 255f + 0.5f), 0, 255);

    private static double SmoothStep(double edge0, double edge1, double value)
    {
        var t = Math.Clamp((value - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static float[] BuildSrgbToLinear()
    {
        var table = new float[256];
        for (var index = 0; index < 256; index++)
        {
            var value = index / 255.0;
            table[index] = (float)(value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4));
        }

        return table;
    }

    private static byte[] BuildLinearToSrgb()
    {
        var table = new byte[4096];
        for (var index = 0; index < table.Length; index++)
        {
            var value = index / 4095.0;
            var srgb = value <= 0.0031308 ? value * 12.92 : 1.055 * Math.Pow(value, 1 / 2.4) - 0.055;
            table[index] = (byte)Math.Clamp((int)Math.Round(srgb * 255), 0, 255);
        }

        return table;
    }
}

/// <summary>A soft mask of the sky (0 to 1), small; <see cref="Sample"/> reads it at a place of the photo given from 0 to 1.</summary>
public sealed record SkyArea(float[] Values, int Width, int Height)
{
    public float Sample(float u, float v)
    {
        var fx = Math.Clamp(u, 0, 1) * (Width - 1);
        var fy = Math.Clamp(v, 0, 1) * (Height - 1);
        var x0 = (int)fx;
        var y0 = (int)fy;
        var x1 = Math.Min(Width - 1, x0 + 1);
        var y1 = Math.Min(Height - 1, y0 + 1);
        var tx = fx - x0;
        var ty = fy - y0;
        var top = Values[y0 * Width + x0] + (Values[y0 * Width + x1] - Values[y0 * Width + x0]) * tx;
        var bottom = Values[y1 * Width + x0] + (Values[y1 * Width + x1] - Values[y1 * Width + x0]) * tx;
        return top + (bottom - top) * ty;
    }
}

/// <summary>How many pixels have each of 256 values, per channel and for the brightness.</summary>
public sealed record Histogram(int[] Red, int[] Green, int[] Blue, int[] Luminance);

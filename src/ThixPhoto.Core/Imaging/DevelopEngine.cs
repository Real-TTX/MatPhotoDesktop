using SkiaSharp;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Imaging;

/// <summary>
/// Develops a photo with its <see cref="DevelopSettings"/> – never the file, always a copy in memory (preview, thumbnail, export). The order is the one of
/// Lightroom: turn, straighten and crop; then white balance and exposure (linear light); then the tone curve on the brightness (whites, blacks, highlights,
/// shadows, contrast), colour (vibrance, saturation, black and white) and the vignette; then clarity (local contrast) and sharpening.
/// </summary>
public static class DevelopEngine
{
    private const int CurveSteps = 4096;
    private const float CurveRange = 1.5f;

    private static readonly float[] SrgbToLinear = BuildSrgbToLinear();
    private static readonly byte[] LinearToSrgb = BuildLinearToSrgb();

    /// <summary>A developed copy of <paramref name="source"/> (which stays as it is).</summary>
    public static SKBitmap Render(SKBitmap source, DevelopSettings settings)
    {
        var result = ApplyGeometry(source, settings);
        if (!settings.HasTone)
        {
            return result;
        }

        ApplyTone(result, settings);
        if (Math.Abs(settings.Clarity) > 0.5 || Math.Abs(settings.Dehaze) > 0.5)
        {
            ApplyLocalContrast(result, settings.Clarity / 100.0 + Math.Max(0, settings.Dehaze) / 300.0, Math.Max(result.Width, result.Height) / 60f);
        }

        if (settings.Sharpness > 0.5)
        {
            ApplySharpening(result, settings.Sharpness / 150.0 * 1.4, Math.Max(0.6f, Math.Max(result.Width, result.Height) / 2600f));
        }

        return result;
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

    /// <summary>White balance, exposure, tone curve, colour and vignette, in place.</summary>
    public static unsafe void ApplyTone(SKBitmap bitmap, DevelopSettings settings)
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

    private static SKBitmap Blur(SKBitmap bitmap, float sigma)
    {
        var blurred = new SKBitmap(bitmap.Info);
        using var canvas = new SKCanvas(blurred);
        using var filter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { ImageFilter = filter };
        canvas.DrawBitmap(bitmap, 0, 0, paint);
        return blurred;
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

/// <summary>How many pixels have each of 256 values, per channel and for the brightness.</summary>
public sealed record Histogram(int[] Red, int[] Green, int[] Blue, int[] Luminance);

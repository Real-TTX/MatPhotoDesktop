using System.Security.Cryptography;
using System.Text;
using SkiaSharp;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Imaging;

/// <summary>Writes bitmaps as JPEG, PNG or WebP and puts a text into the corner (the watermark of an export).</summary>
public static class ImageEncoder
{
    public static byte[] Encode(SKBitmap bitmap, ExportFormat format, int quality)
    {
        using var image = SKImage.FromBitmap(bitmap);
        var encoded = format switch
        {
            ExportFormat.Png => SKEncodedImageFormat.Png,
            ExportFormat.WebP => SKEncodedImageFormat.Webp,
            _ => SKEncodedImageFormat.Jpeg,
        };
        using var data = image.Encode(encoded, Math.Clamp(quality, 1, 100)) ?? throw new InvalidOperationException("the picture could not be encoded");
        return data.ToArray();
    }

    public static byte[] Jpeg(SKBitmap bitmap, int quality = 85) => Encode(bitmap, ExportFormat.Jpeg, quality);

    /// <summary>A text in the lower right corner, white with a soft shadow, about 2.5 % of the long edge high.</summary>
    public static void DrawWatermark(SKBitmap bitmap, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var size = Math.Max(12f, Math.Max(bitmap.Width, bitmap.Height) * 0.025f);
        using var canvas = new SKCanvas(bitmap);
        using var typeface = BoldFace();
        using var shadow = new SKPaint { Color = new SKColor(0, 0, 0, 110), IsAntialias = true, Typeface = typeface, TextSize = size,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, size / 8) };
        using var paint = new SKPaint { Color = new SKColor(255, 255, 255, 220), IsAntialias = true, Typeface = typeface, TextSize = size };
        var width = paint.MeasureText(text);
        var x = bitmap.Width - width - size;
        var y = bitmap.Height - size;
        canvas.DrawText(text, x + size / 12, y + size / 12, shadow);
        canvas.DrawText(text, x, y, paint);
    }

    /// <summary>The system's font in bold. On Linux SkiaSharp may know no default font (an empty one without a letter): there it is the font that can draw one.</summary>
    private static SKTypeface BoldFace()
    {
        var face = SKTypeface.FromFamilyName(null, SKFontStyle.Bold);
        return face is { GlyphCount: > 0 } ? face : SKFontManager.Default.MatchCharacter(null, SKFontStyle.Bold, null, 'a') ?? SKTypeface.Default;
    }
}

/// <summary>
/// The thumbnails and previews of a library: JPEG files keyed by the photo, its size and time and the fingerprint of its development, in two levels of folders
/// (<c>ab/abcdef….jpg</c>). The cache of a folder library lies in the library (<c>.thixphoto/cache</c>), so every computer uses what one has made; a MatPhoto
/// library and the large previews are kept on this computer.
/// </summary>
public static class ThumbnailCache
{
    /// <summary>The long edge of a thumbnail of the grid.</summary>
    public const int ThumbnailEdge = 480;

    /// <summary>The long edge of the preview of the loupe and the develop view.</summary>
    public const int PreviewEdge = 2560;

    public static string Key(string photoPath, long size, DateTimeOffset modified, string editStamp, int edge)
    {
        var text = $"{photoPath.ToLowerInvariant()}|{size}|{modified.ToUnixTimeMilliseconds()}|{editStamp}|{edge}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 12).ToLowerInvariant();
    }

    public static string PathOf(string cacheDirectory, string key) => Path.Combine(cacheDirectory, key[..2], key + ".jpg");

    public static byte[]? Read(string cacheDirectory, string key)
    {
        var path = PathOf(cacheDirectory, key);
        try
        {
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Keeps a thumbnail (atomically; a cache that cannot be written is no error).</summary>
    public static void Write(string cacheDirectory, string key, byte[] data)
    {
        var path = PathOf(cacheDirectory, key);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllBytes(temporary, data);
            FileSwap.Replace(temporary, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // read-only share, full disk: made again next time
        }
    }
}

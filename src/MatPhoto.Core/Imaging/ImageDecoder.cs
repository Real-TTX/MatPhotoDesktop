using System.Runtime.InteropServices;
using ImageMagick;
using SkiaSharp;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Imaging;

/// <summary>
/// Reads a photo into a bitmap: upright (the EXIF orientation applied), in sRGB, opaque (transparency onto white), RGBA with 8 bits per channel. JPEG, PNG,
/// WebP, GIF and BMP are read by SkiaSharp (fast, a JPEG decoded smaller right away); HEIC, AVIF, TIFF, JPEG XL and every camera RAW by ImageMagick
/// (Magick.NET). A RAW shows the JPEG the camera put into it (its colours, fast), like MatPhoto; the sensor data is developed when it has none that is large
/// enough – for the preview and the full size (what is edited and exported) when it has none of about the sensor's size.
/// </summary>
public static class ImageDecoder
{
    private static readonly SemaphoreSlim MagickGate = new(Math.Clamp(Environment.ProcessorCount / 2, 1, 4));

    /// <summary>The camera RAW formats and how ImageMagick (LibRaw) is told which one a file is (most begin like a TIFF).</summary>
    private static readonly Dictionary<string, MagickFormat> RawFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        [".dng"] = MagickFormat.Dng, [".cr2"] = MagickFormat.Cr2, [".cr3"] = MagickFormat.Cr3, [".nef"] = MagickFormat.Nef, [".arw"] = MagickFormat.Arw,
        [".orf"] = MagickFormat.Orf, [".rw2"] = MagickFormat.Rw2, [".raf"] = MagickFormat.Raf, [".pef"] = MagickFormat.Pef, [".srw"] = MagickFormat.Srw,
        [".crw"] = MagickFormat.Crw, [".nrw"] = MagickFormat.Nrw, [".mrw"] = MagickFormat.Mrw, [".sr2"] = MagickFormat.Sr2, [".srf"] = MagickFormat.Srf,
        [".rwl"] = MagickFormat.Rwl, [".kdc"] = MagickFormat.Kdc, [".dcr"] = MagickFormat.Dcr, [".erf"] = MagickFormat.Erf, [".3fr"] = MagickFormat.ThreeFr,
        [".iiq"] = MagickFormat.Iiq, [".mef"] = MagickFormat.Mef, [".mos"] = MagickFormat.Mos, [".x3f"] = MagickFormat.X3f, [".raw"] = MagickFormat.Dcraw,
    };

    /// <summary>
    /// Reads the photo at <paramref name="path"/>, at most <paramref name="maxEdge"/> pixels on its long edge (0: full size). <paramref name="orientation"/>:
    /// the EXIF orientation of the file (a RAW keeps it beside its embedded preview). Throws <see cref="ImageDecodeException"/> when it cannot be read.
    /// </summary>
    public static SKBitmap Decode(string path, int maxEdge, int orientation = 1)
    {
        var format = MediaFormats.Of(path);
        if (format is null || format.Kind == MediaKind.Video)
        {
            throw new ImageDecodeException(F("{0} ist kein Foto.", "{0} is not a photo.", Path.GetFileName(path)));
        }

        try
        {
            if (format.SkiaDecodes && DecodeWithSkia(path, maxEdge) is { } bitmap)
            {
                return bitmap;
            }

            if (!MagickSupport.IsAvailable)
            {
                throw new ImageDecodeException(F("{0}: dieses Format liest MatPhoto nur mit ImageMagick, und das gibt es für diesen Computer nicht (Mac mit Intel-Prozessor).", "{0}: MatPhoto reads this format only with ImageMagick, which is not available for this computer (Mac with an Intel processor).", Path.GetFileName(path)));
            }

            MagickGate.Wait();
            try
            {
                return DecodeWithMagick(path, maxEdge, orientation);
            }
            finally
            {
                MagickGate.Release();
            }
        }
        catch (Exception ex) when (ex is MagickException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            throw new ImageDecodeException(F("{0} kann nicht gelesen werden: {1}", "{0} cannot be read: {1}", Path.GetFileName(path), ex.Message), ex);
        }
    }

    /// <summary>
    /// The size the file stores its picture in – as the pixels lie in the file, before its orientation (a RAW: its sensor) – read from the header without
    /// decoding; null when it cannot be read.
    /// </summary>
    public static (int Width, int Height)? ReadStoredSize(string path)
    {
        var format = MediaFormats.Of(path);
        if (format is null || format.Kind == MediaKind.Video)
        {
            return null;
        }

        try
        {
            if (format.SkiaDecodes)
            {
                using var codec = SKCodec.Create(path);
                if (codec is not null)
                {
                    return (codec.Info.Width, codec.Info.Height);
                }
            }

            if (!MagickSupport.IsAvailable)
            {
                return null;
            }

            var settings = RawFormats.TryGetValue(Path.GetExtension(path), out var raw)
                ? new MagickReadSettings { Format = raw }
                : new MagickReadSettings { FrameIndex = 0, FrameCount = 1 };
            var info = new MagickImageInfo(path, settings);
            return info.Width > 0 && info.Height > 0 ? ((int)info.Width, (int)info.Height) : null;
        }
        catch (Exception ex) when (ex is MagickException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Reads encoded image bytes (a thumbnail of the cache, a preview of MatPhoto) with SkiaSharp.</summary>
    public static SKBitmap? DecodeBytes(byte[] data)
    {
        using var skData = SKData.CreateCopy(data);
        using var codec = SKCodec.Create(skData);
        return codec is null ? null : DecodeCodec(codec, 0);
    }

    private static SKBitmap? DecodeWithSkia(string path, int maxEdge)
    {
        using var data = SKData.Create(path);
        if (data is null)
        {
            return null;
        }

        using var codec = SKCodec.Create(data);
        return codec is null ? null : DecodeCodec(codec, maxEdge);
    }

    private static SKBitmap? DecodeCodec(SKCodec codec, int maxEdge)
    {
        var size = codec.Info.Size;
        var target = size;
        if (maxEdge > 0 && Math.Max(size.Width, size.Height) > maxEdge)
        {
            // the smallest size the decoder can make that is still at least maxEdge (a JPEG decodes in eighths)
            foreach (var scale in new[] { 0.125f, 0.25f, 0.375f, 0.5f, 0.625f, 0.75f, 0.875f, 1f })
            {
                var scaled = codec.GetScaledDimensions(scale);
                if (Math.Max(scaled.Width, scaled.Height) >= maxEdge)
                {
                    target = scaled;
                    break;
                }
            }
        }

        var info = new SKImageInfo(target.Width, target.Height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb());
        var bitmap = new SKBitmap(info);
        var result = codec.GetPixels(info, bitmap.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            // the decoder cannot scale this file: the whole size
            if (target != size)
            {
                bitmap.Dispose();
                info = info.WithSize(size.Width, size.Height);
                bitmap = new SKBitmap(info);
                result = codec.GetPixels(info, bitmap.GetPixels());
            }

            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            {
                bitmap.Dispose();
                return null;
            }
        }

        if (codec.Info.AlphaType != SKAlphaType.Opaque)
        {
            bitmap = Flatten(bitmap);
        }

        bitmap = Fit(bitmap, maxEdge);
        return Orient(bitmap, codec.EncodedOrigin);
    }

    private static SKBitmap DecodeWithMagick(string path, int maxEdge, int orientation)
    {
        var data = File.ReadAllBytes(path);
        var extension = Path.GetExtension(path);
        using var image = RawFormats.TryGetValue(extension, out var raw) ? ReadRaw(data, raw, maxEdge, orientation) : ReadOther(data, maxEdge);
        if (image.GetColorProfile() is not null)
        {
            image.TransformColorSpace(ColorProfiles.SRGB);
        }

        if (image.HasAlpha)
        {
            image.BackgroundColor = MagickColors.White;
            image.Alpha(AlphaAction.Remove);
        }

        if (maxEdge > 0 && Math.Max(image.Width, image.Height) > maxEdge)
        {
            image.Resize(new MagickGeometry((uint)maxEdge, (uint)maxEdge) { Greater = true });
        }

        image.Depth = 8;
        var width = (int)image.Width;
        var height = (int)image.Height;
        var pixels = image.ToByteArray(MagickFormat.Rgba);
        if (pixels.Length != width * height * 4)
        {
            throw new InvalidOperationException("ImageMagick gave an unexpected number of pixels");
        }

        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()));
        Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
        return bitmap;
    }

    private static MagickImage ReadOther(byte[] data, int maxEdge)
    {
        var settings = new MagickReadSettings { FrameIndex = 0, FrameCount = 1 };
        var image = new MagickImage(data, settings);
        image.AutoOrient();
        return image;
    }

    /// <summary>
    /// A RAW: the largest JPEG the camera put into the file (turned by the file's orientation) when it is large enough (<see cref="EmbeddedIsEnough"/>), else the
    /// developed sensor data – the preview and the full size develop the sensor data unless the camera put a JPEG of about the sensor's size into the file.
    /// </summary>
    private static MagickImage ReadRaw(byte[] data, MagickFormat format, int maxEdge, int orientation)
    {
        var sensorEdge = IsThumbnail(maxEdge) ? 0 : SensorEdge(data, format);
        var embedded = new MagickReadSettings { Format = format };
        embedded.SetDefines(new ImageMagick.Formats.DngReadDefines { ReadThumbnails = true });
        try
        {
            using var thumbnails = new MagickImageCollection(data, embedded);
            var largest = thumbnails.OrderByDescending(thumbnail => (long)thumbnail.Width * thumbnail.Height).FirstOrDefault();
            if (largest is not null && EmbeddedIsEnough(Math.Max(largest.Width, largest.Height), maxEdge, sensorEdge))
            {
                var picture = (MagickImage)largest.Clone();
                if (picture.Orientation is Orientation.Undefined or Orientation.TopLeft && orientation is >= 2 and <= 8)
                {
                    picture.Orientation = (Orientation)orientation;
                }

                picture.AutoOrient();
                return picture;
            }
        }
        catch (MagickException)
        {
            // no embedded picture LibRaw can give: develop the sensor data
        }

        var developed = new MagickReadSettings { Format = format };
        developed.SetDefines(new ImageMagick.Formats.DngReadDefines { UseCameraWhiteBalance = true, OutputColor = ImageMagick.Formats.DngOutputColor.SRGB });
        var image = new MagickImage(data, developed);
        image.AutoOrient();
        return image;
    }

    /// <summary>
    /// Whether the camera's JPEG in a RAW (its long edge) will do. A thumbnail (<see cref="IsThumbnail"/>) needs as much as it shows (1600 at most, the camera's
    /// colours are worth more than a few pixels). Everything a person edits and exports – the preview of the photo view and the loupe, the full size (0), an
    /// export – comes from one picture per photo, so what is edited is what is exported: the camera's JPEG when it has at least 90 % of the sensor's long edge,
    /// else the developed sensor data (many cameras put only a small JPEG into the file: 1616 pixels into a 6000 pixel RAW); 1600 when the sensor's size is not
    /// known (<paramref name="sensorEdge"/> 0).
    /// </summary>
    internal static bool EmbeddedIsEnough(uint longEdge, int maxEdge, uint sensorEdge) =>
        IsThumbnail(maxEdge) ? longEdge >= Math.Min(maxEdge, 1600)
        : sensorEdge > 0 ? longEdge >= sensorEdge * 0.9
        : longEdge >= 1600;

    /// <summary>A picture smaller than the preview: a thumbnail of the grid (with a crop up to three times its edge), a look's sample.</summary>
    private static bool IsThumbnail(int maxEdge) => maxEdge is > 0 and < ThumbnailCache.PreviewEdge;

    /// <summary>The long edge of a RAW's sensor data (read from its header; 0 when LibRaw cannot tell).</summary>
    private static uint SensorEdge(byte[] data, MagickFormat format)
    {
        try
        {
            var info = new MagickImageInfo(data, new MagickReadSettings { Format = format });
            return Math.Max(info.Width, info.Height);
        }
        catch (MagickException)
        {
            return 0;
        }
    }

    /// <summary>A transparent picture onto white.</summary>
    private static SKBitmap Flatten(SKBitmap bitmap)
    {
        var flat = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()));
        using (var canvas = new SKCanvas(flat))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(bitmap, 0, 0);
        }

        bitmap.Dispose();
        return flat;
    }

    /// <summary>Makes the bitmap at most <paramref name="maxEdge"/> on its long edge (high quality).</summary>
    public static SKBitmap Fit(SKBitmap bitmap, int maxEdge)
    {
        var longEdge = Math.Max(bitmap.Width, bitmap.Height);
        if (maxEdge <= 0 || longEdge <= maxEdge)
        {
            return bitmap;
        }

        var scale = (double)maxEdge / longEdge;
        var width = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
        var height = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
        var resized = bitmap.Resize(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()), SKFilterQuality.High);
        if (resized is null)
        {
            return bitmap;
        }

        bitmap.Dispose();
        return resized;
    }

    /// <summary>Turns the bitmap upright by the EXIF orientation the decoder reported.</summary>
    private static SKBitmap Orient(SKBitmap bitmap, SKEncodedOrigin origin)
    {
        if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default)
        {
            return bitmap;
        }

        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var width = swap ? bitmap.Height : bitmap.Width;
        var height = swap ? bitmap.Width : bitmap.Height;
        var turned = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()));
        using (var canvas = new SKCanvas(turned))
        {
            switch (origin)
            {
                case SKEncodedOrigin.TopRight:
                    canvas.Translate(width, 0);
                    canvas.Scale(-1, 1);
                    break;
                case SKEncodedOrigin.BottomRight:
                    canvas.Translate(width, height);
                    canvas.RotateDegrees(180);
                    break;
                case SKEncodedOrigin.BottomLeft:
                    canvas.Translate(0, height);
                    canvas.Scale(1, -1);
                    break;
                case SKEncodedOrigin.LeftTop:
                    canvas.Scale(-1, 1);
                    canvas.RotateDegrees(90);
                    break;
                case SKEncodedOrigin.RightTop:
                    canvas.Translate(width, 0);
                    canvas.RotateDegrees(90);
                    break;
                case SKEncodedOrigin.RightBottom:
                    canvas.Translate(width, height);
                    canvas.Scale(1, -1);
                    canvas.RotateDegrees(90);
                    break;
                case SKEncodedOrigin.LeftBottom:
                    canvas.Translate(0, height);
                    canvas.RotateDegrees(270);
                    break;
            }

            canvas.DrawBitmap(bitmap, 0, 0);
        }

        bitmap.Dispose();
        return turned;
    }
}

/// <summary>A photo could not be read (broken, an unknown format, the share is away).</summary>
public sealed class ImageDecodeException(string message, Exception? inner = null) : Exception(message, inner);

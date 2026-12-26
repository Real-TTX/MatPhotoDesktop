using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using ImageMagick;
using SkiaSharp;
using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Imaging;

/// <summary>
/// The facts of a photo – when, with which camera, where – as an EXIF block, and that block in a picture another program made of the photo: into the bytes of the JPEG or
/// PNG, never encoded again. The block is written by managed code (<see cref="ExifProfile"/>); only reading it out of a RAW, HEIC or TIFF needs ImageMagick –
/// without it (an Intel Mac) it is made of what the index knows.
/// </summary>
public static class PhotoFacts
{
    /// <summary>What another picture of the photo takes over: the moment, the camera and its settings, who made it, and (below) every GPS tag.</summary>
    private static readonly HashSet<ExifTag> Kept =
    [
        ExifTag.Make, ExifTag.Model, ExifTag.LensMake, ExifTag.LensModel, ExifTag.LensInfo, ExifTag.Artist, ExifTag.Copyright,
        ExifTag.DateTime, ExifTag.DateTimeOriginal, ExifTag.DateTimeDigitized, ExifTag.OffsetTime, ExifTag.OffsetTimeOriginal, ExifTag.OffsetTimeDigitized,
        ExifTag.SubsecTime, ExifTag.SubsecTimeOriginal, ExifTag.SubsecTimeDigitized,
        ExifTag.ExposureTime, ExifTag.FNumber, ExifTag.ISOSpeedRatings, ExifTag.FocalLength, ExifTag.FocalLengthIn35mmFilm, ExifTag.ExposureProgram, ExifTag.ExposureBiasValue,
        ExifTag.MaxApertureValue, ExifTag.MeteringMode, ExifTag.Flash, ExifTag.WhiteBalance, ExifTag.SceneCaptureType,
    ];

    /// <summary>
    /// The block of a photo for a copy of it: the tags above out of <paramref name="original"/>, what the file does not say from the index (a date it only has in its
    /// name too – but none for an undated photo); upright, without the small preview. Null when nothing is known.
    /// </summary>
    public static byte[]? Read(string original, PhotoRecord photo)
    {
        try
        {
            var exif = ReadProfile(original) ?? new ExifProfile();
            foreach (var tag in exif.Values.Select(value => value.Tag).ToList())
            {
                if (!Kept.Contains(tag) && tag.ToString()?.StartsWith("GPS", StringComparison.Ordinal) != true)
                {
                    exif.RemoveValue(tag);
                }
            }

            if (exif.GetValue(ExifTag.DateTimeOriginal) is null && !photo.Traits.HasFlag(PhotoTraits.Undated))
            {
                exif.SetValue(ExifTag.DateTimeOriginal, photo.TakenDate.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture));
            }

            Add(exif, ExifTag.Make, photo.CameraMake);
            Add(exif, ExifTag.Model, photo.CameraModel);
            Add(exif, ExifTag.LensModel, photo.LensModel);
            Add(exif, ExifTag.FNumber, photo.FNumber);
            Add(exif, ExifTag.ExposureTime, photo.ExposureTime);
            Add(exif, ExifTag.FocalLength, photo.FocalLength);
            if (exif.GetValue(ExifTag.ISOSpeedRatings) is null && photo.Iso is > 0 and <= ushort.MaxValue)
            {
                exif.SetValue(ExifTag.ISOSpeedRatings, [(ushort)photo.Iso]);
            }

            if (exif.GetValue(ExifTag.GPSLatitude) is null && photo is { Latitude: { } latitude, Longitude: { } longitude })
            {
                StillMetadata.SetPlace(exif, latitude, longitude);
            }

            return exif.Values.Any() ? exif.ToByteArray() : null;
        }
        catch (Exception exception) when (exception is MagickException or TypeInitializationException or DllNotFoundException or ArgumentException or OverflowException)
        {
            Log.Warning($"EXIF of {photo.FileName}: {exception.Message}");
            return null;
        }
    }

    /// <summary>
    /// The picture (JPEG or PNG) with the facts in place of what its program wrote about it; its size stands in them, as the readers of a photo look there first.
    /// The pixels stay as they are.
    /// </summary>
    public static byte[] Put(byte[] picture, byte[]? facts, int width, int height)
    {
        byte[]? block;
        try
        {
            var exif = facts is null ? new ExifProfile() : new ExifProfile(facts);
            exif.SetValue(ExifTag.Orientation, (ushort)1);
            exif.SetValue(ExifTag.PixelXDimension, (Number)width);
            exif.SetValue(ExifTag.PixelYDimension, (Number)height);
            exif.SetValue(ExifTag.Software, $"{AppInfo.ProductName} {AppInfo.Version}");
            block = exif.ToByteArray();
        }
        catch (Exception exception) when (exception is MagickException or TypeInitializationException or DllNotFoundException)
        {
            Log.Warning($"A copy without EXIF: {exception.Message}");
            return picture;
        }

        if (block is null)
        {
            return picture;
        }

        return IsPng(picture) ? PutIntoPng(picture, block) : Business.ExportService.InsertExif(WithoutMetadata(picture), block) ?? picture;
    }

    /// <summary>The ending and the size of a finished picture – told by its bytes, not by its name; null when it is neither a JPEG nor a PNG that can be read.</summary>
    public static (string Extension, int Width, int Height)? Look(byte[] picture)
    {
        using var data = SKData.CreateCopy(picture);
        using var codec = SKCodec.Create(data);
        return codec?.EncodedFormat switch
        {
            SKEncodedImageFormat.Jpeg => (".jpg", codec.Info.Width, codec.Info.Height),
            SKEncodedImageFormat.Png => (".png", codec.Info.Width, codec.Info.Height),
            _ => null,
        };
    }

    /// <summary>
    /// The ending of a photo file another program can take as it is – a JPEG or PNG that lies upright in its file, in sRGB –; null when the photo has to be rendered first.
    /// </summary>
    public static string? EndingAsItIs(string path)
    {
        using var codec = SKCodec.Create(path);
        if (codec is null || codec.EncodedOrigin != SKEncodedOrigin.TopLeft || codec.Info.ColorSpace is { IsSrgb: false })
        {
            return null;
        }

        return codec.EncodedFormat switch { SKEncodedImageFormat.Jpeg => ".jpg", SKEncodedImageFormat.Png => ".png", _ => null };
    }

    /// <summary>A RAW or a file that keeps every pixel as it was (a lossless WebP too): what is made of it must not lose anything either.</summary>
    public static bool IsLossless(string path, bool isRaw)
    {
        if (isRaw)
        {
            return true;
        }

        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".png" or ".bmp" or ".gif" or ".tif" or ".tiff":
                return true;
            case ".webp":
                // RIFF, size, WEBP, then the first chunk; an extended file names its picture further on
                var start = new byte[4096];
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var length = stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
                    return start.AsSpan(0, length).IndexOf("VP8L"u8) >= 0;
                }

            default:
                return false;
        }
    }

    private static ExifProfile? ReadProfile(string original)
    {
        if (ExifOfJpeg(original) is { } block)
        {
            return new ExifProfile(block);
        }

        if (!MagickSupport.IsAvailable)
        {
            return null;
        }

        try
        {
            using var source = new MagickImage();
            source.Ping(original);
            return source.GetExifProfile() is ExifProfile profile ? profile : null;
        }
        catch (MagickException)
        {
            return null;
        }
    }

    private static void Add(ExifProfile exif, ExifTag<string> tag, string? value)
    {
        if (exif.GetValue(tag) is null && !string.IsNullOrWhiteSpace(value))
        {
            exif.SetValue(tag, value);
        }
    }

    private static void Add(ExifProfile exif, ExifTag<Rational> tag, double? value)
    {
        if (exif.GetValue(tag) is null && value is > 0)
        {
            exif.SetValue(tag, new Rational(value.Value));
        }
    }

    // ---- JPEG ------------------------------------------------------------------------------------------------------

    /// <summary>The EXIF segment of a JPEG file; null when it is no JPEG or has none.</summary>
    private static byte[]? ExifOfJpeg(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var head = new byte[4];
        if (stream.ReadAtLeast(head.AsSpan(0, 2), 2, throwOnEndOfStream: false) < 2 || head[0] != 0xFF || head[1] != 0xD8)
        {
            return null;
        }

        while (stream.ReadAtLeast(head, 4, throwOnEndOfStream: false) == 4 && head[0] == 0xFF && head[1] is >= 0xE0 and <= 0xEF or 0xFE or 0xDB or 0xC4)
        {
            var length = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(2)) - 2;
            if (length < 0)
            {
                return null;
            }

            if (head[1] != 0xE1)
            {
                stream.Seek(length, SeekOrigin.Current);
                continue;
            }

            var segment = new byte[length];
            if (stream.ReadAtLeast(segment, length, throwOnEndOfStream: false) < length)
            {
                return null;
            }

            if (segment.AsSpan().StartsWith("Exif\0\0"u8))
            {
                return segment;
            }
        }

        return null;
    }

    /// <summary>A JPEG without the EXIF and XMP its program wrote (APP1): the copy has its own. Everything else – the colour profile, the picture – stays byte for byte.</summary>
    private static byte[] WithoutMetadata(byte[] jpeg)
    {
        using var output = new MemoryStream(jpeg.Length);
        output.Write(jpeg, 0, 2);
        var position = 2;
        while (position + 4 <= jpeg.Length && jpeg[position] == 0xFF && jpeg[position + 1] is not (0xDA or 0xD9 or 0xFF or 0x00))
        {
            var length = 2 + BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(position + 2));
            if (length < 4 || position + length > jpeg.Length)
            {
                break;
            }

            var content = jpeg.AsSpan(position + 4, length - 4);
            if (jpeg[position + 1] != 0xE1 || !(content.StartsWith("Exif\0"u8) || content.StartsWith("http://ns.adobe.com/x"u8)))
            {
                output.Write(jpeg, position, length);
            }

            position += length;
        }

        output.Write(jpeg, position, jpeg.Length - position);
        return output.ToArray();
    }

    // ---- PNG -------------------------------------------------------------------------------------------------------

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static bool IsPng(byte[] picture) => picture.AsSpan().StartsWith(PngSignature);

    /// <summary>The PNG with the block in its <c>eXIf</c> chunk (after the header), without the EXIF and XMP its program wrote.</summary>
    private static byte[] PutIntoPng(byte[] png, byte[] exif)
    {
        var header = "Exif\0\0"u8;
        var block = exif.AsSpan().StartsWith(header) ? exif.AsSpan(header.Length) : exif;
        using var output = new MemoryStream(png.Length + block.Length + 12);
        output.Write(png, 0, PngSignature.Length);
        var position = PngSignature.Length;
        while (position + 12 <= png.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(position));
            if (length > png.Length - position - 12)
            {
                break;
            }

            var whole = (int)length + 12;
            var type = png.AsSpan(position + 4, 4);
            var content = png.AsSpan(position + 8, (int)length);
            if (!IsMetadata(type, content))
            {
                output.Write(png, position, whole);
            }

            if (type.SequenceEqual("IHDR"u8))
            {
                WriteChunk(output, "eXIf"u8, block);
            }

            position += whole;
        }

        output.Write(png, position, png.Length - position);
        return output.ToArray();
    }

    /// <summary>EXIF or XMP – also as the text chunks ImageMagick writes them in.</summary>
    private static bool IsMetadata(ReadOnlySpan<byte> type, ReadOnlySpan<byte> content) =>
        type.SequenceEqual("eXIf"u8)
        || ((type.SequenceEqual("iTXt"u8) || type.SequenceEqual("zTXt"u8) || type.SequenceEqual("tEXt"u8))
            && (content.StartsWith("XML:com.adobe.xmp"u8) || content.StartsWith("Raw profile type"u8)));

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> content)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, content.Length);
        output.Write(number);
        output.Write(type);
        output.Write(content);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~Crc(content, Crc(type, uint.MaxValue)));
        output.Write(number);
    }

    private static uint Crc(ReadOnlySpan<byte> bytes, uint crc)
    {
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
        }

        return crc;
    }
}

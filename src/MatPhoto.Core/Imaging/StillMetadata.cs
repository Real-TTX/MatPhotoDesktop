using System.Globalization;
using ImageMagick;
using MatPhoto.Core.Business;
using MatPhoto.Core.Infrastructure;

namespace MatPhoto.Core.Imaging;

/// <summary>
/// The EXIF of a still taken from a video: when (the video's date plus the time of the frame) and where (the video's place), so the still sorts and maps
/// with the video. Needs ImageMagick for the EXIF block; without it (an Intel Mac) the still keeps only the time of its file.
/// </summary>
public static class StillMetadata
{
    public static byte[] WithDateAndPlace(byte[] jpeg, DateTime taken, double? latitude, double? longitude)
    {
        if (!MagickSupport.IsAvailable)
        {
            return jpeg;
        }

        try
        {
            var exif = new ExifProfile();
            var date = taken.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture);
            exif.SetValue(ExifTag.DateTimeOriginal, date);
            exif.SetValue(ExifTag.DateTimeDigitized, date);
            exif.SetValue(ExifTag.DateTime, date);
            exif.SetValue(ExifTag.Software, $"{AppInfo.ProductName} {AppInfo.Version}");
            if (latitude is { } lat && longitude is { } lon)
            {
                SetPlace(exif, lat, lon);
            }

            return ExportService.InsertExif(jpeg, exif.ToByteArray()) ?? jpeg;
        }
        catch (MagickException exception)
        {
            Log.Warning($"Still: no EXIF ({exception.Message})");
            return jpeg;
        }
    }

    internal static void SetPlace(ExifProfile exif, double latitude, double longitude)
    {
        exif.SetValue(ExifTag.GPSLatitudeRef, latitude < 0 ? "S" : "N");
        exif.SetValue(ExifTag.GPSLatitude, Degrees(Math.Abs(latitude)));
        exif.SetValue(ExifTag.GPSLongitudeRef, longitude < 0 ? "W" : "E");
        exif.SetValue(ExifTag.GPSLongitude, Degrees(Math.Abs(longitude)));
    }

    private static Rational[] Degrees(double value)
    {
        var degrees = Math.Floor(value);
        var minutes = Math.Floor((value - degrees) * 60);
        var seconds = (value - degrees - minutes / 60) * 3600;
        return [new Rational((uint)degrees, 1), new Rational((uint)minutes, 1), new Rational((uint)Math.Round(seconds * 1000), 1000)];
    }
}

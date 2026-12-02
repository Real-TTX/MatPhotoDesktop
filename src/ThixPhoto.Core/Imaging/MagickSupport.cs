using System.Runtime.InteropServices;
using ImageMagick;
using ThixPhoto.Core.Infrastructure;

namespace ThixPhoto.Core.Imaging;

/// <summary>
/// Whether ImageMagick (HEIC, TIFF, AVIF, JPEG XL, RAW through LibRaw, EXIF in exports) runs on this computer. Magick.NET ships its native library for
/// Windows (x64, arm64) and Apple Silicon, not for Intel Macs: there ThixPhoto reads what SkiaSharp reads (JPEG, PNG, WebP, GIF, BMP) and says so for the rest
/// instead of failing at start.
/// </summary>
public static class MagickSupport
{
    private static readonly Lazy<bool> Available = new(Probe);

    public static bool IsAvailable => Available.Value;

    private static bool Probe()
    {
        try
        {
            // a broken or hostile file must not take the memory of the computer
            ResourceLimits.Memory = 2048UL * 1024 * 1024;
            ResourceLimits.Width = 80000;
            ResourceLimits.Height = 80000;
            return true;
        }
        catch (Exception exception) when (exception is TypeInitializationException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            Log.Warning($"ImageMagick is not available on {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture}): {exception.GetBaseException().Message}");
            return false;
        }
    }
}

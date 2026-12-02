using ThixPhoto.Core.Imaging;

namespace ThixPhoto.Tests;

/// <summary>
/// A test that needs ImageMagick (EXIF written into the sample photos, metadata copied into an export): skipped where Magick.NET has no native library
/// (Intel Macs, the macOS runner of CI); Windows runs it.
/// </summary>
public sealed class MagickFactAttribute : FactAttribute
{
    public MagickFactAttribute()
    {
        if (!MagickSupport.IsAvailable)
        {
            Skip = "ImageMagick has no native library on this computer (Intel Mac)";
        }
    }
}

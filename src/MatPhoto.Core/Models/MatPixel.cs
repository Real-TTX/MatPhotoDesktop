namespace MatPhoto.Core.Models;

/// <summary>Whether MatPixel can take a photo on this computer.</summary>
public enum MatPixelState
{
    Ready = 0,

    /// <summary>MatPixel is not installed.</summary>
    Missing = 1,

    /// <summary>The installed MatPixel is older than the first one that takes orders.</summary>
    TooOld = 2,
}

/// <summary>
/// A picture saved in MatPixel that lies in the library now: <see cref="PhotoId"/> its photo in the index of <see cref="Library"/>, <see cref="OriginalId"/> the photo it was
/// made from (null: it is gone), <see cref="Place"/> its album as a person reads it; <see cref="IsNew"/> false when it took the place of the copy made before.
/// </summary>
public sealed record MatPixelCopy(Guid Library, long PhotoId, long? OriginalId, string AlbumPath, string Place, string FileName, bool IsNew);

using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Controls;

/// <summary>
/// The pictures of the photos on the screen: thumbnails for the grid and the filmstrip (decoded once, the last few hundred kept in memory) and the conversion of a developed
/// picture of the business layer into a bitmap of Avalonia.
/// </summary>
internal static class PhotoImages
{
    private const int MaxThumbnails = 800;

    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, Bitmap Bitmap)>> Index = [];
    private static readonly LinkedList<(string Key, Bitmap Bitmap)> Recent = new();

    /// <summary>The thumbnail when it is in memory already (no flicker while scrolling back).</summary>
    public static Bitmap? Cached(PhotoRecord photo)
    {
        lock (Gate)
        {
            if (Index.TryGetValue(KeyOf(photo), out var node))
            {
                Recent.Remove(node);
                Recent.AddFirst(node);
                return node.Value.Bitmap;
            }
        }

        return null;
    }

    /// <summary>The thumbnail of a photo (null: a video without a picture, a file that cannot be read).</summary>
    public static async Task<Bitmap?> ThumbnailAsync(PhotoRecord photo, CancellationToken cancellationToken)
    {
        if (Cached(photo) is { } cached)
        {
            return cached;
        }

        PhotoPicture? picture;
        try
        {
            picture = await ThumbnailService.GetThumbnailPictureAsync(photo, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BusinessException or Core.Platform.StorageException
                                              or ObjectDisposedException or InvalidOperationException) // the library was closed meanwhile
        {
            Log.Warning($"Thumbnail of {photo.Path}: {exception.Message}");
            return null;
        }

        if (picture is null || cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        var bitmap = await Task.Run(() => Decode(picture.Jpeg), cancellationToken);
        if (bitmap is null || picture.IsStandIn)
        {
            // a stand-in of the server (undeveloped, it could not develop the photo now) is shown but not kept: the next time asks for it again
            return bitmap;
        }

        lock (Gate)
        {
            var key = KeyOf(photo);
            if (Index.TryGetValue(key, out var existing))
            {
                return existing.Value.Bitmap;
            }

            Index[key] = Recent.AddFirst((key, bitmap));
            while (Recent.Count > MaxThumbnails)
            {
                // not disposed: it may still be on the screen; the garbage collector frees it
                Index.Remove(Recent.Last!.Value.Key);
                Recent.RemoveLast();
            }
        }

        return bitmap;
    }

    /// <summary>The developed preview of a photo for the loupe (null: it cannot be read).</summary>
    public static async Task<Bitmap?> PreviewAsync(PhotoRecord photo, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await ThumbnailService.GetPreviewAsync(photo, cancellationToken);
            return bytes is null ? null : await Task.Run(() => Decode(bytes), cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BusinessException or Core.Platform.StorageException
                                              or ObjectDisposedException or InvalidOperationException) // the library was closed meanwhile
        {
            Log.Warning($"Preview of {photo.Path}: {exception.Message}");
            return null;
        }
    }

    /// <summary>A picture of Skia (RGBA, premultiplied) as a bitmap of Avalonia.</summary>
    public static unsafe WriteableBitmap ToBitmap(SKBitmap source)
    {
        var bitmap = new WriteableBitmap(new PixelSize(source.Width, source.Height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Premul);
        using var buffer = bitmap.Lock();
        var sourceRow = source.RowBytes;
        var targetRow = buffer.RowBytes;
        var pixels = (byte*)source.GetPixels();
        var target = (byte*)buffer.Address;
        var length = Math.Min(sourceRow, targetRow);
        for (var y = 0; y < source.Height; y++)
        {
            Buffer.MemoryCopy(pixels + (long)y * sourceRow, target + (long)y * targetRow, targetRow, length);
        }

        return bitmap;
    }

    /// <summary>Forgets every thumbnail (another library).</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            Index.Clear();
            Recent.Clear();
        }
    }

    // a MatPhoto library: also the version of the server's pictures (it renders again after an engine change; a mark keeps them)
    private static string KeyOf(PhotoRecord photo) => $"{photo.Id}|{photo.Path}|{photo.Modified.ToUnixTimeMilliseconds()}|{photo.EditStamp}|{photo.PictureVersion}";

    internal static Bitmap? Decode(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            return new Bitmap(stream);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NullReferenceException)
        {
            Log.Warning($"A picture could not be decoded: {exception.Message}");
            return null;
        }
    }
}

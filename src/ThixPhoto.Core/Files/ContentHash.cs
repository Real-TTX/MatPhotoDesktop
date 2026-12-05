using System.Security.Cryptography;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Files;

/// <summary>
/// The fingerprint of a file's content (SHA-256, 64 lowercase hex digits) that tells two copies of one photo apart from two photos, whatever their names: the
/// import's duplicate check. The same rule as MatPhoto's indexer (<c>MediaIndexer</c>), so a hash MatPhoto answers (<c>contentHash</c>) compares with one
/// ThixPhoto made: a photo is hashed whole; a video up to <see cref="FullVideoBytes"/> whole, a larger one by its size (8 bytes, little endian), its first and its
/// last <see cref="SampleBytes"/> – the start and the end of a video tell it apart, and reading gigabytes for that would make a card slow to read.
/// </summary>
public static class ContentHash
{
    /// <summary>A video up to this size is hashed whole.</summary>
    public const long FullVideoBytes = 64L * 1024 * 1024;

    /// <summary>Of a larger video: this much of its start and of its end.</summary>
    public const int SampleBytes = 4 * 1024 * 1024;

    /// <summary>The hash of a file of this kind (an <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it cannot be read).</summary>
    public static string Of(string file, MediaKind kind)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1024 * 1024, FileOptions.SequentialScan);
        return Of(stream, kind);
    }

    /// <summary>The hash of the content of a stream that can seek (read from its start).</summary>
    public static string Of(Stream stream, MediaKind kind)
    {
        var size = stream.Length;
        stream.Position = 0;
        if (kind == MediaKind.Photo || size <= FullVideoBytes)
        {
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(BitConverter.GetBytes(size));
        var buffer = new byte[SampleBytes];
        var read = stream.ReadAtLeast(buffer, SampleBytes, throwOnEndOfStream: false);
        hash.AppendData(buffer, 0, read);
        stream.Seek(Math.Max(0, size - SampleBytes), SeekOrigin.Begin);
        read = stream.ReadAtLeast(buffer, SampleBytes, throwOnEndOfStream: false);
        hash.AppendData(buffer, 0, read);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>Whether a text is such a hash (MatPhoto answers an empty one when it has none).</summary>
    public static bool IsHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
}

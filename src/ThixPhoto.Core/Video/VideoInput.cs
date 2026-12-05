using System.Diagnostics;
using FFmpeg.AutoGen;

namespace ThixPhoto.Core.Video;

/// <summary>A video the engine cannot read (broken, cut off, unknown codec) or a read that was stopped (deadline, cancel).</summary>
public sealed class VideoDecodeException(string message, bool isStopped = false) : Exception(message)
{
    /// <summary>The read was stopped (deadline, cancel, a watchdog): it says nothing about the file.</summary>
    public bool IsStopped { get; } = isStopped;
}

/// <summary>A stream whose reads wait (a server): it asks <see cref="StopWhen"/> while it waits and ends the read when it says so.</summary>
public interface IStoppableStream
{
    Func<bool>? StopWhen { get; set; }
}

/// <summary>
/// Where the engine reads a video from: a file (opened by .NET with <see cref="FileShare.ReadWrite"/> | <see cref="FileShare.Delete"/>, so a video shown or
/// paused never stops an album move, the trash or another computer – FFmpeg's own file protocol opens without FILE_SHARE_DELETE on Windows) or any seekable
/// stream (later: MatPhoto's originals over HTTP ranges). FFmpeg reads it through a custom AVIOContext whose callbacks stay in fields while it lives.
/// A read stops with <see cref="Deadline"/> (the background's 20 s per file) and with <see cref="Cancellation"/>: both are checked in every read and by FFmpeg's
/// interrupt callback. One reader at a time.
/// </summary>
public sealed unsafe class VideoInput : IDisposable
{
    private const int BufferSize = 256 * 1024;

    private readonly Stream _stream;
    private readonly bool _ownsStream;
    private readonly avio_alloc_context_read_packet _read;
    private readonly avio_alloc_context_seek _seek;
    private readonly AVIOInterruptCB_callback _interrupt;
    private AVIOContext* _context;
    private long _deadline = long.MaxValue;
    private bool _disposed;

    private VideoInput(Stream stream, string name, bool ownsStream)
    {
        _stream = stream;
        _ownsStream = ownsStream;
        Name = name;
        _read = Read;
        _seek = Seek;
        _interrupt = _ => IsStopped ? 1 : 0;
    }

    /// <summary>The file name (for messages and the log).</summary>
    public string Name { get; }

    /// <summary>Stops reading once it is passed (null: never).</summary>
    public TimeSpan? Deadline
    {
        set => _deadline = value is { } span ? Stopwatch.GetTimestamp() + (long)(span.TotalSeconds * Stopwatch.Frequency) : long.MaxValue;
    }

    public CancellationToken Cancellation { get; set; }

    /// <summary>Reading was stopped by the deadline or the cancellation (or <see cref="Abandon"/>).</summary>
    public bool IsStopped => _disposed || Cancellation.IsCancellationRequested || Stopwatch.GetTimestamp() > _deadline;

    /// <summary>What went wrong in the last read of the stream (an IOException of a share that went away).</summary>
    public Exception? ReadError { get; private set; }

    /// <summary>A file of a library: read through .NET, never blocking a move or a delete by another program.</summary>
    public static VideoInput FromFile(string path)
    {
        var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.ReadWrite | FileShare.Delete,
            BufferSize = 0,
            Options = FileOptions.RandomAccess,
        });
        return new VideoInput(stream, Path.GetFileName(path), ownsStream: true);
    }

    /// <summary>A seekable stream (it is disposed with the input); one that waits for a server stops with the input's cancel and deadline (<see cref="IStoppableStream"/>).</summary>
    public static VideoInput FromStream(Stream stream, string name)
    {
        if (!stream.CanSeek || !stream.CanRead)
        {
            throw new ArgumentException("The engine needs a readable, seekable stream.", nameof(stream));
        }

        var input = new VideoInput(stream, name, ownsStream: true);
        if (stream is IStoppableStream stoppable)
        {
            stoppable.StopWhen = () => input.IsStopped;
        }

        return input;
    }

    /// <summary>Makes every further read fail at once (a watchdog gave up on the thread reading it).</summary>
    public void Abandon() => _deadline = long.MinValue;

    /// <summary>The I/O context of a format context (one at a time; <see cref="CloseContext"/> frees it).</summary>
    internal AVIOContext* OpenContext()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_context is not null)
        {
            throw new InvalidOperationException("The video input is being read already.");
        }

        _stream.Position = 0;
        ReadError = null;
        var buffer = (byte*)ffmpeg.av_malloc(BufferSize);
        _context = ffmpeg.avio_alloc_context(buffer, BufferSize, 0, null, _read, null, _seek);
        if (_context is null)
        {
            ffmpeg.av_free(buffer);
            throw new OutOfMemoryException("avio_alloc_context");
        }

        return _context;
    }

    /// <summary>The interrupt callback for the format context.</summary>
    internal AVIOInterruptCB InterruptCallback => new() { callback = _interrupt, opaque = null };

    internal void CloseContext()
    {
        if (_context is null)
        {
            return;
        }

        var context = _context;
        _context = null;
        ffmpeg.av_freep(&context->buffer);
        ffmpeg.avio_context_free(&context);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        CloseContext();
        _disposed = true;
        if (_ownsStream)
        {
            _stream.Dispose();
        }
    }

    private int Read(void* opaque, byte* buffer, int size)
    {
        if (IsStopped)
        {
            return ffmpeg.AVERROR_EXIT;
        }

        try
        {
            var read = _stream.Read(new Span<byte>(buffer, size));
            return read == 0 ? ffmpeg.AVERROR_EOF : read;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ObjectDisposedException or NotSupportedException)
        {
            // nothing may go back into FFmpeg: the error is told by the reader
            ReadError = exception;
            return -5; // AVERROR(EIO)
        }
    }

    private long Seek(void* opaque, long offset, int whence)
    {
        try
        {
            if ((whence & ffmpeg.AVSEEK_SIZE) != 0)
            {
                return _stream.Length;
            }

            var origin = (whence & ~ffmpeg.AVSEEK_FORCE) switch
            {
                0 => SeekOrigin.Begin,
                1 => SeekOrigin.Current,
                2 => SeekOrigin.End,
                _ => (SeekOrigin?)null,
            };
            return origin is { } from ? _stream.Seek(offset, from) : -22;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ObjectDisposedException or NotSupportedException
                                              or ArgumentException)
        {
            ReadError = exception;
            return -5;
        }
    }
}

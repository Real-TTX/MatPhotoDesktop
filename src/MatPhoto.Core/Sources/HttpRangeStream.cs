using System.Net;
using System.Net.Http.Headers;
using MatPhoto.Core.Models;
using MatPhoto.Core.Platform;

namespace MatPhoto.Core.Sources;

/// <summary>
/// A file on a server read as a seekable stream through HTTP ranges (MatPhoto's originals above 64 MB, for the video engine): ONE open response of
/// <c>bytes=N-</c> serves the reads one after the other, a seek forward of up to 256 KB reads on in it, any other seek closes it and the next read opens a
/// new one. A read that gets no bytes for <see cref="MatPhotoClient.IdleTimeout"/> fails. The token goes in the client's header, never in the address.
/// Every error comes out as an <see cref="IOException"/> (the engine's read callback tells it, nothing goes back into FFmpeg) – a lost sign-in with a
/// <see cref="StorageException"/> of <see cref="StorageErrorKind.Authentication"/> inside. Synchronous reads on the engine's thread; one reader at a time.
/// </summary>
public sealed class HttpRangeStream : Stream, Video.IStoppableStream
{
    /// <summary>A seek forward up to this reads on in the open response instead of opening a new one.</summary>
    private const int SkipLimit = 256 * 1024;

    private readonly HttpClient _client;
    private readonly Uri _address;
    private readonly CancellationTokenSource _disposed = new();
    private HttpResponseMessage? _response;
    private Stream? _body;
    private long _bodyPosition;
    private long _position;

    private HttpRangeStream(HttpClient client, Uri address, long length)
    {
        _client = client;
        _address = address;
        Length = length;
    }

    /// <summary>How many responses it opened (the first one and one per seek it could not read on).</summary>
    public int Opened { get; private set; }

    /// <summary>
    /// Asked about every 100 ms while a request waits: true ends it at once (the engine's input: its cancel, its deadline, a watchdog that gave up on it).
    /// </summary>
    public Func<bool>? StopWhen { get; set; }

    /// <summary>Asks the server for the length of the file (<c>HEAD</c>, waited for the idle timeout at most) and opens nothing yet.</summary>
    public static async Task<HttpRangeStream> OpenAsync(HttpClient client, Uri address, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, address);
        using var response = await MatPhotoClient.SendWithinIdleAsync(client, request, cancellationToken);
        {
            await MatPhotoClient.EnsureSuccessAsync(response, cancellationToken);
            var length = response.Content.Headers.ContentLength
                ?? throw new StorageException(StorageErrorKind.Unknown, T("MatPhoto sagt die Größe des Videos nicht.", "MatPhoto does not tell the size of the video."));
            return new HttpRangeStream(client, address, length);
        }
    }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length { get; }

    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed.IsCancellationRequested, this);
        if (buffer.Length == 0 || _position >= Length)
        {
            return 0;
        }

        var wanted = (int)Math.Min(buffer.Length, Length - _position);
        var rented = System.Buffers.ArrayPool<byte>.Shared.Rent(wanted);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var body = BodyAt(_position);
                var read = ReadBody(body, rented, wanted);
                if (read > 0)
                {
                    rented.AsSpan(0, read).CopyTo(buffer);
                    _position += read;
                    _bodyPosition = _position;
                    return read;
                }

                // the response ended before the file: once more from here, then it is an error
                CloseResponse();
                if (attempt > 0)
                {
                    throw new IOException(F("MatPhoto hat das Video bei Byte {0} von {1} abgebrochen.", "MatPhoto stopped the video at byte {0} of {1}.", _position, Length));
                }
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_disposed.IsCancellationRequested, this);
        var position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        ArgumentOutOfRangeException.ThrowIfNegative(position, nameof(offset));
        _position = position;
        return position;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed.IsCancellationRequested)
        {
            // a read waiting for the server ends now
            _disposed.Cancel();
            CloseResponse();
        }

        base.Dispose(disposing);
    }

    /// <summary>The open response at <paramref name="position"/>: the one there, read on up to 256 KB, or a new one.</summary>
    private Stream BodyAt(long position)
    {
        if (_body is not null && position > _bodyPosition && position - _bodyPosition <= SkipLimit)
        {
            var skip = new byte[(int)(position - _bodyPosition)];
            var skipped = 0;
            while (skipped < skip.Length)
            {
                var read = ReadBody(_body, skip, skip.Length - skipped);
                if (read == 0)
                {
                    break;
                }

                skipped += read;
            }

            _bodyPosition += skipped;
        }

        if (_body is null || _bodyPosition != position)
        {
            Open(position);
        }

        return _body!;
    }

    private void Open(long position)
    {
        CloseResponse();
        using var request = new HttpRequestMessage(HttpMethod.Get, _address);
        request.Headers.Range = new RangeHeaderValue(position, null);
        HttpResponseMessage response;
        try
        {
            // SendAsync waited for here: HttpClient.Send needs a handler that sends synchronously, and this is the engine's own thread
            response = Wait(token => _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token));
        }
        catch (HttpRequestException ex)
        {
            throw new IOException(F("MatPhoto ist nicht erreichbar ({0}).", "MatPhoto cannot be reached ({0}).", ex.Message), new StorageException(StorageErrorKind.Unreachable, ex.Message, ex));
        }

        try
        {
            if (response.StatusCode == HttpStatusCode.OK && position > 0)
            {
                throw new IOException(T("MatPhoto liefert keine Teile der Datei (Range).", "MatPhoto does not deliver parts of the file (Range)."));
            }

            if (response.StatusCode != HttpStatusCode.PartialContent && response.StatusCode != HttpStatusCode.OK)
            {
                try
                {
                    Wait(async token =>
                    {
                        await MatPhotoClient.EnsureSuccessAsync(response, token);
                        return 0;
                    });
                }
                catch (StorageException ex)
                {
                    throw new IOException(ex.Message, ex);
                }
                catch (BusinessException ex)
                {
                    throw new IOException(ex.Message, ex);
                }

                throw new IOException(F("MatPhoto antwortet {0}.", "MatPhoto answers {0}.", (int)response.StatusCode));
            }

            if (response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange?.From is { } from && from != position)
            {
                throw new IOException(F("MatPhoto schickt ab Byte {0} statt {1}.", "MatPhoto sends from byte {0} instead of {1}.", from, position));
            }

            _body = Wait(token => response.Content.ReadAsStreamAsync(token));
            _response = response;
            _bodyPosition = position;
            Opened++;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>Reads what the response has, waiting at most the idle timeout.</summary>
    private int ReadBody(Stream body, byte[] buffer, int count)
    {
        try
        {
            return Wait(token => body.ReadAsync(buffer.AsMemory(0, count), token).AsTask());
        }
        catch (HttpRequestException ex)
        {
            throw new IOException(F("MatPhoto hat die Verbindung verloren ({0}).", "MatPhoto lost the connection ({0}).", ex.Message), ex);
        }
    }

    /// <summary>
    /// Waits for a request of this stream: the idle timeout, the stream's end and <see cref="StopWhen"/> (the engine's cancel and deadline) stop it, each as an
    /// <see cref="IOException"/>.
    /// </summary>
    private T Wait<T>(Func<CancellationToken, Task<T>> work)
    {
        var stopped = false;
        if (StopWhen?.Invoke() == true)
        {
            throw new IOException(Infrastructure.CoreLanguage.T("Das Lesen des Videos wurde beendet.", "Reading the video was stopped."));
        }

        using var idle = CancellationTokenSource.CreateLinkedTokenSource(_disposed.Token);
        idle.CancelAfter(MatPhotoClient.IdleTimeout);
        using var watch = StopWhen is { } stop
            ? new Timer(_ =>
            {
                try
                {
                    if (stop())
                    {
                        stopped = true;
                        idle.Cancel();
                    }
                }
                catch (ObjectDisposedException)
                {
                    // the wait ended meanwhile
                }
            }, null, 100, 100)
            : null;
        try
        {
            return work(idle.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException ex)
        {
            throw new IOException(
                _disposed.IsCancellationRequested ? Infrastructure.CoreLanguage.T("Das Video wurde geschlossen.", "The video was closed.") : stopped ? Infrastructure.CoreLanguage.T("Das Lesen des Videos wurde beendet.", "Reading the video was stopped.") : Infrastructure.CoreLanguage.T("MatPhoto sendet nicht weiter.", "MatPhoto stopped sending."), ex);
        }
    }

    private void CloseResponse()
    {
        _body?.Dispose();
        _response?.Dispose();
        _body = null;
        _response = null;
    }
}

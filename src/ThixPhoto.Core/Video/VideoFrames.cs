using FFmpeg.AutoGen;
using SkiaSharp;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Video;

/// <summary>
/// The seek strip of a video: <see cref="Count"/> small frames in one sheet of <see cref="Columns"/> columns (left to right, row by row), each
/// <see cref="TileWidth"/> × <see cref="TileHeight"/> and upright, with the time each one shows.
/// </summary>
public sealed record StripSheet(SKBitmap Sheet, int TileWidth, int TileHeight, int Columns, IReadOnlyList<int> TimesMs) : IDisposable
{
    public int Count => TimesMs.Count;

    public void Dispose() => Sheet.Dispose();
}

/// <summary>
/// Single frames of a video as pictures, decoded exactly: the poster of a tile, the seek strip, a still. Every picture is upright – the SAR applied, then the
/// file's own rotation –, never with the person's turn or mirror (the caller applies those like a photo's). Runs on the caller's thread, which must not be the UI
/// thread (engine rule 1).
/// </summary>
public static unsafe class VideoFrames
{
    /// <summary>Above this the strip takes the keyframes near its times (fast) instead of the exact frames.</summary>
    public const int ExactStripMs = 5 * 60 * 1000;

    /// <summary>Decoder threads of a background read (the player takes as many as it likes).</summary>
    internal static int BackgroundThreads => Math.Clamp(Environment.ProcessorCount / 2, 1, 2);

    /// <summary>
    /// The first frame whose time is at least <paramref name="atMs"/> − 1 ms (the video format's frame rule), at most <paramref name="maxEdge"/> pixels on its long
    /// edge (0: its display size); a time behind the last frame gives the last frame.
    /// </summary>
    public static SKBitmap Read(VideoInput input, int atMs, int maxEdge) => Read(input, atMs, maxEdge, out _);

    /// <inheritdoc cref="Read(VideoInput,int,int)"/>
    /// <param name="frameMs">The time of the frame read.</param>
    public static SKBitmap Read(VideoInput input, int atMs, int maxEdge, out int frameMs)
    {
        VideoSupport.EnsureAvailable();
        using var reader = new MediaReader(input, withAudio: false, threads: BackgroundThreads);
        if (!reader.HasVideo)
        {
            throw new VideoDecodeException($"{input.Name}: no picture");
        }

        using var scaler = new FrameScaler();
        var frame = FrameAt(reader, atMs, exact: true);
        if (frame is null)
        {
            throw new VideoDecodeException($"{input.Name}: no frame");
        }

        try
        {
            frameMs = (int)Math.Round(double.IsNaN(reader.TimeMs(frame)) ? atMs : reader.TimeMs(frame));
            return Picture(reader.Facts, frame, scaler, maxEdge);
        }
        finally
        {
            MediaReader.Free(frame);
        }
    }

    /// <summary>
    /// The facts of a video and its poster in one read: the frame at <paramref name="posterMs"/> (given the facts – the poster rule needs the length), upright,
    /// at most <paramref name="maxEdge"/> pixels. The picture is null for a video without a picture (a voice memo).
    /// </summary>
    public static (SKBitmap? Picture, VideoFacts Facts) Poster(VideoInput input, Func<VideoFacts, int> posterMs, int maxEdge)
    {
        VideoSupport.EnsureAvailable();
        using var reader = new MediaReader(input, withAudio: false, threads: BackgroundThreads);
        if (!reader.HasVideo)
        {
            return (null, reader.Facts);
        }

        using var scaler = new FrameScaler();
        var frame = FrameAt(reader, posterMs(reader.Facts), exact: true);
        if (frame is null)
        {
            throw new VideoDecodeException($"{input.Name}: no frame");
        }

        try
        {
            return (Picture(reader.Facts, frame, scaler, maxEdge), reader.Facts);
        }
        finally
        {
            MediaReader.Free(frame);
        }
    }

    /// <summary>
    /// <paramref name="count"/> frames spread over the range <paramref name="startMs"/>–<paramref name="endMs"/> (each the middle of its slice; an end of 0: the
    /// length of the video), <paramref name="height"/> pixels high, in one sheet of ten columns – exact frames up to <see cref="ExactStripMs"/>, the keyframes
    /// near them beyond.
    /// </summary>
    public static StripSheet Strip(VideoInput input, int startMs, int endMs, int count = 60, int height = 90)
    {
        VideoSupport.EnsureAvailable();
        count = Math.Max(1, count);
        using var reader = new MediaReader(input, withAudio: false, threads: BackgroundThreads);
        if (!reader.HasVideo)
        {
            throw new VideoDecodeException($"{input.Name}: no picture");
        }

        var facts = reader.Facts;
        var end = endMs > 0 ? endMs : facts.DurationMs;
        var start = Math.Clamp(startMs, 0, Math.Max(0, end - 1));
        var duration = end - start;
        var tileHeight = Math.Max(2, height);
        var tileWidth = Math.Max(2, (int)Math.Round(tileHeight * (double)Math.Max(1, facts.Width) / Math.Max(1, facts.Height)));
        const int columns = 10;
        var rows = (count + columns - 1) / columns;
        var sheet = new SKBitmap(new SKImageInfo(tileWidth * Math.Min(columns, count), tileHeight * rows, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(sheet);
        canvas.Clear(SKColors.Black);
        using var scaler = new FrameScaler();
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium, IsAntialias = true };
        var times = new int[count];
        var exact = duration <= ExactStripMs;
        for (var index = 0; index < count; index++)
        {
            var at = start + (int)((index + 0.5) * duration / count);

            // the frame on the screen at that time (never one behind the range)
            if (at > 0)
            {
                reader.SeekTo(at);
            }

            var frame = exact ? DecodeShownAt(reader, at) : DecodeTo(reader, at, exact: false);
            if (frame is null)
            {
                times[index] = at;
                continue;
            }

            try
            {
                times[index] = (int)Math.Round(double.IsNaN(reader.TimeMs(frame)) ? at : reader.TimeMs(frame));
                using var tile = Picture(facts, frame, scaler, Math.Max(tileWidth, tileHeight));
                canvas.DrawBitmap(tile, new SKRect(0, 0, tile.Width, tile.Height),
                    SKRect.Create(index % columns * tileWidth, index / columns * tileHeight, tileWidth, tileHeight), paint);
            }
            finally
            {
                MediaReader.Free(frame);
            }
        }

        canvas.Flush();
        return new StripSheet(sheet, tileWidth, tileHeight, columns, times);
    }

    /// <summary>Every frame of a video in order: its time and whether it is still interlaced after the engine (tests, diagnostics).</summary>
    internal static List<(double TimeMs, bool Interlaced)> ListFrames(VideoInput input)
    {
        using var reader = new MediaReader(input, withAudio: false, threads: 1);
        var frames = new List<(double, bool)>();
        while (reader.NextVideoFrame() is var frame && frame is not null)
        {
            frames.Add((reader.TimeMs(frame), (frame->flags & FFmpeg.AutoGen.ffmpeg.AV_FRAME_FLAG_INTERLACED) != 0));
            MediaReader.Free(frame);
        }

        return frames;
    }

    /// <summary>All the sound of a video decoded (48 kHz stereo s16) with the time it starts (tests, the self test).</summary>
    internal static (double StartMs, short[] Samples) ReadSound(VideoInput input)
    {
        using var reader = new MediaReader(input, withAudio: true, threads: 1);
        var samples = new List<short>();
        double? start = null;
        while (reader.HasVideo ? reader.NextVideoFrame() is var frame && Free(frame) : reader.ReadAudio())
        {
            while (reader.TryTakeAudio(out var chunk))
            {
                start ??= chunk.StartMs;
                samples.AddRange(chunk.Samples);
            }
        }

        while (reader.TryTakeAudio(out var rest))
        {
            start ??= rest.StartMs;
            samples.AddRange(rest.Samples);
        }

        return (start ?? 0, samples.ToArray());

        static bool Free(AVFrame* frame)
        {
            if (frame is null)
            {
                return false;
            }

            MediaReader.Free(frame);
            return true;
        }
    }

    /// <summary>
    /// The frame at a time: after a seek to the keyframe before it, the first frame at <c>ms − 1</c> or later (exact), or the keyframe itself; the last frame
    /// when the time is behind it. Null: the video has no frame at all.
    /// </summary>
    internal static AVFrame* FrameAt(MediaReader reader, double ms, bool exact)
    {
        if (ms > 0)
        {
            reader.SeekTo(ms);
        }

        return DecodeTo(reader, ms, exact);
    }

    /// <summary>After a seek: the frame a player shows at <paramref name="ms"/> – the last one whose time is not after it (the first one when all are).</summary>
    internal static AVFrame* DecodeShownAt(MediaReader reader, double ms)
    {
        AVFrame* shown = null;
        while (reader.NextVideoFrame() is var frame && frame is not null)
        {
            var time = reader.TimeMs(frame);
            if (shown is not null && !double.IsNaN(time) && time > ms)
            {
                MediaReader.Free(frame);
                break;
            }

            MediaReader.Free(shown);
            shown = frame;
            if (!double.IsNaN(time) && time > ms)
            {
                break;
            }
        }

        return shown;
    }

    /// <summary>After a seek: the first frame at <c>ms − 1</c> or later (exact) or the next one; the last frame when the time is behind it.</summary>
    internal static AVFrame* DecodeTo(MediaReader reader, double ms, bool exact)
    {
        AVFrame* last = null;
        while (reader.NextVideoFrame() is var frame && frame is not null)
        {
            MediaReader.Free(last);
            last = frame;
            var time = reader.TimeMs(frame);
            if (!exact || double.IsNaN(time) || time >= ms - 1)
            {
                break;
            }
        }

        return last;
    }

    /// <summary>A frame as an upright picture: display size (SAR), fitted into <paramref name="maxEdge"/>, the file's rotation applied.</summary>
    internal static SKBitmap Picture(VideoFacts facts, AVFrame* frame, FrameScaler scaler, int maxEdge)
    {
        var (width, height) = MediaReader.DisplaySize(frame->width, frame->height, facts.SarNum, facts.SarDen);
        if (maxEdge > 0 && Math.Max(width, height) > maxEdge)
        {
            var scale = maxEdge / (double)Math.Max(width, height);
            width = Math.Max(2, (int)Math.Round(width * scale));
            height = Math.Max(2, (int)Math.Round(height * scale));
        }

        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        try
        {
            scaler.Convert(frame, width, height, (byte*)bitmap.GetPixels(), bitmap.RowBytes);
            return Turned(bitmap, facts.FileQuarters);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>The picture turned clockwise by quarter turns (the given bitmap is disposed when a new one is made).</summary>
    public static SKBitmap Turned(SKBitmap bitmap, int quarters)
    {
        quarters = ((quarters % 4) + 4) % 4;
        if (quarters == 0)
        {
            return bitmap;
        }

        var turned = new SKBitmap(new SKImageInfo(quarters == 2 ? bitmap.Width : bitmap.Height, quarters == 2 ? bitmap.Height : bitmap.Width, SKColorType.Bgra8888,
            SKAlphaType.Premul));
        using (var canvas = new SKCanvas(turned))
        {
            canvas.Translate(turned.Width / 2f, turned.Height / 2f);
            canvas.RotateDegrees(90 * quarters);
            canvas.Translate(-bitmap.Width / 2f, -bitmap.Height / 2f);
            canvas.DrawBitmap(bitmap, 0, 0);
        }

        bitmap.Dispose();
        return turned;
    }
}

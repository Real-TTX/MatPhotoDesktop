using System.Globalization;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Video;

/// <summary>Sound decoded to 48 kHz stereo 16 bit: interleaved samples starting at <see cref="StartMs"/> (time of the video, second 0 = the first frame shown).</summary>
internal sealed record AudioChunk(double StartMs, short[] Samples)
{
    /// <summary>Samples per channel.</summary>
    public int Frames => Samples.Length / 2;

    public double EndMs => StartMs + Frames * 1000.0 / MediaReader.AudioRate;
}

/// <summary>
/// One open video for the engine: the demuxer over a <see cref="VideoInput"/>, the video decoder (interlaced pictures through bwdif when avfilter has it) and –
/// for the player – the audio decoder with swresample to 48 kHz stereo s16. Everything native it allocates it frees in <see cref="Dispose"/>, which must run on
/// the thread that reads (engine rule 1: never the UI thread). Times are milliseconds from the first frame a player shows: the format's start time is subtracted
/// (§2.2 of the video format), and a frame's time is its <c>best_effort_timestamp</c>.
/// </summary>
internal sealed unsafe class MediaReader : IDisposable
{
    public const int AudioRate = 48000;

    /// <summary>Larger pictures are refused (memory: a broken or hostile header).</summary>
    public const int MaxCodedEdge = 8192;

    private readonly VideoInput _input;
    private readonly Queue<IntPtr> _videoFrames = new();
    private readonly Queue<AudioChunk> _audio = new();
    private AVFormatContext* _format;
    private AVPacket* _packet;
    private AVCodecContext* _video;
    private AVCodecContext* _audioCodec;
    private AVFrame* _decoded;
    private SwrContext* _resampler;
    private (int Channels, int Order, ulong Mask, int Format, int Rate) _resamplerInput;
    private AVFilterGraph* _graph;
    private AVFilterContext* _graphSource;
    private AVFilterContext* _graphSink;
    private (int Width, int Height, int Format) _graphShape;
    private bool _graphFlushed;
    private int _videoIndex = -1;
    private int _audioIndex = -1;
    private long _startTime;
    private bool _eof;
    private double _nextAudioMs;
    private double _queuedAudioMs;

    public MediaReader(VideoInput input, bool withAudio = false, int threads = 1)
    {
        _input = input;
        try
        {
            Open(withAudio, threads);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public VideoFacts Facts { get; private set; } = new();

    /// <summary>The demuxer (the lossless copy reads its packets itself).</summary>
    internal AVFormatContext* Format => _format;

    /// <summary>The picture's stream (−1: none).</summary>
    internal int VideoIndex => _videoIndex;

    /// <summary>The time of a packet in ms (second 0 = the first frame shown).</summary>
    internal double PacketMs(AVPacket* packet)
    {
        var stream = _format->streams[packet->stream_index];
        var pts = packet->pts != ffmpeg.AV_NOPTS_VALUE ? packet->pts : packet->dts;
        return pts == ffmpeg.AV_NOPTS_VALUE ? double.NaN : ToMs(pts, stream->time_base);
    }

    /// <summary>The decode time of a packet in ms (its dts, else its pts; the same scale as <see cref="PacketMs"/>): what a stream copy cuts by.</summary>
    internal double DecodeMs(AVPacket* packet)
    {
        var stream = _format->streams[packet->stream_index];
        var dts = packet->dts != ffmpeg.AV_NOPTS_VALUE ? packet->dts : packet->pts;
        return dts == ffmpeg.AV_NOPTS_VALUE ? double.NaN : ToMs(dts, stream->time_base);
    }

    /// <summary>A time in ms (second 0 = the first frame shown) in a stream's time base, the format's start included.</summary>
    internal long ToStream(double ms, AVRational timeBase) => (long)Math.Round(ms / 1000 / ffmpeg.av_q2d(timeBase)) + StartIn(timeBase);

    /// <summary>What it reads from.</summary>
    internal VideoInput Input => _input;

    public bool HasVideo => _video is not null;

    public bool HasAudio => _audioCodec is not null;

    /// <summary>Sound before this time is dropped (an exact seek: nothing before the frame shown is heard).</summary>
    public double AudioFloorMs { get; set; } = double.NegativeInfinity;

    /// <summary>The frame duration of the video in ms (from the frame rate; 40 when unknown).</summary>
    public double FrameMs => Facts.FrameRate > 0 ? 1000 / Facts.FrameRate : 40;

    /// <summary>The sound decoded so far and not taken yet.</summary>
    public bool TryTakeAudio(out AudioChunk chunk)
    {
        if (!_audio.TryDequeue(out chunk!))
        {
            return false;
        }

        _queuedAudioMs -= chunk.EndMs - chunk.StartMs;
        return true;
    }

    public int QueuedAudioChunks => _audio.Count;

    /// <summary>
    /// The next video frame in order (the caller frees it with <see cref="Free"/>), or null at the end. Sound read on the way is decoded into the audio queue
    /// when the reader was opened with sound.
    /// </summary>
    public AVFrame* NextVideoFrame(double maxQueuedAudioMs = double.PositiveInfinity)
    {
        while (_videoFrames.Count == 0)
        {
            if (_queuedAudioMs >= maxQueuedAudioMs || !ReadPacket())
            {
                // the sound waiting is enough (not the end: AtEnd tells), or the end
                return null;
            }
        }

        return (AVFrame*)_videoFrames.Dequeue();
    }

    /// <summary>Everything was read and every frame taken (a null of <see cref="NextVideoFrame"/> is the end, not a full sound queue).</summary>
    public bool AtEnd => _eof && _videoFrames.Count == 0;

    /// <summary>Reads on until some sound was decoded (an audio-only file); false at the end.</summary>
    public bool ReadAudio()
    {
        while (_audio.Count == 0)
        {
            if (!ReadPacket())
            {
                return false;
            }
        }

        return true;
    }

    public static void Free(AVFrame* frame)
    {
        if (frame is not null)
        {
            ffmpeg.av_frame_free(&frame);
        }
    }

    /// <summary>The time of a decoded frame in ms (second 0 = the first frame shown).</summary>
    public double TimeMs(AVFrame* frame)
    {
        var stream = _format->streams[_videoIndex];
        var pts = frame->best_effort_timestamp != ffmpeg.AV_NOPTS_VALUE ? frame->best_effort_timestamp : frame->pts;
        if (pts == ffmpeg.AV_NOPTS_VALUE)
        {
            return double.NaN;
        }

        return ToMs(pts, stream->time_base);
    }

    /// <summary>
    /// Seeks to the keyframe at or before <paramref name="ms"/> and empties the decoders; the frames from there follow in <see cref="NextVideoFrame"/>. An exact
    /// seek is that plus decoding forward to the first frame at <c>ms − 1</c> or later (<see cref="VideoFrames"/>, the player).
    /// </summary>
    public void SeekTo(double ms)
    {
        var index = _videoIndex >= 0 ? _videoIndex : _audioIndex;
        var stream = _format->streams[index];
        var target = (long)Math.Floor(Math.Max(0, ms) / 1000 / ffmpeg.av_q2d(stream->time_base)) + StartIn(stream->time_base);

        // to the start: the first byte where the file can (a transport stream's timestamp seek lands behind its first keyframe), else by time
        var result = ms <= 0 ? ffmpeg.av_seek_frame(_format, -1, 0, ffmpeg.AVSEEK_FLAG_BYTE) : -1;
        if (result < 0)
        {
            result = ffmpeg.av_seek_frame(_format, index, target, ffmpeg.AVSEEK_FLAG_BACKWARD);
        }
        if (result < 0)
        {
            result = ffmpeg.av_seek_frame(_format, index, target, ffmpeg.AVSEEK_FLAG_BACKWARD | ffmpeg.AVSEEK_FLAG_ANY);
        }

        if (result < 0 && ms <= 0)
        {
            result = ffmpeg.av_seek_frame(_format, -1, 0, ffmpeg.AVSEEK_FLAG_BYTE);
        }

        Check(result, "seek");
        Flush();
    }

    public void Dispose()
    {
        ClearQueues();
        FreeGraph();
        if (_decoded is not null)
        {
            var decoded = _decoded;
            ffmpeg.av_frame_free(&decoded);
            _decoded = null;
        }

        if (_packet is not null)
        {
            var packet = _packet;
            ffmpeg.av_packet_free(&packet);
            _packet = null;
        }

        if (_resampler is not null)
        {
            var resampler = _resampler;
            ffmpeg.swr_free(&resampler);
            _resampler = null;
        }

        if (_video is not null)
        {
            var video = _video;
            ffmpeg.avcodec_free_context(&video);
            _video = null;
        }

        if (_audioCodec is not null)
        {
            var audio = _audioCodec;
            ffmpeg.avcodec_free_context(&audio);
            _audioCodec = null;
        }

        if (_format is not null)
        {
            var format = _format;
            ffmpeg.avformat_close_input(&format);
            _format = null;
        }

        _input.CloseContext();
    }

    internal static string ErrorText(int error)
    {
        const int size = 256;
        var buffer = stackalloc byte[size];
        ffmpeg.av_strerror(error, buffer, size);
        return Marshal.PtrToStringUTF8((IntPtr)buffer) ?? error.ToString(CultureInfo.InvariantCulture);
    }

    private void Check(int result, string what)
    {
        if (result >= 0)
        {
            return;
        }

        if (_input.IsStopped)
        {
            throw new VideoDecodeException($"{_input.Name}: reading was stopped ({what})", isStopped: true);
        }

        if (_input.ReadError is { } read)
        {
            // the share went away for a moment: nothing about the file (tried again later, never kept as broken)
            throw new VideoDecodeException($"{_input.Name}: {what}: {read.Message}", isStopped: true);
        }

        throw new VideoDecodeException($"{_input.Name}: {what}: {ErrorText(result)}");
    }

    private void Open(bool withAudio, int threads)
    {
        var format = ffmpeg.avformat_alloc_context();
        format->pb = _input.OpenContext();
        format->flags |= ffmpeg.AVFMT_FLAG_CUSTOM_IO;
        format->interrupt_callback = _input.InterruptCallback;
        var opened = ffmpeg.avformat_open_input(&format, _input.Name, null, null);
        if (opened < 0)
        {
            // avformat_open_input freed the context
            Check(opened, "open");
        }

        _format = format;
        Check(ffmpeg.avformat_find_stream_info(_format, null), "stream info");
        _packet = ffmpeg.av_packet_alloc();
        _decoded = ffmpeg.av_frame_alloc();
        _startTime = _format->start_time != ffmpeg.AV_NOPTS_VALUE ? _format->start_time : 0;

        AVCodec* videoCodec = null;
        var videoIndex = ffmpeg.av_find_best_stream(_format, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, &videoCodec, 0);
        if (videoIndex >= 0 && (_format->streams[videoIndex]->disposition & ffmpeg.AV_DISPOSITION_ATTACHED_PIC) != 0)
        {
            // a cover picture of a sound file is no video
            videoIndex = -1;
        }

        AVCodec* audioCodec = null;
        var audioIndex = ffmpeg.av_find_best_stream(_format, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, videoIndex, &audioCodec, 0);
        if (videoIndex < 0 && audioIndex < 0)
        {
            throw new VideoDecodeException($"{_input.Name}: no picture and no sound");
        }

        Facts = ReadFacts(videoIndex, audioIndex);
        if (videoIndex >= 0)
        {
            var parameters = _format->streams[videoIndex]->codecpar;
            if (videoCodec is null)
            {
                throw new VideoDecodeException($"{_input.Name}: no decoder for {Facts.VideoCodec}");
            }

            if (parameters->width > MaxCodedEdge || parameters->height > MaxCodedEdge || parameters->width <= 0 || parameters->height <= 0)
            {
                throw new VideoDecodeException($"{_input.Name}: a picture of {parameters->width} × {parameters->height} is not decoded");
            }

            _video = OpenCodec(videoCodec, videoIndex, threads);
            _videoIndex = videoIndex;
        }

        if (audioIndex >= 0 && audioCodec is not null && (withAudio || videoIndex < 0))
        {
            _audioCodec = OpenCodec(audioCodec, audioIndex, 1);
            _audioIndex = audioIndex;
            OpenResampler();
        }

        if (Facts.DurationMs <= 0)
        {
            Facts = Facts with { DurationMs = DurationFromLastPackets() };
        }
    }

    private AVCodecContext* OpenCodec(AVCodec* codec, int index, int threads)
    {
        var context = ffmpeg.avcodec_alloc_context3(codec);
        try
        {
            var stream = _format->streams[index];
            Check(ffmpeg.avcodec_parameters_to_context(context, stream->codecpar), "codec parameters");
            context->pkt_timebase = stream->time_base;
            context->thread_count = threads;
            Check(ffmpeg.avcodec_open2(context, codec, null), "open decoder");
            return context;
        }
        catch
        {
            ffmpeg.avcodec_free_context(&context);
            throw;
        }
    }

    private void OpenResampler()
    {
        var context = _audioCodec;
        if (context->ch_layout.nb_channels == 0 || context->ch_layout.order == AVChannelOrder.AV_CHANNEL_ORDER_UNSPEC)
        {
            var channels = Math.Max(1, context->ch_layout.nb_channels);
            ffmpeg.av_channel_layout_uninit(&context->ch_layout);
            ffmpeg.av_channel_layout_default(&context->ch_layout, channels);
        }

        OpenResampler(&context->ch_layout, context->sample_fmt, context->sample_rate);
    }

    /// <summary>The resampler for sound of this layout, format and rate (made again when a stream changes them midway: AC-3 going 5.1 ↔ 2.0 in an MTS).</summary>
    private void OpenResampler(AVChannelLayout* layout, AVSampleFormat format, int rate)
    {
        if (_resampler is not null)
        {
            var old = _resampler;
            ffmpeg.swr_free(&old);
            _resampler = null;
        }

        AVChannelLayout source;
        if (layout->nb_channels == 0 || layout->order == AVChannelOrder.AV_CHANNEL_ORDER_UNSPEC)
        {
            ffmpeg.av_channel_layout_default(&source, Math.Max(1, layout->nb_channels));
        }
        else
        {
            Check(ffmpeg.av_channel_layout_copy(&source, layout), "channel layout");
        }

        try
        {
            AVChannelLayout stereo;
            ffmpeg.av_channel_layout_default(&stereo, 2);
            SwrContext* resampler = null;
            Check(ffmpeg.swr_alloc_set_opts2(&resampler, &stereo, AVSampleFormat.AV_SAMPLE_FMT_S16, AudioRate, &source, format, rate, 0, null), "resampler");
            _resampler = resampler;
            Check(ffmpeg.swr_init(_resampler), "resampler");
            _resamplerInput = (source.nb_channels, (int)source.order, source.u.mask, (int)format, rate);
        }
        finally
        {
            ffmpeg.av_channel_layout_uninit(&source);
        }
    }

    private VideoFacts ReadFacts(int videoIndex, int audioIndex)
    {
        var facts = new VideoFacts
        {
            Container = Marshal.PtrToStringUTF8((IntPtr)_format->iformat->name) ?? "",
            StartTimeMs = (int)Math.Round(_startTime / 1000.0),
            DurationMs = _format->duration > 0 && _format->duration != ffmpeg.AV_NOPTS_VALUE ? (int)Math.Round(_format->duration / 1000.0) : 0,
        };
        if (videoIndex >= 0)
        {
            var stream = _format->streams[videoIndex];
            var parameters = stream->codecpar;
            var sar = ffmpeg.av_guess_sample_aspect_ratio(_format, stream, null);
            if (sar.num <= 0 || sar.den <= 0)
            {
                sar = new AVRational { num = 1, den = 1 };
            }

            var gcd = (int)BigGcd(sar.num, sar.den);
            sar = new AVRational { num = sar.num / gcd, den = sar.den / gcd };
            var quarters = FileQuarters(stream);
            var (width, height) = DisplaySize(parameters->width, parameters->height, sar.num, sar.den);
            var rate = stream->avg_frame_rate.num > 0 && stream->avg_frame_rate.den > 0 ? ffmpeg.av_q2d(stream->avg_frame_rate)
                : stream->r_frame_rate.num > 0 && stream->r_frame_rate.den > 0 ? ffmpeg.av_q2d(stream->r_frame_rate) : 0;
            facts = facts with
            {
                VideoCodec = ffmpeg.avcodec_get_name(parameters->codec_id),
                CodedWidth = parameters->width,
                CodedHeight = parameters->height,
                SarNum = sar.num,
                SarDen = sar.den,
                FileQuarters = quarters,
                Width = quarters % 2 == 0 ? width : height,
                Height = quarters % 2 == 0 ? height : width,
                FrameRate = Math.Round(rate, 3),
                Interlaced = parameters->field_order is not (AVFieldOrder.AV_FIELD_UNKNOWN or AVFieldOrder.AV_FIELD_PROGRESSIVE),
            };
        }

        if (audioIndex >= 0)
        {
            var parameters = _format->streams[audioIndex]->codecpar;
            facts = facts with
            {
                AudioCodec = ffmpeg.avcodec_get_name(parameters->codec_id),
                AudioChannels = parameters->ch_layout.nb_channels,
                AudioSampleRate = parameters->sample_rate,
            };
        }

        return facts;
    }

    /// <summary>The display size before the file's rotation: the SAR widens (or narrows) the picture, the height stays.</summary>
    internal static (int Width, int Height) DisplaySize(int width, int height, int sarNum, int sarDen) =>
        sarNum == sarDen || sarNum <= 0 || sarDen <= 0 ? (width, height) : ((int)Math.Round(width * (double)sarNum / sarDen), height);

    /// <summary>The file's rotation in quarter turns clockwise (the display matrix counts counter-clockwise).</summary>
    private static int FileQuarters(AVStream* stream)
    {
        var parameters = stream->codecpar;
        var side = ffmpeg.av_packet_side_data_get(parameters->coded_side_data, parameters->nb_coded_side_data, AVPacketSideDataType.AV_PKT_DATA_DISPLAYMATRIX);
        if (side is null || side->size < 9 * sizeof(int))
        {
            return 0;
        }

        var degrees = ffmpeg.av_display_rotation_get(in *(int_array9*)side->data);
        return double.IsNaN(degrees) ? 0 : (((int)Math.Round(-degrees / 90) % 4) + 4) % 4;
    }

    private static long BigGcd(long a, long b)
    {
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return Math.Max(1, a);
    }

    /// <summary>A file that does not say its length (a MediaRecorder WebM): the end of its last packets.</summary>
    private int DurationFromLastPackets()
    {
        var size = ffmpeg.avio_size(_format->pb);
        var seeked = size > 0 && ffmpeg.av_seek_frame(_format, -1, Math.Max(0, size - (2 << 20)), ffmpeg.AVSEEK_FLAG_BYTE) >= 0;
        if (!seeked && size > 256L << 20)
        {
            return 0;
        }

        if (!seeked)
        {
            ffmpeg.av_seek_frame(_format, -1, 0, ffmpeg.AVSEEK_FLAG_BYTE);
        }

        var end = 0.0;
        while (ffmpeg.av_read_frame(_format, _packet) >= 0)
        {
            var stream = _format->streams[_packet->stream_index];
            var pts = _packet->pts != ffmpeg.AV_NOPTS_VALUE ? _packet->pts : _packet->dts;
            if (pts != ffmpeg.AV_NOPTS_VALUE && (_packet->stream_index == _videoIndex || _packet->stream_index == _audioIndex || _videoIndex < 0))
            {
                end = Math.Max(end, ToMs(pts + Math.Max(0, _packet->duration), stream->time_base));
            }

            ffmpeg.av_packet_unref(_packet);
        }

        // back to the start (an input that cannot seek is opened again by its next reader)
        if (ffmpeg.av_seek_frame(_format, -1, 0, ffmpeg.AVSEEK_FLAG_BYTE) < 0)
        {
            ffmpeg.avformat_seek_file(_format, -1, long.MinValue, 0, 0, 0);
        }

        Flush();
        return (int)Math.Round(end);
    }

    private long StartIn(AVRational timeBase) => ffmpeg.av_rescale_q(_startTime, new AVRational { num = 1, den = ffmpeg.AV_TIME_BASE }, timeBase);

    private double ToMs(long pts, AVRational timeBase) => (pts - StartIn(timeBase)) * ffmpeg.av_q2d(timeBase) * 1000;

    /// <summary>Reads one packet and decodes it; false when everything was read and drained.</summary>
    private bool ReadPacket()
    {
        if (_eof)
        {
            return false;
        }

        var result = ffmpeg.av_read_frame(_format, _packet);
        if (result < 0)
        {
            if (_input.IsStopped || _input.ReadError is not null)
            {
                // stopped, or the file could not be read on (a share away): never taken for the end – a wrong last frame would become the poster
                Check(result == ffmpeg.AVERROR_EOF ? -5 : result, "read");
            }

            // the end – or a broken tail, which ends the video there: what the decoders hold comes out
            _eof = true;
            if (_video is not null)
            {
                ffmpeg.avcodec_send_packet(_video, null);
                DrainVideo();
                FlushGraph();
            }

            if (_audioCodec is not null)
            {
                ffmpeg.avcodec_send_packet(_audioCodec, null);
                DrainAudio();
            }

            return _videoFrames.Count > 0 || _audio.Count > 0;
        }

        try
        {
            if (_packet->stream_index == _videoIndex && _video is not null)
            {
                if (ffmpeg.avcodec_send_packet(_video, _packet) >= 0)
                {
                    DrainVideo();
                }
            }
            else if (_packet->stream_index == _audioIndex && _audioCodec is not null)
            {
                if (ffmpeg.avcodec_send_packet(_audioCodec, _packet) >= 0)
                {
                    DrainAudio();
                }
            }
        }
        finally
        {
            ffmpeg.av_packet_unref(_packet);
        }

        return true;
    }

    private void DrainVideo()
    {
        while (ffmpeg.avcodec_receive_frame(_video, _decoded) >= 0)
        {
            var interlaced = (_decoded->flags & ffmpeg.AV_FRAME_FLAG_INTERLACED) != 0;
            if ((interlaced || _graph is not null) && VideoSupport.CanDeinterlace && EnsureGraph(_decoded))
            {
                if (ffmpeg.av_buffersrc_add_frame_flags(_graphSource, _decoded, 0) < 0)
                {
                    ffmpeg.av_frame_unref(_decoded);
                }

                PullGraph();
                continue;
            }

            var frame = ffmpeg.av_frame_alloc();
            ffmpeg.av_frame_move_ref(frame, _decoded);
            _videoFrames.Enqueue((IntPtr)frame);
        }
    }

    private bool EnsureGraph(AVFrame* frame)
    {
        var shape = (frame->width, frame->height, frame->format);
        if (_graph is not null && shape == _graphShape)
        {
            return true;
        }

        FreeGraph();
        var stream = _format->streams[_videoIndex];
        var graph = ffmpeg.avfilter_graph_alloc();
        AVFilterContext* source = null, deinterlace = null, sink = null;
        var sar = frame->sample_aspect_ratio.num > 0 ? frame->sample_aspect_ratio : new AVRational { num = 1, den = 1 };
        var args = string.Create(CultureInfo.InvariantCulture,
            $"video_size={frame->width}x{frame->height}:pix_fmt={frame->format}:time_base={stream->time_base.num}/{stream->time_base.den}:pixel_aspect={sar.num}/{sar.den}");
        if (ffmpeg.avfilter_graph_create_filter(&source, ffmpeg.avfilter_get_by_name("buffer"), "in", args, null, graph) < 0
            || ffmpeg.avfilter_graph_create_filter(&deinterlace, ffmpeg.avfilter_get_by_name("bwdif"), "deinterlace", "mode=send_frame:parity=auto:deint=interlaced", null, graph) < 0
            || ffmpeg.avfilter_graph_create_filter(&sink, ffmpeg.avfilter_get_by_name("buffersink"), "out", null, null, graph) < 0
            || ffmpeg.avfilter_link(source, 0, deinterlace, 0) < 0
            || ffmpeg.avfilter_link(deinterlace, 0, sink, 0) < 0
            || ffmpeg.avfilter_graph_config(graph, null) < 0)
        {
            ffmpeg.avfilter_graph_free(&graph);
            return false;
        }

        _graph = graph;
        _graphSource = source;
        _graphSink = sink;
        _graphShape = shape;
        _graphFlushed = false;
        return true;
    }

    private void PullGraph()
    {
        while (true)
        {
            var frame = ffmpeg.av_frame_alloc();
            if (ffmpeg.av_buffersink_get_frame(_graphSink, frame) < 0)
            {
                ffmpeg.av_frame_free(&frame);
                return;
            }

            _videoFrames.Enqueue((IntPtr)frame);
        }
    }

    private void FlushGraph()
    {
        if (_graph is null || _graphFlushed)
        {
            return;
        }

        _graphFlushed = true;
        ffmpeg.av_buffersrc_add_frame_flags(_graphSource, null, 0);
        PullGraph();
    }

    private void FreeGraph()
    {
        if (_graph is null)
        {
            return;
        }

        var graph = _graph;
        ffmpeg.avfilter_graph_free(&graph);
        _graph = null;
        _graphSource = _graphSink = null;
    }

    private void DrainAudio()
    {
        var timeBase = _format->streams[_audioIndex]->time_base;
        while (ffmpeg.avcodec_receive_frame(_audioCodec, _decoded) >= 0)
        {
            try
            {
                var pts = _decoded->best_effort_timestamp != ffmpeg.AV_NOPTS_VALUE ? _decoded->best_effort_timestamp : _decoded->pts;
                var start = pts != ffmpeg.AV_NOPTS_VALUE ? ToMs(pts, timeBase) : _nextAudioMs;
                var layout = _decoded->ch_layout;
                var sameLayout = layout.order == AVChannelOrder.AV_CHANNEL_ORDER_UNSPEC
                    ? layout.nb_channels == _resamplerInput.Channels
                    : (layout.nb_channels, (int)layout.order, layout.u.mask) == (_resamplerInput.Channels, _resamplerInput.Order, _resamplerInput.Mask);
                var changed = !sameLayout || _decoded->format != _resamplerInput.Format || _decoded->sample_rate != _resamplerInput.Rate;
                if (changed && layout.nb_channels > 0 && _decoded->sample_rate > 0)
                {
                    // the sound changed its layout, format or rate midway: a resampler for it (the old one would read planes that are not there)
                    OpenResampler(&_decoded->ch_layout, (AVSampleFormat)_decoded->format, _decoded->sample_rate);
                }

                var capacity = ffmpeg.swr_get_out_samples(_resampler, _decoded->nb_samples);
                if (capacity <= 0)
                {
                    continue;
                }

                var samples = new short[capacity * 2];
                int converted;
                fixed (short* output = samples)
                {
                    var target = (byte*)output;
                    converted = ffmpeg.swr_convert(_resampler, &target, capacity, _decoded->extended_data, _decoded->nb_samples);
                }

                if (converted <= 0)
                {
                    continue;
                }

                var chunk = new AudioChunk(start, converted * 2 == samples.Length ? samples : samples[..(converted * 2)]);
                _nextAudioMs = chunk.EndMs;
                if (chunk.EndMs <= AudioFloorMs)
                {
                    continue;
                }

                if (chunk.StartMs < AudioFloorMs)
                {
                    var skip = (int)Math.Round((AudioFloorMs - chunk.StartMs) * AudioRate / 1000) * 2;
                    chunk = new AudioChunk(AudioFloorMs, chunk.Samples[Math.Min(skip, chunk.Samples.Length)..]);
                }

                if (chunk.Frames > 0)
                {
                    _audio.Enqueue(chunk);
                    _queuedAudioMs += chunk.EndMs - chunk.StartMs;
                }
            }
            finally
            {
                ffmpeg.av_frame_unref(_decoded);
            }
        }
    }

    /// <summary>After a seek: nothing decoded before it comes out.</summary>
    private void Flush()
    {
        _eof = false;
        ClearQueues();
        FreeGraph();
        if (_video is not null)
        {
            ffmpeg.avcodec_flush_buffers(_video);
        }

        if (_audioCodec is not null)
        {
            ffmpeg.avcodec_flush_buffers(_audioCodec);
            ffmpeg.swr_init(_resampler);
        }

        _nextAudioMs = 0;
    }

    private void ClearQueues()
    {
        while (_videoFrames.TryDequeue(out var frame))
        {
            Free((AVFrame*)frame);
        }

        _audio.Clear();
        _queuedAudioMs = 0;
    }
}

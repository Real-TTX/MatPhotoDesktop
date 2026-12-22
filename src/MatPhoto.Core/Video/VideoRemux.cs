using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Video;

/// <summary>
/// The lossless copy of a video with its edit: the streams copied, never encoded again – from the keyframe at or before the start of the range to its end
/// (frame-exact cuts need encoding: later), without the sound when the edit removes it, the turn written into the display matrix (MP4, MOV, 3GP), the date,
/// the place and the other metadata of the file kept. Runs on the caller's thread, which must not be the UI thread.
/// </summary>
public static unsafe class VideoRemux
{
    /// <summary>The extension of the copy of a file: its own where the container can take the copy, MKV for an MTS; a WMV cannot be copied this way.</summary>
    public static string OutputExtension(string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return extension switch
        {
            ".mp4" or ".m4v" or ".mov" or ".3gp" or ".avi" or ".mkv" or ".webm" => extension,
            ".mts" or ".m2ts" => ".mkv",
            ".wmv" => throw new BusinessException(T("WMV-Videos kann MatPhoto noch nicht verlustfrei kürzen.", "MatPhoto can’t trim WMV videos losslessly yet.")),
            _ => throw new BusinessException(F("{0}-Videos kann MatPhoto noch nicht verlustfrei kopieren.", "MatPhoto can’t copy {0} videos losslessly yet.", extension.TrimStart('.').ToUpperInvariant())),
        };
    }

    /// <summary>
    /// Writes the copy to <paramref name="output"/> (its extension from <see cref="OutputExtension"/>). <paramref name="rotation"/> and <paramref name="flip"/> are
    /// the person's turn and mirror; the file's own rotation stays under them. Answers where the copy really starts and ends. The copy is written to
    /// <c>&lt;output&gt;.part</c> and renamed only when it is whole: a read that fails (a share away, a broken file) or is stopped throws, and leaves nothing.
    /// The end is cut by decode time, as ffmpeg's stream copy does: every frame written has its references (a B-frame shown before the end is never
    /// written without the frame it is predicted from), so the copy may show a frame or two past the end.
    /// </summary>
    public static VideoCut Write(VideoInput input, string output, VideoEdit edit, int rotation, bool flip, int durationMs)
    {
        VideoSupport.EnsureAvailable();
        if (flip)
        {
            throw new BusinessException(T("Ein gespiegeltes Video kann MatPhoto noch nicht verlustfrei speichern.", "MatPhoto can’t save a flipped video losslessly yet."));
        }

        var muxer = Path.GetExtension(output).ToLowerInvariant() switch
        {
            ".mp4" or ".m4v" => "mp4",
            ".mov" => "mov",
            ".3gp" => "3gp",
            ".avi" => "avi",
            ".mkv" => "matroska",
            ".webm" => "webm",
            var other => throw new BusinessException(F("In {0} speichert MatPhoto keine Kopie.", "MatPhoto saves no copy as {0}.", other)),
        };

        // a build without the 3GP writer (FFmpeg calls it "tgp" in configure): the QuickTime writer takes the same streams (H.263, AMR) – the copy keeps
        // its .3gp name and plays everywhere a 3GP does
        if (muxer == "3gp" && ffmpeg.av_guess_format("3gp", null, null) is null)
        {
            muxer = "mov";
        }

        using var reader = new MediaReader(input, withAudio: false, threads: 1);
        var source = reader.Format;
        var facts = reader.Facts;
        if (facts.Container.StartsWith("asf", StringComparison.Ordinal))
        {
            throw new BusinessException(T("WMV-Videos kann MatPhoto noch nicht verlustfrei kürzen.", "MatPhoto can’t trim WMV videos losslessly yet."));
        }

        var quarters = ((facts.FileQuarters + rotation) % 4 + 4) % 4;
        if (quarters != facts.FileQuarters && muxer is not ("mp4" or "mov" or "3gp"))
        {
            throw new BusinessException(T("Gedreht speichern kann MatPhoto nur MP4-, MOV- und 3GP-Videos verlustfrei.", "MatPhoto can save a turned video losslessly only as MP4, MOV or 3GP."));
        }

        var (start, end) = edit.Range(durationMs > 0 ? durationMs : facts.DurationMs);
        var part = output + ".part";
        AVFormatContext* target = null;
        if (ffmpeg.avformat_alloc_output_context2(&target, null, muxer, part) < 0 || target is null)
        {
            throw new VideoDecodeException($"{input.Name}: no {muxer} writer");
        }

        var packet = ffmpeg.av_packet_alloc();
        AVDictionary* options = null;
        try
        {
            var map = new int[source->nb_streams];
            var videoIndex = reader.VideoIndex;
            var count = 0;
            for (var index = 0; index < source->nb_streams; index++)
            {
                var stream = source->streams[index];
                var type = stream->codecpar->codec_type;
                var keep = (type == AVMediaType.AVMEDIA_TYPE_VIDEO && index == videoIndex) || (type == AVMediaType.AVMEDIA_TYPE_AUDIO && !edit.Mute);
                if (!keep)
                {
                    map[index] = -1;
                    continue;
                }

                var copy = ffmpeg.avformat_new_stream(target, null);
                Check(ffmpeg.avcodec_parameters_copy(copy->codecpar, stream->codecpar), "stream", input.Name);
                copy->codecpar->codec_tag = 0;
                copy->time_base = stream->time_base;
                ffmpeg.av_dict_copy(&copy->metadata, stream->metadata, 0);
                if (index == videoIndex && muxer is "mp4" or "mov" or "3gp")
                {
                    // the turn as the display matrix (av_display_rotation_set turns clockwise – the opposite of what _get reads)
                    var parameters = copy->codecpar;
                    var side = ffmpeg.av_packet_side_data_get(parameters->coded_side_data, parameters->nb_coded_side_data, AVPacketSideDataType.AV_PKT_DATA_DISPLAYMATRIX);
                    if (side is null)
                    {
                        side = ffmpeg.av_packet_side_data_new(&parameters->coded_side_data, &parameters->nb_coded_side_data, AVPacketSideDataType.AV_PKT_DATA_DISPLAYMATRIX, 9 * 4, 0);
                    }

                    ffmpeg.av_display_rotation_set(ref *(int_array9*)side->data, 90.0 * quarters);
                }

                map[index] = count++;
            }

            // the date, the place and what else the file says (QuickTime keys of a phone too)
            ffmpeg.av_dict_copy(&target->metadata, source->metadata, 0);
            if (muxer is "mp4" or "mov" or "3gp" && HasAppleKeys(source->metadata))
            {
                // a phone's QuickTime keys (com.apple.quicktime.location.ISO6709 …) stay keys; plain tags (creation_time, location) go where readers look
                ffmpeg.av_dict_set(&options, "movflags", "use_metadata_tags", 0);
            }

            if ((target->oformat->flags & ffmpeg.AVFMT_NOFILE) == 0)
            {
                Check(ffmpeg.avio_open(&target->pb, part, ffmpeg.AVIO_FLAG_WRITE), "open the copy", input.Name);
            }

            Check(ffmpeg.avformat_write_header(target, &options), "header", input.Name);
            double? keyframe = null;
            if (videoIndex >= 0)
            {
                (keyframe, var seekTo) = FindKeyframe(reader, packet, start);
                reader.SeekTo(seekTo);
            }

            double? cutStart = videoIndex < 0 ? start : null;
            var videoDone = videoIndex < 0;
            int read;
            while ((read = ffmpeg.av_read_frame(source, packet)) >= 0)
            {
                try
                {
                    var index = packet->stream_index;
                    if (index >= map.Length || map[index] < 0)
                    {
                        continue;
                    }

                    var stream = source->streams[index];
                    var time = reader.PacketMs(packet);
                    if (cutStart is null)
                    {
                        // the copy begins with the keyframe of the picture at or before the start; sound before it goes
                        if (index != videoIndex || (packet->flags & ffmpeg.AV_PKT_FLAG_KEY) == 0 || (keyframe is { } at && Math.Abs(time - at) > 0.5))
                        {
                            continue;
                        }

                        cutStart = time;
                    }

                    if (time < cutStart.Value - 1)
                    {
                        continue;
                    }

                    // the picture is cut by decode time (its references stay), the sound by its time
                    if ((index == videoIndex ? reader.DecodeMs(packet) : time) >= end - 0.5)
                    {
                        if (index == videoIndex)
                        {
                            videoDone = true;
                        }

                        if (videoDone && (edit.Mute || time >= end + 1000))
                        {
                            break;
                        }

                        continue;
                    }

                    // the copy's time starts at 0
                    var shift = reader.ToStream(cutStart.Value, stream->time_base);
                    if (packet->pts != ffmpeg.AV_NOPTS_VALUE)
                    {
                        packet->pts -= shift;
                    }

                    if (packet->dts != ffmpeg.AV_NOPTS_VALUE)
                    {
                        packet->dts -= shift;
                    }

                    var copy = target->streams[map[index]];
                    ffmpeg.av_packet_rescale_ts(packet, stream->time_base, copy->time_base);
                    packet->stream_index = map[index];
                    packet->pos = -1;
                    Check(ffmpeg.av_interleaved_write_frame(target, packet), "write", input.Name);
                }
                finally
                {
                    ffmpeg.av_packet_unref(packet);
                }
            }

            EnsureWhole(input, read);
            Check(ffmpeg.av_write_trailer(target), "trailer", input.Name);
            if ((target->oformat->flags & ffmpeg.AVFMT_NOFILE) == 0)
            {
                Check(ffmpeg.avio_closep(&target->pb), "close the copy", input.Name);
            }

            FileSwap.Replace(part, output);
            return new VideoCut((int)Math.Round(cutStart ?? start), end);
        }
        finally
        {
            ffmpeg.av_dict_free(&options);
            ffmpeg.av_packet_free(&packet);
            if ((target->oformat->flags & ffmpeg.AVFMT_NOFILE) == 0)
            {
                ffmpeg.avio_closep(&target->pb);
            }

            ffmpeg.avformat_free_context(target);
            if (File.Exists(part))
            {
                File.Delete(part);
            }
        }
    }

    /// <summary>
    /// A read that ended for another reason than the end of the file – an I/O error the input saw, a stop (cancel, deadline, a watchdog) – fails the copy:
    /// a cut-off copy is never taken for a whole one.
    /// </summary>
    private static void EnsureWhole(VideoInput input, int read)
    {
        if (input.IsStopped)
        {
            throw new VideoDecodeException($"{input.Name}: the copy was stopped", isStopped: true);
        }

        if (input.ReadError is { } error)
        {
            throw new VideoDecodeException($"{input.Name}: read: {error.Message}", isStopped: true);
        }

        if (read < 0 && read != ffmpeg.AVERROR_EOF)
        {
            throw new VideoDecodeException($"{input.Name}: read: {MediaReader.ErrorText(read)}");
        }
    }

    /// <summary>
    /// The last keyframe of the picture at or before <paramref name="start"/>, and where to seek to find it: a seek of a file without an index (an MTS) can land
    /// behind it, so it goes back 5 s at a time – to the start of the file at the latest.
    /// </summary>
    private static (double? Keyframe, double SeekTo) FindKeyframe(MediaReader reader, AVPacket* packet, double start)
    {
        var source = reader.Format;
        for (var back = 0.0; ; back += 5000)
        {
            var seekTo = Math.Max(0, start - back);
            reader.SeekTo(seekTo);
            double? best = null;
            double? first = null;
            int read;
            while ((read = ffmpeg.av_read_frame(source, packet)) >= 0)
            {
                try
                {
                    if (packet->stream_index != reader.VideoIndex)
                    {
                        continue;
                    }

                    var time = reader.PacketMs(packet);
                    if ((packet->flags & ffmpeg.AV_PKT_FLAG_KEY) != 0)
                    {
                        first ??= time;
                        if (time <= start + 1)
                        {
                            best = time;
                        }
                    }

                    if (time > start + 1 && (best is not null || first is not null))
                    {
                        break;
                    }
                }
                finally
                {
                    ffmpeg.av_packet_unref(packet);
                }
            }

            if (read < 0)
            {
                EnsureWhole(reader.Input, read);
            }

            if (best is not null || seekTo <= 0)
            {
                return (best ?? first, seekTo);
            }
        }
    }

    /// <summary>The packets of the picture in decode order – their decode and presentation times (in the stream's time base) and sizes (tests).</summary>
    internal static List<(long Dts, long Pts, int Size, bool Key)> VideoPackets(VideoInput input)
    {
        using var reader = new MediaReader(input, withAudio: false, threads: 1);
        var source = reader.Format;
        var packet = ffmpeg.av_packet_alloc();
        var packets = new List<(long, long, int, bool)>();
        try
        {
            while (ffmpeg.av_read_frame(source, packet) >= 0)
            {
                if (packet->stream_index == reader.VideoIndex)
                {
                    packets.Add((packet->dts, packet->pts, packet->size, (packet->flags & ffmpeg.AV_PKT_FLAG_KEY) != 0));
                }

                ffmpeg.av_packet_unref(packet);
            }
        }
        finally
        {
            ffmpeg.av_packet_free(&packet);
        }

        return packets;
    }

    private static bool HasAppleKeys(AVDictionary* metadata)
    {
        AVDictionaryEntry* entry = null;
        while ((entry = ffmpeg.av_dict_iterate(metadata, entry)) is not null)
        {
            if (Marshal.PtrToStringUTF8((IntPtr)entry->key)?.StartsWith("com.apple.", StringComparison.Ordinal) == true)
            {
                return true;
            }
        }

        return false;
    }

    private static void Check(int result, string what, string name)
    {
        if (result < 0)
        {
            throw new VideoDecodeException($"{name}: {what}: {MediaReader.ErrorText(result)}");
        }
    }
}

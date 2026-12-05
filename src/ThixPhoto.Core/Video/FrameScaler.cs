using FFmpeg.AutoGen;

namespace ThixPhoto.Core.Video;

/// <summary>
/// A decoded frame into BGRA pixels (premultiplied = straight: video has no alpha) of any size – the SAR is applied by the caller's size – with the frame's own
/// colours: its matrix (BT.601, BT.709, BT.2020 …; unspecified: BT.709 from 720 lines, else BT.601, as players guess) and its range (limited, or full for
/// MJPEG/yuvj). swscale's default would read everything as BT.601 limited. HDR (PQ/HLG) is not tone mapped. Owned by one thread; frees its context in
/// <see cref="Dispose"/>.
/// </summary>
internal sealed unsafe class FrameScaler : IDisposable
{
    private SwsContext* _context;
    private (int Width, int Height, int Format, int Space, int Range, int ToWidth, int ToHeight) _shape;

    public void Convert(AVFrame* frame, int width, int height, byte* target, int stride)
    {
        var space = frame->colorspace;
        var full = frame->color_range == AVColorRange.AVCOL_RANGE_JPEG
                   || (AVPixelFormat)frame->format is AVPixelFormat.AV_PIX_FMT_YUVJ420P or AVPixelFormat.AV_PIX_FMT_YUVJ422P or AVPixelFormat.AV_PIX_FMT_YUVJ444P
                       or AVPixelFormat.AV_PIX_FMT_YUVJ440P or AVPixelFormat.AV_PIX_FMT_YUVJ411P;
        var shape = (frame->width, frame->height, frame->format, (int)space, full ? 1 : 0, width, height);
        if (_context is null || shape != _shape)
        {
            Free();
            var downscale = width < frame->width || height < frame->height;
            _context = ffmpeg.sws_getContext(frame->width, frame->height, (AVPixelFormat)frame->format, width, height, AVPixelFormat.AV_PIX_FMT_BGRA,
                (int)(downscale ? SwsFlags.SWS_AREA : SwsFlags.SWS_BICUBIC) | (int)SwsFlags.SWS_ACCURATE_RND | (int)SwsFlags.SWS_FULL_CHR_H_INT, null, null, null);
            if (_context is null)
            {
                throw new VideoDecodeException($"no conversion from {ffmpeg.av_get_pix_fmt_name((AVPixelFormat)frame->format)}");
            }

            var coefficients = ffmpeg.sws_getCoefficients(MatrixOf(space, frame->height));
            var table = new int_array4();
            for (uint index = 0; index < 4; index++)
            {
                table[index] = coefficients[index];
            }

            // the source's matrix and range; RGB out is full range (a source that is not YUV ignores this)
            ffmpeg.sws_setColorspaceDetails(_context, table, full ? 1 : 0, table, 1, 0, 1 << 16, 1 << 16);
            _shape = shape;
        }

        var planes = new byte_ptrArray4 { [0] = target };
        var strides = new int_array4 { [0] = stride };
        var rows = ffmpeg.sws_scale(_context, frame->data, frame->linesize, 0, frame->height, planes, strides);
        if (rows <= 0)
        {
            throw new VideoDecodeException("sws_scale gave no rows");
        }

        // BGRA from YUV has alpha 255 already; a source with alpha (rare in video) is shown opaque
    }

    public void Dispose() => Free();

    /// <summary>swscale's matrix (SWS_CS_*) of a frame's colour space.</summary>
    internal static int MatrixOf(AVColorSpace space, int height) => space switch
    {
        AVColorSpace.AVCOL_SPC_BT709 => ffmpeg.SWS_CS_ITU709,
        AVColorSpace.AVCOL_SPC_FCC => ffmpeg.SWS_CS_FCC,
        AVColorSpace.AVCOL_SPC_BT470BG or AVColorSpace.AVCOL_SPC_SMPTE170M => ffmpeg.SWS_CS_ITU601,
        AVColorSpace.AVCOL_SPC_SMPTE240M => ffmpeg.SWS_CS_SMPTE240M,
        AVColorSpace.AVCOL_SPC_BT2020_NCL or AVColorSpace.AVCOL_SPC_BT2020_CL => ffmpeg.SWS_CS_BT2020,
        _ => height >= 720 ? ffmpeg.SWS_CS_ITU709 : ffmpeg.SWS_CS_ITU601,
    };

    private void Free()
    {
        if (_context is not null)
        {
            ffmpeg.sws_freeContext(_context);
            _context = null;
        }
    }
}

using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using ThixPhoto.Core.Infrastructure;

namespace ThixPhoto.Core.Video;

/// <summary>
/// FFmpeg's own messages (errors only) go into the app's log – a WinExe has no stderr. The callback stays rooted in a static field for the life of the process
/// (FFmpeg keeps calling it), and at most <see cref="LinesPerMinute"/> lines a minute are written: a broken file can make FFmpeg complain for every packet.
/// </summary>
internal static unsafe class VideoLog
{
    private const int LinesPerMinute = 20;
    private static readonly Lock Gate = new();
    private static av_log_set_callback_callback? _callback;
    private static long _minute;
    private static int _lines;

    /// <summary>The lines written so far (tests).</summary>
    internal static int Written { get; private set; }

    /// <summary>A new minute of lines (tests).</summary>
    internal static void ResetLimitForTests()
    {
        lock (Gate)
        {
            _lines = 0;
        }
    }

    public static void Attach()
    {
        if (_callback is not null)
        {
            return;
        }

        _callback = OnLog;
        ffmpeg.av_log_set_callback(_callback);
    }

    private static void OnLog(void* context, int level, string format, byte* arguments)
    {
        if (level > ffmpeg.av_log_get_level())
        {
            return;
        }

        try
        {
            var minute = Environment.TickCount64 / 60_000;
            lock (Gate)
            {
                if (minute != _minute)
                {
                    _minute = minute;
                    _lines = 0;
                }

                if (++_lines > LinesPerMinute)
                {
                    return;
                }
            }

            const int size = 1024;
            var line = stackalloc byte[size];
            var prefix = 1;
            ffmpeg.av_log_format_line2(context, level, format, arguments, line, size, &prefix);
            var text = Marshal.PtrToStringUTF8((IntPtr)line)?.TrimEnd();
            if (!string.IsNullOrEmpty(text))
            {
                Written++;
                Log.Warning($"FFmpeg: {text}");
            }
        }
        catch (Exception)
        {
            // nothing may go back into FFmpeg from here
        }
    }
}

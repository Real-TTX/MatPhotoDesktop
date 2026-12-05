using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ThixPhoto.Core.Models;

/// <summary>
/// What a person set on a video (the four video properties of the XMP sidecar, docs/FORMAT.md "Videos"): the range to show, the poster and whether the sound
/// is removed. The turn and the mirror live in <see cref="DevelopSettings.Rotation"/> / <see cref="DevelopSettings.FlipHorizontal"/>, as for photos. Times are
/// integer milliseconds from the first frame a player shows (the container's start time does not count).
/// </summary>
public sealed record VideoEdit
{
    /// <summary>Below this a range counts as none (both ends are ignored).</summary>
    public const int MinRangeMs = 100;

    public static readonly VideoEdit Empty = new();

    /// <summary>Anfang (0: from the first frame).</summary>
    public int TrimStartMs { get; init; }

    /// <summary>Ende, exclusive (null: to the end of the video).</summary>
    public int? TrimEndMs { get; init; }

    /// <summary>Titelbild (null: automatic, <see cref="PosterMs"/>).</summary>
    public int? PosterTimeMs { get; init; }

    /// <summary>Ton entfernt.</summary>
    public bool Mute { get; init; }

    public bool IsDefault => this == Empty;

    /// <summary>
    /// The range shown (reading rules 1 and 2): an end at or behind the duration means the duration, and a range shorter than <see cref="MinRangeMs"/> counts as
    /// none. A duration of 0 (not known yet) leaves the end open: <see cref="int.MaxValue"/>.
    /// </summary>
    public (int StartMs, int EndMs) Range(int durationMs)
    {
        var duration = durationMs > 0 ? durationMs : int.MaxValue;
        var end = TrimEndMs is { } trimEnd && trimEnd < duration ? trimEnd : duration;
        var start = Math.Max(0, TrimStartMs);
        return end - start < MinRangeMs ? (0, duration) : (start, end);
    }

    /// <summary>
    /// The poster that counts (reading rule 3): <see cref="PosterTimeMs"/> inside the range, else 1 s after the start when the range is longer than 2 s, else
    /// the start – untrimmed this is MatPhoto's rule.
    /// </summary>
    public int PosterMs(int durationMs)
    {
        var (start, end) = Range(durationMs);
        if (PosterTimeMs is { } poster && poster >= start && poster < end)
        {
            return poster;
        }

        return (long)end - start > 2000 ? start + 1000 : start;
    }

    /// <summary>
    /// The stamp of an edited video (empty: nothing edited): the first 12 hex characters of SHA-256 of <c>video-1|start|end|poster|mute|rotation|flip</c>. It
    /// marks "bearbeitet" and drives the filter "Bearbeitet".
    /// </summary>
    public string Stamp(int rotation, bool flip)
    {
        var quarters = ((rotation % 4) + 4) % 4;
        if (IsDefault && quarters == 0 && !flip)
        {
            return "";
        }

        var text = string.Join('|', "video-1", Ms(TrimStartMs), Ms(TrimEndMs), Ms(PosterTimeMs), Mute ? "1" : "0", quarters.ToString(CultureInfo.InvariantCulture),
            flip ? "1" : "0");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12];
    }

    private static string Ms(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";
}

/// <summary>
/// A change of a video's edit: the edit, turn and mirror the view shows now and those it started from (<see cref="From"/>) – only what the view changed goes
/// onto what the library has (another computer's change meanwhile stays); for MatPhoto only the changed fields are sent.
/// </summary>
public sealed record VideoEditChange(VideoEdit Edit, int Rotation, bool Flip, VideoEdit FromEdit, int FromRotation, bool FromFlip)
{
    /// <summary>This change put on what the library has.</summary>
    public (VideoEdit Edit, int Rotation, bool Flip) OnTo(VideoEdit edit, int rotation, bool flip) => (
        new VideoEdit
        {
            TrimStartMs = Edit.TrimStartMs != FromEdit.TrimStartMs ? Edit.TrimStartMs : edit.TrimStartMs,
            TrimEndMs = Edit.TrimEndMs != FromEdit.TrimEndMs ? Edit.TrimEndMs : edit.TrimEndMs,
            PosterTimeMs = Edit.PosterTimeMs != FromEdit.PosterTimeMs ? Edit.PosterTimeMs : edit.PosterTimeMs,
            Mute = Edit.Mute != FromEdit.Mute ? Edit.Mute : edit.Mute,
        },
        Rotation != FromRotation ? Rotation : rotation,
        Flip != FromFlip ? Flip : flip);
}

/// <summary>Where a lossless copy really starts (the keyframe at or before the range's start) and ends, in ms of the original.</summary>
public sealed record VideoCut(int StartMs, int EndMs);

/// <summary>What the library has after a video edit was written.</summary>
public sealed record VideoEditWritten(PhotoMarks Marks, DevelopSettings Develop, VideoEdit Edit, long SidecarModified);

/// <summary>
/// What the engine read from a video file (<see cref="Video.VideoProbe"/>): kept in the index per file (forgotten when it changes). <see cref="Width"/> ×
/// <see cref="Height"/> is the display size – the sample aspect ratio applied, then the file's own rotation –, the coded size is only used inside the engine.
/// </summary>
public sealed record VideoFacts
{
    /// <summary>The length from the first frame shown to the end of the last one.</summary>
    public int DurationMs { get; init; }

    public int CodedWidth { get; init; }

    public int CodedHeight { get; init; }

    /// <summary>Display width: SAR applied, then the file's rotation.</summary>
    public int Width { get; init; }

    /// <summary>Display height: SAR applied, then the file's rotation.</summary>
    public int Height { get; init; }

    public int SarNum { get; init; } = 1;

    public int SarDen { get; init; } = 1;

    /// <summary>The file's own rotation in quarter turns clockwise (0–3; the display matrix, a <c>rotate</c> tag).</summary>
    public int FileQuarters { get; init; }

    /// <summary>Frames per second (the stream's average; 0: not known).</summary>
    public double FrameRate { get; init; }

    /// <summary>FFmpeg's name of the video codec (<c>h263</c>, <c>h264</c>); null: no picture (an audio-only file).</summary>
    public string? VideoCodec { get; init; }

    /// <summary>FFmpeg's name of the audio codec (<c>amr_nb</c>); null: no sound.</summary>
    public string? AudioCodec { get; init; }

    public int AudioChannels { get; init; }

    public int AudioSampleRate { get; init; }

    /// <summary>FFmpeg's name of the container (<c>mov,mp4,m4a,3gp,3g2,mj2</c>).</summary>
    public string Container { get; init; } = "";

    /// <summary>The container's start time (an MTS starts at about 1.4 s): what second 0 subtracts.</summary>
    public int StartTimeMs { get; init; }

    /// <summary>The picture is interlaced (the engine deinterlaces it).</summary>
    public bool Interlaced { get; init; }

    /// <summary>The file could not be read (<see cref="Error"/> says why).</summary>
    public bool Failed { get; init; }

    public string? Error { get; init; }

    public bool HasVideo => VideoCodec is not null;

    public bool HasAudio => AudioCodec is not null;

    /// <summary>A failed reading.</summary>
    public static VideoFacts Failure(string error) => new() { Failed = true, Error = error };
}

using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Video;

/// <summary>What a video is (length, display size, rotation, codecs, frame rate, start time) without decoding a frame.</summary>
public static class VideoProbe
{
    /// <summary>
    /// The facts of a video; a file the engine cannot read (empty, cut off, no picture and no sound) gives <see cref="VideoFacts.Failure"/> with the reason.
    /// A read stopped by its deadline or cancellation throws (it says nothing about the file).
    /// </summary>
    public static VideoFacts Read(VideoInput input)
    {
        VideoSupport.EnsureAvailable();
        try
        {
            using var reader = new MediaReader(input, withAudio: false, threads: 1);
            return reader.Facts;
        }
        catch (VideoDecodeException exception) when (!input.IsStopped)
        {
            return VideoFacts.Failure(exception.Message);
        }
    }
}

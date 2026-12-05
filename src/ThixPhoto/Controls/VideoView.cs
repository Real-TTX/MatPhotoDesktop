using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ThixPhoto.Core.Video.Playback;

namespace ThixPhoto.Controls;

/// <summary>
/// The picture of the video page: the poster first (upright and turned as its tile), then the player's frames. A frame comes unturned (the SAR applied) and
/// is turned here – the file's own rotation plus the person's quarter turns, mirrored after the turn, like <c>DevelopEngine.ApplyGeometry</c> – by a
/// <see cref="LayoutTransformControl"/>, so the layout knows its upright size. The frames go into two <see cref="WriteableBitmap"/>s that take turns as the
/// source, so the one on the screen is never written.
/// </summary>
public sealed class VideoView : Panel
{
    private readonly Image _poster = new() { Stretch = Stretch.Uniform };
    private readonly Image _frame = new() { Stretch = Stretch.Uniform };
    private readonly LayoutTransformControl _turn = new();
    private readonly WriteableBitmap?[] _buffers = new WriteableBitmap?[2];
    private int _next;

    /// <summary>A poster this view owns (a preview made for it), disposed when another takes its place; the grid's cached ones are not its own.</summary>
    private Bitmap? _ownPoster;

    public VideoView()
    {
        RenderOptions.SetBitmapInterpolationMode(_poster, BitmapInterpolationMode.HighQuality);
        RenderOptions.SetBitmapInterpolationMode(_frame, BitmapInterpolationMode.HighQuality);
        _turn.Child = _frame;
        Children.Add(_poster);
        Children.Add(_turn);
        AutomationProperties.SetName(this, "Video");
        ClipToBounds = true;
    }

    /// <summary>The quarter turns clockwise the frames are shown with (the file's + the person's).</summary>
    public int Quarters { get; private set; }

    public bool IsMirrored { get; private set; }

    /// <summary>A frame of the player is on the screen (the poster is gone).</summary>
    public bool ShowsFrame => _frame.Source is not null;

    /// <summary>The time of the frame shown (−1: none yet).</summary>
    public int FrameTimeMs { get; private set; } = -1;

    /// <summary>The frames shown so far (tests).</summary>
    public int FramesShown { get; private set; }

    /// <summary>The size of a shown frame (unturned).</summary>
    public PixelSize FrameSize => _frame.Source is Bitmap bitmap ? bitmap.PixelSize : default;

    /// <summary>The turn of the frames (the poster is upright and turned already).</summary>
    public RotateTransform? Rotation => (_turn.LayoutTransform as TransformGroup)?.Children.OfType<RotateTransform>().FirstOrDefault();

    /// <param name="owned">The view owns the poster: it disposes it when another one replaces it or the view is cleared.</param>
    public void ShowPoster(Bitmap? poster, bool owned = false)
    {
        var old = _ownPoster;
        _poster.Source = poster;
        _ownPoster = owned ? poster : null;
        if (old is not null && !ReferenceEquals(old, poster))
        {
            old.Dispose();
        }

        _poster.IsVisible = _frame.Source is null;
    }

    /// <summary>The turn the frames get: the file's quarters plus the person's, mirrored after the turn.</summary>
    public void SetTurn(int quarters, bool mirrored)
    {
        Quarters = ((quarters % 4) + 4) % 4;
        IsMirrored = mirrored;
        _turn.LayoutTransform = new TransformGroup
        {
            // turned first, then mirrored (the order of DevelopEngine.ApplyGeometry): a transform group applies its children in order
            Children = { new RotateTransform(90 * Quarters), new ScaleTransform(mirrored ? -1 : 1, 1) },
        };
    }

    /// <summary>Copies a frame into the bitmap not on the screen and shows it (on the UI thread; the caller releases the frame).</summary>
    public unsafe void ShowFrame(VideoFrame frame)
    {
        var size = new PixelSize(frame.Width, frame.Height);
        var target = _buffers[_next];
        if (target is null || target.PixelSize != size)
        {
            // the bitmap replaced is not on the screen (the other one is): it goes now
            target?.Dispose();
            target = _buffers[_next] = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        }

        using (var buffer = target.Lock())
        {
            fixed (byte* pixels = frame.Pixels)
            {
                for (var y = 0; y < frame.Height; y++)
                {
                    Buffer.MemoryCopy(pixels + (long)y * frame.Stride, (byte*)buffer.Address + (long)y * buffer.RowBytes, buffer.RowBytes, Math.Min(frame.Stride, buffer.RowBytes));
                }
            }
        }

        _frame.Source = target;
        _frame.InvalidateVisual();
        _next = 1 - _next;
        _poster.IsVisible = false;
        FrameTimeMs = frame.TimeMs;
        FramesShown++;
    }

    /// <summary>Back to nothing (another video).</summary>
    public void Clear()
    {
        _frame.Source = null;
        ShowPoster(null);
        for (var index = 0; index < _buffers.Length; index++)
        {
            _buffers[index]?.Dispose();
            _buffers[index] = null;
        }

        _poster.IsVisible = true;
        FrameTimeMs = -1;
    }

    /// <summary>The size frames are wanted at: the view in pixels (the frames unturned), at most 2560.</summary>
    public (int Width, int Height) WantedFrameSize(double scaling)
    {
        var width = (int)Math.Ceiling(Bounds.Width * scaling);
        var height = (int)Math.Ceiling(Bounds.Height * scaling);
        return Quarters % 2 == 1 ? (height, width) : (width, height);
    }
}

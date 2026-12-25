using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using MatDesktop;
using MatPhoto.Core.Business;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Controls;

/// <summary>
/// The looks below the photo while "Verbessern" is open: the photo as it is and with seven looks, always the same ones in the same place (all of them are in the
/// gallery "Looks"). They share the room there is; when it is too narrow for them, the row scrolls (the mouse wheel too).
/// </summary>
internal sealed class LookStrip : UserControl
{
    /// <summary>The key of the photo without a look.</summary>
    public const string OriginalKey = "original";

    private const int PreviewEdge = 240;
    private const double MinTileWidth = 88;
    private const double MaxTileWidth = 132;

    private static readonly string[] Keys = ["auto", "crisp", "dramatic-sky", "golden-hour", "clear-view", "cinema", "bw-classic"];

    private readonly UniformGrid _row = new() { Rows = 1, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private long? _photoId;
    private CancellationTokenSource _drawing = new();

    public LookStrip()
    {
        Tiles =
        [
            new LookTile(new LookChoice(OriginalKey, "Original", "", T("Das Foto ohne Entwicklung.", "The photo without development."), DevelopSettings.Default)),
            .. Keys.Select(key => new LookTile(LookChoice.Of(LookService.Find(key)!))),
        ];
        foreach (var tile in Tiles)
        {
            // the longest word ("Dramatischer") fits into the narrowest tile
            tile.NameText.FontSize = MatTokens.Type.FsXs;
            tile.NameText.Margin = new Thickness(0, 4, 0, 0);
            tile.Padding = new Thickness(3, 4);
            tile.NameText.TextAlignment = TextAlignment.Center;
            tile.NameText.TextWrapping = TextWrapping.Wrap;
            tile.NameText.MaxLines = 2;
            tile.VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Top;
            tile.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            tile.Click += (_, _) => Chosen?.Invoke(this, tile.Choice);
            _row.Children.Add(tile);
        }

        _scroll.Content = _row;
        _scroll.PointerWheelChanged += (_, e) =>
        {
            var room = _scroll.Extent.Width - _scroll.Viewport.Width;
            if (room > 0 && e.Delta.Y != 0)
            {
                _scroll.Offset = new Vector(Math.Clamp(_scroll.Offset.X - e.Delta.Y * MinTileWidth, 0, room), 0);
                e.Handled = true;
            }
        };
        Content = _scroll;
        SizeChanged += (_, e) => ShareRoom(e.NewSize.Width);
        ShareRoom(0);
    }

    /// <summary>A look was clicked (<see cref="OriginalKey"/>: the photo without one).</summary>
    public event EventHandler<LookChoice>? Chosen;

    /// <summary>The tiles in their order, the photo without a look first.</summary>
    internal IReadOnlyList<LookTile> Tiles { get; }

    /// <summary>
    /// Marks the look the photo has: the one put on (<paramref name="look"/>, at any strength), else the one whose tone the settings are – also after the photo
    /// was opened again or a step was undone.
    /// </summary>
    public void ShowActive(LookChoice? look, DevelopSettings settings)
    {
        var tone = settings.ToneOnly();
        foreach (var tile in Tiles)
        {
            tile.IsActive = look is not null ? tile.Choice.Key == look.Key : DevelopService.Validate(tile.Choice.Settings) == tone;
        }
    }

    /// <summary>Draws the looks on the photo (its crop and turn); of a photo shown meanwhile only the newest is drawn.</summary>
    public async Task ShowAsync(PhotoRecord photo, DevelopSettings current)
    {
        if (_photoId != photo.Id)
        {
            // never the photo before under the names of the looks
            Clear();
            _photoId = photo.Id;
        }

        _drawing.Cancel();
        var drawing = _drawing = new CancellationTokenSource();

        try
        {
            var previews = await LookService.RenderPreviewsAsync(photo, current, [.. Tiles.Select(tile => tile.Choice.Settings)], PreviewEdge, drawing.Token);
            foreach (var (tile, image) in Tiles.Zip(previews.Images))
            {
                if (!drawing.IsCancellationRequested)
                {
                    tile.Picture = PhotoImages.ToBitmap(image);
                }

                image.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            // another photo, or another crop or turn of this one, is drawn instead
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BusinessException or Core.Platform.StorageException
                                              or Core.Imaging.ImageDecodeException or InvalidOperationException)
        {
            // the photo cannot be read: the view says so over it, the looks stay without a picture
            Log.Warning($"Looks of {photo.Path}: {exception.Message}");
        }
    }

    /// <summary>Another photo is shown: the pictures of the one before go.</summary>
    public void Clear()
    {
        _drawing.Cancel();
        _photoId = null;
        foreach (var tile in Tiles)
        {
            tile.Picture = null;
        }
    }

    private void ShareRoom(double width)
    {
        var tileWidth = Math.Clamp(Math.Floor(width / Tiles.Count), MinTileWidth, MaxTileWidth);
        _row.Width = tileWidth * Tiles.Count;
        foreach (var tile in Tiles)
        {
            // about the shape of a photo
            tile.PictureHeight = Math.Round(tileWidth * 0.6);
        }
    }
}

using SkiaSharp;

namespace ThixPhoto.Tests;

/// <summary>A phone's folder for the rules of the inbox: two photos of a day, a screenshot, two receipts WhatsApp sent (tall, in its folder). Core and UI tests share it.</summary>
internal static class InboxCard
{
    public static string Write(string card)
    {
        Directory.CreateDirectory(Path.Combine(card, "WhatsApp Images"));
        Picture(Path.Combine(card, "IMG_20250503_120000.jpg"), 800, 600, SKColors.SteelBlue, SKEncodedImageFormat.Jpeg);
        Picture(Path.Combine(card, "IMG_20250503_121500.jpg"), 800, 600, SKColors.SeaGreen, SKEncodedImageFormat.Jpeg);
        Picture(Path.Combine(card, "Screenshot_20250504-091500.png"), 590, 1278, SKColors.WhiteSmoke, SKEncodedImageFormat.Png);
        Picture(Path.Combine(card, "WhatsApp Images", "IMG-20250503-WA0001.jpg"), 600, 1500, SKColors.Beige, SKEncodedImageFormat.Jpeg);
        Picture(Path.Combine(card, "WhatsApp Images", "IMG-20250503-WA0002.jpg"), 620, 1500, SKColors.Linen, SKEncodedImageFormat.Jpeg);
        return card;
    }

    private static void Picture(string path, int width, int height, SKColor colour, SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(colour);
            using var paint = new SKPaint { Color = SKColors.DimGray };
            canvas.DrawRect(width / 10f, height / 10f, width / 2f, height / 20f, paint);
        }

        using var data = bitmap.Encode(format, 90);
        File.WriteAllBytes(path, data.ToArray());
    }
}

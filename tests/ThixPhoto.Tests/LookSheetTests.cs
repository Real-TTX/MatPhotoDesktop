using SkiaSharp;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Imaging;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Tests;

/// <summary>
/// A contact sheet of the looks and tools for the eye – only when asked for: <c>THIXPHOTO_LOOK_SHEET=&lt;folder&gt;</c> writes one PNG per sample photo with the
/// original, every look and every tool of its own. CI never runs it; run it after changing the engine or a look.
/// </summary>
public sealed class LookSheetTests : IDisposable
{
    private static readonly string? Folder = Environment.GetEnvironmentVariable("THIXPHOTO_LOOK_SHEET");

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [SheetFact]
    public void Every_look_and_tool_on_four_samples()
    {
        var samples = _data.Samples(width: 900);
        Directory.CreateDirectory(Folder!);
        var tools = new (string Name, DevelopSettings Settings)[]
        {
            ("Verstärken 80", new DevelopSettings { Enhance = 80 }),
            ("Struktur 60", new DevelopSettings { Texture = 60 }),
            ("Himmel 80", new DevelopSettings { Sky = 80 }),
            ("Goldene Stunde 80", new DevelopSettings { GoldenHour = 80 }),
            ("Laub 80", new DevelopSettings { Foliage = 80 }),
            ("Leuchten 70", new DevelopSettings { Glow = 70 }),
            ("Tonung Kino", new DevelopSettings { ShadowHue = 190, ShadowSaturation = 60, HighlightHue = 32, HighlightSaturation = 50 }),
            ("Korn 60", new DevelopSettings { Grain = 60 }),
            ("Rauschen 80", new DevelopSettings { NoiseReduction = 80, ColorNoiseReduction = 80 }),
        };
        var entries = new List<(string Name, DevelopSettings Settings)> { ("Original", DevelopSettings.Default) };
        entries.AddRange(tools);
        entries.AddRange(LookService.All.Select(look => ($"{look.Group} › {look.Name}", look.Settings)));
        foreach (var file in new[] { "2024/2024.07.14 Sommer am See/IMG_2052.JPG", "2024/2024.12.24 Weihnachten/DSC_0815.JPG",
                     "2025/2025.05.03 Wanderung im Harz/P1050117.JPG", "2026/2026.03.08 Städtetrip Lissabon/PXL_20260308_191200.jpg" })
        {
            using var source = ImageDecoder.Decode(Path.Combine(samples, file.Replace('/', Path.DirectorySeparatorChar)), 360);
            const int columns = 6;
            var cellWidth = source.Width + 8;
            var cellHeight = source.Height + 26;
            var rows = (entries.Count + columns - 1) / columns;
            using var sheet = new SKBitmap(cellWidth * columns, cellHeight * rows);
            using var canvas = new SKCanvas(sheet);
            canvas.Clear(new SKColor(30, 30, 34));
            using var font = new SKPaint { Color = SKColors.White, TextSize = 13, IsAntialias = true };
            for (var index = 0; index < entries.Count; index++)
            {
                using var developed = DevelopEngine.Render(source, DevelopService.Validate(entries[index].Settings));
                var x = index % columns * cellWidth + 4;
                var y = index / columns * cellHeight + 4;
                canvas.DrawBitmap(developed, x, y);
                canvas.DrawText(entries[index].Name, x, y + source.Height + 16, font);
            }

            using var image = SKImage.FromBitmap(sheet);
            using var data = image.Encode(SKEncodedImageFormat.Png, 90);
            File.WriteAllBytes(Path.Combine(Folder!, Path.GetFileNameWithoutExtension(file) + ".png"), data.ToArray());
        }
    }

    private sealed class SheetFactAttribute : FactAttribute
    {
        public SheetFactAttribute()
        {
            if (string.IsNullOrEmpty(Folder))
            {
                Skip = "no folder for the contact sheet (THIXPHOTO_LOOK_SHEET)";
            }
        }
    }
}


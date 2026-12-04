using SkiaSharp;
using ThixPhoto.Core.Faces;

namespace ThixPhoto.Tests;

/// <summary>
/// The recognition of faces (the port of MatPhoto's engine): the geometry (the similarity onto the template, the grid of the detector, the boxes that overlap),
/// the grouping (a new face goes to the person of the most alike face, "not this person" is respected), and – with <c>THIXPHOTO_FACE_MODELS</c> set to a folder
/// with the two models (MatPhoto's <c>node scripts/models.js</c> puts them into <c>src/MatPhoto/models</c>) – the models themselves.
/// </summary>
public sealed class FaceTests
{
    private static string? Models => Environment.GetEnvironmentVariable("THIXPHOTO_FACE_MODELS");

    [Fact]
    public void The_similarity_brings_the_points_onto_the_template()
    {
        // the template turned by 30°, scaled by 2 and shifted: the similarity must undo exactly that
        (float X, float Y)[] template = [(38.2946f, 51.6963f), (73.5318f, 51.5014f), (56.0252f, 71.7366f), (41.5493f, 92.3655f), (70.7299f, 92.2041f)];
        var angle = MathF.PI / 6;
        var moved = template.Select(p => (X: 2 * (p.X * MathF.Cos(angle) - p.Y * MathF.Sin(angle)) + 100, Y: 2 * (p.X * MathF.Sin(angle) + p.Y * MathF.Cos(angle)) + 40)).ToArray();
        var (a, b, tx, ty) = FaceEngine.Similarity(moved, template);
        for (var i = 0; i < template.Length; i++)
        {
            Assert.InRange(a * moved[i].X - b * moved[i].Y + tx, template[i].X - 0.01f, template[i].X + 0.01f);
            Assert.InRange(b * moved[i].X + a * moved[i].Y + ty, template[i].Y - 0.01f, template[i].Y + 0.01f);
        }
    }

    [Fact]
    public void Boxes_that_overlap_keep_the_surest()
    {
        var points = new (float, float)[5];
        var kept = FaceEngine.Suppress([new(10, 10, 100, 100, 0.9f, points), new(15, 12, 100, 100, 0.95f, points), new(300, 300, 80, 80, 0.85f, points)], 0.3f);
        Assert.Equal([0.95f, 0.85f], kept.Select(k => k.Score));
    }

    [Fact]
    public void The_detector_reads_its_grid()
    {
        // one cell of the stride 32 (row 2, column 3) is sure: a face of 64 × 64 around the centre of that cell
        var cells = (640 / 32) * (640 / 32);
        var cls = new float[cells];
        var obj = new float[cells];
        var box = new float[cells * 4];
        var kps = new float[cells * 10];
        var idx = 2 * 20 + 3;
        cls[idx] = 1;
        obj[idx] = 0.81f;
        box[idx * 4] = 0.5f;
        box[idx * 4 + 1] = 0.5f;
        box[idx * 4 + 2] = MathF.Log(2);
        box[idx * 4 + 3] = MathF.Log(2);
        var face = Assert.Single(FaceEngine.Decode([(32, cls, obj, box, kps)], 0.8f));
        Assert.Equal(0.9f, face.Score, 3);
        Assert.Equal(3.5f * 32 - 32, face.X, 3);
        Assert.Equal(2.5f * 32 - 32, face.Y, 3);
        Assert.Equal(64, face.Width, 3);
        Assert.Equal((3 * 32f, 2 * 32f), face.Landmarks[0]);
    }

    [Fact]
    public void The_pixels_go_to_the_detector_as_rgb_in_their_order()
    {
        using var bitmap = new SKBitmap(2, 1, SKColorType.Bgra8888, SKAlphaType.Premul);
        bitmap.SetPixel(0, 0, new SKColor(10, 20, 30));
        bitmap.SetPixel(1, 0, new SKColor(200, 100, 50));
        Assert.Equal([10, 20, 30, 200, 100, 50], FaceEngine.Rgb(bitmap));
    }

    [Fact]
    public void Alike_faces_become_a_person_and_a_new_face_joins_its_person()
    {
        var random = new Random(3);
        float[] Somebody() => FaceEngine.Normalize(Enumerable.Range(0, 128).Select(_ => (float)(random.NextDouble() - 0.5)).ToArray());
        float[] Near(float[] centre) => FaceEngine.Normalize(centre.Select(v => v + (float)(random.NextDouble() - 0.5) * 0.04f).ToArray());
        var anna = Somebody();
        var ben = Somebody();
        var faces = new List<GroupFace>
        {
            new(1, null, Near(anna)), new(2, null, Near(anna)), new(3, null, Near(anna)),
            new(4, null, Near(ben)), new(5, null, Near(ben)), // only two: Ben waits
            new(6, 70, Near(anna), Confirmed: true),           // Anna is a person already (number 70)
            new(7, null, Somebody(), Ignored: true),
        };

        var changes = FaceGrouping.Group(faces, [1, 2, 3, 4, 5, 7], new HashSet<(long, long)>());
        Assert.Equal(70, changes[1]);
        Assert.Equal(70, changes[2]);
        Assert.Equal(70, changes[3]);
        Assert.False(changes.ContainsKey(4));
        Assert.False(changes.ContainsKey(7));

        // a third face of Ben: now he is a new person (a negative number), all three of them
        faces.Add(new GroupFace(8, null, Near(ben)));
        var next = FaceGrouping.Group(faces, [8], new HashSet<(long, long)>());
        Assert.Equal(3, next.Count);
        Assert.True(next[8] < 0);
        Assert.Equal(next[8], next[4]);
        Assert.Equal(next[8], next[5]);

        // a face that is "not Anna" does not go to her
        Assert.Empty(FaceGrouping.Group([new(1, null, Near(anna)), new(6, 70, Near(anna))], [1], new HashSet<(long, long)> { (1, 70) }));
    }

    [Fact]
    public void A_child_joins_the_grown_up_through_the_most_alike_face_not_the_average()
    {
        // the person is the grown-up (three faces) and a teenager between; the child is alike only to the teenager
        var random = new Random(7);
        float[] Somebody() => FaceEngine.Normalize(Enumerable.Range(0, 128).Select(_ => (float)(random.NextDouble() - 0.5)).ToArray());
        float[] Mix(float[] a, float[] b, float t) => FaceEngine.Normalize(a.Zip(b, (x, y) => x * (1 - t) + y * t).ToArray());
        var adult = Somebody();
        var child = Somebody();
        var teen = Mix(adult, child, 0.5f);
        var faces = new List<GroupFace>
        {
            new(1, 9, Mix(adult, Somebody(), 0.2f), Confirmed: true), new(2, 9, Mix(adult, Somebody(), 0.2f), Confirmed: true),
            new(3, 9, Mix(adult, Somebody(), 0.2f), Confirmed: true), new(4, 9, teen, Confirmed: true),
            new(5, null, Mix(child, teen, 0.3f)),
        };
        Assert.True(FaceGrouping.Dot(faces[4].Embedding, adult) < FaceGrouping.SamePerson, "the child is not alike the grown-up itself");
        Assert.Equal(9, FaceGrouping.Group(faces, [5], new HashSet<(long, long)>())[5]);
    }

    [Fact]
    public void A_picture_without_a_face_has_none_and_the_models_load()
    {
        if (Models is not { } folder)
        {
            return; // the models are not there
        }

        using var engine = new FaceEngine(folder);
        Assert.True(engine.IsAvailable);
        using var bitmap = new SKBitmap(800, 600);
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint { Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(800, 600), [new SKColor(0xFF, 0x80, 0x40), new SKColor(0x20, 0x40, 0xA0)], SKShaderTileMode.Clamp) })
        {
            canvas.DrawRect(0, 0, 800, 600, paint);
        }

        Assert.Empty(engine.Analyze(bitmap));
    }
}

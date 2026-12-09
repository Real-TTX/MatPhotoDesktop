using System.Diagnostics;
using System.Text;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Tests;

/// <summary>
/// The AI against a real service – only when asked for: <c>THIXPHOTO_REAL_AI=http://localhost:11434/v1</c> (Ollama; LM Studio and the others the same way),
/// <c>THIXPHOTO_REAL_AI_VISION</c> (default gemma3), <c>THIXPHOTO_REAL_AI_EMBEDDING</c> (default embeddinggemma), <c>THIXPHOTO_REAL_AI_REPORT</c> (a file for
/// what the model wrote and what the searches found, with the similarities) and <c>THIXPHOTO_REAL_AI_LIBRARY</c> (a folder for the described samples that
/// stays: a second run only searches). CI never runs it.
/// </summary>
public sealed class RealAiTests : IDisposable
{
    private static readonly string? Endpoint = Environment.GetEnvironmentVariable("THIXPHOTO_REAL_AI");

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [RealAiFact]
    public async Task A_real_model_describes_the_samples_and_the_search_finds_them_by_meaning()
    {
        var library = Environment.GetEnvironmentVariable("THIXPHOTO_REAL_AI_LIBRARY") is { Length: > 0 } kept ? kept : Path.Combine(_data.Folder, "Bibliothek");
        if (!Directory.Exists(library))
        {
            Core.Business.SamplePhotos.Write(library, 1024);
        }

        await TestData.OpenFolderAsync(library);
        AiService.Save(new AiSettings
        {
            IsEnabled = true,
            Endpoint = Endpoint!,
            VisionModel = Environment.GetEnvironmentVariable("THIXPHOTO_REAL_AI_VISION") ?? "gemma3",
            EmbeddingModel = Environment.GetEnvironmentVariable("THIXPHOTO_REAL_AI_EMBEDDING") ?? "embeddinggemma",
        });
        var check = await AiService.CheckAsync(AiService.Settings);
        Assert.True(check.HasVisionModel && check.HasEmbeddingModel, $"the service has: {string.Join(", ", check.Models)}");

        var report = new StringBuilder($"{AiService.Settings.VisionModel} + {AiService.Settings.EmbeddingModel} at {Endpoint}\n\n");
        var photos = CatalogService.Query(new PhotoQuery { Sort = PhotoSort.OldestFirst }).Items;
        var failed = 0;
        foreach (var photo in photos.Where(photo => photo.Marks.Caption.Length == 0))
        {
            var watch = Stopwatch.StartNew();
            var result = await AiService.DescribeAsync([photo.Id]);
            var marks = CatalogService.Find(photo.Id)!.Marks;
            failed += result.Failed;
            report.Append($"{photo.AlbumPath}/{photo.FileName} ({watch.Elapsed.TotalSeconds:0.0} s){(result.Failed > 0 ? " FAILED " + result.Errors[0] : "")}\n")
                .Append($"  Titel: {marks.Title}\n  Beschreibung: {marks.Caption}\n  Stichwörter: {string.Join(", ", marks.Keywords)}\n\n");
        }

        foreach (var photo in CatalogService.Query(new PhotoQuery { Sort = PhotoSort.OldestFirst }).Items)
        {
            report.Append($"{photo.FileName,-26} {photo.Marks.Title} – {string.Join(", ", photo.Marks.Keywords)}\n");
        }

        foreach (var search in new[] { "Wasser", "baden", "Schnee", "Wald", "Sonnenuntergang", "Abendstimmung am Meer", "Bäume", "Mondnacht", "Urlaub am Strand" })
        {
            var watch = Stopwatch.StartNew();
            var found = await AiService.SearchAsync(new PhotoQuery { Filter = new PhotoFilter { Search = search } });
            var (ranked, cut) = await AiService.RankAsync(new PhotoQuery { Filter = new PhotoFilter { Search = search } }, CancellationToken.None);
            report.Append($"\nSuche „{search}“ ({watch.Elapsed.TotalSeconds:0.0} s): {found.Count} Treffer, Schnitt {cut:0.000}\n");
            foreach (var match in ranked.Take(10))
            {
                report.Append($"  {(found.Contains(match.Photo) ? "✓" : " ")} {match.Score:0.000}{(match.IsPlainMatch ? " (Wort)" : "")}  {match.Photo.FileName,-26} {match.Photo.AlbumPath}\n");
            }
        }

        if (Environment.GetEnvironmentVariable("THIXPHOTO_REAL_AI_REPORT") is { Length: > 0 } file)
        {
            await File.WriteAllTextAsync(file, report.ToString());
        }

        Assert.Equal(0, failed);
        Assert.All(CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items, photo => Assert.NotEmpty(photo.Marks.Keywords));
    }

    private sealed class RealAiFactAttribute : FactAttribute
    {
        public RealAiFactAttribute()
        {
            if (string.IsNullOrEmpty(Endpoint))
            {
                Skip = "no real AI service (THIXPHOTO_REAL_AI)";
            }
        }
    }
}

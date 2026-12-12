using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Tests;

/// <summary>
/// Work under way while another library is opened: two libraries of the same sample photos have the same ids in their indexes, so work that took its ids
/// from one library and asked for the open one later wrote titles, descriptions and keywords into the photos of the other one. Work belongs to the library it
/// started in (<see cref="LibraryService.RunInAsync"/>): it ends with that library and never writes into another.
/// </summary>
public sealed class LibrarySwitchTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task A_description_the_ai_answers_after_another_library_was_opened_never_lands_in_that_library()
    {
        var (first, second, secondFolder) = await TwoLibrariesAsync();
        var gate = new TaskCompletionSource();
        var ai = UseAi();
        ai.Gate = gate.Task;
        await LibraryService.OpenAsync(first.Id);
        var id = TestData.Photo("IMG_2047.JPG").Id;

        var describing = AiService.DescribeAsync([id]);
        await WaitUntilAsync(() => ai.Prompts.Count == 1);
        await LibraryService.OpenAsync(second.Id);
        gate.SetResult();
        await Settle(describing);

        AssertUntouched(secondFolder);
        Assert.NotNull(CatalogService.Find(id)); // the id is a photo here too (which one, the order of the scan says): the reason it went into the wrong one
    }

    [Fact]
    public async Task The_background_description_of_an_import_never_lands_in_the_library_opened_meanwhile()
    {
        var (first, second, secondFolder) = await TwoLibrariesAsync();
        var gate = new TaskCompletionSource();
        var ai = UseAi();
        ai.Gate = gate.Task;
        AiService.Save(AiService.Settings with { DescribesImports = true });
        SettingsService.Update(settings => settings with { ImportSkipsDuplicates = false });
        await LibraryService.OpenAsync(first.Id);
        var card = Path.Combine(_data.Folder, "Karte");
        Directory.CreateDirectory(card);
        File.Copy(Path.Combine(secondFolder, "2024", "2024.07.14 Sommer am See", "IMG_2052.JPG"), Path.Combine(card, "IMG_7001.JPG"));
        var plan = await ImportService.AnalyzeAsync(card);

        var result = await ImportService.RunAsync(plan, move: false);
        Assert.Equal(1, result.DescribedLater);
        await WaitUntilAsync(() => ai.Prompts.Count == 1);
        await LibraryService.OpenAsync(second.Id);
        gate.SetResult();
        await AiService.WaitForBackgroundAsync();

        AssertUntouched(secondFolder);
    }

    [Fact]
    public async Task A_change_of_photos_chosen_in_one_library_does_nothing_once_another_library_is_open()
    {
        var (first, second, secondFolder) = await TwoLibrariesAsync();
        await LibraryService.OpenAsync(first.Id);
        IReadOnlyCollection<long> ids = [TestData.Photo("IMG_2047.JPG").Id];

        // as the grid's photos and the panel's title field are still the library's before while the next one opens
        await LibraryService.OpenAsync(second.Id);
        await Assert.ThrowsAsync<LibraryClosedException>(() => LibraryService.RunInAsync(first.Id, () => CatalogService.AddKeywordAsync(ids, "Falsch")));
        await Assert.ThrowsAsync<LibraryClosedException>(() => LibraryService.RunInAsync(first.Id,
            () => CatalogService.SetDescriptionAsync(ids, "Falscher Titel", "", "", "", onlyFilled: true)));
        AssertUntouched(secondFolder);

        // in the library it belongs to, the same change is written
        await LibraryService.RunInAsync(second.Id, () => CatalogService.AddKeywordAsync(ids, "Richtig"));
        Assert.Contains("Richtig", CatalogService.Find(ids.Single())!.Marks.Keywords);
    }

    [Fact]
    public async Task Work_bound_to_a_library_ends_when_another_library_opens_meanwhile()
    {
        var (first, second, secondFolder) = await TwoLibrariesAsync();
        await LibraryService.OpenAsync(first.Id);
        IReadOnlyCollection<long> ids = [TestData.Photo("IMG_2047.JPG").Id];
        var opened = new TaskCompletionSource();

        var work = LibraryService.RunInAsync(first.Id, async () =>
        {
            // the switch comes while the work waits (a NAS, a model): what it does after it never goes to the library opened
            await opened.Task;
            await CatalogService.SetDescriptionAsync(ids, "Falscher Titel", "", "", "", onlyFilled: true);
        });
        await LibraryService.OpenAsync(second.Id);
        opened.SetResult();

        await Assert.ThrowsAsync<LibraryClosedException>(() => work);
        AssertUntouched(secondFolder);
    }

    /// <summary>Two folder libraries of the same sample photos (the same ids in both indexes), both read once; none open.</summary>
    private async Task<(Library First, Library Second, string SecondFolder)> TwoLibrariesAsync()
    {
        var first = await TestData.OpenFolderAsync(_data.Samples("Erste"), "Erste");
        var secondFolder = _data.Samples("Zweite");

        // one photo more than the first: the photo the first one imports later has its id here too
        var lake = Path.Combine(secondFolder, "2024", "2024.07.14 Sommer am See");
        File.Copy(Path.Combine(lake, "IMG_2060.JPG"), Path.Combine(lake, "IMG_7009.JPG"));
        var second = await TestData.OpenFolderAsync(secondFolder, "Zweite");
        LibraryService.Close();
        return (first, second, secondFolder);
    }

    /// <summary>No photo of the second library has the AI's texts or a word of the tests – in its sidecars and in the index.</summary>
    private static void AssertUntouched(string secondFolder)
    {
        foreach (var sidecar in Directory.EnumerateFiles(secondFolder, "*.xmp", SearchOption.AllDirectories))
        {
            var xmp = File.ReadAllText(sidecar);
            Assert.DoesNotContain("Badesee im Sommer", xmp, StringComparison.Ordinal);
            Assert.DoesNotContain("Falsch", xmp, StringComparison.Ordinal);
        }

        if (LibraryService.Current?.FolderPath == secondFolder)
        {
            Assert.All(CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items, photo =>
            {
                Assert.NotEqual("Badesee im Sommer", photo.Marks.Title);
                Assert.NotEqual("Falscher Titel", photo.Marks.Title);
                Assert.DoesNotContain("Falsch", photo.Marks.Keywords);
            });
        }
    }

    private static FakeAi UseAi()
    {
        var ai = new FakeAi();
        AiClient.HandlerFactory = () => ai;
        AiService.Save(new AiSettings { IsEnabled = true, VisionModel = "gemma3", EmbeddingModel = "" });
        return ai;
    }

    /// <summary>Lets the work end – it may end with the library it belonged to (closed), never with an error of its own.</summary>
    private static async Task Settle(Task work)
    {
        try
        {
            await work;
        }
        catch (LibraryClosedException)
        {
            // the library it belonged to was closed
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "waited 10 s");
            await Task.Delay(20);
        }
    }
}

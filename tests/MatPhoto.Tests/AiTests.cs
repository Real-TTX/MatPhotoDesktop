using System.Net;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Tests;

/// <summary>
/// The local AI against <see cref="FakeAi"/> (the OpenAI API of Ollama and LM Studio): photos described into their XMP files, what a person wrote kept, the
/// search by meaning, the background after an import, the key of a service, errors a person can act on and the policy that switches it all off.
/// </summary>
public sealed class AiTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task Describing_writes_title_description_and_keywords_into_the_xmp_of_the_photo()
    {
        var folder = _data.Samples(width: 1400);
        await TestData.OpenFolderAsync(folder);
        var ai = UseAi();

        var result = await AiService.DescribeAsync([TestData.Photo("IMG_2047.JPG").Id]);

        Assert.Equal((1, 0, 0), (result.Described, result.Skipped, result.Failed));
        var photo = TestData.Photo("IMG_2047.JPG");
        Assert.Equal("Badesee im Sommer", photo.Marks.Title);
        Assert.Equal("Ein See mit klarem Wasser und grünem Ufer an einem sonnigen Tag.", photo.Marks.Caption);
        Assert.Equal(["See", "Sommer", "Wasser", "Ufer"], photo.Marks.Keywords); // beside the ones it had, none twice

        // the files are the truth: every other program reads it from the sidecar
        var xmp = File.ReadAllText(LibraryLayout.SidecarOf(Path.Combine(folder, "2024", "2024.07.14 Sommer am See", "IMG_2047.JPG")));
        Assert.Contains("Badesee im Sommer", xmp, StringComparison.Ordinal);
        Assert.Contains("Wasser", xmp, StringComparison.Ordinal);

        // the model saw the photo small, in German, with the album as a hint – and the search by meaning knows the new text at once
        Assert.True(ai.PictureEdges.Single() <= AiService.PictureEdge);
        Assert.Contains("Sommer am See", ai.Prompts.Single(), StringComparison.Ordinal);
        Assert.Contains("Stichwörter auf Deutsch", ai.Prompts.Single(), StringComparison.Ordinal);
        Assert.Contains(ai.Embedded, text => text.StartsWith("title: none | text: Badesee im Sommer. ", StringComparison.Ordinal)); // as embeddinggemma wants a text found by a search
    }

    [Fact]
    public async Task What_a_person_wrote_stays_unless_the_settings_say_otherwise()
    {
        await TestData.OpenFolderAsync(_data.Samples());
        UseAi(search: false);
        var id = TestData.Photo("IMG_2041.JPG").Id; // "Morgens am Steg", See, Sommer

        await AiService.DescribeAsync([id]);
        var photo = TestData.Photo("IMG_2041.JPG");
        Assert.Equal("Morgens am Steg", photo.Marks.Title);
        Assert.Equal("Ein See mit klarem Wasser und grünem Ufer an einem sonnigen Tag.", photo.Marks.Caption);
        Assert.Equal(["See", "Sommer", "Wasser", "Ufer"], photo.Marks.Keywords);

        // a keyword it has already in a hierarchy is not added again
        await CatalogService.ChangeMarksAsync([id], marks => marks with { Keywords = ["Natur|Gewässer|See"] });
        await AiService.DescribeAsync([id]);
        Assert.Equal(["Natur|Gewässer|See", "Wasser", "Sommer", "Ufer"], TestData.Photo("IMG_2041.JPG").Marks.Keywords);

        await CatalogService.ChangeMarksAsync([id], marks => marks with { Caption = "Von Anna", Keywords = ["Steg"] });
        AiService.Save(AiService.Settings with { OnlyEmptyFields = false, WritesDescription = false, KeywordMode = AiKeywordMode.Replace });
        await AiService.DescribeAsync([id]);

        photo = TestData.Photo("IMG_2041.JPG");
        Assert.Equal("Badesee im Sommer", photo.Marks.Title);
        Assert.Equal("Von Anna", photo.Marks.Caption);
        Assert.Equal(["See", "Wasser", "Sommer", "Ufer"], photo.Marks.Keywords);
    }

    [Fact]
    public async Task The_search_by_meaning_finds_bathing_at_the_lake_and_the_sea_but_not_in_the_snow()
    {
        await TestData.OpenFolderAsync(_data.Samples());
        var ai = UseAi();
        var all = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.Select(photo => photo.Id).ToList();
        var described = await AiService.DescribeAsync(all);
        Assert.Equal(0, described.Failed);

        var found = await AiService.SearchAsync(new PhotoQuery { Filter = new PhotoFilter { Search = "baden" } });

        // no photo has the word, but the lake comes first, the sea after it, the snow and the forest not at all
        Assert.Empty(CatalogService.Query(new PhotoQuery { Filter = new PhotoFilter { Search = "baden" } }).Items);
        Assert.Equal(7, found.Count);
        Assert.All(found.Take(4), photo => Assert.Equal("2024/2024.07.14 Sommer am See", photo.AlbumPath));
        Assert.All(found.Skip(4), photo => Assert.Equal("2026/2026.03.08 Städtetrip Lissabon", photo.AlbumPath));

        // the filters of the view still apply
        var favorites = await AiService.SearchAsync(new PhotoQuery { Scope = PhotoScope.Favorites, Filter = new PhotoFilter { Search = "baden" } });
        Assert.Equal(["IMG_2047.JPG", "IMG_2060.JPG"], favorites.Select(photo => photo.FileName).Order());

        // a word that is in a text counts as well
        Assert.Equal("IMG_2041.JPG", (await AiService.SearchAsync(new PhotoQuery { Filter = new PhotoFilter { Search = "Steg" } }))[0].FileName);

        // the vectors are made once; a changed text makes a new one for that photo only
        await AiService.SearchAsync(new PhotoQuery { Filter = new PhotoFilter { Search = "baden" } });
        var embedded = ai.Embedded.Count;
        await AiService.SearchAsync(new PhotoQuery { Filter = new PhotoFilter { Search = "baden" } });
        Assert.Equal(embedded, ai.Embedded.Count);
        await CatalogService.ChangeMarksAsync([TestData.Photo("DSC_0815.JPG").Id], marks => marks with { Title = "Eisbaden im See" });
        var withBath = await AiService.SearchAsync(new PhotoQuery { Filter = new PhotoFilter { Search = "baden" } });
        Assert.Equal(embedded + 1, ai.Embedded.Count);
        Assert.Contains(withBath, photo => photo.FileName == "DSC_0815.JPG");
    }

    [Fact]
    public async Task Answers_around_their_json_are_read_and_answers_without_one_are_counted()
    {
        var answer = AiService.Parse("Klar!\n```json\n{\"title\": \"Steg\\nam See\", \"description\": \"Ein Steg.\", \"keywords\": \"See, Steg, see, Holz.\"}\n```");
        Assert.Equal(("Steg am See", "Ein Steg."), (answer.Title, answer.Description));
        Assert.Equal(["See", "Steg", "Holz"], answer.Keywords);
        Assert.Throws<BusinessException>(() => AiService.Parse("Ich sehe einen See."));
        Assert.Throws<BusinessException>(() => AiService.Parse("{}"));

        // JSON a little off (a comment, commas at the end, a second object after it) is read; broken JSON is a German message, not the parser's
        var loose = AiService.Parse("{\"title\": \"Steg\", // kurz\n \"keywords\": [\"See\", \"Steg\",],} oder: {\"title\": \"Holz\"}");
        Assert.Equal(("Steg", 2), (loose.Title, loose.Keywords.Count));
        Assert.Contains("kein lesbares JSON", Assert.Throws<BusinessException>(() => AiService.Parse("{\"title\": \"Steg\", \"keywords\": [")).Message,
            StringComparison.Ordinal);

        await TestData.OpenFolderAsync(_data.Samples());
        var ai = UseAi(search: false);
        ai.Answer = prompt => prompt.Contains("Weihnachten", StringComparison.Ordinal) ? "Das kann ich leider nicht sagen." : null;
        var all = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.Select(photo => photo.Id).ToList();

        var result = await AiService.DescribeAsync(all);

        Assert.Equal(3, result.Failed);
        Assert.Equal(all.Count - 3, result.Described + result.Skipped);
        Assert.Contains("kein JSON", result.Errors[0], StringComparison.Ordinal);
        Assert.Equal("", TestData.Photo("DSC_0815.JPG").Marks.Title);
    }

    [Fact]
    public async Task An_unreachable_service_a_wrong_key_and_a_missing_model_say_what_to_do()
    {
        var settings = new AiSettings { IsEnabled = true, VisionModel = "gemma3" };
        AiClient.HandlerFactory = () => new Unreachable();
        Assert.Contains("nicht erreichbar", (await Assert.ThrowsAsync<BusinessException>(() => AiService.CheckAsync(settings))).Message, StringComparison.Ordinal);

        var ai = new FakeAi { Failure = HttpStatusCode.Unauthorized };
        AiClient.HandlerFactory = () => ai;
        Assert.Contains("API-Schlüssel", (await Assert.ThrowsAsync<BusinessException>(() => AiService.CheckAsync(settings))).Message, StringComparison.Ordinal);
        ai.Failure = HttpStatusCode.NotFound;
        Assert.Contains("not found", (await Assert.ThrowsAsync<BusinessException>(() => AiService.CheckAsync(settings))).Message, StringComparison.Ordinal);

        // describing stops at once when the service itself fails: every other photo would fail the same way
        await TestData.OpenFolderAsync(_data.Samples());
        AiService.Save(settings);
        var all = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.Select(photo => photo.Id).ToList();
        await Assert.ThrowsAsync<BusinessException>(() => AiService.DescribeAsync(all));

        ai.Failure = null;
        var check = await AiService.CheckAsync(settings);
        Assert.Equal(["embeddinggemma:latest", "gemma3:12b", "llama3.2:3b"], check.Models);
        Assert.True(check.HasVisionModel);
        Assert.False(check.HasEmbeddingModel);
    }

    [Fact]
    public async Task The_key_of_a_service_stays_protected_on_this_computer_and_the_settings_are_checked()
    {
        var ai = new FakeAi();
        AiClient.HandlerFactory = () => ai;
        var saved = AiService.Save(new AiSettings
        {
            IsEnabled = true, Provider = AiProvider.OpenAiCompatible, Endpoint = " https://ai.example.com/v1/ ", VisionModel = " gpt-4o-mini ",
        }, "sk-test-123");

        Assert.True(saved.HasApiKey);
        Assert.Equal(("https://ai.example.com/v1", "gpt-4o-mini"), (saved.Endpoint, saved.VisionModel));
        Assert.DoesNotContain("sk-test-123", File.ReadAllText(AppPaths.SettingsFile), StringComparison.Ordinal);
        await AiService.CheckAsync(saved);
        Assert.Equal("sk-test-123", ai.LastApiKey);
        Assert.True(AiService.LeavesComputer(saved.Endpoint));
        Assert.False(AiService.LeavesComputer("http://localhost:11434/v1"));
        Assert.False(AiService.LeavesComputer("http://127.0.0.1:1234/v1"));

        // other changes of the settings keep the key – also one that brings the AI settings without it
        SettingsService.Update(settings => settings with { ScanOnStart = true });
        SettingsService.Update(settings => settings with { Ai = settings.Ai with { ProtectedApiKey = "" } });
        Assert.True(AiService.Settings.HasApiKey);

        // a local service needs none: saving it without one removes the key
        AiService.Save(AiService.Settings with { Provider = AiProvider.Ollama, Endpoint = AiSettings.DefaultEndpoint(AiProvider.Ollama) }, "");
        Assert.False(AiService.Settings.HasApiKey);
        await AiService.CheckAsync(AiService.Settings);
        Assert.Null(ai.LastApiKey);

        Assert.Equal("Endpoint", Assert.Throws<BusinessException>(() => AiService.Save(new AiSettings { Endpoint = "localhost:11434" })).Field);
        Assert.Equal("VisionModel", Assert.Throws<BusinessException>(() => AiService.Save(new AiSettings { IsEnabled = true })).Field);
        Assert.Equal("Language", Assert.Throws<BusinessException>(() => AiService.Save(new AiSettings { Language = "fr" })).Field);
    }

    [Fact]
    public async Task The_policy_DisableAi_keeps_every_photo_away_from_any_model()
    {
        await TestData.OpenFolderAsync(_data.Samples());
        var ai = UseAi();
        Assert.True(AiService.CanDescribe && AiService.CanSearch);

        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableAi");

        Assert.False(AiService.CanDescribe || AiService.CanSearch || AiService.DescribesImports);
        await Assert.ThrowsAsync<BusinessException>(() => AiService.DescribeAsync([TestData.Photo("IMG_2041.JPG").Id]));
        await Assert.ThrowsAsync<BusinessException>(() => AiService.SearchAsync(new PhotoQuery { Filter = new PhotoFilter { Search = "See" } }));
        await Assert.ThrowsAsync<BusinessException>(() => AiService.CheckAsync(AiService.Settings));
        Assert.Throws<BusinessException>(() => AiService.Save(AiService.Settings));
        Assert.Empty(ai.Prompts);
        Assert.Empty(ai.Embedded);
    }

    [Fact]
    public async Task New_photos_are_described_in_the_background_after_their_import_when_wanted()
    {
        var library = _data.Samples();
        await TestData.OpenFolderAsync(library);
        UseAi(search: false);
        var card = Path.Combine(_data.Folder, "Karte");
        Directory.CreateDirectory(card);
        // copies of photos of the library under new names: imported again, as the settings allow
        SettingsService.Update(settings => settings with { ImportSkipsDuplicates = false });
        var lake = Path.Combine(library, "2024", "2024.07.14 Sommer am See");
        File.Copy(Path.Combine(lake, "IMG_2052.JPG"), Path.Combine(card, "IMG_7001.JPG"));
        File.Copy(Path.Combine(lake, "IMG_2060.JPG"), Path.Combine(card, "IMG_7002.JPG"));

        // without the setting the import leaves the new photos alone
        var first = await ImportService.RunAsync(await PlanAsync(card, "IMG_7001.JPG"), move: false);
        Assert.Equal(0, first.DescribedLater);

        AiService.Save(AiService.Settings with { DescribesImports = true });
        var second = await ImportService.RunAsync(await PlanAsync(card, "IMG_7002.JPG"), move: false);
        Assert.Equal(1, second.DescribedLater);
        await AiService.WaitForBackgroundAsync();

        Assert.Equal("Badesee im Sommer", TestData.Photo("IMG_7002.JPG").Marks.Title);
        Assert.Equal("", TestData.Photo("IMG_7001.JPG").Marks.Title);
    }

    [Fact]
    public void The_check_suggests_models_of_the_service_and_the_search_cuts_relative_to_its_best_match()
    {
        string[] models = ["llama3.2:3b", "nomic-embed-text:latest", "qwen2.5vl:7b", "gemma3:12b"];
        Assert.Equal("qwen2.5vl:7b", AiService.SuggestVisionModel(models));
        Assert.Equal("nomic-embed-text:latest", AiService.SuggestEmbeddingModel(models));
        Assert.Equal("", AiService.SuggestVisionModel(["llama3.2:3b"]));
        Assert.True(AiService.Offers(models, "gemma3"));
        Assert.True(AiService.Offers(models, "GEMMA3:12b"));
        Assert.False(AiService.Offers(models, "gemma"));

        Assert.Equal(0.4, AiService.Cut([1, 0, 0, 0, 0.9]), 3); // 40 % of the way from the middle to the best
        Assert.Equal(0.70, AiService.Cut([0.7, 0.72, 0.71]), 3); // all alike: just below the best
        Assert.Equal(AiService.SimilarityFloor, AiService.Cut([0.1, 0.15]), 3); // nothing is close

        Assert.Equal(("task: search result | query: ", "title: none | text: "), AiService.EmbeddingPrefixes("embeddinggemma:latest"));
        Assert.Equal(("search_query: ", "search_document: "), AiService.EmbeddingPrefixes("nomic-embed-text"));
        Assert.Equal(("", ""), AiService.EmbeddingPrefixes("bge-m3"));
    }

    private static FakeAi UseAi(bool search = true)
    {
        var ai = new FakeAi();
        AiClient.HandlerFactory = () => ai;
        AiService.Save(new AiSettings { IsEnabled = true, VisionModel = "gemma3", EmbeddingModel = search ? "embeddinggemma" : "" });
        return ai;
    }

    /// <summary>An import of one file of a card into the album of the lake (wherever its date puts it).</summary>
    private static async Task<ImportPlan> PlanAsync(string card, string fileName)
    {
        var plan = await ImportService.AnalyzeAsync(card);
        return plan with
        {
            Groups = [.. plan.Groups.Select(group => group with
            {
                Title = "Sommer am See",
                ExistingAlbumPath = "",
                Items = [.. group.Items.Select(item => item with { Fate = item.FileName == fileName ? null : ImportFate.Skip })],
            })],
        };
    }

    private sealed class Unreachable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Es konnte keine Verbindung hergestellt werden.");
    }
}

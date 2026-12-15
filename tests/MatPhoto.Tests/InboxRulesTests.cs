using SkiaSharp;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;
using MatPhoto.Core.Platform;
using MatPhoto.Core.Sources;

namespace MatPhoto.Tests;

/// <summary>
/// Step 3 of MatPhoto's docs/INBOX-RULES.md: the rules of the inbox (the JSON MatPhoto has too, in <c>.thixphoto/inbox-rules.json</c> of a folder library and
/// through MatPhoto's API), the fates of the review – Ablehnen (imported with the flag reject and its moment), Verwerfen (not imported; moving: into the
/// trash of the system) – and "Aussortieren".
/// </summary>
public sealed class InboxRulesTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly List<(string Action, string Path)> _system = [];

    public InboxRulesTests()
    {
        FileSystemActions.ForTests = (action, path) => _system.Add((action, path));
        Directory.CreateDirectory(Path.Combine(_data.Folder, "Bibliothek"));
    }

    public void Dispose()
    {
        ImageModelService.EmbedForTests = null;
        ImageModelService.WordsForTests = null;
        FileSystemActions.ForTests = null;
        _data.Dispose();
    }

    [Fact]
    public void The_json_is_matphotos_both_ways_and_refused_on_the_field_matphoto_names()
    {
        // as MatPhoto writes it (its InboxRules.ToJson)
        const string matphoto = """
            {
              "version": 1,
              "rules": [
                { "name": "", "enabled": true, "when": { "kinds": ["screenshots"] }, "then": "suggest" },
                { "name": "Kassenzettel", "enabled": true, "when": { "sources": ["WhatsApp"], "aspects": ["tall"] }, "then": "discard" },
                { "name": "", "enabled": false, "when": { "cameras": ["Nokia"], "from": "2009-01-01", "to": "2011-12-31" }, "then": "reject" }
              ]
            }
            """;
        var rules = InboxRules.Parse(matphoto).Rules!;
        Assert.Equal(3, rules.Count);
        Assert.Equal(("Kassenzettel", InboxRuleAction.Discard), (rules[1].Name, rules[1].Then));
        Assert.Equal((new DateOnly(2009, 1, 1), false), (rules[2].From!.Value, rules[2].Enabled));
        Assert.Equal(InboxRules.ToJson(rules), InboxRules.ToJson(InboxRules.Parse(InboxRules.ToJson(rules)).Rules!));

        Assert.Equal("rules[0].when.kinds", InboxRules.Parse("""[{"when":{"kinds":["receipts"]},"then":"reject"}]""").Field);
        Assert.Equal("rules[0].when", InboxRules.Parse("""[{"when":{},"then":"reject"}]""").Field);
        Assert.Equal("rules[0].then", InboxRules.Parse("""[{"when":{"kinds":["raw"]},"then":"keep"}]""").Field);
        Assert.Equal("rules[0].when.to", InboxRules.Parse("""[{"when":{"from":"2026-02-01","to":"2026-01-01"},"then":"reject"}]""").Field);
        Assert.Equal("rules", InboxRules.Parse("not json").Field);
        Assert.Equal("Bildschirmfotos · aus „WhatsApp“", InboxRules.Reason(new InboxRule { Kinds = ["screenshots"], Sources = ["WhatsApp"] }));
    }

    [Fact]
    public void The_first_enabled_rule_that_fits_a_file_wins()
    {
        IReadOnlyList<InboxRule> rules =
        [
            new() { Kinds = ["videos"], Then = InboxRuleAction.Discard, Enabled = false },
            new() { Kinds = ["screenshots"] },
            new() { Sources = ["whatsapp"], Aspects = ["tall"], Then = InboxRuleAction.Discard },
            new() { Cameras = ["nokia"], From = new DateOnly(2009, 1, 1), To = new DateOnly(2009, 12, 31), Then = InboxRuleAction.Reject },
        ];
        var receipt = new ImportItem { SourcePath = Path.Combine("card", "WhatsApp Images", "IMG-1.jpg"), Width = 600, Height = 1500 };
        Assert.Equal(1, InboxRules.Match(rules, receipt with { IsScreenshot = true })!.Value.Index);
        Assert.Equal(2, InboxRules.Match(rules, receipt)!.Value.Index);
        Assert.Null(InboxRules.Match(rules, receipt with { Width = 1500 }));
        Assert.Null(InboxRules.Match(rules, new ImportItem { Kind = MediaKind.Video }));
        var nokia = new ImportItem { SourcePath = "x.jpg", CameraModel = "Nokia N95", TakenDate = new DateTime(2009, 5, 1), DateSource = ImportDateSource.Metadata };
        Assert.Equal(3, InboxRules.Match(rules, nokia)!.Value.Index);
        Assert.Null(InboxRules.Match(rules, nokia with { DateSource = ImportDateSource.FileTime })); // only the time of the file: no date
        Assert.True(InboxRules.IsKind("panoramas", new ImportItem { Width = 5000, Height = 1800 }));
        Assert.False(InboxRules.IsKind("selfies", new ImportItem()));
    }

    [Fact]
    public async Task A_folder_library_keeps_its_rules_in_its_own_file()
    {
        await TestData.OpenFolderAsync(Path.Combine(_data.Folder, "Bibliothek"), "Familie");
        var first = await ImportService.RulesAsync();
        Assert.Equal((false, true), (first.Custom, first.CanChange));
        Assert.Equal(["screenshots"], Assert.Single(first.Rules).Kinds);

        await ImportService.SaveRulesAsync([new InboxRule { Name = "Kassenzettel", Sources = ["WhatsApp"], Aspects = ["tall"], Then = InboxRuleAction.Discard }]);
        var file = Path.Combine(_data.Folder, "Bibliothek", ".thixphoto", InboxRules.FileName);
        Assert.Contains("\"then\": \"discard\"", File.ReadAllText(file));
        var saved = await ImportService.RulesAsync();
        Assert.Equal((true, "Kassenzettel"), (saved.Custom, Assert.Single(saved.Rules).Name));

        var refused = await Assert.ThrowsAsync<BusinessException>(() => ImportService.SaveRulesAsync([new InboxRule { Then = InboxRuleAction.Reject }]));
        Assert.Equal("Rules", refused.Field);

        await ImportService.SaveRulesAsync(null);
        Assert.False(File.Exists(file));
        Assert.False((await ImportService.RulesAsync()).Custom);
    }

    [Fact]
    public async Task The_review_names_what_the_rules_suggest_and_the_run_rejects_and_discards()
    {
        var library = Path.Combine(_data.Folder, "Bibliothek");
        await TestData.OpenFolderAsync(library, "Familie");
        await ImportService.SaveRulesAsync(
        [
            new InboxRule { Kinds = ["screenshots"] },
            new InboxRule { Name = "Kassenzettel", Sources = ["WhatsApp"], Aspects = ["tall"], Then = InboxRuleAction.Discard },
        ]);
        var card = Card("Handy");

        var plan = await ImportService.AnalyzeAsync(card);
        var files = plan.Groups.SelectMany(group => group.Items).ToDictionary(item => item.FileName);
        Assert.Equal(("Bildschirmfotos", InboxRuleAction.Suggest, null), (files["Screenshot_20250504-091500.png"].RuleReason, files["Screenshot_20250504-091500.png"].RuleAction,
            files["Screenshot_20250504-091500.png"].Fate));
        Assert.Equal(("Kassenzettel", ImportFate.Discard), (files["IMG-20250503-WA0001.jpg"].RuleReason, files["IMG-20250503-WA0001.jpg"].Fate));
        Assert.Equal((600, 1500), (files["IMG-20250503-WA0001.jpg"].Width, files["IMG-20250503-WA0001.jpg"].Height));
        Assert.Null(files["IMG_20250503_120000.jpg"].RuleIndex);
        Assert.Equal(["IMG-20250503-WA0001.jpg", "IMG-20250503-WA0002.jpg", "Screenshot_20250504-091500.png"], plan.Cleanup.Select(item => item.FileName).Order(StringComparer.Ordinal));

        // the person rejects the screenshot; one receipt is taken back out (imported as its album says); copying leaves the discarded on the card
        var decided = plan with
        {
            Groups = [.. plan.Groups.Select(group => group with
            {
                Items = [.. group.Items.Select(item => item.FileName switch
                {
                    "Screenshot_20250504-091500.png" => item with { Fate = ImportFate.Reject },
                    "IMG-20250503-WA0002.jpg" => item with { Fate = null, RuleDismissed = true },
                    _ => item,
                })],
            })],
        };
        Assert.Equal(2, decided.Cleanup.Count);
        var result = await ImportService.RunAsync(decided, move: false);
        Assert.Equal((4, 1, 1), (result.Imported, result.Rejected, result.Discarded));
        Assert.Empty(_system);
        Assert.True(File.Exists(Path.Combine(card, "WhatsApp Images", "IMG-20250503-WA0001.jpg")));
        Assert.Empty(Directory.GetFiles(library, "IMG-20250503-WA0001.jpg", SearchOption.AllDirectories));

        // rejected: in its album with the flag and its moment, in the file and the index
        var screenshot = Assert.Single(Directory.GetFiles(library, "Screenshot_20250504-091500.png", SearchOption.AllDirectories));
        var marks = XmpSidecar.Read(screenshot)!.Marks;
        Assert.Equal(PhotoFlag.Reject, marks.Flag);
        Assert.NotNull(marks.RejectedAt);
        Assert.Equal(PhotoFlag.Reject, TestData.Photo("Screenshot_20250504-091500.png").Marks.Flag);
        Assert.Equal(PhotoFlag.None, TestData.Photo("IMG-20250503-WA0002.jpg").Marks.Flag);
    }

    [Fact]
    public async Task Moving_puts_a_discarded_file_into_the_trash_of_the_library_and_a_group_can_be_discarded_whole()
    {
        var library = Path.Combine(_data.Folder, "Bibliothek");
        await TestData.OpenFolderAsync(library, "Familie");
        await ImportService.SaveRulesAsync([new InboxRule { Name = "Kassenzettel", Sources = ["WhatsApp"], Aspects = ["tall"], Then = InboxRuleAction.Discard }]);
        var card = Card("Handy");
        var receipt = Path.Combine(card, "WhatsApp Images", "IMG-20250503-WA0001.jpg");
        XmpSidecar.Write(receipt, new PhotoMarks { Rating = 1 }, DevelopSettings.Default);

        var plan = await ImportService.AnalyzeAsync(card);
        var screenshots = plan.Groups.Single(group => group.Reason == ImportReason.Screenshots);
        var result = await ImportService.RunAsync(plan with { Groups = [.. plan.Groups.Select(group => group == screenshots ? group with { Fate = ImportFate.Discard } : group)] }, move: true);

        // never deleted for good: into the library's trash under the import folder (brought back, it waits there), with its sidecar; the system's trash unused
        Assert.Equal((2, 0, 3), (result.Imported, result.Rejected, result.Discarded));
        Assert.Empty(_system);
        Assert.False(File.Exists(receipt));
        var trashed = Assert.Single(Directory.GetFiles(LibraryLayout.TrashDirectory(library), "IMG-20250503-WA0001.jpg", SearchOption.AllDirectories));
        Assert.EndsWith(Path.Combine("Imports", "Handy", "WhatsApp Images", "IMG-20250503-WA0001.jpg"), trashed, StringComparison.Ordinal);
        Assert.Equal(1, XmpSidecar.Read(trashed)!.Marks.Rating);
        Assert.Single(Directory.GetFiles(LibraryLayout.TrashDirectory(library), "Screenshot_20250504-091500.png", SearchOption.AllDirectories));
        Assert.DoesNotContain(Directory.GetFiles(library, "Screenshot_*", SearchOption.AllDirectories), path => !path.StartsWith(LibraryLayout.DataDirectory(library), StringComparison.Ordinal));
        Assert.Equal(2, ImportService.History()[0].Imported);

        // brought back from the trash, it waits in the import folder – no photo of the library
        var entry = (await TrashService.ListAsync()).Single(entry => entry.FileName == "IMG-20250503-WA0001.jpg");
        Assert.Equal("Imports/Handy/WhatsApp Images/IMG-20250503-WA0001.jpg", entry.OriginalPath);
        await TrashService.RestoreAsync([entry]);
        Assert.True(File.Exists(Path.Combine(library, "Imports", "Handy", "WhatsApp Images", "IMG-20250503-WA0001.jpg")));
        Assert.DoesNotContain(CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items, photo => photo.FileName == "IMG-20250503-WA0001.jpg");
        Assert.Equal("Handy", Assert.Single(await ImportService.WaitingAsync()).Name);
    }

    [Fact]
    public async Task A_skipped_album_waits_with_what_a_rule_discards_but_a_file_the_person_discarded_goes_and_nothing_chosen_is_refused()
    {
        var library = Path.Combine(_data.Folder, "Bibliothek");
        await TestData.OpenFolderAsync(library, "Familie");
        await ImportService.SaveRulesAsync([new InboxRule { Name = "Kassenzettel", Sources = ["WhatsApp"], Aspects = ["tall"], Then = InboxRuleAction.Discard }]);
        var card = Card("Handy");
        var plan = await ImportService.AnalyzeAsync(card);
        var off = plan with { Groups = [.. plan.Groups.Select(group => group with { Fate = ImportFate.Skip })] };
        Assert.All(off.Groups, group => Assert.All(group.Items, item => Assert.Equal(ImportFate.Skip, group.FateOf(item))));
        await Assert.ThrowsAsync<BusinessException>(() => ImportService.RunAsync(off, move: true));

        var one = off with
        {
            Groups = [.. off.Groups.Select(group => group with
            {
                Items = [.. group.Items.Select(item => item.FileName == "IMG_20250503_120000.jpg" ? item with { Fate = ImportFate.Discard, FateChosen = true } : item)],
            })],
        };
        var result = await ImportService.RunAsync(one, move: true);
        Assert.Equal((0, 1, 4), (result.Imported, result.Discarded, result.Waiting));
        Assert.False(File.Exists(Path.Combine(card, "IMG_20250503_120000.jpg")));
        Assert.True(File.Exists(Path.Combine(card, "WhatsApp Images", "IMG-20250503-WA0001.jpg")), "the rule's discard waits with its skipped album");
        Assert.Empty(_system);
    }

    [Fact]
    public async Task Into_matphoto_a_discarded_file_goes_into_the_systems_trash_only_where_there_is_one()
    {
        var server = new FakeMatPhoto();
        MatPhotoClient.HandlerFactory = () => server;
        await OpenMatPhotoAsync();
        var card = Card("Handy");
        var plan = await ImportService.AnalyzeAsync(card);
        var screenshots = plan.Groups.Single(group => group.Reason == ImportReason.Screenshots);
        var result = await ImportService.RunAsync(plan with { Groups = [.. plan.Groups.Select(group => group == screenshots ? group with { Fate = ImportFate.Discard } : group with { Fate = ImportFate.Skip })] }, move: true);

        Assert.Equal((0, 1), (result.Imported, result.Discarded));
        Assert.Equal([("trash", Path.Combine(card, "Screenshot_20250504-091500.png"))], _system);
    }

    [Fact]
    public async Task A_matphoto_library_reads_and_saves_its_rules_there_and_rejects_through_its_marks()
    {
        var server = new FakeMatPhoto();
        MatPhotoClient.HandlerFactory = () => server;
        await OpenMatPhotoAsync();

        Assert.False((await ImportService.RulesAsync()).Custom);
        await ImportService.SaveRulesAsync([new InboxRule { Kinds = ["screenshots"], Then = InboxRuleAction.Reject }]);
        Assert.Equal(InboxRuleAction.Reject, Assert.Single(server.InboxRules!).Then);
        Assert.True((await ImportService.RulesAsync()).Custom);

        var plan = await ImportService.AnalyzeAsync(Card("Handy"));
        Assert.Equal(ImportFate.Reject, plan.Groups.SelectMany(group => group.Items).Single(item => item.FileName == "Screenshot_20250504-091500.png").Fate);
        var result = await ImportService.RunAsync(plan, move: false);
        Assert.Equal(1, result.Rejected);
        var photo = TestData.Photo("Screenshot_20250504-091500.png");
        Assert.Equal("reject", server.Media(photo.RemoteId!).Marks!.Flag);

        // back to the default, and an older MatPhoto: the default, nothing to change
        await ImportService.SaveRulesAsync(null);
        Assert.Null(server.InboxRules);
        server.KnowsInboxRules = false;
        var older = await ImportService.RulesAsync();
        Assert.Equal((false, false), (older.Custom, older.CanChange));
        await Assert.ThrowsAsync<BusinessException>(() => ImportService.SaveRulesAsync(null));
    }

    private string Card(string name) => InboxCard.Write(Path.Combine(_data.Folder, name));

    private static async Task OpenMatPhotoAsync()
    {
        var library = LibraryService.Save(new LibraryInput
        {
            Name = "Familie",
            Kind = LibraryKind.MatPhoto,
            ServerUrl = "https://photo.example.com",
            RemoteLibraryId = FakeMatPhoto.LibraryId,
            AccountName = "anna@example.com",
            Token = FakeMatPhoto.Token,
        });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
    }

    /// <summary>A stand-in for the image model: the mean colour of the picture around grey as its direction (a receipt and linen alike, blue and green not).</summary>
    private static float[] Colour(byte[] picture)
    {
        using var bitmap = SKBitmap.Decode(picture);
        double r = 0, g = 0, b = 0;
        foreach (var pixel in bitmap.Pixels)
        {
            r += pixel.Red;
            g += pixel.Green;
            b += pixel.Blue;
        }

        var n = bitmap.Pixels.Length;
        return Direction((float)(r / n - 128), (float)(g / n - 128), (float)(b / n - 128));
    }

    private static float[] Direction(float x, float y, float z)
    {
        var v = new float[512];
        (v[0], v[1], v[2]) = (x, y, z);
        var norm = MathF.Sqrt(x * x + y * y + z * z);
        return [.. v.Select(value => value / norm)];
    }

    [Fact]
    public void The_json_of_step_4_is_matphotos()
    {
        var rule = Assert.Single(InboxRules.Parse("""[{"when":{"similar":"strict","contents":["Zähler"]},"then":"discard"}]""").Rules!);
        Assert.Equal(("strict", "Zähler", true), (rule.Similar, rule.Contents[0], rule.NeedsImageModel));
        Assert.Contains("\"similar\": \"strict\"", InboxRules.ToJson([rule]));
        Assert.Equal("rules[0].when.similar", InboxRules.Parse("""[{"when":{"similar":"often"},"then":"discard"}]""").Field);
        Assert.Equal("fast wie abgelehnte Fotos · Zähler", InboxRules.Reason(rule));
    }

    [Fact]
    public async Task The_image_model_discards_what_looks_like_a_rejected_photo_and_finds_words()
    {
        var library = Path.Combine(_data.Folder, "Bibliothek");
        await TestData.OpenFolderAsync(library, "Familie");
        ImageModelService.EmbedForTests = Colour;
        ImageModelService.WordsForTests = word => word == "Kassenzettel" ? Direction(117, 117, 92) : Direction(-50, 0, 50);
        SettingsService.Update(settings => settings with { ImageModelEnabled = true });

        // a receipt imported and rejected: the example
        var first = Path.Combine(_data.Folder, "Erster");
        Directory.CreateDirectory(first);
        File.Copy(Path.Combine(InboxCard.Write(Path.Combine(_data.Folder, "Vorlage")), "WhatsApp Images", "IMG-20250503-WA0001.jpg"), Path.Combine(first, "IMG-20250503-WA0001.jpg"));
        await ImportService.RunAsync(await ImportService.AnalyzeAsync(first), move: false);
        var receipt = TestData.Photo("IMG-20250503-WA0001.jpg");
        await CatalogService.SetFlagAsync([receipt.Id], PhotoFlag.Reject);

        // the rules: like the rejected photos → discard; the word "Kassenzettel" → reject
        await ImportService.SaveRulesAsync([new InboxRule { Similar = "normal", Then = InboxRuleAction.Discard }]);
        var plan = await ImportService.AnalyzeAsync(Card("Handy"));
        var files = plan.Groups.SelectMany(group => group.Items).ToDictionary(item => item.FileName);
        Assert.NotNull(files["IMG-20250503-WA0002.jpg"].Embedding);
        Assert.Equal((ImportFate.Discard, "ähnlich wie abgelehnte Fotos"), (files["IMG-20250503-WA0002.jpg"].Fate, files["IMG-20250503-WA0002.jpg"].RuleReason));
        Assert.Null(files["IMG_20250503_120000.jpg"].RuleIndex);

        await ImportService.SaveRulesAsync([new InboxRule { Contents = ["Kassenzettel"], Then = InboxRuleAction.Reject }]);
        files = (await ImportService.AnalyzeAsync(Card("Handy2"))).Groups.SelectMany(group => group.Items).ToDictionary(item => item.FileName);
        Assert.Equal(ImportFate.Reject, files["IMG-20250503-WA0002.jpg"].Fate);
        Assert.Null(files["IMG_20250503_121500.jpg"].RuleIndex);

        // off on this computer: the rules of the image model fit nothing, the files are not looked at
        SettingsService.Update(settings => settings with { ImageModelEnabled = false });
        files = (await ImportService.AnalyzeAsync(Card("Handy3"))).Groups.SelectMany(group => group.Items).ToDictionary(item => item.FileName);
        Assert.All(files.Values, item => Assert.Null(item.RuleIndex));
        Assert.All(files.Values, item => Assert.Null(item.Embedding));
    }

    /// <summary>The real model (<c>MATPHOTO_IMAGE_MODEL</c>=<folder with its four files>, MatPhoto's <c>src/MatPhoto/models</c>): two receipts alike, a German word.</summary>
    [Fact]
    public void The_real_model_sees_two_receipts_alike()
    {
        if (Environment.GetEnvironmentVariable("MATPHOTO_IMAGE_MODEL") is not { Length: > 0 } folder)
        {
            return;
        }

        using var model = new MatPhoto.Core.Imaging.ImageModel(folder);
        Assert.True(model.IsAvailable);
        var card = InboxCard.Write(Path.Combine(_data.Folder, "Echt"));
        var one = model.Embed(File.ReadAllBytes(Path.Combine(card, "WhatsApp Images", "IMG-20250503-WA0001.jpg")));
        var two = model.Embed(File.ReadAllBytes(Path.Combine(card, "WhatsApp Images", "IMG-20250503-WA0002.jpg")));
        var blue = model.Embed(File.ReadAllBytes(Path.Combine(card, "IMG_20250503_120000.jpg")));
        Assert.True(MatPhoto.Core.Imaging.ImageModel.Cosine(one, two) > InboxContext.Threshold("strict"));
        Assert.True(MatPhoto.Core.Imaging.ImageModel.Cosine(one, blue) < MatPhoto.Core.Imaging.ImageModel.Cosine(one, two));
        var word = model.EmbedText("Kassenzettel");
        Assert.Equal(MatPhoto.Core.Imaging.ImageModel.Size, word.Length);
        Assert.InRange(MatPhoto.Core.Imaging.ImageModel.Probability(0.129f), 0.09, 0.11);
    }
}

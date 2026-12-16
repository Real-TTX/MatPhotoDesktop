using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;
using MatPhoto.Core.Sources;
using Xunit.Sdk;

namespace MatPhoto.UiTests;

/// <summary>
/// The import page against a REAL MatPhoto – only with <c>MATPHOTO_REAL_SERVER</c>, <c>MATPHOTO_REAL_TOKEN</c> and <c>MATPHOTO_REAL_FOLDER</c> (as
/// <c>RealMatPhotoImportTests</c> of the core tests; run the two test projects one after the other, never at once on one folder): "Wartet auf dich" lists the
/// folder, "Einsortieren" shows MatPhoto's review – a card per album with its name and MatPhoto's thumbnails, the viewer with its preview –, a photo skipped is
/// saved when the page goes and shown again on the way back. The review is cancelled at the end: the folder waits as it was. <c>MATPHOTO_SCREENSHOTS</c>
/// keeps the pictures of the window. CI never runs it.
/// </summary>
public sealed class RealMatPhotoWindowTests : IDisposable
{
    private static readonly string? Server = Environment.GetEnvironmentVariable("MATPHOTO_REAL_SERVER");
    private static readonly string? Token = Environment.GetEnvironmentVariable("MATPHOTO_REAL_TOKEN");
    private static readonly string? Folder = Environment.GetEnvironmentVariable("MATPHOTO_REAL_FOLDER");

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [RealMatPhotoFact]
    public async Task The_import_page_shows_the_review_of_the_real_matphoto_and_saves_an_edit_when_it_is_left()
    {
        ImportService.ServerPollInterval = TimeSpan.FromMilliseconds(500);
        var path = await OpenAsync();
        var window = await TestData.WindowAsync();
        window.ShowImport();
        var page = window.ImportPage;
        await page.WaitingLoaded;
        await TestData.SettleAsync();
        var row = page.Waiting.SingleOrDefault(waiting => waiting.Path == path) ?? throw new InvalidOperationException($"{path} is not under \"Wartet auf dich\"");
        Assert.True(row.Review is null, $"{path} has an open review ({row.Review}): cancel it first");
        Keep(window, "real-waiting.png");

        string? token = null;
        try
        {
            // "Einsortieren": MatPhoto analyses, its review is shown here – a card per album, named, with MatPhoto's thumbnails
            page.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == $"{row.Name} einsortieren")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => page.Plan is not null, "MatPhoto's review");
            await page.ServerDone;
            await page.PicturesLoaded;
            await TestData.SettleAsync();
            var plan = page.Plan!;
            token = plan.Token;
            Assert.NotNull(token);
            Assert.Equal(plan.Groups.Select(group => group.Key), page.Cards.Select(card => card.Key));
            Assert.All(page.Cards, card => Assert.False(string.IsNullOrWhiteSpace(card.Heading.Text)));
            Assert.All(page.Cards, card => Assert.NotNull(card.Strip.Children[0].GetVisualDescendants().OfType<Image>().Single().Source));
            Keep(window, "real-review.png");

            // the viewer: MatPhoto's preview of a photo
            var photo = plan.Groups.SelectMany(group => group.Items).First(item => item.Kind == MediaKind.Photo && item.HasThumbnail);
            page.OpenViewer(photo.SourcePath);
            await page.ViewerLoaded;
            await TestData.SettleAsync();
            Assert.True(page.ViewerShowsPicture);
            Keep(window, "real-viewer.png");
            page.CloseViewer();
            await TestData.SettleAsync();

            // a photo skipped, the page left: saved in MatPhoto; back, MatPhoto's review shows it skipped
            page.SetFates([photo.SourcePath], ImportFate.Skip);
            await TestData.SettleAsync();
            window.ShowPhotos(PhotoScope.All);
            await UntilAsync(() => Saved(token, photo.SourcePath), "the skip saved in MatPhoto");
            window.ShowImport();
            await UntilAsync(() => page.Plan?.Token == token, "the review again");
            await page.ServerDone;
            await page.PicturesLoaded;
            await TestData.SettleAsync();
            var card = page.Cards.Single(card => card.Key == plan.Groups.Single(group => group.Items.Contains(photo)).Key);
            Assert.Equal("wird übersprungen", AutomationProperties.GetHelpText(card.Strip.Children.Single(tile => AutomationProperties.GetName(tile) == photo.FileName)));
            Keep(window, "real-review-again.png");
        }
        finally
        {
            if (token is not null)
            {
                await ImportService.CancelOnServerAsync(token);
            }

            window.IsExiting = true;
            window.Close();
        }
    }

    /// <summary>MatPhoto has the file skipped in its review (asked on the thread pool: the dispatcher of the test goes on).</summary>
    private static bool Saved(string token, string item) =>
        Task.Run(() => ImportService.ServerImportAsync(token)).GetAwaiter().GetResult().Plan.Groups.SelectMany(group => group.Items)
            .Any(file => file.SourcePath == item && file.Fate == ImportFate.Skip);

    /// <summary>The library of the folder added and opened as the library form does it; answers the folder's path.</summary>
    private static async Task<string> OpenAsync()
    {
        using var client = MatPhotoClient.Create(Server!, Token);
        var wanted = Folder!.Trim().Trim('/');
        var rows = await client.GetWaitingImportsAsync(CancellationToken.None);
        var row = rows.FirstOrDefault(row => row.Path.Trim('/') == wanted) ?? rows.FirstOrDefault(row => row.Name == wanted)
            ?? throw new InvalidOperationException($"\"{wanted}\" does not wait at {Server}");
        var remote = (await client.GetLibrariesAsync(CancellationToken.None)).Single(found => found.Id == row.Library);
        var library = LibraryService.Save(new LibraryInput
        {
            Name = remote.Name,
            Kind = LibraryKind.MatPhoto,
            ServerUrl = Server!,
            RemoteLibraryId = remote.Id,
            AccountName = "real-server test",
            Token = Token,
            AlbumDateFormat = remote.AlbumDateFormat,
        });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        return row.Path;
    }

    /// <summary>A real MatPhoto takes seconds to analyse: waited for up to a minute.</summary>
    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        var until = DateTime.UtcNow.AddMinutes(1);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, $"Waited in vain: {what}");
            await TestData.SettleAsync(5);
        }
    }

    /// <summary>MATPHOTO_SCREENSHOTS=&lt;folder&gt; keeps the picture of the window.</summary>
    private static void Keep(MainWindow window, string name)
    {
        if (Environment.GetEnvironmentVariable("MATPHOTO_SCREENSHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        Directory.CreateDirectory(folder);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        window.CaptureRenderedFrame()?.Save(Path.Combine(folder, name));
    }

    [XunitTestCaseDiscoverer("Avalonia.Headless.XUnit.AvaloniaUIFactDiscoverer", "Avalonia.Headless.XUnit")]
    [AttributeUsage(AttributeTargets.Method)]
    private sealed class RealMatPhotoFactAttribute : FactAttribute
    {
        public RealMatPhotoFactAttribute()
        {
            if (string.IsNullOrEmpty(Server) || string.IsNullOrEmpty(Token) || string.IsNullOrEmpty(Folder))
            {
                Skip = "no real MatPhoto (MATPHOTO_REAL_SERVER, MATPHOTO_REAL_TOKEN, MATPHOTO_REAL_FOLDER)";
            }
        }
    }
}

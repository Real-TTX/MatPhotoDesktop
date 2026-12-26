using System.Net;
using MatPhoto.Core.Business;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Sources;
using SkiaSharp;

namespace MatPhoto.Tests;

/// <summary>
/// "In MatPixel öffnen" with a library on a MatPhoto server (<see cref="FakeMatPhoto"/>): the photo developed on this computer, the copy through <c>POST …/edited</c>, and an
/// older MatPhoto that gets an upload.
/// </summary>
public sealed class MatPixelServerTests : IDisposable
{
    private const string Lake = "2024/2024.07.14 Sommer am See";
    private static readonly SKColor Red = new(200, 30, 30);

    private readonly TestData _data = new();
    private readonly FakeMatPhoto _server = new();
    private readonly List<MatPixelCopy> _copies = [];
    private readonly List<string> _refused = [];
    private int _saves;

    public MatPixelServerTests()
    {
        MatPhotoClient.HandlerFactory = () => _server;
        MatPixelService.CopyTaken += OnCopyTaken;
        MatPixelService.CopyRefused += OnCopyRefused;
    }

    public void Dispose()
    {
        MatPixelService.CopyTaken -= OnCopyTaken;
        MatPixelService.CopyRefused -= OnCopyRefused;
        _data.Dispose();
    }

    [Fact]
    public async Task The_photo_is_developed_here_and_the_picture_becomes_a_copy_on_the_server()
    {
        await OpenAsync();
        await CatalogService.ChangeMarksAsync([TestData.Photo("IMG_2041.JPG").Id], marks => marks with { Title = "Steg", Keywords = ["See"] });
        await DevelopService.SaveAsync(TestData.Photo("IMG_2041.JPG").Id, new DevelopSettings { Grayscale = true });
        await MatPixelService.OpenAsync([TestData.Photo("IMG_2041.JPG").Id]);
        using (var photo = SKBitmap.Decode(Path.Combine(Path.GetDirectoryName(_data.Orders[0])!, "photo.jpg")))
        {
            Assert.Equal((300, 200), (photo.Width, photo.Height));
            Assert.InRange(photo.GetPixel(10, 10).Red - photo.GetPixel(10, 10).Blue, -4, 4);
        }

        Save();
        await MatPixelService.LookAsync();

        // the server gets the bare picture and does the rest
        var sent = Assert.Single(_server.Edited);
        Assert.Equal(("1", null, "image/jpeg"), (sent.Id, sent.Copy, sent.Type));
        Assert.Equal(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(_data.Orders[0])!, "result.jpg")), sent.Picture);
        Assert.Empty(_server.Uploads);
        var copy = TestData.Photo("IMG_2041 (bearbeitet).jpg");
        Assert.Equal((copy.Id, Lake, "2024.07.14 Sommer am See", true), (_copies[0].PhotoId, _copies[0].AlbumPath, _copies[0].Place, _copies[0].IsNew));
        Assert.Equal(("4", "Steg", 0, false), (copy.RemoteId, copy.Marks.Title, copy.Marks.Rating, copy.IsEdited));

        // the next picture names the copy: the same photo, its marks stay
        await CatalogService.SetRatingAsync([copy.Id], 3);
        Save("png");
        await MatPixelService.LookAsync();
        Assert.Equal(("1", "4", "image/png"), (_server.Edited[1].Id, _server.Edited[1].Copy, _server.Edited[1].Type));
        Assert.Equal((copy.Id, false), (_copies[1].PhotoId, _copies[1].IsNew));
        Assert.Equal((copy.Id, 3), (TestData.Photo("IMG_2041 (bearbeitet).png").Id, TestData.Photo("IMG_2041 (bearbeitet).png").Marks.Rating));

        // trashed there meanwhile: a new one
        _server.RemoveFromElsewhere("4");
        await LibraryService.PollAsync();
        Save();
        await MatPixelService.LookAsync();
        Assert.True(_copies[2].IsNew);
        Assert.Equal(4, CatalogService.Count(PhotoScope.Everything));
        Assert.Empty(_refused);
    }

    [Fact]
    public async Task A_server_that_is_down_gets_the_picture_later_and_a_refusal_is_told()
    {
        await OpenAsync();
        await MatPixelService.OpenAsync([TestData.Photo("IMG_2047.JPG").Id]);
        Save();
        _server.IsDown = true;
        await MatPixelService.LookAsync();
        Assert.Empty(_copies);
        Assert.Empty(_refused);

        // it is not asked again at every look, but as soon as it is back
        var requests = _server.RequestsNow.Count;
        await MatPixelService.LookAsync();
        Assert.Equal(requests, _server.RequestsNow.Count);
        _server.IsDown = false;
        MatPixelService.ForgetForTests();

        // the person may only look at the library now: said, once
        _server.CanWrite = false;
        await MatPixelService.LookAsync();
        await MatPixelService.LookAsync();
        Assert.Contains("Du darfst diese Bibliothek nur ansehen.", Assert.Single(_refused));
        _server.CanWrite = true;
        MatPixelService.ForgetForTests();
        await MatPixelService.LookAsync();
        Assert.Equal("IMG_2047 (bearbeitet).jpg", Assert.Single(_copies).FileName);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task An_older_matphoto_gets_an_upload_and_the_next_one_with_the_marks_of_the_copy_before(HttpStatusCode answer)
    {
        _server.WithoutEdited = answer;
        await OpenAsync();
        await CatalogService.ChangeMarksAsync([TestData.Photo("IMG_2041.JPG").Id], marks => marks with { Title = "Steg", Keywords = ["See"] });
        await MatPixelService.OpenAsync([TestData.Photo("IMG_2041.JPG").Id]);
        Save();
        await MatPixelService.LookAsync();
        Assert.Equal(("IMG_2041 (bearbeitet).jpg", Lake, "keep", true), Assert.Single(_server.Uploads));
        var first = TestData.Photo("IMG_2041 (bearbeitet).jpg");
        Assert.Equal(("Steg", 0, true), (first.Marks.Title, first.Marks.Rating, _copies[0].IsNew));

        await CatalogService.SetRatingAsync([first.Id], 5);
        await DevelopService.SaveAsync(first.Id, new DevelopSettings { Exposure = 0.5 });
        Save();
        await MatPixelService.LookAsync();
        var second = Assert.Single(CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items, photo => photo.FileName.StartsWith("IMG_2041 (", StringComparison.Ordinal));
        Assert.Equal(("Steg", 5, false), (second.Marks.Title, second.Marks.Rating, _copies[1].IsNew));
        Assert.Equal(0.5, DevelopService.Get(second.Id).Exposure);
        Assert.Contains("POST libraries/7/media/trash", _server.Requests);
        Assert.Empty(_refused);
    }

    [Fact]
    public async Task An_original_that_is_gone_on_the_server_leaves_its_copy_to_the_upload()
    {
        await OpenAsync();
        await MatPixelService.OpenAsync([TestData.Photo("IMG_2041.JPG").Id]);
        _server.RemoveFromElsewhere("1");
        Save();
        await MatPixelService.LookAsync();
        Assert.Empty(_server.Edited);
        Assert.Equal(("IMG_2041 (bearbeitet).jpg", Lake), (_server.Uploads.Single().FileName, _server.Uploads.Single().AlbumPath));
        Assert.Single(_copies);
    }

    private void Save(string kind = "jpg") => MatPixelTests.Save(_data.Orders[0], Red, kind, DateTimeOffset.UtcNow.AddSeconds(_saves++).ToString("O"));

    private void OnCopyTaken(object? sender, MatPixelCopy copy) => _copies.Add(copy);

    private void OnCopyRefused(object? sender, string message) => _refused.Add(message);

    private static async Task OpenAsync()
    {
        var library = LibraryService.Save(new LibraryInput
        {
            Name = "Familie", Kind = LibraryKind.MatPhoto, ServerUrl = "https://photo.example.com", RemoteLibraryId = FakeMatPhoto.LibraryId, AccountName = "anna@example.com",
            Token = FakeMatPhoto.Token,
        });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
    }
}

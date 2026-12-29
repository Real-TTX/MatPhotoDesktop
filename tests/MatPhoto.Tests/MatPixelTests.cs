using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ImageMagick;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Imaging;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Platform;
using SkiaSharp;

namespace MatPhoto.Tests;

/// <summary>
/// "In MatPixel öffnen" (MatPixel's docs/EDIT.md, "On one computer: an order file") with a folder library: the order and the photo in it, the copy that comes back beside the
/// original – with its facts and its words, without its stars and its development –, the next picture in the place of the copy, a restart in between, a library that is
/// away. MatPixel itself is <see cref="Save(string, SKColor, string, string?)"/>.
/// </summary>
public sealed class MatPixelTests : IDisposable
{
    private const string Lake = "2024/2024.07.14 Sommer am See";
    private static readonly SKColor Red = new(200, 30, 30);
    private static readonly SKColor Green = new(30, 160, 60);

    private readonly TestData _data = new();
    private readonly List<MatPixelCopy> _copies = [];
    private readonly List<string> _refused = [];
    private int _saves;

    public MatPixelTests()
    {
        MatPixelService.CopyTaken += OnCopyTaken;
        MatPixelService.CopyRefused += OnCopyRefused;
    }

    public void Dispose()
    {
        MatPixelService.Stop();
        MatPixelService.CopyTaken -= OnCopyTaken;
        MatPixelService.CopyRefused -= OnCopyRefused;
        _data.Dispose();
    }

    // ---- The order -------------------------------------------------------------------------------------------------

    [MagickFact]
    public async Task An_untouched_photo_goes_out_as_its_very_file_in_an_order_of_its_own()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var photo = TestData.Photo("IMG_2041.JPG");
        var before = Files(folder);

        await MatPixelService.OpenAsync([photo.Id]);

        var order = Assert.Single(_data.Orders);
        Assert.Equal("order.mpedit", Path.GetFileName(order));
        Assert.Equal(AppPaths.MatPixelDirectory, Path.GetDirectoryName(Path.GetDirectoryName(order)));
        using var json = JsonDocument.Parse(File.ReadAllText(order));
        var root = json.RootElement;
        Assert.Equal(["version", "app", "photo", "fileName", "title", "place", "saves"], root.EnumerateObject().Select(property => property.Name));
        Assert.Equal((1, "MatPhoto", "photo.jpg"), (root.GetProperty("version").GetInt32(), root.GetProperty("app").GetString(), root.GetProperty("photo").GetString()));
        Assert.Equal(("IMG_2041.JPG", "IMG_2041 (bearbeitet)", "2024.07.14 Sommer am See"),
            (root.GetProperty("fileName").GetString(), root.GetProperty("title").GetString(), root.GetProperty("place").GetString()));
        Assert.Equal(["jpg", "png"], root.GetProperty("saves").EnumerateArray().Select(kind => kind.GetString()));
        Assert.Equal(File.ReadAllBytes(LocalOf(folder, photo.Path)), File.ReadAllBytes(PhotoOf(order)));

        // the library knows nothing of it
        Assert.Equal(before, Files(folder));
    }

    [MagickFact]
    public async Task A_developed_a_turned_and_a_lossless_photo_go_out_finished_upright_and_in_full_size()
    {
        var folder = _data.Samples();
        var album = LocalOf(folder, Lake);
        using (var turned = new MagickImage(MagickColors.SteelBlue, 300, 200) { Orientation = Orientation.RightTop })
        {
            // the picture lies on its side in the file: 200 × 300 as a person sees it
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Orientation, (ushort)6);
            turned.SetProfile(exif);
            turned.Write(Path.Combine(album, "turned.jpg"), MagickFormat.Jpeg);
        }

        File.WriteAllBytes(Path.Combine(album, "flat.png"), Picture(Red, SKEncodedImageFormat.Png, 320, 200));
        File.WriteAllBytes(Path.Combine(album, "developed.png"), Picture(Red, SKEncodedImageFormat.Png, 320, 200));
        using (var tiff = new MagickImage(MagickColors.Olive, 160, 90))
        {
            tiff.Write(Path.Combine(album, "scan.tif"), MagickFormat.Tiff);
        }

        await TestData.OpenFolderAsync(folder);
        await DevelopService.SaveAsync(TestData.Photo("developed.png").Id, new DevelopSettings { Grayscale = true });

        async Task<(string Name, SKBitmap Picture)> OpenAsync(string fileName)
        {
            await MatPixelService.OpenAsync([TestData.Photo(fileName).Id]);
            var picture = PhotoOf(_data.Orders[^1]);
            return (Path.GetFileName(picture), SKBitmap.Decode(picture));
        }

        // a development: the picture as MatPhoto shows it (IMG_2047 has one)
        var (name, developed) = await OpenAsync("IMG_2047.JPG");
        var original = SKBitmap.Decode(LocalOf(folder, TestData.Photo("IMG_2047.JPG").Path));
        Assert.Equal(("photo.jpg", original.Width, original.Height), (name, developed.Width, developed.Height));
        Assert.NotEqual(original.GetPixel(100, 60), developed.GetPixel(100, 60));

        var (turnedName, upright) = await OpenAsync("turned.jpg");
        Assert.Equal(("photo.jpg", 200, 300), (turnedName, upright.Width, upright.Height));
        using (var written = new MagickImage(PhotoOf(_data.Orders[^1])))
        {
            Assert.Contains(written.Orientation, new[] { Orientation.Undefined, Orientation.TopLeft });
        }

        Assert.Equal("photo.png", (await OpenAsync("flat.png")).Name);
        Assert.Equal(File.ReadAllBytes(LocalOf(folder, $"{Lake}/flat.png")), File.ReadAllBytes(PhotoOf(_data.Orders[^1])));
        var (greyName, grey) = await OpenAsync("developed.png");
        Assert.Equal(("photo.png", 320), (greyName, grey.Width));
        Assert.Equal(grey.GetPixel(10, 10).Red, grey.GetPixel(10, 10).Blue);
        var (scanName, scan) = await OpenAsync("scan.tif");
        Assert.Equal(("photo.png", 160, 90), (scanName, scan.Width, scan.Height));

        // of a RAW nothing is lost either; a HEIC is no better in a file ten times its size
        Assert.True(PhotoFacts.IsLossless("IMG_0001.CR3", isRaw: true));
        Assert.False(PhotoFacts.IsLossless("IMG_0001.HEIC", isRaw: false));
    }

    [Fact]
    public async Task Each_chosen_photo_is_an_order_ten_at_most_and_no_video()
    {
        var folder = _data.Samples();
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Video", "h263-amr.3gp"), LocalOf(folder, $"{Lake}/CLIP0001.3GP"));
        await TestData.OpenFolderAsync(folder);
        var video = TestData.Photo("CLIP0001.3GP");
        Assert.False(MatPixelService.CanOpen(video));
        Assert.True(MatPixelService.CanOpen(TestData.Photo("IMG_2041.JPG")));

        await MatPixelService.OpenAsync([TestData.Photo("IMG_2041.JPG").Id, video.Id, TestData.Photo("IMG_2047.JPG").Id]);
        Assert.Equal(2, _data.Orders.Distinct().Count());

        Assert.Contains("ein Foto", (await Assert.ThrowsAsync<BusinessException>(() => MatPixelService.OpenAsync([video.Id]))).Message);
        var many = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.All }).Items.Where(photo => photo.Kind == MediaKind.Photo).Select(photo => photo.Id).ToList();
        Assert.Contains("höchstens 10", (await Assert.ThrowsAsync<BusinessException>(() => MatPixelService.OpenAsync(many))).Message);
        Assert.Equal(2, _data.Orders.Count);
    }

    [Fact]
    public async Task Without_a_matpixel_that_takes_orders_or_in_a_library_only_read_nothing_goes_out()
    {
        var folder = _data.Samples();
        var library = await TestData.OpenFolderAsync(folder);
        var photo = TestData.Photo("IMG_2041.JPG");
        _data.MatPixel = null;
        Assert.Equal(MatPixelState.Missing, MatPixelService.State);
        await Assert.ThrowsAsync<BusinessException>(() => MatPixelService.OpenAsync([photo.Id]));
        _data.MatPixel = new Version(0, 1, 8);
        Assert.Equal(MatPixelState.TooOld, MatPixelService.State);
        await Assert.ThrowsAsync<BusinessException>(() => MatPixelService.OpenAsync([photo.Id]));
        _data.MatPixel = new Version(0, 2, 0);
        Assert.Equal(MatPixelState.Ready, MatPixelService.State);

        // a library of a newer MatPhoto is only read
        LibraryFiles.WriteManifest(folder, LibraryFiles.ReadManifest(folder)! with { FormatVersion = LibraryLayout.FormatVersion + 1 });
        LibraryService.Close();
        await LibraryService.OpenAsync(library.Id);
        Assert.False(MatPixelService.CanOpen(photo));
        await Assert.ThrowsAsync<BusinessException>(() => MatPixelService.OpenAsync([photo.Id]));
        Assert.Empty(_data.Orders);
        Assert.Empty(MatPixelOrders.Folders());
    }

    [Fact]
    public async Task A_matpixel_that_does_not_start_is_told_and_leaves_no_order()
    {
        await TestData.OpenFolderAsync(_data.Samples());
        MatPixelProgram.StartForTests = _ => throw new System.ComponentModel.Win32Exception("Zugriff verweigert");
        var error = await Assert.ThrowsAsync<BusinessException>(() => MatPixelService.OpenAsync([TestData.Photo("IMG_2041.JPG").Id]));
        Assert.Equal("IMG_2041.JPG konnte nicht in MatPixel geöffnet werden: Zugriff verweigert", error.Message);
        Assert.Empty(MatPixelOrders.Folders());
    }

    // ---- The copy --------------------------------------------------------------------------------------------------

    [MagickFact]
    public async Task What_matpixel_saves_lies_beside_the_original_with_its_facts_and_its_words()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var photo = TestData.Photo("IMG_2041.JPG");
        await CatalogService.SetFlagAsync([photo.Id], PhotoFlag.Pick);
        await CatalogService.ChangeMarksAsync([photo.Id], marks => marks with { Caption = "Der See um sieben", Creator = "Anna", Copyright = "© Anna 2024", Label = ColorLabel.Red });
        await DevelopService.SaveAsync(photo.Id, new DevelopSettings { Exposure = 0.4 });
        photo = TestData.Photo("IMG_2041.JPG");
        var local = LocalOf(folder, photo.Path);
        var (bytes, sidecar, written) = (File.ReadAllBytes(local), File.ReadAllBytes(local + ".xmp"), File.GetLastWriteTimeUtc(local));
        await MatPixelService.OpenAsync([photo.Id]);

        // MatPixel is still writing: nothing happens before result.json is there
        var order = Path.GetDirectoryName(_data.Orders[0])!;
        File.WriteAllBytes(Path.Combine(order, "result.jpg"), Picture(Red, SKEncodedImageFormat.Jpeg, 640, 400));
        await MatPixelService.LookAsync();
        Assert.Empty(_copies);

        Save(_data.Orders[0], Red);
        await MatPixelService.LookAsync();

        var taken = Assert.Single(_copies);
        Assert.Equal((Lake, "2024.07.14 Sommer am See", "IMG_2041 (bearbeitet).jpg", true, photo.Id), (taken.AlbumPath, taken.Place, taken.FileName, taken.IsNew, taken.OriginalId));
        var copy = TestData.Photo("IMG_2041 (bearbeitet).jpg");
        Assert.Equal((taken.PhotoId, 640, 400), (copy.Id, copy.Width, copy.Height));
        Assert.Equal((photo.TakenDate, photo.CameraMake, photo.CameraModel, photo.FNumber, photo.ExposureTime, photo.Iso, photo.FocalLength),
            (copy.TakenDate, copy.CameraMake, copy.CameraModel, copy.FNumber, copy.ExposureTime, copy.Iso, copy.FocalLength));
        Assert.NotNull(photo.Latitude);
        Assert.Equal(photo.Latitude!.Value, copy.Latitude!.Value, 6);
        Assert.Equal(photo.Longitude!.Value, copy.Longitude!.Value, 6);
        Assert.Equal(new PhotoMarks { Title = photo.Marks.Title, Caption = "Der See um sieben", Keywords = photo.Marks.Keywords, Creator = "Anna", Copyright = "© Anna 2024" }, copy.Marks);
        Assert.False(copy.IsEdited);
        Assert.Equal(copy.Marks, XmpSidecar.Read(LocalOf(folder, copy.Path))!.Marks);

        // the file: MatPixel's pixels byte for byte, the facts in it – upright, without the small preview, without what MatPixel wrote of itself
        using var file = new MagickImage(LocalOf(folder, copy.Path));
        var exif = file.GetExifProfile()!;
        Assert.Equal((1, "2024:07:14 10:12:05"), ((int)exif.GetValue(ExifTag.Orientation)!.Value, photo.TakenDate.Year == 2024 ? exif.GetValue(ExifTag.DateTimeOriginal)!.Value : null));
        Assert.Equal((640u, 400u), ((uint)exif.GetValue(ExifTag.PixelXDimension)!.Value, (uint)exif.GetValue(ExifTag.PixelYDimension)!.Value));
        Assert.Equal(0u, exif.ThumbnailLength);
        Assert.StartsWith("MatPhoto", exif.GetValue(ExifTag.Software)!.Value);
        var picture = File.ReadAllBytes(Path.Combine(order, "result.jpg"));
        Assert.Equal(Scan(picture), Scan(File.ReadAllBytes(LocalOf(folder, copy.Path))));

        // the original never changes; another look finds nothing new
        Assert.Equal((bytes, sidecar, written), (File.ReadAllBytes(local), File.ReadAllBytes(local + ".xmp"), File.GetLastWriteTimeUtc(local)), new SameFiles());
        Assert.Equal(photo, TestData.Photo("IMG_2041.JPG"));
        await MatPixelService.LookAsync();
        Assert.Single(_copies);
        Assert.Empty(_refused);
    }

    [MagickFact]
    public async Task A_png_carries_the_facts_too_and_stays_the_same_picture()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var photo = TestData.Photo("IMG_2041.JPG");
        await MatPixelService.OpenAsync([photo.Id]);
        Save(_data.Orders[0], Green, "png");
        await MatPixelService.LookAsync();

        var copy = TestData.Photo("IMG_2041 (bearbeitet).png");
        Assert.Equal((photo.TakenDate, photo.CameraModel, photo.Iso), (copy.TakenDate, copy.CameraModel, copy.Iso));
        Assert.Equal(photo.Latitude!.Value, copy.Latitude!.Value, 6);
        using var file = new MagickImage(LocalOf(folder, copy.Path));
        Assert.Equal(1, (int)file.GetExifProfile()!.GetValue(ExifTag.Orientation)!.Value);
        using var bitmap = SKBitmap.Decode(LocalOf(folder, copy.Path));
        Assert.Equal((640, 400, Green), (bitmap.Width, bitmap.Height, bitmap.GetPixel(5, 5)));
    }

    [MagickFact]
    public async Task The_next_picture_takes_the_place_of_the_copy_and_its_marks_stay()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        await MatPixelService.OpenAsync([TestData.Photo("IMG_2041.JPG").Id]);
        Save(_data.Orders[0], Red);
        await MatPixelService.LookAsync();
        var first = TestData.Photo("IMG_2041 (bearbeitet).jpg");
        await CatalogService.SetRatingAsync([first.Id], 5);
        await CatalogService.ChangeMarksAsync([first.Id], marks => marks with { Title = "Mein Bild" });
        AssertIsRed(await ThumbnailService.GetThumbnailAsync(TestData.Photo("IMG_2041 (bearbeitet).jpg")));

        // the same kind: the same file, a new picture, also in the thumbnails
        Save(_data.Orders[0], Green);
        await MatPixelService.LookAsync();
        var second = TestData.Photo("IMG_2041 (bearbeitet).jpg");
        Assert.Equal((first.Id, false), (second.Id, _copies[1].IsNew));
        Assert.Equal((5, "Mein Bild"), (second.Marks.Rating, second.Marks.Title));
        Assert.True(second.Modified > first.Modified);
        AssertIsGreen(await ThumbnailService.GetThumbnailAsync(second));
        Assert.Equal(first.TakenDate, second.TakenDate);

        // a PNG this time: the copy goes by its new name, with its sidecar and in its collections
        var collection = await CollectionService.SaveAsync(null, "Beste", "", null);
        await CollectionService.AddAsync(collection.Id, [second.Id]);
        Save(_data.Orders[0], Red, "png");
        await MatPixelService.LookAsync();
        var third = TestData.Photo("IMG_2041 (bearbeitet).png");
        Assert.Equal((first.Id, 5, "Mein Bild", false), (third.Id, third.Marks.Rating, third.Marks.Title, _copies[2].IsNew));
        Assert.Equal([third.Path], CollectionService.Find(collection.Id)!.Items);
        Assert.False(File.Exists(LocalOf(folder, second.Path)));
        Assert.False(File.Exists(LocalOf(folder, second.Path) + ".xmp"));
        Assert.Equal(5, XmpSidecar.Read(LocalOf(folder, third.Path))!.Marks.Rating);
        Assert.Equal(18, CatalogService.Count(PhotoScope.Everything));

        // another computer learns it from the journal
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(folder);
        Assert.Equal(5, TestData.Photo("IMG_2041 (bearbeitet).png").Marks.Rating);
        Assert.Equal(18, CatalogService.Count(PhotoScope.Everything));
    }

    [MagickFact]
    public async Task After_a_restart_matphoto_still_knows_its_orders_and_their_copies()
    {
        var folder = _data.Samples();
        var library = await TestData.OpenFolderAsync(folder);
        await MatPixelService.OpenAsync([TestData.Photo("IMG_2041.JPG").Id]);

        // MatPhoto ends; MatPixel saves; MatPhoto starts – and waits until its library is open
        Restart();
        Save(_data.Orders[0], Red);
        await MatPixelService.LookAsync();
        Assert.Empty(_copies);
        MatPixelService.Start();
        await LibraryService.OpenAsync(library.Id);
        await UntilAsync(() => _copies.Count == 1);
        MatPixelService.Stop();
        var first = TestData.Photo("IMG_2041 (bearbeitet).jpg");

        // and once more: the next picture goes into the same copy, the one of before is not taken twice
        Restart();
        await LibraryService.OpenAsync(library.Id);
        await MatPixelService.LookAsync();
        Assert.Single(_copies);
        Save(_data.Orders[0], Green);
        await MatPixelService.LookAsync();
        Assert.Equal((first.Id, false), (_copies[1].PhotoId, _copies[1].IsNew));
        AssertIsGreen(File.ReadAllBytes(LocalOf(folder, first.Path)));

        // an index made anew has other rows: the copy is found by its file
        Restart();
        Directory.Delete(Path.Combine(AppPaths.DataDirectory, "libraries"), recursive: true);
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        Save(_data.Orders[0], Red);
        await MatPixelService.LookAsync();
        Assert.False(_copies[2].IsNew);
        Assert.Equal(18, CatalogService.Count(PhotoScope.Everything));
    }

    [MagickFact]
    public async Task A_copy_that_is_gone_is_made_anew_and_one_somebody_else_wrote_is_left_alone()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        await MatPixelService.OpenAsync([TestData.Photo("IMG_2041.JPG").Id]);
        Save(_data.Orders[0], Red);
        await MatPixelService.LookAsync();
        await TrashService.TrashPhotosAsync([_copies[0].PhotoId]);

        Save(_data.Orders[0], Green);
        await MatPixelService.LookAsync();
        Assert.True(_copies[1].IsNew);
        var second = TestData.Photo("IMG_2041 (bearbeitet).jpg");
        AssertIsGreen(File.ReadAllBytes(LocalOf(folder, second.Path)));

        // another program works on the copy: its file is never replaced, whether MatPhoto saw that already or not
        var foreign = Picture(new SKColor(10, 10, 200), SKEncodedImageFormat.Jpeg, 300, 200);
        File.WriteAllBytes(LocalOf(folder, second.Path), foreign);
        Save(_data.Orders[0], Red);
        await MatPixelService.LookAsync();
        Assert.Equal((true, "IMG_2041 (bearbeitet) (2).jpg"), (_copies[2].IsNew, _copies[2].FileName));
        Assert.Equal(foreign, File.ReadAllBytes(LocalOf(folder, second.Path)));
        File.WriteAllBytes(LocalOf(folder, $"{Lake}/{_copies[2].FileName}"), foreign);
        await LibraryService.ScanAsync();
        Save(_data.Orders[0], Green);
        await MatPixelService.LookAsync();
        Assert.Equal((true, "IMG_2041 (bearbeitet) (3).jpg"), (_copies[3].IsNew, _copies[3].FileName));
    }

    [MagickFact]
    public async Task A_name_that_is_taken_gets_a_number_and_two_photos_two_copies()
    {
        var folder = _data.Samples();
        var stranger = Picture(Green, SKEncodedImageFormat.Jpeg, 300, 200);
        File.WriteAllBytes(LocalOf(folder, $"{Lake}/IMG_2041 (bearbeitet).jpg"), stranger);
        await TestData.OpenFolderAsync(folder);
        await MatPixelService.OpenAsync([TestData.Photo("IMG_2041.JPG").Id]);
        await MatPixelService.OpenAsync([TestData.Photo("IMG_2041.JPG").Id]);
        Save(_data.Orders[0], Red);
        Save(_data.Orders[1], Red);
        await MatPixelService.LookAsync();
        Assert.Equal(["IMG_2041 (bearbeitet) (2).jpg", "IMG_2041 (bearbeitet) (3).jpg"], _copies.Select(copy => copy.FileName).Order());
        Assert.Equal(stranger, File.ReadAllBytes(LocalOf(folder, $"{Lake}/IMG_2041 (bearbeitet).jpg")));

        // an English MatPhoto names the copy in English
        using (GermanTexts.English())
        {
            await MatPixelService.OpenAsync([TestData.Photo("IMG_2047.JPG").Id]);
        }

        Save(_data.Orders[2], Red);
        await MatPixelService.LookAsync();
        Assert.Equal("IMG_2047 (edited).jpg", _copies[2].FileName);
    }

    [MagickFact]
    public async Task The_copy_follows_its_original_into_another_album_and_stays_without_it()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        await MatPixelService.OpenAsync([TestData.Photo("IMG_2041.JPG").Id]);
        await MatPixelService.OpenAsync([TestData.Photo("IMG_2047.JPG").Id]);
        const string hike = "2025/2025.05.03 Wanderung im Harz";
        await AlbumService.MovePhotosAsync([TestData.Photo("IMG_2041.JPG").Id], hike);
        Save(_data.Orders[0], Red);
        await MatPixelService.LookAsync();
        Assert.Equal((hike, "2025.05.03 Wanderung im Harz"), (_copies[0].AlbumPath, _copies[0].Place));

        // the copy moves: the next picture goes to it, not back beside the original
        await AlbumService.MovePhotosAsync([_copies[0].PhotoId], Lake);
        Save(_data.Orders[0], Green);
        await MatPixelService.LookAsync();
        Assert.Equal((Lake, false, _copies[0].PhotoId), (_copies[1].AlbumPath, _copies[1].IsNew, _copies[1].PhotoId));

        // the original went into the trash: its album and its words are remembered
        var gone = TestData.Photo("IMG_2047.JPG");
        await TrashService.TrashPhotosAsync([gone.Id]);
        Save(_data.Orders[1], Red);
        await MatPixelService.LookAsync();
        Assert.Equal((Lake, "IMG_2047 (bearbeitet).jpg", null), (_copies[2].AlbumPath, _copies[2].FileName, _copies[2].OriginalId));
        Assert.Equal((gone.Marks.Keywords.Count, gone.TakenDate, 0), (TestData.Photo("IMG_2047 (bearbeitet).jpg").Marks.Keywords.Count, TestData.Photo("IMG_2047 (bearbeitet).jpg").TakenDate,
            TestData.Photo("IMG_2047 (bearbeitet).jpg").Marks.Rating));
    }

    [MagickFact]
    public async Task The_copy_of_a_photo_without_a_date_has_none_either_and_stays_beside_it()
    {
        var folder = _data.Samples();
        Directory.CreateDirectory(Path.Combine(folder, "Zeichnungen"));
        var undated = LocalOf(folder, "Zeichnungen/zeichnung.png");
        File.WriteAllBytes(undated, Picture(Red, SKEncodedImageFormat.Png, 300, 200));
        File.SetLastWriteTimeUtc(undated, new DateTime(2024, 7, 14, 9, 0, 0, DateTimeKind.Utc));
        await TestData.OpenFolderAsync(folder);
        var photo = TestData.Photo("zeichnung.png");
        Assert.True(photo.Traits.HasFlag(PhotoTraits.Undated));
        await MatPixelService.OpenAsync([photo.Id]);
        Save(_data.Orders[0], Green);
        await MatPixelService.LookAsync();
        var copy = TestData.Photo("zeichnung (bearbeitet).jpg");
        Assert.True(copy.Traits.HasFlag(PhotoTraits.Undated));
        Assert.InRange(copy.TakenDate - photo.TakenDate, TimeSpan.Zero, TimeSpan.FromMinutes(1));
    }

    // ---- Now or later ----------------------------------------------------------------------------------------------

    [MagickFact]
    public async Task A_library_that_is_closed_or_away_gets_its_picture_when_it_is_back()
    {
        var folder = _data.Samples();
        var library = await TestData.OpenFolderAsync(folder);
        await MatPixelService.OpenAsync([TestData.Photo("IMG_2041.JPG").Id]);

        // another library is open: its photos have the same ids, and nothing goes there
        var other = await TestData.OpenFolderAsync(_data.Samples("Andere"), "Andere");
        Save(_data.Orders[0], Red);
        await MatPixelService.LookAsync();
        Assert.Empty(_copies);
        Assert.Equal(17, CatalogService.Count(PhotoScope.Everything));
        Assert.NotEqual(library.Id, other.Id);

        // its own is open, but the disk went away without a word: it waits, and says nothing
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        Directory.Move(folder, folder + " weg");
        await MatPixelService.LookAsync();
        Assert.Empty(_copies);
        Assert.False(Directory.Exists(folder));

        // MatPhoto sees that it is away, then that it is back
        MatPixelService.Start();
        LibraryService.Close();
        await LibraryService.OpenAsync(library.Id);
        Assert.Equal(LibraryState.Offline, LibraryService.Status.State);
        Directory.Move(folder + " weg", folder);
        await LibraryService.ScanAsync();
        await UntilAsync(() => _copies.Count == 1);
        Assert.Equal("IMG_2041 (bearbeitet).jpg", _copies[0].FileName);
        Assert.Empty(_refused);
        Assert.Equal(18, CatalogService.Count(PhotoScope.Everything));
    }

    [Fact]
    public async Task A_file_that_is_no_picture_is_told_once_and_a_path_is_never_followed()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var before = Files(folder);
        await MatPixelService.OpenAsync([TestData.Photo("IMG_2041.JPG").Id]);
        var order = Path.GetDirectoryName(_data.Orders[0])!;
        File.WriteAllText(Path.Combine(order, "result.jpg"), "kein Bild");
        File.WriteAllText(Path.Combine(order, "result.json"), """{"file":"result.jpg","at":"2026-12-26T10:00:00Z"}""");
        await MatPixelService.LookAsync();
        await MatPixelService.LookAsync();
        Assert.Equal("IMG_2041 (bearbeitet) kam nicht ins Album: Das Bild ist kein lesbares JPEG oder PNG.", Assert.Single(_refused));

        foreach (var name in new[] { "../../secret.jpg", @"..\\..\\secret.jpg", "C:secret.jpg", "..", "" })
        {
            File.WriteAllText(Path.Combine(order, "result.json"), $$"""{"file":"{{name}}","at":"2026-12-26T11:00:00Z"}""");
            await MatPixelService.LookAsync();
        }

        File.WriteAllText(Path.Combine(order, "result.json"), "[]");
        await MatPixelService.LookAsync();
        Assert.Single(_refused);
        Assert.Empty(_copies);
        Assert.Equal(before, Files(folder));

        // the next save is a picture
        Save(_data.Orders[0], Red);
        await MatPixelService.LookAsync();
        Assert.Single(_copies);
    }

    [FactNotOnLinux("the time a folder was made cannot be set on Linux")]
    public async Task Orders_go_after_thirty_days_but_never_a_picture_that_waits()
    {
        var folder = _data.Samples();
        var library = await TestData.OpenFolderAsync(folder);
        var photo = TestData.Photo("IMG_2041.JPG");
        for (var index = 0; index < 4; index++)
        {
            await MatPixelService.OpenAsync([photo.Id]);
        }

        var folders = _data.Orders.Select(order => Path.GetDirectoryName(order)!).ToList();
        Save(_data.Orders[1], Red);
        await MatPixelService.LookAsync();
        LibraryService.Close();
        Save(_data.Orders[2], Red);
        foreach (var old in folders.Take(3))
        {
            Directory.SetCreationTimeUtc(old, DateTime.UtcNow.AddDays(-31));
        }

        Directory.SetCreationTimeUtc(folders[3], DateTime.UtcNow.AddDays(-29));

        // one that got no further than its folder
        var unfinished = MatPixelOrders.NewFolder();
        Directory.SetCreationTimeUtc(unfinished, DateTime.UtcNow.AddDays(-2));
        await MatPixelService.LookAsync();
        Assert.Equal([false, false, true, true, false], [.. folders.Select(Directory.Exists), Directory.Exists(unfinished)]);

        // taken over, it goes too; the copy stays
        await LibraryService.OpenAsync(library.Id);
        await MatPixelService.LookAsync();
        Assert.Equal(2, _copies.Count);
        await MatPixelService.LookAsync();
        Assert.Equal([folders[3]], MatPixelOrders.Folders());
        Assert.Equal(19, CatalogService.Count(PhotoScope.Everything));
    }

    // ---- MatPixel on this computer ---------------------------------------------------------------------------------

    [Fact]
    public void The_program_and_its_version_are_read_where_the_contract_says()
    {
        // Windows: MatPixel.exe in the folder of the uninstall entry
        var folder = Directory.CreateDirectory(Path.Combine(_data.Folder, "Programs", "MatPixel")).FullName;
        Assert.Null(MatPixelProgram.FromFolder(null));
        Assert.Null(MatPixelProgram.FromFolder(folder));
        File.Copy(typeof(MatPixelTests).Assembly.Location, Path.Combine(folder, "MatPixel.exe"));
        Assert.Equal(Path.Combine(folder, "MatPixel.exe"), MatPixelProgram.FromFolder(folder)!.Path);
        if (OperatingSystem.IsWindows())
        {
            var version = FileVersionInfo.GetVersionInfo(Path.Combine(folder, "MatPixel.exe"));
            Assert.Equal(new Version(version.FileMajorPart, version.FileMinorPart, version.FileBuildPart), MatPixelProgram.FromFolder(folder)!.Version);
        }

        // macOS: the bundle and its Info.plist
        var bundle = Path.Combine(_data.Folder, "MatPixel.app");
        Assert.Null(MatPixelProgram.FromBundle(bundle));
        Directory.CreateDirectory(Path.Combine(bundle, "Contents"));
        File.WriteAllText(Path.Combine(bundle, "Contents", "Info.plist"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0"><dict><key>CFBundleShortVersionString</key><string>0.1.12</string></dict></plist>
            """);
        Assert.Equal((bundle, new Version(0, 1, 12)), (MatPixelProgram.FromBundle(bundle)!.Path, MatPixelProgram.FromBundle(bundle)!.Version));

        MatPixelState Of(string? version) => MatPixelProgram.StateOf(new MatPixelProgram.Installed("MatPixel", version is null ? null : Version.Parse(version)));
        Assert.Equal([MatPixelState.Missing, MatPixelState.TooOld, MatPixelState.TooOld, MatPixelState.Ready, MatPixelState.Ready, MatPixelState.Ready],
            [MatPixelProgram.StateOf(null), Of("0.1.12"), Of("0.1.99"), Of("0.2.0"), Of("1.0.0"), Of(null)]);

        // MatLauncher leads to its page
        Assert.False(MatPixelService.ShowInLauncher());
        _data.MatLauncher = Path.Combine(_data.Folder, "MatLauncher.exe");
        Assert.True(MatPixelService.HasLauncher);
        Assert.True(MatPixelService.ShowInLauncher());
        Assert.Equal(["--show-app matpixel"], _data.AskedLauncher);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------

    private void OnCopyTaken(object? sender, MatPixelCopy copy) => _copies.Add(copy);

    private void OnCopyRefused(object? sender, string message) => _refused.Add(message);

    /// <summary>MatPixel saves the picture of an order: the picture – with an EXIF of its own that must not stay –, then result.json.</summary>
    private void Save(string order, SKColor color, string kind = "jpg") => Save(order, color, kind, DateTimeOffset.UtcNow.AddSeconds(_saves++).ToString("O"));

    internal static void Save(string order, SKColor color, string kind, string at)
    {
        var folder = Path.GetDirectoryName(order)!;
        var picture = Picture(color, kind == "png" ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 640, 400);
        if (MagickSupport.IsAvailable)
        {
            using var image = new MagickImage(picture) { Orientation = Orientation.RightTop };
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Orientation, (ushort)6);
            exif.SetValue(ExifTag.Software, "MatPixel");
            exif.SetValue(ExifTag.DateTimeOriginal, "2026:12:26 10:00:00");
            image.SetProfile(exif);
            image.Quality = 95;
            picture = image.ToByteArray(kind == "png" ? MagickFormat.Png : MagickFormat.Jpeg);
        }

        File.WriteAllBytes(Path.Combine(folder, "result." + kind), picture);
        File.WriteAllText(Path.Combine(folder, "result.json"), JsonSerializer.Serialize(new { file = "result." + kind, at }));
    }

    internal static byte[] Picture(SKColor color, SKEncodedImageFormat format, int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var data = bitmap.Encode(format, 95);
        return data.ToArray();
    }

    private static void AssertIsRed(byte[]? picture) => Assert.True(Middle(picture) is { Red: > 150, Green: < 80 });

    private static void AssertIsGreen(byte[]? picture) => Assert.True(Middle(picture) is { Red: < 80, Green: > 120 });

    private static SKColor Middle(byte[]? picture)
    {
        using var bitmap = SKBitmap.Decode(picture);
        return bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
    }

    /// <summary>The compressed pixels of a JPEG: from its first table to its end.</summary>
    private static byte[] Scan(byte[] jpeg) => jpeg[jpeg.AsSpan().IndexOf(new byte[] { 0xFF, 0xDB })..];

    private void Restart()
    {
        MatPixelService.Stop();
        LibraryService.Close();
        Database.Close();
        MatPixelService.ForgetForTests();
    }

    private static string LocalOf(string folder, string path) => Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));

    private static string PhotoOf(string order) => Directory.GetFiles(Path.GetDirectoryName(order)!, "photo.*").Single();

    private static string Files(string folder) => string.Join('\n', Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Where(file => !file.Contains(".thixphoto")).Order()
        .Select(file => $"{file}|{new FileInfo(file).Length}|{File.GetLastWriteTimeUtc(file).Ticks}"));

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var round = 0; round < 500 && !condition(); round++)
        {
            await Task.Delay(20);
        }

        Assert.True(condition());
    }

    private sealed class SameFiles : IEqualityComparer<(byte[] Photo, byte[] Sidecar, DateTime Written)>
    {
        public bool Equals((byte[] Photo, byte[] Sidecar, DateTime Written) left, (byte[] Photo, byte[] Sidecar, DateTime Written) right) =>
            left.Photo.AsSpan().SequenceEqual(right.Photo) && left.Sidecar.AsSpan().SequenceEqual(right.Sidecar) && left.Written == right.Written;

        public int GetHashCode((byte[] Photo, byte[] Sidecar, DateTime Written) value) => value.Photo.Length;
    }
}

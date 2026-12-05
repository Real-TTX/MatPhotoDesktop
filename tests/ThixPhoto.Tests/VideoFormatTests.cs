using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Tests;

/// <summary>
/// The video format (docs/FORMAT.md "Videos"): the four properties in the sidecar – the strict number (the table both apps test), the writing in every form,
/// marks and developments leaving them as they are, photos ignoring them, Adobe's sidecar of a Live Photo staying the photo's –, the edit of a folder library
/// (sidecar, journal, index, a second computer, a sidecar that cannot be read), an index of schema 6 reading the sidecars of videos again.
/// </summary>
public sealed class VideoFormatTests : IDisposable
{
    private const string Album = "2024/2024.06.01 Videos";
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Theory]
    [InlineData("1.2", 1200)]
    [InlineData("45", 45000)]
    [InlineData("0.033", 33)]
    [InlineData("0.0335", 34)]
    [InlineData("0.0334", 33)]
    [InlineData(" 1.5 ", 1500)]
    [InlineData("0", 0)]
    [InlineData("86400", 86_400_000)]
    [InlineData("86400.001", null)]
    [InlineData("+1", null)]
    [InlineData("-1", null)]
    [InlineData("1e3", null)]
    [InlineData("1E3", null)]
    [InlineData("NaN", null)]
    [InlineData("Infinity", null)]
    [InlineData("1,5", null)]
    [InlineData("1.", null)]
    [InlineData(".5", null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    [InlineData("99999999999999999999999999999999", null)]
    [InlineData("0x10", null)]
    [InlineData("1 2", null)]
    [InlineData("00001.5", 1500)]
    [InlineData("000001.5", null)]
    [InlineData("99999", null)]
    [InlineData("86399.9995", 86_400_000)]
    [InlineData("0.0005", 1)]
    [InlineData("0.000499999", 0)]
    [InlineData("1.123456789", 1123)]
    [InlineData("1.1234567891", null)]
    [InlineData("7922816251426433759354395033.5", null)]
    [InlineData("79228162514264337593543950336", null)]
    [InlineData("1.5\n", 1500)]
    [InlineData("1.5\n2", null)]
    [InlineData("１.5", null)]
    public void The_numbers_of_the_video_properties_are_read_strictly(string? text, int? milliseconds) =>
        Assert.Equal(milliseconds, XmpSidecar.ParseSeconds(text));

    [Fact]
    public void A_long_text_counts_as_absent_without_throwing()
    {
        Assert.Null(XmpSidecar.ParseSeconds(new string('9', 100_000)));
        Assert.Null(XmpSidecar.ParseSeconds("1." + new string('0', 100_000)));
        Assert.Null(XmpSidecar.ParseSeconds(new string(' ', 1000) + "1.5x"));
    }

    [Fact]
    public void Garbage_in_the_sidecar_of_a_photo_or_a_video_never_makes_the_read_throw()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_data.Folder, "garbage")).FullName;
        var garbage = new[] { "NaN", "Infinity", "-Infinity", "1e400", "-1e400", "79228162514264337593543950336", "abc", "", "1,5", new string('9', 5000) };
        foreach (var (value, index) in garbage.Select((value, index) => (value, index)))
        {
            foreach (var name in new[] { $"IMG_{index}.JPG", $"MVI_{index}.MOV" })
            {
                var media = Path.Combine(folder, name);
                File.WriteAllBytes(media, []);
                var escaped = System.Security.SecurityElement.Escape(value);
                File.WriteAllText(LibraryLayout.SidecarOf(media), $"""
                    <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
                    <rdf:Description rdf:about="" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/"
                      xmlns:thixphoto="https://thixphoto.de/ns/1.0/" xmlns:mwg-rs="http://www.metadataworkinggroup.com/schemas/regions/"
                      xmlns:stArea="http://ns.adobe.com/xmp/sType/Area#"
                      xmp:Rating="{escaped}" crs:Exposure2012="{escaped}" crs:Contrast2012="{escaped}" thixphoto:Rotation="{escaped}"
                      thixphoto:CropLeft="{escaped}" thixphoto:Angle="{escaped}" thixphoto:TrimStart="{escaped}" thixphoto:TrimEnd="{escaped}"
                      thixphoto:PosterTime="{escaped}" thixphoto:Mute="{escaped}">
                      <mwg-rs:Regions rdf:parseType="Resource"><mwg-rs:RegionList><rdf:Bag><rdf:li rdf:parseType="Resource">
                        <mwg-rs:Type>Face</mwg-rs:Type><mwg-rs:Name>Lena</mwg-rs:Name>
                        <mwg-rs:Area stArea:x="{escaped}" stArea:y="0.5" stArea:w="{escaped}" stArea:h="0.2" stArea:unit="normalized"/>
                      </rdf:li></rdf:Bag></mwg-rs:RegionList></mwg-rs:Regions>
                    </rdf:Description></rdf:RDF></x:xmpmeta>
                    """);

                var read = XmpSidecar.Read(media, out var status);

                Assert.Equal(SidecarStatus.Read, status);
                Assert.NotNull(read);
                Assert.InRange(read.Marks.Rating, 0, 5);
                Assert.True(double.IsFinite(read.Develop.Exposure) && double.IsFinite(read.Develop.Contrast) && double.IsFinite(read.Develop.Angle)
                    && double.IsFinite(read.Develop.CropLeft), value);
                Assert.InRange(read.Develop.Rotation, 0, 3);
                Assert.All(read.Marks.Faces, face => Assert.True(double.IsFinite(face.X) && double.IsFinite(face.Width), value));
                Assert.True(read.Video.IsDefault, value);
            }
        }
    }

    [Theory]
    [InlineData(1200, "1.2")]
    [InlineData(45000, "45")]
    [InlineData(33, "0.033")]
    [InlineData(0, "0")]
    [InlineData(1001, "1.001")]
    public void The_numbers_are_written_with_at_most_three_decimals_and_no_trailing_zeros(int milliseconds, string text) =>
        Assert.Equal(text, XmpSidecar.FormatSeconds(milliseconds));

    [Fact]
    public void A_video_edit_goes_into_the_sidecar_and_back_and_marks_leave_it_byte_for_byte()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_data.Folder, "v")).FullName;
        var video = Path.Combine(folder, "CLIP0001.3GP");
        File.WriteAllBytes(video, [0]);
        var edit = new VideoEdit { TrimStartMs = 1000, TrimEndMs = 4000, PosterTimeMs = 2500, Mute = true };
        XmpSidecar.Write(video, PhotoMarks.Empty, DevelopSettings.Default with { Rotation = 1 }, video: edit);

        var read = XmpSidecar.Read(video)!;
        Assert.Equal(edit, read.Video);
        Assert.Equal(1, read.Develop.Rotation);
        var text = File.ReadAllText(LibraryLayout.SidecarOf(video));
        Assert.Contains("thixphoto:TrimStart=\"1\"", text, StringComparison.Ordinal);
        Assert.Contains("thixphoto:PosterTime=\"2.5\"", text, StringComparison.Ordinal);
        Assert.Contains("thixphoto:Mute=\"True\"", text, StringComparison.Ordinal);

        // a star, a keyword and a face, and a development: the four stay as they were
        XmpSidecar.Write(video, read.Marks with { Rating = 4, Keywords = ["Handy"], Faces = [new FaceRegion { Name = "Lena", X = 0.1, Y = 0.1, Width = 0.2, Height = 0.2 }] },
            read.Develop with { Exposure = 0.5 });
        var after = XmpSidecar.Read(video)!;
        Assert.Equal(edit, after.Video);
        Assert.Equal(4, after.Marks.Rating);
        foreach (var attribute in new[] { "TrimStart=\"1\"", "TrimEnd=\"4\"", "PosterTime=\"2.5\"", "Mute=\"True\"" })
        {
            Assert.Contains(attribute, File.ReadAllText(LibraryLayout.SidecarOf(video)), StringComparison.Ordinal);
        }

        // an empty edit removes them
        XmpSidecar.Write(video, after.Marks, after.Develop, video: VideoEdit.Empty);
        Assert.DoesNotContain("TrimStart", File.ReadAllText(LibraryLayout.SidecarOf(video)), StringComparison.Ordinal);
        Assert.Equal(VideoEdit.Empty, XmpSidecar.Read(video)!.Video);
    }

    [Fact]
    public void The_properties_are_read_as_elements_of_any_description_and_written_in_one_form_only()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_data.Folder, "e")).FullName;
        var video = Path.Combine(folder, "MVI_0001.MOV");
        File.WriteAllBytes(video, [0]);
        File.WriteAllText(LibraryLayout.SidecarOf(video), """
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmp:Rating="2"/>
            <rdf:Description rdf:about="" xmlns:thixphoto="https://thixphoto.de/ns/1.0/">
              <thixphoto:TrimStart>0.5</thixphoto:TrimStart><thixphoto:TrimEnd>1,5</thixphoto:TrimEnd><thixphoto:Mute>true</thixphoto:Mute>
            </rdf:Description></rdf:RDF></x:xmpmeta>
            """);

        var read = XmpSidecar.Read(video)!;
        Assert.Equal(new VideoEdit { TrimStartMs = 500, TrimEndMs = null, Mute = true }, read.Video);

        XmpSidecar.Write(video, read.Marks, read.Develop, video: read.Video with { TrimEndMs = 1500 });
        var document = XDocument.Parse(File.ReadAllText(LibraryLayout.SidecarOf(video)));
        Assert.Single(document.Descendants(XmpSidecar.Thix + "TrimStart").Concat(document.Descendants().SelectMany(element => element.Attributes(XmpSidecar.Thix + "TrimStart")).Select(attribute => attribute.Parent!)));
        Assert.Empty(document.Descendants(XmpSidecar.Thix + "TrimEnd"));
        Assert.Equal(1500, XmpSidecar.Read(video)!.Video.TrimEndMs);
    }

    [Fact]
    public void A_photo_ignores_the_video_properties_and_its_writes_keep_them()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_data.Folder, "p")).FullName;
        var photo = Path.Combine(folder, "IMG_0001.JPG");
        File.WriteAllBytes(photo, [0]);
        File.WriteAllText(LibraryLayout.SidecarOf(photo), """
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:thixphoto="https://thixphoto.de/ns/1.0/" thixphoto:TrimStart="2" thixphoto:Mute="True"/>
            </rdf:RDF></x:xmpmeta>
            """);

        Assert.Equal(VideoEdit.Empty, XmpSidecar.Read(photo)!.Video);
        XmpSidecar.Write(photo, PhotoMarks.Empty with { Rating = 3 }, DevelopSettings.Default);
        var text = File.ReadAllText(LibraryLayout.SidecarOf(photo));
        Assert.Contains("thixphoto:TrimStart=\"2\"", text, StringComparison.Ordinal);
        Assert.Contains("thixphoto:Mute=\"True\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Adobes_sidecar_of_a_live_photo_stays_the_photos()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_data.Folder, "live")).FullName;
        var photo = Path.Combine(folder, "IMG_0001.HEIC");
        var video = Path.Combine(folder, "IMG_0001.MOV");
        File.WriteAllBytes(photo, [0]);
        File.WriteAllBytes(video, [0]);
        XmpSidecar.Write(Path.Combine(folder, "x.jpg"), PhotoMarks.Empty with { Rating = 5 }, DevelopSettings.Default);
        File.Move(LibraryLayout.SidecarOf(Path.Combine(folder, "x.jpg")), LibraryLayout.AdobeSidecarOf(photo));

        Assert.Equal(5, XmpSidecar.Read(photo)!.Marks.Rating);
        Assert.Null(XmpSidecar.Read(video));
        Assert.Null(LibraryLayout.ExistingSidecarOf(video));

        // a video alone takes it
        File.Delete(photo);
        Assert.Equal(5, XmpSidecar.Read(video)!.Marks.Rating);
    }

    [Fact]
    public async Task An_edit_goes_into_the_sidecar_the_journal_and_the_index_and_a_second_computer_sees_it()
    {
        var nas = await OpenAsync("h263-amr.3gp", "CLIP0001.3GP");
        var clip = TestData.Photo("CLIP0001.3GP");
        var edit = new VideoEdit { TrimStartMs = 1000, TrimEndMs = 2500, PosterTimeMs = 1500, Mute = true };
        var saved = await VideoService.SaveEditAsync(clip.Id, new VideoEditChange(edit, 1, false, VideoEdit.Empty, 0, false));

        Assert.Equal(edit, saved.Edit);
        var sidecar = XmpSidecar.Read(Local(nas, clip.Path))!;
        Assert.Equal((edit, 1), (sidecar.Video, sidecar.Develop.Rotation));
        var indexed = TestData.Photo("CLIP0001.3GP");
        Assert.Equal((edit, 1, false), (indexed.VideoEdit, indexed.VideoRotation, indexed.VideoFlip));
        Assert.Equal(edit.Stamp(1, false), indexed.EditStamp);
        Assert.Contains(Directory.GetFiles(LibraryLayout.JournalDirectory(nas), "*", SearchOption.AllDirectories).SelectMany(File.ReadAllLines),
            line => line.Contains("CLIP0001.3GP", StringComparison.Ordinal));

        // Ben's computer reads the journal and has the edit
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(nas);
        var ben = TestData.Photo("CLIP0001.3GP");
        Assert.Equal((edit, 1), (ben.VideoEdit, ben.VideoRotation));

        // Ben changes only the poster; Anna's mute set meanwhile on her computer stays (only what the view changed goes onto what the library has)
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        await VideoService.SaveEditAsync(clip.Id, new VideoEditChange(edit with { Mute = false }, 1, false, edit, 1, false));
        _data.UseComputer("ben-pc");
        await LibraryService.OpenAsync();
        await VideoService.SaveEditAsync(ben.Id, new VideoEditChange(edit with { PosterTimeMs = 2000 }, 1, false, edit, 1, false));
        var both = XmpSidecar.Read(Local(nas, clip.Path))!.Video;
        Assert.Equal(edit with { Mute = false, PosterTimeMs = 2000 }, both);

        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        Assert.True(await LibraryService.PollAsync());
        Assert.Equal(both, TestData.Photo("CLIP0001.3GP").VideoEdit);
    }

    [Fact]
    public async Task A_range_shorter_than_a_tenth_of_a_second_is_refused_and_a_sidecar_that_cannot_be_read_is_never_written_over()
    {
        var nas = await OpenAsync("h263-amr.3gp", "CLIP0002.3GP");
        var clip = TestData.Photo("CLIP0002.3GP");
        var error = await Assert.ThrowsAsync<BusinessException>(() => VideoService.SaveEditAsync(clip.Id,
            new VideoEditChange(new VideoEdit { TrimStartMs = 1000, TrimEndMs = 1099 }, 0, false, VideoEdit.Empty, 0, false)));
        Assert.Equal("trimEndMs", error.Field);

        XmpSidecar.Write(Local(nas, clip.Path), PhotoMarks.Empty with { Rating = 2 }, DevelopSettings.Default);
        var sidecar = LibraryLayout.SidecarOf(Local(nas, clip.Path));
        var before = await File.ReadAllTextAsync(sidecar);
        using (new FileStream(sidecar, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAsync<IOException>(() => VideoService.SaveEditAsync(clip.Id,
                new VideoEditChange(new VideoEdit { Mute = true }, 0, false, VideoEdit.Empty, 0, false)));
        }

        Assert.Equal(before, await File.ReadAllTextAsync(sidecar));
    }

    [Fact]
    public async Task An_index_of_schema_6_reads_the_sidecars_of_videos_again()
    {
        var nas = await OpenAsync("h263-amr.3gp", "CLIP0003.3GP");
        var clip = TestData.Photo("CLIP0003.3GP");
        var library = LibraryService.Current!;
        var index = Path.Combine(AppPaths.LibraryDirectory(library.Id), "index.db");
        LibraryService.Close();

        // a ThixPhoto of schema 6 indexed the sidecar without reading the video properties
        XmpSidecar.Write(Local(nas, clip.Path), PhotoMarks.Empty, DevelopSettings.Default, video: new VideoEdit { TrimStartMs = 500 });
        using (var connection = new SqliteConnection($"Data Source={index};Pooling=false"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"UPDATE Photo SET SidecarModified = {new DateTimeOffset(File.GetLastWriteTimeUtc(LibraryLayout.SidecarOf(Local(nas, clip.Path)))).ToUnixTimeMilliseconds()}; PRAGMA user_version = 6";
            command.ExecuteNonQuery();
        }

        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        Assert.Equal(500, TestData.Photo("CLIP0003.3GP").VideoEdit.TrimStartMs);
    }

    [Fact]
    public async Task An_index_of_schema_6_forgets_the_marks_a_video_took_from_the_photo_of_its_live_photo()
    {
        var nas = await OpenAsync("h264-noaudio.mp4", "IMG_0001.MOV");
        var album = Path.Combine(nas, Album.Replace('/', Path.DirectorySeparatorChar));
        using (var bitmap = new SkiaSharp.SKBitmap(64, 48))
        using (var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 80))
        {
            File.WriteAllBytes(Path.Combine(album, "IMG_0001.JPG"), data.ToArray());
        }

        // Lightroom's sidecar of the photo, IMG_0001.xmp
        XmpSidecar.Write(Path.Combine(album, "x.jpg"), PhotoMarks.Empty with { Rating = 5 }, DevelopSettings.Default);
        File.Move(Path.Combine(album, "x.jpg.xmp"), Path.Combine(album, "IMG_0001.xmp"));
        await LibraryService.ScanAsync();
        Assert.Equal((5, 0), (TestData.Photo("IMG_0001.JPG").Marks.Rating, TestData.Photo("IMG_0001.MOV").Marks.Rating));

        // a ThixPhoto of schema 6 gave the video the photo's sidecar: its marks and its time
        var library = LibraryService.Current!;
        var index = Path.Combine(AppPaths.LibraryDirectory(library.Id), "index.db");
        LibraryService.Close();
        using (var connection = new SqliteConnection($"Data Source={index};Pooling=false"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            var stamp = new DateTimeOffset(File.GetLastWriteTimeUtc(Path.Combine(album, "IMG_0001.xmp"))).ToUnixTimeMilliseconds();
            command.CommandText = $"UPDATE Photo SET Rating = 5, SidecarModified = {stamp} WHERE FileName = 'IMG_0001.MOV'; PRAGMA user_version = 6";
            command.ExecuteNonQuery();
        }

        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        Assert.Equal((5, 0), (TestData.Photo("IMG_0001.JPG").Marks.Rating, TestData.Photo("IMG_0001.MOV").Marks.Rating));
    }

    private static string Local(string root, string libraryPath) => LibraryLayout.ToLocal(root, libraryPath);

    private async Task<string> OpenAsync(string fixture, string name)
    {
        var nas = Path.Combine(_data.Folder, "NAS");
        Directory.CreateDirectory(Path.Combine(nas, Album.Replace('/', Path.DirectorySeparatorChar)));
        File.Copy(VideoFixtures.Path(fixture), Path.Combine(nas, Album.Replace('/', Path.DirectorySeparatorChar), name));
        await TestData.OpenFolderAsync(nas);
        return nas;
    }
}

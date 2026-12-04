using ThixPhoto.Core.Files;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Tests;

/// <summary>The library format that people and other programs read: album names, XMP sidecars, the journals of the computers, the media types.</summary>
public sealed class FormatTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Theory]
    [InlineData("2024.07.14 Sommer am See", 2024, 7, 14, "Sommer am See")]
    [InlineData("2024-07-14 Sommer", 2024, 7, 14, "Sommer")]
    [InlineData("20240714 Sommer", 2024, 7, 14, "Sommer")]
    [InlineData("2024.07.14", 2024, 7, 14, "")]
    [InlineData("14.07.2024 Sommer am See", 2024, 7, 14, "Sommer am See")]
    [InlineData("14-07-2024 Sommer", 2024, 7, 14, "Sommer")]
    [InlineData("01.08.2024", 2024, 8, 1, "")]
    public void An_album_name_is_read_as_date_and_title(string name, int year, int month, int day, string title)
    {
        var (date, parsedTitle) = AlbumNames.Parse(name);
        Assert.Equal(new DateOnly(year, month, day), date);
        Assert.Equal(title, parsedTitle);
    }

    [Fact]
    public void An_album_name_without_a_date_is_its_title()
    {
        Assert.Equal((null, "Urlaub"), AlbumNames.Parse("Urlaub"));
        Assert.Equal((null, "31.02.2024 Urlaub"), AlbumNames.Parse("31.02.2024 Urlaub"));
        Assert.Equal((null, "14.07-2024 Urlaub"), AlbumNames.Parse("14.07-2024 Urlaub"));
        Assert.Equal("2026.06.01 Lissabon", AlbumNames.Compose(new DateOnly(2026, 6, 1), "Lissabon", "yyyy.MM.dd"));
        Assert.Equal("2026-06-01", AlbumNames.Compose(new DateOnly(2026, 6, 1), "", "yyyy-MM-dd"));
        Assert.Equal("Ohne Datum", AlbumNames.Compose(null, "Ohne Datum", "yyyy.MM.dd"));
        Assert.Equal("Fotos a b", AlbumNames.Clean("Fotos a/b"));
    }

    [Fact]
    public void Marks_and_development_go_into_the_xmp_file_and_come_back()
    {
        var photo = Path.Combine(_data.Folder, "IMG_1.JPG");
        File.WriteAllBytes(photo, [1, 2, 3]);
        var marks = new PhotoMarks
        {
            Rating = 4,
            Flag = PhotoFlag.Pick,
            Label = ColorLabel.Green,
            Keywords = ["Familie|Julius", "Sommer"],
            Title = "Am See",
            Caption = "Der erste Sprung ins Wasser",
            Creator = "Anna",
            Copyright = "© Anna",
        };
        var develop = new DevelopSettings { Exposure = 0.35, Contrast = 20, Grayscale = true, Rotation = 1, CropLeft = 0.1, CropRight = 0.9 };

        XmpSidecar.Write(photo, marks, develop);
        var read = XmpSidecar.Read(photo);

        Assert.NotNull(read);
        Assert.Equal(marks, read.Marks);
        Assert.Equal(develop, read.Develop);
        var text = File.ReadAllText(LibraryLayout.SidecarOf(photo));
        Assert.Contains("xmp:Rating=\"4\"", text);
        Assert.Contains("crs:Exposure2012", text);
        Assert.Contains("lr:hierarchicalSubject", text);
    }

    [Fact]
    public void A_rejected_photo_is_rating_minus_one_for_other_programs()
    {
        var photo = Path.Combine(_data.Folder, "IMG_2.JPG");
        File.WriteAllBytes(photo, [1]);
        XmpSidecar.Write(photo, new PhotoMarks { Flag = PhotoFlag.Reject }, DevelopSettings.Default);
        Assert.Contains("xmp:Rating=\"-1\"", File.ReadAllText(LibraryLayout.SidecarOf(photo)));
        Assert.Equal(PhotoFlag.Reject, XmpSidecar.Read(photo)!.Marks.Flag);
    }

    [Fact]
    public void What_other_programs_wrote_into_the_xmp_file_stays()
    {
        const string lightroom = """
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/"
                 xmlns:photoshop="http://ns.adobe.com/photoshop/1.0/" xmp:Rating="3" crs:Exposure2012="+0.50" crs:LensProfileEnable="1" photoshop:City="Lissabon" />
             </rdf:RDF>
            </x:xmpmeta>
            """;
        var document = XmpSidecar.Parse(lightroom);
        Assert.Equal(3, XmpSidecar.ReadMarks(document).Rating);
        Assert.Equal(0.5, XmpSidecar.ReadDevelop(document).Exposure);

        var updated = XmpSidecar.Serialize(XmpSidecar.Update(document, new PhotoMarks { Rating = 5 }, DevelopSettings.Default));
        Assert.Contains("crs:LensProfileEnable=\"1\"", updated);
        Assert.Contains("photoshop:City=\"Lissabon\"", updated);
        Assert.Contains("xmp:Rating=\"5\"", updated);
        Assert.DoesNotContain("Exposure2012", updated);
    }

    [Fact]
    public void A_sidecar_of_lightroom_named_like_the_photo_is_read_too()
    {
        var photo = Path.Combine(_data.Folder, "DSC_9.NEF");
        File.WriteAllBytes(photo, [1]);
        File.WriteAllText(LibraryLayout.AdobeSidecarOf(photo), """
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmp:Rating="2" xmp:Label="Red" /></rdf:RDF></x:xmpmeta>
            """);
        var read = XmpSidecar.Read(photo);
        Assert.Equal(2, read!.Marks.Rating);
        Assert.Equal(ColorLabel.Red, read.Marks.Label);
    }

    [Fact]
    public void Every_computer_writes_its_own_journal_and_reads_the_others()
    {
        var root = Path.Combine(_data.Folder, "Bibliothek");
        Directory.CreateDirectory(root);
        var anna = Guid.NewGuid();
        var ben = Guid.NewGuid();
        LibraryJournal.Append(root, anna, [new JournalEntry { Time = DateTimeOffset.UtcNow, Change = JournalChange.Photo, Path = "2024/a.jpg" }]);
        LibraryJournal.Append(root, ben, [new JournalEntry { Time = DateTimeOffset.UtcNow, Change = JournalChange.Moved, Path = "2025/b.jpg", From = "2024/b.jpg" }]);

        var (forAnna, offsets) = LibraryJournal.ReadNew(root, anna, new Dictionary<string, long>());
        Assert.Single(forAnna);
        Assert.Equal("2024/b.jpg", forAnna[0].From);

        // nothing new: nothing comes again
        Assert.Empty(LibraryJournal.ReadNew(root, anna, offsets).Entries);

        // a line still being written (no line end yet) waits for the next look
        File.AppendAllText(LibraryJournal.FileOf(root, ben), "{\"t\":\"2026-01-01T00:00:00Z\",\"c\":\"Photo\",\"p\":\"x");
        Assert.Empty(LibraryJournal.ReadNew(root, anna, offsets).Entries);
    }

    [Theory]
    [InlineData("IMG_1.JPG", true, false)]
    [InlineData("DSC_1.NEF", true, true)]
    [InlineData("IMG_1.HEIC", true, false)]
    [InlineData("clip.mp4", true, false)]
    [InlineData("IMG_1.JPG.xmp", false, false)]
    [InlineData("notes.txt", false, false)]
    [InlineData(".hidden.jpg", false, false)]
    public void Media_are_recognised_by_their_extension(string name, bool isMedia, bool isRaw)
    {
        Assert.Equal(isMedia, MediaFormats.IsMedia(name));
        Assert.Equal(isRaw, MediaFormats.Of(name)?.IsRaw ?? false);
    }

    [Fact]
    public void The_data_folder_of_the_library_is_not_scanned()
    {
        Assert.False(MediaFormats.IsScanned(LibraryLayout.DataFolder));
        Assert.False(MediaFormats.IsScanned("@eaDir"));
        Assert.True(MediaFormats.IsScanned("2024"));
    }
}

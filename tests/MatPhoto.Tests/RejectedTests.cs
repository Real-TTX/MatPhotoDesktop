using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Sources;

namespace MatPhoto.Tests;

/// <summary>
/// "Abgelehnt" is the mark of a throwaway photo (MatPhoto's docs/INBOX-RULES.md, step 1): the moment of the rejection in the sidecar (<c>thixphoto:RejectedAt</c>)
/// – set when the flag becomes reject, kept while it stays, gone with it, none for Lightroom's −1 –; rejected photos out of the memories (Alle Fotos, Favoriten,
/// Entdecken, people, covers, the search) and dimmed or hidden in albums and collections; the view Abgelehnt with "Alle in den Papierkorb"; the timer of a folder
/// library in its manifest, done by the computer that has the library open (a second one too), and MatPhoto's own, only shown.
/// </summary>
public sealed class RejectedTests : IDisposable
{
    private const string Lisbon = "2026/2026.03.08 Städtetrip Lissabon";
    private const string Server = "https://photo.example.com";

    private static readonly DateTimeOffset Monday = new(2026, 12, 7, 9, 30, 0, TimeSpan.Zero);

    private readonly TestData _data = new();

    public void Dispose()
    {
        AppClock.Pin(null);
        _data.Dispose();
    }

    [Fact]
    public void The_moment_of_a_rejection_goes_into_the_sidecar_and_out_again_with_the_flag()
    {
        var photo = Path.Combine(_data.Folder, "IMG_1.JPG");
        File.WriteAllBytes(photo, [0xFF, 0xD8, 0xFF, 0xD9]);
        var rejected = new PhotoMarks { Flag = PhotoFlag.Reject, RejectedAt = Monday };
        XmpSidecar.Write(photo, rejected, DevelopSettings.Default);
        var text = File.ReadAllText(LibraryLayout.SidecarOf(photo));
        Assert.Contains("thixphoto:RejectedAt=\"2026-12-07T09:30:00Z\"", text, StringComparison.Ordinal);
        Assert.Contains("xmp:Rating=\"-1\"", text, StringComparison.Ordinal);
        Assert.Equal(rejected, XmpSidecar.Read(photo)!.Marks);

        // the flag leaves "Abgelehnt": the moment goes in the same write
        XmpSidecar.Write(photo, rejected with { Flag = PhotoFlag.None }, DevelopSettings.Default);
        Assert.DoesNotContain("RejectedAt", File.ReadAllText(LibraryLayout.SidecarOf(photo)), StringComparison.Ordinal);
        Assert.Equal(PhotoMarks.Empty, XmpSidecar.Read(photo)!.Marks);
    }

    [Fact]
    public void A_reject_of_lightroom_has_no_moment_and_a_moment_without_the_flag_counts_nothing()
    {
        static PhotoMarks Marks(string attributes) => XmpSidecar.ReadMarks(XmpSidecar.Parse($"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:thixphoto="https://thixphoto.de/ns/1.0/" {attributes}/>
            </rdf:RDF></x:xmpmeta>
            """));

        Assert.Equal((PhotoFlag.Reject, (DateTimeOffset?)null), (Marks("xmp:Rating=\"-1\"").Flag, Marks("xmp:Rating=\"-1\"").RejectedAt));

        // another program took the flag away and left the moment: it counts only while the photo is rejected
        Assert.Null(Marks("xmp:Rating=\"2\" thixphoto:RejectedAt=\"2026-01-01T00:00:00Z\"").RejectedAt);
        Assert.Equal(Monday, Marks("xmp:Rating=\"-1\" thixphoto:RejectedAt=\"2026-12-07T10:30:00.250+01:00\"").RejectedAt);

        // garbage and a time without its offset are none, never an exception
        Assert.Null(Marks("thixphoto:Flag=\"reject\" thixphoto:RejectedAt=\"gestern\"").RejectedAt);
        Assert.Null(Marks("thixphoto:Flag=\"reject\" thixphoto:RejectedAt=\"2026-12-07T09:30:00\"").RejectedAt);
        Assert.Equal(Monday, Marks("thixphoto:Flag=\"reject\" thixphoto:RejectedAt=\"2026-12-07T09:30:00Z\"").RejectedAt);

        // MatPhoto's marks.rejectedAt: the same reading, none from an older MatPhoto
        var answer = new MatPhotoMarksDto(0, "reject", "none", [], "", "", "", "", RejectedAt: "2026-12-07T09:30:00Z");
        Assert.Equal(Monday, answer.ToMarks().RejectedAt);
        Assert.Null((answer with { RejectedAt = null }).ToMarks().RejectedAt);
        Assert.Null((answer with { Flag = "none" }).ToMarks().RejectedAt);
    }

    [Fact]
    public async Task X_rejects_from_now_on_and_U_takes_the_moment_away_in_the_sidecar_and_the_index()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        AppClock.Pin(Monday);
        var lake = TestData.Photo("IMG_2041.JPG");
        var local = Path.Combine(folder, lake.Path.Replace('/', Path.DirectorySeparatorChar));
        await CatalogService.SetFlagAsync([lake.Id], PhotoFlag.Reject);
        Assert.Equal(Monday, TestData.Photo("IMG_2041.JPG").Marks.RejectedAt);
        Assert.Equal(Monday, XmpSidecar.Read(local)!.Marks.RejectedAt);
        Assert.Contains(lake.Path, Journals(folder), StringComparison.Ordinal);

        // a star later or X again keeps the moment of the rejection
        AppClock.Pin(Monday.AddDays(3));
        await CatalogService.SetRatingAsync([lake.Id], 2);
        await CatalogService.SetFlagAsync([lake.Id], PhotoFlag.Reject);
        Assert.Equal((2, Monday), (XmpSidecar.Read(local)!.Marks.Rating, XmpSidecar.Read(local)!.Marks.RejectedAt));
        Assert.Equal(Monday, TestData.Photo("IMG_2041.JPG").Marks.RejectedAt);

        // U: no flag, no moment
        await CatalogService.SetFlagAsync([lake.Id], PhotoFlag.None);
        Assert.DoesNotContain("RejectedAt", File.ReadAllText(LibraryLayout.SidecarOf(local)), StringComparison.Ordinal);
        Assert.Null(TestData.Photo("IMG_2041.JPG").Marks.RejectedAt);

        // the reject of the samples is Lightroom's kind: rejected all the same, without a moment
        Assert.Equal((PhotoFlag.Reject, (DateTimeOffset?)null), (TestData.Photo("P1050101.JPG").Marks.Flag, TestData.Photo("P1050101.JPG").Marks.RejectedAt));
    }

    [MagickFact]
    public async Task Rejected_photos_leave_the_memories_and_stay_in_their_album_and_collection()
    {
        var folder = Path.Combine(_data.Folder, "Bibliothek");
        SamplePhotos.Write(folder, 480, withPeople: true);
        await TestData.OpenFolderAsync(folder);
        LibraryService.RaiseChanged();
        await FaceService.WaitForBackgroundAsync();
        var lena = PeopleService.List().Single(person => person.Name == "Lena");

        // the samples reject P1050101 (as Lightroom does); the newest photo of Lisbon, one of Lena, is rejected here
        var evening = TestData.Photo("PXL_20260308_191200.jpg");
        Assert.Equal(evening.Id, AlbumService.Find(Lisbon)!.CoverPhotoId);
        await CatalogService.SetFlagAsync([evening.Id], PhotoFlag.Reject);
        var rejected = new[] { "PXL_20260308_191200.jpg", "P1050101.JPG" };

        // Alle Fotos and the search leave them out – a filter by the flag shows them anywhere
        Assert.Equal(15, CatalogService.Query(new PhotoQuery()).TotalCount);
        Assert.DoesNotContain(Names(new PhotoQuery()), rejected.Contains);
        Assert.Equal(2, CatalogService.Query(new PhotoQuery { Filter = new PhotoFilter { Search = "Lissabon" } }).TotalCount);
        Assert.Equal(["PXL_20260308_191200.jpg"], Names(new PhotoQuery { Filter = new PhotoFilter { Search = "Lissabon", Flag = PhotoFlag.Reject } }));
        Assert.Equal(rejected, Names(new PhotoQuery { Filter = new PhotoFilter { Flag = PhotoFlag.Reject } }));
        Assert.True(new PhotoQuery { Scope = PhotoScope.Favorites }.LeavesOutRejected);

        // Entdecken: the cards, their numbers, their covers and their grids
        var explore = ExploreService.Explore();
        Assert.Equal(("Lissabon", 2), explore.Places.Where(card => card.Scope == ExploreScope.ForPlace("PT", "Lisbon")).Select(card => (card.Title, card.Count)).Single());
        Assert.Equal(TestData.Photo("PXL_20260308_143000.jpg").Id, explore.Places.Single(card => card.Title == "Lissabon").CoverPhotoId);
        Assert.Equal(3, explore.Cameras.Single(card => card.Title == "FUJIFILM X-T5").Count);
        Assert.Equal([("2026", 2), ("2025", 6), ("2024", 7)], explore.Years.Select(card => (card.Title, card.Count)));
        foreach (var card in explore.Places.Concat(explore.Countries).Concat(explore.Types).Concat(explore.Cameras).Concat(explore.Years))
        {
            var photos = Names(new PhotoQuery { Scope = PhotoScope.Explore, Explore = card.Scope });
            Assert.Equal(card.Count, photos.Count);
            Assert.DoesNotContain(photos, rejected.Contains);
        }

        // the people: their photos, their numbers and their pictures
        var lenaNow = PeopleService.List().Single(person => person.Name == "Lena");
        Assert.Equal(lena.Photos - 1, lenaNow.Photos);
        Assert.NotEqual(evening.Id, PeopleService.FacesOf(lena.Id).Single(face => face.Id == lenaNow.CoverFaceId).PhotoId);
        Assert.DoesNotContain("PXL_20260308_191200.jpg", Names(new PhotoQuery { Filter = new PhotoFilter { Person = "Lena" } }));

        // the album keeps them (dimmed in the grid) – "Abgelehnte ausblenden" leaves them out; its cover is none of them
        Assert.Equal(3, CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Album, AlbumPath = Lisbon }).TotalCount);
        Assert.Equal(2, CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Album, AlbumPath = Lisbon, HideRejected = true }).TotalCount);
        Assert.Equal(TestData.Photo("PXL_20260308_101500.jpg").Id, AlbumService.Find(Lisbon)!.CoverPhotoId);

        // so does a collection
        var collection = await CollectionService.SaveAsync(null, "Reise", "", null);
        await CollectionService.AddAsync(collection.Id, [.. CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Album, AlbumPath = Lisbon }).Items.Select(photo => photo.Id)]);
        Assert.Equal(3, CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Collection, CollectionId = collection.Id }).TotalCount);
        Assert.Equal(2, CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Collection, CollectionId = collection.Id, HideRejected = true }).TotalCount);

        // the view Abgelehnt: every rejected photo, newest first
        Assert.Equal(rejected, Names(new PhotoQuery { Scope = PhotoScope.Rejected }));
        Assert.Equal(2, CatalogService.Count(PhotoScope.Rejected));
        Assert.Equal(17, CatalogService.Count(PhotoScope.Everything));
    }

    [Fact]
    public async Task Alle_in_den_Papierkorb_trashes_every_rejected_photo_and_a_library_only_read_refuses()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        await CatalogService.SetFlagAsync([TestData.Photo("DSC_0815.JPG").Id], PhotoFlag.Reject);

        Assert.Equal(2, (await TrashService.TrashRejectedAsync()).Done);
        Assert.Equal(0, CatalogService.Count(PhotoScope.Rejected));
        Assert.Equal(15, CatalogService.Count(PhotoScope.Everything));
        Assert.Equal(["DSC_0815.JPG", "P1050101.JPG"], (await TrashService.ListAsync()).Select(entry => Path.GetFileName(entry.OriginalPath)).Order(StringComparer.Ordinal));
        Assert.Equal(0, (await TrashService.TrashRejectedAsync()).Done);

        // a library of a newer MatPhoto is only read
        var other = _data.Samples("Neuer");
        LibraryFiles.WriteManifest(other, new LibraryManifest { Id = Guid.NewGuid(), Name = "Neuer", FormatVersion = LibraryLayout.FormatVersion + 1 });
        await TestData.OpenFolderAsync(other, "Neuer");
        Assert.False(LibraryService.CanWrite);
        await Assert.ThrowsAsync<BusinessException>(() => TrashService.TrashRejectedAsync());
        Assert.Equal(1, CatalogService.Count(PhotoScope.Rejected));
    }

    [Fact]
    public async Task The_timer_of_a_folder_library_trashes_what_is_due_on_every_computer_that_has_it_open()
    {
        var folder = _data.Samples();
        var library = await TestData.OpenFolderAsync(folder);
        Assert.Equal(new RejectedTrash(0, IsSetInMatPhoto: false, CanChange: true), await LibraryService.RejectedTrashOfAsync(library.Id));
        await LibraryService.SetRejectedTrashDaysAsync(library.Id, 7);
        Assert.Equal(7, LibraryFiles.ReadManifest(folder)!.RejectedTrashDays);
        Assert.Equal(library.Id, LibraryFiles.ReadManifest(folder)!.Id);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => LibraryService.SetRejectedTrashDaysAsync(library.Id, 14));
        Assert.Equal("RejectedTrashDays", refused.Field);

        AppClock.Pin(Monday);
        var lake = TestData.Photo("IMG_2041.JPG");
        await CatalogService.SetFlagAsync([lake.Id], PhotoFlag.Reject);

        // not before its days are over
        AppClock.Pin(Monday.AddDays(7).AddMinutes(-1));
        Assert.Equal(0, await TrashService.TrashOutdatedRejectedAsync());
        AppClock.Pin(Monday.AddDays(7).AddMinutes(1));
        Assert.Equal(1, await TrashService.TrashOutdatedRejectedAsync());
        Assert.DoesNotContain(Names(new PhotoQuery { Scope = PhotoScope.Everything }), name => name == "IMG_2041.JPG");
        Assert.Contains(await TrashService.ListAsync(), entry => entry.OriginalPath == lake.Path);
        Assert.Contains("Trashed", Journals(folder), StringComparison.Ordinal);

        // Lightroom's reject (no moment) never goes by the timer
        Assert.Equal(PhotoFlag.Reject, TestData.Photo("P1050101.JPG").Marks.Flag);

        // the second computer: the same setting from the manifest, the same rule
        _data.UseComputer("ben-pc");
        var ben = await TestData.OpenFolderAsync(folder);
        Assert.Equal(7, (await LibraryService.RejectedTrashOfAsync(ben.Id))!.Days);
        AppClock.Pin(Monday.AddDays(10));
        var christmas = TestData.Photo("DSC_0815.JPG");
        var candles = TestData.Photo("DSC_0822.JPG");
        await CatalogService.SetFlagAsync([christmas.Id, candles.Id], PhotoFlag.Reject);

        // a third program takes the flag of one away in its file meanwhile (this index does not know it yet): the file is the truth
        var candlesFile = Path.Combine(folder, candles.Path.Replace('/', Path.DirectorySeparatorChar));
        XmpSidecar.Write(candlesFile, XmpSidecar.Read(candlesFile)!.Marks with { Flag = PhotoFlag.None }, DevelopSettings.Default);

        AppClock.Pin(Monday.AddDays(18));
        Assert.Equal(1, await TrashService.TrashOutdatedRejectedAsync());
        Assert.DoesNotContain(Names(new PhotoQuery { Scope = PhotoScope.Everything }), name => name == "DSC_0815.JPG");
        Assert.Contains(Names(new PhotoQuery { Scope = PhotoScope.Everything }), name => name == "DSC_0822.JPG");

        // back on the first computer: the journal of the second tells it, nothing is trashed twice
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.PollAsync();
        Assert.DoesNotContain(Names(new PhotoQuery { Scope = PhotoScope.Everything }), name => name is "DSC_0815.JPG" or "IMG_2041.JPG");
        Assert.Equal(0, await TrashService.TrashOutdatedRejectedAsync());
        Assert.Equal(2, (await TrashService.ListAsync()).Count);

        // brought back from the trash, a photo stays rejected – from now on, so the timer does not take it again at once
        await TrashService.RestoreAsync([(await TrashService.ListAsync()).Single(entry => entry.OriginalPath == lake.Path)]);
        Assert.Equal((PhotoFlag.Reject, Monday.AddDays(18)), (TestData.Photo("IMG_2041.JPG").Marks.Flag, TestData.Photo("IMG_2041.JPG").Marks.RejectedAt));
        Assert.Equal(Monday.AddDays(18), XmpSidecar.Read(Path.Combine(folder, lake.Path.Replace('/', Path.DirectorySeparatorChar)))!.Marks.RejectedAt);
        Assert.Equal(0, await TrashService.TrashOutdatedRejectedAsync());

        // off again: nothing goes any more
        await LibraryService.SetRejectedTrashDaysAsync(library.Id, 0);
        await CatalogService.SetFlagAsync([TestData.Photo("IMG_2047.JPG").Id], PhotoFlag.Reject);
        AppClock.Pin(Monday.AddDays(200));
        Assert.Equal(0, await TrashService.TrashOutdatedRejectedAsync());
    }

    [Fact]
    public async Task A_folder_library_that_is_not_open_shows_and_changes_its_setting_in_its_manifest()
    {
        var folder = _data.Samples();
        var library = await TestData.OpenFolderAsync(folder);
        LibraryService.Close();
        Assert.Equal(0, (await LibraryService.RejectedTrashOfAsync(library.Id))!.Days);
        await LibraryService.SetRejectedTrashDaysAsync(library.Id, 30);
        Assert.Equal(30, LibraryFiles.ReadManifest(folder)!.RejectedTrashDays);
        Assert.Equal(new RejectedTrash(30, IsSetInMatPhoto: false, CanChange: true), await LibraryService.RejectedTrashOfAsync(library.Id));

        // a folder that cannot be reached shows nothing
        var gone = LibraryService.Save(new LibraryInput { Name = "Weg", Kind = LibraryKind.Folder, FolderPath = _data.Samples("Weg") });
        Directory.Delete(gone.FolderPath, recursive: true);
        Assert.Null(await LibraryService.RejectedTrashOfAsync(gone.Id));
    }

    [Fact]
    public async Task A_matphoto_library_shows_matphotos_timer_and_takes_the_moment_from_its_answers()
    {
        var server = new FakeMatPhoto { RejectedTrashDays = 30 };
        MatPhotoClient.HandlerFactory = () => server;
        var library = await OpenMatPhotoAsync();
        Assert.Equal(new RejectedTrash(30, IsSetInMatPhoto: true, CanChange: false), await LibraryService.RejectedTrashOfAsync(library.Id));
        await Assert.ThrowsAsync<BusinessException>(() => LibraryService.SetRejectedTrashDaysAsync(library.Id, 7));

        // X: MatPhoto sets the moment, MatPhoto never sends one
        AppClock.Pin(Monday);
        var lake = TestData.Photo("IMG_2041.JPG");
        await CatalogService.SetFlagAsync([lake.Id], PhotoFlag.Reject);
        Assert.Equal(Monday, TestData.Photo("IMG_2041.JPG").Marks.RejectedAt);
        Assert.Equal("2026-12-07T09:30:00Z", server.Media("1").Marks!.RejectedAt);
        Assert.DoesNotContain(server.MarksBodies, body => body.Contains("rejectedAt", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Names(new PhotoQuery()), name => name == "IMG_2041.JPG");
        Assert.Equal(["IMG_2041.JPG"], Names(new PhotoQuery { Scope = PhotoScope.Rejected }));

        // another device rejects one: its moment comes with the change feed
        server.RejectFromElsewhere("2", "2026-12-08T08:00:00Z");
        await LibraryService.PollAsync();
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero), TestData.Photo("IMG_2047.JPG").Marks.RejectedAt);

        // the server trashes them, MatPhoto never
        AppClock.Pin(Monday.AddDays(100));
        Assert.Equal(0, await TrashService.TrashOutdatedRejectedAsync());
        Assert.DoesNotContain(server.Requests, request => request.Contains("media/trash", StringComparison.Ordinal));

        // U: the moment goes
        await CatalogService.SetFlagAsync([lake.Id], PhotoFlag.None);
        Assert.Null(server.Media("1").Marks!.RejectedAt);
        Assert.Null(TestData.Photo("IMG_2041.JPG").Marks.RejectedAt);

        // "Alle in den Papierkorb" is MatPhoto's trash
        Assert.Equal(1, (await TrashService.TrashRejectedAsync()).Done);
        Assert.Contains(server.Requests, request => request.Contains("media/trash", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_older_matphoto_has_no_timer_and_no_moment()
    {
        var server = new FakeMatPhoto { TellsRejectedAt = false };
        MatPhotoClient.HandlerFactory = () => server;
        var library = await OpenMatPhotoAsync();
        Assert.Equal(new RejectedTrash(0, IsSetInMatPhoto: true, CanChange: false), await LibraryService.RejectedTrashOfAsync(library.Id));
        await CatalogService.SetFlagAsync([TestData.Photo("IMG_2041.JPG").Id], PhotoFlag.Reject);
        Assert.Equal((PhotoFlag.Reject, (DateTimeOffset?)null), (TestData.Photo("IMG_2041.JPG").Marks.Flag, TestData.Photo("IMG_2041.JPG").Marks.RejectedAt));
        Assert.Equal(["IMG_2041.JPG"], Names(new PhotoQuery { Scope = PhotoScope.Rejected }));
    }

    [Fact]
    public async Task An_index_of_schema_8_reads_only_the_sidecars_of_its_rejected_photos_again()
    {
        var folder = _data.Samples();
        var library = await TestData.OpenFolderAsync(folder);

        // MatPhoto (or another computer) wrote the moment into the sidecar of the rejected photo; this index knew it before schema 9 without it
        var forest = TestData.Photo("P1050101.JPG");
        var forestFile = Path.Combine(folder, forest.Path.Replace('/', Path.DirectorySeparatorChar));
        XmpSidecar.Write(forestFile, forest.Marks with { RejectedAt = Monday }, DevelopSettings.Default);
        await LibraryService.ScanAsync();
        Assert.Equal(Monday, TestData.Photo("P1050101.JPG").Marks.RejectedAt);
        LibraryService.Close();
        var index = Path.Combine(AppPaths.LibraryDirectory(library.Id), "index.db");
        var stamps = Scalar(index, "SELECT group_concat(SidecarModified) FROM Photo WHERE Flag <> 2 ORDER BY Id");
        Execute(index, "UPDATE Photo SET RejectedAt = NULL; PRAGMA user_version = 8;");

        await LibraryService.OpenAsync(library.Id);
        Assert.True(TestData.Photo("P1050101.JPG").SidecarUnread);
        await LibraryService.ScanAsync();
        Assert.Equal(Monday, TestData.Photo("P1050101.JPG").Marks.RejectedAt);

        // the other photos kept the time of their sidecars: nothing else was read again
        LibraryService.Close();
        Assert.Equal(stamps, Scalar(index, "SELECT group_concat(SidecarModified) FROM Photo WHERE Flag <> 2 ORDER BY Id"));
        Assert.Equal(9L, Scalar(index, "PRAGMA user_version"));
    }

    private static object? Scalar(string database, string sql)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={database};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static void Execute(string database, string sql) => Scalar(database, sql);

    private static List<string> Names(PhotoQuery query) => [.. CatalogService.Query(query).Items.Select(photo => photo.FileName)];

    private static string Journals(string folder) =>
        string.Concat(Directory.EnumerateFiles(LibraryLayout.JournalDirectory(folder)).Select(File.ReadAllText));

    private static async Task<Library> OpenMatPhotoAsync()
    {
        var library = LibraryService.Save(new LibraryInput
        {
            Name = "Familie",
            Kind = LibraryKind.MatPhoto,
            ServerUrl = Server,
            RemoteLibraryId = FakeMatPhoto.LibraryId,
            AccountName = "anna@example.com",
            Token = FakeMatPhoto.Token,
        });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        return library;
    }
}

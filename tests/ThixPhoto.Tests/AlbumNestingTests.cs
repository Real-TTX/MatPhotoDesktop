using System.Text.Json;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Sources;

namespace ThixPhoto.Tests;

/// <summary>
/// Albums inside albums: an album moves into another album (its folder into that one's folder, with photos, sidecars and the albums inside it) and back to
/// "Oberste Ebene" (the year folder of its date); the form saves a new name and a new place in one move; a year folder a move left empty goes; another computer
/// ends with the same index – in a folder library and in MatPhoto.
/// </summary>
public sealed class AlbumNestingTests : IDisposable
{
    private const string Summer = "2024/2024.07.14 Sommer am See";
    private const string Christmas = "2024/2024.12.24 Weihnachten";
    private const string Harz = "2025/2025.05.03 Wanderung im Harz";
    private const string Wedding = "2025/2025.09.20 Hochzeit Lena und Tom";
    private const string Lisbon = "2026/2026.03.08 Städtetrip Lissabon";
    private const string NewAlbum = "2026/2026.06.01 Neues Album";
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task An_album_moves_into_another_album_with_its_photos_sidecars_and_the_albums_inside_it()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var boat = await AlbumService.CreateAsync(new DateOnly(2024, 7, 15), "Bootsfahrt", Summer);
        Assert.Equal($"{Summer}/2024.07.15 Bootsfahrt", boat);
        await AlbumService.MovePhotosAsync([TestData.Photo("IMG_2060.JPG").Id], boat);
        var book = await CollectionService.SaveAsync(null, "Fotobuch", "", null);
        await CollectionService.AddAsync(book.Id, [TestData.Photo("IMG_2047.JPG").Id, TestData.Photo("IMG_2060.JPG").Id]);
        var (lake, sunset) = (TestData.Photo("IMG_2047.JPG"), TestData.Photo("IMG_2060.JPG"));

        var moved = await AlbumService.MoveAsync(Summer, Harz);

        // the folder with everything in it
        Assert.Equal($"{Harz}/2024.07.14 Sommer am See", moved);
        Assert.False(Directory.Exists(Local(folder, Summer)));
        Assert.Equal(5, XmpSidecar.Read(Local(folder, $"{moved}/IMG_2047.JPG"))!.Marks.Rating);
        Assert.True(File.Exists(Local(folder, $"{moved}/2024.07.15 Bootsfahrt/IMG_2060.JPG")));
        Assert.True(Directory.Exists(Local(folder, "2024")), "Weihnachten is still in 2024");

        // the index: the same photos (their ids), the album inside it too, nothing at the old place
        Assert.Equal((lake.Id, moved, 5), (TestData.Photo("IMG_2047.JPG").Id, TestData.Photo("IMG_2047.JPG").AlbumPath, TestData.Photo("IMG_2047.JPG").Marks.Rating));
        Assert.Equal((sunset.Id, $"{moved}/2024.07.15 Bootsfahrt"), (TestData.Photo("IMG_2060.JPG").Id, TestData.Photo("IMG_2060.JPG").AlbumPath));
        Assert.Equal(3, AlbumService.Find(moved)!.PhotoCount);
        Assert.NotNull(AlbumService.Find($"{moved}/2024.07.15 Bootsfahrt"));
        Assert.DoesNotContain(AlbumService.List(), album => album.Path.StartsWith(Summer, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Harz, AlbumService.PlaceOf(moved));

        // one line in the journal of this computer: the album, from where to where
        var line = Assert.Single(JournalLines(folder), line => line.GetProperty("c").GetString() == "Album" && line.TryGetProperty("f", out _));
        Assert.Equal((moved, Summer), (line.GetProperty("p").GetString(), line.GetProperty("f").GetString()));

        // the collections follow (the order of the items is the index's, which differs between file systems)
        Assert.Equal([$"{moved}/2024.07.15 Bootsfahrt/IMG_2060.JPG", $"{moved}/IMG_2047.JPG"], CollectionService.Find(book.Id)!.Items.Order(StringComparer.Ordinal));
        Assert.Equal(2, CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Collection, CollectionId = book.Id }).TotalCount);
    }

    [Fact]
    public async Task Back_to_the_top_level_an_album_goes_into_the_year_folder_of_its_date()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        await AlbumService.CreateAsync(new DateOnly(2024, 7, 15), "Bootsfahrt", Summer);
        var moved = await AlbumService.MoveAsync(Summer, Harz);

        // the places it can go: "Oberste Ebene" and the top of the library first, then the tree – never itself or what is inside it, never the library's own folder
        var places = AlbumService.MoveTargets(moved);
        Assert.Equal(new AlbumPlace("", "Oberste Ebene (Jahresordner)", 0), places[0]);
        Assert.Equal(new AlbumPlace(AlbumPlace.LibraryTopPath, "Bibliothek (ganz oben)", 0), places[1]);
        Assert.DoesNotContain(places, place => place.Path.StartsWith(moved, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(places, place => place.Path.Contains(LibraryLayout.DataFolder, StringComparison.Ordinal));
        Assert.Equal(["2026", NewAlbum, Lisbon, "2025", Wedding, Harz, "2024", Christmas], places.Skip(2).Select(place => place.Path));
        Assert.Equal([0, 1, 1, 0, 1, 1, 0, 1], places.Skip(2).Select(place => place.Depth));
        Assert.Contains(AlbumService.MoveTargets(), place => place.Path == $"{moved}/2024.07.15 Bootsfahrt" && place.Depth == 3);

        var back = await AlbumService.MoveAsync(moved, "");
        Assert.Equal(Summer, back);
        Assert.Equal("", AlbumService.PlaceOf(back));
        Assert.True(File.Exists(Local(folder, $"{Summer}/IMG_2041.JPG")));
        Assert.True(Directory.Exists(Local(folder, $"{Summer}/2024.07.15 Bootsfahrt")));

        // where it lies already: nothing happens
        var lines = JournalLines(folder).Count;
        Assert.Equal(Summer, await AlbumService.MoveAsync(Summer, ""));
        Assert.Equal(Summer, await AlbumService.MoveAsync(Summer, "2024"));
        Assert.Equal(lines, JournalLines(folder).Count);
        Assert.False(AlbumService.CanMove(Summer, ""));
        Assert.True(AlbumService.CanMove(Summer, Harz));
    }

    [Fact]
    public async Task A_move_into_itself_below_itself_onto_a_taken_name_or_of_the_library_is_refused_and_changes_nothing()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var boat = await AlbumService.CreateAsync(new DateOnly(2024, 7, 15), "Bootsfahrt", Summer);
        await AlbumService.CreateAsync(new DateOnly(2024, 7, 14), "Sommer am See", Harz);
        Directory.CreateDirectory(Local(folder, $"{Wedding}/2024.07.14 Sommer am See")); // only on disk: no scan saw it yet

        async Task Refused(Func<Task> move, string? field = "Parent") => Assert.Equal(field, (await Assert.ThrowsAsync<BusinessException>(move)).Field);
        await Refused(() => AlbumService.MoveAsync(Summer, Summer));
        await Refused(() => AlbumService.MoveAsync(Summer, boat));
        await Refused(() => AlbumService.MoveAsync(Summer, Harz));
        await Refused(() => AlbumService.MoveAsync(Summer, Wedding));
        await Refused(() => AlbumService.MoveAsync(Summer, "2025/Gibt es nicht"));
        await Refused(() => AlbumService.MoveAsync("", Harz), null);
        await Refused(() => AlbumService.MoveAsync("2024/2024.01.01 Gibt es nicht", Harz), null);
        await Refused(() => AlbumService.RenameAsync(Summer, new DateOnly(2024, 7, 14), "Sommer am See", boat));

        // never into the library's own folder or its trash – both are there on disk –, never into a hidden or system folder, also not one the index knows
        await TrashService.TrashPhotosAsync([TestData.Photo("DSC_0815.JPG").Id]);
        Assert.True(Directory.Exists(Path.Combine(folder, LibraryLayout.DataFolder, "trash")));
        LibraryService.Session!.Store.AddFolder($"{Harz}/@eaDir");
        LibraryService.Session!.Store.AddFolder(".versteckt");
        foreach (var hidden in new[] { LibraryLayout.DataFolder, $"{LibraryLayout.DataFolder}/trash", $"{Harz}/@eaDir", ".versteckt" })
        {
            var refused = await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MoveAsync(Summer, hidden));
            Assert.Equal(("Parent", $"In „{LibraryLayout.NameOf(hidden)}“ können keine Alben liegen."), (refused.Field, refused.Message));
        }

        Assert.DoesNotContain(AlbumService.MoveTargets(Summer), place => place.Path.Contains("@eaDir", StringComparison.Ordinal) || place.Path.StartsWith('.'));

        Assert.False(AlbumService.CanMove(Summer, Summer));
        Assert.False(AlbumService.CanMove(Summer, boat));
        Assert.True(Directory.Exists(Local(folder, $"{Summer}/2024.07.15 Bootsfahrt")));
        Assert.Equal(Summer, TestData.Photo("IMG_2041.JPG").AlbumPath);
        Assert.DoesNotContain(JournalLines(folder), line => line.TryGetProperty("f", out var from) && from.GetString() == Summer);
    }

    [Fact]
    public async Task A_library_that_is_only_read_moves_no_album()
    {
        var folder = _data.Samples();
        var library = await TestData.OpenFolderAsync(folder);
        LibraryFiles.WriteManifest(folder, LibraryFiles.ReadManifest(folder)! with { FormatVersion = LibraryLayout.FormatVersion + 1 });
        LibraryService.Close();
        await LibraryService.OpenAsync(library.Id);
        Assert.False(LibraryService.CanWrite);

        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MoveAsync(Summer, Harz));
        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.RenameAsync(Summer, new DateOnly(2024, 7, 14), "Sommer", Harz));
        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.CreateAsync(new DateOnly(2025, 5, 4), "Gipfel", Harz));
        Assert.False(AlbumService.CanMove(Summer, Harz));
        Assert.True(Directory.Exists(Local(folder, Summer)));
    }

    [Fact]
    public async Task An_album_is_made_inside_another_one()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);

        var summit = await AlbumService.CreateAsync(new DateOnly(2025, 5, 4), "Gipfel", Harz);
        Assert.Equal($"{Harz}/2025.05.04 Gipfel", summit);
        Assert.True(Directory.Exists(Local(folder, summit)));
        Assert.Equal(Harz, AlbumService.PlaceOf(summit));
        Assert.Contains(AlbumService.List(), album => album.Path == summit && album.PhotoCount == 0);
        Assert.Equal(summit, AlbumService.PlannedPath(null, new DateOnly(2025, 5, 4), "Gipfel", Harz));
        Assert.Equal("2025/2025.05.04 Gipfel", AlbumService.PlannedPath(null, new DateOnly(2025, 5, 4), "Gipfel", ""));
        Assert.Equal("Title", (await Assert.ThrowsAsync<BusinessException>(() => AlbumService.CreateAsync(new DateOnly(2025, 5, 4), "Gipfel", Harz))).Field);
        Assert.Equal("Parent", (await Assert.ThrowsAsync<BusinessException>(() => AlbumService.CreateAsync(new DateOnly(2025, 5, 4), "Gipfel", "2025/Gibt es nicht"))).Field);

        // an album that holds only albums is an album of the list – whatever its name; a year folder is none
        var trip = await AlbumService.CreateAsync(null, "Reisen");
        await AlbumService.MoveAsync(Lisbon, trip);
        Assert.Contains(AlbumService.List(), album => album.Path == "Reisen" && album.PhotoCount == 0);
        var other = await AlbumService.CreateAsync(null, "Sonstiges");
        await AlbumService.MoveAsync(NewAlbum, other);
        Assert.Contains(AlbumService.List(), album => album.Path == "Sonstiges" && album.PhotoCount == 0);
        Assert.DoesNotContain(AlbumService.List(), album => album.Path is "2024" or "2025" or "2026");

        // in a library with year folders a folder at the top named like a year is one: no album of such a name goes there
        Assert.Equal("Title", (await Assert.ThrowsAsync<BusinessException>(() => AlbumService.CreateAsync(null, "1999"))).Field);
        Assert.Equal("Title", (await Assert.ThrowsAsync<BusinessException>(() => AlbumService.RenameAsync(trip, null, "1999"))).Field);
        Assert.False(Directory.Exists(Local(folder, "1999")));
        Assert.Equal($"{Harz}/1999", await AlbumService.CreateAsync(null, "1999", Harz));
        Assert.Equal("Parent", (await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MoveAsync($"{Harz}/1999", AlbumPlace.LibraryTopPath))).Field);
    }

    [Fact]
    public async Task In_a_library_without_year_folders_the_top_is_the_top_level_and_a_folder_named_like_a_year_is_a_year_folder_too()
    {
        var folder = _data.Samples();
        var library = LibraryService.Save(new LibraryInput { Name = "Ohne Jahre", Kind = LibraryKind.Folder, FolderPath = folder, UsesYearFolders = false });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();

        // "Oberste Ebene" is the top of the library – no place of its own for it
        var places = AlbumService.MoveTargets(Summer);
        Assert.Equal(new AlbumPlace("", "Oberste Ebene", 0), places[0]);
        Assert.DoesNotContain(places, place => place.IsLibraryTop);
        var top = await AlbumService.MoveAsync(Summer, "");
        Assert.Equal("2024.07.14 Sommer am See", top);
        Assert.Equal("", AlbumService.PlaceOf(top));
        top = await AlbumService.RenameAsync(top, new DateOnly(2024, 7, 15), "Sommer am See");
        Assert.Equal("2024.07.15 Sommer am See", top);

        // no album gets a year's name at the top here either: holding an album it would be a year folder like those of the NAS – gone from the list, never
        // to be renamed or moved
        Assert.Equal("Title", (await Assert.ThrowsAsync<BusinessException>(() => AlbumService.CreateAsync(null, "1999"))).Field);
        Assert.Equal("Title", (await Assert.ThrowsAsync<BusinessException>(() => AlbumService.RenameAsync(top, null, "1999"))).Field);
        var inside = await AlbumService.CreateAsync(null, "1999", Harz);
        Assert.Equal("Parent", (await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MoveAsync(inside, ""))).Field);
        Assert.False(Directory.Exists(Local(folder, "1999")));

        // a year folder found on the NAS: listed while it holds nothing (so it can be deleted), never changed; holding an album it is one of the years
        Directory.CreateDirectory(Local(folder, "1999"));
        await LibraryService.ScanAsync();
        Assert.Contains(AlbumService.List(), album => album.Path == "1999" && album.PhotoCount == 0);
        Assert.False(AlbumService.CanChange("1999"));
        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MoveAsync("1999", Harz));
        var moved = await AlbumService.MoveAsync(top, "1999");
        Assert.Equal("1999/2024.07.15 Sommer am See", moved);
        Assert.Contains(AlbumService.List(), album => album.Path == moved);
        Assert.DoesNotContain(AlbumService.List(), album => album.Path is "1999" or "2025" or "2026");
    }

    [Fact]
    public async Task A_year_folder_with_photos_of_its_own_keeps_its_name_and_its_place()
    {
        // a photo directly in the year folder, as a NAS folder brings it: the year is listed then
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        await AlbumService.MovePhotosAsync([TestData.Photo("DSC_0815.JPG").Id], "2024");
        var year = AlbumService.Find("2024")!;
        Assert.Contains(AlbumService.List(), album => album.Path == "2024" && album.PhotoCount == 1);

        // no move into an album (from where it could never come back as a whole), no new name – neither offered nor done
        Assert.False(AlbumService.CanChange("2024"));
        Assert.False(AlbumService.CanMove("2024", Harz));
        Assert.False(AlbumService.CanMove("2024", AlbumPlace.LibraryTopPath));
        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MoveAsync("2024", Harz));
        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.RenameAsync("2024", year.Date, year.Title));
        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.RenameAsync("2024", new DateOnly(2024, 1, 1), "Jahr", Harz));
        Assert.True(File.Exists(Local(folder, "2024/DSC_0815.JPG")));
        Assert.True(Directory.Exists(Local(folder, Summer)));
        Assert.False(Directory.Exists(Local(folder, $"{Harz}/2024")));

        // the albums in it move as ever, and albums go into it
        Assert.True(AlbumService.CanChange(Summer));
        Assert.Equal($"{Harz}/2024.07.14 Sommer am See", await AlbumService.MoveAsync(Summer, Harz));
        Assert.Equal("2024/2025.09.20 Hochzeit Lena und Tom", await AlbumService.MoveAsync(Wedding, "2024"));
    }

    [Fact]
    public async Task A_move_into_a_folder_that_is_gone_on_disk_is_refused_and_makes_it_no_more()
    {
        var nas = _data.Samples("NAS");
        await TestData.OpenFolderAsync(nas);
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(nas);

        // Ben puts the hike into the trash; Anna's computer has not read his journal yet – its index still has the hike
        await AlbumService.DeleteAsync(Harz);
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        Assert.Contains(AlbumService.MoveTargets(Summer), place => place.Path == Harz);

        var refused = await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MoveAsync(Summer, Harz));
        Assert.Equal(("Parent", "Den Ordner „2025.05.03 Wanderung im Harz“ gibt es nicht mehr."), (refused.Field, refused.Message));
        Assert.Equal("Parent", (await Assert.ThrowsAsync<BusinessException>(() => AlbumService.RenameAsync(Summer, new DateOnly(2024, 7, 14), "Sommer am See", Harz))).Field);
        Assert.Equal("Parent", (await Assert.ThrowsAsync<BusinessException>(() => AlbumService.CreateAsync(new DateOnly(2025, 5, 4), "Gipfel", Harz))).Field);
        Assert.False(Directory.Exists(Local(nas, Harz)));
        Assert.True(Directory.Exists(Local(nas, Summer)));

        // a folder removed in Explorer: the same
        Directory.Move(Local(nas, Wedding), Path.Combine(_data.Folder, "weg"));
        Assert.Equal("Parent", (await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MoveAsync(Summer, Wedding))).Field);
        Assert.False(Directory.Exists(Local(nas, Wedding)));

        // and between that look and the move: the library makes no folder for an album but a year folder
        var session = LibraryService.Session!;
        Assert.Equal("Parent", (await Assert.ThrowsAsync<BusinessException>(() => session.Source.RenameAlbumAsync(session.Store, Summer, $"{Harz}/2024.07.14 Sommer am See", default))).Field);
        Assert.False(Directory.Exists(Local(nas, Harz)));
        Assert.Equal(Summer, TestData.Photo("IMG_2041.JPG").AlbumPath);
        Assert.Equal("2023/2023.07.14 Sommer am See", await AlbumService.RenameAsync(Summer, new DateOnly(2023, 7, 14), "Sommer am See"));
    }

    [Fact]
    public async Task A_name_taken_where_an_album_goes_is_told_at_the_field_that_changed()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        await AlbumService.CreateAsync(new DateOnly(2023, 7, 14), "Sommer am See");
        await AlbumService.CreateAsync(new DateOnly(2024, 7, 15), "Sommer am See");
        await AlbumService.CreateAsync(new DateOnly(2024, 7, 14), "See");
        await AlbumService.CreateAsync(new DateOnly(2023, 7, 14), "See");
        await AlbumService.CreateAsync(new DateOnly(2024, 7, 14), "Sommer am See", Harz);

        async Task<string?> FieldOf(Func<Task> save) => (await Assert.ThrowsAsync<BusinessException>(save)).Field;

        // only the date: also when it takes the album into the year folder of the new date, also with its place chosen again
        Assert.Equal("Date", await FieldOf(() => AlbumService.RenameAsync(Summer, new DateOnly(2023, 7, 14), "Sommer am See")));
        Assert.Equal("Date", await FieldOf(() => AlbumService.RenameAsync(Summer, new DateOnly(2024, 7, 15), "Sommer am See")));
        Assert.Equal("Date", await FieldOf(() => AlbumService.RenameAsync(Summer, new DateOnly(2023, 7, 14), "Sommer am See", "")));

        // the title, also with the date; and the place chosen
        Assert.Equal("Title", await FieldOf(() => AlbumService.RenameAsync(Summer, new DateOnly(2024, 7, 14), "See")));
        Assert.Equal("Title", await FieldOf(() => AlbumService.RenameAsync(Summer, new DateOnly(2023, 7, 14), "See")));
        Assert.Equal("Parent", await FieldOf(() => AlbumService.RenameAsync(Summer, new DateOnly(2024, 7, 14), "Sommer am See", Harz)));
        Assert.True(Directory.Exists(Local(folder, Summer)));
    }

    [Fact]
    public async Task A_share_away_for_a_moment_while_another_computer_reads_a_move_takes_nothing_out_of_its_index()
    {
        var nas = _data.Samples("NAS");
        await TestData.OpenFolderAsync(nas);
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(nas);
        var ben = IndexOfThisComputer();

        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        await AlbumService.MoveAsync(Summer, Harz);
        var anna = IndexOfThisComputer();

        // Ben's computer reads Anna's line, then the share is away for a moment: neither the summer nor the hike nor the year leaves his index – nothing changes
        _data.UseComputer("ben-pc");
        await LibraryService.OpenAsync();
        await Assert.ThrowsAsync<IOException>(() => PollWhileTheShareIsAwayAsync(nas));
        Assert.Equal(ben, IndexOfThisComputer());

        // back, the poll reads the same line again and ends where Anna is
        Assert.True(await LibraryService.PollAsync());
        Assert.Equal(anna, IndexOfThisComputer());
    }

    [Fact]
    public async Task Lines_read_again_after_a_share_was_away_are_taken_once_a_freed_name_taken_again_and_a_photo_moved_before_an_album()
    {
        var nas = _data.Samples("NAS");
        await TestData.OpenFolderAsync(nas);
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(nas);
        var lake = TestData.Photo("IMG_2041.JPG");
        var ben = IndexOfThisComputer();

        // Anna moves a photo into the hike, renames the summer and gives its freed name to Christmas
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        await AlbumService.MovePhotosAsync([TestData.Photo("IMG_2041.JPG").Id], Harz);
        Assert.Equal("2024/2024.07.14 Sommer alt", await AlbumService.RenameAsync(Summer, new DateOnly(2024, 7, 14), "Sommer alt"));
        Assert.Equal(Summer, await AlbumService.RenameAsync(Christmas, new DateOnly(2024, 7, 14), "Sommer am See"));
        var anna = IndexOfThisComputer();

        // Ben's computer reads the three lines while the share is away: it changes nothing, and the lines read again are taken once
        _data.UseComputer("ben-pc");
        await LibraryService.OpenAsync();
        await Assert.ThrowsAsync<IOException>(() => PollWhileTheShareIsAwayAsync(nas));
        Assert.Equal(ben, IndexOfThisComputer());
        Assert.True(await LibraryService.PollAsync());
        Assert.Equal(anna, IndexOfThisComputer());
        Assert.Equal(3, AlbumService.Find(Summer)!.PhotoCount);
        Assert.All(CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Album, AlbumPath = Summer }).Items, photo => Assert.StartsWith("DSC_08", photo.FileName, StringComparison.Ordinal));
        Assert.Equal((lake.Id, $"{Harz}/IMG_2041.JPG"), (TestData.Photo("IMG_2041.JPG").Id, TestData.Photo("IMG_2041.JPG").Path));
    }

    [Fact]
    public async Task An_album_moved_elsewhere_into_a_folder_this_computer_moved_meanwhile_keeps_its_photos_until_the_library_is_read_again()
    {
        var nas = _data.Samples("NAS");
        await TestData.OpenFolderAsync(nas);
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(nas);
        var summer = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Album, AlbumPath = Summer }).Items.Select(photo => photo.FileName).ToHashSet();

        // Anna moves the summer into the hike; Ben, before his computer read that, moves the hike into the wedding – the summer goes along on disk
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        await AlbumService.MoveAsync(Summer, Harz);
        _data.UseComputer("ben-pc");
        await LibraryService.OpenAsync();
        var hike = await AlbumService.MoveAsync(Harz, Wedding);
        Assert.True(Directory.Exists(Local(nas, $"{hike}/2024.07.14 Sommer am See")));

        // Ben's computer reads Anna's line: the summer is not where it says – its photos stay, and the library is to be read again
        var session = LibraryService.Session!;
        Assert.True(await session.Source.PollChangesAsync(session.Store, default));
        Assert.Equal(summer.Count, CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.Count(photo => summer.Contains(photo.FileName)));
        Assert.NotNull(session.Store.ScanWanted);

        // read again (a poll does it now, the watch loop at its next round): where the disk has them, as on Anna's computer after reading Ben's line
        Assert.True(await LibraryService.PollAsync());
        Assert.Null(session.Store.ScanWanted);
        Assert.Equal(summer.Count, AlbumService.Find($"{hike}/2024.07.14 Sommer am See")!.PhotoCount);
        var ben = IndexOfThisComputer();
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        Assert.True(await LibraryService.PollAsync());
        Assert.Equal(ben, IndexOfThisComputer());
    }

    [Fact]
    public async Task An_album_put_into_the_trash_and_made_again_holds_on_another_computer_only_what_is_in_it_now()
    {
        var nas = _data.Samples("NAS");
        await TestData.OpenFolderAsync(nas);
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(nas);

        // Anna, between two looks of Ben's computer: Weihnachten into the trash and an album of the same name made again
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        await AlbumService.DeleteAsync(Christmas);
        Assert.Equal(Christmas, await AlbumService.CreateAsync(new DateOnly(2024, 12, 24), "Weihnachten"));

        // Ben, before his computer read that, moves a photo into "Weihnachten" – on disk it lands in the new one
        _data.UseComputer("ben-pc");
        await LibraryService.OpenAsync();
        await AlbumService.MovePhotosAsync([TestData.Photo("IMG_2041.JPG").Id], Christmas);
        Assert.True(await LibraryService.PollAsync());
        Assert.Equal(1, AlbumService.Find(Christmas)!.PhotoCount);
        Assert.DoesNotContain(CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items, photo => photo.FileName.StartsWith("DSC_08", StringComparison.Ordinal));
        var ben = IndexOfThisComputer();

        // Anna's computer reads Ben's line: the same index
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        Assert.True(await LibraryService.PollAsync());
        Assert.Equal(ben, IndexOfThisComputer());
    }

    [Fact]
    public async Task A_rename_of_only_the_case_that_fails_halfway_leaves_the_album_as_it_was()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var lines = JournalLines(folder).Count;

        // the second step fails (a folder of the new spelling beside it on a share that tells the case apart, a sharing violation): the album keeps its name
        FolderSource.CaseRenameForTests = () => throw new IOException("Der Prozess kann nicht auf die Datei zugreifen.");
        try
        {
            await Assert.ThrowsAsync<IOException>(() => AlbumService.RenameAsync(Summer, new DateOnly(2024, 7, 14), "sommer am see"));
        }
        finally
        {
            FolderSource.CaseRenameForTests = null;
        }

        Assert.Equal(["2024.07.14 Sommer am See", "2024.12.24 Weihnachten"], FolderNames(Local(folder, "2024")));
        Assert.Equal(Summer, TestData.Photo("IMG_2041.JPG").AlbumPath);
        Assert.True(File.Exists(Local(folder, $"{Summer}/IMG_2041.JPG")));
        Assert.Equal(lines, JournalLines(folder).Count);

        // without the failure: the new case, one move
        Assert.Equal("2024/2024.07.14 sommer am see", await AlbumService.RenameAsync(Summer, new DateOnly(2024, 7, 14), "sommer am see"));
        Assert.Contains("2024.07.14 sommer am see", FolderNames(Local(folder, "2024")));
    }

    [Fact]
    public async Task A_matphoto_album_another_device_put_into_the_trash_takes_no_album_and_is_not_made_again()
    {
        var server = new FakeMatPhoto();
        MatPhotoClient.HandlerFactory = () => server;
        await OpenMatPhotoAsync();
        var trip = await AlbumService.CreateAsync(new DateOnly(2026, 3, 8), "Lissabon");
        var renames = server.Renames.Count;

        // another device puts the hike and the empty trip into the trash; this computer has not read the feed yet – its index still has both
        server.TrashAlbumFromElsewhere(Harz);
        server.TrashAlbumFromElsewhere(trip);
        Assert.Contains(AlbumService.MoveTargets(Summer), place => place.Path == Harz);

        // nothing goes into them: MatPhoto would make their folders again
        var refused = await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MoveAsync(Summer, Harz));
        Assert.Equal(("Parent", "Den Ordner „2025.05.03 Wanderung im Harz“ gibt es nicht mehr."), (refused.Field, refused.Message));
        Assert.Equal("Parent", (await Assert.ThrowsAsync<BusinessException>(() => AlbumService.RenameAsync(Summer, new DateOnly(2024, 7, 14), "Sommer am See", trip))).Field);
        Assert.Equal("Parent", (await Assert.ThrowsAsync<BusinessException>(() => AlbumService.CreateAsync(new DateOnly(2025, 5, 4), "Gipfel", Harz))).Field);
        Assert.Equal(renames, server.Renames.Count);
        Assert.DoesNotContain(server.AlbumPaths, path => LibraryLayout.IsSameOrInside(path, Harz) || LibraryLayout.IsSameOrInside(path, trip));

        // the index took MatPhoto's albums: the empty trip is offered no more, the hike (its photos) after the feed of the trash
        Assert.DoesNotContain(AlbumService.MoveTargets(Summer), place => place.Path == trip);
        Assert.True(await LibraryService.PollAsync());
        Assert.DoesNotContain(AlbumService.MoveTargets(Summer), place => place.Path == Harz || place.Path == trip);
    }

    [Fact]
    public async Task A_matphoto_album_put_into_the_trash_elsewhere_leaves_the_index_at_the_next_poll_also_an_empty_one()
    {
        var server = new FakeMatPhoto();
        MatPhotoClient.HandlerFactory = () => server;
        await OpenMatPhotoAsync();
        var trip = await AlbumService.CreateAsync(new DateOnly(2026, 3, 8), "Lissabon");
        await LibraryService.PollAsync();

        server.TrashAlbumFromElsewhere(Harz);
        Assert.True(await LibraryService.PollAsync());
        Assert.DoesNotContain(LibraryService.Session!.Store.Folders(), path => LibraryLayout.IsSameOrInside(path, Harz));
        Assert.Null(AlbumService.Find(Harz));

        server.TrashAlbumFromElsewhere(trip);
        Assert.True(await LibraryService.PollAsync());
        Assert.Null(AlbumService.Find(trip));
    }

    [Fact]
    public async Task A_matphoto_folder_whose_name_matphoto_would_not_give_is_no_place_for_an_album_and_does_not_move()
    {
        var server = new FakeMatPhoto();
        MatPhotoClient.HandlerFactory = () => server;
        const string italy = "2023/Urlaub  Italien";
        server.AlbumFoundByScan(italy);
        await OpenMatPhotoAsync();
        Assert.NotNull(AlbumService.Find(italy));

        // offered nowhere, refused before anything goes to MatPhoto
        Assert.DoesNotContain(AlbumService.MoveTargets(Summer), place => place.Path == italy);
        Assert.False(AlbumService.CanMove(Summer, italy));
        var refused = await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MoveAsync(Summer, italy));
        Assert.Equal("Parent", refused.Field);
        Assert.Contains("„Urlaub  Italien“", refused.Message, StringComparison.Ordinal);
        Assert.Equal("Parent", (await Assert.ThrowsAsync<BusinessException>(() => AlbumService.CreateAsync(new DateOnly(2023, 8, 1), "Rom", italy))).Field);

        // the album itself is neither renamed nor moved (MatPhoto finds no album of that path)
        Assert.False(AlbumService.CanChange(italy));
        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MoveAsync(italy, Harz));
        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.RenameAsync(italy, null, "Urlaub Italien"));
        Assert.Empty(server.Renames);
        Assert.Equal([italy, Summer, Harz], server.AlbumPaths);
        Assert.True(AlbumService.CanMove(Summer, Harz));
    }

    [Fact]
    public async Task An_album_at_the_top_of_a_library_with_year_folders_stays_there_until_it_is_moved()
    {
        // a NAS folder taken over as it is: an album with a date and one without at the top, not in their year folders
        var folder = _data.Samples();
        const string top = "2024.12.24 Weihnachten";
        Directory.Move(Local(folder, Christmas), Local(folder, top));
        Directory.Move(Local(folder, Lisbon), Local(folder, "Urlaub"));
        await TestData.OpenFolderAsync(folder);

        // where it lies: the top of the library – which is not "Oberste Ebene" (the year folder 2024) and is a place of its own
        Assert.Equal(AlbumPlace.LibraryTopPath, AlbumService.PlaceOf(top));
        Assert.Contains(new AlbumPlace(AlbumPlace.LibraryTopPath, "Bibliothek (ganz oben)", 0), AlbumService.MoveTargets(top));
        Assert.False(AlbumService.CanMove(top, AlbumPlace.LibraryTopPath));
        Assert.True(AlbumService.CanMove(top, ""));

        // the form saved unchanged, with a new title or a new date: it stays at the top
        Assert.Equal(top, AlbumService.PlannedPath(top, new DateOnly(2024, 12, 24), "Weihnachten", null));
        Assert.Equal(top, await AlbumService.RenameAsync(top, new DateOnly(2024, 12, 24), "Weihnachten"));
        var renamed = await AlbumService.RenameAsync(top, new DateOnly(2024, 12, 24), "Weihnachten daheim");
        Assert.Equal("2024.12.24 Weihnachten daheim", renamed);
        var redated = await AlbumService.RenameAsync(renamed, new DateOnly(2023, 12, 24), "Weihnachten daheim");
        Assert.Equal("2023.12.24 Weihnachten daheim", redated);
        Assert.True(File.Exists(Local(folder, $"{redated}/DSC_0815.JPG")));
        Assert.False(Directory.Exists(Local(folder, "2023")));

        // the form of an album without a date shows the date of its photos: saved, the name gets it and the album stays at the top
        var holiday = AlbumService.Find("Urlaub")!;
        Assert.NotNull(holiday.Date);
        Assert.Equal(AlbumPlace.LibraryTopPath, AlbumService.PlaceOf(holiday.Path));
        var dated = await AlbumService.RenameAsync(holiday.Path, holiday.Date, "Urlaub");
        Assert.Equal(AlbumNames.Compose(holiday.Date, "Urlaub", "yyyy.MM.dd"), dated);

        // to "Oberste Ebene": the year folder of its date – and back to the top of the library, by a move and by the form
        var inYear = await AlbumService.MoveAsync(redated, "");
        Assert.Equal("2023/2023.12.24 Weihnachten daheim", inYear);
        Assert.Equal("", AlbumService.PlaceOf(inYear));
        Assert.Equal(redated, await AlbumService.MoveAsync(inYear, AlbumPlace.LibraryTopPath));
        Assert.False(Directory.Exists(Local(folder, "2023")), "the year folder it left empty went");
        inYear = await AlbumService.RenameAsync(redated, new DateOnly(2023, 12, 24), "Weihnachten daheim", "");
        Assert.Equal("2023/2023.12.24 Weihnachten daheim", inYear);
        Assert.Equal(redated, await AlbumService.RenameAsync(inYear, new DateOnly(2023, 12, 24), "Weihnachten daheim", AlbumPlace.LibraryTopPath));

        // a new album asked for at the top
        Assert.Equal("2024.12.31 Silvester", await AlbumService.CreateAsync(new DateOnly(2024, 12, 31), "Silvester", AlbumPlace.LibraryTopPath));
    }

    [Fact]
    public async Task In_a_library_that_names_albums_day_first_the_top_level_is_the_year_folder_of_that_date()
    {
        var folder = _data.Samples();
        var library = LibraryService.Save(new LibraryInput { Name = "Tag zuerst", Kind = LibraryKind.Folder, FolderPath = folder, AlbumDateFormat = "dd.MM.yyyy" });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();

        var holiday = await AlbumService.CreateAsync(new DateOnly(2024, 8, 1), "Ferien");
        Assert.Equal("2024/01.08.2024 Ferien", holiday);
        Assert.Equal((new DateOnly(2024, 8, 1), "Ferien"), (AlbumService.Find(holiday)!.Date, AlbumService.Find(holiday)!.Title));
        Assert.Equal("", AlbumService.PlaceOf(holiday));
        Assert.False(AlbumService.CanMove(holiday, ""));

        // into the hike and back to "Oberste Ebene": its year folder, not the top of the library
        var inside = await AlbumService.MoveAsync(holiday, Harz);
        Assert.Equal($"{Harz}/01.08.2024 Ferien", inside);
        Assert.True(AlbumService.CanMove(inside, ""));
        Assert.Equal(holiday, await AlbumService.MoveAsync(inside, ""));

        // a new date at "Oberste Ebene": into the year folder of that date
        Assert.Equal("2023/02.08.2023 Ferien", await AlbumService.RenameAsync(holiday, new DateOnly(2023, 8, 2), "Ferien"));
        Assert.False(Directory.Exists(Local(folder, holiday)));
    }

    [Fact]
    public async Task What_goes_into_the_trash_with_an_album_counts_the_albums_inside_it_and_their_photos()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var empty = await AlbumService.CreateAsync(new DateOnly(2024, 8, 1), "Leer");
        Assert.Equal((0, 0), (AlbumService.ContentsOf(empty).PhotoCount, AlbumService.ContentsOf(empty).Albums.Count));

        var boat = await AlbumService.CreateAsync(new DateOnly(2024, 7, 15), "Bootsfahrt", Summer);
        await AlbumService.MovePhotosAsync([TestData.Photo("IMG_2060.JPG").Id], boat);
        var moved = await AlbumService.MoveAsync(Summer, empty);

        var contents = AlbumService.ContentsOf(empty);
        Assert.Equal(4, contents.PhotoCount);
        Assert.Equal([moved, $"{moved}/2024.07.15 Bootsfahrt"], contents.Albums);
        Assert.Equal(0, AlbumService.Find(empty)!.PhotoCount);
    }

    [Fact]
    public async Task An_album_put_into_the_trash_made_again_and_moved_brings_no_photo_of_the_trash_to_another_computer()
    {
        var nas = _data.Samples("NAS");
        await TestData.OpenFolderAsync(nas);
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(nas);

        // Anna, between two looks of Ben's computer: Weihnachten into the trash, an album of the same name made again, moved into the hike
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        await AlbumService.DeleteAsync(Christmas);
        Assert.Equal(Christmas, await AlbumService.CreateAsync(new DateOnly(2024, 12, 24), "Weihnachten"));
        var moved = await AlbumService.MoveAsync(Christmas, Harz);
        var anna = IndexOfThisComputer();

        // Ben reads the three lines at once: the new album is empty, the photos in the trash are nowhere
        _data.UseComputer("ben-pc");
        await LibraryService.OpenAsync();
        Assert.True(await LibraryService.PollAsync());
        Assert.Equal(0, AlbumService.Find(moved)!.PhotoCount);
        Assert.DoesNotContain(CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items, photo => photo.FileName.StartsWith("DSC_08", StringComparison.Ordinal));
        Assert.Equal(anna, IndexOfThisComputer());
    }

    [Fact]
    public async Task A_new_date_takes_an_album_at_the_top_level_into_its_new_year_folder_and_a_name_and_a_place_are_one_move()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);

        // at "Oberste Ebene": the year folder of the new date
        Assert.Equal("2023/2023.12.24 Weihnachten", AlbumService.PlannedPath(Christmas, new DateOnly(2023, 12, 24), "Weihnachten", null));
        var christmas = await AlbumService.RenameAsync(Christmas, new DateOnly(2023, 12, 24), "Weihnachten");
        Assert.Equal("2023/2023.12.24 Weihnachten", christmas);
        Assert.True(File.Exists(Local(folder, $"{christmas}/DSC_0815.JPG")));
        Assert.True(Directory.Exists(Local(folder, "2024")), "Sommer am See is still in 2024");
        Assert.Contains(AlbumService.MoveTargets(), place => place.Path == "2023");

        // inside another album: a new date keeps its place
        var inside = await AlbumService.MoveAsync(Summer, Harz);
        var renamed = await AlbumService.RenameAsync(inside, new DateOnly(2024, 7, 15), "Sommer am See");
        Assert.Equal($"{Harz}/2024.07.15 Sommer am See", renamed);

        // a new name and a new place: one move of the folder, one line in the journal
        var lines = JournalLines(folder).Count;
        var both = await AlbumService.RenameAsync(renamed, new DateOnly(2024, 7, 16), "See", Wedding);
        Assert.Equal($"{Wedding}/2024.07.16 See", both);
        var line = Assert.Single(JournalLines(folder).Skip(lines));
        Assert.Equal(("Album", both, renamed), (line.GetProperty("c").GetString(), line.GetProperty("p").GetString(), line.GetProperty("f").GetString()));
        Assert.Equal(4, AlbumService.Find(both)!.PhotoCount);

        // back to "Oberste Ebene" with the form: the year folder of the date it gets
        Assert.Equal("2024/2024.07.17 See", await AlbumService.RenameAsync(both, new DateOnly(2024, 7, 17), "See", ""));
    }

    [Fact]
    public async Task A_year_folder_a_move_left_empty_goes_and_another_computer_ends_with_the_same_index()
    {
        var nas = _data.Samples("NAS");
        await TestData.OpenFolderAsync(nas);
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(nas);

        // Anna nests the albums of the summer and empties 2026
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        var boat = await AlbumService.CreateAsync(new DateOnly(2024, 7, 15), "Bootsfahrt", Summer);
        await AlbumService.MovePhotosAsync([TestData.Photo("IMG_2060.JPG").Id], boat);
        await AlbumService.MoveAsync(Summer, Harz);
        await AlbumService.MoveAsync(Lisbon, Wedding);
        await AlbumService.MoveAsync(NewAlbum, Wedding);
        Assert.False(Directory.Exists(Path.Combine(nas, "2026")));
        Assert.DoesNotContain(AlbumService.MoveTargets(), place => place.Path == "2026");
        Assert.Contains(JournalLines(nas), line => line.GetProperty("c").GetString() == "Album" && line.GetProperty("p").GetString() == "2026");
        Assert.True(Directory.Exists(Path.Combine(nas, "2024")));
        var anna = IndexOfThisComputer();

        // Ben's computer reads the journal: the same albums, photos and folders – nothing of the old places
        _data.UseComputer("ben-pc");
        await LibraryService.OpenAsync();
        Assert.True(await LibraryService.PollAsync());
        Assert.Equal(anna, IndexOfThisComputer());
        Assert.DoesNotContain(LibraryService.Session!.Store.Folders(), path => path.StartsWith("2026", StringComparison.Ordinal) || path.StartsWith(Summer, StringComparison.Ordinal));

        // and a scan of the whole library reads the same
        await LibraryService.ScanAsync();
        Assert.Equal(anna, IndexOfThisComputer());
    }

    [Fact]
    public async Task A_year_folder_a_delete_left_empty_goes_and_another_computer_ends_with_the_same_index()
    {
        var nas = _data.Samples("NAS");
        await TestData.OpenFolderAsync(nas);
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(nas);

        // Anna makes the only album of 2023, moves a photo into it and deletes it again: the year folder goes with it – ThixPhoto empties it, so it removes it
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        var trip = await AlbumService.CreateAsync(new DateOnly(2023, 5, 1), "Ausflug");
        Assert.Equal("2023/2023.05.01 Ausflug", trip);
        await AlbumService.MovePhotosAsync([TestData.Photo("IMG_2060.JPG").Id], trip);
        await AlbumService.DeleteAsync(trip);
        Assert.False(Directory.Exists(Path.Combine(nas, "2023")));
        Assert.DoesNotContain(AlbumService.MoveTargets(), place => place.Path == "2023");
        Assert.DoesNotContain(LibraryService.Session!.Store.Folders(), path => path.StartsWith("2023", StringComparison.Ordinal));
        Assert.Contains(JournalLines(nas), line => line.GetProperty("c").GetString() == "Album" && line.GetProperty("p").GetString() == "2023");

        // a year folder that still holds an album stays
        await AlbumService.DeleteAsync(Christmas);
        Assert.True(Directory.Exists(Path.Combine(nas, "2024")));
        Assert.Contains(AlbumService.MoveTargets(), place => place.Path == "2024");
        var anna = IndexOfThisComputer();

        // Ben's computer reads the journal: the same albums, photos and folders – no 2023
        _data.UseComputer("ben-pc");
        await LibraryService.OpenAsync();
        Assert.True(await LibraryService.PollAsync());
        Assert.Equal(anna, IndexOfThisComputer());
        await LibraryService.ScanAsync();
        Assert.Equal(anna, IndexOfThisComputer());
    }

    [Fact]
    public async Task A_year_folder_left_empty_goes_with_what_a_system_put_into_it_and_one_another_file_keeps_shows_in_the_list()
    {
        var nas = _data.Samples("NAS");
        await TestData.OpenFolderAsync(nas);
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(nas);

        // Anna makes the only album of 2023; a Mac, Windows and the NAS looked into 2023 on the share and left their files there
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        var trip = await AlbumService.CreateAsync(new DateOnly(2023, 5, 1), "Ausflug");
        await AlbumService.MovePhotosAsync([TestData.Photo("IMG_2060.JPG").Id], trip);
        foreach (var leftover in new[] { ".DS_Store", "._.DS_Store", "Thumbs.db", "desktop.ini" })
        {
            File.WriteAllText(Local(nas, $"2023/{leftover}"), "");
        }

        Directory.CreateDirectory(Local(nas, "2023/@eaDir/2023.05.01 Ausflug@SynoEAStream"));
        File.WriteAllText(Local(nas, "2023/@eaDir/2023.05.01 Ausflug@SynoEAStream/info"), "");
        if (OperatingSystem.IsWindows())
        {
            // as Windows keeps them: desktop.ini hidden and a system file, its folder read-only
            File.SetAttributes(Local(nas, "2023/desktop.ini"), FileAttributes.Hidden | FileAttributes.System);
            File.SetAttributes(Local(nas, "2023/Thumbs.db"), FileAttributes.Hidden | FileAttributes.System);
            new DirectoryInfo(Local(nas, "2023")).Attributes |= FileAttributes.ReadOnly;
        }

        // the album into the trash: 2023 goes with what they left – nothing of it in the index
        await AlbumService.DeleteAsync(trip);
        Assert.False(Directory.Exists(Local(nas, "2023")));
        Assert.DoesNotContain(LibraryService.Session!.Store.Folders(), path => path.StartsWith("2023", StringComparison.Ordinal));

        // a file of another program keeps the year folder a move left empty: it shows in the list as an empty folder, so it can be deleted – on every computer
        var party = await AlbumService.CreateAsync(new DateOnly(2022, 12, 31), "Silvester");
        File.WriteAllText(Local(nas, "2022/Gästeliste.txt"), "Lena, Tom");
        await AlbumService.MoveAsync(party, Harz);
        Assert.True(File.Exists(Local(nas, "2022/Gästeliste.txt")));
        Assert.Equal(0, Assert.Single(AlbumService.List(), album => album.Path == "2022").PhotoCount);
        Assert.Equal((0, 0), (AlbumService.ContentsOf("2022").PhotoCount, AlbumService.ContentsOf("2022").Albums.Count));
        var anna = IndexOfThisComputer();

        _data.UseComputer("ben-pc");
        await LibraryService.OpenAsync();
        Assert.True(await LibraryService.PollAsync());
        Assert.Equal(anna, IndexOfThisComputer());
        await LibraryService.ScanAsync();
        Assert.Equal(anna, IndexOfThisComputer());

        // Ben deletes it: into the trash with the file, and gone from Anna's list too
        await AlbumService.DeleteAsync("2022");
        Assert.False(Directory.Exists(Local(nas, "2022")));
        Assert.DoesNotContain(AlbumService.List(), album => album.Path == "2022");
        var ben = IndexOfThisComputer();
        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync();
        Assert.True(await LibraryService.PollAsync());
        Assert.Equal(ben, IndexOfThisComputer());
    }

    [Fact]
    public async Task A_year_folder_its_own_photos_left_shows_in_the_list_and_can_be_deleted()
    {
        // photos straight in a year folder, as a NAS has them: the year folder shows as an album
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        await AlbumService.MovePhotosAsync([TestData.Photo("IMG_2041.JPG").Id, TestData.Photo("IMG_2047.JPG").Id], "2019");
        Assert.Equal(2, Assert.Single(AlbumService.List(), album => album.Path == "2019").PhotoCount);

        // one of them moved into an album, the other into the trash: the year folder is empty – it shows as an empty folder (as any album its photos left), and
        // a delete removes it; in the same second as the photo it gets a batch of the trash of its own (the photo's batch has a folder of its path already)
        AppClock.Pin(AppClock.Now);
        try
        {
            await AlbumService.MovePhotosAsync([TestData.Photo("IMG_2041.JPG").Id], Harz);
            await TrashService.TrashPhotosAsync([TestData.Photo("IMG_2047.JPG").Id]);
            Assert.Equal(0, Assert.Single(AlbumService.List(), album => album.Path == "2019").PhotoCount);
            Assert.Equal((0, 0), (AlbumService.ContentsOf("2019").PhotoCount, AlbumService.ContentsOf("2019").Albums.Count));
            await AlbumService.DeleteAsync("2019");
        }
        finally
        {
            AppClock.Pin(null);
        }

        Assert.False(Directory.Exists(Local(folder, "2019")));
        Assert.DoesNotContain(AlbumService.List(), album => album.Path == "2019");
        Assert.Equal(2, Directory.GetDirectories(LibraryLayout.TrashDirectory(folder)).Length);
        Assert.Equal("2019/IMG_2047.JPG", Assert.Single(await TrashService.ListAsync()).OriginalPath);

        // a year folder that holds albums stays out of the list
        Assert.DoesNotContain(AlbumService.List(), album => album.Path == "2024");
    }

    [Fact]
    public async Task A_move_into_a_new_year_folder_that_fails_leaves_no_year_folder_behind()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var lines = JournalLines(folder).Count;

        // a photo of the summer open in another program – Windows moves no folder then: a new date at "Oberste Ebene" fails, and 2023, made for it, goes again
        if (OperatingSystem.IsWindows())
        {
            using (new FileStream(Local(folder, $"{Summer}/IMG_2041.JPG"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var failed = await Assert.ThrowsAnyAsync<Exception>(() => AlbumService.RenameAsync(Summer, new DateOnly(2023, 7, 14), "Sommer am See"));
                Assert.True(failed is IOException or UnauthorizedAccessException, failed.ToString());
            }

            Assert.False(Directory.Exists(Local(folder, "2023")));
            Assert.True(File.Exists(Local(folder, $"{Summer}/IMG_2041.JPG")));
            Assert.Equal(Summer, TestData.Photo("IMG_2041.JPG").AlbumPath);
        }

        // another computer took Weihnachten away meanwhile (this one has not read its line yet): a new date, or "Oberste Ebene" from the top of the library, fails
        // the same way – no year folder is left
        Directory.Delete(Local(folder, Christmas), recursive: true);
        await Assert.ThrowsAnyAsync<IOException>(() => AlbumService.RenameAsync(Christmas, new DateOnly(2023, 12, 24), "Weihnachten"));
        Assert.False(Directory.Exists(Local(folder, "2023")));
        const string top = "2022.12.31 Silvester";
        Directory.CreateDirectory(Local(folder, top));
        await LibraryService.ScanAsync();
        Directory.Delete(Local(folder, top));
        await Assert.ThrowsAnyAsync<IOException>(() => AlbumService.MoveAsync(top, ""));
        Assert.False(Directory.Exists(Local(folder, "2022")));
        Assert.Equal(lines, JournalLines(folder).Count);

        // without a failure: 2023 is made and holds the album
        Assert.Equal("2023/2023.07.14 Sommer am See", await AlbumService.RenameAsync(Summer, new DateOnly(2023, 7, 14), "Sommer am See"));
        Assert.True(File.Exists(Local(folder, "2023/2023.07.14 Sommer am See/IMG_2041.JPG")));
    }

    [Fact]
    public async Task A_matphoto_album_whose_name_is_longer_than_a_title_is_renamed_moved_and_takes_albums_as_matphoto_does()
    {
        // MatPhoto takes a folder name of any length in a path (a date and a title of 110 characters make 121): its scan found one, its web makes them
        var server = new FakeMatPhoto();
        MatPhotoClient.HandlerFactory = () => server;
        const string wedding = "2019/2019.08.10 Hochzeit von Anna und Ben in der Kirche St. Marien mit anschließender Feier im Gasthof zur Linde und Übernachtung am See";
        Assert.True(LibraryLayout.NameOf(wedding).Length > 120);
        server.AlbumFoundByScan(wedding);
        await OpenMatPhotoAsync();

        // a place for albums, and an album to edit, move and drag
        Assert.Null(LibraryService.Session!.Source.RefusedFolderName($"{wedding}/2019.08.11 Brunch"));
        Assert.True(AlbumService.CanChange(wedding));
        Assert.Contains(AlbumService.MoveTargets(Summer), place => place.Path == wedding);
        Assert.True(AlbumService.CanMove(Summer, wedding));
        var moved = await AlbumService.MoveAsync(Summer, wedding);
        Assert.Equal($"{wedding}/2024.07.14 Sommer am See", moved);
        var brunch = await AlbumService.CreateAsync(new DateOnly(2019, 8, 11), "Brunch", wedding);
        Assert.Equal($"{wedding}/2019.08.11 Brunch", brunch);

        // renamed with everything in it (albums/rename), and a new album with a long title
        var title = "Hochzeit von Anna und Ben in der Kirche St. Marien mit anschließender Feier im Gasthof zur Linde, Übernachtung am See";
        var renamed = await AlbumService.RenameAsync(wedding, new DateOnly(2019, 8, 10), title);
        Assert.Equal($"2019/2019.08.10 {title}", renamed);
        Assert.Equal([(Summer, moved), (wedding, renamed)], server.Renames);
        Assert.Contains($"{renamed}/2024.07.14 Sommer am See", server.AlbumPaths);
        var party = await AlbumService.CreateAsync(new DateOnly(2024, 8, 1), new string('F', 112));
        Assert.Equal(123, LibraryLayout.NameOf(party).Length);
        Assert.Contains(party, server.AlbumPaths);
    }

    [Fact]
    public async Task A_matphoto_album_moves_with_albums_rename_and_the_index_and_a_poll_agree()
    {
        var server = new FakeMatPhoto();
        MatPhotoClient.HandlerFactory = () => server;
        _data.UseComputer("ben-pc");
        await OpenMatPhotoAsync();

        _data.UseComputer("anna-pc");
        await OpenMatPhotoAsync();
        var boat = await AlbumService.CreateAsync(new DateOnly(2024, 7, 15), "Bootsfahrt", Summer);
        await AlbumService.MovePhotosAsync([TestData.Photo("IMG_2047.JPG").Id], boat);
        var lake = TestData.Photo("IMG_2041.JPG");

        var moved = await AlbumService.MoveAsync(Summer, Harz);

        Assert.Equal($"{Harz}/2024.07.14 Sommer am See", moved);
        Assert.Equal((Summer, moved), Assert.Single(server.Renames));
        Assert.Equal([Harz, moved, $"{moved}/2024.07.15 Bootsfahrt"], server.AlbumPaths);
        Assert.Equal((lake.Id, moved), (TestData.Photo("IMG_2041.JPG").Id, TestData.Photo("IMG_2041.JPG").AlbumPath));
        Assert.Equal($"{moved}/2024.07.15 Bootsfahrt", TestData.Photo("IMG_2047.JPG").AlbumPath);
        var anna = IndexOfThisComputer();
        Assert.DoesNotContain("\n2024", anna, StringComparison.Ordinal);

        // the change feed of the move changes nothing here
        await LibraryService.PollAsync();
        Assert.Equal(anna, IndexOfThisComputer());

        // another device learns it from the feed: no empty album at the old place
        _data.UseComputer("ben-pc");
        await LibraryService.OpenAsync();
        Assert.True(await LibraryService.PollAsync());
        Assert.Equal(anna, IndexOfThisComputer());
        Assert.DoesNotContain(AlbumService.List(), album => album.Path.StartsWith("2024", StringComparison.Ordinal));
        await LibraryService.ScanAsync();
        Assert.Equal(anna, IndexOfThisComputer());
    }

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

    /// <summary>A poll of this computer while the share is away for a moment – right after it read the journals.</summary>
    private static async Task PollWhileTheShareIsAwayAsync(string nas)
    {
        var away = nas + "-weg";
        FolderSource.JournalReadForTests = () => Directory.Move(nas, away);
        try
        {
            await LibraryService.PollAsync();
        }
        finally
        {
            FolderSource.JournalReadForTests = null;
            Directory.Move(away, nas);
        }
    }

    /// <summary>What the index of this computer knows: the albums of the list with their photos, every photo's path, the folders.</summary>
    private static string IndexOfThisComputer()
    {
        var albums = AlbumService.List().Select(album => $"{album.Path} ({album.PhotoCount})").Order(StringComparer.Ordinal);
        var photos = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items.Select(photo => photo.Path).Order(StringComparer.Ordinal);
        var folders = LibraryService.Session!.Store.Folders().Order(StringComparer.Ordinal);
        return string.Join("\n", ["albums:", .. albums, "photos:", .. photos, "folders:", .. folders]);
    }

    private static List<JsonElement> JournalLines(string folder) => File.Exists(LibraryJournal.FileOf(folder, SettingsService.DeviceId()))
        ? [.. File.ReadAllLines(LibraryJournal.FileOf(folder, SettingsService.DeviceId())).Where(line => line.Length > 0).Select(line => JsonDocument.Parse(line).RootElement)]
        : [];

    private static string Local(string folder, string path) => Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The names of the folders in a folder on disk, as they are spelt there.</summary>
    private static string[] FolderNames(string folder) => [.. new DirectoryInfo(folder).GetDirectories().Select(directory => directory.Name).Order(StringComparer.Ordinal)];
}

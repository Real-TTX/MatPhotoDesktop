using MatPhoto.Core.Business;
using MatPhoto.Core.Imaging;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;
using MatPhoto.Core.Sources;

namespace MatPhoto.Tests;

/// <summary>
/// Photos into albums and back again: "Rückgängig" gives every photo back to the album it came from, a new album from chosen photos and two albums into one are
/// one step each, a stopped move says what moved, and the albums offered for photos are the ones that fit.
/// </summary>
public sealed class AlbumStepTests : IDisposable
{
    private const string Summer = "2024/2024.07.14 Sommer am See";
    private const string Christmas = "2024/2024.12.24 Weihnachten";
    private const string Harz = "2025/2025.05.03 Wanderung im Harz";
    private const string Wedding = "2025/2025.09.20 Hochzeit Lena und Tom";

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task Undo_gives_photos_of_several_albums_back_each_to_its_own_under_the_old_name()
    {
        var folder = _data.Samples();
        File.Copy(Local(folder, $"{Christmas}/DSC_0815.JPG"), Local(folder, $"{Harz}/IMG_2041.JPG")); // the name is taken there
        await TestData.OpenFolderAsync(folder);
        var (summer, christmas) = (In(Summer, "IMG_2041.JPG"), In(Christmas, "DSC_0822.JPG"));
        var book = await CollectionService.SaveAsync(null, "Fotobuch", "", null);
        await CollectionService.AddAsync(book.Id, [summer.Id, christmas.Id]);

        var change = await AlbumService.MovePhotosAsync([summer.Id, christmas.Id], Harz);
        Assert.Equal(2, change.Done);
        Assert.Contains("IMG_2041 (2).JPG", Names(Harz));
        Assert.Same(change.Undo, AlbumService.LastStep);

        var back = await AlbumService.UndoAsync(change.Undo!);

        Assert.Equal((2, 0), (back.Done, back.Failed.Count));
        Assert.Equal((summer.Path, christmas.Path), (CatalogService.Find(summer.Id)!.Path, CatalogService.Find(christmas.Id)!.Path));
        Assert.True(File.Exists(Local(folder, summer.Path)) && File.Exists(Local(folder, christmas.Path)));
        Assert.Contains("IMG_2041.JPG", Names(Harz)); // the stranger's
        Assert.Equal([christmas.Path, summer.Path], CollectionService.Find(book.Id)!.Items.Order(StringComparer.Ordinal).Reverse());

        // once is enough
        Assert.Null(AlbumService.LastStep);
        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.UndoAsync(change.Undo!));
    }

    [Fact]
    public async Task Undo_brings_no_album_back_another_computer_removed_and_names_a_photo_that_went_on()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var (summer, christmas) = (In(Summer, "IMG_2041.JPG"), In(Christmas, "DSC_0822.JPG"));
        var change = await AlbumService.MovePhotosAsync([summer.Id, christmas.Id], Harz);

        Directory.Delete(Local(folder, Christmas), recursive: true);
        await AlbumService.MovePhotosAsync([summer.Id], Wedding);
        var back = await AlbumService.UndoAsync(change.Undo!);

        Assert.Equal((0, 2), (back.Done, back.Failed.Count));
        Assert.Contains("das Album „2024.12.24 Weihnachten“ gibt es nicht mehr", back.Reasons, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Local(folder, Christmas)));
        Assert.True(File.Exists(Local(folder, $"{Harz}/DSC_0822.JPG")));
        Assert.True(File.Exists(Local(folder, $"{Wedding}/IMG_2041.JPG")));
    }

    [Fact]
    public async Task A_new_album_from_photos_is_one_step_and_goes_again_with_undo()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        long[] ids = [In(Summer, "IMG_2041.JPG").Id, In(Summer, "IMG_2047.JPG").Id];

        // named after the day and the town of the photos (an Intel Mac writes the samples without their position)
        var (date, title) = AlbumService.SuggestFor(ids);
        Assert.Equal((new DateOnly(2024, 7, 14), MagickSupport.IsAvailable ? "Hamburg" : ""), (date, title));
        var (path, change) = await AlbumService.CreateWithPhotosAsync(ids, date, "Hamburg");
        Assert.Equal(("2024/2024.07.14 Hamburg", 2), (path, change.Done));
        Assert.Equal(["IMG_2041.JPG", "IMG_2047.JPG"], Names(path!));

        await AlbumService.UndoAsync(change.Undo!);
        Assert.False(Directory.Exists(Local(folder, path!)));
        Assert.DoesNotContain(AlbumService.List(), album => album.Path == path);
        Assert.Equal(4, Names(Summer).Count);

        // photos that lay in an album all alone leave it empty; the album they come back into is still theirs
        var all = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Album, AlbumPath = Christmas }).Items.Select(photo => photo.Id).ToList();
        (path, change) = await AlbumService.CreateWithPhotosAsync(all, new DateOnly(2024, 12, 25), "Weihnachtstag");
        await AlbumService.UndoAsync(change.Undo!);
        Assert.Equal(all.Count, Names(Christmas).Count);
        Assert.False(Directory.Exists(Local(folder, path!)));
    }

    [Fact]
    public async Task A_new_album_no_photo_could_go_into_does_not_stay()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var id = In(Summer, "IMG_2041.JPG").Id;
        File.Delete(Local(folder, $"{Summer}/IMG_2041.JPG"));

        var (path, change) = await AlbumService.CreateWithPhotosAsync([id], new DateOnly(2019, 1, 1), "Neu");

        Assert.Null(path);
        Assert.Equal("IMG_2041.JPG gibt es nicht mehr", change.Reasons);
        Assert.False(Directory.Exists(Local(folder, "2019")));
    }

    [Fact]
    public async Task A_renamed_and_a_moved_album_go_back()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);

        var renamed = await AlbumService.RenameAsync(Summer, new DateOnly(2023, 7, 14), "Sommer an der Ostsee");
        var moved = await AlbumService.MoveAsync(renamed, Harz);
        var back = await AlbumService.UndoAsync(AlbumService.LastStep!);
        Assert.Equal([(moved, renamed)], back.Albums);
        Assert.True(File.Exists(Local(folder, $"{renamed}/IMG_2041.JPG")));

        await AlbumService.UndoAsync(AlbumService.LastStep!);
        Assert.Equal(4, Names(Summer).Count);
        Assert.True(File.Exists(Local(folder, $"{Summer}/IMG_2041.JPG")));
        Assert.False(Directory.Exists(Local(folder, "2023"))); // the year folder the name had made
        Assert.Null(AlbumService.LastStep);
    }

    [Fact]
    public async Task A_rename_stopped_in_its_middle_is_done_whole_with_the_collections_and_its_undo()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var book = await CollectionService.SaveAsync(null, "Fotobuch", "", null);
        await CollectionService.AddAsync(book.Id, [In(Summer, "IMG_2041.JPG").Id]);
        const string renamed = "2024/2024.07.14 sommer am see";

        // MatPhoto ends while the folder gets its name
        using var stop = new CancellationTokenSource();
        FolderSource.CaseRenameForTests = stop.Cancel;
        try
        {
            Assert.Equal(renamed, await AlbumService.RenameAsync(Summer, new DateOnly(2024, 7, 14), "sommer am see", cancellationToken: stop.Token));
        }
        finally
        {
            FolderSource.CaseRenameForTests = null;
        }

        Assert.Equal([$"{renamed}/IMG_2041.JPG"], CollectionService.Find(book.Id)!.Items);
        Assert.NotNull(AlbumService.LastStep);
    }

    [Fact]
    public async Task Undo_while_the_library_is_away_says_so_and_can_be_asked_for_again()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var photo = In(Summer, "IMG_2041.JPG");
        var change = await AlbumService.MovePhotosAsync([photo.Id], Harz);

        // the share drops: no album "no longer exists" because of that
        Directory.Move(folder, folder + " weg");
        await Assert.ThrowsAnyAsync<IOException>(() => AlbumService.MovePhotosAsync([photo.Id], Christmas));
        await Assert.ThrowsAnyAsync<IOException>(() => AlbumService.UndoAsync(change.Undo!));
        Directory.Move(folder + " weg", folder);

        Assert.Equal(1, (await AlbumService.UndoAsync(AlbumService.LastStep!)).Done);
        Assert.Equal(photo.Path, CatalogService.Find(photo.Id)!.Path);
    }

    [Fact]
    public async Task An_album_that_cannot_go_back_now_can_be_asked_for_again()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // the folder of an open file moves there
        }

        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var renamed = await AlbumService.RenameAsync(Summer, new DateOnly(2024, 7, 14), "Badesee");

        PhotoChange back;
        using (new FileStream(Local(folder, $"{renamed}/IMG_2041.JPG"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            back = await AlbumService.UndoAsync(AlbumService.LastStep!);
        }

        Assert.Single(back.Failed);
        Assert.NotNull(back.Undo);
        Assert.Empty((await AlbumService.UndoAsync(back.Undo!)).Failed);
        Assert.Equal(4, Names(Summer).Count);
        Assert.Null(AlbumService.LastStep);
    }

    [Fact]
    public async Task A_new_album_stopped_at_once_leaves_no_empty_album()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);

        var (path, change) = await AlbumService.CreateWithPhotosAsync([In(Summer, "IMG_2041.JPG").Id], new DateOnly(2019, 1, 1), "Neu", cancellationToken: new CancellationToken(canceled: true));

        Assert.Equal((null, true), (path, change.IsStopped));
        Assert.False(Directory.Exists(Local(folder, "2019")));
        Assert.Equal(4, Names(Summer).Count);
    }

    [Fact]
    public async Task A_merge_loses_no_photo_and_can_be_taken_back()
    {
        var folder = _data.Samples();
        const string inner = $"{Summer}/2024.07.15 Bootsfahrt";
        const string innerThere = $"{Harz}/2024.07.15 Bootsfahrt";
        foreach (var (from, to) in new[]
        {
            ($"{Christmas}/DSC_0815.JPG", $"{Harz}/IMG_2041.JPG"), // the same name, another photo
            ($"{Christmas}/DSC_0822.JPG", $"{inner}/BOOT.JPG"),
            ($"{Christmas}/DSC_0830.JPG", $"{innerThere}/BOOT.JPG"),
            ($"{Christmas}/DSC_0830.JPG", $"{Summer}/2024.07.16 Regen/REGEN.JPG"),
        })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Local(folder, to))!);
            File.Copy(Local(folder, from), Local(folder, to));
        }

        await TestData.OpenFolderAsync(folder);
        var before = Contents(folder);
        var lake = In(Summer, "IMG_2041.JPG");
        Assert.DoesNotContain(AlbumService.MergeTargets(Summer), album => LibraryLayout.IsSameOrInside(album.Path, Summer) || LibraryLayout.IsYearFolder(album.Path));

        var change = await AlbumService.MergeAsync(Summer, Harz);

        Assert.Equal((5, 0), (change.Done, change.Failed.Count));
        Assert.False(Directory.Exists(Local(folder, Summer)));
        Assert.DoesNotContain(AlbumService.List(), album => LibraryLayout.IsSameOrInside(album.Path, Summer));
        Assert.Equal(["BOOT (2).JPG", "BOOT.JPG"], Names(innerThere));
        Assert.Equal(["REGEN.JPG"], Names($"{Harz}/2024.07.16 Regen"));
        Assert.Equal($"{Harz}/IMG_2041 (2).JPG", CatalogService.Find(lake.Id)!.Path);
        Assert.Equal(before.Values.Order(StringComparer.Ordinal), Contents(folder).Values.Order(StringComparer.Ordinal));

        var back = await AlbumService.UndoAsync(change.Undo!);
        Assert.Empty(back.Failed);
        Assert.Equal(before, Contents(folder));
        Assert.Equal(lake.Path, CatalogService.Find(lake.Id)!.Path);
    }

    [Fact]
    public async Task A_merge_leaves_what_cannot_move_and_a_foreign_file_where_they_are()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        File.WriteAllText(Local(folder, $"{Christmas}/Rezept.docx"), "Plätzchen");
        var change = await AlbumService.MergeAsync(Christmas, Harz);
        Assert.Equal(("„2024.12.24 Weihnachten“ bleibt, darin liegt noch etwas anderes", 3), (change.Note, change.Done));
        Assert.True(File.Exists(Local(folder, $"{Christmas}/Rezept.docx")));

        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MergeAsync(Harz, Harz));
        await Assert.ThrowsAsync<BusinessException>(() => AlbumService.MergeAsync(Harz, "2024"));

        File.Delete(Local(folder, $"{Summer}/IMG_2047.JPG")); // cannot move
        change = await AlbumService.MergeAsync(Summer, Harz);
        Assert.Equal((3, "IMG_2047.JPG gibt es nicht mehr"), (change.Done, change.Reasons));
        Assert.Equal(["IMG_2047.JPG"], Names(Summer));
    }

    [Fact]
    public async Task A_move_that_is_stopped_says_what_moved_and_undo_brings_that_back()
    {
        var folder = _data.Samples();
        await TestData.OpenFolderAsync(folder);
        var ids = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Album, AlbumPath = Summer }).Items.Select(photo => photo.Id).ToList();
        var book = await CollectionService.SaveAsync(null, "Fotobuch", "", null);
        await CollectionService.AddAsync(book.Id, ids);
        using var stop = new CancellationTokenSource();

        var change = await AlbumService.MovePhotosAsync(ids, Harz, new At(2, stop.Cancel), stop.Token);

        Assert.Equal((2, 0, true), (change.Done, change.Failed.Count, change.IsStopped));
        Assert.Equal(2, Names(Summer).Count);
        Assert.Equal(2, CollectionService.Find(book.Id)!.Items.Count(path => path.StartsWith(Harz, StringComparison.Ordinal)));

        await AlbumService.UndoAsync(change.Undo!);
        Assert.Equal(4, Names(Summer).Count);
        Assert.All(CollectionService.Find(book.Id)!.Items, path => Assert.StartsWith(Summer, path, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Albums_for_photos_begin_with_those_used_last_and_those_of_the_same_days()
    {
        await TestData.OpenFolderAsync(_data.Samples());
        await AlbumService.CreateAsync(new DateOnly(2024, 7, 14), "Am Abend");
        long[] ids = [In(Summer, "IMG_2041.JPG").Id];

        // nothing used yet: the one of that day, never the album they lie in, never a year
        var choices = AlbumService.ChoicesFor(ids);
        Assert.Equal(("2024/2024.07.14 Am Abend", AlbumChoiceGroup.SameDays), (choices[0].Album.Path, choices[0].Group));
        Assert.All(choices.Skip(1), choice => Assert.Equal(AlbumChoiceGroup.All, choice.Group));
        Assert.DoesNotContain(choices, choice => choice.Album.Path is Summer or "2024" or "2025");

        await AlbumService.MovePhotosAsync([In(Christmas, "DSC_0815.JPG").Id], Harz);
        await AlbumService.MovePhotosAsync([In(Christmas, "DSC_0822.JPG").Id], Wedding);
        var renamed = await AlbumService.RenameAsync(Harz, new DateOnly(2025, 5, 3), "Harz");
        choices = AlbumService.ChoicesFor(ids);
        Assert.Equal([Wedding, renamed], choices.Where(choice => choice.Group == AlbumChoiceGroup.Recent).Select(choice => choice.Album.Path));
        Assert.Equal(choices.Count, choices.Select(choice => choice.Album.Path).Distinct().Count());

        // the ones that lie there already are counted apart
        var change = await AlbumService.MovePhotosAsync([In(Wedding, "DSC_0822.JPG").Id, ids[0]], Wedding);
        Assert.Equal((1, 1), (change.Done, change.AlreadyThere));
    }

    [Fact]
    public async Task What_waits_for_sorting_is_counted_at_the_opening_and_a_folder_away_is_no_nothing()
    {
        var folder = _data.Samples();
        var phone = Directory.CreateDirectory(Local(folder, "Imports/Backup Anna iPhone")).FullName;
        File.Copy(Local(folder, $"{Summer}/IMG_2041.JPG"), Path.Combine(phone, "IMG_0001.JPG"));
        File.Copy(Local(folder, $"{Summer}/IMG_2047.JPG"), Path.Combine(phone, "IMG_0002.JPG"));
        await TestData.OpenFolderAsync(folder);
        for (var tries = 0; ImportService.WaitingCount == 0 && tries < 200; tries++)
        {
            await Task.Delay(50);
        }

        Assert.Equal(2, ImportService.WaitingCount);

        var raised = 0;
        void Count(object? sender, EventArgs e) => raised++;
        ImportService.WaitingChanged += Count;
        try
        {
            Directory.Delete(Local(folder, "Imports"), recursive: true);
            Assert.Empty((await ImportService.ReadWaitingAsync())!);
        }
        finally
        {
            ImportService.WaitingChanged -= Count;
        }

        Assert.Equal((0, 1), (ImportService.WaitingCount, raised));
    }

    /// <summary>Does something once that many photos are done.</summary>
    private sealed class At(int count, Action action) : IProgress<int>
    {
        public void Report(int value)
        {
            if (value == count)
            {
                action();
            }
        }
    }

    /// <summary>Every file of the albums with its content.</summary>
    private static SortedDictionary<string, string> Contents(string folder)
    {
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(file => (Path: LibraryLayout.ToLibrary(folder, file), File: file))
            .Where(file => !file.Path.StartsWith('.')).ToDictionary(file => file.Path, file => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file.File))));
        return new SortedDictionary<string, string>(files, StringComparer.Ordinal);
    }

    private static PhotoRecord In(string album, string name) =>
        CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Album, AlbumPath = album }).Items.Single(photo => photo.FileName == name && photo.AlbumPath == album);

    private static List<string> Names(string album) =>
        [.. CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Album, AlbumPath = album }).Items.Where(photo => photo.AlbumPath == album).Select(photo => photo.FileName).Order(StringComparer.Ordinal)];

    private static string Local(string folder, string path) => Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));
}

using MatPhoto.Core.Files;
using MatPhoto.Core.Models;

namespace MatPhoto.Tests;

/// <summary>A file somebody reads right now is still replaced: Windows refuses that while it is open, so the write waits for the reader.</summary>
public sealed class FileSwapTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task A_sidecar_another_program_reads_is_written_once_it_lets_go()
    {
        var photo = Photo("IMG_1.JPG");
        XmpSidecar.Write(photo, new PhotoMarks { Rating = 1 }, DevelopSettings.Default);

        Task write;
        using (File.Open(LibraryLayout.SidecarOf(photo), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            write = Task.Run(() => XmpSidecar.Write(photo, new PhotoMarks { Rating = 5 }, DevelopSettings.Default));
            await Task.WhenAny(write, Task.Delay(300));
            if (OperatingSystem.IsWindows())
            {
                Assert.False(write.IsCompleted, "Windows does not replace an open file: the write has to wait");
            }
        }

        await write.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(5, XmpSidecar.Read(photo)!.Marks.Rating);
        Assert.Empty(Leftovers());
    }

    [Fact]
    public void A_sidecar_held_for_good_stays_as_it_was_and_the_error_is_told()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // an open file is replaced there
        }

        var photo = Photo("IMG_2.JPG");
        XmpSidecar.Write(photo, new PhotoMarks { Rating = 1 }, DevelopSettings.Default);
        using (File.Open(LibraryLayout.SidecarOf(photo), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = Record.Exception(() => XmpSidecar.Write(photo, new PhotoMarks { Rating = 5 }, DevelopSettings.Default));
            Assert.True(error is IOException or UnauthorizedAccessException, $"{error}");
        }

        Assert.Equal(1, XmpSidecar.Read(photo)!.Marks.Rating);
        Assert.Empty(Leftovers());
    }

    [Fact]
    public void A_write_protected_file_is_not_waited_for()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // the folder decides there
        }

        var path = Path.Combine(_data.Folder, "protected.json");
        File.WriteAllText(path, "old");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Assert.Throws<UnauthorizedAccessException>(() => FileSwap.WriteAllText(path, "new"));
            Assert.True(watch.Elapsed < FileSwap.Patience, $"it took {watch.Elapsed}");
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }

        Assert.Equal("old", File.ReadAllText(path));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task Readers_and_writers_of_one_sidecar_never_stand_in_each_others_way()
    {
        var photo = Photo("IMG_3.JPG");
        XmpSidecar.Write(photo, new PhotoMarks { Rating = 1 }, DevelopSettings.Default);
        using var done = new CancellationTokenSource();
        var readers = Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
        {
            while (!done.IsCancellationRequested)
            {
                XmpSidecar.Read(photo, out var status);
                Assert.NotEqual(SidecarStatus.Broken, status);
            }
        })).ToArray();

        await Task.Run(() =>
        {
            for (var round = 0; round < 200; round++)
            {
                XmpSidecar.Write(photo, new PhotoMarks { Rating = round % 5 + 1 }, DevelopSettings.Default);
            }
        });
        await done.CancelAsync();
        await Task.WhenAll(readers);

        Assert.Equal(5, XmpSidecar.Read(photo)!.Marks.Rating);
        Assert.Empty(Leftovers());
    }

    private string Photo(string name)
    {
        var photo = Path.Combine(_data.Folder, name);
        File.WriteAllBytes(photo, [1]);
        return photo;
    }

    private string[] Leftovers() => Directory.GetFiles(_data.Folder, "*.tmp-*");
}

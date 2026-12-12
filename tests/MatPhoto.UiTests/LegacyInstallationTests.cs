using Avalonia.Headless.XUnit;
using MatDesktop;
using MatPhoto.Core.Infrastructure;

namespace MatPhoto.UiTests;

/// <summary>
/// The take-over of ThixPhoto (LegacyInstallation with MatDesktop's MatLegacyInstall): ThixPhoto's names, its data folder moved with thixphoto.db as matphoto.db, a test run never
/// taking anything over, and a secret ThixPhoto protected read by MatPhoto. Every place is a folder of the test; nothing real is touched.
/// </summary>
public sealed class LegacyInstallationTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public void The_old_names_are_thixphotos()
    {
        Assert.Equal("ThixPhoto", LegacyInstallation.Names.OldProduct);
        Assert.Equal("MatPhoto", LegacyInstallation.Names.NewProduct);
        Assert.Equal("info.schmoldt.thixphoto", LegacyInstallation.Names.OldBundleId);
        Assert.Equal("matphoto.db", LegacyInstallation.Names.FileRenames["thixphoto.db"]);
        Assert.Equal("matphoto.db", Path.GetFileName(AppPaths.DatabaseFile));
    }

    [AvaloniaFact]
    public void ThixPhotos_data_folder_becomes_matphotos()
    {
        var places = MatLegacyPlaces.ForTests(LegacyInstallation.Names, Path.Combine(_data.Folder, "legacy"));
        Directory.CreateDirectory(Path.Combine(places.DataDirectory, "libraries", "0f"));
        File.WriteAllText(Path.Combine(places.DataDirectory, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(places.DataDirectory, "thixphoto.db"), "db");
        File.WriteAllText(Path.Combine(places.DataDirectory, "thixphoto.db-shm"), "shm");
        var target = Path.Combine(_data.Folder, "new-data");

        var legacy = new MatLegacyInstall(LegacyInstallation.Names, target, places);
        Assert.Equal(MatLegacyAdoption.Adopted, legacy.AdoptData(Path.GetFileName(AppPaths.SettingsFile), Path.GetFileName(AppPaths.DatabaseFile)));
        Assert.Equal("db", File.ReadAllText(Path.Combine(target, "matphoto.db")));
        Assert.True(File.Exists(Path.Combine(target, "matphoto.db-shm")));
        Assert.True(Directory.Exists(Path.Combine(target, "libraries", "0f")));
    }

    [AvaloniaFact]
    public void A_run_with_its_own_data_folder_takes_nothing_over()
    {
        Assert.True(AppPaths.HasOverride);
        Assert.False(LegacyInstallation.AppliesTo(Path.Combine(_data.Folder, "MatPhoto.exe")));
        Assert.True(LegacyInstallation.TakeOver(Path.Combine(_data.Folder, "MatPhoto.exe")));
    }

    [AvaloniaFact]
    public void A_secret_thixphoto_protected_is_read()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var old = TokenStore.ProtectAsThixPhotoForTests("geheim");
        Assert.Equal("geheim", TokenStore.UnprotectForTests(old));
    }
}

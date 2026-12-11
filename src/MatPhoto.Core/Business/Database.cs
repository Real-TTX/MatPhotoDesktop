using MatPhoto.Core.Infrastructure;

namespace MatPhoto.Core.Business;

/// <summary>Closes the open library (its index) and the store of this computer: when the app ends and between tests.</summary>
public static class Database
{
    public static void Close()
    {
        LibraryService.Close();
        AppStore.Close();
    }
}

using System.Text.Json;
using MatCloud.Contract;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Business;

/// <summary>
/// ThixPhoto's items in the general sync of MatCloud (app "photo"): collection "libraries" (key = the GUID, data = JSON of the definition – never the password
/// or the token, which stay on each computer), "develop-presets" and "export-presets" (key = the GUID, data = JSON of the preset). Deleting is a tombstone.
/// The last writer wins by UpdatedAt (MatCloud's rule). The photos themselves, their marks and the index never go to the cloud: they live in the library.
/// </summary>
internal static class CloudSyncItems
{
    public const string Libraries = "libraries";
    public const string DevelopPresets = "develop-presets";
    public const string ExportPresets = "export-presets";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The table of a pending row.</summary>
    public static string TableOf(PendingRow row) => row.Kind;

    /// <summary>The item for a pending row (null when the row is gone meanwhile or too large for the cloud).</summary>
    public static SyncItemDto? ToItem(PendingRow row)
    {
        var collection = row.Kind switch
        {
            AppStore.LibraryTable => Libraries,
            AppStore.DevelopPresetTable => DevelopPresets,
            _ => ExportPresets,
        };
        if (row.IsDeleted)
        {
            return new SyncItemDto { Collection = collection, Key = row.Id.ToString("D"), UpdatedAt = row.ClientUpdateDate, IsDeleted = true };
        }

        var data = row.Kind switch
        {
            AppStore.LibraryTable => LibraryData(row.Id),
            AppStore.DevelopPresetTable => AppStore.FindDevelopPreset(row.Id, out var deleted) is { } preset && !deleted ? JsonSerializer.Serialize(preset, Json) : null,
            _ => AppStore.FindExportPreset(row.Id, out var deleted) is { } preset && !deleted ? JsonSerializer.Serialize(preset, Json) : null,
        };
        if (data is null || data.Length > SyncContract.MaxDataLength)
        {
            return null;
        }

        return new SyncItemDto { Collection = collection, Key = row.Id.ToString("D"), Data = data, UpdatedAt = row.ClientUpdateDate };
    }

    /// <summary>Applies an item of the cloud here (when it is newer than what this computer has).</summary>
    public static void Apply(SyncItemDto item)
    {
        if (!Guid.TryParse(item.Key, out var id))
        {
            return;
        }

        var table = item.Collection switch
        {
            Libraries => AppStore.LibraryTable,
            DevelopPresets => AppStore.DevelopPresetTable,
            ExportPresets => AppStore.ExportPresetTable,
            _ => null,
        };
        if (table is null)
        {
            return;
        }

        var local = AppStore.ClientUpdateDate(table, id);
        if (local is { } known && known >= item.UpdatedAt)
        {
            return;
        }

        try
        {
            if (item.IsDeleted || item.Data is null)
            {
                if (local is not null)
                {
                    if (table == AppStore.LibraryTable)
                    {
                        LibraryService.ApplyRemoteDelete(id);
                    }
                    else
                    {
                        PresetService.ApplyRemoteDelete(table, id);
                    }
                }

                return;
            }

            switch (table)
            {
                case AppStore.LibraryTable:
                    ApplyLibrary(id, item);
                    break;
                case AppStore.DevelopPresetTable:
                    var develop = JsonSerializer.Deserialize<DevelopPreset>(item.Data, Json) ?? throw new JsonException("empty");
                    PresetService.ApplyRemoteDevelop(develop with { Id = id, Settings = DevelopService.Validate(develop.Settings), UpdateDate = item.UpdatedAt });
                    break;
                default:
                    var export = JsonSerializer.Deserialize<ExportPreset>(item.Data, Json) ?? throw new JsonException("empty");
                    PresetService.ApplyRemoteExport(export with { Id = id, UpdateDate = item.UpdatedAt });
                    break;
            }
        }
        catch (Exception exception) when (exception is JsonException or FormatException or NotSupportedException)
        {
            Log.Warning($"Sync: item {item.Collection}/{item.Key} could not be read ({exception.GetType().Name})");
        }
    }

    private static void ApplyLibrary(Guid id, SyncItemDto item)
    {
        var data = JsonSerializer.Deserialize<LibraryDto>(item.Data!, Json) ?? throw new JsonException("empty");
        if (!Enum.IsDefined(data.Kind))
        {
            return; // a kind of a newer ThixPhoto: it stays in the cloud until this computer knows it
        }

        LibraryService.ApplyRemote(new Library
        {
            Id = id,
            Name = data.Name,
            Kind = data.Kind,
            FolderPath = data.FolderPath ?? "",
            ShareAddress = data.ShareAddress ?? "",
            UserName = data.UserName ?? "",
            ServerUrl = data.ServerUrl ?? "",
            RemoteLibraryId = data.RemoteLibraryId ?? "",
            AccountName = data.AccountName ?? "",
            UsesYearFolders = data.UsesYearFolders,
            AlbumDateFormat = string.IsNullOrEmpty(data.AlbumDateFormat) ? "yyyy.MM.dd" : data.AlbumDateFormat,
            CreateDate = data.CreateDate ?? item.UpdatedAt,
            UpdateDate = item.UpdatedAt,
        });
    }

    private static string? LibraryData(Guid id)
    {
        var library = AppStore.FindLibrary(id, out var isDeleted);
        if (library is null || isDeleted)
        {
            return null;
        }

        return JsonSerializer.Serialize(new LibraryDto(library.Name, library.Kind, library.FolderPath, library.ShareAddress, library.UserName, library.ServerUrl,
            library.RemoteLibraryId, library.AccountName, library.UsesYearFolders, library.AlbumDateFormat, library.CreateDate), Json);
    }

    private sealed record LibraryDto(string Name, LibraryKind Kind, string? FolderPath, string? ShareAddress, string? UserName, string? ServerUrl,
        string? RemoteLibraryId, string? AccountName, bool UsesYearFolders, string? AlbumDateFormat, DateTimeOffset? CreateDate);
}

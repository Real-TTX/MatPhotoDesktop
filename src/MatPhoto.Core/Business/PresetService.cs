using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Business;

/// <summary>
/// Develop presets (a look with one click) and export presets (format, size, names). Kept on this computer and in the MatCloud, so every computer of the
/// person has the same. The first start adds a few that are useful at once.
/// </summary>
public static class PresetService
{
    /// <summary>Develop or export presets changed (saved, deleted, from the cloud) (any thread).</summary>
    public static event EventHandler? Changed;

    public static IReadOnlyList<DevelopPreset> ListDevelop() => AppStore.LoadDevelopPresets();

    public static DevelopPreset? FindDevelop(Guid id) => AppStore.FindDevelopPreset(id, out var isDeleted) is { } preset && !isDeleted ? preset : null;

    public static IReadOnlyList<ExportPreset> ListExport() => AppStore.LoadExportPresets();

    public static ExportPreset? FindExport(Guid id) => AppStore.FindExportPreset(id, out var isDeleted) is { } preset && !isDeleted ? preset : null;

    public static DevelopPreset SaveDevelop(Guid? id, string name, string group, DevelopSettings settings)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var clean = CheckName(name, ListDevelop().Where(preset => preset.Id != id).Select(preset => preset.Name));
        if (group.Trim().Length > 60)
        {
            throw new BusinessException(T("Die Gruppe hat höchstens 60 Zeichen.", "The group has at most 60 characters."), nameof(DevelopPreset.Group));
        }

        var existing = id is { } known ? FindDevelop(known) ?? throw new BusinessException(T("Diese Vorgabe gibt es nicht mehr.", "This preset no longer exists.")) : null;
        var now = AppClock.Now;
        var preset = new DevelopPreset
        {
            Id = existing?.Id ?? Guid.NewGuid(),
            Name = clean,
            Group = group.Trim(),
            Settings = DevelopService.Validate(settings).ToneOnly(),
            CreateDate = existing?.CreateDate ?? now,
            UpdateDate = now,
        };
        AppStore.SaveDevelopPreset(preset);
        Saved();
        return preset;
    }

    public static ExportPreset SaveExport(ExportPreset input)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var existing = FindExport(input.Id);
        var clean = CheckName(input.Name, ListExport().Where(preset => preset.Id != input.Id).Select(preset => preset.Name));
        if (!Enum.IsDefined(input.Format))
        {
            throw new BusinessException(T("Dieses Format gibt es nicht.", "This format doesn’t exist."), nameof(ExportPreset.Format));
        }

        if (input.Quality is < 1 or > 100)
        {
            throw new BusinessException(T("Die Qualität ist 1 bis 100.", "The quality is 1 to 100."), nameof(ExportPreset.Quality));
        }

        if (input.LongEdge is < 0 or > 30000 || input.LongEdge is > 0 and < 64)
        {
            throw new BusinessException(T("Die lange Kante: 0 (Originalgröße) oder 64 bis 30000 Pixel.", "The long edge: 0 (original size) or 64 to 30000 pixels."), nameof(ExportPreset.LongEdge));
        }

        var pattern = input.FileNamePattern.Trim();
        if (pattern.Length == 0 || pattern.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0)
        {
            throw new BusinessException(T("Der Dateiname braucht einen Platzhalter wie {name} und darf kein / \\ : * ? \" < > | enthalten.", "The file name needs a placeholder like {name} and must not contain / \\ : * ? \" < > |."), nameof(ExportPreset.FileNamePattern));
        }

        if (input.Watermark.Length > 100)
        {
            throw new BusinessException(T("Das Wasserzeichen hat höchstens 100 Zeichen.", "The watermark has at most 100 characters."), nameof(ExportPreset.Watermark));
        }

        var now = AppClock.Now;
        var preset = input with
        {
            Name = clean,
            FileNamePattern = pattern,
            Watermark = input.Watermark.Trim(),
            CreateDate = existing?.CreateDate ?? now,
            UpdateDate = now,
        };
        AppStore.SaveExportPreset(preset);
        Saved();
        return preset;
    }

    public static void DeleteDevelop(Guid id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        _ = FindDevelop(id) ?? throw new BusinessException(T("Diese Vorgabe gibt es nicht mehr.", "This preset no longer exists."));
        AppStore.DeletePreset(AppStore.DevelopPresetTable, id, AppClock.Now, CloudSyncService.IsConnected);
        Saved();
    }

    public static void DeleteExport(Guid id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        _ = FindExport(id) ?? throw new BusinessException(T("Diese Vorgabe gibt es nicht mehr.", "This preset no longer exists."));
        AppStore.DeletePreset(AppStore.ExportPresetTable, id, AppClock.Now, CloudSyncService.IsConnected);
        Saved();
    }

    /// <summary>The group of the presets of the first start.</summary>
    public const string DefaultGroup = "MatPhoto";

    /// <summary>
    /// The presets of the first start (only when there are none, e.g. not after the cloud brought some). Presets of the first start of an
    /// older version keep their place but get the new group name (ThixPhoto → MatPhoto).
    /// </summary>
    public static void EnsureDefaults()
    {
        var now = AppClock.Now;
        foreach (var old in ListDevelop().Where(preset => preset.Group == "ThixPhoto"))
        {
            AppStore.SaveDevelopPreset(old with { Group = DefaultGroup, UpdateDate = now });
        }

        // the presets of a new installation are named in the language of the program (then they are data of the person, synced as they are)
        if (ListDevelop().Count == 0)
        {
            foreach (var (name, settings) in new (string, DevelopSettings)[]
            {
                (T("Lebendig", "Vivid"), new DevelopSettings { Contrast = 15, Vibrance = 30, Clarity = 10, Shadows = 15, Highlights = -15 }),
                ("Warm", new DevelopSettings { Temperature = 25, Vibrance = 10 }),
                (T("Kühl", "Cool"), new DevelopSettings { Temperature = -25, Tint = -5 }),
                (T("Weich", "Soft"), new DevelopSettings { Contrast = -20, Clarity = -25, Highlights = -20, Shadows = 20 }),
                (T("Schwarzweiß kontrastreich", "Black and white, high contrast"), new DevelopSettings { Grayscale = true, Contrast = 40, Clarity = 20, Blacks = -15 }),
                (T("Schwarzweiß weich", "Black and white, soft"), new DevelopSettings { Grayscale = true, Contrast = -10, Shadows = 25 }),
            })
            {
                AppStore.SaveDevelopPreset(new DevelopPreset { Name = name, Group = DefaultGroup, Settings = settings, CreateDate = now, UpdateDate = now });
            }
        }

        if (ListExport().Count == 0)
        {
            AppStore.SaveExportPreset(new ExportPreset { Name = "Web (2048 px)", LongEdge = 2048, Quality = 85, CreateDate = now, UpdateDate = now });
            AppStore.SaveExportPreset(new ExportPreset { Name = T("Volle Größe (JPEG)", "Full size (JPEG)"), LongEdge = 0, Quality = 95, CreateDate = now, UpdateDate = now });
            AppStore.SaveExportPreset(new ExportPreset { Name = "Social Media (1080 px)", LongEdge = 1080, Quality = 88, CreateDate = now, UpdateDate = now });
        }
    }

    /// <summary>A preset from the cloud (newer than the one here).</summary>
    internal static void ApplyRemoteDevelop(DevelopPreset preset)
    {
        AppStore.SaveDevelopPreset(preset, SyncState.Synced);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    internal static void ApplyRemoteExport(ExportPreset preset)
    {
        AppStore.SaveExportPreset(preset, SyncState.Synced);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    internal static void ApplyRemoteDelete(string table, Guid id)
    {
        AppStore.DeletePreset(table, id, AppClock.Now, keepTombstone: false);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static string CheckName(string name, IEnumerable<string> others)
    {
        var clean = name.Trim();
        if (clean.Length == 0)
        {
            throw new BusinessException(T("Gib der Vorgabe einen Namen.", "Give the preset a name."), "Name");
        }

        if (clean.Length > 80)
        {
            throw new BusinessException(T("Der Name ist zu lang (höchstens 80 Zeichen).", "The name is too long (at most 80 characters)."), "Name");
        }

        if (others.Any(other => other.Equals(clean, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException(F("Eine Vorgabe „{0}“ gibt es schon.", "There is already a preset “{0}”.", clean), "Name");
        }

        return clean;
    }

    private static void Saved()
    {
        Changed?.Invoke(null, EventArgs.Empty);
        CloudSyncService.Kick();
    }
}

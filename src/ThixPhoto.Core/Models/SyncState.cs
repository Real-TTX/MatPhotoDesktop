namespace ThixPhoto.Core.Models;

/// <summary>Whether a library or a preset of this computer is in the ThixCloud.</summary>
public enum SyncState
{
    Synced = 0,
    Pending = 1,

    /// <summary>The cloud refused it: it stays on this computer only.</summary>
    LocalOnly = 2,
}

/// <summary>A row that has to go to the cloud: its kind ("library", "developPreset", "exportPreset"), its key, when it changed, whether it is a tombstone.</summary>
public sealed record PendingRow(string Kind, Guid Id, DateTimeOffset ClientUpdateDate, bool IsDeleted);

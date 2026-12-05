namespace ThixPhoto.Core.Platform;

/// <summary>Why a place of photos cannot be used.</summary>
public enum StorageErrorKind
{
    Unknown = 0,

    /// <summary>The server, the share or the folder cannot be reached (offline, wrong address).</summary>
    Unreachable = 1,

    /// <summary>The user name or the password is wrong.</summary>
    Authentication = 2,

    /// <summary>Signed in, but not allowed to read or write there.</summary>
    AccessDenied = 3,
}

/// <summary>A place of photos (a folder, a share, a MatPhoto server) cannot be used; the message is German and meant for the user.</summary>
public sealed class StorageException(StorageErrorKind kind, string message, Exception? inner = null) : Exception(message, inner)
{
    public StorageErrorKind Kind { get; } = kind;

    /// <summary>The server answered that it does not know what was asked (HTTP 404) – an older MatPhoto, a photo gone.</summary>
    public bool IsNotFound { get; init; }

    /// <summary>
    /// The server answered in its own words (a JSON <c>{ message }</c>): a 404 of a route it has – the thing asked for is gone –, not one of a route an older
    /// version does not have.
    /// </summary>
    public bool IsAnswered { get; init; }
}

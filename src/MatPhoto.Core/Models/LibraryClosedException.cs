namespace MatPhoto.Core.Models;

/// <summary>
/// The library was closed (or another one opened) while work on it was still under way: its index answers nothing any more. Nothing went wrong that a person
/// could fix – the work just ends (the files were written before the index, so the next scan of the library brings its index up to date). The app does not
/// show it as an error (App.OnUnhandledException); an <see cref="InvalidOperationException"/>, as SQLite's own answer for a closed connection was.
/// </summary>
public sealed class LibraryClosedException() : InvalidOperationException(T("Die Bibliothek wurde geschlossen.", "The library was closed."))
{
    /// <summary>This exception, or one of the exceptions it carries (an aggregate of a task, an inner one).</summary>
    public static bool IsIn(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is LibraryClosedException)
            {
                return true;
            }

            if (current is AggregateException aggregate && aggregate.InnerExceptions.Any(IsIn))
            {
                return true;
            }
        }

        return false;
    }
}

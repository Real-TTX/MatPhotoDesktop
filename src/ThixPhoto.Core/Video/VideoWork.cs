namespace ThixPhoto.Core.Video;

/// <summary>
/// Runs a decode on a thread of its own with a watchdog. FFmpeg's interrupt callback and the input's own checks stop a read between two reads – but a read of
/// a share that hangs never returns to be stopped. So the caller waits at most the deadline (plus a little): then the input is abandoned (every further read
/// fails at once) and the caller goes on – the background slot it holds is free again –, while the thread ends by itself when its read returns, freeing what it
/// made on its own thread (nothing native is freed under it).
/// </summary>
public static class VideoWork
{
    /// <summary>The background's time for one video (a poster, the facts).</summary>
    public static readonly TimeSpan BackgroundDeadline = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(2);

    /// <summary>Threads given up on whose read has not returned yet (tests).</summary>
    internal static int Abandoned => _abandoned;

    private static int _abandoned;

    /// <summary>
    /// Opens the input and runs <paramref name="work"/> on it on a background thread of its own; the input is disposed there. Throws
    /// <see cref="VideoDecodeException"/> when the deadline passed, <see cref="OperationCanceledException"/> when cancelled.
    /// </summary>
    public static Task<T> RunAsync<T>(Func<VideoInput> open, Func<VideoInput, T> work, TimeSpan deadline, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        VideoInput? opened = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var input = open();
                input.Deadline = deadline;
                input.Cancellation = cancellationToken;
                Volatile.Write(ref opened, input);
                done.TrySetResult(work(input));
            }
            catch (Exception exception)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    done.TrySetCanceled(cancellationToken);
                }
                else
                {
                    done.TrySetException(exception);
                }
            }
        })
        {
            IsBackground = true,
            Name = "ThixPhoto video",
        };
        thread.Start();
        return WatchAsync(done.Task, () => Volatile.Read(ref opened), deadline, cancellationToken);
    }

    private static async Task<T> WatchAsync<T>(Task<T> work, Func<VideoInput?> input, TimeSpan deadline, CancellationToken cancellationToken)
    {
        using var watch = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var watchdog = Task.Delay(deadline + Grace, watch.Token);
        try
        {
            if (await Task.WhenAny(work, watchdog).ConfigureAwait(false) == work)
            {
                return await work.ConfigureAwait(false);
            }
        }
        finally
        {
            await watch.CancelAsync().ConfigureAwait(false);
        }

        input()?.Abandon();
        Interlocked.Increment(ref _abandoned);
        _ = work.ContinueWith(_ => Interlocked.Decrement(ref _abandoned), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        cancellationToken.ThrowIfCancellationRequested();
        throw new VideoDecodeException("the video did not answer in time", isStopped: true);
    }
}

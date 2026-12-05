using System.Diagnostics;

namespace ThixPhoto.Core.Video;

/// <summary>
/// Runs a decode on a thread of its own with a watchdog. FFmpeg's interrupt callback and the input's own checks stop a read between two reads – but a read of
/// a share that hangs never returns to be stopped. So the caller waits at most the deadline – counted from the start, the opening of the file included – plus
/// a little: then the work is abandoned (an input opened later is abandoned at once, every further read fails) and the caller goes on – the background slot
/// it holds is free again –, while the thread ends by itself when its read returns, freeing what it made on its own thread (nothing native is freed under it).
/// A cancel stops the reads too; the caller then waits a moment for the thread, so a slot is not given back while FFmpeg still works for it.
/// </summary>
public static class VideoWork
{
    /// <summary>The background's time for one video (a poster, the facts).</summary>
    public static readonly TimeSpan BackgroundDeadline = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(2);

    /// <summary>How long a cancel waits for the thread before it gives it up.</summary>
    private static readonly TimeSpan CancelGrace = TimeSpan.FromSeconds(1);

    /// <summary>Threads given up on whose read has not returned yet (tests).</summary>
    internal static int Abandoned => _abandoned;

    private static int _abandoned;

    /// <summary>
    /// Opens the input and runs <paramref name="work"/> on it on a background thread of its own; the input is disposed there. Throws
    /// <see cref="VideoDecodeException"/> (<see cref="VideoDecodeException.IsStopped"/>) when the deadline passed, <see cref="OperationCanceledException"/>
    /// when cancelled.
    /// </summary>
    public static Task<T> RunAsync<T>(Func<VideoInput> open, Func<VideoInput, T> work, TimeSpan deadline, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var state = new WorkState();
        var started = Stopwatch.GetTimestamp();
        var thread = new Thread(() =>
        {
            try
            {
                using var input = open();

                // the deadline counts from the start: the opening (an SMB open that hung) took part of it
                var left = deadline - Stopwatch.GetElapsedTime(started);
                input.Deadline = left > TimeSpan.Zero ? left : TimeSpan.Zero;
                input.Cancellation = cancellationToken;
                state.Attach(input);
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
        return WatchAsync(done.Task, state, deadline, cancellationToken);
    }

    private static async Task<T> WatchAsync<T>(Task<T> work, WorkState state, TimeSpan deadline, CancellationToken cancellationToken)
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

        if (cancellationToken.IsCancellationRequested)
        {
            // the reads stop with the cancel: a moment for the thread to end before the caller gives its slot back
            if (await Task.WhenAny(work, Task.Delay(CancelGrace, CancellationToken.None)).ConfigureAwait(false) == work)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        state.Abandon();
        Interlocked.Increment(ref _abandoned);
        _ = work.ContinueWith(_ => Interlocked.Decrement(ref _abandoned), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        cancellationToken.ThrowIfCancellationRequested();
        throw new VideoDecodeException("the video did not answer in time", isStopped: true);
    }

    /// <summary>The input of a work and whether the watchdog gave it up – also when the input is opened only after that.</summary>
    private sealed class WorkState
    {
        private readonly Lock _gate = new();
        private VideoInput? _input;
        private bool _abandoned;

        public void Attach(VideoInput input)
        {
            lock (_gate)
            {
                _input = input;
                if (_abandoned)
                {
                    input.Abandon();
                }
            }
        }

        public void Abandon()
        {
            lock (_gate)
            {
                _abandoned = true;
                _input?.Abandon();
            }
        }
    }
}

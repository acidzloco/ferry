namespace Ferry.Core.Remote;

/// <summary>Tries several ways to one place: the next starts when the last failed or has been silent for a moment.</summary>
public static class Race
{
    public static readonly TimeSpan HeadStart = TimeSpan.FromMilliseconds(300);

    /// <summary>The first that succeeds; the others are cancelled and what they still produce is disposed.
    /// Throws the failures as an <see cref="AggregateException"/> when none does.</summary>
    public static async Task<T> FirstAsync<T>(IReadOnlyList<Func<CancellationToken, Task<T>>> ways, CancellationToken ct, TimeSpan? headStart = null)
        where T : IDisposable
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var running = new List<Task<T>>();
        var errors = new List<Exception>();
        var next = 0;
        try
        {
            while (true)
            {
                if (next < ways.Count) running.Add(ways[next++](stop.Token));
                if (running.Count == 0) throw new AggregateException(errors);
                var any = Task.WhenAny(running);
                if (next < ways.Count) await Task.WhenAny(any, Task.Delay(headStart ?? HeadStart, stop.Token));
                else await any;
                while (running.Find(t => t.IsCompleted) is { } done)
                {
                    running.Remove(done);
                    if (done.IsCompletedSuccessfully) return done.Result;
                    errors.Add(done.Exception?.InnerException ?? new OperationCanceledException());
                }
                ct.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            await stop.CancelAsync();
            foreach (var late in running)
                _ = late.ContinueWith(static t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); else _ = t.Exception; },
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
}

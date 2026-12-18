namespace Ferry.Core.Ai;

/// <summary>A write tool's result: "done", "queued" (with the transfer ids) or "pending" (a repeat of a request whose
/// popup is still open).</summary>
public sealed record AiWriteResult(string Outcome, IReadOnlyList<Guid> TransferIds);

/// <summary>
/// The same client + request_id within <see cref="Window"/> gets the first call's result instead of a second
/// transfer: its result, or the same denial / lasting refusal again (a refusal that can pass is not remembered); while the first call still runs (its popup is open) a
/// repeat is "pending" at once — no second popup, and not counted against one-popup-per-client. A call cut off by
/// the session ending is not remembered. Without a request_id every call is new.
/// </summary>
public sealed class AiIdempotency(TimeProvider time)
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    private readonly Lock _gate = new();
    private readonly Dictionary<(string Client, string Id), (Task<AiWriteResult> Task, DateTimeOffset At)> _seen = [];

    /// <param name="repeated">Called when this call is answered from an earlier one (for the audit's "repeat").</param>
    public async Task<AiWriteResult> RunAsync(string clientKey, string? requestId, Func<Task<AiWriteResult>> work, Action? repeated = null)
    {
        if (requestId == null) return await work();
        var key = (clientKey, requestId);
        TaskCompletionSource<AiWriteResult> mine;
        Task<AiWriteResult>? finished = null;
        lock (_gate)
        {
            var now = time.GetUtcNow();
            foreach (var old in _seen.Where(kv => now - kv.Value.At >= Window).Select(kv => kv.Key).ToList()) _seen.Remove(old);
            if (_seen.TryGetValue(key, out var earlier))
            {
                repeated?.Invoke();
                if (!earlier.Task.IsCompleted) return new AiWriteResult("pending", []);
                finished = earlier.Task;
                mine = null!;
            }
            else
            {
                mine = new TaskCompletionSource<AiWriteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                _seen[key] = (mine.Task, now);
            }
        }
        if (finished != null) return await finished; // the same result, or the same exception again
        try
        {
            var result = await work();
            mine.SetResult(result);
            return result;
        }
        catch (OperationCanceledException)
        {
            lock (_gate) _seen.Remove(key); // the session ended: nothing was decided
            mine.SetCanceled();
            throw;
        }
        catch (Exception e)
        {
            // Remembered: the owner's answer and refusals that won't change. Forgotten: one that can pass (busy, one at
            // a time, exists, unreachable, not found…), so a retry with the same request_id is a real retry.
            if (!Lasting(e)) lock (_gate) _seen.Remove(key);
            mine.SetException(e);
            throw;
        }
    }

    private static bool Lasting(Exception e) => e is AiRefusedException
    {
        Message: AiText.Denied or AiText.Timeout or AiText.OutsideReach or AiText.ReadOnly or AiText.TooMany,
    };
}

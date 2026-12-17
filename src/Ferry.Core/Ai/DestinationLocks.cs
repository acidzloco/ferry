using System.Text;

namespace Ferry.Core.Ai;

/// <summary>Where a write lands: a site's remote path (case kept) or a local full path (case ignored). Both NFC.</summary>
public readonly record struct DestinationKey(string Location, string Path)
{
    public static DestinationKey Local(string physicalPath) =>
        new("local", System.IO.Path.GetFullPath(physicalPath).Normalize(NormalizationForm.FormC).ToUpperInvariant());

    public static DestinationKey Remote(Guid siteId, string path) =>
        new("site:" + siteId.ToString("N"), path.Normalize(NormalizationForm.FormC));
}

/// <summary>Who holds a destination: a label to show ("Claude", "you") and how to stop them (the owner's
/// "Cancel AI transfer").</summary>
public sealed class DestinationHolder(string label, Action cancel)
{
    public string Label { get; } = label;
    public void Cancel() => cancel();
}

/// <summary>One held destination. Dispose releases it (safe to call twice).</summary>
public sealed class DestinationLock : IDisposable
{
    private readonly DestinationLocks _owner;
    internal DestinationLock(DestinationLocks owner, DestinationKey key, DestinationHolder holder) { _owner = owner; Key = key; Holder = holder; }
    public DestinationKey Key { get; internal set; }
    public DestinationHolder Holder { get; }
    internal bool Released;

    /// <summary>The write's target changed (rename on conflict): hold the new name instead.</summary>
    /// <exception cref="AiRefusedException">Someone else holds <paramref name="to"/>.</exception>
    public void Move(DestinationKey to) => _owner.Move(this, to);

    public void Dispose() => _owner.Release(this);
}

/// <summary>
/// One writer per destination, shared by the owner's queues (Browse, Push) and the AI's. An AI that finds a target
/// held is told "busy"; the owner's transfer waits for the AI instead (<see cref="TakeWhenFreeAsync"/>) and can cancel
/// it through <see cref="DestinationHolder.Cancel"/>.
/// </summary>
public sealed class DestinationLocks
{
    private readonly Lock _gate = new();
    private readonly Dictionary<DestinationKey, DestinationLock> _held = [];
    private readonly Dictionary<DestinationKey, List<TaskCompletionSource>> _waiters = [];

    public event Action? Changed;

    public DestinationLock? TryTake(DestinationKey key, DestinationHolder holder)
    {
        DestinationLock l;
        lock (_gate)
        {
            if (_held.ContainsKey(key)) return null;
            _held[key] = l = new DestinationLock(this, key, holder);
        }
        Changed?.Invoke();
        return l;
    }

    public DestinationHolder? HolderOf(DestinationKey key) { lock (_gate) return _held.GetValueOrDefault(key)?.Holder; }

    /// <summary>True when something inside <paramref name="folder"/> is held (a folder rename/delete would pull the
    /// ground from under that write).</summary>
    public bool HeldUnder(DestinationKey folder)
    {
        var sep = folder.Location == "local" ? System.IO.Path.DirectorySeparatorChar : '/';
        var prefix = folder.Path.TrimEnd(sep) + sep;
        lock (_gate) return _held.Keys.Any(k => k.Location == folder.Location && k.Path.StartsWith(prefix, StringComparison.Ordinal));
    }

    /// <summary>Takes <paramref name="key"/>, waiting while someone else holds it. <paramref name="waiting"/> gets
    /// "waiting: &lt;label&gt; is writing this" while it waits and null once taken (only if it had to wait).</summary>
    public async Task<DestinationLock> TakeWhenFreeAsync(DestinationKey key, DestinationHolder holder, Action<string?> waiting,
        CancellationToken ct)
    {
        var waited = false;
        while (true)
        {
            Task free;
            string label;
            lock (_gate)
            {
                if (!_held.TryGetValue(key, out var current))
                {
                    var l = _held[key] = new DestinationLock(this, key, holder);
                    if (waited) waiting(null);
                    Changed?.Invoke();
                    return l;
                }
                label = current.Holder.Label;
                var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!_waiters.TryGetValue(key, out var list)) _waiters[key] = list = [];
                list.Add(tcs);
                free = tcs.Task;
            }
            waited = true;
            waiting($"waiting: {label} is writing this");
            await free.WaitAsync(ct);
        }
    }

    internal void Move(DestinationLock l, DestinationKey to)
    {
        List<TaskCompletionSource>? wake;
        lock (_gate)
        {
            if (l.Released || l.Key == to) return;
            if (_held.TryGetValue(to, out var other) && !ReferenceEquals(other, l)) throw new AiRefusedException(AiText.Busy(to.Path));
            _held.Remove(l.Key);
            wake = Wake(l.Key);
            l.Key = to;
            _held[to] = l;
        }
        wake?.ForEach(t => t.TrySetResult());
        Changed?.Invoke();
    }

    internal void Release(DestinationLock l)
    {
        List<TaskCompletionSource>? wake;
        lock (_gate)
        {
            if (l.Released) return;
            l.Released = true;
            if (_held.TryGetValue(l.Key, out var cur) && ReferenceEquals(cur, l)) _held.Remove(l.Key);
            wake = Wake(l.Key);
        }
        wake?.ForEach(t => t.TrySetResult());
        Changed?.Invoke();
    }

    private List<TaskCompletionSource>? Wake(DestinationKey key)
    {
        if (!_waiters.Remove(key, out var list)) return null;
        return list;
    }
}

using System.Collections.Concurrent;
using System.Net;

namespace Ferry.Core.Server;

/// <summary>Blocks an IP after too many failed logins within a sliding window.</summary>
public sealed class LoginThrottle(int maxFailures = 5, TimeSpan? window = null, TimeProvider? time = null)
{
    private readonly TimeSpan _window = window ?? TimeSpan.FromMinutes(5);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<IPAddress, List<DateTimeOffset>> _failures = new();

    public bool IsBlocked(IPAddress ip)
    {
        if (!_failures.TryGetValue(NetworkClassifier.Normalize(ip), out var list)) return false;
        lock (list)
        {
            Prune(list);
            return list.Count >= maxFailures;
        }
    }

    public void RecordFailure(IPAddress ip)
    {
        var list = _failures.GetOrAdd(NetworkClassifier.Normalize(ip), _ => []);
        lock (list)
        {
            Prune(list);
            list.Add(_time.GetUtcNow());
        }
    }

    public void RecordSuccess(IPAddress ip) => _failures.TryRemove(NetworkClassifier.Normalize(ip), out _);

    private void Prune(List<DateTimeOffset> list)
    {
        var cutoff = _time.GetUtcNow() - _window;
        list.RemoveAll(t => t <= cutoff);
    }
}

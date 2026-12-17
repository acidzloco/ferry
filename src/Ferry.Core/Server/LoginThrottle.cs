using System.Net;
using System.Net.Sockets;

namespace Ferry.Core.Server;

/// <summary>
/// Blocks a source after too many failed logins within a sliding window. A source is an IPv4 address or an IPv6 /64
/// (one home line gets a whole /64, so rotating its low bits must not buy fresh attempts). The table forgets sources
/// whose failures have expired and never holds more than <c>maxTracked</c> of them (the oldest are dropped first), so a
/// flood from many addresses can't grow memory without bound.
/// </summary>
public sealed class LoginThrottle(int maxFailures = 5, TimeSpan? window = null, TimeProvider? time = null, int maxTracked = 10_000)
{
    private readonly TimeSpan _window = window ?? TimeSpan.FromMinutes(5);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly Dictionary<IPAddress, List<DateTimeOffset>> _failures = new();
    private DateTimeOffset _lastSweep = DateTimeOffset.MinValue;
    /// <summary>Failed logins per existing account, from any address (the caller only records real account names, so
    /// this holds at most one entry per account).</summary>
    private readonly Dictionary<string, List<DateTimeOffset>> _accounts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan AccountWindow = TimeSpan.FromMinutes(15);

    /// <summary>The longest an account's logins are held back: slowed, never locked out (an attacker can't lock the
    /// owner out of their own account).</summary>
    public static readonly TimeSpan MaxAccountDelay = TimeSpan.FromSeconds(8);

    internal TimeProvider Time => _time;

    /// <summary>How many sources are being tracked right now.</summary>
    public int TrackedAddresses { get { lock (_gate) return _failures.Count; } }

    public bool IsBlocked(IPAddress ip)
    {
        lock (_gate)
        {
            if (!_failures.TryGetValue(Key(ip), out var list)) return false;
            Prune(list);
            return list.Count >= maxFailures;
        }
    }

    public void RecordFailure(IPAddress ip)
    {
        lock (_gate)
        {
            var key = Key(ip);
            if (!_failures.TryGetValue(key, out var list))
            {
                if (_failures.Count >= maxTracked || _time.GetUtcNow() - _lastSweep >= TimeSpan.FromMinutes(1)) Sweep();
                if (_failures.Count >= maxTracked) EvictOldest(_failures.Count - maxTracked + 1);
                _failures[key] = list = [];
            }
            Prune(list);
            list.Add(_time.GetUtcNow());
        }
    }

    /// <summary>A failed login for an existing account, from whatever address.</summary>
    public void RecordAccountFailure(string account)
    {
        lock (_gate)
        {
            if (!_accounts.TryGetValue(account, out var list)) _accounts[account] = list = [];
            Prune(list, AccountWindow);
            list.Add(_time.GetUtcNow());
        }
    }

    /// <summary>How long the next login for <paramref name="account"/> waits: nothing for the first few failures in
    /// 15 minutes, then 1 s doubling to <see cref="MaxAccountDelay"/>. Spreading guesses over many addresses (one IPv6
    /// /48 is 65,536 sources) still meets this per-account brake.</summary>
    public TimeSpan AccountDelay(string account)
    {
        lock (_gate)
        {
            if (!_accounts.TryGetValue(account, out var list)) return TimeSpan.Zero;
            Prune(list, AccountWindow);
            if (list.Count == 0) { _accounts.Remove(account); return TimeSpan.Zero; }
            var over = list.Count - maxFailures;
            if (over <= 0) return TimeSpan.Zero;
            var seconds = Math.Min(MaxAccountDelay.TotalSeconds, Math.Pow(2, Math.Min(over - 1, 10)));
            return TimeSpan.FromSeconds(seconds);
        }
    }

    public void RecordSuccess(IPAddress ip)
    {
        lock (_gate) _failures.Remove(Key(ip));
    }

    /// <summary>IPv4 (also when IPv4-mapped) as is; IPv6 reduced to its /64 network.</summary>
    internal static IPAddress Key(IPAddress ip)
    {
        var a = NetworkClassifier.Normalize(ip);
        if (a.AddressFamily != AddressFamily.InterNetworkV6) return a;
        var bytes = a.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes);
    }

    private void Prune(List<DateTimeOffset> list) => Prune(list, _window);

    private void Prune(List<DateTimeOffset> list, TimeSpan window)
    {
        var cutoff = _time.GetUtcNow() - window;
        list.RemoveAll(t => t <= cutoff);
    }

    private void Sweep()
    {
        _lastSweep = _time.GetUtcNow();
        foreach (var (key, list) in _failures.ToList())
        {
            Prune(list);
            if (list.Count == 0) _failures.Remove(key);
        }
    }

    private void EvictOldest(int count)
    {
        foreach (var key in _failures.OrderBy(kv => kv.Value.Count == 0 ? DateTimeOffset.MinValue : kv.Value[^1]).Take(count).Select(kv => kv.Key).ToList())
            _failures.Remove(key);
    }
}

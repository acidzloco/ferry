namespace Ferry.Core.Server;

/// <summary>Thread-safe pool of passive-mode data ports.</summary>
public sealed class PassivePortPool
{
    private readonly SortedSet<int> _free;
    private readonly int _first, _last;
    private readonly Lock _lock = new();

    public PassivePortPool(int first, int last)
    {
        if (first <= 0 || last < first || last > 65535) throw new ArgumentOutOfRangeException(nameof(first));
        _first = first; _last = last;
        _free = new SortedSet<int>(Enumerable.Range(first, last - first + 1));
    }

    public int Available { get { lock (_lock) return _free.Count; } }

    public bool TryRent(out int port)
    {
        lock (_lock)
        {
            if (_free.Count == 0) { port = 0; return false; }
            port = _free.Min;
            _free.Remove(port);
            return true;
        }
    }

    public void Return(int port)
    {
        if (port < _first || port > _last) return;
        lock (_lock) _free.Add(port);
    }
}

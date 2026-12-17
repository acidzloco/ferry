using Ferry.Core.Ai;

namespace Ferry.Core.Tests.TestUtil;

/// <summary>A process table for identification tests: pid → image, parent, start time, command line.</summary>
public sealed class FakeProcessTable : IProcessInfo
{
    private static readonly DateTime T0 = new(2026, 12, 17, 8, 0, 0, DateTimeKind.Utc);
    private readonly Dictionary<int, (string Image, int? Parent, DateTime Start, string? Cmd)> _table = [];

    public FakeProcessTable Add(int pid, string image, int? parent = null, int startSec = 0, string? cmd = null)
    {
        lock (_table) _table[pid] = (image, parent, T0.AddSeconds(startSec), cmd);
        return this;
    }

    private (string Image, int? Parent, DateTime Start, string? Cmd)? Get(int pid) { lock (_table) return _table.TryGetValue(pid, out var p) ? p : null; }
    public string? ImagePath(int pid) => Get(pid)?.Image;
    public int? ParentId(int pid) => Get(pid)?.Parent;
    public DateTime? StartTimeUtc(int pid) => Get(pid)?.Start;
    public string? CommandLine(int pid) => Get(pid)?.Cmd;
}

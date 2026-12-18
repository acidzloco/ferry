using Ferry.Core.Ai;
using Ferry.Core.Push;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests.Ai;

/// <summary>An approver that answers from a script (default Deny) and records what it was asked.</summary>
public sealed class ScriptedApprover : IAiApprover
{
    public Func<AiWriteRequest, CancellationToken, Task<AiDecision>> Write { get; set; } = (_, _) => Task.FromResult(AiDecision.Deny);
    public Func<AiClientIdentity, CancellationToken, Task<AiDecision>> Client { get; set; } = (_, _) => Task.FromResult(AiDecision.Allow);
    public List<AiWriteRequest> Asked { get; } = [];
    public Task<AiDecision> ApproveClientAsync(AiClientIdentity client, CancellationToken ct) => Client(client, ct);
    public Task<AiDecision> ApproveWriteAsync(AiWriteRequest request, CancellationToken ct)
    {
        lock (Asked) Asked.Add(request);
        return Write(request, ct);
    }
}

/// <summary>Everything an <see cref="AiHelpers"/> needs, on fakes: an AI folder "Work", an AI site "Box" (host
/// 10.9.8.7, user bob, password pw-123, AI folder /data/ferry) on a <see cref="MemoryServer"/>, a site "NotAllowed".</summary>
public sealed class AiHelpersFixture : IAsyncDisposable
{
    public const string Fingerprint = "SHA256:Zm9vYmFyYmF6cXV4";
    public TempDir Dir { get; } = new();
    public TempDir Share { get; } = new();
    public MemoryServer Remote { get; } = new();
    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
    public List<string> AuditLines { get; } = [];
    public ScriptedApprover Approver { get; } = new();
    public DestinationLocks Locks { get; } = new();
    public SiteLeaseRegistry Leases { get; } = new();
    public List<AiFolder> Folders { get; } = [];
    public List<Site> Sites { get; } = [];
    public int Connections;
    public int OwnerTransfers = 3;
    public Site Box { get; }
    public string Work => Dir.Combine("work");
    public AiSiteConnections Conns { get; }
    public JailedFileSystem Jail { get; }
    public AiHelpers Helpers { get; }
    public WriteLog WriteLog { get; }
    public AiCaller Caller { get; } = new(new AiClientIdentity(new string('a', 64), "claude.exe", @"C:\Tools\claude.exe", null, "claude-code", false));

    public AiHelpersFixture()
    {
        Factory = Remote.Connect;
        Directory.CreateDirectory(Work);
        Folders.Add(new AiFolder("Work", Work, ReadOnly: false));
        Box = new Site(Guid.NewGuid(), "Box", new ConnectionProfile("10.9.8.7", 21, Protocol.Ftp, "bob", "pw-123", PinnedFingerprint: Fingerprint),
            null, null, null) { Kind = SiteKind.PC, AiEnabled = true, AiRemoteFolder = "/data/ferry" };
        Sites.Add(Box);
        Sites.Add(new Site(Guid.NewGuid(), "NotAllowed", new ConnectionProfile("10.9.8.6", 21, Protocol.Ftp, "eve", "x"), null, null, null));
        Remote.Dirs["/data"] = true;
        Remote.Dirs["/data/ferry"] = true;
        Jail = new JailedFileSystem(() => Folders);
        Conns = new AiSiteConnections(id => Sites.FirstOrDefault(s => s.Id == id), s => s.ProfileWithoutSecret,
            _ => { Interlocked.Increment(ref Connections); return Factory(); }, Leases, Locks, Jail, Time);
        WriteLog = new WriteLog(Dir.Combine("writes.log"), time: Time);
        Helpers = new AiHelpers(new AiReach(() => Folders, () => Sites), Conns, Jail, Locks, Approver,
            new AiAudit(l => { lock (AuditLines) AuditLines.Add(l); }, Time),
            () => new AiServerStatus(true, 2121, 1), () => OwnerTransfers, () => Sites.Where(s => s.Kind == SiteKind.PS5).ToList(),
            WriteLog, Time);
    }

    /// <summary>Makes each new connection; a test may swap it (e.g. one that throws).</summary>
    public Func<IRemoteFileSystem> Factory { get; set; }

    public async ValueTask DisposeAsync()
    {
        await Conns.DisposeAsync();
        Dir.Dispose();
        Share.Dispose();
    }
}

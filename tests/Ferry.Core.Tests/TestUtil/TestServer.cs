using System.Net;
using System.Security.Cryptography.X509Certificates;
using Ferry.Core.Server;

namespace Ferry.Core.Tests.TestUtil;

/// <summary>A real FtpServer on loopback with a temp root and user ali/rahsia123.</summary>
public sealed class TestServer : IAsyncDisposable
{
    private static int _nextPassive = 0; // below Windows' usual excluded ranges (50000+ here)
    private static readonly Lazy<X509Certificate2> SharedCert = new(() =>
        CertificateProvider.LoadOrCreate(Path.Combine(Path.GetTempPath(), "ferry-test-cert.pfx")));

    public const string User = "ali";
    public const string Pass = "rahsia123";

    public TempDir Root { get; } = new();
    public TempDir Data { get; } = new();
    public UserStore Users { get; }
    public FtpServer Server { get; }
    public FtpServerOptions Options { get; }
    public X509Certificate2 Certificate => SharedCert.Value;
    public int Port => Server.Port;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _activity = new();
    /// <summary>Everything the server logged so far.</summary>
    public IReadOnlyCollection<string> Activity => _activity.ToArray();

    public TestServer(Action<FtpServerOptions>? configure = null, Func<IPAddress, bool>? isLan = null, bool readOnly = false)
    {
        var first = FreeBlock();
        Options = new FtpServerOptions { Port = 0, BindAddress = IPAddress.Loopback, PassiveFirst = first, PassiveLast = first + 99 };
        // isLan: _ => false models internet clients reaching a port-forwarded server, which needs AcceptFrom.Anywhere.
        if (isLan != null) Options.AcceptFrom = AcceptFrom.Anywhere;
        configure?.Invoke(Options);
        Users = new UserStore(Data.Combine("users.json"));
        Users.AddOrUpdate(User, Pass, Root.Path, readOnly);
        Server = isLan == null
            ? new FtpServer(Options, Users, Certificate)
            : new FtpServer(Options, Users, Certificate, isLan);
        Server.Activity += _activity.Enqueue;
    }

    /// <summary>The next 100 ports that can really be used. Windows reserves whole blocks of 100 for itself (Hyper-V, WSL), on some
    /// machines also here; a server that got such a block answered "425 No passive port available".</summary>
    private static int FreeBlock()
    {
        for (var tries = 0; tries < 100; tries++)
        {
            var first = 40000 + Interlocked.Add(ref _nextPassive, 100) % 10000; // wraps: above 50000 most is reserved
            if (Enumerable.Range(0, 10).All(i => CanBind(first + i * 11))) return first;
        }
        throw new InvalidOperationException("No free block of ports between 40000 and 50000.");
    }

    private static bool CanBind(int port)
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, port);
        try { listener.Start(1); return true; }
        catch (System.Net.Sockets.SocketException) { return false; }
    }

    public static async Task<TestServer> StartAsync(Action<FtpServerOptions>? configure = null, Func<IPAddress, bool>? isLan = null, bool readOnly = false)
    {
        var s = new TestServer(configure, isLan, readOnly);
        await s.Server.StartAsync(CancellationToken.None);
        return s;
    }

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        Root.Dispose();
        Data.Dispose();
    }
}

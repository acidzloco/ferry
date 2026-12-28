using System.Net;
using System.Security.Cryptography.X509Certificates;
using Ferry.App.Services;
using Ferry.Core.Remote;
using Ferry.Core.Server;

namespace Ferry.App.Tests.Fakes;

/// <summary>A real Ferry FtpServer on loopback with a temp root and user ali/rahsia123.</summary>
public sealed class LocalServer : IAsyncDisposable
{
    private static int _nextPassive = 5000; // Core tests use 40000+; both suites may run at once
    private static readonly Lazy<X509Certificate2> SharedCert = new(() =>
        CertificateProvider.LoadOrCreate(Path.Combine(Path.GetTempPath(), "ferry-app-test-cert.pfx")));

    public const string User = "ali";
    public const string Pass = "rahsia123";

    public TempDir Root { get; }
    public TempDir Data { get; } = new();
    public UserStore Users { get; }
    public FtpServer Server { get; }
    public int Port => Server.Port;
    public string Fingerprint => CertificateProvider.Fingerprint(SharedCert.Value);

    private LocalServer(int port, TempDir? root)
    {
        Root = root ?? new TempDir();
        var first = 40000 + Interlocked.Add(ref _nextPassive, 100) % 10000; // wraps: Windows reserves port blocks above 50000
        var options = new FtpServerOptions { Port = port, BindAddress = IPAddress.Loopback, PassiveFirst = first, PassiveLast = first + 99 };
        Users = new UserStore(Data.Combine("users.json"));
        Users.AddOrUpdate(User, Pass, Root.Path, false);
        Server = new FtpServer(options, Users, SharedCert.Value);
    }

    /// <param name="port">0 = any free port.</param>
    /// <param name="root">Reuse a root folder (e.g. to restart "the same" server).</param>
    public static async Task<LocalServer> StartAsync(int port = 0, TempDir? root = null)
    {
        var s = new LocalServer(port, root);
        await s.Server.StartAsync(CancellationToken.None);
        return s;
    }

    public ConnectionProfile Profile(Protocol protocol = Protocol.Ftp, int maxConnections = 2, string? pin = null) =>
        new("127.0.0.1", Port, protocol, User, Pass, PinnedFingerprint: pin, MaxConnections: maxConnections);

    /// <summary>Stops listening but keeps the root folder.</summary>
    public Task StopAsync() => Server.StopAsync();

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        Data.Dispose();
    }
}

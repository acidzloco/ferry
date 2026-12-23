using System.Net;
using System.Security.Cryptography.X509Certificates;
using Ferry.App.Services;
using Ferry.Core.Remote;
using Ferry.Core.Server;

namespace Ferry.Mobile.Tests.TestUtil;

/// <summary>A real Ferry FTP server on loopback (only) with a temp root and user ali/rahsia123.</summary>
public sealed class LoopbackFtp : IAsyncDisposable
{
    private static int _nextPassive = 7000; // Core 40000+, App 45000+
    private static readonly Lazy<X509Certificate2> Cert = new(() =>
        CertificateProvider.LoadOrCreate(Path.Combine(Path.GetTempPath(), "ferry-mobile-test-cert.pfx")));
    private readonly string _data = Path.Combine(Path.GetTempPath(), "ferry-mobile-ftp-" + Guid.NewGuid().ToString("N"));

    public string Root { get; }
    public FtpServer Server { get; }

    private LoopbackFtp()
    {
        Root = Path.Combine(_data, "root");
        Directory.CreateDirectory(Root);
        var first = 40000 + Interlocked.Add(ref _nextPassive, 100) % 10000; // wraps: Windows reserves port blocks above 50000
        var users = new UserStore(Path.Combine(_data, "users.json"));
        users.AddOrUpdate("ali", "rahsia123", Root, false);
        Server = new FtpServer(new FtpServerOptions { Port = 0, BindAddress = IPAddress.Loopback, PassiveFirst = first, PassiveLast = first + 99 },
            users, Cert.Value);
    }

    public static async Task<LoopbackFtp> StartAsync()
    {
        var s = new LoopbackFtp();
        await s.Server.StartAsync(CancellationToken.None);
        return s;
    }

    public ConnectionProfile Profile() => new("127.0.0.1", Server.Port, Protocol.Ftp, "ali", "rahsia123");

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        try { Directory.Delete(_data, true); } catch (IOException) { }
    }
}

public sealed class ManualTicker : ITicker
{
    public event Action? Tick;
    public void Fire() => Tick?.Invoke();
}

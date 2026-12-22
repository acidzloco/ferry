using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace Ferry.Core.Server;

public sealed record SessionInfo(Guid Id, IPEndPoint Remote, string? User, bool Tls, string? CurrentTransfer, DateTimeOffset Since);

/// <summary>Ferry's own FTP/FTPS server. One <see cref="FtpSession"/> per control connection.</summary>
public sealed class FtpServer : IAsyncDisposable
{
    private readonly ConcurrentDictionary<Guid, FtpSession> _sessions = new();
    private readonly List<TcpListener> _listeners = [];
    private CancellationTokenSource? _cts;
    private readonly List<Task> _acceptLoops = [];
    private Action<string>? _accountChanged;

    public FtpServer(FtpServerOptions options, UserStore users, X509Certificate2 certificate)
        : this(options, users, certificate, options.Trust.IsTrusted) { }

    /// <summary>Test aid: decide trust from the remote address only.</summary>
    internal FtpServer(FtpServerOptions options, UserStore users, X509Certificate2 certificate, Func<IPAddress, bool> isLan)
        : this(options, users, certificate, (_, remote) => isLan(remote)) { }

    private FtpServer(FtpServerOptions options, UserStore users, X509Certificate2 certificate, Func<IPAddress, IPAddress, bool> isTrusted)
    {
        Options = options;
        Users = users;
        Certificate = certificate;
        IsTrusted = isTrusted;
        Throttle = new LoginThrottle(time: options.Time);
        PassivePorts = new PassivePortPool(options.PassiveFirst, options.PassiveLast);
    }

    internal FtpServerOptions Options { get; }
    internal UserStore Users { get; }
    internal X509Certificate2 Certificate { get; }
    /// <summary>(local address the client reached, client address) → may log in without TLS.</summary>
    internal Func<IPAddress, IPAddress, bool> IsTrusted { get; }
    internal LoginThrottle Throttle { get; }
    internal PassivePortPool PassivePorts { get; }

    public bool IsRunning => _cts is { IsCancellationRequested: false };

    /// <summary>The control port actually bound (useful when Options.Port is 0).</summary>
    public int Port { get; private set; }

    public IReadOnlyCollection<SessionInfo> Sessions => _sessions.Values.Select(s => s.Info).ToList();

    public event Action<SessionInfo>? SessionChanged;
    public event Action<string>? Activity;
    /// <summary>Files written by clients (raised on the session's thread; keep handlers short and non-throwing).</summary>
    public event Action<FileWriteEvent>? FileWrite;

    public Task StartAsync(CancellationToken ct)
    {
        if (IsRunning) return Task.CompletedTask;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // An account changed while people are logged in: their sessions end (a renamed or removed user must not keep
        // the old folder and rights).
        _accountChanged = name => KickUser(name);
        Users.AccountChanged += _accountChanged;
        var main = new TcpListener(Options.BindAddress, Options.Port);
        main.Start();
        Port = ((IPEndPoint)main.LocalEndpoint).Port;
        _listeners.Add(main);
        _acceptLoops.Add(AcceptLoopAsync(main, implicitTls: false, _cts.Token));
        if (Options.AllowImplicitTls)
        {
            var tls = new TcpListener(Options.BindAddress, Options.ImplicitTlsPort);
            tls.Start();
            _listeners.Add(tls);
            _acceptLoops.Add(AcceptLoopAsync(tls, implicitTls: true, _cts.Token));
        }
        Log($"Server started on port {Port}");
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        if (_cts == null) return;
        if (_accountChanged != null)
        {
            Users.AccountChanged -= _accountChanged;
            _accountChanged = null;
        }
        await _cts.CancelAsync();
        foreach (var l in _listeners) l.Stop();
        _listeners.Clear();
        foreach (var s in _sessions.Values) s.Close();
        try { await Task.WhenAll(_acceptLoops).WaitAsync(TimeSpan.FromSeconds(5)); } catch { /* loops end with cancellation */ }
        _acceptLoops.Clear();
        _cts.Dispose();
        _cts = null;
        Log("Server stopped");
    }

    public void Kick(Guid sessionId)
    {
        if (_sessions.TryGetValue(sessionId, out var s))
        {
            Log($"Kicked {s.Info.User ?? "?"} from {s.Info.Remote}");
            s.Close();
        }
    }

    /// <summary>Ends every live session signed in as <paramref name="userName"/> (the account was removed, renamed or
    /// changed). Returns how many were ended.</summary>
    public int KickUser(string userName)
    {
        var kicked = 0;
        foreach (var s in _sessions.Values.ToList())
        {
            if (!string.Equals(s.Info.User, userName, StringComparison.OrdinalIgnoreCase)) continue;
            Log($"Kicked {s.Info.User} from {s.Info.Remote} (the account changed)");
            s.Close();
            kicked++;
        }
        return kicked;
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    internal void Log(string message) => Activity?.Invoke(message);

    internal void Changed(FtpSession s) => SessionChanged?.Invoke(s.Info);

    internal void Wrote(string physicalPath, FileWriteStage stage)
    {
        try { FileWrite?.Invoke(new FileWriteEvent(Path.GetFullPath(physicalPath), stage)); }
        catch (Exception) { /* a listener's bug must never break an upload */ }
    }

    /// <summary>Held while a session checks the per-account limits and takes its user, so two logins can't both slip in.</summary>
    internal Lock LoginGate { get; } = new();

    /// <summary>Why <paramref name="user"/> may not log in on <paramref name="session"/> now, or null. Call under <see cref="LoginGate"/>.</summary>
    internal string? LoginRefusal(FtpSession session, string user)
    {
        var mine = _sessions.Values.Where(s => s != session && string.Equals(s.UserName, user, StringComparison.OrdinalIgnoreCase)).ToList();
        if (mine.Count >= Options.MaxSessionsPerUser) return $"already has {mine.Count} sessions";
        var addresses = mine.Select(s => s.RemoteAddress).Distinct().ToList();
        if (!addresses.Contains(session.RemoteAddress) && addresses.Count >= Options.MaxAddressesPerUser)
            return "is already logged in from another address";
        return null;
    }

    private bool WithinLimits(TcpClient client)
    {
        var ip = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
        ip = NetworkClassifier.Normalize(ip);
        var all = _sessions.Values.ToList();
        return all.Count < Options.MaxConnections && all.Count(s => s.RemoteAddress.Equals(ip)) < Options.MaxConnectionsPerIp;
    }

    private bool Trusted(TcpClient client)
    {
        try
        {
            return client.Client.LocalEndPoint is IPEndPoint local && client.Client.RemoteEndPoint is IPEndPoint remote
                && IsTrusted(local.Address, remote.Address);
        }
        catch (Exception e)
        {
            // Fail closed, and never let a classification error stop the accept loop.
            if (Interlocked.Exchange(ref _trustErrorLogged, 1) == 0) Log($"Could not check which network a client came from: {e.Message}");
            return false;
        }
    }

    private int _trustErrorLogged;

    private Task RejectAsync(TcpClient client) => RejectAsync(client, "too many connections", "421 Too many connections.");

    private async Task RejectAsync(TcpClient client, string why, string reply)
    {
        using (client)
        {
            try
            {
                Log($"Refused {client.Client.RemoteEndPoint}: {why}");
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await client.GetStream().WriteAsync(System.Text.Encoding.ASCII.GetBytes(reply + "\r\n"), cts.Token);
            }
            catch { /* best effort */ }
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, bool implicitTls, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch (Exception) when (ct.IsCancellationRequested) { return; }
            catch (SocketException) { continue; }
            catch (ObjectDisposedException) { return; }

            if (!WithinLimits(client))
            {
                _ = RejectAsync(client);
                continue;
            }
            if (Options.AcceptFrom == AcceptFrom.Trusted && !Trusted(client))
            {
                _ = RejectAsync(client, "untrusted network (Server accepts only this PC, home networks and Tailscale)",
                    "421 This server only accepts connections from its home network or Tailscale.");
                continue;
            }
            var session = new FtpSession(this, client, implicitTls);
            _sessions[session.Id] = session;
            _ = Task.Run(async () =>
            {
                try { await session.RunAsync(ct); }
                catch (Exception e) { Log($"Session error {session.Info.Remote}: {e.Message}"); }
                finally
                {
                    _sessions.TryRemove(session.Id, out _);
                    session.Close();
                    Changed(session);
                }
            }, CancellationToken.None);
        }
    }
}

using System.Net;
using System.Net.Sockets;
using System.Text;
using Ferry.Core.Remote;
using Ferry.Core.Server;

namespace Ferry.Core.Tests.TestUtil;

/// <summary>
/// A stand-in for a PS5 running ftpsrv: Ferry's own FTP server (legacy mode: no MLSD/EPSV, one session at a time)
/// behind a loopback proxy that counts sessions, can go offline (connects refused) or silent (accepts, never greets),
/// can cut a transfer after N bytes, and can switch SIZE/APPE off. Self-contained (Ferry.Core + BCL only) so the App
/// tests can link this file too.
/// </summary>
public sealed class Ps5Fake : IAsyncDisposable
{
    public const string User = "ps5";
    public const string Pass = "ps5";

    private static int _nextPassive = 3000;
    private readonly FtpServer _server;
    private readonly string _data;
    private readonly HashSet<string> _disabled;
    private readonly List<string> _denied = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private readonly List<TcpClient> _open = [];
    private TcpListener? _listener;
    private long _dropAfter = -1;
    private int _current, _max, _accepted, _currentData, _maxData;

    /// <summary>The proxy's control port (what Ferry connects to).</summary>
    public int Port { get; }
    /// <summary>The server's root folder on disk (= "/" on the fake PS5).</summary>
    public string Root { get; }
    /// <summary>Most FTP sessions (control connections) open at the same time so far.</summary>
    public int MaxConcurrent => Volatile.Read(ref _max);
    /// <summary>FTP sessions open right now.</summary>
    public int Current => Volatile.Read(ref _current);
    /// <summary>Control connections accepted so far (including silent ones).</summary>
    public int Accepted => Volatile.Read(ref _accepted);
    /// <summary>Most data connections open at the same time so far.</summary>
    public int MaxConcurrentData => Volatile.Read(ref _maxData);

    /// <summary>A profile for this fake (plain FTP, one connection).</summary>
    public ConnectionProfile Profile => new("127.0.0.1", Port, Protocol.Ftp, User, Pass, MaxConnections: 1);

    /// <summary>Never trusts a certificate (the fake is plain FTP, so it is never asked).</summary>
    public static ICertificateTrust NoTrust { get; } = new RefuseAll();

    /// <summary>True: the console is off — new connections are refused (open sessions are cut).</summary>
    private Socket? _placeholder;

    public bool Offline
    {
        get { lock (_gate) return _listener == null; }
        set
        {
            lock (_gate)
            {
                if (value && _listener != null)
                {
                    _listener.Stop();
                    _listener = null;
                    foreach (var c in _open) c.Dispose();
                    _open.Clear();
                    // Keep the port bound but not listening: connects are refused, like a console that is off, and no
                    // other test's listener can take the port meanwhile.
                    _placeholder = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    _placeholder.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true); // old connections' TIME_WAIT
                    _placeholder.Bind(new IPEndPoint(IPAddress.Loopback, Port));
                }
                else if (!value && _listener == null)
                {
                    _placeholder?.Dispose();
                    _placeholder = null;
                    _listener = Listen(Port);
                    _ = AcceptLoopAsync(_listener);
                }
            }
        }
    }

    /// <summary>True: connections are accepted but never greeted (someone else is using ftpsrv).</summary>
    public volatile bool Silent;

    /// <summary>True: like the real ftpsrv, one connection is served at a time and later ones wait, accepted but not
    /// greeted, until it ends — in order; with <see cref="Silent"/> nobody is served (the PS5 is busy or still starting).
    /// A connection its client left open is served in its turn and holds the PS5 from then on.</summary>
    public volatile bool OneSlot;
    private readonly SemaphoreSlim _slot = new(1, 1);
    private long _ticket, _serving;

    private Ps5Fake(bool appe, bool size)
    {
        Root = Directory.CreateTempSubdirectory("ferry-ps5-").FullName;
        _data = Directory.CreateTempSubdirectory("ferry-ps5-data-").FullName;
        _disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!appe) _disabled.Add("APPE");
        if (!size) _disabled.Add("SIZE");
        var first = 40000 + Interlocked.Add(ref _nextPassive, 100) % 10000; // wraps: Windows reserves port blocks above 50000
        var options = new FtpServerOptions
        {
            Port = 0, BindAddress = IPAddress.Loopback, PassiveFirst = first, PassiveLast = first + 99,
            LegacyMode = true, MaxConnections = 1,
        };
        var users = new UserStore(Path.Combine(_data, "users.json"));
        users.AddOrUpdate(User, Pass, Root, readOnly: false);
        var cert = CertificateProvider.LoadOrCreate(Path.Combine(Path.GetTempPath(), "ferry-test-cert.pfx"));
        _server = new FtpServer(options, users, cert);
        _listener = Listen(0);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
    }

    public static async Task<Ps5Fake> StartAsync(bool appe = true, bool size = true)
    {
        var fake = new Ps5Fake(appe, size);
        await fake._server.StartAsync(CancellationToken.None);
        _ = fake.AcceptLoopAsync(fake._listener!);
        return fake;
    }

    /// <summary>Cuts the next data transfer after <paramref name="bytes"/> bytes (a dropped connection mid-file).</summary>
    public void DropAfter(long bytes) => Interlocked.Exchange(ref _dropAfter, bytes);

    private long _pauseAfter = -1;
    private volatile TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _dataPaused;

    /// <summary>The next upload's data stops after N bytes (they reach the server) until <see cref="ReleaseData"/>:
    /// a transfer that is reliably "mid-file".</summary>
    public void PauseAfter(long bytes)
    {
        _release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref _pauseAfter, bytes);
    }

    public bool DataPaused => _dataPaused;
    public void ReleaseData() => _release.TrySetResult();

    /// <summary>Control commands seen, in order ("STOR /data/ferry/a.bin"); PASS is not recorded.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> Commands { get; } = new();
    public int CurrentData { get { lock (_gate) return _currentData; } }

    /// <summary>Makes a folder (virtual path, e.g. "/data") refuse new files and folders the way ftpsrv does: STOR/APPE/
    /// MKD inside it (or MKD of it) are answered <c>550 Permission denied.</c> at once.</summary>
    public void DenyFolder(string virtualPath)
    {
        lock (_gate) _denied.Add("/" + virtualPath.Trim('/'));
    }

    /// <summary>Undoes <see cref="DenyFolder"/> (the owner fixed the folder on the console).</summary>
    public void AllowFolder(string virtualPath)
    {
        lock (_gate) _denied.Remove("/" + virtualPath.Trim('/'));
    }

    private bool Denied(string verb, string fullPath)
    {
        lock (_gate)
            return _denied.Any(d => verb == "MKD"
                ? fullPath.Equals(d, StringComparison.OrdinalIgnoreCase) || fullPath.StartsWith(d + "/", StringComparison.OrdinalIgnoreCase)
                : fullPath.StartsWith(d + "/", StringComparison.OrdinalIgnoreCase));
    }

    private bool ParentExists(string virtualPath)
    {
        var parent = virtualPath[..Math.Max(1, virtualPath.LastIndexOf('/'))];
        return Directory.Exists(Path.Combine(Root, parent.Trim('/').Replace('/', Path.DirectorySeparatorChar)));
    }

    private static string Resolve(string cwd, string arg)
    {
        var path = arg.StartsWith('/') ? arg : cwd.TrimEnd('/') + "/" + arg;
        var parts = new List<string>();
        foreach (var seg in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == ".") continue;
            if (seg == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); continue; }
            parts.Add(seg);
        }
        return "/" + string.Join('/', parts);
    }

    private static TcpListener Listen(int port)
    {
        var l = new TcpListener(IPAddress.Loopback, port);
        l.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        l.Start();
        return l;
    }

    private async Task AcceptLoopAsync(TcpListener listener)
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(_stop.Token); }
            catch (Exception) { return; } // stopped (offline or disposed)
            Interlocked.Increment(ref _accepted);
            Track(client, +1);
            _ = SessionAsync(client);
        }
    }

    private void Track(TcpClient client, int delta)
    {
        lock (_gate)
        {
            if (delta > 0) _open.Add(client); else _open.Remove(client);
            _current += delta;
            if (_current > _max) _max = _current;
        }
    }

    /// <summary>A session counts as ended at QUIT (the server is done with it) or when its socket closes,
    /// whichever comes first, so a client that says goodbye and reconnects is never counted twice.</summary>
    private void End(ref int ended, TcpClient client)
    {
        if (Interlocked.Exchange(ref ended, 1) == 0) Track(client, -1);
    }

    private async Task SessionAsync(TcpClient client)
    {
        var ended = 0;
        var holdsSlot = false;
        try
        {
            using (client)
            {
                if (OneSlot)
                {
                    var ticket = Interlocked.Increment(ref _ticket);
                    while (Silent || Interlocked.Read(ref _serving) != ticket - 1 || !_slot.Wait(0))
                    {
                        if (Interlocked.Read(ref _serving) == ticket - 1 && ClosedByClient(client))
                        {
                            Interlocked.Increment(ref _serving); // its turn, but its client is gone: next
                            return;
                        }
                        await Task.Delay(20, _stop.Token);
                    }
                    holdsSlot = true;
                }
                else if (Silent)
                {
                    var sink = new byte[256];
                    while (await client.GetStream().ReadAsync(sink, _stop.Token) > 0) { }
                    return;
                }
                using var upstream = new TcpClient();
                await upstream.ConnectAsync(IPAddress.Loopback, _server.Port, _stop.Token);
                using var both = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                var down = PumpRepliesAsync(upstream.GetStream(), client.GetStream(), both.Token);
                var up = PumpCommandsAsync(client.GetStream(), upstream.GetStream(), both.Token, () => End(ref ended, client));
                await Task.WhenAny(down, up);
                both.Cancel();
            }
        }
        catch (Exception) { /* connection gone */ }
        finally
        {
            End(ref ended, client);
            if (holdsSlot)
            {
                Interlocked.Increment(ref _serving);
                _slot.Release();
            }
        }
    }

    private static bool ClosedByClient(TcpClient c)
    {
        try { return c.Client.Poll(0, SelectMode.SelectRead) && c.Client.Available == 0; }
        catch (Exception) { return true; }
    }

    /// <summary>Client → server, one command line at a time; disabled commands are answered 502 here.</summary>
    private async Task PumpCommandsAsync(Stream from, Stream to, CancellationToken ct, Action onQuit)
    {
        var cwd = "/";
        while (await ReadLineAsync(from, ct) is { } line)
        {
            var split = line.Split(' ', 2);
            var verb = split[0].ToUpperInvariant();
            var arg = split.Length > 1 ? split[1] : "";
            if (verb != "PASS") Commands.Enqueue(arg.Length > 0 ? $"{verb} {arg}" : verb);
            if (verb == "QUIT") onQuit();
            if (_disabled.Contains(verb))
            {
                await WriteLineAsync(from, "502 Command not implemented.", ct);
                continue;
            }
            if (verb is "STOR" or "APPE" or "MKD" or "XMKD" && Denied(verb is "XMKD" ? "MKD" : verb, Resolve(cwd, arg)))
            {
                await WriteLineAsync(from, "550 Permission denied.", ct);
                continue;
            }
            if (verb is "STOR" or "APPE" && !ParentExists(Resolve(cwd, arg)))
            {
                await WriteLineAsync(from, "550 No such file or directory.", ct); // ftpsrv doesn't create folders on STOR
                continue;
            }
            if (verb == "CWD" && arg.Length > 0) cwd = Resolve(cwd, arg); // best effort: enough for absolute-path clients
            await WriteLineAsync(to, line, ct);
        }
    }

    /// <summary>Server → client; rewrites 227 to a proxied data port and hides disabled features from FEAT.</summary>
    private async Task PumpRepliesAsync(Stream from, Stream to, CancellationToken ct)
    {
        while (await ReadLineAsync(from, ct) is { } line)
        {
            if (line.StartsWith(' ') && _disabled.Contains(line.Trim().Split(' ')[0])) continue;
            if (line.StartsWith("227 ")) line = await ProxyPassiveAsync(line, ct);
            await WriteLineAsync(to, line, ct);
        }
    }

    private async Task<string> ProxyPassiveAsync(string reply, CancellationToken ct)
    {
        var n = reply[(reply.IndexOf('(') + 1)..reply.IndexOf(')')].Split(',').Select(int.Parse).ToArray();
        var serverPort = (n[4] << 8) | n[5];
        var listener = Listen(0);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(30), ct);
                listener.Stop();
                lock (_gate) { _currentData++; if (_currentData > _maxData) _maxData = _currentData; }
                var counted = 1;
                // The transfer ends for the count before either side is told (EOF / cut), so a client that moves on
                // to its next transfer is never counted twice.
                void Ended() { if (Interlocked.Exchange(ref counted, 0) == 1) lock (_gate) _currentData--; }
                try
                {
                    using var upstream = new TcpClient();
                    await upstream.ConnectAsync(IPAddress.Loopback, serverPort, ct);
                    using var both = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var a = UploadCopyAsync(client.GetStream(), upstream.GetStream(), both.Token);
                    var b = CopyAsync(upstream.GetStream(), client.GetStream(), -1, both.Token);
                    var done = await Task.WhenAny(a, b);
                    Ended();
                    if (await done) { client.Client.Shutdown(SocketShutdown.Both); upstream.Client.Shutdown(SocketShutdown.Both); } // cut
                    else
                    {
                        // Normal end in one direction: let the other side finish, then close both.
                        if (done == a) upstream.Client.Shutdown(SocketShutdown.Send); else client.Client.Shutdown(SocketShutdown.Send);
                        await Task.WhenAny(a == done ? b : a, Task.Delay(5000, ct));
                    }
                    both.Cancel();
                }
                finally { Ended(); }
            }
            catch (Exception) { /* data connection gone */ }
            finally { listener.Stop(); }
        }, ct);
        return $"227 Entering Passive Mode (127,0,0,1,{port >> 8},{port & 0xFF})";
    }

    /// <summary>Client → server data. DropAfter / PauseAfter apply to the next upload only, taken when its first
    /// bytes arrive (a listing's data connection carries nothing this way and leaves them armed).</summary>
    private async Task<bool> UploadCopyAsync(Stream from, Stream to, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        var read = await from.ReadAsync(buffer, ct);
        if (read == 0) return false;
        var drop = Interlocked.Exchange(ref _dropAfter, -1);
        var pause = drop >= 0 ? -1 : Interlocked.Exchange(ref _pauseAfter, -1);
        var first = new PrefixedStream(buffer.AsMemory(0, read).ToArray(), from);
        if (pause >= 0) return await PausingCopyAsync(first, to, pause, ct);
        return await CopyAsync(first, to, drop, ct);
    }

    private sealed class PrefixedStream(byte[] prefix, Stream rest) : Stream
    {
        private int _at;
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_at < prefix.Length)
            {
                var n = Math.Min(buffer.Length, prefix.Length - _at);
                prefix.AsMemory(_at, n).CopyTo(buffer);
                _at += n;
                return n;
            }
            return await rest.ReadAsync(buffer, ct);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private async Task<bool> PausingCopyAsync(Stream from, Stream to, long pauseAt, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        var paused = false;
        while ((read = await from.ReadAsync(buffer, ct)) > 0)
        {
            if (!paused && total + read >= pauseAt)
            {
                var part = (int)(pauseAt - total);
                if (part > 0) await to.WriteAsync(buffer.AsMemory(0, part), ct);
                await to.FlushAsync(ct);
                paused = true;
                _dataPaused = true;
                try { await _release.Task.WaitAsync(ct); }
                finally { _dataPaused = false; }
                await to.WriteAsync(buffer.AsMemory(part, read - part), ct);
            }
            else await to.WriteAsync(buffer.AsMemory(0, read), ct);
            total += read;
        }
        return false;
    }

    /// <returns>true when the copy was cut by DropAfter.</returns>
    private static async Task<bool> CopyAsync(Stream from, Stream to, long limit, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = await from.ReadAsync(buffer, ct)) > 0)
        {
            if (limit >= 0 && total + read >= limit)
            {
                var part = (int)Math.Max(0, limit - total);
                if (part > 0) await to.WriteAsync(buffer.AsMemory(0, part), ct);
                return true;
            }
            await to.WriteAsync(buffer.AsMemory(0, read), ct);
            total += read;
        }
        return false;
    }

    private static async Task<string?> ReadLineAsync(Stream s, CancellationToken ct)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            if (await s.ReadAsync(one, ct) == 0) return bytes.Count == 0 ? null : Encoding.UTF8.GetString(bytes.ToArray());
            if (one[0] == '\n') return Encoding.UTF8.GetString(bytes.ToArray()).TrimEnd('\r');
            bytes.Add(one[0]);
        }
    }

    private static Task WriteLineAsync(Stream s, string line, CancellationToken ct) =>
        s.WriteAsync(Encoding.UTF8.GetBytes(line + "\r\n"), ct).AsTask();

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        lock (_gate)
        {
            _listener?.Stop();
            _listener = null;
            _placeholder?.Dispose();
            _placeholder = null;
            foreach (var c in _open) c.Dispose();
        }
        await _server.DisposeAsync();
        foreach (var dir in new[] { Root, _data }) try { Directory.Delete(dir, recursive: true); } catch (Exception) { }
    }

    private sealed class RefuseAll : ICertificateTrust
    {
        public Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256) => Task.FromResult(false);
    }
}

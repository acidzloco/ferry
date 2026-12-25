using Ferry.Core.Storage;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace Ferry.Core.Server;

/// <summary>One FTP control connection: reads commands, answers with RFC 959 reply codes.</summary>
internal sealed class FtpSession
{
    private const int MaxLine = 4096;
    private const int BufferSize = 256 * 1024;
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DataAcceptTimeout = TimeSpan.FromSeconds(30);
    private static readonly SslProtocols Protocols = SslProtocols.Tls12 | SslProtocols.Tls13;
    private static readonly UTF8Encoding Utf8 = new(false);

    private readonly FtpServer _server;
    private readonly TcpClient _client;
    private readonly bool _implicitTls;
    private readonly CancellationTokenSource _cts = new();
    private readonly IPEndPoint _remote;
    private readonly IPEndPoint _local;

    private Stream _stream;
    private bool _tls;
    private bool _protectData;
    private string? _pendingUser;
    private FtpUser? _user;
    private VirtualFileSystem? _vfs;
    private long _restOffset;
    private string? _renameFrom, _renameFromVirtual;
    private TcpListener? _pasvListener;
    private int _pasvPort;
    private IPEndPoint? _activeEndpoint;
    private string? _currentTransfer;

    public FtpSession(FtpServer server, TcpClient client, bool implicitTls)
    {
        _server = server;
        _client = client;
        _implicitTls = implicitTls;
        _stream = client.GetStream();
        _remote = Unmap((IPEndPoint)client.Client.RemoteEndPoint!);
        _local = Unmap((IPEndPoint)client.Client.LocalEndPoint!);
    }

    public Guid Id { get; } = Guid.NewGuid();
    private DateTimeOffset Since { get; } = DateTimeOffset.UtcNow;

    public IPAddress RemoteAddress => _remote.Address;

    internal string? UserName => _user?.Name;

    public SessionInfo Info => new(Id, _remote, _user?.Name, _tls, _currentTransfer, Since);

    public void Close()
    {
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        ClosePassive();
        try { _client.Close(); } catch { /* already closed */ }
    }

    public async Task RunAsync(CancellationToken serverToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(serverToken, _cts.Token);
        var ct = linked.Token;
        _client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);

        // Not logged in (including a stalled TLS handshake) within LoginTimeout: drop the connection.
        using var loginTimer = new CancellationTokenSource(_server.Options.LoginTimeout);
        using var loginWatch = loginTimer.Token.Register(() =>
        {
            if (_user != null) return;
            _server.Log($"Closing {_remote}: no login within {_server.Options.LoginTimeout.TotalSeconds:0} s");
            Close();
        });

        if (_implicitTls) await StartTlsAsync(ct);

        if (_server.Throttle.IsBlocked(_remote.Address))
        {
            await ReplyAsync(421, "Too many failed logins. Try again later.", ct);
            return;
        }
        await ReplyAsync(220, "Ferry FTP server ready", ct);
        _server.Changed(this);

        while (!ct.IsCancellationRequested)
        {
            string? line;
            using (var idle = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                idle.CancelAfter(IdleTimeout);
                try { line = await ReadLineAsync(idle.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    await ReplyAsync(421, "Idle timeout, closing.", ct);
                    return;
                }
                catch (LineTooLongException)
                {
                    await ReplyAsync(500, "Line too long.", ct);
                    continue;
                }
            }
            if (line == null) return;
            if (!await HandleAsync(line, ct)) return;
        }
    }

    // ---------------------------------------------------------------- dispatch

    private static readonly HashSet<string> NoAuthCommands =
        ["USER", "PASS", "QUIT", "NOOP", "FEAT", "SYST", "AUTH", "PBSZ", "PROT", "OPTS", "HELP"];

    private async Task<bool> HandleAsync(string line, CancellationToken ct)
    {
        var space = line.IndexOf(' ');
        var cmd = (space < 0 ? line : line[..space]).ToUpperInvariant();
        var arg = space < 0 ? "" : line[(space + 1)..];

        if (_user == null && !NoAuthCommands.Contains(cmd))
        {
            await ReplyAsync(530, "Not logged in.", ct);
            return true;
        }
        if ((_server.Options.LegacyMode && cmd is "MLSD" or "MLST" or "EPSV") || _server.Options.DisabledCommands.Contains(cmd))
        {
            await ReplyAsync(502, "Command not implemented.", ct);
            return true;
        }

        try { return await DispatchAsync(cmd, arg, ct); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
                                  && !ct.IsCancellationRequested)
        {
            // A file operation failed (file in use, folder moved into itself, access denied…): refuse this command,
            // keep the session. If the control connection itself broke, this reply throws and the session ends.
            _server.Log($"{_user?.Name ?? "?"}: {cmd} failed ({e.GetType().Name})");
            await ReplyAsync(550, "Requested action not taken.", ct);
            return true;
        }
    }

    private async Task<bool> DispatchAsync(string cmd, string arg, CancellationToken ct)
    {
        switch (cmd)
        {
            case "USER": await UserAsync(arg, ct); break;
            case "PASS": return await PassAsync(arg, ct);
            case "QUIT": await ReplyAsync(221, "Bye.", ct); return false;
            case "NOOP": await ReplyAsync(200, "OK.", ct); break;
            case "SYST": await ReplyAsync(215, "UNIX Type: L8", ct); break;
            case "FEAT": await FeatAsync(ct); break;
            case "HELP": await ReplyAsync(214, "Ferry FTP server.", ct); break;
            case "OPTS":
                await (arg.Trim().Equals("UTF8 ON", StringComparison.OrdinalIgnoreCase)
                    ? ReplyAsync(200, "UTF8 mode on.", ct)
                    : ReplyAsync(501, "Option not understood.", ct));
                break;
            case "AUTH": await AuthAsync(arg, ct); break;
            case "PBSZ": await ReplyAsync(_tls ? 200 : 503, _tls ? "PBSZ=0" : "Use AUTH TLS first.", ct); break;
            case "PROT": await ProtAsync(arg, ct); break;
            case "TYPE": await ReplyAsync(200, "Type set.", ct); break;
            case "MODE": await (arg.Trim().ToUpperInvariant() == "S" ? ReplyAsync(200, "Mode S.", ct) : ReplyAsync(504, "Only stream mode.", ct)); break;
            case "STRU": await (arg.Trim().ToUpperInvariant() == "F" ? ReplyAsync(200, "Structure F.", ct) : ReplyAsync(504, "Only file structure.", ct)); break;
            case "PWD": case "XPWD": await ReplyAsync(257, $"\"{_vfs!.Cwd.Replace("\"", "\"\"")}\" is the current directory.", ct); break;
            case "CWD": case "XCWD": await CwdAsync(arg, ct); break;
            case "CDUP": case "XCUP": await CwdAsync("..", ct); break;
            case "PASV": await PasvAsync(extended: false, ct); break;
            case "EPSV": await PasvAsync(extended: true, ct); break;
            case "PORT": await PortAsync(arg, ct); break;
            case "EPRT": await EprtAsync(arg, ct); break;
            case "LIST": await ListAsync(arg, ListKind.Unix, ct); break;
            case "NLST": await ListAsync(arg, ListKind.Names, ct); break;
            case "MLSD": await ListAsync(arg, ListKind.Mlsd, ct); break;
            case "MLST": await MlstAsync(arg, ct); break;
            case "SIZE": await SizeAsync(arg, ct); break;
            case "MDTM": await MdtmAsync(arg, ct); break;
            case "REST": await RestAsync(arg, ct); break;
            case "RETR": await RetrAsync(arg, ct); break;
            case "STOR": await StoreAsync(arg, append: false, ct); break;
            case "APPE": await StoreAsync(arg, append: true, ct); break;
            case "DELE": await DeleAsync(arg, ct); break;
            case "MKD": case "XMKD": await MkdAsync(arg, ct); break;
            case "RMD": case "XRMD": await RmdAsync(arg, ct); break;
            case "RNFR": await RnfrAsync(arg, ct); break;
            case "RNTO": await RntoAsync(arg, ct); break;
            case "ABOR": ClosePassive(); await ReplyAsync(226, "Abort OK.", ct); break;
            default: await ReplyAsync(502, "Command not implemented.", ct); break;
        }
        return true;
    }

    // ---------------------------------------------------------------- login & TLS

    private async Task UserAsync(string name, CancellationToken ct)
    {
        if (_server.Options.RequireTlsForNonLan && !_tls && !_server.IsTrusted(_local.Address, _remote.Address))
        {
            await ReplyAsync(534, "TLS required for connections from outside the local network. Use FTPS.", ct);
            return;
        }
        _user = null;
        _pendingUser = name;
        await ReplyAsync(331, "Password required.", ct);
    }

    private async Task<bool> PassAsync(string password, CancellationToken ct)
    {
        if (_pendingUser == null) { await ReplyAsync(503, "Send USER first.", ct); return true; }
        // Guesses spread over many addresses still meet a per-account brake (right or wrong password alike).
        var wait = _server.Throttle.AccountDelay(_pendingUser);
        if (wait > TimeSpan.Zero) await Task.Delay(wait, _server.Throttle.Time, ct);
        var user = _server.Users.Authenticate(_pendingUser, password);
        if (user == null || Fs.Stat(user.RootPath) is not { IsFolder: true })
        {
            _server.Throttle.RecordFailure(_remote.Address);
            if (_server.Users.Contains(_pendingUser)) _server.Throttle.RecordAccountFailure(_pendingUser);
            _server.Log($"Failed login for '{_pendingUser}' from {_remote.Address}");
            _server.Reported(new FtpSignInReport(FtpSignInResult.Refused, _pendingUser, _remote.Address, "login incorrect"));
            _pendingUser = null;
            await ReplyAsync(530, "Login incorrect.", ct);
            if (_server.Throttle.IsBlocked(_remote.Address))
            {
                await ReplyAsync(421, "Too many failed logins.", ct);
                return false;
            }
            return true;
        }
        _server.Throttle.RecordSuccess(_remote.Address);
        // A granted Android storage tree ("saf:key") can only be served by the phone storage file system; every other
        // folder is checked by ShareRoot (a planted saf: root in users.json on a PC lands here and is refused).
        var whyNot = PhonePaths.IsSaf(user.RootPath)
            ? Fs is SafFileSystem or CompositeFileSystem ? null : "a saf: folder needs the phone storage file system"
            : ShareRoot.Problem(user.RootPath);
        if (whyNot is not null)
        {
            // users.json edited by hand, or saved by an older Ferry: refuse rather than expose the folder.
            _server.Log($"{user.Name}: login refused, shared folder not allowed — {whyNot}");
            _server.Reported(new FtpSignInReport(FtpSignInResult.Refused, user.Name, _remote.Address, "shared folder not allowed"));
            _pendingUser = null;
            await ReplyAsync(530, "This account's shared folder is not allowed; the server owner must change it.", ct);
            return true;
        }
        string? busy;
        lock (_server.LoginGate)
        {
            busy = _server.LoginRefusal(this, user.Name);
            if (busy == null) _user = user;
        }
        if (busy != null)
        {
            _server.Log($"{user.Name}: login from {_remote.Address} refused — the account {busy}");
            _server.Reported(new FtpSignInReport(FtpSignInResult.Refused, user.Name, _remote.Address, "account already in use"));
            _pendingUser = null;
            await ReplyAsync(530, "This account is already in use (too many sessions or another place).", ct);
            return true;
        }
        _vfs = new VirtualFileSystem(user.RootPath, Fs);
        _server.Log($"{user.Name} logged in from {_remote.Address}{(_tls ? " (TLS)" : "")}");
        _server.Reported(new FtpSignInReport(FtpSignInResult.SignedIn, user.Name, _remote.Address, _tls ? "TLS" : "plain"));
        _server.Changed(this);
        await ReplyAsync(230, "Login successful.", ct);
        return true;
    }

    private async Task AuthAsync(string arg, CancellationToken ct)
    {
        var mech = arg.Trim().ToUpperInvariant();
        if (mech is not ("TLS" or "SSL" or "TLS-C")) { await ReplyAsync(504, "Unsupported mechanism.", ct); return; }
        if (_tls) { await ReplyAsync(503, "Already using TLS.", ct); return; }
        await ReplyAsync(234, "AUTH TLS OK.", ct);
        await StartTlsAsync(ct);
    }

    private async Task StartTlsAsync(CancellationToken ct)
    {
        var ssl = new SslStream(_stream, leaveInnerStreamOpen: false);
        await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = _server.Certificate,
            EnabledSslProtocols = Protocols,
            ClientCertificateRequired = false,
        }, ct);
        _stream = ssl;
        _tls = true;
        _server.Changed(this);
    }

    private async Task ProtAsync(string arg, CancellationToken ct)
    {
        switch (arg.Trim().ToUpperInvariant())
        {
            case "P" when _tls: _protectData = true; await ReplyAsync(200, "Data channel protected.", ct); break;
            case "P": await ReplyAsync(503, "Use AUTH TLS first.", ct); break;
            case "C": _protectData = false; await ReplyAsync(200, "Data channel clear.", ct); break;
            default: await ReplyAsync(504, "Unsupported protection level.", ct); break;
        }
    }

    private async Task FeatAsync(CancellationToken ct)
    {
        var lines = new List<string> { "UTF8", "SIZE", "MDTM", "REST STREAM", "AUTH TLS", "PBSZ", "PROT" };
        if (!_server.Options.LegacyMode) lines.AddRange(["MLST type*;size*;modify*;", "EPSV"]);
        lines.RemoveAll(l => _server.Options.DisabledCommands.Contains(l.Split(' ')[0]));
        var sb = new StringBuilder("211-Features:\r\n");
        foreach (var l in lines) sb.Append(' ').Append(l).Append("\r\n");
        sb.Append("211 End");
        await WriteRawAsync(sb.ToString(), ct);
    }

    // ---------------------------------------------------------------- navigation & info

    private async Task CwdAsync(string arg, CancellationToken ct)
    {
        if (_vfs!.TryChangeDirectory(arg)) await ReplyAsync(250, "Directory changed to " + _vfs.Cwd, ct);
        else await ReplyAsync(550, "No such directory.", ct);
    }

    private async Task SizeAsync(string arg, CancellationToken ct)
    {
        if (StatFile(arg) is { } f) await ReplyAsync(213, f.Size.ToString(CultureInfo.InvariantCulture), ct);
        else await ReplyAsync(550, "No such file.", ct);
    }

    private async Task MdtmAsync(string arg, CancellationToken ct)
    {
        if (StatFile(arg) is { } f)
            await ReplyAsync(213, (f.ModifiedUtc ?? DateTime.UnixEpoch).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture), ct);
        else await ReplyAsync(550, "No such file.", ct);
    }

    private async Task MlstAsync(string arg, CancellationToken ct)
    {
        var p = Resolve(string.IsNullOrWhiteSpace(arg) ? "." : arg);
        var info = p == null ? null : Fs.Stat(p);
        if (info == null) { await ReplyAsync(550, "No such file or directory.", ct); return; }
        _vfs!.TryResolve(string.IsNullOrWhiteSpace(arg) ? "." : arg, out _, out var virt);
        await WriteRawAsync($"250-Listing\r\n {ListFormatter.MlsdFacts(info)} {virt}\r\n250 End", ct);
    }

    private async Task RestAsync(string arg, CancellationToken ct)
    {
        if (long.TryParse(arg.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var offset) && offset >= 0)
        {
            _restOffset = offset;
            await ReplyAsync(350, $"Restarting at {offset}.", ct);
        }
        else await ReplyAsync(501, "Invalid offset.", ct);
    }

    // ---------------------------------------------------------------- file management

    private bool ReadOnly => _user!.ReadOnly;

    private IFileSystem Fs => _server.Options.FileSystem;

    /// <summary>The file (not folder) at an FTP path inside the user's root, or null.</summary>
    private FsEntry? StatFile(string arg) => Resolve(arg) is { } p && Fs.Stat(p) is { IsFolder: false } f ? f : null;

    private async Task<bool> DenyIfReadOnlyAsync(CancellationToken ct)
    {
        if (!ReadOnly) return false;
        await ReplyAsync(550, "Permission denied (read-only account).", ct);
        return true;
    }

    private async Task DeleAsync(string arg, CancellationToken ct)
    {
        if (await DenyIfReadOnlyAsync(ct)) return;
        if (StatFile(arg) is { } f)
        {
            Fs.DeleteFile(f.Path);
            _server.Log($"{_user!.Name} deleted {arg}");
            Record("DELE", arg);
            await ReplyAsync(250, "Deleted.", ct);
        }
        else await ReplyAsync(550, "No such file.", ct);
    }

    private async Task MkdAsync(string arg, CancellationToken ct)
    {
        if (await DenyIfReadOnlyAsync(ct)) return;
        if (_vfs!.TryResolve(arg, out var p, out var virt) && Fs.Stat(p) is not { IsFolder: false })
        {
            Fs.CreateFolder(p);
            Record("MKD", arg);
            await ReplyAsync(257, $"\"{virt.Replace("\"", "\"\"")}\" created.", ct);
        }
        else await ReplyAsync(550, "Cannot create directory.", ct);
    }

    private async Task RmdAsync(string arg, CancellationToken ct)
    {
        if (await DenyIfReadOnlyAsync(ct)) return;
        if (Resolve(arg) is { } p && Fs.Stat(p) is { IsFolder: true } && !IsRoot(p))
        {
            try { Fs.DeleteFolder(p, recursive: false); Record("RMD", arg); await ReplyAsync(250, "Directory removed.", ct); }
            catch (IOException) { await ReplyAsync(550, "Directory not empty.", ct); }
        }
        else await ReplyAsync(550, "No such directory.", ct);
    }

    /// <summary>The user's own path for <paramref name="arg"/> (never the real folder on this PC).</summary>
    private string Virtual(string arg) => _vfs!.TryResolve(arg, out _, out var virt) ? virt : "?";

    /// <summary>Records a completed change in the write log, if the owner keeps one.</summary>
    private void Record(string verb, string arg) => _server.Options.WriteLog?.Record(_user!.Name, _remote.Address, verb, Virtual(arg));

    /// <summary>The user's root folder itself: never removed or renamed over FTP.</summary>
    private bool IsRoot(string physical) => _vfs!.IsRoot(physical);

    private async Task RnfrAsync(string arg, CancellationToken ct)
    {
        if (await DenyIfReadOnlyAsync(ct)) return;
        if (Resolve(arg) is { } p && Fs.Stat(p) != null && !IsRoot(p))
        {
            _renameFrom = p;
            _renameFromVirtual = Virtual(arg);
            await ReplyAsync(350, "Ready for RNTO.", ct);
        }
        else await ReplyAsync(550, "No such file or directory.", ct);
    }

    private async Task RntoAsync(string arg, CancellationToken ct)
    {
        if (await DenyIfReadOnlyAsync(ct)) return;
        var from = _renameFrom;
        _renameFrom = null;
        if (from == null) { await ReplyAsync(503, "Send RNFR first.", ct); return; }
        if (Resolve(arg) is not { } to || Fs.Stat(to) != null) { await ReplyAsync(553, "Target name not allowed or exists.", ct); return; }
        Fs.Move(from, to, overwrite: false);
        _server.Wrote(to, FileWriteStage.Completed);
        _server.Options.WriteLog?.Record(_user!.Name, _remote.Address, "RNTO", _renameFromVirtual ?? "?", Virtual(arg));
        await ReplyAsync(250, "Renamed.", ct);
    }

    // ---------------------------------------------------------------- data channel

    private async Task PasvAsync(bool extended, CancellationToken ct)
    {
        ClosePassive();
        _activeEndpoint = null;
        var bindAddress = _local.Address;
        // Some ports in the range may be reserved by Windows (Hyper-V/WSL exclusions) or used by other
        // programs: try every free port once, then give the unbindable ones back for next time.
        var unbindable = new List<int>();
        while (_server.PassivePorts.TryRent(out var port))
        {
            try
            {
                var listener = new TcpListener(bindAddress, port);
                listener.Start(1);
                _pasvListener = listener;
                _pasvPort = port;
                break;
            }
            catch (SocketException)
            {
                unbindable.Add(port);
            }
        }
        foreach (var port in unbindable) _server.PassivePorts.Return(port);
        if (_pasvListener == null) { await ReplyAsync(425, "No passive port available.", ct); return; }

        if (extended) { await ReplyAsync(229, $"Entering Extended Passive Mode (|||{_pasvPort}|)", ct); return; }
        if (bindAddress.AddressFamily != AddressFamily.InterNetwork) { ClosePassive(); await ReplyAsync(522, "Use EPSV for IPv6.", ct); return; }
        // Behind router port-forwarding the PC only knows its LAN address; announce the public one to outsiders.
        var advertised = _server.Options.PassiveAddress is { } pub && !_server.IsTrusted(_local.Address, _remote.Address) ? pub : bindAddress;
        var b = advertised.GetAddressBytes();
        await ReplyAsync(227, $"Entering Passive Mode ({b[0]},{b[1]},{b[2]},{b[3]},{_pasvPort >> 8},{_pasvPort & 0xFF})", ct);
    }

    private async Task PortAsync(string arg, CancellationToken ct)
    {
        var parts = arg.Split(',');
        if (parts.Length != 6 || !parts.All(p => byte.TryParse(p.Trim(), out _))) { await ReplyAsync(501, "Bad PORT.", ct); return; }
        var n = parts.Select(p => byte.Parse(p.Trim(), CultureInfo.InvariantCulture)).ToArray();
        await SetActiveAsync(new IPEndPoint(new IPAddress(n[..4]), (n[4] << 8) | n[5]), ct);
    }

    private async Task EprtAsync(string arg, CancellationToken ct)
    {
        // |proto|address|port|
        var parts = arg.Length > 1 ? arg.Split(arg[0]) : [];
        if (parts.Length < 4 || !IPAddress.TryParse(parts[2], out var ip) || !int.TryParse(parts[3], out var port) || port is <= 0 or > 65535)
        { await ReplyAsync(501, "Bad EPRT.", ct); return; }
        await SetActiveAsync(new IPEndPoint(ip, port), ct);
    }

    private async Task SetActiveAsync(IPEndPoint ep, CancellationToken ct)
    {
        // Only allow data connections back to the same client (prevents FTP bounce attacks).
        if (!Unmap(ep).Address.Equals(_remote.Address) || ep.Port < 1024) { await ReplyAsync(504, "Active mode only to your own address.", ct); return; }
        ClosePassive();
        _activeEndpoint = ep;
        await ReplyAsync(200, "PORT OK.", ct);
    }

    private void ClosePassive()
    {
        if (_pasvListener == null) return;
        try { _pasvListener.Stop(); } catch { /* ignore */ }
        _pasvListener = null;
        _server.PassivePorts.Return(_pasvPort);
        _pasvPort = 0;
    }

    /// <summary>Whether a data connection may be opened now; replies 425 (no PASV/PORT) or 521 (clear data from outside
    /// the LAN) when not. Checked before a file is opened, so a refused upload leaves the file as it was.</summary>
    private async Task<bool> DataAllowedAsync(CancellationToken ct)
    {
        if (_pasvListener == null && _activeEndpoint == null) { await ReplyAsync(425, "Use PASV or PORT first.", ct); return false; }
        if (!_protectData && _server.Options.RequireTlsForNonLan && !_server.IsTrusted(_local.Address, _remote.Address))
        {
            // Outside the LAN file data needs TLS too, not just the commands (RFC 4217: 521).
            ClosePassive();
            _activeEndpoint = null;
            await ReplyAsync(521, "Data connections from outside the local network must be protected: send PROT P.", ct);
            return false;
        }
        return true;
    }

    /// <summary>Sends 150, opens the data connection (with TLS if PROT P), or returns null after replying 425.</summary>
    private async Task<Stream?> OpenDataAsync(string what, CancellationToken ct)
    {
        if (!await DataAllowedAsync(ct)) return null;
        await ReplyAsync(150, $"Opening data connection for {what}.", ct);
        TcpClient? data = null;
        try
        {
            if (_pasvListener != null)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(DataAcceptTimeout);
                data = await _pasvListener.AcceptTcpClientAsync(timeout.Token);
                ClosePassive();
                if (!Unmap((IPEndPoint)data.Client.RemoteEndPoint!).Address.Equals(_remote.Address))
                    throw new IOException("Data connection from a different address.");
            }
            else
            {
                data = new TcpClient();
                await data.ConnectAsync(_activeEndpoint!, ct);
                _activeEndpoint = null;
            }

            data.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            Stream stream = data.GetStream();
            if (_protectData)
            {
                var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                using var handshake = CancellationTokenSource.CreateLinkedTokenSource(ct);
                handshake.CancelAfter(_server.Options.DataTimeout);
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _server.Certificate,
                    EnabledSslProtocols = Protocols,
                }, handshake.Token);
                stream = ssl;
            }
            return new OwnedStream(stream, data);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or AuthenticationException)
        {
            data?.Dispose();
            ClosePassive();
            if (ct.IsCancellationRequested) throw;
            await ReplyAsync(425, "Cannot open data connection.", ct);
            return null;
        }
    }

    private static async Task CloseDataAsync(Stream data)
    {
        try
        {
            if (data is OwnedStream { Inner: SslStream ssl }) await ssl.ShutdownAsync();
        }
        catch { /* peer may already be gone */ }
        await data.DisposeAsync();
    }

    private enum ListKind { Unix, Names, Mlsd }

    private async Task ListAsync(string arg, ListKind kind, CancellationToken ct)
    {
        // Ignore ls-style flags such as "-la" that many clients send.
        var path = string.Join(' ', arg.Split(' ', StringSplitOptions.RemoveEmptyEntries).SkipWhile(a => a.StartsWith('-')));
        if (path.Length == 0) path = ".";
        var p = Resolve(path);
        IEnumerable<FsEntry> entries;
        var target = p == null ? null : Fs.Stat(p);
        if (target is { IsFolder: true }) entries = Fs.List(target.Path);
        else if (target != null && kind != ListKind.Mlsd) entries = [target];
        else { await ReplyAsync(550, "No such directory.", ct); return; }

        var data = await OpenDataAsync("directory listing", ct);
        if (data == null) return;
        try
        {
            var sb = new StringBuilder();
            foreach (var e in entries)
            {
                if (e.IsProtected) continue;
                sb.Append(kind switch
                {
                    ListKind.Unix => ListFormatter.UnixLine(e, DateTimeOffset.UtcNow),
                    ListKind.Mlsd => ListFormatter.MlsdLine(e),
                    _ => e.Name,
                }).Append("\r\n");
            }
            await data.WriteAsync(Utf8.GetBytes(sb.ToString()), ct);
        }
        catch (IOException)
        {
            await CloseDataAsync(data);
            await ReplyAsync(426, "Connection closed; transfer aborted.", ct);
            return;
        }
        await CloseDataAsync(data);
        await ReplyAsync(226, "Transfer complete.", ct);
    }

    private async Task RetrAsync(string arg, CancellationToken ct)
    {
        var offset = TakeRestOffset();
        if (StatFile(arg) is not { } f) { await ReplyAsync(550, "No such file.", ct); return; }
        if (offset > f.Size) { await ReplyAsync(554, "Restart offset beyond end of file.", ct); return; }
        Stream file;
        try { file = Fs.OpenRead(f.Path, offset); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await ReplyAsync(550, "Cannot open file.", ct); return; }

        bool ok;
        long bytes;
        await using (file)
        {
            var data = await OpenDataAsync(arg, ct);
            if (data == null) return;
            (ok, bytes) = await TransferAsync($"⬇ {arg}", file, data, ct);
        }
        ReportTransfer(arg, upload: false, bytes, ok);
        await ReplyTransferResultAsync(ok, ct); // only after the file handle is closed
    }

    private async Task StoreAsync(string arg, bool append, CancellationToken ct)
    {
        var offset = TakeRestOffset();
        if (await DenyIfReadOnlyAsync(ct)) return;
        if (!_vfs!.TryResolve(arg, out var p, out _) || Fs.Stat(p) is { IsFolder: true } || Fs.Parent(p) is not { } parent
            || Fs.Stat(parent) is not { IsFolder: true })
        { await ReplyAsync(553, "File name not allowed.", ct); return; }
        var existing = Fs.Stat(p)?.Size ?? 0;
        if (!append && offset > existing) { await ReplyAsync(554, "Restart offset beyond end of file.", ct); return; }
        if (!await DataAllowedAsync(ct)) return;

        // The data connection first, the file after: a connection that never comes (timeout, refused intruder)
        // leaves an existing file untouched and creates no new one.
        var data = await OpenDataAsync(arg, ct);
        if (data == null) return;
        Stream file;
        // Append adds to the end; otherwise keep the first `offset` bytes (resume) or truncate (offset 0).
        try { file = append ? Fs.OpenWrite(p, FsWriteMode.Append) : Fs.OpenWriteAt(p, offset); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await data.DisposeAsync();
            await ReplyAsync(550, "Cannot open file for writing.", ct);
            return;
        }

        _server.Wrote(p, FileWriteStage.Started);
        var ok = false;
        long bytes = 0;
        try
        {
            await using (file)
                (ok, bytes) = await TransferAsync($"⬆ {arg}", data, file, ct);
        }
        finally
        {
            _server.Wrote(p, ok ? FileWriteStage.Completed : FileWriteStage.Incomplete);
        }
        Record(ok ? (append ? "APPE" : "STOR") : (append ? "APPE (incomplete)" : "STOR (incomplete)"), arg);
        ReportTransfer(arg, upload: true, bytes, ok);
        await ReplyTransferResultAsync(ok, ct); // only after the file handle is closed
    }

    /// <summary>Copies between file and data connection and closes the data connection. Caller replies.
    /// Returns whether it finished and how many bytes actually moved (for the Logbook's transfer report).</summary>
    private async Task<(bool Ok, long Bytes)> TransferAsync(string label, Stream from, Stream to, CancellationToken ct)
    {
        var dataStream = from is OwnedStream ? from : to;
        _currentTransfer = label;
        _server.Changed(this);
        var ok = true;
        long bytes = 0;
        var buffer = new byte[BufferSize];
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            // Each read/write must make progress within DataTimeout, or the peer is gone (dropped Wi-Fi):
            // abort so the file handle is released and the client can resume on a new connection.
            while (true)
            {
                stall.CancelAfter(_server.Options.DataTimeout);
                var n = await from.ReadAsync(buffer, stall.Token);
                if (n == 0) break;
                stall.CancelAfter(_server.Options.DataTimeout);
                await to.WriteAsync(buffer.AsMemory(0, n), stall.Token);
                bytes += n;
            }
            await to.FlushAsync(ct);
        }
        catch (Exception e) when (e is IOException or AuthenticationException
                                      || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            if (e is OperationCanceledException) _server.Log($"{_user!.Name}: {label} stalled, aborted");
            ok = false;
        }
        await CloseDataAsync(dataStream);
        _currentTransfer = null;
        if (ok) _server.Log($"{_user!.Name}: {label} done");
        _server.Changed(this);
        return (ok, bytes);
    }

    /// <summary>Tells the Logbook a file moved: the client's own path, its size and whether it finished.</summary>
    private void ReportTransfer(string arg, bool upload, long bytes, bool ok) =>
        _server.Reported(new FtpTransferReport(_user?.Name ?? "?", _remote.Address, Virtual(arg), upload, bytes, ok));

    private Task ReplyTransferResultAsync(bool ok, CancellationToken ct) => ok
        ? ReplyAsync(226, "Transfer complete.", ct)
        : ReplyAsync(426, "Connection closed; transfer aborted.", ct);

    private long TakeRestOffset()
    {
        var o = _restOffset;
        _restOffset = 0;
        return o;
    }

    private string? Resolve(string arg) => _vfs!.TryResolve(arg, out var p, out _) ? p : null;

    // ---------------------------------------------------------------- control I/O

    private Task ReplyAsync(int code, string text, CancellationToken ct) =>
        WriteRawAsync($"{code} {text}", ct);

    private async Task WriteRawAsync(string text, CancellationToken ct)
    {
        var bytes = Utf8.GetBytes(text + "\r\n");
        await _stream.WriteAsync(bytes, ct);
        await _stream.FlushAsync(ct);
    }

    private readonly byte[] _one = new byte[1];

    private async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        var buffer = new List<byte>(128);
        var overflow = false;
        while (true)
        {
            int n;
            try { n = await _stream.ReadAsync(_one, ct); }
            catch (IOException) { return null; }
            catch (ObjectDisposedException) { return null; }
            if (n == 0) return null;
            var b = _one[0];
            if (b == '\n')
            {
                if (overflow) throw new LineTooLongException();
                if (buffer.Count > 0 && buffer[^1] == '\r') buffer.RemoveAt(buffer.Count - 1);
                return Utf8.GetString(buffer.ToArray());
            }
            if (buffer.Count >= MaxLine) { overflow = true; continue; }
            buffer.Add(b);
        }
    }

    private static IPEndPoint Unmap(IPEndPoint ep) =>
        ep.Address.IsIPv4MappedToIPv6 ? new IPEndPoint(ep.Address.MapToIPv4(), ep.Port) : ep;

    private sealed class LineTooLongException : Exception;

    /// <summary>Data stream that also disposes its TcpClient.</summary>
    private sealed class OwnedStream(Stream inner, TcpClient client) : Stream
    {
        public Stream Inner => inner;
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => inner.ReadAsync(buffer, ct);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => inner.WriteAsync(buffer, ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) { inner.Dispose(); client.Dispose(); }
            base.Dispose(disposing);
        }
        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            client.Dispose();
            await base.DisposeAsync();
        }
    }
}

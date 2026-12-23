using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Screen.Auth;

namespace Ferry.Screen.Pairing;

public sealed class PairingHostOptions
{
    public const int DefaultPort = 2123;
    public required string Name { get; set; }
    public SiteKind Kind { get; set; } = SiteKind.PC;
    /// <summary>For the QR code: home addresses first, then Tailscale.</summary>
    public required IReadOnlyList<IPAddress> Addresses { get; set; }
    /// <summary>A free port is used when this one is taken.</summary>
    public int Port { get; set; } = DefaultPort;
    public IPAddress BindAddress { get; set; } = IPAddress.Any;
    public NetworkTrust Trust { get; set; } = NetworkTrust.Default;
    public TimeSpan StepTimeout { get; set; } = TimeSpan.FromSeconds(10);
    /// <summary>For reading the number off one screen and typing it on the other.</summary>
    public TimeSpan NumberTimeout { get; set; } = TimeSpan.FromMinutes(2);
    public TimeSpan ApprovalTimeout { get; set; } = TimeSpan.FromSeconds(60);
}

/// <summary>
/// The pairing port. It exists only between <see cref="StartAsync"/> and the first of: a success, three failures,
/// <see cref="Lifetime"/>, <see cref="StopAsync"/>. One device at a time; trusted networks only.
/// </summary>
public sealed class PairingHost(PairingHostOptions options, X509Certificate2 certificate, IDeviceSigner key, IPairingDesk desk, TimeProvider? time = null)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    public const int MaxFailures = 3;
    private const int MaxPending = 8;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly string _fingerprint = ChannelBinding.HostFingerprint(certificate);
    private readonly Lock _gate = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _life;
    private ITimer? _expiry;
    private CancellationTokenSource? _current;
    private Task _exchange = Task.CompletedTask;
    private int _pending, _failures;
    private bool _dropped;

    /// <summary>A device without the QR code asks to pair: its owner must type this number there.</summary>
    public event Action<PairingPeer, string>? NumberShown;
    /// <summary>One device's attempt ended (null = before it proved who it is). Any thread.</summary>
    public event Action<PairingPeer?, PairingEnd>? AttemptEnded;
    /// <summary>The port closed by itself: paired, too many failures, or time is up. Any thread.</summary>
    public event Action<PairingEnd>? Closed;

    public PairingInvite? Invite { get; private set; }
    /// <summary>0 when closed.</summary>
    public int Port { get; private set; }
    public DateTimeOffset? ExpiresAt { get; private set; }

    public Task StartAsync()
    {
        lock (_gate)
        {
            if (_listener != null) return Task.CompletedTask;
            var listener = Listen();
            _listener = listener;
            _life = new CancellationTokenSource();
            _failures = 0;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Invite = new PairingInvite(options.Name, options.Addresses, Port, _fingerprint, PairingInvite.NewToken());
            ExpiresAt = _time.GetUtcNow() + Lifetime;
            _expiry = _time.CreateTimer(_ => Close(PairingEnd.Expired), null, Lifetime, Timeout.InfiniteTimeSpan);
            _ = AcceptAsync(listener, _life.Token);
        }
        return Task.CompletedTask;
    }

    private TcpListener Listen()
    {
        try
        {
            var wanted = new TcpListener(options.BindAddress, options.Port);
            wanted.Start();
            return wanted;
        }
        catch (SocketException) when (options.Port != 0)
        {
            var free = new TcpListener(options.BindAddress, 0);
            free.Start();
            return free;
        }
    }

    /// <summary>The panel was closed. Returns once a running attempt has been undone.</summary>
    public Task StopAsync()
    {
        Shut();
        lock (_gate) return _exchange;
    }

    /// <summary>"Not this one": ends the running attempt; the panel stays open.</summary>
    public void DropCurrent()
    {
        lock (_gate)
        {
            _dropped = true;
            _current?.Cancel();
        }
    }

    private void Close(PairingEnd why)
    {
        if (Shut()) Closed?.Invoke(why);
    }

    private bool Shut()
    {
        CancellationTokenSource? life;
        lock (_gate)
        {
            if (_listener == null) return false;
            _listener.Stop();
            _listener = null;
            _expiry?.Dispose();
            life = _life;
            Invite = null;
            Port = 0;
            ExpiresAt = null;
        }
        life?.Cancel();
        return true;
    }

    private async Task AcceptAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or InvalidOperationException) { return; }
            catch (SocketException) { if (ct.IsCancellationRequested) return; continue; }
            _ = Task.Run(() => HandleAsync(client, ct), CancellationToken.None);
        }
    }

    private bool IsTrusted(TcpClient client, out IPAddress remote)
    {
        remote = IPAddress.None;
        try
        {
            if (client.Client.LocalEndPoint is not IPEndPoint l || client.Client.RemoteEndPoint is not IPEndPoint r) return false;
            remote = NetworkClassifier.Normalize(r.Address);
            return options.Trust.IsTrusted(l.Address, r.Address);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { return false; }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        var pending = false;
        void LeavePending() { if (pending) { pending = false; Interlocked.Decrement(ref _pending); } }
        try
        {
            var trusted = IsTrusted(client, out var address);
            if (trusted) pending = true;
            if (!trusted || Interlocked.Increment(ref _pending) > MaxPending)
            {
                client.Client.LingerState = new LingerOption(true, 0);
                return;
            }
            await using var ssl = new SslStream(client.GetStream(), false);
            PairHello hello;
            using (var hs = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                hs.CancelAfter(options.StepTimeout);
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = certificate,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                }, hs.Token);
                hello = await PairingCodec.ReadAsync<PairHello>(ssl, hs.Token);
            }
            if (hello.Version != PairingInvite.Version) { await TryEndAsync(ssl, PairingEnd.OtherVersion); return; }

            // One device at a time holds the panel.
            CancellationTokenSource mine;
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                mine = _current == null && _listener != null ? CancellationTokenSource.CreateLinkedTokenSource(ct) : null!;
                if (mine != null)
                {
                    _current = mine;
                    _dropped = false;
                    _exchange = finished.Task;
                }
            }
            if (mine == null) { await TryEndAsync(ssl, PairingEnd.Busy); return; }
            LeavePending();
            PairingPeer? peer = null;
            PairingEnd end;
            try { (peer, end) = await ExchangeAsync(ssl, hello, address, p => peer = p, mine.Token); }
            finally
            {
                lock (_gate) _current = null;
                mine.Dispose();
                finished.SetResult();
            }
            AttemptEnded?.Invoke(peer, end);
            if (end == PairingEnd.Paired) Close(PairingEnd.Paired);
            else if (end is PairingEnd.WrongCode or PairingEnd.Denied or PairingEnd.Failed && Interlocked.Increment(ref _failures) >= MaxFailures) Close(end);
        }
        catch (Exception e) when (e is PairingException or IOException or AuthenticationException or OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // A port scan, plain bytes, or someone who left before saying hello.
        }
        finally { LeavePending(); }
    }

    private async Task<(PairingPeer? Peer, PairingEnd End)> ExchangeAsync(SslStream ssl, PairHello hello, IPAddress address, Action<PairingPeer> known, CancellationToken ct)
    {
        PairingPeer? peer = null;
        var granted = false;
        try
        {
            if (hello.PublicKey.AsSpan().SequenceEqual(key.PublicKey)) throw new PairingException(PairingEnd.Failed, "That is this device.");
            var nonce = RandomNumberGenerator.GetBytes(PairingCrypto.NonceBytes);
            await Send(new PairChallenge(options.Name, options.Kind, key.PublicKey, nonce));
            var proof = await Read<PairProof>(options.StepTimeout);
            byte[] Transcript(string role) => PairingCrypto.Transcript(role, key.PublicKey, hello.PublicKey, proof.Nonce, nonce);
            if (proof.Nonce.Length != PairingCrypto.NonceBytes || !PairingCrypto.Opens(hello.Commitment, hello.PublicKey, proof.Nonce)
                || !DeviceIdentity.Verify(hello.PublicKey, Transcript(PairingCrypto.JoinerRole), _fingerprint, proof.Signature))
                throw new PairingException(PairingEnd.Failed, "The other device did not prove its key.");
            peer = new PairingPeer(DeviceId.Of(hello.PublicKey), DeviceName.Clean(hello.Name), hello.Kind, hello.PublicKey, address);
            known(peer);
            if (proof.Token != null && (Invite is not { } invite || !CryptographicOperations.FixedTimeEquals(invite.Token, proof.Token)))
                throw new PairingException(PairingEnd.WrongCode, "Wrong token.");
            if (proof.Token != null) peer = peer with { ScannedCode = true };
            await Send(new PairHostProof(key.Sign(Transcript(PairingCrypto.HostRole), _fingerprint)));
            if (proof.Token == null) NumberShown?.Invoke(peer, PairingCrypto.Number(_fingerprint, key.PublicKey, hello.PublicKey, proof.Nonce, nonce));
            await Read<PairConfirm>(options.NumberTimeout);

            if (!await ApproveAsync(peer, ct)) throw new PairingException(PairingEnd.Denied, "Not allowed.");
            ct.ThrowIfCancellationRequested();
            granted = true;
            await Send(new PairGrantMessage(await desk.GrantAsync(peer, ct)));
            var theirs = await Read<PairGrantMessage>(options.StepTimeout);
            await desk.SaveAsync(peer, theirs.Grant);
            await Send(new PairDone());
            granted = false;
            return (peer, PairingEnd.Paired);
        }
        catch (Exception e)
        {
            var end = e is PairingException p ? p.Reason
                : ct.IsCancellationRequested ? _dropped ? PairingEnd.Denied : PairingEnd.Cancelled
                : e is OperationCanceledException ? PairingEnd.NoAnswer : PairingEnd.Failed;
            if (granted) await desk.WithdrawAsync(peer!);
            await TryEndAsync(ssl, end);
            return (peer, end);
        }

        Task Send(PairMessage m) => PairingCodec.WriteAsync(ssl, m, ct);

        async Task<T> Read<T>(TimeSpan limit) where T : PairMessage
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(limit);
            return await PairingCodec.ReadAsync<T>(ssl, cts.Token);
        }
    }

    private async Task<bool> ApproveAsync(PairingPeer peer, CancellationToken ct)
    {
        using var ask = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ask.CancelAfter(options.ApprovalTimeout);
        try { return await desk.ApproveAsync(peer, ask.Token).WaitAsync(ask.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    /// <summary>Tells the other side why, if it is still there.</summary>
    internal static async Task TryEndAsync(Stream stream, PairingEnd reason)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await PairingCodec.WriteAsync(stream, new PairEnd(reason), limit.Token);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException or SocketException) { }
    }
}

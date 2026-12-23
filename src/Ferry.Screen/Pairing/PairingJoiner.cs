using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Screen.Auth;

namespace Ferry.Screen.Pairing;

/// <summary>The device that scans the code or types the number. Every failure is a <see cref="PairingException"/> and
/// leaves nothing behind.</summary>
public sealed class PairingJoiner(string name, SiteKind kind, IDeviceSigner key, IPairingDesk desk)
{
    public const int NumberTries = 3;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(10);
    /// <summary>The host's owner is deciding (the host itself gives up earlier).</summary>
    private static readonly TimeSpan ApprovalTimeout = TimeSpan.FromSeconds(75);

    /// <summary>Pairs with the PC whose QR code was read. The desk is asked before anything is agreed.</summary>
    public Task<PairingPeer> JoinByInviteAsync(PairingInvite invite, CancellationToken ct) =>
        JoinAsync(invite.Addresses, invite.Port, invite.Fingerprint, invite.Token, desk.ApproveAsync, ct);

    /// <summary>Pairs with a PC that has its panel open. <paramref name="askNumber"/> gives what the owner typed from the
    /// other screen (null = backed out) and is asked again after a slip.</summary>
    public Task<PairingPeer> JoinByNumberAsync(IPAddress address, int port, Func<PairingPeer, CancellationToken, Task<string?>> askNumber, CancellationToken ct) =>
        JoinAsync([address], port, null, null, askNumber, ct);

    private async Task<PairingPeer> JoinAsync(IReadOnlyList<IPAddress> addresses, int port, string? pin, byte[]? token, Delegate agree, CancellationToken ct)
    {
        try
        {
            using var link = await ConnectAsync(addresses, port, pin, ct);
            return await ExchangeAsync(link, token, agree, ct);
        }
        catch (Exception e) when (e is IOException or SocketException or AuthenticationException or CryptographicException
                                       or UnauthorizedAccessException or ArgumentException or InvalidOperationException) // also: this device could not save its side
        {
            throw new PairingException(PairingEnd.Failed, "The pairing did not finish.", e);
        }
        catch (OperationCanceledException e)
        {
            throw new PairingException(ct.IsCancellationRequested ? PairingEnd.Cancelled : PairingEnd.NoAnswer, "The other device did not answer.", e);
        }
    }

    private async Task<PairingPeer> ExchangeAsync(Link link, byte[]? token, Delegate agree, CancellationToken ct)
    {
        var ssl = link.Ssl;
        var nonce = RandomNumberGenerator.GetBytes(PairingCrypto.NonceBytes);
        PairingPeer? peer = null;
        var granted = false;
        try
        {
            await Send(new PairHello(PairingInvite.Version, name, kind, key.PublicKey, PairingCrypto.Commit(key.PublicKey, nonce)));
            var challenge = await Read<PairChallenge>(StepTimeout);
            if (challenge.Nonce.Length != PairingCrypto.NonceBytes || challenge.PublicKey.AsSpan().SequenceEqual(key.PublicKey))
                throw new PairingException(PairingEnd.Failed, "Bad challenge.");
            byte[] Transcript(string role) => PairingCrypto.Transcript(role, challenge.PublicKey, key.PublicKey, nonce, challenge.Nonce);
            await Send(new PairProof(nonce, key.Sign(Transcript(PairingCrypto.JoinerRole), link.Fingerprint), token));
            var proof = await Read<PairHostProof>(StepTimeout);
            if (!DeviceIdentity.Verify(challenge.PublicKey, Transcript(PairingCrypto.HostRole), link.Fingerprint, proof.Signature))
                throw new PairingException(PairingEnd.Failed, "The other device did not prove its key.");
            peer = new PairingPeer(DeviceId.Of(challenge.PublicKey), DeviceName.Clean(challenge.Name), challenge.Kind, challenge.PublicKey, link.Address);

            if (agree is Func<PairingPeer, CancellationToken, Task<bool>> approve)
            {
                if (!await approve(peer, ct)) throw new PairingException(PairingEnd.Cancelled, "Not paired.");
            }
            else
            {
                var number = PairingCrypto.Number(link.Fingerprint, challenge.PublicKey, key.PublicKey, nonce, challenge.Nonce);
                await CheckNumberAsync(number, (Func<PairingPeer, CancellationToken, Task<string?>>)agree, peer, ct);
            }
            await Send(new PairConfirm());
            var theirs = await Read<PairGrantMessage>(ApprovalTimeout);
            granted = true;
            var mine = await desk.GrantAsync(peer, ct);
            await Send(new PairGrantMessage(mine));
            await Read<PairDone>(StepTimeout);
            // The certificate this connection was made with, whatever the message claims.
            await desk.SaveAsync(peer, theirs.Grant with { Fingerprint = link.Fingerprint });
            granted = false;
            return peer;
        }
        catch (Exception e)
        {
            var reason = e is PairingException p ? p.Reason : ct.IsCancellationRequested ? PairingEnd.Cancelled : PairingEnd.Failed;
            await PairingHost.TryEndAsync(ssl, reason);
            if (granted) await desk.WithdrawAsync(peer!);
            throw;
        }

        Task Send(PairMessage m) => PairingCodec.WriteAsync(ssl, m, ct);

        async Task<T> Read<T>(TimeSpan limit) where T : PairMessage
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(limit);
            return await PairingCodec.ReadAsync<T>(ssl, cts.Token);
        }
    }

    private static async Task CheckNumberAsync(string number, Func<PairingPeer, CancellationToken, Task<string?>> ask, PairingPeer peer, CancellationToken ct)
    {
        for (var i = 0; i < NumberTries; i++)
        {
            if (await ask(peer, ct) is not { } typed) throw new PairingException(PairingEnd.Cancelled, "Not paired.");
            if (string.Concat(typed.Where(c => !char.IsWhiteSpace(c))) == number) return;
        }
        throw new PairingException(PairingEnd.WrongCode, "The numbers are not the same.");
    }

    private sealed record Link(TcpClient Tcp, SslStream Ssl, string Fingerprint, IPAddress Address) : IDisposable
    {
        public void Dispose() { Ssl.Dispose(); Tcp.Dispose(); }
    }

    private static async Task<Link> ConnectAsync(IReadOnlyList<IPAddress> addresses, int port, string? pin, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ConnectTimeout);
        try
        {
            return await Race.FirstAsync<Link>([.. addresses.Select(a => (Func<CancellationToken, Task<Link>>)(t => DialAsync(a, port, pin, t)))], limit.Token);
        }
        catch (Exception e) when (e is AggregateException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new PairingException(PairingEnd.NoAnswer, "The other device did not answer.", e);
        }
    }

    private static async Task<Link> DialAsync(IPAddress address, int port, string? pin, CancellationToken ct)
    {
        var tcp = new TcpClient(address.AddressFamily);
        SslStream? ssl = null;
        try
        {
            await tcp.ConnectAsync(address, port, ct);
            string? seen = null;
            ssl = new SslStream(tcp.GetStream(), false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "ferry",
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                {
                    if (cert == null) return false;
                    seen = ChannelBinding.HostFingerprint(cert);
                    return pin == null || string.Equals(seen, pin, StringComparison.OrdinalIgnoreCase);
                },
            }, ct);
            return new Link(tcp, ssl, seen!, address);
        }
        catch
        {
            if (ssl != null) await ssl.DisposeAsync();
            tcp.Dispose();
            throw;
        }
    }
}

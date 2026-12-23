using System.Net;
using Ferry.Core.Sites;

namespace Ferry.Screen.Pairing;

/// <param name="DeviceId">ADR 0001, from the key it proved to hold. Names the record; the display name may repeat.</param>
public sealed record PairingPeer(string DeviceId, string Name, SiteKind Kind, byte[] PublicKey, IPAddress Address)
{
    /// <summary>It showed the one-time token of the QR code, so it saw this screen. Otherwise only its owner can say that
    /// the number was typed there: its name and kind are its own claim.</summary>
    public bool ScannedCode { get; init; }
}

/// <summary>What one device does about a pairing: ask its owner, give access, keep what it was given.</summary>
public interface IPairingDesk
{
    /// <summary>Asks this device's owner. Cancellation counts as no.</summary>
    Task<bool> ApproveAsync(PairingPeer peer, CancellationToken ct);
    /// <summary>Gives the peer the access its owner ticked. Undone by <see cref="WithdrawAsync"/> if the pairing fails.</summary>
    Task<PairingGrant> GrantAsync(PairingPeer peer, CancellationToken ct);
    /// <summary>Keeps what the peer gave.</summary>
    Task SaveAsync(PairingPeer peer, PairingGrant grant);
    /// <summary>The pairing failed after <see cref="GrantAsync"/>, perhaps after <see cref="SaveAsync"/>: back to how it was.</summary>
    Task WithdrawAsync(PairingPeer peer);
}

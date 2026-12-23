using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Ferry.Core.Discovery;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Screen.Auth;
using Ferry.Screen.Pairing;

namespace Ferry.App.Services;

/// <summary>What the owner ticked for the new device.</summary>
/// <param name="Folder">The folder it may use; null = no files.</param>
/// <param name="ScreenPort">Null = it may not see this screen.</param>
public sealed record PairingOffer(string? Folder, int FilesPort, int? ScreenPort);

/// <summary>Turns one pairing into an account, an allowed device and a site, and can take all of it back.
/// One desk per panel or scan.</summary>
public sealed class PairingDesk(UserStore users, AllowedDevices allowed, PairedDevices paired, SiteStore sites, Func<PairingOffer> offer,
    Func<PairingPeer, CancellationToken, Task<bool>> approve, Func<IReadOnlyList<IPAddress>> addresses, Func<string> fingerprint) : IPairingDesk
{
    private sealed record Before(FtpUser? Account, AllowedDevice? Allowed, PairedDevice? Paired);

    private readonly Lock _gate = new();
    private Before? _before;
    private (Site? Site, string? Password)? _siteBefore;

    public Task<bool> ApproveAsync(PairingPeer peer, CancellationToken ct) => approve(peer, ct);

    public Task<PairingGrant> GrantAsync(PairingPeer peer, CancellationToken ct) => Task.Run(() =>
    {
        lock (_gate)
        {
            _siteBefore = null;
            _before = new Before(users.OfDevice(peer.DeviceId), paired.Allowed(peer.DeviceId), paired.Find(peer.DeviceId));
            var given = offer();
            FilesGrant? files = null;
            if (given.Folder is { } folder)
            {
                var name = $"{FerryService.SanitizeLabel(peer.Name)}-{DeviceId.Short(peer.DeviceId).ToLowerInvariant()}";
                var password = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
                users.SetForDevice(peer.DeviceId, name, password, folder);
                files = new FilesGrant(given.FilesPort, name, password);
            }
            else users.PutForDevice(peer.DeviceId, null);

            if (given.ScreenPort != null) allowed.Add(peer.Name, peer.PublicKey);
            else if (_before.Allowed is { } old) allowed.Revoke(old.Id);

            if (files != null || given.ScreenPort != null)
                paired.Put(peer.DeviceId, new PairedDevice(peer.DeviceId, peer.Name, peer.Kind, DateTime.UtcNow));
            else paired.Put(peer.DeviceId, null);
            return new PairingGrant([.. addresses().Select(a => a.ToString())], files, given.ScreenPort is { } p ? new ScreenGrant(p) : null, fingerprint());
        }
    }, ct);

    public Task SaveAsync(PairingPeer peer, PairingGrant grant) => Task.Run(() =>
    {
        var files = grant.Files is { User.Length: > 0, Password.Length: > 0 } f && IsPort(f.Port) ? f : null;
        var screen = grant.Screen is { } s && IsPort(s.Port) ? s : null;
        if (files == null && screen == null || !IsFingerprint(grant.Fingerprint)) return;
        var hosts = Hosts(grant.Addresses, peer.Address);
        lock (_gate)
        {
            var old = sites.Sites.FirstOrDefault(x => x.DeviceId == peer.DeviceId);
            _siteBefore = (old, old != null ? sites.Resolve(old).Password : null);
            var profile = new ConnectionProfile(hosts[0], files?.Port ?? 2121, Protocol.FtpsExplicit, files?.User ?? "", files?.Password);
            var kind = peer.Kind is SiteKind.PC or SiteKind.Phone ? peer.Kind : SiteKind.Other;
            sites.SavePaired(peer.DeviceId, peer.Name, kind, profile, hosts[1..], screen?.Port ?? Site.DefaultScreenPort, grant.Fingerprint!);
        }
    });

    public Task WithdrawAsync(PairingPeer peer) => Task.Run(() =>
    {
        lock (_gate)
        {
            if (_before is { } before)
            {
                users.PutForDevice(peer.DeviceId, before.Account);
                if (before.Allowed != null) allowed.Add(before.Allowed.Name, peer.PublicKey);
                else if (paired.Allowed(peer.DeviceId) is { } now) allowed.Revoke(now.Id);
                paired.Put(peer.DeviceId, before.Paired);
                _before = null;
            }
            if (_siteBefore is var (site, password))
            {
                if (site != null) sites.Restore(site, password);
                else if (sites.Sites.FirstOrDefault(x => x.DeviceId == peer.DeviceId) is { } made) sites.Delete(made.Id);
                _siteBefore = null;
            }
        }
    });

    private static bool IsPort(int port) => port is >= 1 and <= 65535;

    private static bool IsFingerprint(string? f)
    {
        try { return f != null && Convert.FromHexString(f.Replace(":", "")) is { Length: 32 } b && CertificateProvider.FormatFingerprint(b) == f; }
        catch (FormatException) { return false; }
    }

    /// <summary>Home addresses first, then Tailscale. Only addresses a paired device can really have; the one it answered
    /// from is always among them.</summary>
    internal static List<string> Hosts(IEnumerable<string> claimed, IPAddress answered)
    {
        var all = claimed.Select(a => IPAddress.TryParse(a, out var ip) ? ip : null).OfType<IPAddress>().Take(8)
            .Append(NetworkClassifier.Normalize(answered))
            .Where(ip => ip.Equals(answered) || ip.AddressFamily == AddressFamily.InterNetwork && NetworkClassifier.IsLan(ip) && !IPAddress.IsLoopback(ip))
            .Distinct();
        return [.. all.OrderBy(NetworkClassifier.IsTailscale).Select(ip => ip.ToString())];
    }
}

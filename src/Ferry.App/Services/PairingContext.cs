using System.Net;
using System.Security.Cryptography.X509Certificates;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Screen.Auth;
using Ferry.Screen.Pairing;

namespace Ferry.App.Services;

/// <summary>What pairing needs from the running app, the same on the PC and the phone.</summary>
public sealed class PairingContext
{
    public required Func<string> Name { get; init; }
    public SiteKind Kind { get; init; } = SiteKind.PC;
    public required UserStore Users { get; init; }
    public required AllowedDevices Allowed { get; init; }
    public required PairedDevices Paired { get; init; }
    public required SiteStore Sites { get; init; }
    public required Func<IDeviceSigner> Key { get; init; }
    /// <summary>The one certificate of this device's file server, screen and pairing port.</summary>
    public required Func<X509Certificate2> Certificate { get; init; }
    public NetworkTrust? Trust { get; init; }
    public Func<IReadOnlyList<IPAddress>> Addresses { get; init; } = OwnAddresses;
    public LanDiscovery? Discovery { get; init; }
    public IFirewall? Firewall { get; init; }
    public TimeProvider Time { get; init; } = TimeProvider.System;
    /// <summary>Test aid: loopback, port 0.</summary>
    internal Action<PairingHostOptions>? ConfigureHost { get; set; }

    /// <summary>Home addresses first (the usual router ranges before virtual switches), then Tailscale.</summary>
    public static IReadOnlyList<IPAddress> OwnAddresses()
    {
        static int Rank(IPAddress a) => a.GetAddressBytes() switch { [192, 168, ..] => 0, [10, ..] => 1, _ => 2 };
        var home = NetworkInfo.LanAddresses().OrderBy(Rank).Take(3);
        return [.. home, .. NetworkInfo.TailscaleAddress() is { } ts ? [ts] : Array.Empty<IPAddress>()];
    }

    public PairingDesk Desk(Func<PairingOffer> offer, Func<PairingPeer, CancellationToken, Task<bool>> approve) =>
        new(Users, Allowed, Paired, Sites, offer, approve, Addresses, () => CertificateProvider.Fingerprint(Certificate()));

    public PairingHost Host(IPairingDesk desk)
    {
        var options = new PairingHostOptions { Name = Name(), Kind = Kind, Addresses = Addresses() };
        if (Trust != null) options.Trust = Trust;
        ConfigureHost?.Invoke(options);
        return new PairingHost(options, Certificate(), Key(), desk, Time);
    }

    public PairingJoiner Joiner(IPairingDesk desk) => new(Name(), Kind, Key(), desk);

    /// <summary>How the system labels the home network this device is on; null = on none.</summary>
    public NetworkProfile? HomeNetwork()
    {
        var home = Addresses().Where(a => !NetworkClassifier.IsTailscale(a)).ToList();
        if (home.Count == 0) return null;
        var trust = Trust ?? NetworkTrust.Default;
        return home.Exists(a => trust.Classify(a, a) == Ferry.Core.Server.Trust.HomeLan) ? NetworkProfile.Private : NetworkProfile.Public;
    }

    /// <summary>Tests the way to a device that was just paired; null = it gave this one nothing to reach.</summary>
    public async Task<string?> CheckAsync(string deviceId, CancellationToken ct)
    {
        if (Sites.Sites.FirstOrDefault(s => s.DeviceId == deviceId) is not { } site) return null;
        return ReachCheck.Describe(site.Name, await ReachCheck.DeviceAsync(site, Sites.Resolve(site), ct));
    }

    /// <summary>Why a pairing did not happen, for the owner of this device.</summary>
    public static string Describe(PairingEnd end, string? name)
    {
        var other = name ?? "The other device";
        return end switch
        {
            PairingEnd.Denied => $"{other} was not allowed. Nothing was shared.",
            PairingEnd.Busy => $"{other} is busy with another pairing. Try again in a moment.",
            PairingEnd.WrongCode => "The code did not match. Nothing was shared.",
            PairingEnd.Expired => "Time is up. Start again to get a new code.",
            PairingEnd.Cancelled => "The pairing was cancelled. Nothing was shared.",
            PairingEnd.NoAnswer => $"{other} did not answer. Both must be on the same Wi-Fi, or both on Tailscale, and \"Add device\" must be open there.",
            PairingEnd.OtherVersion => "The two devices run different versions of Ferry. Update both, then try again.",
            _ => "The pairing did not finish. Nothing was shared. Try again.",
        };
    }
}

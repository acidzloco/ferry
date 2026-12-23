using System.Net;
using System.Net.Sockets;

using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Screen.Viewer;

namespace Ferry.App.Services;

public enum Reach
{
    Connected,
    /// <summary>The device said no: nothing listens there.</summary>
    Refused,
    NoAnswer,
    /// <summary>Someone else is at that address.</summary>
    WrongDevice,
    /// <summary>It answered, but not this login.</summary>
    LoginRefused,
}

/// <param name="Host">The address that answered, when connected.</param>
public sealed record ReachResult(Reach Files, Reach? Screen, string? Host)
{
    public bool IsOk => Files == Reach.Connected && Screen is null or Reach.Connected;
}

public enum PcFix { None, AllowFirewall, StartFiles, StartScreen }

/// <summary>One line of "can others reach this PC?".</summary>
public sealed record PcFinding(bool Ok, string Text, PcFix Fix = PcFix.None);

/// <summary>Why a device can or cannot be reached. From the other side the only real proof is a connection, so that is
/// what <see cref="DeviceAsync"/> makes; <see cref="ThisPc"/> says what this PC can know about itself.</summary>
public static class ReachCheck
{
    private sealed class AskNobody : ICertificateTrust
    {
        public bool Answered { get; private set; }
        public Task<bool> ConfirmUnknownAsync(string host, string fingerprint) { Answered = true; return Task.FromResult(false); }
    }

    public static async Task<ReachResult> DeviceAsync(Site site, ConnectionProfile login, CancellationToken ct)
    {
        var files = FilesAsync(login, ct);
        var screen = SiteKinds.HasScreen(site.Kind) ? ScreenAsync(site, ct) : null;
        var (reach, host) = await files;
        if (screen == null) return new(reach, null, host);
        var (seen, at) = await screen;
        return new(reach, seen, host ?? at);
    }

    private static async Task<(Reach, string?)> FilesAsync(ConnectionProfile login, CancellationToken ct)
    {
        var nobody = new AskNobody();
        await using var remote = RemoteFactory.Create(login, nobody);
        try
        {
            await remote.ConnectAsync(ct);
            return (Reach.Connected, (remote as FtpRemote)?.Host ?? login.Host);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A server whose certificate the owner has not seen yet is there; the first Connect asks about it.
            return nobody.Answered ? (Reach.Connected, login.Host) : (Read(e), null);
        }
    }

    private static async Task<(Reach, string?)> ScreenAsync(Site site, CancellationToken ct)
    {
        try { return (Reach.Connected, await ScreenProbe.FindAsync(site.Hosts, site.ScreenPort, site.ScreenFingerprint, site.DeviceId != null, ct)); }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { return (Read(e), null); }
    }

    internal static Reach Read(Exception? e)
    {
        for (; e != null; e = e.InnerException)
            switch (e)
            {
                case NotThatDeviceException or FingerprintMismatchException: return Reach.WrongDevice;
                case FluentFTP.Exceptions.FtpAuthenticationException or Renci.SshNet.Common.SshAuthenticationException: return Reach.LoginRefused;
                case SocketException { SocketErrorCode: SocketError.ConnectionRefused }: return Reach.Refused;
            }
        return Reach.NoAnswer;
    }

    /// <summary>What to tell the owner, in one or two sentences.</summary>
    public static string Describe(string name, ReachResult r)
    {
        if (r.IsOk) return $"{name} answers{Way(r.Host)}.";
        if (r.Files == Reach.WrongDevice || r.Screen == Reach.WrongDevice)
            return $"Another device, or a new identity, is at {name}'s address. If Ferry was reinstalled there, pair the two again.";
        if (r.Files == Reach.LoginRefused) return $"{name} answers{Way(r.Host)}, but no longer lets this device in. Pair the two again.";
        if (r.Files == Reach.NoAnswer && r.Screen is null or Reach.NoAnswer)
            return $"{name} does not answer. It is asleep, off, on another network, or its firewall blocks Ferry. Open Ferry there and look at Add device → Network check.";
        if (r.Files == Reach.Connected)
            return r.Screen == Reach.Refused ? $"Files work{Way(r.Host)}. Remote screen is off on {name}."
                : $"Files work{Way(r.Host)}, but the screen does not answer. A firewall on {name} may block it.";
        if (r.Screen == Reach.Connected)
            return r.Files == Reach.Refused ? $"The screen works{Way(r.Host)}. File sharing is off on {name}."
                : $"The screen works{Way(r.Host)}, but files do not answer. A firewall on {name} may block them.";
        return $"{name} is on, but file sharing and Remote screen are off there.";
    }

    private static string Way(string? host) => host == null ? ""
        : IPAddress.TryParse(host, out var ip) && NetworkClassifier.IsTailscale(ip) ? " over Tailscale" : " on this network";

    /// <summary>Can others reach this PC? Problems first; one "OK" line when there are none.</summary>
    /// <param name="network">The label of the home network this PC is on; null = no home network.</param>
    public static IReadOnlyList<PcFinding> ThisPc(bool filesOn, bool screenOn, bool wantsScreen, NetworkProfile? network, bool tailscale, FirewallState firewall)
    {
        var all = new List<PcFinding>();
        if (network == null && !tailscale) all.Add(new(false, "This PC is on no home network or Tailscale."));
        else if (network is NetworkProfile.Public or NetworkProfile.Unknown)
            all.Add(new(false, "Windows treats this network as Public, so Ferry refuses devices on it. If it is your home: Windows Settings → Network → your network → Private."));
        if (firewall == FirewallState.BlocksAll)
            all.Add(new(false, "Windows Firewall blocks all incoming connections, so no rule can let Ferry in. Windows Security → Firewall & network protection → the network marked active → untick \"Blocks all incoming connections\"."));
        else if (firewall == FirewallState.Blocked) all.Add(new(false, "Windows Firewall blocks this Ferry.", PcFix.AllowFirewall));
        else if (firewall == FirewallState.NoRule) all.Add(new(false, "Windows Firewall has not been told to let others reach this Ferry.", PcFix.AllowFirewall));
        if (!filesOn) all.Add(new(false, "File sharing is off.", PcFix.StartFiles));
        if (!screenOn && wantsScreen) all.Add(new(false, "Remote screen is off.", PcFix.StartScreen));
        if (all.Count == 0) all.Add(new(true, firewall == FirewallState.Unknown
            ? "Nothing on this PC stands in the way (the firewall could not be read)." : "Nothing on this PC stands in the way."));
        return all;
    }
}

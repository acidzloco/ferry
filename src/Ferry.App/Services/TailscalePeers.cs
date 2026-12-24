using System.Diagnostics;
using System.Text.Json;
using Ferry.Core.Sites;

namespace Ferry.App.Services;

public sealed record TailscalePeer(string HostName, string DnsName, string Os, bool Online, IReadOnlyList<string> Ips);

/// <summary>
/// Queries the local Tailscale CLI (`tailscale status --json`) on desktop so devices that are online on Tailscale
/// (including phones without an open FTP/Screen port) are recognized as online immediately.
/// </summary>
public sealed class TailscalePeers
{
    private readonly object _gate = new();
    private IReadOnlyList<TailscalePeer> _peers = [];
    private int _refreshing;

    public IReadOnlyList<TailscalePeer> Peers { get { lock (_gate) return _peers; } }

    public event Action? Changed;

    public void RefreshInBackground()
    {
        if (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS()) return;
        if (Interlocked.Exchange(ref _refreshing, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var next = await QueryAsync();
                var changed = false;
                lock (_gate)
                {
                    if (!PeersEqual(_peers, next))
                    {
                        _peers = next;
                        changed = true;
                    }
                }
                if (changed) Changed?.Invoke();
            }
            catch (Exception) { /* tailscale not installed or daemon stopped */ }
            finally { Volatile.Write(ref _refreshing, 0); }
        });
    }

    public bool IsOnline(Site site, bool isPairedOnly)
    {
        var peers = Peers;
        if (peers.Count == 0) return false;
        foreach (var p in peers)
        {
            if (site.Hosts.Any(h => !string.IsNullOrEmpty(h) && p.Ips.Contains(h, StringComparer.OrdinalIgnoreCase)))
                return p.Online;
            if (MatchesName(site.Name, p.HostName) || MatchesName(site.Name, p.DnsName))
                return p.Online;
        }
        if (isPairedOnly && (site.Kind == SiteKind.Phone
            || site.Name.Contains("iP", StringComparison.OrdinalIgnoreCase)
            || site.Name.Contains("iOS", StringComparison.OrdinalIgnoreCase)))
        {
            var siteDigits = ExtractDigits(site.Name);
            var iosPeers = peers.Where(p => string.Equals(p.Os, "iOS", StringComparison.OrdinalIgnoreCase)).ToList();
            if (siteDigits.Length > 0)
            {
                var digitMatch = iosPeers.FirstOrDefault(p => ExtractDigits(p.DnsName.Split('.')[0]) == siteDigits || ExtractDigits(p.HostName) == siteDigits);
                if (digitMatch != null) return digitMatch.Online;
            }
            else if (site.Name.Contains("iPhone", StringComparison.OrdinalIgnoreCase))
            {
                // Generic "iPhone" card: pick an iOS peer not claimed by a numbered model, or the only iOS peer
                var nonNumbered = iosPeers.Where(p => ExtractDigits(p.DnsName.Split('.')[0]) != "11").ToList();
                var target = nonNumbered.Count > 0 ? nonNumbered[0] : iosPeers.FirstOrDefault();
                if (target != null) return target.Online;
            }
        }
        return false;
    }

    private static string ExtractDigits(string s) =>
        new([.. s.Where(char.IsAsciiDigit)]);

    private static bool MatchesName(string siteName, string peerName)
    {
        if (string.IsNullOrWhiteSpace(siteName) || string.IsNullOrWhiteSpace(peerName)) return false;
        var shortDns = peerName.Split('.')[0];
        if (string.Equals(siteName, peerName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(siteName, shortDns, StringComparison.OrdinalIgnoreCase))
            return true;
        var siteDigits = ExtractDigits(siteName);
        var peerDigits = ExtractDigits(shortDns);
        if (siteDigits != peerDigits && (siteDigits.Length > 0 || peerDigits.Length > 0))
            return false;
        return (siteName.Length >= 3 && shortDns.Contains(siteName, StringComparison.OrdinalIgnoreCase))
            || (shortDns.Length >= 3 && siteName.Contains(shortDns, StringComparison.OrdinalIgnoreCase));
    }

    private static bool PeersEqual(IReadOnlyList<TailscalePeer> a, IReadOnlyList<TailscalePeer> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (a[i].HostName != b[i].HostName || a[i].Online != b[i].Online || !a[i].Ips.SequenceEqual(b[i].Ips))
                return false;
        return true;
    }

    private static async Task<IReadOnlyList<TailscalePeer>> QueryAsync()
    {
        var exe = FindTailscaleExe();
        if (exe == null) return [];
        using var proc = Process.Start(new ProcessStartInfo(exe, "status --json")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        if (proc == null) return [];
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2000));
        var json = await proc.StandardOutput.ReadToEndAsync(cts.Token);
        await proc.WaitForExitAsync(cts.Token);
        if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(json)) return [];
        return Parse(json);
    }

    internal static IReadOnlyList<TailscalePeer> Parse(string json)
    {
        var list = new List<TailscalePeer>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Peer", out var peersEl) || peersEl.ValueKind != JsonValueKind.Object)
            return list;
        foreach (var prop in peersEl.EnumerateObject())
        {
            var v = prop.Value;
            var host = v.TryGetProperty("HostName", out var h) ? h.GetString() ?? "" : "";
            var dns = v.TryGetProperty("DNSName", out var d) ? d.GetString() ?? "" : "";
            var os = v.TryGetProperty("OS", out var o) ? o.GetString() ?? "" : "";
            var online = v.TryGetProperty("Online", out var on) && on.GetBoolean();
            var ips = new List<string>();
            if (v.TryGetProperty("TailscaleIPs", out var ipArr) && ipArr.ValueKind == JsonValueKind.Array)
                foreach (var ip in ipArr.EnumerateArray())
                    if (ip.GetString() is { Length: > 0 } s) ips.Add(s);
            list.Add(new TailscalePeer(host, dns, os, online, ips));
        }
        return list;
    }

    private static string? FindTailscaleExe()
    {
        if (OperatingSystem.IsWindows())
        {
            var standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe");
            if (File.Exists(standard)) return standard;
        }
        return "tailscale";
    }
}

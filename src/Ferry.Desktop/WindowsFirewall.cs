using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Ferry.App.Services;
using Microsoft.CSharp.RuntimeBinder;

namespace Ferry.Desktop;

/// <summary>
/// Windows Defender Firewall through its own COM interface. Reading needs no rights. Allowing starts this same Ferry.exe
/// once more with <see cref="AllowSwitch"/> behind Windows' admin prompt; that copy does only <see cref="AllowNow"/> and
/// ends. This is the one place in Ferry that asks for admin rights, and only when the owner presses Allow.
/// </summary>
internal sealed class WindowsFirewall(string program) : IFirewall
{
    public const string AllowSwitch = "--allow-firewall";
    private const string Group = "Ferry";
    private const string Home = "LocalSubnet,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16", Tailscale = "100.64.0.0/10";
    private const int Inbound = 1, Block = 0, Allow = 1, Tcp = 6, Udp = 17, AllProfiles = int.MaxValue;

    public FirewallState Read()
    {
        try
        {
            dynamic policy = Create("HNetCfg.FwPolicy2");
            if (FirewallRules.BlocksAll((int)policy.CurrentProfileTypes, p => (bool)policy.FirewallEnabled[p] && (bool)policy.BlockAllInboundTraffic[p]))
                return FirewallState.BlocksAll;
            if (!(bool)policy.FirewallEnabled[FirewallRules.Private]) return FirewallState.Open;
            var rules = new List<FirewallRule>();
            foreach (var rule in policy.Rules)
                if ((int)rule.Direction == Inbound && (string?)rule.ApplicationName is { Length: > 0 }) rules.Add(Convert(rule));
            return FirewallRules.Judge(rules, program, (int)policy.CurrentProfileTypes);
        }
        catch (Exception e) when (IsFirewallError(e)) { return FirewallState.Unknown; }
    }

    public async Task<bool> AllowAsync()
    {
        try
        {
            using var allowed = Process.Start(new ProcessStartInfo(program, AllowSwitch) { UseShellExecute = true, Verb = "runas" });
            if (allowed == null) return false;
            await allowed.WaitForExitAsync();
            return allowed.ExitCode == 0;
        }
        catch (Win32Exception) { return false; } // "No" at the prompt
    }

    /// <summary>In the admin copy: this program's own blocking rules are switched off (never deleted, never another
    /// program's), and three rules let home networks and Tailscale in. Returns the exit code.</summary>
    public static int AllowNow(string program)
    {
        try
        {
            dynamic policy = Create("HNetCfg.FwPolicy2");
            var mine = new List<dynamic>();
            foreach (var rule in policy.Rules)
            {
                if ((int)rule.Direction != Inbound || (string?)rule.ApplicationName is not { Length: > 0 } app
                    || !string.Equals(Environment.ExpandEnvironmentVariables(app), program, StringComparison.OrdinalIgnoreCase)) continue;
                if ((int)rule.Action == Block) rule.Enabled = false;
                else if ((string?)rule.Grouping == Group) mine.Add(rule);
            }
            Put("Ferry - home network", Tcp, FirewallRules.Domain | FirewallRules.Private, Home, null);
            Put("Ferry - Tailscale", Tcp, AllProfiles, Tailscale, null);
            Put("Ferry - finding devices", Udp, FirewallRules.Domain | FirewallRules.Private, "LocalSubnet", "5353");
            return 0;

            void Put(string name, int protocol, int profiles, string remote, string? port)
            {
                var old = mine.Find(r => (string)r.Name == name);
                dynamic rule = old ?? Create("HNetCfg.FWRule");
                rule.Name = name;
                rule.Grouping = Group;
                rule.Description = "Added by Ferry when its owner pressed Allow.";
                rule.ApplicationName = program;
                rule.Direction = Inbound;
                rule.Protocol = protocol;
                if (port != null) rule.LocalPorts = port;
                rule.Profiles = profiles;
                rule.RemoteAddresses = remote;
                rule.Action = Allow;
                rule.Enabled = true;
                if (old == null) policy.Rules.Add(rule);
            }
        }
        catch (Exception e) when (IsFirewallError(e)) { return 1; }
    }

    private static dynamic Create(string progId) => Activator.CreateInstance(Type.GetTypeFromProgID(progId, throwOnError: true)!)!;

    private static FirewallRule Convert(dynamic rule) => new((string)rule.Name, (string?)rule.ApplicationName, (int)rule.Action == Allow,
        (bool)rule.Enabled, (int)rule.Profiles, (int)rule.Protocol, (int)rule.Protocol is Tcp or Udp ? (string?)rule.LocalPorts : null);

    private static bool IsFirewallError(Exception e) => e is COMException or UnauthorizedAccessException or RuntimeBinderException
        or InvalidCastException or TypeLoadException or ArgumentException or System.Reflection.TargetInvocationException;
}

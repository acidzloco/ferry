namespace Ferry.App.Services;

public enum FirewallState
{
    /// <summary>Could not be read, or this system has none Ferry knows.</summary>
    Unknown,
    Open,
    /// <summary>No rule lets others reach this Ferry.exe (a new folder means a new rule).</summary>
    NoRule,
    /// <summary>A rule blocks this Ferry.exe; that beats any rule that allows it.</summary>
    Blocked,
    /// <summary>Windows is set to block every incoming connection; rules do not count, so Allow cannot help.</summary>
    BlocksAll,
}

/// <summary>The system firewall, as far as reaching this Ferry goes.</summary>
public interface IFirewall
{
    FirewallState Read();
    /// <summary>Asks Windows for admin rights once and lets home networks and Tailscale reach this Ferry. False = the owner
    /// said no, or it did not work.</summary>
    Task<bool> AllowAsync();
}

/// <summary>One inbound rule. Profiles as Windows has them: 1 domain, 2 private, 4 public.</summary>
public sealed record FirewallRule(string Name, string? Program, bool Allows, bool Enabled, int Profiles, int Protocol, string? LocalPorts);

public static class FirewallRules
{
    public const int Domain = 1, Private = 2, Public = 4;
    private const int Tcp = 6, AnyProtocol = 256;

    /// <param name="active">Profiles of the networks connected now.</param>
    public static FirewallState Judge(IEnumerable<FirewallRule> inbound, string program, int active)
    {
        var mine = inbound.Where(r => IsFor(r, program)).ToList();
        if (mine.Exists(r => IsBlock(r, active))) return FirewallState.Blocked;
        return mine.Exists(r => r.Allows && (r.Profiles & Private) != 0 && AllPorts(r)) ? FirewallState.Open : FirewallState.NoRule;
    }

    /// <summary>Every network connected now is set to "block all incoming connections".</summary>
    public static bool BlocksAll(int active, Func<int, bool> profileBlocksAll)
    {
        int[] on = [.. new[] { Domain, Private, Public }.Where(p => (active & p) != 0)];
        return on.Length > 0 && on.All(profileBlocksAll);
    }

    /// <summary>An active TCP rule for exactly this program.</summary>
    public static bool IsFor(FirewallRule r, string program) => r.Enabled && (r.Protocol is Tcp or AnyProtocol) && IsProgram(r, program);

    public static bool IsBlock(FirewallRule r, int active) => !r.Allows && (r.Profiles & (active | Private)) != 0;

    private static bool IsProgram(FirewallRule r, string program) =>
        r.Program is { Length: > 0 } p && string.Equals(Environment.ExpandEnvironmentVariables(p), program, StringComparison.OrdinalIgnoreCase);

    private static bool AllPorts(FirewallRule r) => string.IsNullOrEmpty(r.LocalPorts) || r.LocalPorts == "*";
}

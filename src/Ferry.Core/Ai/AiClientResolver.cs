using System.Security.Cryptography;
using System.Text;

namespace Ferry.Core.Ai;

/// <summary>What Ferry can learn about a running process (null when it can't: gone, or no access).</summary>
public interface IProcessInfo
{
    string? ImagePath(int pid);
    int? ParentId(int pid);
    DateTime? StartTimeUtc(int pid);
    string? CommandLine(int pid);
}

/// <summary>Which program is calling — for display, the remembered-clients list and the log. This is identification,
/// not authentication: anything running as the owner can pose as anything. <see cref="SelfName"/> is what the AI
/// says about itself (shown, never trusted, never part of <see cref="Key"/>).</summary>
public sealed record AiClientIdentity(string Key, string Label, string? ImagePath, string? ScriptPath, string? SelfName, bool Unknown)
{
    public static AiClientIdentity UnknownProgram(string? selfName = null) => new("unknown", "unknown program", null, null, selfName, true);
}

/// <summary>Works out the AI program behind a pipe connection: the pipe client itself, or — when that is Ferry's own
/// ferry-mcp.exe shim — the program that started the shim, skipping shells in between.</summary>
public sealed class AiClientResolver(IProcessInfo processes, string shimPath)
{
    private const int MaxShellSteps = 3;
    private static readonly HashSet<string> Shells = new(StringComparer.OrdinalIgnoreCase) { "cmd.exe", "powershell.exe", "pwsh.exe", "conhost.exe" };
    private static readonly HashSet<string> ScriptHosts = new(StringComparer.OrdinalIgnoreCase)
        { "node.exe", "python.exe", "pythonw.exe", "py.exe", "bun.exe", "deno.exe" };

    public AiClientIdentity Resolve(int pipeClientPid, string? selfName = null)
    {
        var pid = pipeClientPid;
        var image = processes.ImagePath(pid);
        if (image == null) return AiClientIdentity.UnknownProgram(selfName);
        if (SamePath(image, shimPath))
        {
            var steps = 0;
            while (true)
            {
                if (processes.ParentId(pid) is not { } parent || processes.ImagePath(parent) is not { } parentImage)
                    return AiClientIdentity.UnknownProgram(selfName);
                // A parent that started after its child is a reused pid: the real parent is gone.
                if (processes.StartTimeUtc(parent) is not { } ps || processes.StartTimeUtc(pid) is not { } cs || ps > cs)
                    return AiClientIdentity.UnknownProgram(selfName);
                pid = parent;
                image = parentImage;
                if (!Shells.Contains(Path.GetFileName(image))) break;
                if (++steps > MaxShellSteps) return AiClientIdentity.UnknownProgram(selfName);
            }
        }
        string? script = null;
        if (ScriptHosts.Contains(Path.GetFileName(image)) && processes.CommandLine(pid) is { } cmd) script = ScriptOf(cmd);
        var label = Path.GetFileName(image) + (script != null ? $" ({Path.GetFileName(script)})" : "");
        return new AiClientIdentity(KeyOf(image, script), label, image, script, selfName, false);
    }

    private static string KeyOf(string image, string? script)
    {
        var text = Normalize(image) + "|" + (script == null ? "" : Path.IsPathFullyQualified(script) ? Normalize(script) : script.ToUpperInvariant());
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static string Normalize(string path)
    {
        try { return Path.GetFullPath(path).ToUpperInvariant(); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return path.ToUpperInvariant(); }
    }

    private static bool SamePath(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.Ordinal);

    /// <summary>The script a script host runs: the first argument after the program that isn't a flag; "-m pkg" for a
    /// Python module. Windows command-line rules (quotes, backslashes before quotes).</summary>
    public static string? ScriptOf(string commandLine)
    {
        var args = Split(commandLine);
        for (var i = 1; i < args.Count; i++)
        {
            if (args[i] == "-m") return i + 1 < args.Count ? "-m " + args[i + 1] : null;
            if (!args[i].StartsWith('-')) return args[i];
        }
        return null;
    }

    internal static List<string> Split(string s)
    {
        var args = new List<string>();
        var cur = new StringBuilder();
        bool inQuotes = false, any = false;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '\\')
            {
                var n = 0;
                while (i < s.Length && s[i] == '\\') { n++; i++; }
                if (i < s.Length && s[i] == '"')
                {
                    cur.Append('\\', n / 2);
                    if (n % 2 == 1) cur.Append('"');
                    else { inQuotes = !inQuotes; }
                    any = true;
                }
                else { cur.Append('\\', n); i--; any = true; }
                continue;
            }
            if (c == '"') { inQuotes = !inQuotes; any = true; continue; }
            if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (any || cur.Length > 0) { args.Add(cur.ToString()); cur.Clear(); any = false; }
                continue;
            }
            cur.Append(c);
            any = true;
        }
        if (any || cur.Length > 0) args.Add(cur.ToString());
        return args;
    }
}

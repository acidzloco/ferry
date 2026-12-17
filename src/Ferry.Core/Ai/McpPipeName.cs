namespace Ferry.Core.Ai;

/// <summary>The AI helpers pipe for this Windows user and session: "ferry-mcp-&lt;session id&gt;-&lt;user SID&gt;". Shared
/// (as a linked source file) with ferry-mcp.exe, so both ends always agree.</summary>
public static class McpPipeName
{
    public static string For(int sessionId, string userSid) => $"ferry-mcp-{sessionId}-{userSid}";

    public static string Current()
    {
        var session = System.Diagnostics.Process.GetCurrentProcess().SessionId;
        var sid = OperatingSystem.IsWindows()
            ? System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName
            : Environment.UserName;
        return For(session, sid);
    }
}

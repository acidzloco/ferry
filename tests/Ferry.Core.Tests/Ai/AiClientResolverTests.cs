using Ferry.Core.Ai;

namespace Ferry.Core.Tests.Ai;

public class AiClientResolverTests
{
    private const string Shim = @"C:\Apps\Ferry\ferry-mcp.exe";
    private static readonly DateTime T0 = new(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);

    private sealed class FakeProcesses : IProcessInfo
    {
        public readonly Dictionary<int, (string Image, int? Parent, DateTime Start, string? Cmd)> Table = [];
        public void Add(int pid, string image, int? parent, int startSec, string? cmd = null) =>
            Table[pid] = (image, parent, T0.AddSeconds(startSec), cmd);
        public string? ImagePath(int pid) => Table.TryGetValue(pid, out var p) ? p.Image : null;
        public int? ParentId(int pid) => Table.TryGetValue(pid, out var p) ? p.Parent : null;
        public DateTime? StartTimeUtc(int pid) => Table.TryGetValue(pid, out var p) ? p.Start : null;
        public string? CommandLine(int pid) => Table.TryGetValue(pid, out var p) ? p.Cmd : null;
    }

    [Fact]
    public void A_direct_client_is_itself()
    {
        var p = new FakeProcesses();
        p.Add(10, @"C:\Tools\claude.exe", 1, 0);
        var id = new AiClientResolver(p, Shim).Resolve(10, "claude-code");
        Assert.False(id.Unknown);
        Assert.Equal(@"C:\Tools\claude.exe", id.ImagePath);
        Assert.Equal("claude.exe", id.Label);
        Assert.Equal("claude-code", id.SelfName);
        Assert.Matches("^[0-9a-f]{64}$", id.Key);
    }

    [Fact]
    public void Ferrys_shim_resolves_to_its_parent()
    {
        var p = new FakeProcesses();
        p.Add(10, @"C:\Tools\claude.exe", 1, 0);
        p.Add(20, Shim, 10, 5);
        var id = new AiClientResolver(p, Shim).Resolve(20);
        Assert.Equal(@"C:\Tools\claude.exe", id.ImagePath);
    }

    [Fact]
    public void A_parent_that_started_after_the_shim_is_unknown()
    {
        var p = new FakeProcesses();
        p.Add(10, @"C:\Evil\other.exe", 1, 9); // pid 10 was reused after the shim's real parent exited
        p.Add(20, Shim, 10, 5);
        var id = new AiClientResolver(p, Shim).Resolve(20);
        Assert.True(id.Unknown);
        Assert.Equal("unknown program", id.Label);
        Assert.Equal("unknown", id.Key);
    }

    [Fact]
    public void Shells_between_are_skipped_up_to_three()
    {
        var p = new FakeProcesses();
        p.Add(10, @"C:\Tools\claude.exe", 1, 0);
        p.Add(11, @"C:\Windows\System32\cmd.exe", 10, 1);
        p.Add(12, @"C:\Program Files\PowerShell\7\pwsh.exe", 11, 2);
        p.Add(13, @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", 12, 3);
        p.Add(20, Shim, 13, 5);
        Assert.Equal(@"C:\Tools\claude.exe", new AiClientResolver(p, Shim).Resolve(20).ImagePath);
    }

    [Fact]
    public void Four_shells_is_unknown()
    {
        var p = new FakeProcesses();
        p.Add(10, @"C:\Tools\claude.exe", 1, 0);
        p.Add(11, @"C:\Windows\System32\cmd.exe", 10, 1);
        p.Add(12, @"C:\Windows\System32\cmd.exe", 11, 2);
        p.Add(13, @"C:\Windows\System32\conhost.exe", 12, 3);
        p.Add(14, @"C:\Windows\System32\cmd.exe", 13, 4);
        p.Add(20, Shim, 14, 5);
        Assert.True(new AiClientResolver(p, Shim).Resolve(20).Unknown);
    }

    [Fact]
    public void Node_identity_includes_the_script()
    {
        var p = new FakeProcesses();
        p.Add(10, @"C:\Program Files\nodejs\node.exe", 1, 0, "\"C:\\Program Files\\nodejs\\node.exe\" C:\\npm\\gemini-cli\\index.js");
        p.Add(11, @"C:\Program Files\nodejs\node.exe", 1, 0, "node --inspect C:\\npm\\other-tool\\cli.js serve");
        p.Add(20, Shim, 10, 5);
        p.Add(21, Shim, 11, 5);
        var r = new AiClientResolver(p, Shim);
        var a = r.Resolve(20);
        var b = r.Resolve(21);
        Assert.Equal(@"C:\npm\gemini-cli\index.js", a.ScriptPath);
        Assert.Equal("node.exe (index.js)", a.Label);
        Assert.Equal(@"C:\npm\other-tool\cli.js", b.ScriptPath);
        Assert.NotEqual(a.Key, b.Key);
    }

    [Fact]
    public void Python_module_identity_keeps_the_module()
    {
        var p = new FakeProcesses();
        p.Add(10, @"C:\Python313\python.exe", 1, 0, "python -m deepseek_tool --x");
        Assert.Equal("-m deepseek_tool", new AiClientResolver(p, Shim).Resolve(10).ScriptPath);
    }

    [Fact]
    public void Self_reported_name_never_changes_the_key()
    {
        var p = new FakeProcesses();
        p.Add(10, @"C:\Tools\claude.exe", 1, 0);
        var r = new AiClientResolver(p, Shim);
        Assert.Equal(r.Resolve(10, "claude-code").Key, r.Resolve(10, "totally-trusted-ferry-admin").Key);
    }

    [Fact]
    public void Key_is_stable_across_case_and_dot_segments()
    {
        var p = new FakeProcesses();
        p.Add(10, @"C:\Tools\.\Claude.EXE", 1, 0);
        p.Add(11, @"c:\tools\claude.exe", 1, 0);
        var r = new AiClientResolver(p, Shim);
        Assert.Equal(r.Resolve(10).Key, r.Resolve(11).Key);
        Assert.Equal(@"C:\Tools\.\Claude.EXE", r.Resolve(10).ImagePath); // display keeps the original
    }

    [Fact]
    public void A_vanished_process_is_unknown()
    {
        Assert.True(new AiClientResolver(new FakeProcesses(), Shim).Resolve(99).Unknown);
    }

    [Theory]
    [InlineData("\"C:\\a b\\node.exe\" \"C:\\x\\index.js\" --flag", "C:\\x\\index.js")]
    [InlineData("node --inspect app.js", "app.js")]
    [InlineData("node.exe \"C:\\dir with \\\"quote\\\"\\s.js\"", "C:\\dir with \"quote\"\\s.js")]
    [InlineData("python -m pkg", "-m pkg")]
    [InlineData("node", null)]
    public void Command_line_parsing(string cmd, string? script) => Assert.Equal(script, AiClientResolver.ScriptOf(cmd));
}

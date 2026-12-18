using System.Text.Json;
using Ferry.Core.Ai;
using Ferry.Core.Tests.TestUtil;
using ModelContextProtocol.Protocol;

namespace Ferry.Core.Tests.Ai;

public class McpToolsTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly string[] ReadTools = ["list_dir", "list_sites", "queue_status", "server_status"];
    private static readonly string[] WriteTools = ["delete", "mkdir", "queue_download", "queue_upload", "rename"];

    private static Task<McpTestSession> Connect(AiHelpersFixture f, string? version = null) =>
        McpTestClient.ConnectAsync((i, o) => McpBinding.Create(i, o, f.Helpers, f.Caller), version);

    private static Dictionary<string, object?> Args(params (string K, object? V)[] kv) => kv.ToDictionary(p => p.K, p => p.V);

    private static string Text(CallToolResult r) => Assert.IsType<TextContentBlock>(Assert.Single(r.Content)).Text;

    [Fact]
    public async Task Tools_listed_are_exactly_the_nine_with_annotations()
    {
        await using var f = new AiHelpersFixture();
        await using var s = await Connect(f);
        var tools = await s.Client.ListToolsAsync(cancellationToken: Ct);
        Assert.Equal([.. ReadTools, .. WriteTools], tools.Select(t => t.Name).OrderBy(n => WriteTools.Contains(n)).ThenBy(n => n, StringComparer.Ordinal).ToArray());
        foreach (var t in tools)
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Description));
            var a = t.ProtocolTool.Annotations;
            Assert.NotNull(a);
            Assert.Equal(ReadTools.Contains(t.Name), a.ReadOnlyHint);
            Assert.Equal(t.Name is "delete" or "rename", a.DestructiveHint == true);
            var schema = t.JsonSchema;
            foreach (var p in schema.GetProperty("properties").EnumerateObject())
                Assert.True(p.Value.TryGetProperty("description", out _), $"{t.Name}.{p.Name} has no description");
        }
        var upload = tools.Single(t => t.Name == "queue_upload").JsonSchema;
        Assert.Equal(["from_location", "from_path", "request_id", "to_location", "to_path"],
            upload.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("request_id", upload.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task Refusal_is_a_tool_error_with_the_text()
    {
        await using var f = new AiHelpersFixture();
        await using var s = await Connect(f);
        var r = await s.Client.CallToolAsync("list_dir", Args(("location", "local:Nope"), ("path", "/")), cancellationToken: Ct);
        Assert.True(r.IsError);
        Assert.Equal(AiText.OutsideReach, Text(r));
        var d = await s.Client.CallToolAsync("mkdir", Args(("location", "local:Work"), ("path", "x")), cancellationToken: Ct);
        Assert.True(d.IsError);
        Assert.Equal(AiText.Denied, Text(d));
    }

    [Theory]
    [InlineData("2024-11-05")]
    [InlineData("2025-03-26")]
    [InlineData("2025-06-18")]
    [InlineData("2025-11-25")]
    public async Task Every_tool_round_trips_over_old_and_new_protocol_versions(string version)
    {
        await using var f = new AiHelpersFixture();
        f.Approver.Write = (_, _) => Task.FromResult(AiDecision.Allow);
        File.WriteAllText(Path.Combine(f.Work, "a.txt"), "A");
        f.Remote.Files["/data/ferry/r.bin"] = [1, 2, 3];
        await using var s = await Connect(f, version);
        Assert.Equal(version, s.Client.NegotiatedProtocolVersion);

        async Task<JsonElement> Call(string tool, params (string, object?)[] args)
        {
            var r = await s.Client.CallToolAsync(tool, Args(args), cancellationToken: Ct);
            Assert.False(r.IsError == true, $"{tool}: {Text(r)}");
            return JsonDocument.Parse(Text(r)).RootElement;
        }

        Assert.Equal(2, (await Call("list_sites")).GetArrayLength());
        Assert.Equal("a.txt", (await Call("list_dir", ("location", "local:Work"), ("path", "/"))).GetProperty("entries")[0].GetProperty("name").GetString());
        Assert.Equal(1, (await Call("server_status")).GetProperty("sessions").GetInt32());
        var up = await Call("queue_upload", ("from_location", "local:Work"), ("from_path", "a.txt"), ("to_location", "site:Box"), ("to_path", "/"), ("request_id", "u1"));
        Assert.Equal("queued", up.GetProperty("outcome").GetString());
        var down = await Call("queue_download", ("from_location", "site:Box"), ("from_path", "r.bin"), ("to_location", "local:Work"), ("to_path", "/"));
        Assert.Single(down.GetProperty("transferIds").EnumerateArray());
        foreach (var (_, q) in f.Conns.Queues) await q.WhenIdleAsync(Ct);
        Assert.Equal(2, (await Call("queue_status")).GetProperty("ai").GetArrayLength());
        Assert.Equal("done", (await Call("mkdir", ("location", "local:Work"), ("path", "m"))).GetProperty("outcome").GetString());
        await Call("rename", ("location", "local:Work"), ("from_path", "m"), ("to_path", "n"));
        await Call("delete", ("location", "local:Work"), ("path", "n"));
        Assert.False(Directory.Exists(Path.Combine(f.Work, "n")));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(f.Work, "r.bin")));
        Assert.Equal("A"u8.ToArray(), f.Remote.Files["/data/ferry/a.txt"]);
    }

    [Fact]
    public async Task No_tool_named_like_exec_input_screen_or_read_file_exists()
    {
        await using var f = new AiHelpersFixture();
        await using var s = await Connect(f);
        var names = (await s.Client.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).ToList();
        foreach (var bad in new[] { "exec", "run", "shell", "command", "input", "key", "mouse", "click", "type", "screen", "capture", "snapshot", "read_file", "cat", "content", "process" })
            Assert.DoesNotContain(names, n => n.Contains(bad, StringComparison.OrdinalIgnoreCase));
    }
}

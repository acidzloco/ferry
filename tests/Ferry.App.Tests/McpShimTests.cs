using System.Diagnostics;
using Ferry.Core.Ai;
using Ferry.Core.Push;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Desktop;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Ferry.App.Tests;

public class McpShimTests
{
    /// <summary>ferry-mcp.exe as built next to this test (ProjectReference without the assembly).</summary>
    internal static string ShimPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Ferry.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var config = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ? "Release" : "Debug";
        var path = Path.Combine(dir.FullName, "src", "Ferry.McpShim", "bin", config, "net10.0", "ferry-mcp.exe");
        Assert.True(File.Exists(path), path);
        return path;
    }

    [Fact]
    public async Task Shim_without_ferry_exits_1_with_the_message()
    {
        var psi = new ProcessStartInfo(ShimPath())
        {
            RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        psi.Environment["FERRY_MCP_PIPE"] = $"ferry-mcp-test-{Guid.NewGuid():N}";
        using var p = Process.Start(psi)!;
        var err = await p.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await p.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.Equal(1, p.ExitCode);
        Assert.Equal("Ferry isn't running, or AI helpers are off (Settings → AI helpers)", err.Trim());
    }

    private sealed class AllowClients : IAiApprover
    {
        public AiClientIdentity? Seen;
        public Task<AiDecision> ApproveClientAsync(AiClientIdentity client, CancellationToken ct) { Seen = client; return Task.FromResult(AiDecision.Allow); }
        public Task<AiDecision> ApproveWriteAsync(AiWriteRequest request, CancellationToken ct) => Task.FromResult(AiDecision.Deny);
    }

    [Fact]
    public async Task End_to_end_list_sites_through_the_real_shim()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("ferry-shim-test-").FullName;
        try
        {
            var shim = ShimPath();
            var time = TimeProvider.System;
            var jail = new JailedFileSystem(() => []);
            var locks = new DestinationLocks();
            var conns = new AiSiteConnections(_ => null, s => s.ProfileWithoutSecret, _ => throw new InvalidOperationException(),
                new SiteLeaseRegistry(), locks, jail, time);
            var approver = new AllowClients();
            var lines = new List<string>();
            var audit = new AiAudit(l => { lock (lines) lines.Add(l); }, time);
            var helpers = new AiHelpers(new AiReach(() => [], () => []), conns, jail, locks, approver, audit,
                () => new AiServerStatus(false, 0, 0), () => 0, () => [], null, time);
            var host = new AiHelpersHost(helpers, new AiClientResolver(new WindowsProcessInfo(), shim),
                new AiClientStore(Path.Combine(dir, "ai-clients.json"), time), approver, audit, conns, time);
            await host.SetEnabledAsync(true);
            var name = $"ferry-mcp-test-{Guid.NewGuid():N}";
            await using var pipe = new McpPipeHost((s, pid, c) => host.ServeAsync(s, s, pid, c), name);
            pipe.Start();

            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Command = shim, Arguments = [], Name = "ferry",
                EnvironmentVariables = new Dictionary<string, string?> { ["FERRY_MCP_PIPE"] = name },
            });
            await using (var client = await McpClient.CreateAsync(transport, cancellationToken: ct))
            {
                var result = await client.CallToolAsync("list_sites", new Dictionary<string, object?>(), cancellationToken: ct);
                Assert.False(result.IsError == true);
                Assert.Equal("[]", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
            }
            Assert.NotNull(approver.Seen);
            Assert.Equal(Environment.ProcessPath, approver.Seen.ImagePath, ignoreCase: true); // the shim's parent: this test
            await host.StopAllAsync();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}

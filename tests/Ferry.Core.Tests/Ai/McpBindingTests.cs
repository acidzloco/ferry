using Ferry.Core.Ai;
using Ferry.Core.Tests.TestUtil;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Ferry.Core.Tests.Ai;

public class McpBindingTests
{
    private static McpServerTool Echo() =>
        McpServerTool.Create((string text) => text, new McpServerToolCreateOptions { Name = "echo", Description = "Says it back." });

    [Theory]
    [InlineData("2024-11-05")]
    [InlineData("2025-03-26")]
    [InlineData("2025-06-18")]
    [InlineData("2025-11-25")]
    [InlineData(null)]
    public async Task Lists_and_calls_a_tool_on_every_supported_protocol_version(string? version)
    {
        await using var s = await McpTestClient.ConnectAsync((i, o) => McpBinding.Create(i, o, [Echo()]), version);
        var tools = await s.Client.ListToolsAsync(cancellationToken: CancellationToken.None);
        Assert.Contains(tools, t => t.Name == "echo");
        var result = await s.Client.CallToolAsync("echo", new Dictionary<string, object?> { ["text"] = "hi" },
            cancellationToken: CancellationToken.None);
        Assert.Equal("hi", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        if (version != null) Assert.Equal(version, s.Client.NegotiatedProtocolVersion);
    }

    [Fact]
    public async Task Server_info_is_ferry_with_the_app_version()
    {
        await using var s = await McpTestClient.ConnectAsync((i, o) => McpBinding.Create(i, o, [Echo()]));
        Assert.NotNull(s.Client.ServerInfo);
        Assert.Equal("ferry", s.Client.ServerInfo.Name);
        Assert.Equal(typeof(McpBinding).Assembly.GetName().Version!.ToString(3), s.Client.ServerInfo.Version);
    }
}

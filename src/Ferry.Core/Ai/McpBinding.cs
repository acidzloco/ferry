using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Ferry.Core.Ai;

/// <summary>Builds Ferry's MCP server for one connection: tools only (no prompts, resources or sampling).</summary>
public static class McpBinding
{
    public static string Version { get; } = typeof(McpBinding).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public static McpServer Create(Stream input, Stream output, IEnumerable<McpServerTool> tools)
    {
        var collection = new McpServerPrimitiveCollection<McpServerTool>();
        foreach (var tool in tools) collection.Add(tool);
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "ferry", Version = Version },
            ToolCollection = collection,
        };
        return McpServer.Create(new StreamServerTransport(input, output, "ferry"), options);
    }
}

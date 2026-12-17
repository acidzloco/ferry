using System.IO.Pipes;
using System.Text;
using Ferry.Core.Ai;

// ferry-mcp.exe: pumps bytes between stdin/stdout and Ferry's AI helpers pipe until either side ends.
// FERRY_MCP_PIPE overrides the pipe name (tests only).
var name = Environment.GetEnvironmentVariable("FERRY_MCP_PIPE") is { Length: > 0 } custom ? custom : McpPipeName.Current();
using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
try
{
    await pipe.ConnectAsync(2000);
}
catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
{
    using var err = Console.OpenStandardError();
    err.Write(Encoding.UTF8.GetBytes("Ferry isn't running, or AI helpers are off (Settings → AI helpers)" + Environment.NewLine));
    return 1;
}

using var stdin = Console.OpenStandardInput();
using var stdout = Console.OpenStandardOutput();
var up = Pump(stdin, pipe);
var down = Pump(pipe, stdout);
await Task.WhenAny(up, down);
return 0;

static async Task Pump(Stream from, Stream to)
{
    var buffer = new byte[64 * 1024];
    try
    {
        int n;
        while ((n = await from.ReadAsync(buffer)) > 0)
        {
            await to.WriteAsync(buffer.AsMemory(0, n));
            await to.FlushAsync();
        }
    }
    catch (Exception e) when (e is IOException or ObjectDisposedException) { /* the other side went away */ }
}

using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Ferry.Desktop;

/// <summary>
/// The AI helpers' named pipe (\\.\pipe\ferry-mcp-&lt;session&gt;-&lt;SID&gt;): current user only, at most
/// <paramref name="maxInstances"/> connections at once (a further client waits). It exists only between
/// <see cref="Start"/> and <see cref="StopAsync"/> — while the switch is on. No TCP port, no token file.
/// </summary>
public sealed class McpPipeHost(Func<Stream, int, CancellationToken, Task> serve, string pipeName, int maxInstances = 4) : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private readonly HashSet<NamedPipeServerStream> _open = [];
    private readonly List<Task> _loops = [];
    private bool _started;

    public void Start()
    {
        lock (_gate)
        {
            if (_started) return;
            _started = true;
            // Create the first instance now, so the pipe exists when Start returns.
            for (var i = 0; i < maxInstances; i++)
            {
                var first = NewInstance();
                _loops.Add(Task.Run(() => LoopAsync(first)));
            }
        }
    }

    private NamedPipeServerStream NewInstance()
    {
        var s = new NamedPipeServerStream(pipeName, PipeDirection.InOut, maxInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        lock (_gate) _open.Add(s);
        return s;
    }

    private async Task LoopAsync(NamedPipeServerStream? next)
    {
        var ct = _stop.Token;
        while (!ct.IsCancellationRequested)
        {
            var server = next;
            next = null;
            try
            {
                server ??= NewInstance();
                await server.WaitForConnectionAsync(ct);
                var pid = GetNamedPipeClientProcessId(server.SafePipeHandle, out var id) ? (int)id : 0;
                await serve(server, pid, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception)
            {
                // A broken pipe, or a bug while serving one session: that session is over, the listener goes on (the
                // switch says on, so something must be listening).
                if (ct.IsCancellationRequested) break;
                try { await Task.Delay(200, ct); } catch (OperationCanceledException) { break; } // don't spin on a broken pipe
            }
            finally
            {
                if (server != null)
                {
                    lock (_gate) _open.Remove(server);
                    await server.DisposeAsync();
                }
            }
        }
    }

    /// <summary>Closes the listeners and every connection; the pipe no longer exists when this returns.</summary>
    public async Task StopAsync()
    {
        List<Task> loops;
        List<NamedPipeServerStream> open;
        lock (_gate)
        {
            loops = [.. _loops];
            open = [.. _open];
        }
        await _stop.CancelAsync();
        foreach (var s in open)
        {
            try { s.Dispose(); } catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }
        await Task.WhenAll(loops);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _stop.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);
}

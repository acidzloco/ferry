using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;

namespace Ferry.Desktop;

/// <summary>
/// One Ferry per Windows session and user. The first copy holds a session-local mutex and listens on a
/// current-user-only named pipe; a second copy sends "activate" there and exits.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const string Message = "activate";
    private readonly Mutex _mutex;
    private readonly string _pipe;
    private readonly CancellationTokenSource _stop = new();

    private SingleInstance(Mutex mutex, string pipe)
    {
        _mutex = mutex;
        _pipe = pipe;
        _ = Task.Run(ListenAsync);
    }

    /// <summary>Raised on a thread-pool thread when another launch asks this copy to show itself.</summary>
    public event Action? Activated;

    /// <summary>Errors from the listener or an activation handler (for logging). Never raised for a normal hang-up.</summary>
    public Action<Exception>? OnError { get; set; }

    private void Raise()
    {
        foreach (var handler in Activated?.GetInvocationList().Cast<Action>() ?? [])
        {
            try { handler(); }
            catch (Exception e) { OnError?.Invoke(e); } // one bad handler must not stop the others or crash Ferry
        }
    }

    internal static (string Mutex, string Pipe) Names(string? suffix)
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        var session = Process.GetCurrentProcess().SessionId;
        return ($@"Local\Ferry-{sid}{suffix}", $"Ferry-{session}-{sid}{suffix}");
    }

    /// <summary>Null when another copy already runs in this session for this user.</summary>
    public static SingleInstance? TryAcquire(string? suffix = null)
    {
        var (mutexName, pipe) = Names(suffix);
        Mutex mutex;
        bool createdNew;
        try
        {
            mutex = new Mutex(false, mutexName, out createdNew);
        }
        catch (UnauthorizedAccessException)
        {
            return null; // made by a copy we may not open (e.g. Ferry run as administrator): it is running
        }
        if (createdNew) return new SingleInstance(mutex, pipe);
        mutex.Dispose();
        return null;
    }

    /// <summary>Asks the running copy to show its window. False when none answered.</summary>
    public static bool SignalExisting(string? suffix = null, int timeoutMs = 2000)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", Names(suffix).Pipe, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(timeoutMs);
            using var writer = new StreamWriter(client);
            writer.WriteLine(Message);
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(_pipe, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_stop.Token);
                using var reader = new StreamReader(server);
                var line = await reader.ReadLineAsync(_stop.Token);
                if (line == Message) ThreadPool.QueueUserWorkItem(_ => Raise()); // a slow handler must not block listening
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e) when (!_stop.IsCancellationRequested)
            {
                // A client hung up early, or something odd happened: never let the listener die silently.
                OnError?.Invoke(e);
                await Task.Delay(100);
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _mutex.Dispose();
    }
}

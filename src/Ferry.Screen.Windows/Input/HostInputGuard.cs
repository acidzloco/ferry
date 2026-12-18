using System.Runtime.InteropServices;
using Ferry.Screen.Host;

namespace Ferry.Screen.Windows.Input;

/// <summary>
/// While a viewer controls this PC: the global stop hotkey (Ctrl+Alt+F12) and a low-level mouse hook that notices the
/// host user's own hand (events not flagged as injected). Both live on one thread with its own message loop, which runs
/// only between <see cref="Start"/> and <see cref="Stop"/>.
/// </summary>
public sealed class HostInputGuard : IHostInputGuard, IDisposable
{
    private const int HotkeyId = 0xF12;
    /// <summary>The hook fires for every mouse event: tell the router at most this often.</summary>
    private const long LocalMouseEveryMs = 50;

    private readonly Lock _gate = new();
    private readonly Native.HookProc _proc; // kept alive while the hook is installed
    private Thread? _thread;
    private uint _threadId;
    private long _lastLocalMouse;

    public HostInputGuard() => _proc = OnMouse;

    public event Action? StopRequested;
    public event Action? LocalMouse;

    public bool Start()
    {
        lock (_gate)
        {
            if (_thread != null) return _hotkey;
            using var ready = new ManualResetEventSlim();
            var thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "Ferry control guard" };
            thread.Start();
            ready.Wait(TimeSpan.FromSeconds(5));
            _thread = thread;
            return _hotkey;
        }
    }

    private volatile bool _hotkey;

    public void Stop()
    {
        Thread? thread;
        lock (_gate)
        {
            thread = _thread;
            _thread = null;
            if (thread == null) return;
            Native.PostThreadMessage(_threadId, Native.WM_QUIT, 0, 0);
        }
        thread.Join(TimeSpan.FromSeconds(2));
    }

    private void Run(ManualResetEventSlim ready)
    {
        // Make sure this thread has a message queue before anyone posts to it.
        Native.PeekMessage(out _, 0, 0, 0, 0);
        _threadId = Native.GetCurrentThreadId();
        var hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _proc, Native.GetModuleHandle(null), 0);
        _hotkey = Native.RegisterHotKey(0, HotkeyId, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Native.VK_F12);
        ready.Set();
        try
        {
            while (Native.GetMessage(out var msg, 0, 0, 0) > 0)
            {
                if (msg.message == Native.WM_HOTKEY && (int)msg.wParam == HotkeyId)
                    ThreadPool.QueueUserWorkItem(_ => StopRequested?.Invoke()); // never block the hook thread
            }
        }
        finally
        {
            if (_hotkey) Native.UnregisterHotKey(0, HotkeyId);
            if (hook != 0) Native.UnhookWindowsHookEx(hook);
        }
    }

    private nint OnMouse(int nCode, nuint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            var flags = Marshal.ReadInt32(lParam, 12); // MSLLHOOKSTRUCT: POINT pt (8), mouseData (4), flags
            if ((flags & (Native.LLMHF_INJECTED | Native.LLMHF_LOWER_IL_INJECTED)) == 0)
            {
                var now = Environment.TickCount64;
                if (now - Interlocked.Read(ref _lastLocalMouse) >= LocalMouseEveryMs)
                {
                    Interlocked.Exchange(ref _lastLocalMouse, now);
                    // Never run handlers inside the hook: SendInput on another thread waits for this hook, so a handler
                    // that takes a lock held around SendInput would stall the user's mouse (and Windows drops slow hooks).
                    if (LocalMouse is { } handler)
                        ThreadPool.UnsafeQueueUserWorkItem(static h => { try { h(); } catch { /* never break the user's mouse */ } }, handler, preferLocal: false);
                }
            }
        }
        return Native.CallNextHookEx(0, nCode, wParam, lParam);
    }

    public void Dispose() => Stop();
}

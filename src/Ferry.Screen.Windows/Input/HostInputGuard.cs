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
    private volatile uint _threadId;
    private int _watchers; // live watcher threads (an abandoned slow one included)

    /// <summary>How long <see cref="Start"/> waits for the watcher thread (tests shorten it).</summary>
    internal TimeSpan StartTimeout { get; set; } = TimeSpan.FromSeconds(5);
    /// <summary>Test hook: runs on the watcher thread just before it reports ready.</summary>
    internal Action? BeforeReady { get; set; }
    /// <summary>The watcher thread is alive (hook + hotkey installed or being installed).</summary>
    internal bool WatcherRunning => Volatile.Read(ref _watchers) > 0;
    private long _lastLocalMouse;

    public HostInputGuard() => _proc = OnMouse;

    public event Action? StopRequested;
    public event Action? LocalMouse;

    public bool Start()
    {
        lock (_gate)
        {
            if (_thread != null) return _hotkey;
            // Not disposed here: after a timeout the late thread still sets it (setting a disposed event would throw on
            // that thread and take the whole app down).
            var start = new StartState();
            var thread = new Thread(() => Run(start)) { IsBackground = true, Name = "Ferry control guard" };
            Interlocked.Increment(ref _watchers);
            thread.Start();
            if (!start.Ready.Wait(StartTimeout))
            {
                // Too slow: treat as not started. The thread sees Abandoned once it is ready and removes the hook and
                // hotkey itself; if it got ready just now, tell it to quit.
                start.Abandoned = true;
                if (start.Ready.IsSet) Native.PostThreadMessage(start.ThreadId, Native.WM_QUIT, 0, 0);
                _hotkey = false;
                return false;
            }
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

    private sealed class StartState
    {
        public readonly ManualResetEventSlim Ready = new();
        public volatile uint ThreadId;
        public volatile bool Abandoned;
    }

    private void Run(StartState start)
    {
        // Make sure this thread has a message queue before anyone posts to it.
        Native.PeekMessage(out _, 0, 0, 0, 0);
        var threadId = Native.GetCurrentThreadId();
        var hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _proc, Native.GetModuleHandle(null), 0);
        var hotkey = Native.RegisterHotKey(0, HotkeyId, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Native.VK_F12);
        try
        {
            BeforeReady?.Invoke();
            start.ThreadId = threadId;
            if (!start.Abandoned)
            {
                _threadId = threadId;
                _hotkey = hotkey;
            }
            start.Ready.Set();
            if (start.Abandoned) return; // Start gave up waiting: nobody would ever stop this loop
            while (Native.GetMessage(out var msg, 0, 0, 0) > 0)
            {
                if (msg.message == Native.WM_HOTKEY && (int)msg.wParam == HotkeyId)
                    ThreadPool.QueueUserWorkItem(_ => StopRequested?.Invoke()); // never block the hook thread
            }
        }
        finally
        {
            if (hotkey) Native.UnregisterHotKey(0, HotkeyId);
            if (hook != 0) Native.UnhookWindowsHookEx(hook);
            Interlocked.Decrement(ref _watchers);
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

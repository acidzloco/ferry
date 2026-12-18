using Ferry.Screen.Protocol;

namespace Ferry.Screen.Host;

/// <summary>Puts input into this PC (Windows: SendInput). One call = one event; the router decides what reaches it.</summary>
public interface IInputInjector
{
    /// <summary>The desktop area that 0..65535 maps to: the shared monitor, or all monitors (what the picture shows).</summary>
    void SetArea(ScreenScope scope);

    /// <param name="x">0..65535 across the area; <paramref name="y"/> likewise.</param>
    void Pointer(PointerAction action, int x, int y, MouseButton button, int delta);

    /// <param name="scan">0 = derive it from the virtual-key with this PC's keyboard layout.</param>
    void Key(int vk, int scan, bool down, bool extended);
}

/// <summary>Watches the host user while a viewer has control (Windows: a global hotkey and a low-level mouse hook).
/// Runs only between <see cref="Start"/> and <see cref="Stop"/>.</summary>
public interface IHostInputGuard
{
    /// <summary>False when the stop hotkey could not be registered (another program owns it); the mouse watch still
    /// runs and the banner's Stop control still works.</summary>
    bool Start();
    void Stop();

    /// <summary>The host pressed the stop hotkey (Ctrl+Alt+F12).</summary>
    event Action? StopRequested;

    /// <summary>The host user moved or clicked their own mouse (not injected input).</summary>
    event Action? LocalMouse;
}

public enum InputOffer { Queued, Dropped, Flood }

/// <summary>
/// The host's gate for a viewer's input. Drops everything unless enabled; validates and clamps; keeps at most
/// <see cref="QueueLimit"/> events (consecutive moves collapse into the latest); applies moves at most every
/// <see cref="MoveInterval"/>; remembers what is held so <see cref="ReleaseAll"/> can lift it; lets the host user's own
/// mouse win for <see cref="HostMouseGrace"/>; never produces Ctrl+Alt+Del. Thread-safe; time is passed in (ms).
/// </summary>
public sealed class InputRouter(IInputInjector injector)
{
    public const int QueueLimit = 64;
    public const int MoveIntervalMs = 16;
    public const int HostMouseGraceMs = 500;
    public const int MaxWheelDelta = 1200;
    public static readonly TimeSpan MoveInterval = TimeSpan.FromMilliseconds(MoveIntervalMs);
    public static readonly TimeSpan HostMouseGrace = TimeSpan.FromMilliseconds(HostMouseGraceMs);

    private const int VkDelete = 0x2E;
    private static readonly int[] CtrlKeys = [0x11, 0xA2, 0xA3];
    private static readonly int[] AltKeys = [0x12, 0xA4, 0xA5];

    private readonly Lock _gate = new();
    private readonly LinkedList<ScreenMessage> _queue = new();
    private readonly HashSet<(int Vk, bool Extended)> _keysHeld = []; // left and right Ctrl are different keys
    private readonly HashSet<MouseButton> _buttonsHeld = [];
    private long? _lastMoveMs;
    private long _hostMouseMs = long.MinValue; // written lock-free: the low-level mouse hook must never wait
    private int _x, _y;

    public bool Enabled { get { lock (_gate) return _enabled; } }
    private bool _enabled;

    /// <summary>Control starts: input for <paramref name="scope"/> is accepted from now on.</summary>
    public void Enable(ScreenScope scope)
    {
        lock (_gate)
        {
            _queue.Clear();
            injector.SetArea(scope);
            _enabled = true;
        }
    }

    /// <summary>Control stops: held input is lifted, the queue dropped, and nothing more is accepted.</summary>
    public void Disable()
    {
        lock (_gate)
        {
            _enabled = false;
            ReleaseLocked();
        }
    }

    /// <summary>The shared area changed (monitor switch): lift held input, then map to the new area.</summary>
    public void SetArea(ScreenScope scope)
    {
        lock (_gate)
        {
            ReleaseLocked();
            injector.SetArea(scope);
        }
    }

    /// <summary>Drops what is queued and lifts every key and button still held.</summary>
    public void ReleaseAll()
    {
        lock (_gate) ReleaseLocked();
    }

    /// <summary>The host user moved their own mouse. Lock-free: it can be called from a low-level mouse hook while an
    /// injection holds the gate.</summary>
    public void HostMouseMoved(long nowMs) => Interlocked.Exchange(ref _hostMouseMs, nowMs);

    /// <summary>A viewer's <see cref="Pointer"/>, <see cref="Key"/> or <see cref="ReleaseAll"/>.</summary>
    public InputOffer Offer(ScreenMessage message, long nowMs)
    {
        lock (_gate)
        {
            if (!_enabled) return InputOffer.Dropped;
            switch (message)
            {
                case Protocol.ReleaseAll:
                    // In order: what the viewer sent before it is applied first, then lifted. On a full queue, at once.
                    if (_queue.Count >= QueueLimit) ReleaseLocked();
                    else _queue.AddLast(message);
                    return InputOffer.Queued;
                case Pointer p:
                    if (!Enum.IsDefined(p.Action) || !Enum.IsDefined(p.Button)) return InputOffer.Dropped;
                    if (p.Action is PointerAction.Wheel or PointerAction.HWheel && p.Delta == 0) return InputOffer.Dropped;
                    var clean = p with
                    {
                        X = Math.Clamp(p.X, 0, ScreenProtocol.MaxCoordinate),
                        Y = Math.Clamp(p.Y, 0, ScreenProtocol.MaxCoordinate),
                        Delta = p.Action is PointerAction.Wheel or PointerAction.HWheel ? Math.Clamp(p.Delta, -MaxWheelDelta, MaxWheelDelta) : 0,
                    };
                    if (clean.Action == PointerAction.Move && _queue.Last?.Value is Pointer { Action: PointerAction.Move })
                    {
                        _queue.Last.Value = clean; // latest position wins
                        return InputOffer.Queued;
                    }
                    return Enqueue(clean);
                case Key k:
                    if (k.Vk is < 1 or > 254 || k.Scan is < 0 or > 0xFFFF) return InputOffer.Dropped;
                    return Enqueue(k);
                default:
                    return InputOffer.Dropped;
            }
        }
    }

    private InputOffer Enqueue(ScreenMessage m)
    {
        if (_queue.Count >= QueueLimit) return InputOffer.Flood;
        _queue.AddLast(m);
        return InputOffer.Queued;
    }

    /// <summary>Applies what is due. Returns how many ms until the next queued event is due, or null when the queue is
    /// empty.</summary>
    public long? Pump(long nowMs)
    {
        lock (_gate)
        {
            while (_queue.First is { } first)
            {
                if (first.Value is Pointer { Action: PointerAction.Move } && _lastMoveMs is { } last && nowMs - last < MoveIntervalMs)
                    return MoveIntervalMs - (nowMs - last);
                _queue.RemoveFirst();
                if (_enabled) Apply(first.Value, nowMs);
            }
            return null;
        }
    }

    private void Apply(ScreenMessage m, long nowMs)
    {
        var h = Interlocked.Read(ref _hostMouseMs);
        var hostHand = h != long.MinValue && nowMs - h < HostMouseGraceMs;
        switch (m)
        {
            case Pointer p:
                switch (p.Action)
                {
                    case PointerAction.Move:
                        if (hostHand) return;
                        _lastMoveMs = nowMs;
                        break;
                    case PointerAction.Down:
                        if (hostHand) return;
                        _buttonsHeld.Add(p.Button);
                        break;
                    case PointerAction.Up:
                        if (!_buttonsHeld.Remove(p.Button)) return;
                        break;
                    default: // wheel
                        if (hostHand) return;
                        break;
                }
                if (p.Action != PointerAction.Wheel && p.Action != PointerAction.HWheel) (_x, _y) = (p.X, p.Y);
                injector.Pointer(p.Action, p.X, p.Y, p.Button, p.Delta);
                break;
            case Protocol.ReleaseAll:
                LiftHeld();
                break;
            case Key k:
                if (k.Down)
                {
                    if (k.Vk == VkDelete && _keysHeld.Any(x => CtrlKeys.Contains(x.Vk)) && _keysHeld.Any(x => AltKeys.Contains(x.Vk))) return;
                    _keysHeld.Add((k.Vk, k.Extended));
                }
                else if (!_keysHeld.Remove((k.Vk, k.Extended))) return;
                injector.Key(k.Vk, k.Scan, k.Down, k.Extended);
                break;
        }
    }

    private void ReleaseLocked()
    {
        _queue.Clear();
        LiftHeld();
    }

    private void LiftHeld()
    {
        foreach (var (vk, extended) in _keysHeld.ToList()) injector.Key(vk, 0, false, extended);
        _keysHeld.Clear();
        foreach (var b in _buttonsHeld.ToList()) injector.Pointer(PointerAction.Up, _x, _y, b, 0);
        _buttonsHeld.Clear();
    }
}

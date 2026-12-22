using Android.AccessibilityServices;
using Android.Content;
using Android.Hardware.Display;
using Android.OS;
using Android.Runtime;
using Android.Views;
using Android.Views.Accessibility;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Path = Android.Graphics.Path;

namespace Ferry.Android.Platform;

/// <summary>
/// Optional AccessibilityService for Phase 3 remote control: injects taps, drags, scrolls, Back/Home, and text into
/// focused fields ONLY when the owner has enabled it in Android settings AND turned on "Allow control (this session)".
/// Subscribes to no accessibility events and logs no keystrokes.
/// </summary>
[Register("io/github/acidzloco/ferry/FerryControlService")]
public sealed class FerryControlService : AccessibilityService
{
    public static FerryControlService? Current { get; private set; }

    protected override void OnServiceConnected()
    {
        base.OnServiceConnected();
        Current = this;
    }

    public override void OnAccessibilityEvent(AccessibilityEvent? e) { }

    public override void OnInterrupt() { }

    public override bool OnUnbind(Intent? intent)
    {
        if (ReferenceEquals(Current, this)) Current = null;
        return base.OnUnbind(intent);
    }

    public override void OnDestroy()
    {
        if (ReferenceEquals(Current, this)) Current = null;
        base.OnDestroy();
    }
}

/// <summary>
/// Translates <see cref="InputRouter"/> events (normalized 0..65535 pointer coordinates and Windows VKs) into Android
/// AccessibilityService gestures, global actions, and focused-node text edits.
/// </summary>
public sealed class AndroidInputInjector(Context context, Action<string>? log = null) : IInputInjector
{
    private readonly Lock _gate = new();
    private readonly List<(float X, float Y)> _dragPoints = [];
    private bool _leftDown;
    private long _downMs;
    private float _downX, _downY;
    private bool _shiftDown;

    public void SetArea(ScreenScope scope) { }

    public void Pointer(PointerAction action, int x, int y, MouseButton button, int delta)
    {
        var svc = FerryControlService.Current;
        if (svc == null)
        {
            log?.Invoke("Pointer ignored: AccessibilityService not connected");
            return;
        }
        var (w, h) = ScreenSize();
        var px = Math.Clamp(x / (float)ScreenProtocol.MaxCoordinate * w, 1f, Math.Max(1f, w - 1f));
        var py = Math.Clamp(y / (float)ScreenProtocol.MaxCoordinate * h, 1f, Math.Max(1f, h - 1f));

        if (action == PointerAction.Wheel || action == PointerAction.HWheel)
        {
            DispatchWheel(svc, action == PointerAction.HWheel, px, py, delta, w, h);
            return;
        }

        if (button == MouseButton.Right)
        {
            if (action == PointerAction.Down) svc.PerformGlobalAction(GlobalAction.Back);
            return;
        }
        if (button == MouseButton.Middle)
        {
            if (action == PointerAction.Down) svc.PerformGlobalAction(GlobalAction.Home);
            return;
        }
        if (button == MouseButton.X1)
        {
            if (action == PointerAction.Down) svc.PerformGlobalAction(GlobalAction.Recents);
            return;
        }
        if (button != MouseButton.Left) return;

        GestureDescription? gesture = null;
        lock (_gate)
        {
            switch (action)
            {
                case PointerAction.Down:
                    _leftDown = true;
                    _downMs = SystemClock.UptimeMillis();
                    _downX = px;
                    _downY = py;
                    _dragPoints.Clear();
                    _dragPoints.Add((px, py));
                    break;
                case PointerAction.Move when _leftDown:
                {
                    var last = _dragPoints[^1];
                    var dx = px - last.X;
                    var dy = py - last.Y;
                    if (dx * dx + dy * dy >= 16f && _dragPoints.Count < 64)
                        _dragPoints.Add((px, py));
                    break;
                }
                case PointerAction.Up when _leftDown:
                {
                    _leftDown = false;
                    var elapsed = Math.Clamp(SystemClock.UptimeMillis() - _downMs, 60L, 450L);
                    var dx = px - _downX;
                    var dy = py - _downY;
                    var path = new Path();
                    if (dx * dx + dy * dy < 144f && _dragPoints.Count <= 2)
                    {
                        // Clean atomic tap: works reliably across all Android OEMs without ContinueStroke races.
                        path.MoveTo(px, py);
                        gesture = BuildSingleStroke(path, 50);
                    }
                    else
                    {
                        _dragPoints.Add((px, py));
                        path.MoveTo(_dragPoints[0].X, _dragPoints[0].Y);
                        for (var i = 1; i < _dragPoints.Count; i++)
                            path.LineTo(_dragPoints[i].X, _dragPoints[i].Y);
                        gesture = BuildSingleStroke(path, elapsed);
                    }
                    _dragPoints.Clear();
                    break;
                }
            }
        }
        if (gesture != null && !svc.DispatchGesture(gesture, null, null))
            log?.Invoke("dispatchGesture returned false");
    }

    private static GestureDescription? BuildSingleStroke(Path path, long durationMs)
    {
        var builder = new GestureDescription.Builder();
        builder.AddStroke(new GestureDescription.StrokeDescription(path, 0, durationMs));
        return builder.Build();
    }

    private void DispatchWheel(FerryControlService svc, bool horizontal, float px, float py, int delta, int w, int h)
    {
        var notches = Math.Clamp(delta / 120f, -5f, 5f);
        var dist = Math.Clamp(Math.Abs(notches) * (horizontal ? w : h) * 0.12f, 40f, (horizontal ? w : h) * 0.45f);
        var sign = delta > 0 ? 1f : -1f; // wheel up (positive) drags content down
        var x1 = px;
        var y1 = py;
        var x2 = horizontal ? Math.Clamp(px + sign * dist, 1f, Math.Max(1f, w - 1f)) : px;
        var y2 = horizontal ? py : Math.Clamp(py + sign * dist, 1f, Math.Max(1f, h - 1f));
        var path = new Path();
        path.MoveTo(x1, y1);
        path.LineTo(x2, y2);
        var builder = new GestureDescription.Builder();
        builder.AddStroke(new GestureDescription.StrokeDescription(path, 0, 140));
        var gesture = builder.Build();
        if (gesture != null) svc.DispatchGesture(gesture, null, null);
    }

    public void Key(int vk, int scan, bool down, bool extended)
    {
        if (vk is 0x10 or 0xA0 or 0xA1) // VK_SHIFT / LSHIFT / RSHIFT
        {
            _shiftDown = down;
            return;
        }
        if (!down) return;
        var svc = FerryControlService.Current;
        if (svc == null) return;

        if (vk is 0x1B or 0xA6) // VK_ESCAPE / VK_BROWSER_BACK
        {
            svc.PerformGlobalAction(GlobalAction.Back);
            return;
        }
        if (vk is 0x5B or 0x5C) // VK_LWIN / VK_RWIN
        {
            svc.PerformGlobalAction(GlobalAction.Home);
            return;
        }

        using var root = svc.RootInActiveWindow;
        using var focus = root?.FindFocus(NodeFocus.Input);
        if (focus == null || !focus.Editable) return;

        if (vk == 0x0D) // VK_RETURN
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(30) &&
                focus.PerformAction((global::Android.Views.Accessibility.Action)AccessibilityNodeInfo.AccessibilityAction.ActionImeEnter.Id))
                return;
            SetNodeText(focus, (focus.Text ?? "") + "\n");
            return;
        }
        if (vk == 0x08) // VK_BACK
        {
            var t = focus.Text ?? "";
            if (t.Length > 0) SetNodeText(focus, t[..^1]);
            return;
        }
        if (MapChar(vk, _shiftDown) is { } ch)
        {
            SetNodeText(focus, (focus.Text ?? "") + ch);
        }
    }

    private void SetNodeText(AccessibilityNodeInfo node, string text)
    {
        try
        {
            using var args = new Bundle();
            args.PutCharSequence(AccessibilityNodeInfo.ActionArgumentSetTextCharsequence, text);
            node.PerformAction(global::Android.Views.Accessibility.Action.SetText, args);
        }
        catch (Java.Lang.Exception e)
        {
            log?.Invoke("set text failed: " + e.Message);
        }
    }

    private static char? MapChar(int vk, bool shift) => vk switch
    {
        0x20 => ' ',
        >= 0x41 and <= 0x5A => (char)(shift ? vk : vk + 32), // A-Z / a-z
        >= 0x30 and <= 0x39 => shift ? ")!@#$%^&*("[vk - 0x30] : (char)vk,
        0xBA => shift ? ':' : ';',
        0xBB => shift ? '+' : '=',
        0xBC => shift ? '<' : ',',
        0xBD => shift ? '_' : '-',
        0xBE => shift ? '>' : '.',
        0xBF => shift ? '?' : '/',
        0xC0 => shift ? '~' : '`',
        0xDB => shift ? '{' : '[',
        0xDC => shift ? '|' : '\\',
        0xDD => shift ? '}' : ']',
        0xDE => shift ? '"' : '\'',
        >= 0x60 and <= 0x69 => (char)('0' + (vk - 0x60)), // numpad 0-9
        0x6A => '*',
        0x6B => '+',
        0x6D => '-',
        0x6E => '.',
        0x6F => '/',
        _ => null,
    };

    private (int Width, int Height) ScreenSize()
    {
        var size = new global::Android.Graphics.Point();
        var dmgr = context.GetSystemService(Context.DisplayService) as DisplayManager;
        var phy = dmgr?.GetDisplay(Display.DefaultDisplay);
#pragma warning disable CA1422
        phy?.GetRealSize(size);
#pragma warning restore CA1422
        if (size.X > 0 && size.Y > 0) return (size.X, size.Y);
        var dm = context.Resources!.DisplayMetrics!;
        return (dm.WidthPixels, dm.HeightPixels);
    }
}

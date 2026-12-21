using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Screen.Protocol;
using Ferry.Screen.Viewer;

namespace Ferry.App.Views;

/// <summary>Shows a remote screen. Input goes to the host only while it allows control for this session (and only from the
/// picture area); otherwise view only. Closing the window ends the session (Bye).</summary>
public partial class ScreenViewerWindow : Window
{
    private ScreenViewerViewModel? _vm;
    private WriteableBitmap? _bitmap;

    public ScreenViewerWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as ScreenViewerViewModel);
        PictureHost.PointerMoved += OnPointerMoved;
        PictureHost.PointerPressed += OnPointerPressed;
        PictureHost.PointerReleased += OnPointerReleased;
        PictureHost.PointerWheelChanged += OnWheel;
        PictureHost.PointerExited += (_, _) => _vm?.PointerLeft();
        SoundLevelSlider.DoubleTapped += (_, _) => _vm?.ResetSoundLevelCommand.Execute(null);
        // Tunnel: the header's buttons never see a key that went to the host.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnKey, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => _vm?.FocusLost();
        Closed += (_, _) =>
        {
            var vm = _vm;
            Attach(null);
            if (vm != null) _ = vm.DisposeAsync().AsTask();
        };
    }

    private void Attach(ScreenViewerViewModel? vm)
    {
        if (_vm != null)
        {
            _vm.FrameReady -= Show;
            _vm.CloseRequested -= Close;
        }
        _vm = vm;
        if (vm != null)
        {
            vm.FrameReady += Show;
            vm.CloseRequested += Close;
        }
    }

    private (double X, double Y, double W, double H) Where(PointerEventArgs e)
    {
        var p = e.GetPosition(PictureHost);
        return (p.X, p.Y, PictureHost.Bounds.Width, PictureHost.Bounds.Height);
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_vm is not { IsControlAllowed: true } vm) return;
        var (x, y, w, h) = Where(e);
        vm.PointerInput(PointerAction.Move, x, y, w, h);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is not { IsControlAllowed: true } vm || ButtonOf(e.GetCurrentPoint(PictureHost).Properties.PointerUpdateKind) is not { } button) return;
        var (x, y, w, h) = Where(e);
        if (!vm.PointerInput(PointerAction.Down, x, y, w, h, button)) return;
        e.Pointer.Capture(PictureHost); // a drag past the edge keeps going (clamped to the edge)
        PictureHost.Focus();
        e.Handled = true;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_vm is not { } vm || ButtonOf(e.GetCurrentPoint(PictureHost).Properties.PointerUpdateKind) is not { } button) return;
        var (x, y, w, h) = Where(e);
        if (vm.PointerInput(PointerAction.Up, x, y, w, h, button)) e.Handled = true;
        if (e.Pointer.Captured == PictureHost && !AnyButtonHeld(e.GetCurrentPoint(PictureHost).Properties))
            e.Pointer.Capture(null);
    }

    /// <summary>Any mouse button still down (the side buttons too): the pointer stays captured until the last is released.</summary>
    internal static bool AnyButtonHeld(PointerPointProperties p) =>
        p.IsLeftButtonPressed || p.IsRightButtonPressed || p.IsMiddleButtonPressed || p.IsXButton1Pressed || p.IsXButton2Pressed;

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_vm is not { IsControlAllowed: true } vm) return;
        var (x, y, w, h) = Where(e);
        var sent = false;
        if (Math.Abs(e.Delta.Y) > 0) sent |= vm.PointerInput(PointerAction.Wheel, x, y, w, h, delta: (int)Math.Round(e.Delta.Y * 120));
        if (Math.Abs(e.Delta.X) > 0) sent |= vm.PointerInput(PointerAction.HWheel, x, y, w, h, delta: (int)Math.Round(-e.Delta.X * 120));
        if (sent) e.Handled = true;
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (_vm is not { IsControlAllowed: true } vm || KeyMap.ToWindows(e.Key, e.PhysicalKey) is not { } k) return;
        if (vm.KeyInput(k.Vk, k.Extended, e.RoutedEvent == KeyDownEvent)) e.Handled = true;
    }

    private static Ferry.Screen.Protocol.MouseButton? ButtonOf(PointerUpdateKind kind) => kind switch
    {
        PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.LeftButtonReleased => Ferry.Screen.Protocol.MouseButton.Left,
        PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased => Ferry.Screen.Protocol.MouseButton.Right,
        PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.MiddleButtonReleased => Ferry.Screen.Protocol.MouseButton.Middle,
        PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton1Released => Ferry.Screen.Protocol.MouseButton.X1,
        PointerUpdateKind.XButton2Pressed or PointerUpdateKind.XButton2Released => Ferry.Screen.Protocol.MouseButton.X2,
        _ => null,
    };

    private void Show(DecodedFrame frame)
    {
        if (_bitmap == null || _bitmap.PixelSize.Width != frame.Width || _bitmap.PixelSize.Height != frame.Height)
        {
            _bitmap = new WriteableBitmap(new PixelSize(frame.Width, frame.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            Picture.Source = _bitmap;
        }
        using (var fb = _bitmap.Lock())
        {
            var row = frame.Width * 4;
            for (var y = 0; y < frame.Height; y++)
                Marshal.Copy(frame.Bgra, y * row, fb.Address + y * fb.RowBytes, row);
        }
        Picture.InvalidateVisual();
    }
}

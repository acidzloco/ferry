using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Screen.Protocol;
using Ferry.Screen.Viewer;

namespace Ferry.Mobile.Views;

/// <summary>The full-screen remote picture. Frames arrive on the UI thread (the view model posts them).</summary>
public partial class ViewerView : UserControl
{
    private ScreenViewerViewModel? _vm;
    private (double X, double Y, double W, double H)? _lastTouch;

    public ViewerView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as ScreenViewerViewModel);
        DetachedFromVisualTree += (_, _) => Attach(null);
        AttachedToVisualTree += (_, _) => Attach(DataContext as ScreenViewerViewModel);
        Picture.PointerInput += (action, x, y, w, h, btn) =>
        {
            _lastTouch = (x, y, w, h);
            _vm?.PointerInput(action, x, y, w, h, btn);
        };
        Picture.TileDoubleTapped += idx => _vm?.FocusMonitor(idx);
        RightClickButton.Click += (_, _) => SendRightClick();
        KeyboardButton.Click += (_, _) => ToggleKeyboard();
        KeyWinButton.Click += (_, _) => TapVk(0x5B, extended: true);
        KeyEscButton.Click += (_, _) => TapVk(0x1B);
        KeyTabButton.Click += (_, _) => TapVk(0x09);
        KeyBkspButton.Click += (_, _) => TapVk(0x08);
        KeyEnterButton.Click += (_, _) => TapVk(0x0D);
        TouchKeyBox.AddHandler(KeyDownEvent, OnBoxKey, RoutingStrategies.Tunnel);
        TouchKeyBox.AddHandler(KeyUpEvent, OnBoxKey, RoutingStrategies.Tunnel);
        TouchKeyBox.TextChanged += OnBoxTextChanged;
    }

    private void Attach(ScreenViewerViewModel? vm)
    {
        if (_vm != null)
        {
            _vm.FrameReady -= Show;
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.MonitorsLayoutChanged -= SyncGrid;
        }
        _vm = vm;
        if (vm != null)
        {
            vm.FrameReady += Show;
            vm.PropertyChanged += OnVmPropertyChanged;
            vm.MonitorsLayoutChanged += SyncGrid;
        }
        if (vm is not { IsControlAllowed: true }) TouchKeyboardBar.IsVisible = false;
        SyncGrid();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ScreenViewerViewModel.IsNormalizedGrid) or nameof(ScreenViewerViewModel.CanUseNormalizedGrid))
            SyncGrid();
    }

    private void SyncGrid()
    {
        Picture.NormalizedGrid = _vm is { IsNormalizedGrid: true, CanUseNormalizedGrid: true };
        Picture.MonitorList = _vm?.CurrentMonitorList;
        Picture.InvalidateVisual();
    }

    private void Show(DecodedFrame frame) => Picture.Show(frame);

    private void SendRightClick()
    {
        if (_vm is not { IsControlAllowed: true } vm) return;
        var (x, y, w, h) = _lastTouch ?? (Picture.Bounds.Width / 2, Picture.Bounds.Height / 2, Picture.Bounds.Width, Picture.Bounds.Height);
        vm.PointerInput(PointerAction.Down, x, y, w, h, Ferry.Screen.Protocol.MouseButton.Right);
        vm.PointerInput(PointerAction.Up, x, y, w, h, Ferry.Screen.Protocol.MouseButton.Right);
    }

    private void ToggleKeyboard()
    {
        TouchKeyboardBar.IsVisible = !TouchKeyboardBar.IsVisible;
        if (TouchKeyboardBar.IsVisible) TouchKeyBox.Focus();
    }

    private void TapVk(int vk, bool extended = false)
    {
        if (_vm is not { IsControlAllowed: true } vm) return;
        // Touch-screen key buttons work without requiring a prior pointer hover.
        vm.PointerInput(PointerAction.Move, _lastTouch?.X ?? Picture.Bounds.Width / 2, _lastTouch?.Y ?? Picture.Bounds.Height / 2,
            Picture.Bounds.Width, Picture.Bounds.Height);
        vm.KeyInput(vk, extended, true);
        vm.KeyInput(vk, extended, false);
    }

    private void OnBoxKey(object? sender, KeyEventArgs e)
    {
        if (_vm is not { IsControlAllowed: true } vm || KeyMap.ToWindows(e.Key, e.PhysicalKey) is not { } k) return;
        vm.PointerInput(PointerAction.Move, _lastTouch?.X ?? Picture.Bounds.Width / 2, _lastTouch?.Y ?? Picture.Bounds.Height / 2,
            Picture.Bounds.Width, Picture.Bounds.Height);
        vm.KeyInput(k.Vk, k.Extended, e.RoutedEvent == KeyDownEvent);
    }

    private void OnBoxTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_vm is not { IsControlAllowed: true } vm || string.IsNullOrEmpty(TouchKeyBox.Text)) return;
        var text = TouchKeyBox.Text;
        TouchKeyBox.Text = "";
        vm.PointerInput(PointerAction.Move, _lastTouch?.X ?? Picture.Bounds.Width / 2, _lastTouch?.Y ?? Picture.Bounds.Height / 2,
            Picture.Bounds.Width, Picture.Bounds.Height);
        foreach (var ch in text)
        {
            if (CharToVk(ch) is not { } mapped) continue;
            if (mapped.Shift) vm.KeyInput(0x10, false, true);
            vm.KeyInput(mapped.Vk, false, true);
            vm.KeyInput(mapped.Vk, false, false);
            if (mapped.Shift) vm.KeyInput(0x10, false, false);
        }
    }

    private static (int Vk, bool Shift)? CharToVk(char ch) => ch switch
    {
        >= 'a' and <= 'z' => (ch - 'a' + 'A', false),
        >= 'A' and <= 'Z' => (ch, true),
        >= '0' and <= '9' => (ch, false),
        ' ' => (0x20, false),
        '\n' or '\r' => (0x0D, false),
        '\t' => (0x09, false),
        '.' => (0xBE, false),
        ',' => (0xBC, false),
        '-' => (0xBD, false),
        '_' => (0xBD, true),
        '/' => (0xBF, false),
        ':' => (0xBA, true),
        ';' => (0xBA, false),
        '=' => (0xBB, false),
        '+' => (0xBB, true),
        '@' => ('2', true),
        '!' => ('1', true),
        '?' => (0xBF, true),
        _ => null,
    };
}

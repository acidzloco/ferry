using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Ferry.App.Map;
using Ferry.Mobile.ViewModels;

namespace Ferry.Mobile.Views;

/// <summary>The map full screen. Upright it is as high as the screen, so wider than it, and starts at this phone's port;
/// turned sideways all of it fits.</summary>
public partial class MapFullView : UserControl
{
    private HomeViewModel? _vm;
    private bool _placed;

    public MapFullView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width > e.NewSize.Height != e.PreviousSize.Width > e.PreviousSize.Height) _placed = false; // turned
            MapPanel.Height = e.NewSize.Height;
            MapPanel.Width = Math.Max(e.NewSize.Width, e.NewSize.Height * MapLayout.Width / MapLayout.Height);
        };
        MapView.ViewChanged += UpdateEdit;
        Scroll.LayoutUpdated += (_, _) => ShowHome();
        DataContextChanged += (_, _) => Attach(DataContext as HomeViewModel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Attach(DataContext as HomeViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Attach(null);
    }

    private void Attach(HomeViewModel? vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm != null)
        {
            _vm.Edit.PropertyChanged -= OnChanged;
            _vm.Map.PropertyChanged -= OnChanged;
        }
        _vm = vm;
        if (vm == null) return;
        vm.Edit.PropertyChanged += OnChanged;
        vm.Map.PropertyChanged += OnChanged;
        UpdateEdit();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => UpdateEdit();

    private void UpdateEdit() => EditLayer.Update(MapView, _vm?.Edit);

    private void ShowHome()
    {
        if (_placed || Scroll.Viewport.Width < 1 || Scroll.Extent.Width <= Scroll.Viewport.Width) return;
        if (_vm?.Map.Scene.Ports.FirstOrDefault(p => p.IsThisDevice) is not { } home) return;
        _placed = true;
        var x = home.At.X * MapView.View.Scale + MapView.View.OffsetX - Scroll.Viewport.Width / 2;
        Scroll.Offset = new Vector(Math.Clamp(x, 0, Scroll.Extent.Width - Scroll.Viewport.Width), 0);
    }
}

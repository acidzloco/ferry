using Avalonia.Controls;
using Ferry.App.ViewModels;
using Ferry.Screen.Viewer;

namespace Ferry.Mobile.Views;

/// <summary>The full-screen remote picture. Frames arrive on the UI thread (the view model posts them).</summary>
public partial class ViewerView : UserControl
{
    private ScreenViewerViewModel? _vm;

    public ViewerView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as ScreenViewerViewModel);
        DetachedFromVisualTree += (_, _) => Attach(null);
        AttachedToVisualTree += (_, _) => Attach(DataContext as ScreenViewerViewModel);
    }

    private void Attach(ScreenViewerViewModel? vm)
    {
        if (_vm != null) _vm.FrameReady -= Show;
        _vm = vm;
        if (vm != null) vm.FrameReady += Show;
    }

    private void Show(DecodedFrame frame) => Picture.Show(frame);
}

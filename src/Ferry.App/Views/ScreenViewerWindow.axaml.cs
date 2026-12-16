using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Ferry.App.ViewModels;
using Ferry.Screen.Viewer;

namespace Ferry.App.Views;

/// <summary>Shows a remote screen. View only: no input is sent. Closing the window ends the session (Bye).</summary>
public partial class ScreenViewerWindow : Window
{
    private ScreenViewerViewModel? _vm;
    private WriteableBitmap? _bitmap;

    public ScreenViewerWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as ScreenViewerViewModel);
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

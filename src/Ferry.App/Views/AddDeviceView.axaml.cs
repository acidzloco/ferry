using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Ferry.App.Views;

public partial class AddDeviceView : UserControl
{
    public AddDeviceView()
    {
        InitializeComponent();
        NumberBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && NumberBox.IsVisible) Dispatcher.UIThread.Post(() => NumberBox.Focus());
        };
    }
}

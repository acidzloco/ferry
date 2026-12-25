using Avalonia;
using Avalonia.Controls;

namespace Ferry.App.Views;

/// <summary>The Shipyard page: shows every ship in the active theme so the owner can assign one per device.</summary>
public partial class ShipyardPage : UserControl
{
    public static readonly StyledProperty<int> GalleryColumnsProperty =
        AvaloniaProperty.Register<ShipyardPage, int>(nameof(GalleryColumns), 6);

    /// <summary>How many ship cards sit across one row (adapts from 900×560 up to wide desktop windows).</summary>
    public int GalleryColumns { get => GetValue(GalleryColumnsProperty); set => SetValue(GalleryColumnsProperty, value); }

    public ShipyardPage()
    {
        InitializeComponent();
        SizeChanged += (_, e) => UpdateColumns(e.NewSize.Width);
    }

    private void UpdateColumns(double width)
    {
        GalleryColumns = width switch
        {
            >= 960 => 6,
            >= 780 => 5,
            >= 560 => 4,
            >= 400 => 3,
            _ => 2,
        };
    }
}

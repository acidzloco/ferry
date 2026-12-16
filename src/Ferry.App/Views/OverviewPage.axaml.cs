using Avalonia;
using Avalonia.Controls;

namespace Ferry.App.Views;

public partial class OverviewPage : UserControl
{
    /// <summary>Below this width the devices go under the featured card.</summary>
    public const double TwoColumnWidth = 1000;

    public OverviewPage()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Arrange(e.NewSize.Width);
    }

    private void Arrange(double width)
    {
        var narrow = width < TwoColumnWidth;
        MainGrid.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(2, GridUnitType.Star);
        MainGrid.ColumnSpacing = narrow ? 0 : 18;
        Grid.SetColumn(DevicesPanel, narrow ? 0 : 1);
        Grid.SetRow(DevicesPanel, narrow ? 1 : 0);
    }
}

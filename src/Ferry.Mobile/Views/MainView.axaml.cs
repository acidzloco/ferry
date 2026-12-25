using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Ferry.Mobile.ViewModels;

namespace Ferry.Mobile.Views;

/// <summary>Pages + bottom navigation, the viewer overlay and the sheet layer. Android's Back goes to the shell.</summary>
public partial class MainView : UserControl
{
    private TopLevel? _top;

    private bool? _wide;

    public MainView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            var wide = e.NewSize.Width > e.NewSize.Height;
            if (wide == _wide || DataContext is not ShellViewModel shell) return;
            _wide = wide;
            shell.OnTurned(wide);
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _top = TopLevel.GetTopLevel(this);
        if (_top != null) _top.BackRequested += OnBackRequested;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_top != null) _top.BackRequested -= OnBackRequested;
        _top = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnBackRequested(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel shell) e.Handled = shell.HandleBack();
    }
}

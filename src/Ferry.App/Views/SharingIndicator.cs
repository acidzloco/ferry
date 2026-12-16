using System.ComponentModel;
using Avalonia.Threading;
using Ferry.App.ViewModels;

namespace Ferry.App.Views;

/// <summary>
/// Makes a running screen-sharing session impossible to miss: the always-on-top banner and the tray tooltip say who is
/// watching, for as long as they watch. Needed because "Only my allowed devices" lets a paired device in without a dialog.
/// </summary>
public sealed class SharingIndicator : IDisposable
{
    private readonly RemoteScreenViewModel _screen;
    private readonly Action<string?> _setTooltip;

    public SharingIndicator(RemoteScreenViewModel screen, Action<string?> setTooltip)
    {
        _screen = screen;
        _setTooltip = setTooltip;
        screen.PropertyChanged += OnChanged;
        Dispatcher.UIThread.Post(Update);
    }

    public SharingBannerWindow? Banner { get; private set; }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RemoteScreenViewModel.IsSharing) or nameof(RemoteScreenViewModel.SessionDevice))
            Dispatcher.UIThread.Post(Update);
    }

    private void Update()
    {
        if (_screen.IsSharing)
        {
            if (Banner == null)
            {
                Banner = new SharingBannerWindow { DataContext = _screen };
                Banner.Closed += (s, _) => { if (ReferenceEquals(Banner, s)) Banner = null; }; // the user may close it
                Banner.Show();
            }
            _setTooltip($"Ferry — {_screen.SessionDevice} is viewing your screen");
        }
        else
        {
            var banner = Banner;
            Banner = null;
            banner?.Close();
            _setTooltip(null);
        }
    }

    public void Dispose()
    {
        _screen.PropertyChanged -= OnChanged;
        Banner?.Close();
        Banner = null;
    }
}

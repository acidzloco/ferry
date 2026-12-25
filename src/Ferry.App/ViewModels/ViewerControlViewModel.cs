using CommunityToolkit.Mvvm.ComponentModel;
using Ferry.Screen.Host;

namespace Ferry.App.ViewModels;

/// <summary>One viewer of this PC's screen, with its own "allow control" switch.</summary>
public sealed partial class ViewerControlViewModel(ScreenSessionInfo session, Action<Guid, bool> set) : ObservableObject
{
    private bool _showing;

    public Guid Id => session.Id;
    public string Device => session.Device;
    public string Text => $"{session.Device} ({session.Ip})";

    [ObservableProperty] public partial bool CanControl { get; private set; }
    [ObservableProperty] public partial bool HasControl { get; set; }

    /// <summary>What the server says; not a click.</summary>
    public void Show(bool canControl, bool hasControl)
    {
        _showing = true;
        try { (CanControl, HasControl) = (canControl, hasControl); }
        finally { _showing = false; }
    }

    partial void OnHasControlChanged(bool value)
    {
        if (!_showing) set(Id, value);
    }
}

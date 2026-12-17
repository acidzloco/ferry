using CommunityToolkit.Mvvm.ComponentModel;
using Ferry.Core.Server;

namespace Ferry.App.ViewModels;

/// <summary>One server account on the Server page, with how much its shared folder holds.</summary>
public sealed partial class UserRowViewModel(FtpUser user) : ObservableObject
{
    public FtpUser User { get; } = user;
    public string Name => User.Name;
    public string RootPath => User.RootPath;
    public bool ReadOnly => User.ReadOnly;

    /// <summary>"→ PS5 Ruang Tamu" when files this account uploads land in a PS5's staging folder (and get pushed).</summary>
    public string? PushHint { get; init; }

    /// <summary>"3.0 MB · 2 files" once counted; empty while counting.</summary>
    [ObservableProperty] public partial string Used { get; set; } = "";
}

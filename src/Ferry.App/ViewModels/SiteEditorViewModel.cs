using CommunityToolkit.Mvvm.ComponentModel;
using Ferry.Core.Remote;
using Ferry.Core.Sites;

namespace Ferry.App.ViewModels;

/// <summary>The fields of the "Site" dialog.</summary>
public sealed partial class SiteEditorViewModel : ObservableObject
{
    private bool _portTyped;
    private bool _settingPort;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsValid))] public partial string Name { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsValid))] public partial string Host { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsValid))] public partial int Port { get; set; } = 21;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsSftp))] public partial Protocol Protocol { get; set; } = Protocol.Ftp;
    [ObservableProperty] public partial string User { get; set; } = "";
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial string PrivateKeyPath { get; set; } = "";
    [ObservableProperty] public partial string Folder { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsValid))] public partial int MaxConnections { get; set; } = 2;
    /// <summary>The host's remote screen port (View screen).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsValid))] public partial int ScreenPort { get; set; } = Site.DefaultScreenPort;

    /// <summary>The device kind (icon on Overview; PS5 and phones have no View screen).</summary>
    [ObservableProperty] public partial SiteKind Kind { get; set; } = SiteKind.PC;

    public IReadOnlyList<Protocol> Protocols { get; } = Enum.GetValues<Protocol>();
    public IReadOnlyList<SiteKind> Kinds { get; } = Enum.GetValues<SiteKind>();
    public bool IsSftp => Protocol == Protocol.Sftp;

    public bool IsValid => !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(Host)
        && Port is >= 1 and <= 65535 && MaxConnections is >= 1 and <= 8 && ScreenPort is >= 1 and <= 65535;

    public static SiteEditorViewModel New() => new();

    /// <summary>PS5 running an FTP payload (nexHEN ftpsrv): plain FTP on 2121, one connection at a time.</summary>
    public static SiteEditorViewModel Ps5()
    {
        var e = new SiteEditorViewModel { Name = "PS5", User = "anonymous", MaxConnections = 1, Kind = SiteKind.PS5 };
        e.Port = 2121;
        return e;
    }

    public static SiteEditorViewModel FromProfile(string name, ConnectionProfile p, string? folder, int screenPort = Site.DefaultScreenPort,
        SiteKind kind = SiteKind.PC)
    {
        var e = new SiteEditorViewModel
        {
            Name = name, Host = p.Host, Protocol = p.Protocol, User = p.User, Password = p.Password ?? "",
            PrivateKeyPath = p.PrivateKeyPath ?? "", Folder = folder ?? "", MaxConnections = p.MaxConnections,
        };
        e.Port = p.Port;
        e.ScreenPort = screenPort;
        e.Kind = kind;
        return e;
    }

    partial void OnPortChanged(int value)
    {
        if (!_settingPort) _portTyped = true;
    }

    partial void OnProtocolChanged(Protocol value)
    {
        if (_portTyped) return;
        _settingPort = true;
        Port = ConnectionProfile.DefaultPort(value);
        _settingPort = false;
    }

    /// <summary>The profile to save. The saved certificate pin survives only if host, port and protocol are unchanged.</summary>
    public ConnectionProfile ToProfile(ConnectionProfile? before)
    {
        var host = Host.Trim();
        var sameEndpoint = before != null && string.Equals(before.Host, host, StringComparison.OrdinalIgnoreCase)
            && before.Port == Port && before.Protocol == Protocol;
        return new ConnectionProfile(host, Port, Protocol, string.IsNullOrWhiteSpace(User) ? "anonymous" : User.Trim(),
            Password.Length == 0 ? null : Password,
            string.IsNullOrWhiteSpace(PrivateKeyPath) ? null : PrivateKeyPath.Trim(),
            sameEndpoint ? before!.PinnedFingerprint : null,
            MaxConnections);
    }
}

using CommunityToolkit.Mvvm.ComponentModel;
using Ferry.Core.Push;
using Ferry.Core.Remote;
using Ferry.Core.Sites;

namespace Ferry.App.ViewModels;

/// <summary>The fields of the "Site" dialog.</summary>
public sealed partial class SiteEditorViewModel : ObservableObject
{
    private bool _portTyped;
    private bool _settingPort;
    private bool _stagingTyped;
    private bool _settingStaging;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsValid))] public partial string Name { get; set; } = "";

    /// <summary>PS5: the PC folder whose files Push sends to the console (created on save).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsValid))] public partial string StagingFolder { get; set; } = "";
    /// <summary>PS5: the console folder pushed files go to.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsValid)), NotifyPropertyChangedFor(nameof(PushTargetError))]
    public partial string PushTarget { get; set; } = Site.DefaultPushTarget;
    [ObservableProperty] public partial bool PushEnabled { get; set; }

    /// <summary>AI helpers may use this site (off by default; needs <see cref="AiRemoteFolder"/>).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsValid)), NotifyPropertyChangedFor(nameof(AiRemoteFolderError))]
    public partial bool AiEnabled { get; set; }

    /// <summary>The one folder on this site an AI may use (PS5: pre-filled with the Push target).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsValid)), NotifyPropertyChangedFor(nameof(AiRemoteFolderError))]
    public partial string AiRemoteFolder { get; set; } = "";

    public string? AiRemoteFolderError => !AiEnabled ? null
        : string.IsNullOrWhiteSpace(AiRemoteFolder) ? "Choose the folder on this site the AI may use"
        : AiRemoteFolder.Trim().StartsWith('/') ? null : "Start with / (for example /data/ferry).";
    [ObservableProperty] public partial bool PushVerifyReadBack { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsValid))] public partial string Host { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsValid)), NotifyPropertyChangedFor(nameof(PortWarning))] public partial int Port { get; set; } = 21;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsSftp))] public partial Protocol Protocol { get; set; } = Protocol.Ftp;
    [ObservableProperty] public partial string User { get; set; } = "";
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial string PrivateKeyPath { get; set; } = "";
    [ObservableProperty] public partial string Folder { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsValid))] public partial int MaxConnections { get; set; } = 2;
    /// <summary>The host's remote screen port (View screen).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsValid)), NotifyPropertyChangedFor(nameof(PortWarning))] public partial int ScreenPort { get; set; } = Site.DefaultScreenPort;

    /// <summary>One port cannot carry both; typing the screen port as the files port is the usual slip.</summary>
    public string? PortWarning => !IsPs5 && Port == ScreenPort
        ? $"This is also the screen port, so files will not work. Ferry's files port is usually {FerryFilesPort}." : null;
    private const int FerryFilesPort = 2121;

    /// <summary>The device kind (icon on Overview; PS5 and phones have no View screen).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsPs5)), NotifyPropertyChangedFor(nameof(IsValid)), NotifyPropertyChangedFor(nameof(PortWarning))]
    public partial SiteKind Kind { get; set; } = SiteKind.PC;

    /// <summary>The Push section is shown (and checked) for PS5 sites only.</summary>
    public bool IsPs5 => Kind == SiteKind.PS5;

    /// <summary>Not a PS5: where files dropped on the device go.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsValid)), NotifyPropertyChangedFor(nameof(DropFolderError))]
    public partial string DropFolder { get; set; } = Site.DefaultDropFolder;
    public string? DropFolderError => DropFolder.Trim().StartsWith('/') ? null : "Start with / (for example /Ferry).";

    public string? PushTargetError => PushTarget.StartsWith('/') ? null : "Start with / (for example /data/ferry).";

    public IReadOnlyList<Protocol> Protocols { get; } = Enum.GetValues<Protocol>();
    public IReadOnlyList<SiteKind> Kinds { get; } = Enum.GetValues<SiteKind>();
    public bool IsSftp => Protocol == Protocol.Sftp;

    /// <summary>False on the phone: Push, its staging folder and AI helpers are PC features, so those fields are hidden
    /// and neither checked nor saved (a desktop site edited on the phone keeps them).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsValid))] public partial bool PushAvailable { get; set; } = true;

    public bool IsValid => !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(Host)
        && Port is >= 1 and <= 65535 && MaxConnections is >= 1 and <= 8 && ScreenPort is >= 1 and <= 65535
        && (!IsPs5 || !PushAvailable || (!string.IsNullOrWhiteSpace(StagingFolder) && PushTargetError == null))
        && (IsPs5 || DropFolderError == null)
        && (!PushAvailable || AiRemoteFolderError == null);

    partial void OnPushAvailableChanged(bool value)
    {
        if (!value && !_stagingTyped) SetStaging(""); // no PC folder is suggested (or created) on the phone
    }

    /// <summary>An editor opened for a NEW site (Add / Add PS5 / a host found on the LAN): the phone sheet says
    /// "Add site" even when the fields come prefilled.</summary>
    public bool IsNew { get; init; }

    public static SiteEditorViewModel New() => new() { IsNew = true };

    /// <summary>PS5 running an FTP payload (nexHEN ftpsrv): plain FTP on 2121, one connection at a time.</summary>
    public static SiteEditorViewModel Ps5()
    {
        var e = new SiteEditorViewModel { IsNew = true, Name = "PS5", User = "anonymous", MaxConnections = 1, Kind = SiteKind.PS5 };
        e.Port = 2121;
        e.SetStaging(StagingPaths.DefaultFor(e.Name));
        e.AiRemoteFolder = e.PushTarget;
        return e;
    }

    /// <summary>The editor for a saved site, push settings included.</summary>
    public static SiteEditorViewModel FromSite(Site site, ConnectionProfile resolved)
    {
        var e = FromProfile(site.Name, resolved, site.Folder, site.ScreenPort, site.Kind);
        if (site.StagingFolder != null) { e.StagingFolder = site.StagingFolder; e._stagingTyped = true; }
        e.DropFolder = site.DropFolder;
        e.PushTarget = site.PushTarget;
        e.PushEnabled = site.PushEnabled;
        e.PushVerifyReadBack = site.PushVerifyReadBack;
        e.AiRemoteFolder = site.AiRemoteFolder ?? (site.Kind == SiteKind.PS5 ? site.PushTarget : "");
        e.AiEnabled = site.AiEnabled;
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
        e.SetStaging(StagingPaths.DefaultFor(name));
        return e;
    }

    private void SetStaging(string path)
    {
        _settingStaging = true;
        StagingFolder = path;
        _settingStaging = false;
    }

    partial void OnStagingFolderChanged(string value)
    {
        if (!_settingStaging) _stagingTyped = true;
    }

    partial void OnNameChanged(string value)
    {
        if (!_stagingTyped && PushAvailable) SetStaging(StagingPaths.DefaultFor(value)); // the default follows the name until edited
    }

    partial void OnKindChanged(SiteKind value)
    {
        if (value == SiteKind.PS5 && !_stagingTyped && PushAvailable) SetStaging(StagingPaths.DefaultFor(Name));
        if (value == SiteKind.PS5 && string.IsNullOrWhiteSpace(AiRemoteFolder)) AiRemoteFolder = PushTarget;
    }

    /// <summary>Creates the staging folder (PS5). Returns an error to show, or null.</summary>
    public string? EnsureStagingFolder()
    {
        if (!IsPs5 || !PushAvailable) return null;
        try
        {
            Directory.CreateDirectory(StagingFolder.Trim());
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"Can't create the staging folder {StagingFolder}: {ex.Message}";
        }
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

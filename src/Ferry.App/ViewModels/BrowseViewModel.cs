using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.Core.Remote;
using Ferry.Core.Sites;

namespace Ferry.App.ViewModels;

/// <summary>The Browse page: quick-connect bar, local and remote panes, transfer queue.</summary>
public sealed partial class BrowseViewModel : ObservableObject
{
    private readonly SiteStore _sites;
    private bool _portTyped;
    private bool _settingPort;

    public BrowseViewModel(SiteStore sites, IDialogService dialogs, ITicker ticker, Func<AppSettings> settings,
        Ferry.Core.Push.SiteLeaseRegistry? leases = null, IUiDispatcher? ui = null, PushHub? push = null,
        Ferry.Core.Ai.DestinationLocks? locks = null, Ferry.Core.Ai.AiSiteConnections? ai = null)
    {
        _sites = sites;
        Connection = new ConnectionViewModel(sites, dialogs, settings, leases, ui: ui, locks: locks);
        Local = new LocalPaneViewModel(dialogs);
        Remote = new RemotePaneViewModel(Connection, dialogs);
        Queue = new QueueViewModel(ticker, dialogs);
        Queue.AttachPush(push);
        Queue.AttachAi(ai, locks);
        Local.TransferRequested = entries => UploadPathsAsync(entries.Select(e => e.FullPath).ToList(), Remote.Path);
        Remote.TransferRequested = entries => DownloadEntriesAsync(entries, Local.Path);
        Connection.Connected += () => Queue.Attach(Connection.Queue, Connection.KeyOf, Connection.SiteId);
        Connection.Disconnected += () =>
        {
            Queue.Attach(null);
            Remote.Clear();
        };
    }

    public ConnectionViewModel Connection { get; }
    public LocalPaneViewModel Local { get; }
    public RemotePaneViewModel Remote { get; }
    public QueueViewModel Queue { get; }

    public IReadOnlyList<Protocol> Protocols { get; } = Enum.GetValues<Protocol>();

    [ObservableProperty] public partial string Host { get; set; } = "";
    [ObservableProperty] public partial int Port { get; set; } = 21;
    [ObservableProperty] public partial Protocol Protocol { get; set; } = Protocol.Ftp;
    [ObservableProperty] public partial string User { get; set; } = "";
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial string? Error { get; set; }

    /// <summary>Refresh of the target pane once the queue is idle after the last upload/download (awaitable in tests).</summary>
    public Task? PendingRefresh { get; private set; }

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

    [RelayCommand]
    private async Task QuickConnectAsync()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            Error = "Enter a host";
            return;
        }
        if (Port is < 1 or > 65535)
        {
            Error = "Port must be between 1 and 65535";
            return;
        }
        var user = string.IsNullOrWhiteSpace(User) ? "anonymous" : User.Trim();
        await ConnectAsync(new ConnectionProfile(Host.Trim(), Port, Protocol, user, Password), null, null);
    }

    /// <summary>Connects to a saved site and opens its last folders.</summary>
    public async Task ConnectSiteAsync(Site site)
    {
        var profile = _sites.Resolve(site);
        Host = profile.Host;
        _settingPort = true;
        Protocol = profile.Protocol;
        Port = profile.Port;
        _settingPort = false;
        User = profile.User;
        Password = "";
        if (await ConnectAsync(profile, site.Id, site.LastRemotePath) && site.LastLocalPath is { } local)
            await Local.NavigateAsync(local);
    }

    private async Task<bool> ConnectAsync(ConnectionProfile profile, Guid? siteId, string? startPath)
    {
        Error = null;
        if (!await Connection.ConnectAsync(profile, siteId, CancellationToken.None))
        {
            Error = Connection.Error;
            return false;
        }
        if (startPath == null || !await Remote.NavigateAsync(startPath)) await Remote.NavigateAsync("/");
        return true;
    }

    [RelayCommand]
    private async Task DisconnectAsync()
    {
        if (Connection.SiteId is { } id) _sites.UpdateLastPaths(id, Remote.Path, Local.Path);
        await Connection.DisconnectAsync();
    }

    [RelayCommand]
    private Task UploadAsync() => UploadPathsAsync(Local.Selected.Select(e => e.FullPath).ToList(), Remote.Path);

    [RelayCommand]
    private Task DownloadAsync() => DownloadEntriesAsync(Remote.Selected.ToList(), Local.Path);

    /// <summary>Queues files and folders (e.g. dropped from Explorer) for upload into <paramref name="remoteDir"/>.</summary>
    public async Task UploadPathsAsync(IReadOnlyList<string> localPaths, string remoteDir)
    {
        if (Connection.Queue is not { } q)
        {
            Error = "Connect to a server first";
            return;
        }
        if (localPaths.Count == 0) return;
        if (remoteDir.Length == 0) remoteDir = "/";
        Error = null;
        try
        {
            foreach (var path in localPaths)
            {
                var name = Path.GetFileName(path.TrimEnd('\\', '/'));
                var target = remoteDir.TrimEnd('/') + "/" + name;
                if (Directory.Exists(path)) await Connection.WalkAsync(r => q.EnqueueFolderUploadAsync(path, target, r, CancellationToken.None));
                else q.EnqueueUpload(path, target);
            }
        }
        catch (Exception e) when (RemoteErrors.IsExpected(e))
        {
            Error = e.Message;
        }
        PendingRefresh = RefreshWhenIdleAsync(q, Remote);
    }

    public async Task DownloadEntriesAsync(IReadOnlyList<FileEntryViewModel> entries, string localDir)
    {
        if (Connection.Queue is not { } q)
        {
            Error = "Connect to a server first";
            return;
        }
        if (entries.Count == 0) return;
        if (localDir.Length == 0)
        {
            Error = "Open a folder on this PC first";
            return;
        }
        Error = null;
        var unsafeNames = entries.Where(e => !IsPlainName(e.Name)).Select(e => e.Name).ToList();
        if (unsafeNames.Count > 0)
        {
            Error = "Skipped unsafe name(s) from the server: " + string.Join(", ", unsafeNames);
            entries = entries.Where(e => IsPlainName(e.Name)).ToList();
        }
        try
        {
            foreach (var e in entries)
            {
                var target = Path.Combine(localDir, e.Name);
                if (e.IsDirectory) await Connection.WalkAsync(r => q.EnqueueFolderDownloadAsync(e.FullPath, target, r, CancellationToken.None));
                else q.EnqueueDownload(e.FullPath, target);
            }
        }
        catch (Exception e) when (RemoteErrors.IsExpected(e))
        {
            Error = e.Message;
        }
        PendingRefresh = RefreshWhenIdleAsync(q, Local);
    }

    /// <summary>A single file or folder name that stays inside the target folder (no "..", separators, drive letters).</summary>
    private static bool IsPlainName(string name) =>
        name.Length > 0 && name is not ("." or "..") && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && name == Path.GetFileName(name);

    private async Task RefreshWhenIdleAsync(Core.Transfer.TransferQueue q, FilePaneViewModel pane)
    {
        try
        {
            await q.WhenIdleAsync(CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (ReferenceEquals(Connection.Queue, q)) await pane.RefreshCommand.ExecuteAsync(null); // not after a disconnect
    }
}

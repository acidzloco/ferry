using Ferry.Core.Push;
using Ferry.Core.Ai;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Sites;
using Ferry.Core.Storage;
using Ferry.Core.Transfer;
using Ferry.Mobile.Services;

namespace Ferry.Mobile.ViewModels;

/// <summary>A file row with its selection mark (the phone has no list-box selection: tap and long-press rules apply).</summary>
public sealed partial class EntryRow(FileEntryViewModel entry) : ObservableObject
{
    public FileEntryViewModel Entry { get; } = entry;
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>
/// Files on the phone: one pane at a time (Phone | Remote). Tap opens a folder or selects one file; long-press starts
/// multi-select. Remote's action downloads into the Phone pane's folder (or the default download folder from the root list);
/// Phone's action uploads into the Remote pane's folder. Transfers go through phone storage (the composite).
/// </summary>
public sealed partial class FilesViewModel : ObservableObject, IBackTarget
{
    private readonly SiteStore _sites;
    private readonly Func<CompositeFileSystem> _phoneFiles;
    private readonly IStorageAccess _storage;
    private readonly Func<string?> _defaultDownloadRoot;
    private readonly DeviceSender? _sender;

    public FilesViewModel(SiteStore sites, IDialogService dialogs, ITicker ticker, Func<AppSettings> settings,
        Func<CompositeFileSystem> phoneFiles, IStorageAccess storage, Func<string?> defaultDownloadRoot, IUiDispatcher? ui = null,
        DeviceSender? sender = null, SiteLeaseRegistry? leases = null, DestinationLocks? locks = null)
    {
        _sites = sites;
        _phoneFiles = phoneFiles;
        _storage = storage;
        _defaultDownloadRoot = defaultDownloadRoot;
        Connection = new ConnectionViewModel(sites, dialogs, settings, leases, ui: ui, locks: locks, local: new CurrentFileSystem(phoneFiles));
        Phone = new PhoneFilesPaneViewModel(dialogs, phoneFiles);
        Remote = new RemotePaneViewModel(Connection, dialogs);
        Queue = new QueueViewModel(ticker, dialogs);
        _sender = sender;
        Queue.AttachSender(sender);
        Connection.Connected += () => Queue.Attach(Connection.Queue, Connection.KeyOf, Connection.SiteId);
        Connection.Disconnected += () =>
        {
            Queue.Attach(null);
            Remote.Clear();
        };
        Track(Phone, PhoneRows);
        Track(Remote, RemoteRows);
        _ = Phone.NavigateAsync("");
    }

    public ConnectionViewModel Connection { get; }
    public PhoneFilesPaneViewModel Phone { get; }
    public RemotePaneViewModel Remote { get; }
    public QueueViewModel Queue { get; }
    public ObservableCollection<EntryRow> PhoneRows { get; } = [];
    public ObservableCollection<EntryRow> RemoteRows { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowRemote), nameof(ActionText), nameof(Active))]
    public partial bool ShowPhone { get; set; } = true;
    public bool ShowRemote => !ShowPhone;
    public string ActionText => ShowPhone ? "Upload" : "Download to Phone";
    public FilePaneViewModel Active => ShowPhone ? Phone : Remote;

    [ObservableProperty] public partial bool SelectMode { get; private set; }
    [ObservableProperty] public partial string? Error { get; set; }

    partial void OnShowPhoneChanged(bool value) => EndSelect();

    [RelayCommand] private void ShowPhonePane() => ShowPhone = true;
    [RelayCommand] private void ShowRemotePane() => ShowPhone = false;

    /// <summary>Keeps the row list and the marks in step with a pane's entries and selection.</summary>
    private static void Track(FilePaneViewModel pane, ObservableCollection<EntryRow> rows)
    {
        void Rebuild()
        {
            rows.Clear();
            foreach (var e in pane.Entries) rows.Add(new EntryRow(e) { IsSelected = pane.Selected.Contains(e) });
        }
        pane.Entries.CollectionChanged += (_, _) => Rebuild();
        pane.Selected.CollectionChanged += (_, _) =>
        {
            foreach (var r in rows) r.IsSelected = pane.Selected.Contains(r.Entry);
        };
        Rebuild();
    }

    private FilePaneViewModel PaneOf(FileEntryViewModel entry) => Phone.Entries.Contains(entry) ? Phone : Remote;

    /// <summary>Tap: in select mode adds or removes the row; otherwise opens a folder or selects just this file.</summary>
    public void Tap(FileEntryViewModel entry)
    {
        var pane = PaneOf(entry);
        if (SelectMode)
        {
            if (!pane.Selected.Remove(entry)) pane.Selected.Add(entry);
            return;
        }
        if (entry.IsDirectory)
        {
            _ = pane.NavigateAsync(entry.FullPath);
            return;
        }
        pane.Selected.Clear();
        pane.Selected.Add(entry);
    }

    /// <summary>Long-press: starts multi-select with this row selected.</summary>
    public void LongPress(FileEntryViewModel entry)
    {
        var pane = PaneOf(entry);
        if (!SelectMode) pane.Selected.Clear();
        SelectMode = true;
        if (!pane.Selected.Contains(entry)) pane.Selected.Add(entry);
    }

    private void EndSelect()
    {
        SelectMode = false;
        Phone.Selected.Clear();
        Remote.Selected.Clear();
    }

    // ---- drag to a device ----

    /// <summary>The devices files can be dropped on (set by the composition).</summary>
    public Func<IReadOnlyList<HomeDeviceViewModel>>? Devices { get; set; }
    /// <summary>Selected phone files are under the finger: the device strip shows.</summary>
    [ObservableProperty] public partial bool IsDragging { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNoTargets))] public partial IReadOnlyList<HomeDeviceViewModel> DropTargets { get; private set; } = [];
    public bool HasNoTargets => DropTargets.Count == 0;
    /// <summary>"3 files" under the finger; "Send 3 files to Rig" once over a device.</summary>
    [ObservableProperty] public partial string DragText { get; private set; } = "";
    [ObservableProperty] public partial string DropText { get; private set; } = "";
    /// <summary>What became of the last drop while it is not in Queue yet.</summary>
    [ObservableProperty] public partial string? Notice { get; private set; }

    public bool BeginDrag()
    {
        if (_sender == null || !ShowPhone || Phone.Selected.All(e => e.FullPath.Length == 0)) return false;
        DropTargets = Devices?.Invoke() ?? [];
        DragText = Phone.Selected.Count == 1 ? Phone.Selected[0].Name : $"{Phone.Selected.Count} items";
        IsDragging = true;
        DragOver(null);
        return true;
    }

    public void DragOver(HomeDeviceViewModel? device)
    {
        foreach (var d in DropTargets) d.IsDropTarget = ReferenceEquals(d, device);
        DropText = HasNoTargets ? "Add a device first, on Home" : device == null ? $"Send {DragText} to…" : $"Send {DragText} to {device.Name}";
    }

    /// <summary>Let go: over a device sends the files; anywhere else keeps the selection.</summary>
    public async Task EndDragAsync(HomeDeviceViewModel? device)
    {
        DragOver(null);
        IsDragging = false;
        if (device == null || _sender == null) return;
        var paths = Phone.Selected.Select(e => e.FullPath).Where(p => p.Length > 0).ToList();
        EndSelect();
        Error = null;
        Notice = $"Sending to {device.Name}…";
        var result = await _sender.SendAsync(device.Row.Site.Id, paths, CancellationToken.None);
        Notice = result.Ok ? $"On the way to {device.Name}. See Queue." : null;
        Error = result.Message;
    }

    /// <summary>Back on Files: ends multi-select first, then goes up one folder. False at the top (the shell goes to Home).</summary>
    public bool GoUp()
    {
        if (SelectMode)
        {
            EndSelect();
            return true;
        }
        if (ShowPhone) return Phone.GoUp();
        if (Remote.Path is "" or "/") return false;
        _ = Remote.UpCommand.ExecuteAsync(null);
        return true;
    }

    bool IBackTarget.GoBack() => GoUp();

    /// <summary>A device was tapped on Home: connects and shows the site's folder.</summary>
    public async Task OpenSiteAsync(Site site)
    {
        Error = null;
        ShowPhone = false;
        if (!await Connection.ConnectAsync(_sites.Resolve(site), site.Id, CancellationToken.None))
        {
            Error = Connection.Error;
            return;
        }
        if (site.LastRemotePath is not { } start || !await Remote.NavigateAsync(start)) await Remote.NavigateAsync("/");
    }

    [RelayCommand]
    private Task ActAsync() => ShowPhone ? UploadSelectedAsync() : DownloadSelectedAsync();

    public async Task UploadSelectedAsync()
    {
        var paths = Phone.Selected.Select(e => e.FullPath).Where(p => p.Length > 0).ToList();
        EndSelect();
        if (Connection.Queue is not { } q) { Error = "Open a device first: tap it on Home."; return; }
        if (paths.Count == 0) return;
        var remoteDir = Remote.Path.Length == 0 ? "/" : Remote.Path;
        var fs = _phoneFiles();
        Error = null;
        try
        {
            foreach (var path in paths)
            {
                var target = remoteDir.TrimEnd('/') + "/" + fs.FileName(path);
                if (fs.Stat(path)?.IsFolder == true) await Connection.WalkAsync(r => q.EnqueueFolderUploadAsync(path, target, r, CancellationToken.None));
                else q.EnqueueUpload(path, target);
            }
        }
        catch (Exception e) when (RemoteErrors.IsExpected(e) || e is UnauthorizedAccessException)
        {
            Error = RemoteErrors.Describe(e);
        }
    }

    public async Task DownloadSelectedAsync()
    {
        var entries = Remote.Selected.ToList();
        EndSelect();
        if (Connection.Queue is not { } q) { Error = "Open a device first: tap it on Home."; return; }
        if (entries.Count == 0) return;
        var localDir = Phone.Path.Length > 0 ? Phone.Path : _defaultDownloadRoot() ?? _phoneFiles().Roots.FirstOrDefault()?.Path;
        if (localDir == null) { Error = "Add a phone folder first (Files → Phone → Add folder…)."; return; }
        var fs = _phoneFiles();
        Error = null;
        var skipped = new List<string>();
        try
        {
            foreach (var e in entries)
            {
                string target;
                try { target = fs.Combine(localDir, e.Name); }
                catch (UnauthorizedAccessException) { skipped.Add(e.Name); continue; } // a name that can't be a phone file name
                if (e.IsDirectory) await Connection.WalkAsync(r => q.EnqueueFolderDownloadAsync(e.FullPath, target, r, CancellationToken.None, skipped));
                else q.EnqueueDownload(e.FullPath, target);
            }
        }
        catch (Exception e) when (RemoteErrors.IsExpected(e) || e is UnauthorizedAccessException)
        {
            Error = RemoteErrors.Describe(e);
        }
        if (skipped.Count > 0) Error = "Skipped unsafe name(s) from the server: " + string.Join(", ", skipped);
    }

    /// <summary>Phone storage changed (a folder added or revoked, All-files toggled): refresh the root list, and leave a folder
    /// that no longer exists for the root list.</summary>
    public void OnStorageChanged()
    {
        var roots = _phoneFiles().Roots;
        var path = Phone.Path;
        var inside = path.Length == 0 || roots.Any(r => path == r.Path || path.StartsWith(r.Path + "/", StringComparison.Ordinal));
        _ = Phone.NavigateAsync(inside ? path : "");
    }

    /// <summary>Grants another phone folder through the system picker and shows the root list.</summary>
    [RelayCommand]
    private async Task AddFolderAsync()
    {
        if (await _storage.PickTreeAsync() is null) return;
        ShowPhone = true;
        await Phone.NavigateAsync("");
    }

    /// <summary>Pauses every running and waiting transfer (the system stopped the transfer service); Resume in Queue.</summary>
    public void PauseActive()
    {
        foreach (var q in Queues())
            foreach (var i in q.Snapshot())
                if (i.State is TransferState.Running or TransferState.Queued) q.Pause(i.Id);
    }

    /// <summary>The Files connection's queue and those of files sent to a device.</summary>
    private IEnumerable<TransferQueue> Queues() =>
        [.. Connection.Queue is { } q ? new[] { q } : [], .. (_sender?.Queues ?? []).Select(s => s.Queue)];

    /// <summary>Running / queued work for the transfer notification: (count, bytes done, bytes total).</summary>
    public (int Running, long Done, long Total) Activity()
    {
        var active = Queues().SelectMany(q => q.Snapshot()).Where(i => i.State is TransferState.Running or TransferState.Queued).ToList();
        return (active.Count, active.Sum(i => i.TransferredBytes), active.Sum(i => i.TotalBytes));
    }
}

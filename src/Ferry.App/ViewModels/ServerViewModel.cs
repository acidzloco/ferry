using System.Collections.ObjectModel;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.Core.Server;

namespace Ferry.App.ViewModels;

public sealed record SessionRowViewModel(Guid Id, string Remote, string User, string Security, string Transfer, string Since);

/// <summary>The Server page: Ferry's own FTP/FTPS server, its users, live sessions and activity.</summary>
public sealed partial class ServerViewModel : ObservableObject, IAsyncDisposable
{
    private const int MaxActivity = 500;
    private const string TlsWarning = "Plain FTP from outside is unsafe: passwords and files travel unencrypted. Keep this on unless every client is on your home network or Tailscale.";

    private readonly AppPaths _paths;
    private readonly Func<AppSettings> _settings;
    private readonly Action<AppSettings> _save;
    private readonly UserStore _users;
    private readonly IUiDispatcher _ui;
    private readonly IDialogService _dialogs;
    private readonly IStartupRegistration _startup;
    private readonly bool _loading;
    private FtpServer? _server;
    private X509Certificate2? _certificate;
    private readonly NetworkTrust? _trust;
    private readonly Func<IEnumerable<Ferry.Core.Sites.Site>>? _sites;

    private readonly WriteLog? _writeLog;

    public ServerViewModel(AppPaths paths, Func<AppSettings> settings, Action<AppSettings> save, UserStore users, IUiDispatcher ui, IDialogService dialogs,
        IStartupRegistration? startup = null, NetworkTrust? trust = null, Func<IEnumerable<Ferry.Core.Sites.Site>>? sites = null,
        WriteLog? writeLog = null)
    {
        _sites = sites;
        _writeLog = writeLog;
        _startup = startup ?? NoStartup.Instance;
        _trust = trust;
        _paths = paths;
        _settings = settings;
        _save = save;
        _users = users;
        _ui = ui;
        _dialogs = dialogs;
        _loading = true;
        var s = settings().Server;
        Port = s.Port;
        PassiveFirst = s.PassiveFirst;
        PassiveLast = s.PassiveLast;
        PassiveAddress = s.PassiveAddress ?? "";
        RequireTlsForNonLan = s.RequireTlsForNonLan;
        StartWithApp = s.StartWithApp;
        StartWithWindows = settings().StartWithWindows;
        CloseToTray = settings().CloseToTray;
        Warning = s.RequireTlsForNonLan ? null : TlsWarning;
        _loading = false;
        ReloadUsers();
        users.AccountChanged += _ => ui.Post(ReloadUsers); // pairing and Paired devices change accounts too
    }

    /// <summary>Test aid: adjust the options before the server starts (e.g. bind to loopback).</summary>
    internal Action<FtpServerOptions>? ConfigureOptions { get; set; }

    [ObservableProperty] public partial bool IsRunning { get; set; }
    [ObservableProperty] public partial string StatusText { get; set; } = "Stopped";
    [ObservableProperty] public partial string? Warning { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool RestartNeeded { get; set; }
    [ObservableProperty] public partial string Fingerprint { get; set; } = "";
    [ObservableProperty] public partial int ActualPort { get; set; }

    [ObservableProperty] public partial int Port { get; set; }
    [ObservableProperty] public partial int PassiveFirst { get; set; }
    [ObservableProperty] public partial int PassiveLast { get; set; }
    [ObservableProperty] public partial string PassiveAddress { get; set; } = "";
    [ObservableProperty] public partial bool RequireTlsForNonLan { get; set; }
    [ObservableProperty] public partial bool StartWithApp { get; set; }
    [ObservableProperty] public partial bool StartWithWindows { get; set; }
    [ObservableProperty] public partial bool CloseToTray { get; set; }

    public ObservableCollection<string> Addresses { get; } = [];
    public ObservableCollection<SessionRowViewModel> Sessions { get; } = [];
    public ObservableCollection<string> Activity { get; } = [];
    public ObservableCollection<UserRowViewModel> Users { get; } = [];

    partial void OnPortChanged(int value) => Update(s => s.Port = value);
    partial void OnPassiveFirstChanged(int value) => Update(s => s.PassiveFirst = value);
    partial void OnPassiveLastChanged(int value) => Update(s => s.PassiveLast = value);
    partial void OnPassiveAddressChanged(string value) => Update(s => s.PassiveAddress = string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    partial void OnStartWithAppChanged(bool value) => Update(s => s.StartWithApp = value, restart: false);

    partial void OnCloseToTrayChanged(bool value)
    {
        if (_loading) return;
        var all = _settings();
        all.CloseToTray = value;
        _save(all);
    }

    private bool _revertingStartup;

    partial void OnStartWithWindowsChanged(bool value)
    {
        if (_loading || _revertingStartup) return;
        try
        {
            _startup.Apply(value);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Error = $"Could not change Start with Windows: {e.Message}";
            _revertingStartup = true;
            StartWithWindows = !value; // box and saved setting stay as they were
            _revertingStartup = false;
            return;
        }
        var all = _settings();
        all.StartWithWindows = value;
        _save(all);
    }

    partial void OnRequireTlsForNonLanChanged(bool value)
    {
        Warning = value ? null : TlsWarning;
        Update(s => s.RequireTlsForNonLan = value);
    }

    private void Update(Action<ServerSettings> change, bool restart = true)
    {
        if (_loading) return;
        var all = _settings();
        change(all.Server);
        _save(all);
        if (restart && IsRunning) RestartNeeded = true;
    }

    [RelayCommand]
    private Task StartAsync() => StartAsync(needsUser: true);

    /// <summary>"Turn on" in Add device: now, and whenever Ferry starts. With no account yet nobody can sign in; the
    /// pairing makes the first one.</summary>
    public async Task StartForPairingAsync()
    {
        await StartAsync(needsUser: false);
        if (IsRunning) StartWithApp = true;
    }

    private async Task StartAsync(bool needsUser)
    {
        if (IsRunning) return;
        Error = null;
        if (needsUser && _users.Users.Count == 0)
        {
            Error = "Add a user first";
            return;
        }
        var s = _settings().Server;
        if (s.Port is < 0 or > 65535)
        {
            Error = "Port must be between 1 and 65535";
            return;
        }
        if (s.PassiveFirst < 1024 || s.PassiveLast > 65535 || s.PassiveFirst > s.PassiveLast)
        {
            Error = "Passive ports must be a range between 1024 and 65535 (first ≤ last)";
            return;
        }
        try
        {
            _certificate ??= CertificateProvider.LoadOrCreate(_paths.Certificate);
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
        {
            Error = $"Could not load the server certificate ({_paths.Certificate}): {e.Message}. Delete that file to make a new one.";
            return;
        }
        Fingerprint = CertificateProvider.Fingerprint(_certificate);
        var options = s.ToOptions();
        if (_trust != null) options.Trust = _trust;
        options.WriteLog = _writeLog ?? new WriteLog(_paths.ServerWrites); // shared with AI helpers' writes
        ConfigureOptions?.Invoke(options);
        var server = new FtpServer(options, _users, _certificate);
        server.Activity += message => _ui.Post(() => AddActivity(message));
        server.SessionChanged += _ => _ui.Post(RefreshSessions);
        ServerChanged?.Invoke(server); // before the first client can upload
        try
        {
            await server.StartAsync(CancellationToken.None);
        }
        catch (SocketException e)
        {
            ServerChanged?.Invoke(null);
            await server.DisposeAsync();
            Error = e.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? $"Port {options.Port} is in use by another program. Pick another port."
                : e.Message;
            return;
        }
        _server = server;
        ActualPort = server.Port;
        IsRunning = true;
        RestartNeeded = false;
        StatusText = $"Running on port {server.Port}";
        Addresses.Clear();
        foreach (var ip in NetworkInfo.LanAddresses()) Addresses.Add($"LAN  {ip}:{server.Port}");
        if (NetworkInfo.TailscaleAddress() is { } ts) Addresses.Add($"Tailscale  {ts}:{server.Port}");
    }

    /// <summary>Stops the listener without awaiting on this thread (safe to call from the UI thread at session end).</summary>
    public void StopNow(TimeSpan wait)
    {
        if (_server is not { } server) return;
        _server = null;
        Task.Run(async () => await server.DisposeAsync()).Wait(wait);
        Stopped();
    }

    [RelayCommand]
    private async Task StopAsync()
    {
        if (_server is not { } server) return;
        _server = null;
        await server.DisposeAsync();
        Stopped();
    }

    /// <summary>Who is connected to this server right now (read on each UI tick by the map).</summary>
    public IReadOnlyList<SessionInfo> LiveSessions => _server is { } s ? [.. s.Sessions] : [];

    /// <summary>The running server (null when stopped), for features that follow its uploads (PS5 push).</summary>
    public event Action<FtpServer?>? ServerChanged;

    private void Stopped()
    {
        ServerChanged?.Invoke(null);
        IsRunning = false;
        RestartNeeded = false;
        StatusText = "Stopped";
        Addresses.Clear();
        Sessions.Clear();
    }

    /// <summary>Starts the server if the user asked for it to start with Ferry.</summary>
    public Task AutoStartAsync() => _settings().Server.StartWithApp && _users.Users.Count > 0 ? StartAsync(needsUser: true) : Task.CompletedTask;

    [RelayCommand]
    private void Kick(SessionRowViewModel? row)
    {
        if (row != null) _server?.Kick(row.Id);
    }

    [RelayCommand]
    private async Task NewUserAsync()
    {
        var edit = await _dialogs.EditUserAsync(null);
        if (edit != null) await AddUserAsync(edit.Name, edit.Password, edit.Folder, edit.ReadOnly);
    }

    [RelayCommand]
    private async Task EditUserAsync(FtpUser? user)
    {
        if (user == null) return;
        var edit = await _dialogs.EditUserAsync(new UserEdit(user.Name, "", user.RootPath, user.ReadOnly));
        if (edit == null) return;
        if (edit.Password.Length == 0)
        {
            Error = "Enter the password again to save changes";
            return;
        }
        Error = null;
        var name = edit.Name.Trim();
        if (name.Length == 0) Error = "Name and password are required";
        else if (!Directory.Exists(edit.Folder)) Error = $"Folder not found: {edit.Folder}";
        else
        {
            try { _users.Rename(user.Name, name, edit.Password, edit.Folder, edit.ReadOnly); }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException) { Error = e.Message; }
            ReloadUsers();
        }
    }

    public Task AddUserAsync(string name, string password, string folder, bool readOnly)
    {
        Error = null;
        if (string.IsNullOrWhiteSpace(name) || password.Length == 0) Error = "Name and password are required";
        else if (!Directory.Exists(folder)) Error = $"Folder not found: {folder}";
        else
        {
            try { _users.AddOrUpdate(name.Trim(), password, folder, readOnly); }
            catch (ArgumentException e) { Error = e.Message; }
            ReloadUsers();
        }
        return Task.CompletedTask;
    }

    [RelayCommand]
    private async Task RemoveUserAsync(FtpUser? user)
    {
        if (user == null || !await _dialogs.ConfirmAsync("Remove user", $"Remove \"{user.Name}\"? They will no longer be able to log in.")) return;
        _users.Remove(user.Name);
        ReloadUsers();
    }

    internal void AddActivity(string message)
    {
        Activity.Insert(0, $"{DateTime.Now:HH:mm:ss}  {message}");
        while (Activity.Count > MaxActivity) Activity.RemoveAt(Activity.Count - 1);
    }

    private void RefreshSessions()
    {
        Sessions.Clear();
        if (_server == null) return;
        foreach (var s in _server.Sessions.OrderBy(s => s.Since))
            Sessions.Add(new SessionRowViewModel(s.Id, s.Remote.ToString(), s.User ?? "(logging in)", s.Tls ? "TLS" : "plain",
                s.CurrentTransfer ?? "", s.Since.ToLocalTime().ToString("HH:mm:ss")));
    }

    private void ReloadUsers()
    {
        Users.Clear();
        foreach (var u in _users.Users.OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase))
        {
            var row = new UserRowViewModel(u) { PushHint = PushHints.For(u.RootPath, _sites?.Invoke() ?? []) };
            Users.Add(row);
            // Counting a big folder takes a while: off the UI thread, shown when done.
            _ = Task.Run(() =>
            {
                var (bytes, files) = FolderUsage.Measure(u.RootPath, CancellationToken.None);
                var text = $"{Format.Bytes(bytes)} · {files} {(files == 1 ? "file" : "files")}";
                _ui.Post(() => row.Used = text);
            });
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}

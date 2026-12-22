using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ferry.App.Services;
using Ferry.Core.Discovery;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Core.Storage;
using Ferry.Screen.Auth;

namespace Ferry.Mobile.Services;

/// <summary>
/// Shares files FROM this phone: a small FTP server over ONE folder the owner picked with the system folder picker
/// (a granted SAF tree, <c>saf:&lt;key&gt;</c>), announced on the LAN as <c>_ferry._tcp</c> so a PC running Ferry lists
/// this phone under "Found on your network". Off by default; nothing is shared until the owner starts it.
/// The granted tree is the jail (<see cref="SafFileSystem"/> + the FTP server's VirtualFileSystem); the whole storage
/// cannot be shared. The password lives in the Keystore-sealed secret store, the user store holds only its hash.
/// </summary>
public sealed class PhoneHost : IAsyncDisposable
{
    public const int DefaultPort = 2121;
    public const string PasswordSecretKey = "phone-host-password";
    private const int PassiveFirst = 40000;
    private const int PassiveLast = 40050;

    private readonly IPlatform _platform;
    private readonly AppPaths _paths;
    private readonly ILog _log;
    private readonly Func<string> _deviceName;
    private readonly TimeProvider _time;
    private readonly int _port;
    private readonly Lock _gate = new();
    private FtpServer? _server;
    private NetworkTrust? _trust;
    private SystemAdapterLookup? _adapters;
    private X509Certificate2? _certificate;

    public PhoneHost(IPlatform platform, AppPaths paths, ILog log, Func<string> deviceName, TimeProvider? time = null,
        int port = DefaultPort)
    {
        _platform = platform;
        _paths = paths;
        _log = log;
        _deviceName = deviceName;
        _time = time ?? TimeProvider.System;
        _port = port;
    }

    public bool IsRunning
    {
        get { lock (_gate) return _server != null; }
    }

    /// <summary>Why the last start failed, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>The port the server is on (the real one after start).</summary>
    public int Port { get; private set; }

    public string? Fingerprint { get; private set; }

    public string? UserName { get; private set; }

    /// <summary>Started, stopped, a session came or went, or an error was set (any thread).</summary>
    public event Action? Changed;

    /// <summary>A fresh share password: 12 characters, no 0/O/1/I to read out on a phone.</summary>
    public static string NewPassword()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var chars = new char[12];
        for (var i = 0; i < chars.Length; i++) chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        return new string(chars);
    }

    /// <summary>
    /// Why <paramref name="tree"/> can't be shared (null = fine). The system folder picker grants one folder; a grant of
    /// the whole storage volume (tree id "primary:" or "home:") is refused — make a folder just for sharing.
    /// </summary>
    public static string? TreeProblem(GrantedTree? tree)
    {
        if (tree == null || string.IsNullOrWhiteSpace(tree.Key) || string.IsNullOrWhiteSpace(tree.Uri))
            return "Pick a folder to share first (a folder just for sharing, for example Download/Ferry).";
        var at = tree.Uri.IndexOf("/tree/", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return "That folder isn't usable (unexpected grant).";
        var id = Uri.UnescapeDataString(tree.Uri[(at + 6)..]);
        if (id.Length == 0 || id.EndsWith(':') || id.EndsWith('/'))
            return "That is the whole storage (or a drive). Pick a folder just for sharing, for example Download/Ferry.";
        return null;
    }

    /// <summary>Starts sharing <paramref name="tree"/> as <paramref name="user"/> (one account: this one).</summary>
    public async Task<bool> StartAsync(GrantedTree tree, string user, string password)
    {
        lock (_gate)
        {
            if (_server != null) return true;
        }
        Error = null;
        if (TreeProblem(tree) is { } why)
        {
            Fail(why);
            return false;
        }
        if (string.IsNullOrWhiteSpace(user) || user.Trim().Length > 32 || password is null || password.Length < 6)
        {
            Fail("Give a user name (up to 32 characters) and a password of at least 6 characters.");
            return false;
        }
        var root = PhonePaths.SafScheme + tree.Key;
        var fs = new SafFileSystem(root, tree.Uri, _platform.Storage.Documents, tree.Name);
        try
        {
            if (fs.Stat(root) is not { IsFolder: true })
            {
                Fail(SafFileSystem.LostText(tree.Name) + " Pick the folder again.");
                return false;
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            Fail(e.Message);
            return false;
        }
        try
        {
            _certificate ??= CertificateProvider.LoadOrCreate(_paths.Certificate);
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
        {
            Fail("Could not load the phone's server certificate: " + e.Message);
            return false;
        }
        var users = new UserStore(_paths.Users);
        foreach (var other in users.Users.Where(u => !string.Equals(u.Name, user.Trim(), StringComparison.OrdinalIgnoreCase)).Select(u => u.Name).ToList())
            users.Remove(other);
        try
        {
            users.AddOrUpdate(user.Trim(), password, root, readOnly: false);
        }
        catch (ArgumentException e)
        {
            Fail(e.Message);
            return false;
        }
        _trust ??= new NetworkTrust(_adapters ??= new SystemAdapterLookup(null)); // Android: every up adapter counts as Private (LAN)
        var options = new FtpServerOptions
        {
            Port = _port,
            PassiveFirst = PassiveFirst,
            PassiveLast = PassiveLast,
            Trust = _trust,
            AcceptFrom = AcceptFrom.Trusted,
            RequireTlsForNonLan = true,
            WriteLog = new WriteLog(_paths.ServerWrites),
            FileSystem = fs,
        };
        var server = new FtpServer(options, users, _certificate);
        server.SessionChanged += _ => Changed?.Invoke();
        try
        {
            await server.StartAsync(CancellationToken.None);
        }
        catch (SocketException e)
        {
            await server.DisposeAsync();
            Fail(e.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? $"Port {_port} is in use on the phone by another app."
                : "The FTP server could not start (" + e.SocketErrorCode + ").");
            return false;
        }
        lock (_gate) _server = server;
        Port = server.Port;
        UserName = user.Trim();
        Fingerprint = CertificateProvider.Fingerprint(_certificate);
        Error = null;
        Changed?.Invoke();
        return true;
    }

    public async Task StopAsync()
    {
        FtpServer? server;
        lock (_gate)
        {
            server = _server;
            _server = null;
        }
        if (server == null) return;
        try { await server.DisposeAsync(); }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        Changed?.Invoke();
    }

    /// <summary>The mDNS announcement of a running host (null when it isn't running). DeviceId = ADR 0001 over the
    /// phone's Keystore public key.</summary>
    public MdnsAdvertisement? Advertisement()
    {
        if (!IsRunning) return null;
        var name = _deviceName();
        var (_, lan) = MachineInfo.CurrentAddresses();
        IPAddress[] addresses = lan != null && IPAddress.TryParse(lan, out var a) ? [a] : [];
        var label = FerryService.SanitizeLabel(name);
        var id = DeviceId.Of(_platform.DeviceKey.PublicKey);
        return new MdnsAdvertisement(label, label.ToLowerInvariant(), addresses, (ushort)Port, 0, id, name);
    }

    private void Fail(string why)
    {
        Error = why;
        _log.Info("host: " + why);
        Changed?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _adapters?.Dispose();
        _adapters = null;
        _trust = null;
        _certificate?.Dispose();
        _certificate = null;
    }
}

using System.Text.Json;

namespace Ferry.Core.Server;

/// <summary>Server accounts persisted as JSON. Passwords are stored only as PBKDF2 hashes.</summary>
public sealed class UserStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _jsonPath;
    private readonly Lock _lock = new();
    private List<FtpUser> _users;

    public UserStore(string jsonPath)
    {
        _jsonPath = jsonPath;
        _users = File.Exists(jsonPath)
            ? JsonSerializer.Deserialize<List<FtpUser>>(File.ReadAllText(jsonPath)) ?? []
            : [];
    }

    public IReadOnlyList<FtpUser> Users { get { lock (_lock) return _users.ToList(); } }

    /// <summary>An account was added, changed, renamed or removed: the name those sessions logged in with (the old
    /// name for a rename). A running server ends its live sessions for it — a renamed or removed user must not keep
    /// the old folder and rights. Raised after the change is saved, outside the lock.</summary>
    public event Action<string>? AccountChanged;

    public void AddOrUpdate(string name, string password, string rootPath, bool readOnly)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("User name required", nameof(name));
        CheckRoot(rootPath);
        var user = new FtpUser(name, PasswordHasher.Hash(password), rootPath, readOnly);
        lock (_lock)
        {
            var i = _users.FindIndex(u => Same(u.Name, name));
            if (i >= 0) _users[i] = user with { DeviceId = _users[i].DeviceId }; else _users.Add(user);
            Save();
        }
        AccountChanged?.Invoke(name);
    }

    /// <summary>
    /// Replaces account <paramref name="oldName"/> with <paramref name="newName"/> (the old name can no longer log in).
    /// Throws InvalidOperationException if another account already uses the new name.
    /// </summary>
    public void Rename(string oldName, string newName, string password, string rootPath, bool readOnly)
    {
        if (string.IsNullOrWhiteSpace(newName)) throw new ArgumentException("User name required", nameof(newName));
        CheckRoot(rootPath);
        var user = new FtpUser(newName, PasswordHasher.Hash(password), rootPath, readOnly);
        lock (_lock)
        {
            if (_users.Any(u => Same(u.Name, newName) && !Same(u.Name, oldName)))
                throw new InvalidOperationException($"A user named \"{newName}\" already exists.");
            var i = _users.FindIndex(u => Same(u.Name, oldName));
            if (i >= 0) _users[i] = user with { DeviceId = _users[i].DeviceId }; else _users.Add(user);
            Save();
        }
        AccountChanged?.Invoke(oldName); // the sessions signed in as the old name end
    }

    public bool Remove(string name)
    {
        bool removed;
        lock (_lock)
        {
            removed = _users.RemoveAll(u => Same(u.Name, name)) > 0;
            if (removed) Save();
        }
        if (removed) AccountChanged?.Invoke(name);
        return removed;
    }

    /// <summary>The account made for a paired device, or null.</summary>
    public FtpUser? OfDevice(string deviceId)
    {
        lock (_lock) return _users.FirstOrDefault(u => u.DeviceId == deviceId);
    }

    /// <summary>Gives a paired device its account: replaces the one it had, never someone else's.</summary>
    public void SetForDevice(string deviceId, string name, string password, string rootPath)
    {
        CheckRoot(rootPath);
        PutForDevice(deviceId, new FtpUser(name, PasswordHasher.Hash(password), rootPath, false) { DeviceId = deviceId });
    }

    /// <summary>Puts back exactly the account a paired device had (null = none).</summary>
    public void PutForDevice(string deviceId, FtpUser? user)
    {
        List<string> changed;
        lock (_lock)
        {
            if (user != null && _users.Any(u => Same(u.Name, user.Name) && u.DeviceId != deviceId))
                throw new InvalidOperationException($"A user named \"{user.Name}\" already exists.");
            changed = [.. _users.Where(u => u.DeviceId == deviceId).Select(u => u.Name)];
            if (changed.Count == 0 && user == null) return;
            _users.RemoveAll(u => u.DeviceId == deviceId);
            if (user != null)
            {
                _users.Add(user);
                if (!changed.Exists(n => Same(n, user.Name))) changed.Add(user.Name);
            }
            Save();
        }
        foreach (var name in changed) AccountChanged?.Invoke(name);
    }

    public bool Contains(string name)
    {
        lock (_lock) return _users.Any(u => Same(u.Name, name));
    }

    public FtpUser? Authenticate(string name, string password)
    {
        FtpUser? user;
        lock (_lock) user = _users.FirstOrDefault(u => Same(u.Name, name));
        return user != null && PasswordHasher.Verify(password, user.PasswordHash) ? user : null;
    }

    /// <summary>Throws ArgumentException (with the reason) for a folder that may not be shared: see <see cref="ShareRoot"/>.</summary>
    private static void CheckRoot(string rootPath)
    {
        if (Storage.PhonePaths.IsSaf(rootPath)) return; // a granted phone folder: its tree is the jail (SafFileSystem)
        if (ShareRoot.Problem(rootPath) is { } why) throw new ArgumentException(why); // no parameter name: the message is shown as is
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void Save()
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(_jsonPath));
        if (dir != null) Directory.CreateDirectory(dir);
        var tmp = _jsonPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_users, Json));
        File.Move(tmp, _jsonPath, overwrite: true);
    }
}

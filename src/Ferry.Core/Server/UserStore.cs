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

    public void AddOrUpdate(string name, string password, string rootPath, bool readOnly)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("User name required", nameof(name));
        CheckRoot(rootPath);
        var user = new FtpUser(name, PasswordHasher.Hash(password), rootPath, readOnly);
        lock (_lock)
        {
            var i = _users.FindIndex(u => Same(u.Name, name));
            if (i >= 0) _users[i] = user; else _users.Add(user);
            Save();
        }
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
            if (i >= 0) _users[i] = user; else _users.Add(user);
            Save();
        }
    }

    public bool Remove(string name)
    {
        lock (_lock)
        {
            var removed = _users.RemoveAll(u => Same(u.Name, name)) > 0;
            if (removed) Save();
            return removed;
        }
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

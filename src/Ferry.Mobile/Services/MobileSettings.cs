using System.Text.Json;

namespace Ferry.Mobile.Services;

/// <summary>The phone's own settings (JSON in the private files folder; no secrets — the host password lives in the
/// Keystore-sealed secret store). A missing or damaged file = defaults.</summary>
public sealed record MobileSettings(string? DeviceName, string? DefaultDownloadRoot, IReadOnlyList<GrantedTree> Trees, bool TouchControl = false,
    string? HostTreeKey = null, string? HostUser = null)
{
    public const string FileName = "mobile-settings.json";
    public static MobileSettings Default { get; } = new(null, null, []);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static MobileSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return Default;
            var loaded = JsonSerializer.Deserialize<MobileSettings>(File.ReadAllText(path), Json);
            return loaded == null ? Default : loaded with { Trees = loaded.Trees ?? [] };
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            return Default;
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, path, overwrite: true);
    }
}

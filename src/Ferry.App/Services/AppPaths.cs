namespace Ferry.App.Services;

/// <summary>Where Ferry keeps its files (Windows: %AppData%\Ferry).</summary>
public sealed class AppPaths(string root)
{
    public static AppPaths Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ferry"));

    public string Root { get; } = root;
    public string Settings => Path.Combine(Root, "settings.json");
    public string Sites => Path.Combine(Root, "sites.json");
    public string Users => Path.Combine(Root, "users.json");
    public string Certificate => Path.Combine(Root, "server.pfx");
    public string Secrets => Path.Combine(Root, "secrets.dat");
    /// <summary>The Overview map: ports, own picture, animation.</summary>
    public string OverviewMap => Path.Combine(Root, "overview.json");
    public string MapPictures => Path.Combine(Root, "map");
    public string Logs => Path.Combine(Root, "logs");
    /// <summary>The server's record of changes in shared folders (who, when, path — no contents).</summary>
    public string ServerWrites => Path.Combine(Logs, "server-writes.log");
    /// <summary>The owner's Logbook: who connected, when and which files moved (one JSON line per entry).</summary>
    public string Logbook => Path.Combine(Root, "logbook.jsonl");
    /// <summary>Devices the user chose to "Always allow" for remote screen (public keys only).</summary>
    public string ScreenDevices => Path.Combine(Root, "screen-devices.json");
    /// <summary>Paired devices: names, kinds and dates (no secrets).</summary>
    public string Paired => Path.Combine(Root, "paired.json");
    /// <summary>Per-PS5-site push records (what was sent, per file version; no contents).</summary>
    public string PushRecords => Path.Combine(Root, "push");
    public string PushRecord(Guid siteId) => Path.Combine(PushRecords, $"{siteId}.json");
}

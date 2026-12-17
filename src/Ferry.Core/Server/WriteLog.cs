using System.Globalization;
using System.Net;
using System.Text;

namespace Ferry.Core.Server;

/// <summary>
/// One line per completed change in a shared folder — time (UTC), user, address, verb and the user's own path (and the
/// new path for a rename), tab-separated. Never file contents or the folder's real location on this PC. Kept to
/// <c>maxBytes</c> by moving the full file to "name.1" (one old file kept).
/// </summary>
public sealed class WriteLog(string path, long maxBytes = 1 << 20, TimeProvider? time = null)
{
    private readonly Lock _gate = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public string Path { get; } = path;

    public void Record(string user, IPAddress from, string verb, string virtualPath, string? to = null)
    {
        var line = new StringBuilder()
            .Append(_time.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))
            .Append('\t').Append(Clean(user))
            .Append('\t').Append(NetworkClassifier.Normalize(from))
            .Append('\t').Append(Clean(verb))
            .Append('\t').Append(Clean(virtualPath));
        if (to != null) line.Append('\t').Append(Clean(to));
        line.Append(Environment.NewLine);
        lock (_gate)
        {
            try
            {
                if (System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path)) is { } dir) Directory.CreateDirectory(dir);
                if (File.Exists(Path) && new FileInfo(Path).Length + line.Length > maxBytes) File.Move(Path, Path + ".1", overwrite: true);
                File.AppendAllText(Path, line.ToString());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The log must never stop a transfer; a full or locked disk only loses log lines.
            }
        }
    }

    /// <summary>Tabs, line breaks and other control characters become '?': a file name can't forge a line or a field.</summary>
    private static string Clean(string s) => string.Create(s.Length, s, (span, src) =>
    {
        for (var i = 0; i < src.Length; i++) span[i] = char.IsControl(src[i]) ? '?' : src[i];
    });
}

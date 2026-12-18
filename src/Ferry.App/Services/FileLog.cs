using System.Text;
using System.Text.RegularExpressions;

namespace Ferry.App.Services;

public interface ILog
{
    void Info(string message);
    void Error(string message, Exception? error = null);
}

public sealed class NullLog : ILog
{
    public static NullLog Instance { get; } = new();
    public void Info(string message) { }
    public void Error(string message, Exception? error = null) { }
}

/// <summary>
/// Plain text log at folder\<paramref name="fileName"/> (ferry.log), rotated at <paramref name="maxBytes"/> keeping <paramref name="keep"/> files.
/// Every line is redacted (passwords, tokens). Logging never throws: a log that cannot be written is skipped.
/// </summary>
public sealed partial class FileLog(string folder, long maxBytes = 1_048_576, int keep = 5, string fileName = "ferry.log") : ILog
{
    private readonly Lock _gate = new();
    private string Current => Path.Combine(folder, fileName);

    public void Info(string message) => Write("INFO ", message);

    public void Error(string message, Exception? error = null) =>
        Write("ERROR", error == null ? message : $"{message}{Environment.NewLine}{error}");

    private void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {Redact(message)}{Environment.NewLine}";
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(folder);
                var size = File.Exists(Current) ? new FileInfo(Current).Length : 0;
                if (size > 0 && size + Encoding.UTF8.GetByteCount(line) > maxBytes) Rotate();
                File.AppendAllText(Current, line, Encoding.UTF8);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A log must never take the app down.
            }
        }
    }

    /// <summary>
    /// Moves ferry.log aside first; only if that worked are older files shifted. A log held open by a viewer
    /// therefore keeps all history and just grows past the limit until it can be rotated.
    /// </summary>
    private void Rotate()
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        string Name(int i) => Path.Combine(folder, i == 0 ? fileName : $"{stem}.{i}{ext}");
        var aside = Path.Combine(folder, $"{stem}.rotating");
        try
        {
            File.Move(Name(0), aside, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return; // keep appending to the current file
        }
        File.Delete(Name(keep - 1));
        for (var i = keep - 2; i >= 1; i--)
            if (File.Exists(Name(i))) File.Move(Name(i), Name(i + 1), overwrite: true);
        File.Move(aside, Name(1), overwrite: true);
    }

    /// <summary>Masks secrets that may appear in server replies, URLs or exception text.</summary>
    public static string Redact(string line)
    {
        line = UrlCredentials().Replace(line, "$1***@");
        line = PassCommand().Replace(line, "$1***");
        line = JsonSecret().Replace(line, "$1***$3");
        line = KeyValue().Replace(line, "$1***");
        line = AuthHeader().Replace(line, "$1***");
        return line;
    }

    private const string Keys = @"(?:[a-z]+_)?(?:password|passwd|pwd|pass|passphrase|token|secret|apikey|api_key)";

    [GeneratedRegex(@"(\b[a-z][a-z0-9+.-]*://[^/\s:@]+:)[^\s]*@", RegexOptions.IgnoreCase)]
    private static partial Regex UrlCredentials();

    [GeneratedRegex(@"(\bPASS\s+)\S+", RegexOptions.IgnoreCase)]
    private static partial Regex PassCommand();

    [GeneratedRegex(@"((?<![A-Za-z0-9])" + Keys + @"\s*[=:]\s*[""']?)[^\s""'&;,]+", RegexOptions.IgnoreCase)]
    private static partial Regex KeyValue();

    [GeneratedRegex(@"(""" + Keys + @"""\s*:\s*"")([^""]*)("")", RegexOptions.IgnoreCase)]
    private static partial Regex JsonSecret();

    [GeneratedRegex(@"(\b(?:Bearer|Basic)\s+)\S+", RegexOptions.IgnoreCase)]
    private static partial Regex AuthHeader();
}

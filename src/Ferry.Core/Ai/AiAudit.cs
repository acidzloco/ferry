using System.Globalization;

namespace Ferry.Core.Ai;

/// <summary>
/// The AI helpers' audit log (logs\ai-helpers.log): one line per tool call and per event. Locations are names
/// ("site:Box"), never hosts or users; listings are counted, never named; server texts never get in (callers pass
/// "failed: couldn't reach ..."). Every text is escaped, so a path can't fake a line or hide its real name.
/// </summary>
public sealed class AiAudit(Action<string> write, TimeProvider time)
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _named = [];

    public void Call(AiClientIdentity c, string tool, string? where, string decision, string? result = null)
    {
        var now = Stamp();
        var key = Short(c.Key);
        lock (_gate)
        {
            if (!c.Unknown && _named.Add(c.Key))
                Write($"{now} client #{key} = {SafeText.Escape(c.ImagePath ?? "?")}{(c.ScriptPath is { } s ? " " + SafeText.Escape(s) : "")}");
            Write($"{now} {SafeText.Escape(c.Label)} #{key} {tool}{(where == null ? "" : " " + SafeText.Escape(where))} -> " +
                $"{SafeText.Escape(decision)}{(result == null ? "" : " " + SafeText.Escape(result))}");
        }
    }

    /// <summary>Connect / allow / deny / forget / on / off / kill switch.</summary>
    public void Event(string text)
    {
        var line = $"{Stamp()} {SafeText.Escape(text)}";
        lock (_gate) Write(line);
    }

    private static string Short(string key) => key.Length > 8 ? key[..8] : key;

    private string Stamp() => time.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private void Write(string line)
    {
        try { write(line); }
        catch (Exception) { /* an audit file that can't be written must not break the tool call */ }
    }
}

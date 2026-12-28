using System.Globalization;

namespace Ferry.Core.Logs;

/// <summary>What a Logbook line is about: the remote screen, control, a file, a server sign-in, or a refusal.</summary>
public enum LogbookKind { Screen, Control, File, SignIn, Refused }

/// <summary>
/// One line in the owner's Logbook: when (UTC), which device (or user), which kind and a short text. File lines also
/// carry the file's name, size, direction and outcome, so they read the same everywhere. Callers never pass
/// passwords, share codes, tokens, typed keys, clipboard, window titles or file contents — and
/// <see cref="Logbook"/> escapes every text anyway.
/// </summary>
public sealed record LogbookEntry(
    DateTimeOffset TimeUtc,
    LogbookKind Kind,
    string Device,
    string Text,
    string? Name = null,
    long? Bytes = null,
    bool? Upload = null,
    bool? Ok = null);

/// <summary>Short, fixed wordings for Logbook lines: one place, so the page and the file always agree.</summary>
public static class LogbookText
{
    private static readonly string[] Units = ["KB", "MB", "GB", "TB"];

    public static string Size(long bytes)
    {
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        double d = bytes;
        var unit = -1;
        while (d >= 1024 && unit < Units.Length - 1) { d /= 1024; unit++; }
        return d.ToString("0.0", CultureInfo.InvariantCulture) + " " + Units[unit];
    }

    /// <summary>"upload notes.txt · 1.2 MB · done". Outcome: done, failed, skipped or cancelled.</summary>
    public static string File(bool upload, string name, long bytes, string outcome) =>
        $"{(upload ? "upload" : "download")} {name} · {Size(bytes)} · {outcome}";

    /// <summary>The last part of a path (either slash); "?" when there is nothing left.</summary>
    public static string NameOf(string path)
    {
        var cut = path.LastIndexOfAny(['/', '\\']);
        var name = cut >= 0 ? path[(cut + 1)..] : path;
        return name.Length == 0 ? "?" : name;
    }
}

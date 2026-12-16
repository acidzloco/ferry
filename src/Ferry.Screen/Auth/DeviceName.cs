using System.Globalization;
using System.Text;

namespace Ferry.Screen.Auth;

/// <summary>Device names come from the other side: strip control/format characters and cap them before showing them.</summary>
public static class DeviceName
{
    public const int MaxLength = 64;
    public const string Unknown = "Unknown device";

    public static string Clean(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return Unknown;
        var sb = new StringBuilder(Math.Min(raw.Length, MaxLength * 2));
        foreach (var c in raw)
        {
            var cat = char.GetUnicodeCategory(c);
            if (char.IsControl(c) || cat is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) continue;
            sb.Append(c);
        }
        var s = sb.ToString().Trim();
        if (s.Length > MaxLength)
        {
            s = s[..MaxLength];
            if (char.IsHighSurrogate(s[^1])) s = s[..^1];
            s = s.TrimEnd();
        }
        return s.Length == 0 ? Unknown : s;
    }
}

using System.Globalization;
using System.Text;

namespace Ferry.Core.Ai;

/// <summary>Makes untrusted text (file names an AI or a server chose) safe to show to the owner and to log: control and
/// invisible format characters — right-to-left overrides, isolates, zero-width marks, new lines — become visible
/// <c>\u{XXXX}</c> escapes, so a name can't pretend to be something else in an approval popup.</summary>
public static class SafeText
{
    public static string Escape(string s)
    {
        StringBuilder? sb = null;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            var bad = cat is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator;
            if (!bad) { sb?.Append(c); continue; }
            sb ??= new StringBuilder(s, 0, i, s.Length + 16);
            sb.Append("\\u{").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture)).Append('}');
        }
        return sb?.ToString() ?? s;
    }

    /// <summary>A character an AI path must never contain (the same set <see cref="Escape"/> makes visible).</summary>
    internal static bool IsHidden(char c) =>
        CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}

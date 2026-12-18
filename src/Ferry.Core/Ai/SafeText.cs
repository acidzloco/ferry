using System.Buffers;
using System.Globalization;
using System.Text;

namespace Ferry.Core.Ai;

/// <summary>Makes untrusted text (file names an AI or a server chose) safe to show to the owner and to log: control and
/// invisible format characters — right-to-left overrides, isolates, zero-width marks, tag characters, variation
/// selectors, new lines, lone surrogate halves — become visible <c>\u{XXXX}</c> escapes, so a name can't pretend to be
/// something else in an approval popup. Works on whole characters (runes), so ones beyond U+FFFF are caught too.</summary>
public static class SafeText
{
    public static string Escape(string s)
    {
        StringBuilder? sb = null;
        var i = 0;
        while (i < s.Length)
        {
            var status = Rune.DecodeFromUtf16(s.AsSpan(i), out var rune, out var used);
            var bad = status != OperationStatus.Done || IsHidden(rune) || IsVariationSelector(rune);
            if (!bad) { sb?.Append(s, i, used); i += used; continue; }
            sb ??= new StringBuilder(s, 0, i, s.Length + 16);
            var value = status == OperationStatus.Done ? rune.Value : s[i]; // a lone half: show that half
            sb.Append("\\u{").Append(value.ToString("X4", CultureInfo.InvariantCulture)).Append('}');
            i += Math.Max(used, 1);
        }
        return sb?.ToString() ?? s;
    }

    /// <summary>True when an AI path segment holds a character it must never contain: control, format (incl. tag
    /// characters), line/paragraph separators, or a lone surrogate half.</summary>
    internal static bool HasHidden(string s)
    {
        var i = 0;
        while (i < s.Length)
        {
            if (Rune.DecodeFromUtf16(s.AsSpan(i), out var rune, out var used) != OperationStatus.Done || IsHidden(rune)) return true;
            i += used;
        }
        return false;
    }

    private static bool IsHidden(Rune r) =>
        Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    private static bool IsVariationSelector(Rune r) => r.Value is >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF;
}

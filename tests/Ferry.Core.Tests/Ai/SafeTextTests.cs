using Ferry.Core.Ai;

namespace Ferry.Core.Tests.Ai;

public class SafeTextTests
{
    [Fact]
    public void Control_and_format_characters_are_escaped()
    {
        Assert.Equal("a\\u{202E}b\\u{000A}c", SafeText.Escape("a\u202Eb\nc"));
        Assert.Equal("x\\u{200B}y", SafeText.Escape("x\u200By"));
        Assert.Equal("p\\u{2028}q\\u{2029}", SafeText.Escape("p\u2028q\u2029"));
    }

    [Fact]
    public void Invisible_characters_beyond_the_first_plane_are_escaped()
    {
        // Tag characters (U+E0001, U+E0020-E007F) are Format too, but stored as two UTF-16 halves.
        Assert.Equal("a.txt\\u{E0041}\\u{E007F}", SafeText.Escape("a.txt\U000E0041\U000E007F"));
        Assert.Equal("x\\u{E0001}", SafeText.Escape("x\U000E0001"));
        // Variation selectors draw nothing on their own.
        Assert.Equal("b\\u{FE0F}", SafeText.Escape("b\uFE0F"));
        Assert.Equal("c\\u{E0100}", SafeText.Escape("c\U000E0100"));
        // A lone surrogate half is not text.
        Assert.Equal("d\\u{D800}e", SafeText.Escape("d\uD800e"));
    }

    [Theory]
    [InlineData(@"C:\AI\junk.txt")]
    [InlineData("ゲーム.pkg")]
    [InlineData("🎮 save.bin")]
    [InlineData("Ünïcödé — done")]
    public void Ordinary_text_is_unchanged(string text) => Assert.Equal(text, SafeText.Escape(text));
}

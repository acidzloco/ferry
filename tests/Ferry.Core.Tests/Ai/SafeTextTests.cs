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

    [Theory]
    [InlineData(@"C:\AI\junk.txt")]
    [InlineData("ゲーム.pkg")]
    [InlineData("🎮 save.bin")]
    [InlineData("Ünïcödé — done")]
    public void Ordinary_text_is_unchanged(string text) => Assert.Equal(text, SafeText.Escape(text));
}

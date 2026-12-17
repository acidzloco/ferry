using Ferry.Core.Ai;

namespace Ferry.Core.Tests.Ai;

public class AiPathsTests
{
    [Theory]
    [InlineData("../x")]
    [InlineData("a/../b")]
    [InlineData("a//b")]
    [InlineData("./a")]
    [InlineData("a/./b")]
    [InlineData("a\\b")]
    [InlineData("C:foo")]
    [InlineData("a.txt:secret")]
    [InlineData("a\u202Eb")]
    [InlineData("a\u2066b")]
    [InlineData("a\nb")]
    [InlineData("a\u0000b")]
    [InlineData("a.txt\U000E0041")]
    [InlineData("x\U000E0001")]
    public void Refuses_for_both_sides(string path)
    {
        Assert.Equal(AiText.OutsideReach, Assert.Throws<AiRefusedException>(() => AiPaths.Segments(path, local: true)).Message);
        Assert.Equal(AiText.OutsideReach, Assert.Throws<AiRefusedException>(() => AiPaths.Segments(path, local: false)).Message);
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("x/con.txt")]
    [InlineData("a.")]
    [InlineData("b ")]
    [InlineData("a<b")]
    [InlineData("a|b")]
    public void Local_only_refusals(string path)
    {
        Assert.Throws<AiRefusedException>(() => AiPaths.Segments(path, local: true));
        Assert.NotEmpty(AiPaths.Segments(path, local: false));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    public void Root_is_empty_segments(string path)
    {
        Assert.Empty(AiPaths.Segments(path, local: true));
        Assert.Empty(AiPaths.Segments(path, local: false));
    }

    [Fact]
    public void One_leading_and_trailing_slash_are_ignored()
    {
        Assert.Equal(["games", "x.pkg"], AiPaths.Segments("/games/x.pkg/", local: false));
        Assert.Throws<AiRefusedException>(() => AiPaths.Segments("//games", local: false));
    }

    [Fact]
    public void RemoteJoin_puts_segments_under_the_root()
    {
        Assert.Equal("/data/ferry/games/x.pkg", AiPaths.RemoteJoin("/data/ferry", ["games", "x.pkg"]));
        Assert.Equal("/data/ferry/games/x.pkg", AiPaths.RemoteJoin("/data/ferry/", ["games", "x.pkg"]));
        Assert.Equal("/games/x.pkg", AiPaths.RemoteJoin("/", ["games", "x.pkg"]));
        Assert.Equal("/data/ferry", AiPaths.RemoteJoin("/data/ferry", []));
    }

    [Fact]
    public void A_lone_surrogate_half_is_refused() // (as a Fact: test-case serialization would replace the half)
    {
        Assert.Throws<AiRefusedException>(() => AiPaths.Segments("d\uD800e", local: true));
        Assert.Throws<AiRefusedException>(() => AiPaths.Segments("d\uDC00e", local: false));
    }
}

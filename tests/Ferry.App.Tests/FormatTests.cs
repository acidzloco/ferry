using Ferry.App.Services;

namespace Ferry.App.Tests;

public class FormatTests
{
    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(512L, "512 B")]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(42_100_000_000L, "39.2 GB")]
    public void Bytes(long value, string expected) => Assert.Equal(expected, Format.Bytes(value));

    [Fact]
    public void Speed() => Assert.Equal("38.0 MB/s", Format.Speed(38 * 1024 * 1024));

    [Fact]
    public void Eta()
    {
        Assert.Equal("—", Format.Eta(null));
        Assert.Equal("7:12", Format.Eta(new TimeSpan(0, 7, 12)));
        Assert.Equal("1:02:03", Format.Eta(new TimeSpan(1, 2, 3)));
    }
}

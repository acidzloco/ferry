using Ferry.Core.Remote;

namespace Ferry.Core.Tests;

public class ConnectionProfileTests
{
    [Theory]
    [InlineData(Protocol.Sftp, 22)]
    [InlineData(Protocol.FtpsImplicit, 990)]
    [InlineData(Protocol.Ftp, 21)]
    [InlineData(Protocol.FtpsExplicit, 21)]
    public void Default_ports(Protocol p, int port) => Assert.Equal(port, ConnectionProfile.DefaultPort(p));

    [Fact]
    public void Identical_profiles_are_equal()
    {
        var a = new ConnectionProfile("ps5", 2121, Protocol.Ftp, "anonymous", MaxConnections: 1);
        var b = new ConnectionProfile("ps5", 2121, Protocol.Ftp, "anonymous", MaxConnections: 1);
        Assert.Equal(a, b);
    }
}

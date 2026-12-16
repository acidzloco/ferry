using Avalonia.Data.Converters;
using Ferry.Core.Remote;

namespace Ferry.App.Views;

public static class ProtocolNames
{
    public static string Of(Protocol p) => p switch
    {
        Protocol.Ftp => "FTP",
        Protocol.FtpsExplicit => "FTPS (explicit)",
        Protocol.FtpsImplicit => "FTPS (implicit)",
        Protocol.Sftp => "SFTP",
        _ => p.ToString(),
    };

    public static FuncValueConverter<Protocol, string> Converter { get; } = new(Of);
}

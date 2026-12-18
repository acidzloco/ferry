using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Ferry.App.Tests.Fakes;

/// <summary>A minimal plain-FTP server on loopback that logs anyone in and refuses every data connection the way FileZilla
/// Server does when it demands TLS session reuse ("425 ... TLS session of data connection not resumed").</summary>
public sealed class SessionReuseFtpServer : IAsyncDisposable
{
    public const string Refusal = "425 Unable to build data connection: TLS session of data connection not resumed.";
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    public SessionReuseFtpServer()
    {
        _listener.Start();
        _loop = Task.Run(AcceptAsync);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    private async Task AcceptAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = Task.Run(() => ServeAsync(client));
            }
        }
        catch (Exception) { /* stopped */ }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
            await writer.WriteLineAsync("220 Fake FileZilla");
            while (await reader.ReadLineAsync(_stop.Token) is { } line)
            {
                var verb = line.Split(' ')[0].ToUpperInvariant();
                await writer.WriteLineAsync(verb switch
                {
                    "USER" => "331 Password required",
                    "PASS" => "230 Logged in",
                    "SYST" => "215 UNIX Type: L8",
                    "FEAT" => "211 End",
                    "PWD" => "257 \"/\" is current directory",
                    "TYPE" or "OPTS" or "CWD" or "NOOP" => "200 OK",
                    "SIZE" => "213 1000",
                    "MDTM" => "213 20261218000000",
                    "QUIT" => "221 Bye",
                    "EPSV" or "PASV" or "LIST" or "MLSD" or "NLST" or "RETR" or "STOR" => Refusal,
                    _ => "502 Not implemented",
                });
                if (verb == "QUIT") break;
            }
        }
        catch (Exception) { /* client went away */ }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        try { await _loop; } catch { }
    }
}

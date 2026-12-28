using System.Net;
using Avalonia.Headless.XUnit;
using Ferry.Core.Discovery;
using Ferry.Core.Storage;
using Ferry.Core.Tests.TestUtil;
using Ferry.Mobile.Services;
using Ferry.Mobile.Tests.TestUtil;
using Ferry.Screen.Auth;

namespace Ferry.Mobile.Tests;

/// <summary>"Share from this phone": one granted folder over FTP, announced on the LAN, off until the owner starts it.</summary>
public class PhoneHostTests
{
    private static readonly GrantedTree Folder = new("t1", FakeSafDocuments.Tree, "Download");

    private sealed class FakeTransport : IMdnsTransport
    {
        public readonly List<byte[]> Sent = [];
        public event Action<ReceivedPacket>? Received;

        public void Send(byte[] packet, IPEndPoint? to = null)
        {
            lock (Sent) Sent.Add(packet);
        }

        public List<MdnsMessage> Parsed()
        {
            lock (Sent)
            {
                var list = new List<MdnsMessage>();
                foreach (var b in Sent)
                {
                    Assert.True(MdnsMessage.TryParse(b, out var m));
                    list.Add(m);
                }
                return list;
            }
        }

        public void Dispose() { }
        public void Feed(byte[] packet) => Received?.Invoke(new ReceivedPacket(packet));
    }

    [Fact]
    public void The_picker_must_grant_a_dedicated_folder_not_the_whole_storage()
    {
        Assert.NotNull(PhoneHost.TreeProblem(null));
        Assert.NotNull(PhoneHost.TreeProblem(new GrantedTree("k", "content://com.android.externalstorage.documents/tree/primary%3A", "Phone storage")));
        Assert.NotNull(PhoneHost.TreeProblem(new GrantedTree("k", "content://com.android.externalstorage.documents/tree/home%3A", "Home")));
        Assert.NotNull(PhoneHost.TreeProblem(new GrantedTree("k", "not a tree uri", "x")));
        Assert.Null(PhoneHost.TreeProblem(new GrantedTree("k", "content://com.android.externalstorage.documents/tree/primary%3ADownload%2FFerry", "Ferry")));
        Assert.Null(PhoneHost.TreeProblem(Folder));
    }

    private sealed class RawClient : IDisposable
    {
        private readonly System.Net.Sockets.TcpClient _tcp = new();
        private StreamReader _reader = null!;
        private Stream _stream = null!;

        public static async Task<RawClient> ConnectAsync(int port)
        {
            var c = new RawClient();
            await c._tcp.ConnectAsync("127.0.0.1", port);
            c._stream = c._tcp.GetStream();
            c._reader = new StreamReader(c._stream, new System.Text.UTF8Encoding(false));
            await c._reader.ReadLineAsync(); // greeting
            return c;
        }

        public async Task<string> SendAsync(string command)
        {
            await _stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(command + "\r\n"));
            return await _reader.ReadLineAsync() ?? "";
        }

        public void Dispose()
        {
            _reader.Dispose();
            _tcp.Dispose();
        }
    }

    [Fact]
    public void A_new_password_is_long_and_readable()
    {
        var a = PhoneHost.NewPassword();
        var b = PhoneHost.NewPassword();
        Assert.Equal(12, a.Length);
        Assert.NotEqual(a, b);
        Assert.All(a, c => Assert.Contains(c, "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"));
    }

    [AvaloniaFact]
    public async Task Starting_sharing_serves_the_granted_folder_announces_it_and_stopping_withdraws_it()
    {
        using var platform = new FakePlatform();
        var transport = new FakeTransport();
        var app = Ui.Compose(platform, discoveryTransport: () => transport, hostPort: 0);
        // A file inside the granted folder, written through the same SAF docs the host will serve.
        var fs = new SafFileSystem("saf:t1", FakeSafDocuments.Tree, platform.FakeStorage.Docs, "Download");
        using (var w = fs.OpenWrite("saf:t1/hello.txt", FsWriteMode.Truncate)) w.Write("hi from the phone"u8);

        // No folder yet: starting says what is missing and serves nothing.
        await app.SettingsPage.ToggleHostCommand.ExecuteAsync(null);
        Assert.False(app.Host.IsRunning);
        Assert.Equal("Pick a folder to share first.", app.SettingsPage.HostStatus);

        // The owner picks a folder with the system picker and sets a password.
        platform.FakeStorage.NextPick = Folder;
        await app.SettingsPage.PickHostFolderCommand.ExecuteAsync(null);
        Assert.Contains("Download", app.SettingsPage.HostTreeText);
        app.SettingsPage.HostUser = "ferry";
        app.SettingsPage.HostPassword = "pw123456";
        Assert.Equal("pw123456", platform.Secrets.Get(PhoneHost.PasswordSecretKey)); // the secret store, not settings.json
        Assert.DoesNotContain("pw123456", File.ReadAllText(Path.Combine(platform.Paths.Root, MobileSettings.FileName)));

        var before = transport.Parsed().Count(m => m.IsResponse);
        await app.SettingsPage.ToggleHostCommand.ExecuteAsync(null);
        Assert.True(app.Host.IsRunning);
        Assert.True(app.SettingsPage.HostRunning);
        Assert.Equal("Stop sharing", app.SettingsPage.HostButtonText);
        Assert.Contains("ftp://", app.SettingsPage.HostStatus);

        // The LAN hears about it: a response carrying this phone's DeviceId (ADR 0001) and the host's port.
        var sent = transport.Parsed().Where(m => m.IsResponse).Skip(before).ToList();
        Assert.NotEmpty(sent);
        var id = DeviceId.Of(platform.DeviceKey.PublicKey);
        Assert.Contains(sent, m => m.Records.Any(r => r is TxtRecord t && t.Values.Contains("id=" + id)));
        Assert.Contains(sent, m => m.Records.Any(r => r is SrvRecord s && s.Port == app.Host.Port));

        // A PC on the LAN can log in and sees only the granted folder.
        using (var raw = await RawClient.ConnectAsync(app.Host.Port))
        {
            await raw.SendAsync("USER ferry");
            Assert.StartsWith("230", await raw.SendAsync("PASS pw123456"));
            Assert.StartsWith("257 \"/\"", await raw.SendAsync("PWD"));
            Assert.StartsWith($"213 {("hi from the phone"u8.Length)}", await raw.SendAsync("SIZE hello.txt"));
            Assert.StartsWith("550", await raw.SendAsync("SIZE /not-there.txt"));
        }

        // Stop: the server is gone and the LAN announcement drops ftp back to 0.
        await app.SettingsPage.ToggleHostCommand.ExecuteAsync(null);
        Assert.False(app.Host.IsRunning);
        Assert.Equal("Start sharing", app.SettingsPage.HostButtonText);
        Assert.Contains(transport.Parsed().Where(m => m.IsResponse),
            m => m.Records.OfType<SrvRecord>().Any(s => s.Port == 0)
              && m.Records.Any(r => r is TxtRecord t && t.Values.Contains("ftp=0")));
    }

    [AvaloniaFact]
    public async Task A_whole_storage_grant_is_refused_and_never_saved()
    {
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform, hostPort: 0);
        platform.FakeStorage.NextPick = new GrantedTree("k", "content://com.android.externalstorage.documents/tree/primary%3A", "Phone storage");

        await app.SettingsPage.PickHostFolderCommand.ExecuteAsync(null);

        Assert.Contains("whole storage", app.SettingsPage.HostStatus);
        Assert.Null(app.Settings.HostTreeKey);
    }
}

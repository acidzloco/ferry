using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Transfer;
using FluentFTP.Exceptions;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.App.Tests;

public class RemoteErrorsTests
{
    [Theory]
    [InlineData(425, "Unable to build data connection: TLS session of data connection not resumed.")]
    [InlineData(450, "TLS session of data connection has not resumed or the session does not match the control connection")]
    [InlineData(522, "SSL connection failed: session reuse required")]
    public void Session_reuse_refusals_get_the_clear_text(int code, string reply) =>
        Assert.Equal(RemoteErrors.TlsReuseText, RemoteErrors.Describe(new FtpCommandException(code.ToString(), reply)));

    [Fact]
    public void A_session_reuse_refusal_wrapped_inside_another_error_is_found()
    {
        var inner = new FtpCommandException("425", "TLS session of data connection not resumed.");
        Assert.Equal(RemoteErrors.TlsReuseText, RemoteErrors.Describe(new IOException("listing failed", inner)));
    }

    [Theory]
    [InlineData("530", "Login incorrect.")]
    [InlineData("425", "Can't open data connection.")]
    [InlineData("550", "session file not resumable")]
    public void Other_errors_keep_their_message(string code, string reply)
    {
        var e = new FtpCommandException(code, reply);
        Assert.Equal(e.Message, RemoteErrors.Describe(e));
    }

    [Fact]
    public void Non_ftp_errors_keep_their_message() =>
        Assert.Equal("boom", RemoteErrors.Describe(new IOException("boom")));

    private static ConnectionProfile Profile(int port) => new("127.0.0.1", port, Protocol.Ftp, "u", "p");

    [Fact]
    public async Task A_listing_refused_for_session_reuse_shows_the_clear_text_on_the_connection()
    {
        await using var server = new SessionReuseFtpServer();
        using var dir = new TempDir();
        var sites = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        var dialogs = new FakeDialogs();
        await using var conn = new ConnectionViewModel(sites, dialogs, () => new AppSettings());
        Assert.True(await conn.ConnectAsync(Profile(server.Port), null, TestContext.Current.CancellationToken));
        var pane = new RemotePaneViewModel(conn, dialogs);
        await pane.NavigateAsync("/");
        Assert.Equal(RemoteErrors.TlsReuseText, pane.Error);
    }

    [Fact]
    public async Task A_failed_row_shows_the_clear_text()
    {
        await using var server = new SessionReuseFtpServer();
        using var dir = new TempDir();
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(() => RemoteFactory.Create(Profile(server.Port), new AcceptAllTrust()), 1, time: time);
        File.WriteAllBytes(dir.Combine("f.bin"), new byte[1000]);
        var item = q.EnqueueUpload(dir.Combine("f.bin"), "/f.bin");
        var idle = q.WhenIdleAsync(TestContext.Current.CancellationToken);
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!idle.IsCompleted && DateTime.UtcNow < until) { time.Advance(TimeSpan.FromSeconds(1)); await Task.WhenAny(idle, Task.Delay(20, TestContext.Current.CancellationToken)); }
        Assert.Equal(TransferState.Failed, item.State);
        var row = new TransferRowViewModel(item.Id);
        row.Refresh(item);
        Assert.Equal(RemoteErrors.TlsReuseText, row.Error);
    }

    private sealed class AcceptAllTrust : ICertificateTrust
    {
        public Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256) => Task.FromResult(true);
    }
}

using Ferry.App.Services;

namespace Ferry.App.Tests;

public class FileLogTests
{
    [Fact]
    public void Rotates_at_max_size_and_keeps_five()
    {
        using var dir = new TempDir();
        var log = new FileLog(dir.Path, maxBytes: 200, keep: 5);
        for (var i = 0; i < 50; i++) log.Info($"line number {i} with some padding text");
        var names = Directory.GetFiles(dir.Path).Select(f => Path.GetFileName(f)!).Order().ToArray();
        Assert.Equal(["ferry.1.log", "ferry.2.log", "ferry.3.log", "ferry.4.log", "ferry.log"], names);
        Assert.Contains("line number 49", File.ReadAllText(dir.Combine("ferry.log")));
        Assert.All(Directory.GetFiles(dir.Path), f => Assert.True(new FileInfo(f).Length < 400));
    }

    [Theory]
    [InlineData("PASS hunter2", "hunter2")]
    [InlineData("login failed: password=abc123 for u", "abc123")]
    [InlineData("{\"password\":\"s3cret\"}", "s3cret")]
    [InlineData("Authorization: Bearer abc.def-ghi", "abc.def-ghi")]
    [InlineData("url?token=xyz987&x=1", "xyz987")]
    public void Redacts_passwords_and_tokens(string line, string secret)
    {
        var red = FileLog.Redact(line);
        Assert.DoesNotContain(secret, red);
        Assert.Contains("***", red);
    }

    [Fact]
    public void Custom_file_name_is_used_and_rotated()
    {
        using var dir = new TempDir();
        var log = new FileLog(dir.Path, maxBytes: 200, keep: 3, fileName: "ai-helpers.log");
        for (var i = 0; i < 50; i++) log.Info($"line number {i} with some padding text");
        var names = Directory.GetFiles(dir.Path).Select(f => Path.GetFileName(f)!).Order().ToArray();
        Assert.Equal(["ai-helpers.1.log", "ai-helpers.2.log", "ai-helpers.log"], names);
        Assert.Contains("line number 49", File.ReadAllText(dir.Combine("ai-helpers.log")));
    }

    [Fact]
    public void Redacted_secret_never_reaches_the_file()
    {
        using var dir = new TempDir();
        var log = new FileLog(dir.Path);
        log.Error("server said 530 after PASS topsecret", new IOException("password=topsecret2"));
        var text = File.ReadAllText(dir.Combine("ferry.log"));
        Assert.DoesNotContain("topsecret", text);
    }

    [Fact]
    public void Never_throws_when_folder_unwritable()
    {
        using var dir = new TempDir();
        var file = dir.Combine("not-a-folder");
        File.WriteAllText(file, "x");
        var log = new FileLog(file);
        log.Info("hello");
        log.Error("boom", new InvalidOperationException("x"));
    }

    [Fact]
    public void Error_includes_exception_type_and_stack()
    {
        using var dir = new TempDir();
        var log = new FileLog(dir.Path);
        try { throw new InvalidOperationException("bad thing"); }
        catch (Exception e) { log.Error("while testing", e); }
        var text = File.ReadAllText(dir.Combine("ferry.log"));
        Assert.Contains("ERROR", text);
        Assert.Contains("while testing", text);
        Assert.Contains("InvalidOperationException", text);
        Assert.Contains("bad thing", text);
        Assert.Contains(nameof(Error_includes_exception_type_and_stack), text);
    }

    [Theory]
    [InlineData("connect ftp://ali:hunter2@192.168.1.5:2121/games failed", "hunter2")]
    [InlineData("sftp://root:p%40ss@host/", "p%40ss")]
    [InlineData("FTPS://u:x@h", "x@h")]
    public void Redacts_credentials_in_urls(string line, string secret)
    {
        var red = FileLog.Redact(line);
        Assert.DoesNotContain(secret, red);
        Assert.Contains("://", red);
        Assert.Contains("***@", red);
    }

    [Theory]
    [InlineData("password=\"s3cret\" rejected", "s3cret")]
    [InlineData("password: 's3cret'", "s3cret")]
    [InlineData("access_token=abc123", "abc123")]
    [InlineData("client_secret=abc123", "abc123")]
    [InlineData("{\"pass\":\"x9y8\"}", "x9y8")]
    [InlineData("passphrase=longphrase", "longphrase")]
    [InlineData("Authorization: Basic dXNlcjpwYXNz", "dXNlcjpwYXNz")]
    public void Redacts_more_secret_shapes(string line, string secret)
    {
        var red = FileLog.Redact(line);
        Assert.DoesNotContain(secret, red);
    }

    [Fact]
    public void Plain_words_are_not_redacted()
    {
        Assert.Equal("bypass mode on; passive ports 40000", FileLog.Redact("bypass mode on; passive ports 40000"));
    }

    [Fact]
    public void Rotation_blocked_by_an_open_log_keeps_history_and_keeps_writing()
    {
        using var dir = new TempDir();
        var log = new FileLog(dir.Path, maxBytes: 200, keep: 5);
        for (var i = 0; i < 30; i++) log.Info($"before {i} with some padding text here");
        var before = Directory.GetFiles(dir.Path).Length;
        Assert.Equal(5, before);
        using (new FileStream(dir.Combine("ferry.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) // e.g. a log viewer
        {
            for (var i = 0; i < 10; i++) log.Info($"while open {i} padding padding padding");
            Assert.Equal(5, Directory.GetFiles(dir.Path).Length);
        }
        Assert.Contains("while open 9", File.ReadAllText(dir.Combine("ferry.log")));
        Assert.Contains("before", File.ReadAllText(dir.Combine("ferry.4.log")));
    }
}

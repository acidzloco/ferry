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
}

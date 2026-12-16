using System.Diagnostics;
using Ferry.App.Services;

namespace Ferry.App.Tests;

public class BoundedTests
{
    private sealed class ListLog : ILog
    {
        public List<string> Lines { get; } = [];
        public void Info(string m) => Lines.Add("INFO " + m);
        public void Error(string m, Exception? e = null) => Lines.Add("ERROR " + m + " " + e?.Message);
    }

    [Fact]
    public async Task Bounded_returns_false_on_timeout()
    {
        var log = new ListLog();
        var sw = Stopwatch.StartNew();
        var ok = await Bounded.RunAsync("hang", () => new TaskCompletionSource().Task, TimeSpan.FromMilliseconds(200), log);
        Assert.False(ok);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1));
        Assert.Contains(log.Lines, l => l.Contains("hang"));
    }

    [Fact]
    public async Task Bounded_logs_and_swallows_exceptions()
    {
        var log = new ListLog();
        var ok = await Bounded.RunAsync("save", () => throw new IOException("locked"), TimeSpan.FromSeconds(1), log);
        Assert.False(ok);
        Assert.Contains(log.Lines, l => l.StartsWith("ERROR") && l.Contains("save") && l.Contains("locked"));
    }

    [Fact]
    public async Task Bounded_true_on_success()
    {
        var ran = false;
        Assert.True(await Bounded.RunAsync("ok", () => { ran = true; return Task.CompletedTask; }, TimeSpan.FromSeconds(1), NullLog.Instance));
        Assert.True(ran);
    }
}

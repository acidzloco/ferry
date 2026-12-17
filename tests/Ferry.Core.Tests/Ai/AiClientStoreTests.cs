using Ferry.Core.Ai;
using Ferry.Core.Tests.TestUtil;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests.Ai;

public class AiClientStoreTests
{
    private static AiClientIdentity Id(string key) => new(key, "claude.exe", @"C:\Tools\claude.exe", null, "claude-code", false);

    [Fact]
    public void Remember_find_touch_forget_round_trip()
    {
        using var dir = new TempDir();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        var path = dir.Combine("ai-clients.json");
        var store = new AiClientStore(path, time);
        var changes = 0;
        store.Changed += () => changes++;
        Assert.Null(store.Find("k1"));
        store.Remember(Id("k1"));
        time.Advance(TimeSpan.FromHours(1));
        store.Touch("k1");
        var again = new AiClientStore(path, time).Find("k1");
        Assert.NotNull(again);
        Assert.Equal("claude.exe", again.Label);
        Assert.Equal(@"C:\Tools\claude.exe", again.ImagePath);
        Assert.Equal(again.FirstSeenUtc.AddHours(1), again.LastUsedUtc);
        Assert.True(store.Forget("k1"));
        Assert.False(store.Forget("k1"));
        Assert.Empty(new AiClientStore(path, time).All);
        Assert.True(changes >= 3);
    }

    [Fact]
    public void A_damaged_file_loads_empty_and_is_kept_as_bad()
    {
        using var dir = new TempDir();
        var path = dir.Combine("ai-clients.json");
        File.WriteAllText(path, "{ not json");
        var store = new AiClientStore(path, TimeProvider.System);
        Assert.Empty(store.All);
        Assert.True(File.Exists(path + ".bad"));
    }

    [Fact]
    public void Unknown_programs_are_never_remembered()
    {
        using var dir = new TempDir();
        var store = new AiClientStore(dir.Combine("c.json"), TimeProvider.System);
        store.Remember(new AiClientIdentity("unknown", "unknown program", null, null, null, true));
        Assert.Empty(store.All);
    }
}

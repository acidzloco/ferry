using Ferry.Core.Ai;

namespace Ferry.Core.Tests.Ai;

public class DestinationLocksTests
{
    private static readonly Guid Site = Guid.NewGuid();

    [Fact]
    public void Second_take_of_the_same_key_fails()
    {
        var locks = new DestinationLocks();
        var a = new DestinationHolder("Claude", () => { });
        var b = new DestinationHolder("Gemini", () => { });
        using var held = locks.TryTake(DestinationKey.Remote(Site, "/x.bin"), a);
        Assert.NotNull(held);
        Assert.Null(locks.TryTake(DestinationKey.Remote(Site, "/x.bin"), b));
        Assert.Same(a, locks.HolderOf(DestinationKey.Remote(Site, "/x.bin")));
        held!.Dispose();
        Assert.Null(locks.HolderOf(DestinationKey.Remote(Site, "/x.bin")));
        Assert.NotNull(locks.TryTake(DestinationKey.Remote(Site, "/x.bin"), b));
    }

    [Fact]
    public void Nfc_and_nfd_spellings_are_one_key()
    {
        var nfc = "caf\u00E9.txt";
        var nfd = "cafe\u0301.txt";
        Assert.Equal(DestinationKey.Remote(Site, "/" + nfc), DestinationKey.Remote(Site, "/" + nfd));
        Assert.Equal(DestinationKey.Local(@"C:\AI\" + nfc), DestinationKey.Local(@"C:\AI\" + nfd));
    }

    [Fact]
    public void Local_keys_ignore_case_remote_keys_do_not()
    {
        Assert.Equal(DestinationKey.Local(@"C:\AI\Game.PKG"), DestinationKey.Local(@"c:\ai\game.pkg"));
        Assert.Equal(DestinationKey.Local(@"C:\AI\x\..\game.pkg"), DestinationKey.Local(@"C:\AI\game.pkg"));
        Assert.NotEqual(DestinationKey.Remote(Site, "/Game.PKG"), DestinationKey.Remote(Site, "/game.pkg"));
        Assert.NotEqual(DestinationKey.Remote(Site, "/a"), DestinationKey.Remote(Guid.NewGuid(), "/a"));
    }

    [Fact]
    public async Task TakeWhenFree_waits_reports_the_holder_and_takes_after_release()
    {
        var locks = new DestinationLocks();
        var key = DestinationKey.Remote(Site, "/x.bin");
        var ai = locks.TryTake(key, new DestinationHolder("Claude", () => { }))!;
        var notes = new List<string?>();
        var owner = new DestinationHolder("you", () => { });
        var wait = locks.TakeWhenFreeAsync(key, owner, n => { lock (notes) notes.Add(n); }, CancellationToken.None);
        await Task.Delay(50);
        Assert.False(wait.IsCompleted);
        ai.Dispose();
        using var mine = await wait.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(owner, locks.HolderOf(key));
        Assert.Equal(["waiting: Claude is writing this", null], notes);
    }

    [Fact]
    public async Task TakeWhenFree_on_a_free_key_takes_at_once_without_a_note()
    {
        var locks = new DestinationLocks();
        var notes = 0;
        using var l = await locks.TakeWhenFreeAsync(DestinationKey.Remote(Site, "/a"), new DestinationHolder("you", () => { }),
            _ => notes++, CancellationToken.None);
        Assert.Equal(0, notes);
    }

    [Fact]
    public async Task TakeWhenFree_can_be_cancelled()
    {
        var locks = new DestinationLocks();
        var key = DestinationKey.Remote(Site, "/x");
        using var ai = locks.TryTake(key, new DestinationHolder("Claude", () => { }));
        using var cts = new CancellationTokenSource();
        var wait = locks.TakeWhenFreeAsync(key, new DestinationHolder("you", () => { }), _ => { }, cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
    }

    [Fact]
    public void Move_to_a_held_key_is_refused()
    {
        var locks = new DestinationLocks();
        var a = new DestinationHolder("Claude", () => { });
        using var other = locks.TryTake(DestinationKey.Remote(Site, "/b"), new DestinationHolder("Gemini", () => { }));
        using var mine = locks.TryTake(DestinationKey.Remote(Site, "/a"), a)!;
        var e = Assert.Throws<AiRefusedException>(() => mine.Move(DestinationKey.Remote(Site, "/b")));
        Assert.Equal(AiText.Busy("/b"), e.Message);
        mine.Move(DestinationKey.Remote(Site, "/c"));
        Assert.Null(locks.HolderOf(DestinationKey.Remote(Site, "/a")));
        Assert.Same(a, locks.HolderOf(DestinationKey.Remote(Site, "/c")));
    }

    [Fact]
    public void HeldUnder_finds_a_lock_inside_a_folder()
    {
        var locks = new DestinationLocks();
        using var l = locks.TryTake(DestinationKey.Local(@"C:\AI\Work\sub\x.bin"), new DestinationHolder("you", () => { }));
        using var r = locks.TryTake(DestinationKey.Remote(Site, "/data/a/b.bin"), new DestinationHolder("you", () => { }));
        Assert.True(locks.HeldUnder(DestinationKey.Local(@"c:\ai\work\SUB")));
        Assert.False(locks.HeldUnder(DestinationKey.Local(@"C:\AI\Work\su")));
        Assert.True(locks.HeldUnder(DestinationKey.Remote(Site, "/data")));
        Assert.False(locks.HeldUnder(DestinationKey.Remote(Site, "/dat")));
        Assert.False(locks.HeldUnder(DestinationKey.Remote(Guid.NewGuid(), "/data")));
    }
}

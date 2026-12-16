using Ferry.Core.Transfer;

namespace Ferry.Core.Tests;

public class ResumePlannerTests
{
    private static ResumeDecision Plan(long src, long? dst, ConflictAction a, Func<string, bool>? exists = null, string name = "a.txt") =>
        ResumePlanner.Plan(src, null, dst, null, a, exists ?? (_ => false), name);

    [Theory]
    [InlineData(ConflictAction.Resume)]
    [InlineData(ConflictAction.Overwrite)]
    [InlineData(ConflictAction.Skip)]
    [InlineData(ConflictAction.Rename)]
    [InlineData(ConflictAction.Ask)]
    public void Missing_target_starts_at_zero(ConflictAction a) =>
        Assert.Equal(new ResumeDecision(0, false, null), Plan(100, null, a));

    [Fact] public void Resume_smaller_target_continues() => Assert.Equal(new ResumeDecision(40, false, null), Plan(100, 40, ConflictAction.Resume));
    [Fact] public void Resume_equal_target_skips() => Assert.True(Plan(100, 100, ConflictAction.Resume).Skip);
    [Fact] public void Resume_larger_target_restarts_never_appends() => Assert.Equal(new ResumeDecision(0, false, null), Plan(100, 150, ConflictAction.Resume));
    [Fact] public void Overwrite_starts_at_zero() => Assert.Equal(new ResumeDecision(0, false, null), Plan(100, 40, ConflictAction.Overwrite));
    [Fact] public void Skip_skips() => Assert.True(Plan(100, 40, ConflictAction.Skip).Skip);
    [Fact] public void Ask_must_be_resolved_first() => Assert.Throws<InvalidOperationException>(() => Plan(100, 40, ConflictAction.Ask));

    [Fact]
    public void Rename_picks_first_free_name()
    {
        Assert.Equal("a (1).txt", Plan(1, 1, ConflictAction.Rename, n => n == "a.txt").NewTargetName);
        Assert.Equal("a (2).txt", Plan(1, 1, ConflictAction.Rename, n => n is "a.txt" or "a (1).txt").NewTargetName);
        Assert.Equal("archive.tar (1).gz", Plan(1, 1, ConflictAction.Rename, n => n == "archive.tar.gz", "archive.tar.gz").NewTargetName);
        Assert.Equal("README (1)", Plan(1, 1, ConflictAction.Rename, n => n == "README", "README").NewTargetName);
        var d = Plan(1, 1, ConflictAction.Rename, n => n == "a.txt");
        Assert.Equal(0, d.StartOffset);
        Assert.False(d.Skip);
    }
}

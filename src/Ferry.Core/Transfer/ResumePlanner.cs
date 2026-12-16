namespace Ferry.Core.Transfer;

public sealed record ResumeDecision(long StartOffset, bool Skip, string? NewTargetName);

/// <summary>Decides where a transfer starts. Never appends when the target is larger than the source.</summary>
public static class ResumePlanner
{
    public static ResumeDecision Plan(
        long sourceSize, DateTimeOffset? sourceModified,
        long? targetSize, DateTimeOffset? targetModified,
        ConflictAction action, Func<string, bool> nameExists, string targetName)
    {
        if (targetSize == null) return new ResumeDecision(0, false, null);
        return action switch
        {
            ConflictAction.Resume when targetSize < sourceSize => new ResumeDecision(targetSize.Value, false, null),
            ConflictAction.Resume when targetSize == sourceSize => new ResumeDecision(0, true, null),
            ConflictAction.Resume => new ResumeDecision(0, false, null), // target larger: different file, restart
            ConflictAction.Overwrite => new ResumeDecision(0, false, null),
            ConflictAction.Skip => new ResumeDecision(0, true, null),
            ConflictAction.Rename => new ResumeDecision(0, false, FreeName(targetName, nameExists)),
            _ => throw new InvalidOperationException("Ask must be resolved by the user before planning."),
        };
    }

    private static string FreeName(string name, Func<string, bool> exists)
    {
        var dot = name.LastIndexOf('.');
        var (stem, ext) = dot > 0 ? (name[..dot], name[dot..]) : (name, "");
        for (var i = 1; ; i++)
        {
            var candidate = $"{stem} ({i}){ext}";
            if (!exists(candidate)) return candidate;
        }
    }
}

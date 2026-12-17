using Ferry.Core.Server;
using Ferry.Core.Sites;

namespace Ferry.Core.Ai;

public sealed partial class AiHelpers
{
    // Write tools (Task 8) use these.
    internal DestinationLocks Locks => locks;
    internal IAiApprover Approver => approver;
    internal Func<IReadOnlyList<Site>> PushSites => pushSites;
    internal WriteLog? WriteLog => writeLog;
    internal TimeProvider Time => time;
}

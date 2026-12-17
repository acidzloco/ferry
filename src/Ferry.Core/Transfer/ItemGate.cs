namespace Ferry.Core.Transfer;

/// <summary>
/// Held by a queue item for its whole run (all attempts). The queue closes the item's connection before disposing it,
/// so the next holder starts on a free connection.
/// </summary>
public interface IItemLease : IAsyncDisposable
{
    /// <summary>Asked after a connection-level failure: null = the site is still there (retry as usual); otherwise the
    /// reason it is gone (e.g. "PS5 offline"), and the item pauses without spending that attempt.</summary>
    Task<string?> UnavailableReasonAsync(CancellationToken ct);

    /// <summary>Asked when this item ended cleanly and <paramref name="next"/> is ready at once: return a lease for
    /// <paramref name="next"/> to hand this one on — the gate and the open connection stay — or null to release as
    /// usual (e.g. someone is waiting for the site). The default never hands on.</summary>
    IItemLease? ContinueWith(TransferItem next) => null;
}

/// <summary>Entered before an item's first attempt; may wait (another holder) or throw
/// <see cref="SiteUnavailableException"/> (the item pauses with that reason, no attempt used).</summary>
public delegate ValueTask<IItemLease> ItemGate(TransferItem item, CancellationToken ct);

/// <summary>The site can't be reached right now (offline, not answering): not the file's fault, so no attempt is spent.</summary>
public sealed class SiteUnavailableException(string reason) : Exception(reason);

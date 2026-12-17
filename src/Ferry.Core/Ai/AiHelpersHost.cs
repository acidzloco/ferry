namespace Ferry.Core.Ai;

/// <summary>
/// The AI helpers' sessions: who is connected, the first-connect question, the on/off switch and the kill switch.
/// One <see cref="ServeAsync"/> per pipe connection. A program is identified by the pipe client's process (never by
/// what it says about itself); one the owner hasn't allowed yet is asked about once — and at most once a minute, a
/// second try in that minute closes at once.
/// </summary>
public sealed class AiHelpersHost(
    AiHelpers helpers,
    AiClientResolver resolver,
    AiClientStore clients,
    IAiApprover approver,
    AiAudit audit,
    AiSiteConnections conns,
    TimeProvider time)
{
    public static readonly TimeSpan PromptGap = TimeSpan.FromMinutes(1);

    private sealed class Session(AiClientIdentity identity)
    {
        public AiClientIdentity Identity { get; } = identity;
        public CancellationTokenSource Cts { get; } = new();
        public bool Approved;

        public void End()
        {
            try { Cts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    private readonly Lock _gate = new();
    private readonly List<Session> _sessions = [];
    private readonly Dictionary<string, AiCaller> _callers = [];
    private readonly Dictionary<string, DateTimeOffset> _asked = [];
    private readonly HashSet<string> _asking = [];
    private bool _enabled;

    public bool Enabled { get { lock (_gate) return _enabled; } }

    /// <summary>On/off or the connected list changed (any thread).</summary>
    public event Action? Changed;

    public IReadOnlyList<AiClientIdentity> Connected
    {
        get { lock (_gate) return _sessions.Where(s => s.Approved).Select(s => s.Identity).DistinctBy(i => i.Key).ToList(); }
    }

    private static string Who(AiClientIdentity id) => $"{id.Label} #{(id.Key.Length > 8 ? id.Key[..8] : id.Key)}";

    public async Task ServeAsync(Stream input, Stream output, int pipeClientPid, CancellationToken ct)
    {
        var id = resolver.Resolve(pipeClientPid);
        var s = new Session(id);
        lock (_gate)
        {
            if (_enabled) _sessions.Add(s);
            else s = null;
        }
        if (s == null)
        {
            audit.Event($"refused {Who(id)}: AI helpers are off");
            return;
        }
        using var reg = ct.Register(s.End);
        try
        {
            audit.Event($"connect {Who(id)}");
            if (clients.Find(id.Key) == null)
            {
                if (!await AskAsync(s)) return;
            }
            else clients.Touch(id.Key);
            lock (_gate) s.Approved = true;
            Raise();
            var watched = new EndWatchStream(input, s.End); // the client closed its end: stop everything it started
            await using var server = McpBinding.Create(watched, output, helpers, CallerFor(id), s.Cts.Token, () => EndSoon(s));
            await server.RunAsync(s.Cts.Token);
        }
        catch (OperationCanceledException) when (s.Cts.IsCancellationRequested) { /* session ended */ }
        finally
        {
            s.End(); // a popup or call still running for this session ends now (counts as deny)
            lock (_gate) _sessions.Remove(s);
            audit.Event($"disconnect {Who(id)}");
            Raise();
        }
    }

    private async Task<bool> AskAsync(Session s)
    {
        var key = s.Identity.Key;
        bool refused;
        lock (_gate)
        {
            var now = time.GetUtcNow();
            refused = _asking.Contains(key) || (_asked.TryGetValue(key, out var at) && now - at < PromptGap);
            if (!refused)
            {
                _asking.Add(key);
                _asked[key] = now;
            }
        }
        if (refused)
        {
            audit.Event($"refused {Who(s.Identity)}: asked less than a minute ago");
            return false;
        }
        AiDecision decision;
        try { decision = await approver.ApproveClientAsync(s.Identity, s.Cts.Token); }
        catch (OperationCanceledException) { decision = AiDecision.Deny; }
        finally { lock (_gate) _asking.Remove(key); }
        if (decision != AiDecision.Allow)
        {
            audit.Event($"{(decision == AiDecision.TimedOut ? "no answer for" : "deny")} {Who(s.Identity)}");
            return false;
        }
        clients.Remember(s.Identity);
        lock (_gate) _asked.Remove(key);
        audit.Event($"allow {Who(s.Identity)}");
        return true;
    }

    private AiCaller CallerFor(AiClientIdentity id)
    {
        lock (_gate)
        {
            if (!_callers.TryGetValue(id.Key, out var c)) _callers[id.Key] = c = new AiCaller(id);
            return c;
        }
    }

    /// <summary>"Deny and disconnect": the denial reply goes out first, then the session ends.</summary>
    private static void EndSoon(Session s) => _ = Task.Run(async () =>
    {
        await Task.Delay(200, CancellationToken.None);
        s.End();
    });

    public async Task SetEnabledAsync(bool on)
    {
        if (on)
        {
            lock (_gate)
            {
                if (_enabled) return;
                _enabled = true;
            }
            audit.Event("AI helpers on");
            Raise();
            return;
        }
        await StopAsync("AI helpers off");
    }

    /// <summary>The kill switch: off, every session ended (open popups count as Deny), every AI transfer cancelled.</summary>
    public Task StopAllAsync() => StopAsync("kill switch");

    private async Task StopAsync(string what)
    {
        List<Session> all;
        bool was;
        lock (_gate)
        {
            was = _enabled;
            _enabled = false;
            all = [.. _sessions];
        }
        foreach (var s in all) s.End();
        await conns.CancelAllAsync();
        if (was || what == "kill switch") audit.Event(what);
        Raise();
    }

    /// <summary>Ends that program's sessions and forgets it: its next connect asks again.</summary>
    public Task ForgetAsync(string key)
    {
        List<Session> theirs;
        string label;
        lock (_gate)
        {
            theirs = _sessions.Where(s => s.Identity.Key == key).ToList();
            _asked.Remove(key);
            _callers.Remove(key);
        }
        label = clients.Find(key) is { } r ? $"{r.Label} #{(key.Length > 8 ? key[..8] : key)}" : key;
        foreach (var s in theirs) s.End();
        clients.Forget(key);
        audit.Event($"forget {label}");
        Raise();
        return Task.CompletedTask;
    }

    private void Raise()
    {
        try { Changed?.Invoke(); } catch (Exception) { /* a listener's bug must not break a session */ }
    }
}

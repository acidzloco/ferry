using Ferry.App.Services;

namespace Ferry.App.Tests.Fakes;

/// <summary>Holds posted actions until <see cref="RunAll"/>, like a UI thread that hasn't run yet.</summary>
public sealed class RecordingDispatcher : IUiDispatcher
{
    private readonly List<Action> _pending = [];
    public int Pending { get { lock (_pending) return _pending.Count; } }
    public void Post(Action action) { lock (_pending) _pending.Add(action); }

    public void RunAll()
    {
        List<Action> run;
        lock (_pending) { run = [.. _pending]; _pending.Clear(); }
        foreach (var a in run) a();
    }
}

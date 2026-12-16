namespace Ferry.App.Services;

/// <summary>Runs an action on the UI thread later (server events arrive on network threads).</summary>
public interface IUiDispatcher
{
    void Post(Action action);
}

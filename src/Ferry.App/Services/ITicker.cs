namespace Ferry.App.Services;

/// <summary>A periodic tick on the UI thread; the queue view polls transfer state on it.</summary>
public interface ITicker
{
    event Action Tick;
}

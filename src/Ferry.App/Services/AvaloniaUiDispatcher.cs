using Avalonia.Threading;

namespace Ferry.App.Services;

public sealed class AvaloniaUiDispatcher : IUiDispatcher
{
    public void Post(Action action) => Dispatcher.UIThread.Post(action);
}

/// <summary>Ticks four times a second on the UI thread.</summary>
public sealed class AvaloniaTicker : ITicker
{
    private readonly DispatcherTimer _timer;

    public AvaloniaTicker()
    {
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Tick?.Invoke());
        _timer.Start();
    }

    public event Action? Tick;
}

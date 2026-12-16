using Ferry.App.Services;

namespace Ferry.App.Tests.Fakes;

public sealed class ManualTicker : ITicker
{
    public event Action? Tick;
    public void Fire() => Tick?.Invoke();
}

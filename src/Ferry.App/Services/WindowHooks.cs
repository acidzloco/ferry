using Avalonia.Controls;

namespace Ferry.App.Services;

public static class WindowHooks
{
    /// <summary>Runs <paramref name="run"/> the first time the window opens only (Opened fires again after every Hide/Show).</summary>
    public static void OnFirstOpen(Window window, Func<Task> run)
    {
        EventHandler? handler = null;
        handler = async (_, _) =>
        {
            window.Opened -= handler;
            await run();
        };
        window.Opened += handler;
    }
}

namespace Ferry.App.Services;

/// <summary>Runs one shutdown step with a time limit; failures and timeouts are logged, never thrown.</summary>
public static class Bounded
{
    public static async Task<bool> RunAsync(string step, Func<Task> work, TimeSpan budget, ILog log)
    {
        try
        {
            await work().WaitAsync(budget);
            return true;
        }
        catch (TimeoutException)
        {
            log.Error($"{step}: gave up after {budget.TotalSeconds:0.#} s");
            return false;
        }
        catch (Exception e)
        {
            log.Error($"{step} failed", e);
            return false;
        }
    }
}

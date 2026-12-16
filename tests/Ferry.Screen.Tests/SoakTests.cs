using System.Diagnostics;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;
using Ferry.Screen.Auth;
using Ferry.Screen.Tests.TestUtil;
using Ferry.Screen.Viewer;
using Xunit.Abstractions;

namespace Ferry.Screen.Tests;

/// <summary>
/// Long loopback run (real TLS, fake 20 fps source): viewers connect, stream ~30 s and leave, over and over.
/// Only with FERRY_SOAK=1 (FERRY_SOAK_MINUTES, default 5). Handles and managed memory must not keep growing.
/// </summary>
public class SoakTests(ITestOutputHelper output)
{
    private sealed class PinnedOnly : ICertificateTrust
    {
        public Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256) => Task.FromResult(false);
    }

    [Fact]
    public async Task Sessions_for_minutes_do_not_leak()
    {
        if (Environment.GetEnvironmentVariable("FERRY_SOAK") != "1") return;
        var minutes = double.TryParse(Environment.GetEnvironmentVariable("FERRY_SOAK_MINUTES"), out var m) ? m : 5;
        await using var host = await ScreenHost.StartAsync(o => o.IdleTimeout = TimeSpan.FromSeconds(10));
        var identity = DeviceIdentity.LoadOrCreate(new InMemorySecretStore());
        var end = DateTime.UtcNow.AddMinutes(minutes);
        var session = TimeSpan.FromSeconds(Math.Min(30, minutes * 60 / 4));
        (int Handles, long Memory)? baseline = null;
        int sessions = 0;
        long frames = 0;

        while (DateTime.UtcNow < end)
        {
            await using (var client = new ScreenClient("127.0.0.1", host.Server.Port, host.Fingerprint, new PinnedOnly(), identity, "Soak"))
            {
                await client.ConnectAsync(new ScreenCredentials(ScreenHost.User, ScreenHost.Pass, null), null, CancellationToken.None);
                using var stop = new CancellationTokenSource(session);
                try
                {
                    await foreach (var _ in client.FramesAsync(stop.Token)) frames++;
                }
                catch (OperationCanceledException) { }
            }
            sessions++;
            var until = DateTime.UtcNow.AddSeconds(10);
            while (host.Server.Active != null && DateTime.UtcNow < until) await Task.Delay(50);
            Assert.Null(host.Server.Active);

            var now = Measure();
            output.WriteLine($"session {sessions}: {frames} frames, {now.Handles} handles, {now.Memory / 1e6:F1} MB");
            baseline ??= now; // after the first session: TLS, thread pool and JIT are warm
        }

        var last = Measure();
        Assert.True(sessions >= 3, $"only {sessions} sessions");
        Assert.True(frames > sessions * session.TotalSeconds * 10, $"only {frames} frames"); // ~20 fps expected
        Assert.True(last.Handles - baseline!.Value.Handles <= 50, $"handles grew {baseline.Value.Handles} -> {last.Handles}");
        Assert.True(last.Memory - baseline.Value.Memory <= 20_000_000, $"managed memory grew {baseline.Value.Memory} -> {last.Memory}");
    }

    private static (int Handles, long Memory) Measure()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        using var p = Process.GetCurrentProcess();
        return (p.HandleCount, GC.GetTotalMemory(true));
    }
}

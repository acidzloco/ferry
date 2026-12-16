using Ferry.Desktop;

namespace Ferry.App.Tests;

public class SingleInstanceTests
{
    private static string Suffix() => "-test-" + Guid.NewGuid().ToString("N");

    [Fact]
    public void Second_acquire_fails_while_first_alive()
    {
        var sfx = Suffix();
        using var first = SingleInstance.TryAcquire(sfx);
        Assert.NotNull(first);
        Assert.Null(SingleInstance.TryAcquire(sfx));
    }

    [Fact]
    public void Acquire_succeeds_after_first_disposed()
    {
        var sfx = Suffix();
        SingleInstance.TryAcquire(sfx)!.Dispose();
        using var again = SingleInstance.TryAcquire(sfx);
        Assert.NotNull(again);
    }

    [Fact]
    public async Task Signal_reaches_first_instance()
    {
        var sfx = Suffix();
        using var first = SingleInstance.TryAcquire(sfx)!;
        var got = new TaskCompletionSource();
        first.Activated += () => got.TrySetResult();
        Assert.True(SingleInstance.SignalExisting(sfx));
        await got.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        var again = new TaskCompletionSource(); // keeps listening after the first signal
        first.Activated += () => again.TrySetResult();
        Assert.True(SingleInstance.SignalExisting(sfx));
        await again.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Signal_without_instance_returns_false()
    {
        Assert.False(SingleInstance.SignalExisting(Suffix(), timeoutMs: 300));
    }

    [Fact]
    public void Names_are_per_user_and_session()
    {
        var (mutex, pipe) = SingleInstance.Names("");
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        Assert.StartsWith(@"Local\Ferry-", mutex);
        Assert.Contains(sid, mutex);
        Assert.Contains(sid, pipe);
        Assert.Contains($"-{System.Diagnostics.Process.GetCurrentProcess().SessionId}-", pipe);
    }

    [Fact]
    public async Task Listener_survives_a_throwing_handler()
    {
        var sfx = Suffix();
        using var first = SingleInstance.TryAcquire(sfx)!;
        first.Activated += () => throw new InvalidOperationException("handler bug");
        var got = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Activated += () => got.TrySetResult();
        Assert.True(SingleInstance.SignalExisting(sfx));
        Assert.True(SingleInstance.SignalExisting(sfx));
        await got.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Mutex_we_may_not_open_counts_as_already_running()
    {
        var sfx = Suffix();
        using var locked = LockedMutex.Create(SingleInstance.Names(sfx).Mutex); // like an elevated Ferry's mutex
        Assert.Null(SingleInstance.TryAcquire(sfx));
    }

    private sealed class LockedMutex : IDisposable
    {
        [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, int revision, out IntPtr sd, IntPtr size);
        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr CreateMutexW(ref SecurityAttributes sa, bool owner, string name);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct SecurityAttributes { public int Length; public IntPtr Descriptor; public bool Inherit; }

        private IntPtr _handle;

        public static LockedMutex Create(string name)
        {
            Assert.True(ConvertStringSecurityDescriptorToSecurityDescriptorW("D:", 1, out var sd, IntPtr.Zero)); // empty DACL: nobody may open it
            var sa = new SecurityAttributes { Length = System.Runtime.InteropServices.Marshal.SizeOf<SecurityAttributes>(), Descriptor = sd };
            var h = CreateMutexW(ref sa, false, name);
            LocalFree(sd);
            Assert.NotEqual(IntPtr.Zero, h);
            return new LockedMutex { _handle = h };
        }

        public void Dispose() => CloseHandle(_handle);
    }
}

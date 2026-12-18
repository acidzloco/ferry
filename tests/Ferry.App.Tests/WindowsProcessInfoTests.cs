using System.Diagnostics;
using Ferry.Desktop;

namespace Ferry.App.Tests;

public class WindowsProcessInfoTests
{
    [Fact]
    public void Reads_a_child_process()
    {
        var psi = new ProcessStartInfo("cmd.exe", "/c ping -n 4 127.0.0.1 >nul") { CreateNoWindow = true, UseShellExecute = false };
        using var child = Process.Start(psi)!;
        try
        {
            var info = new WindowsProcessInfo();
            Assert.EndsWith("cmd.exe", info.ImagePath(child.Id), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(Environment.ProcessId, info.ParentId(child.Id));
            Assert.True(info.StartTimeUtc(child.Id) >= info.StartTimeUtc(Environment.ProcessId));
            Assert.Contains("ping", info.CommandLine(child.Id));
        }
        finally
        {
            try { child.Kill(); } catch (InvalidOperationException) { }
        }
    }

    [Fact]
    public void A_process_that_does_not_exist_gives_nulls()
    {
        var info = new WindowsProcessInfo();
        Assert.Null(info.ImagePath(int.MaxValue - 3));
        Assert.Null(info.ParentId(int.MaxValue - 3));
        Assert.Null(info.StartTimeUtc(int.MaxValue - 3));
        Assert.Null(info.CommandLine(int.MaxValue - 3));
    }
}

using System.Diagnostics;

namespace Ferry.Core.Tests.TestUtil;

public static class TestLinks
{
    /// <summary>Junction on Windows (no admin needed), symlink elsewhere.</summary>
    public static bool CreateDirectoryLink(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi)!;
            p.WaitForExit();
            return p.ExitCode == 0 && Directory.Exists(link);
        }
        Directory.CreateSymbolicLink(link, target);
        return true;
    }
}

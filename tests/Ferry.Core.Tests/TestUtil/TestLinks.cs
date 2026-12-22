using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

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

    /// <summary>Marks an existing file as a reparse point that has no link target — how OneDrive placeholders and
    /// app-execution aliases look to the file system (no admin needed). Windows only.</summary>
    public static bool CreateOtherReparsePoint(string file)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(file)) return false;
        using var h = CreateFileW(file, 0x40000000 /* GENERIC_WRITE */, 7, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0x02000000 /* BACKUP_SEMANTICS */, IntPtr.Zero);
        if (h.IsInvalid) return false;
        // IO_REPARSE_TAG_APPEXECLINK with 8 zero bytes: the file gets FileAttributes.ReparsePoint and no LinkTarget.
        var buf = new byte[8 + 8];
        BitConverter.GetBytes(0x8000001Bu).CopyTo(buf, 0);
        BitConverter.GetBytes((ushort)8).CopyTo(buf, 4);
        return DeviceIoControl(h, 0x000900A4 /* FSCTL_SET_REPARSE_POINT */, buf, buf.Length, IntPtr.Zero, 0, out _, IntPtr.Zero);
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] inBuffer, int inSize, IntPtr outBuffer, int outSize, out int returned, IntPtr overlapped);
}

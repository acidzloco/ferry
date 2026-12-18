using System.Runtime.InteropServices;
using Ferry.Core.Ai;
using Microsoft.Win32.SafeHandles;

namespace Ferry.Desktop;

/// <summary>Process facts for AI client identification, read with PROCESS_QUERY_LIMITED_INFORMATION only (works for
/// the owner's own processes without admin). Null whenever Windows won't say.</summary>
public sealed class WindowsProcessInfo : IProcessInfo
{
    private const uint QueryLimited = 0x1000;
    private const int ProcessBasicInformation = 0;
    private const int ProcessCommandLineInformation = 60;

    public string? ImagePath(int pid) => With(pid, h =>
    {
        var buffer = new char[32768];
        var size = buffer.Length;
        return QueryFullProcessImageNameW(h, 0, buffer, ref size) ? new string(buffer, 0, size) : null;
    });

    public int? ParentId(int pid) => With(pid, h =>
    {
        var pbi = new ProcessBasic();
        return NtQueryInformationProcess(h, ProcessBasicInformation, ref pbi, Marshal.SizeOf<ProcessBasic>(), out _) == 0
            ? (int?)pbi.InheritedFromUniqueProcessId.ToInt64()
            : null;
    });

    public DateTime? StartTimeUtc(int pid) => With(pid, h =>
        GetProcessTimes(h, out var created, out _, out _, out _) ? (DateTime?)DateTime.FromFileTimeUtc(created) : null);

    public string? CommandLine(int pid) => With(pid, h =>
    {
        NtQueryInformationProcess(h, ProcessCommandLineInformation, IntPtr.Zero, 0, out var needed);
        if (needed <= 0 || needed > 1 << 20) return null;
        var buffer = Marshal.AllocHGlobal(needed);
        try
        {
            if (NtQueryInformationProcess(h, ProcessCommandLineInformation, buffer, needed, out _) != 0) return null;
            var length = (ushort)Marshal.ReadInt16(buffer); // UNICODE_STRING.Length, in bytes
            var text = Marshal.ReadIntPtr(buffer, IntPtr.Size); // UNICODE_STRING.Buffer (points into our buffer)
            return Marshal.PtrToStringUni(text, length / 2);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    });

    private static T? With<T>(int pid, Func<SafeProcessHandle, T?> read)
    {
        if (pid <= 0) return default;
        using var h = OpenProcess(QueryLimited, false, (uint)pid);
        if (h.IsInvalid) return default;
        try { return read(h); }
        catch (Exception e) when (e is ExternalException or ArgumentException or OverflowException) { return default; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasic
    {
        public IntPtr ExitStatus;
        public IntPtr PebBaseAddress;
        public IntPtr AffinityMask;
        public IntPtr BasePriority;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle h, uint flags, char[] name, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(SafeProcessHandle h, out long creation, out long exit, out long kernel, out long user);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(SafeProcessHandle h, int infoClass, ref ProcessBasic info, int size, out int returned);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(SafeProcessHandle h, int infoClass, IntPtr info, int size, out int returned);
}

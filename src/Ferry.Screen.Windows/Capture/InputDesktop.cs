using System.Runtime.InteropServices;

namespace Ferry.Screen.Windows.Capture;

/// <summary>
/// Whether the desktop receiving input is the user's normal one ("Default"). On the lock screen, the sign-in screen and
/// UAC prompts it is "Winlogon" (or can't be opened at all), and the screen must not be shared.
/// </summary>
public static partial class InputDesktop
{
    private const uint DesktopReadObjects = 0x0001;
    private const int UoiName = 2;

    public static bool IsUserDesktop()
    {
        var desk = OpenInputDesktop(0, false, DesktopReadObjects);
        if (desk == 0) return false; // access denied: a secure desktop is showing
        try
        {
            Span<char> name = stackalloc char[64];
            unsafe
            {
                fixed (char* p = name)
                {
                    if (!GetUserObjectInformationW(desk, UoiName, p, name.Length * 2, out _)) return false;
                }
            }
            var end = name.IndexOf('\0');
            return name[..(end < 0 ? name.Length : end)].Equals("Default", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CloseDesktop(desk);
        }
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetUserObjectInformationW(nint obj, int index, char* info, int length, out int needed);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseDesktop(nint desk);
}

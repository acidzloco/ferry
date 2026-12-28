using System.Runtime.InteropServices;

namespace Ferry.App.Services;

/// <summary>Whether the system asks for less motion (Windows: Animation effects off; Android sets <see cref="Read"/>).</summary>
public static class ReducedMotion
{
    public static Func<bool> Read { get; set; } = OperatingSystem.IsWindows() ? WindowsSaysNo : () => false;

    public static bool IsOn
    {
        get
        {
            try { return Read(); }
            catch (Exception) { return false; }
        }
    }

    private static bool WindowsSaysNo() => SystemParametersInfo(0x1042 /* SPI_GETCLIENTAREAANIMATION */, 0, out var animations, 0) && animations == 0;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, out int value, uint flags);
}

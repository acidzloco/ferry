using Ferry.App.Services;
using Microsoft.Win32;

namespace Ferry.Desktop;

/// <summary>
/// HKCU\Software\Microsoft\Windows\CurrentVersion\Run\Ferry = "&lt;exe&gt;" --tray. Apply(true) also repairs a value
/// that points elsewhere (the exe was moved or updated to another folder).
/// </summary>
internal sealed class RunKeyStartup(string exePath, string keyPath = @"Software\Microsoft\Windows\CurrentVersion\Run", string valueName = "Ferry")
    : IStartupRegistration
{
    private string Command => $"\"{exePath}\" {LifecycleController.TrayFlag}";

    public bool IsRegistered
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath);
            return string.Equals(key?.GetValue(valueName) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public void Apply(bool enabled)
    {
        if (enabled)
        {
            if (IsRegistered) return;
            using var key = Registry.CurrentUser.CreateSubKey(keyPath, writable: true);
            key.SetValue(valueName, Command, RegistryValueKind.String);
        }
        else
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
            if (key?.GetValue(valueName) != null) key.DeleteValue(valueName, throwOnMissingValue: false);
        }
    }
}

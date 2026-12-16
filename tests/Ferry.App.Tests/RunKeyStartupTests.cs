using Ferry.Desktop;
using Microsoft.Win32;

namespace Ferry.App.Tests;

public sealed class RunKeyStartupTests : IDisposable
{
    private readonly string _key = @"Software\Ferry.Tests\Run-" + Guid.NewGuid().ToString("N");

    private string? Value()
    {
        using var k = Registry.CurrentUser.OpenSubKey(_key);
        return k?.GetValue("Ferry") as string;
    }

    [Fact]
    public void Enable_writes_quoted_path_with_tray_flag()
    {
        var s = new RunKeyStartup(@"C:\Apps\Ferry\Ferry.exe", _key);
        s.Apply(true);
        Assert.Equal("\"C:\\Apps\\Ferry\\Ferry.exe\" --tray", Value());
        Assert.True(s.IsRegistered);
    }

    [Fact]
    public void Self_heal_rewrites_moved_path()
    {
        new RunKeyStartup(@"C:\Old\Ferry.exe", _key).Apply(true);
        var moved = new RunKeyStartup(@"D:\New Place\Ferry.exe", _key);
        Assert.False(moved.IsRegistered);
        moved.Apply(true);
        Assert.Equal("\"D:\\New Place\\Ferry.exe\" --tray", Value());
        Assert.True(moved.IsRegistered);
    }

    [Fact]
    public void Disable_removes_value()
    {
        var s = new RunKeyStartup(@"C:\Apps\Ferry.exe", _key);
        s.Apply(true);
        s.Apply(false);
        Assert.Null(Value());
        Assert.False(s.IsRegistered);
    }

    [Fact]
    public void Disable_when_absent_is_fine()
    {
        new RunKeyStartup(@"C:\Apps\Ferry.exe", _key).Apply(false);
        Assert.Null(Value());
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);
        using var parent = Registry.CurrentUser.OpenSubKey(@"Software\Ferry.Tests", writable: true);
        if (parent is { SubKeyCount: 0, ValueCount: 0 }) Registry.CurrentUser.DeleteSubKey(@"Software\Ferry.Tests", throwOnMissingSubKey: false);
    }
}

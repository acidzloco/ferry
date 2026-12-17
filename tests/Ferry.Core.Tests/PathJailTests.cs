using System.Runtime.InteropServices;
using System.Text;
using Ferry.Core.Server;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

/// <summary>Names Windows treats specially, long and look-alike paths, links reached by other names, and a fuzz.</summary>
public partial class PathJailTests
{
    [Theory]
    [InlineData("CON")]
    [InlineData("con")]
    [InlineData("CON.txt")]
    [InlineData("nul")]
    [InlineData("NUL.tar.gz")]
    [InlineData("AUX")]
    [InlineData("PRN.log")]
    [InlineData("COM1")]
    [InlineData("com9.dat")]
    [InlineData("COM0")]
    [InlineData("LPT1")]
    [InlineData("lpt9.txt")]
    [InlineData("COM¹")]   // COM¹ — Windows treats superscript digits as device numbers too
    [InlineData("LPT².txt")]
    [InlineData("CONIN$")]
    [InlineData("CONOUT$")]
    [InlineData("CON .txt")]
    [InlineData("sub/CON")]
    [InlineData("NUL/x")]
    public void Reserved_device_names_are_refused(string path)
    {
        using var dir = new TempDir();
        Assert.False(new VirtualFileSystem(dir.Path).TryResolve(path, out _, out _));
    }

    [Theory]
    [InlineData("a|b")]
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a\"b")]
    [InlineData("what?")]
    [InlineData("*.txt")]
    [InlineData("tab\there")]
    [InlineData("bell\u0007")]
    [InlineData("sub/x|y")]
    public void Characters_Windows_forbids_in_names_are_refused(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var dir = new TempDir();
        Assert.False(new VirtualFileSystem(dir.Path).TryResolve(path, out _, out _));
    }

    [Theory]
    [InlineData("CONSOLE.txt")]
    [InlineData("COM10")]
    [InlineData("NULL")]
    [InlineData("LPT")]
    [InlineData("icon.png")]
    [InlineData("aux-notes.md")]
    public void Names_that_only_look_like_devices_are_fine(string path)
    {
        using var dir = new TempDir();
        Assert.True(new VirtualFileSystem(dir.Path).TryResolve(path, out _, out _));
    }

    [Theory]
    [InlineData("a.")]
    [InlineData("a ")]
    [InlineData("file.txt.")]
    [InlineData("dir./x")]
    [InlineData("dir /x")]
    [InlineData("a. . ")]
    public void Names_ending_in_dot_or_space_are_refused(string path)
    {
        // Windows strips these, so "secret." would quietly mean "secret".
        using var dir = new TempDir();
        Assert.False(new VirtualFileSystem(dir.Path).TryResolve(path, out _, out _));
    }

    [Theory]
    [InlineData(".hidden")]
    [InlineData("a.b")]
    [InlineData(" leading")]
    [InlineData("two  spaces inside")]
    public void Dots_and_spaces_elsewhere_are_fine(string path)
    {
        using var dir = new TempDir();
        Assert.True(new VirtualFileSystem(dir.Path).TryResolve(path, out _, out _));
    }

    [Fact]
    public void Long_paths_stay_inside_the_root()
    {
        using var dir = new TempDir();
        var vfs = new VirtualFileSystem(dir.Path);
        var deep = string.Join('/', Enumerable.Range(0, 30).Select(i => $"folder-number-{i:D3}"));
        Assert.True(vfs.TryResolve(deep, out var phys, out _));
        Assert.True(phys.Length > 260);
        Assert.StartsWith(Path.GetFullPath(dir.Path), phys, StringComparison.OrdinalIgnoreCase);
        Assert.False(vfs.TryResolve(deep + "/" + string.Concat(Enumerable.Repeat("../", 31)) + "x", out _, out _));
    }

    [Theory]
    [InlineData("．．/x")]       // fullwidth dots
    [InlineData("a／b")]             // fullwidth slash
    [InlineData("..∕x")]            // division slash
    [InlineData("‮txt.exe")]        // right-to-left override
    [InlineData("café/café")] // composed and decomposed é
    public void Unicode_look_alikes_stay_inside_the_root(string path)
    {
        using var dir = new TempDir();
        var vfs = new VirtualFileSystem(dir.Path);
        if (vfs.TryResolve(path, out var phys, out _))
            Assert.StartsWith(Path.GetFullPath(dir.Path) + Path.DirectorySeparatorChar, phys, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_link_to_outside_reached_by_its_short_name_is_refused()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempDir();
        using var outside = new TempDir();
        File.WriteAllText(Path.Combine(outside.Path, "secret.txt"), "x");
        var link = Path.Combine(root.Path, "a-long-link-name");
        Assert.True(TestLinks.CreateDirectoryLink(link, outside.Path));
        var shortName = ShortName(link);
        if (shortName == null || shortName.Equals("a-long-link-name", StringComparison.OrdinalIgnoreCase))
            return; // 8.3 names are switched off on this volume: nothing to alias
        var vfs = new VirtualFileSystem(root.Path);
        Assert.False(vfs.TryResolve(shortName + "/secret.txt", out _, out _));
        Assert.False(vfs.TryResolve("a-long-link-name/secret.txt", out _, out _));
    }

    [Fact]
    public void Fuzzed_paths_never_throw_and_never_leave_the_root()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(Path.Combine(dir.Path, "sub"));
        var vfs = new VirtualFileSystem(dir.Path);
        var root = Path.GetFullPath(dir.Path);
        var pieces = new[] { "/", "\\", ".", "..", " ", ":", "\0", "CON", "nul", "COM1", "~1", "?", "*", "<", ">", "|", "\"",
            "．", "∕", "‮", "�", "a", "sub", "é", "$", "%2e", "//", "\\\\", "C:", "\t", "\r" };
        var rng = new Random(20261217);
        for (var i = 0; i < 20_000; i++)
        {
            var sb = new StringBuilder();
            var n = rng.Next(1, 12);
            for (var j = 0; j < n; j++) sb.Append(pieces[rng.Next(pieces.Length)]);
            var path = sb.ToString();
            if (!vfs.TryResolve(path, out var phys, out var virt)) continue;
            Assert.True(phys.Equals(root, StringComparison.OrdinalIgnoreCase)
                || phys.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), $"{path} -> {phys}");
            foreach (var seg in virt.Split('/', StringSplitOptions.RemoveEmptyEntries))
                Assert.False(seg.EndsWith('.') || seg.EndsWith(' '), $"{path} -> segment '{seg}'");
        }
    }

    private static string? ShortName(string path)
    {
        var buffer = new StringBuilder(1024);
        var n = GetShortPathName(path, buffer, buffer.Capacity);
        return n == 0 ? null : Path.GetFileName(buffer.ToString());
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetShortPathNameW")]
    private static extern uint GetShortPathName(string longPath, StringBuilder shortPath, int bufferLength);
}

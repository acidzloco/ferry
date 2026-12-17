using Ferry.Core.Ai;
using Ferry.Core.Storage;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests.Ai;

public class JailedFileSystemTests
{
    private static void Refused(Action act, string reason = AiText.OutsideReach) =>
        Assert.Equal(reason, Assert.Throws<UnauthorizedAccessException>(act).Message);

    [Fact]
    public void A_junction_inside_pointing_out_is_refused_for_every_operation()
    {
        using var dir = new TempDir();
        var root = dir.Combine("ai"); var outside = dir.Combine("secret");
        Directory.CreateDirectory(root); Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "id_rsa"), "key");
        var link = Path.Combine(root, "x");
        Assert.True(TestLinks.CreateDirectoryLink(link, outside), "could not create a junction");
        var fs = new JailedFileSystem(() => [new AiFolder("AI", root, ReadOnly: false)]);
        var inLink = Path.Combine(link, "id_rsa");
        Refused(() => fs.Stat(inLink));
        Refused(() => fs.List(link));
        Refused(() => fs.OpenRead(inLink).Dispose());
        Refused(() => fs.OpenWriteAt(Path.Combine(link, "new"), 0).Dispose());
        Refused(() => fs.CreateFolder(Path.Combine(link, "d")));
        Refused(() => fs.Move(inLink, Path.Combine(root, "stolen"), false));
        Refused(() => fs.DeleteFile(inLink));
        Refused(() => fs.OpenRead(Path.Combine(outside, "id_rsa")).Dispose());
        Assert.True(File.Exists(Path.Combine(outside, "id_rsa")));
        Assert.DoesNotContain(fs.List(root), e => e.Name == "x"); // links aren't listed
    }

    [Fact]
    public void Read_only_refuses_every_write_but_allows_reads()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.Combine("a.txt"), "hello");
        var fs = new JailedFileSystem(() => [new AiFolder("AI", dir.Path)]);
        var a = dir.Combine("a.txt");
        Assert.NotNull(fs.Stat(a));
        using (var r = fs.OpenRead(a)) Assert.Equal(5, r.Length);
        Assert.Single(fs.List(dir.Path));
        Refused(() => fs.OpenWrite(dir.Combine("b"), FsWriteMode.CreateNew).Dispose(), AiText.ReadOnly);
        Refused(() => fs.OpenWriteAt(a, 0).Dispose(), AiText.ReadOnly);
        Refused(() => fs.SetLength(a, 0), AiText.ReadOnly);
        Refused(() => fs.DeleteFile(a), AiText.ReadOnly);
        Refused(() => fs.CreateFolder(dir.Combine("d")), AiText.ReadOnly);
        Refused(() => fs.Move(a, dir.Combine("c"), false), AiText.ReadOnly);
        Assert.Equal("hello", File.ReadAllText(a));
    }

    [Fact]
    public void The_folder_itself_can_not_be_deleted_or_moved()
    {
        using var dir = new TempDir();
        var root = dir.Combine("ai"); Directory.CreateDirectory(root);
        var fs = new JailedFileSystem(() => [new AiFolder("AI", root, ReadOnly: false)]);
        Refused(() => fs.DeleteFolder(root, false));
        Refused(() => fs.Move(root, dir.Combine("elsewhere"), false));
        Assert.True(Directory.Exists(root));
    }

    [Fact]
    public void Creating_the_folder_itself_is_a_harmless_no_op_unless_read_only()
    {
        using var dir = new TempDir();
        var root = dir.Combine("ai"); Directory.CreateDirectory(root);
        new JailedFileSystem(() => [new AiFolder("AI", root, ReadOnly: false)]).CreateFolder(root); // a download's "make sure the folder exists"
        var e = Assert.Throws<UnauthorizedAccessException>(() => new JailedFileSystem(() => [new AiFolder("AI", root)]).CreateFolder(root));
        Assert.Equal(AiText.ReadOnly, e.Message);
    }

    [Fact]
    public void A_folder_swapped_for_a_junction_after_listing_is_refused_at_open()
    {
        using var dir = new TempDir();
        var root = dir.Combine("ai"); var outside = dir.Combine("out");
        Directory.CreateDirectory(Path.Combine(root, "sub")); Directory.CreateDirectory(outside);
        var fs = new JailedFileSystem(() => [new AiFolder("AI", root, ReadOnly: false)]);
        var target = fs.ToPhysical(new AiFolder("AI", root, false), ["sub", "f.bin"]);
        Directory.Delete(Path.Combine(root, "sub"));
        Assert.True(TestLinks.CreateDirectoryLink(Path.Combine(root, "sub"), outside));
        Refused(() => fs.OpenWriteAt(target, 0).Dispose());
        Assert.Empty(Directory.GetFiles(outside));
    }

    [Fact]
    public void A_folder_removed_or_made_read_only_takes_effect_at_the_next_call()
    {
        using var dir = new TempDir();
        var folders = new List<AiFolder> { new("AI", dir.Path, ReadOnly: false) };
        var fs = new JailedFileSystem(() => folders);
        fs.CreateFolder(dir.Combine("ok"));
        folders[0] = folders[0] with { ReadOnly = true };
        Refused(() => fs.CreateFolder(dir.Combine("no")), AiText.ReadOnly);
        folders.Clear();
        Refused(() => fs.Stat(dir.Combine("ok")));
    }

    [Fact]
    public void Hidden_system_files_are_refused()
    {
        using var dir = new TempDir();
        var p = dir.Combine("desktop.ini");
        File.WriteAllText(p, "x");
        File.SetAttributes(p, FileAttributes.Hidden | FileAttributes.System);
        var fs = new JailedFileSystem(() => [new AiFolder("AI", dir.Path)]);
        Refused(() => fs.OpenRead(p).Dispose());
        Assert.Empty(fs.List(dir.Path));
    }

    [Fact]
    public void Bad_names_below_the_folder_are_refused()
    {
        using var dir = new TempDir();
        var fs = new JailedFileSystem(() => [new AiFolder("AI", dir.Path, ReadOnly: false)]);
        Refused(() => fs.OpenWriteAt(dir.Combine("CON"), 0).Dispose());
        Refused(() => fs.OpenWriteAt(dir.Combine("a.txt:secret"), 0).Dispose());
        Refused(() => fs.OpenWriteAt(dir.Path + "\\x\u202Etxt.exe", 0).Dispose());
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint GetShortPathNameW(string longPath, System.Text.StringBuilder shortPath, uint size);

    [Fact]
    public void A_short_name_is_the_same_destination_as_the_long_name()
    {
        // LONGFO~1\x.txt and LongFolderNameHere\x.txt are one file: they must be one lock, or "busy" would miss the other
        // writer. (GetFullPath expands existing 8.3 names on Windows; this pins it.)
        if (!OperatingSystem.IsWindows()) return;
        using var dir = new TempDir();
        var root = dir.Combine("ai");
        var longDir = Path.Combine(root, "LongFolderNameHere");
        Directory.CreateDirectory(longDir);
        File.WriteAllText(Path.Combine(longDir, "LongFileNameHere.txt"), "x");
        var sb = new System.Text.StringBuilder(1024);
        Assert.True(GetShortPathNameW(Path.Combine(longDir, "LongFileNameHere.txt"), sb, 1024) > 0);
        var shortPath = sb.ToString();
        if (shortPath.EndsWith("LongFileNameHere.txt", StringComparison.OrdinalIgnoreCase)) return; // no 8.3 names on this volume
        Assert.Equal(DestinationKey.Local(Path.Combine(longDir, "LongFileNameHere.txt")), DestinationKey.Local(shortPath));
        var fs = new JailedFileSystem(() => [new AiFolder("AI", root, ReadOnly: false)]);
        Assert.Equal("AI", fs.FolderOf(shortPath).Name);
    }
}

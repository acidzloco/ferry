using System.Text.Json;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Ai;
using Ferry.Core.Push;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.App.Tests;

/// <summary>An AI helpers service on temp files with a fake pipe (counts opens/closes) and scripted dialogs.</summary>
internal sealed class AiWorld : IDisposable
{
    public readonly TempDir Dir = new();
    public readonly AppSettings Settings = new();
    public readonly FakeDialogs Dialogs = new();
    public readonly FakeTimeProvider Time = new();
    public readonly SiteStore Sites;
    public readonly SiteLeaseRegistry Leases = new();
    public readonly DestinationLocks Locks = new();
    public readonly AiHelpersService Ai;
    public int Saves;
    public int PipesOpened;
    public int PipesClosed;

    private sealed class Pipe(AiWorld w) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() { w.PipesClosed++; return ValueTask.CompletedTask; }
    }

    public AiWorld(AppSettings? settings = null)
    {
        if (settings != null) Settings = settings;
        Sites = new SiteStore(Dir.Combine("sites.json"), new InMemorySecretStore());
        Ai = new AiHelpersService(new AppPaths(Dir.Combine("Ferry")), () => Settings, _ => Saves++, Sites, Leases, Locks,
            new DialogAiApprover(Dialogs, new ImmediateDispatcher()), new NoProcesses(), _ => { PipesOpened++; return new Pipe(this); },
            () => new AiServerStatus(false, 0, 0), () => 0, new ImmediateDispatcher(), Time);
    }

    public SettingsViewModel SettingsPage() => new(() => Settings, _ => Saves++, _ => { }, Ai, Dialogs);

    private sealed class NoProcesses : IProcessInfo
    {
        public string? ImagePath(int pid) => null;
        public int? ParentId(int pid) => null;
        public DateTime? StartTimeUtc(int pid) => null;
        public string? CommandLine(int pid) => null;
    }

    public void Dispose()
    {
        Ai.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Dir.Dispose();
    }
}

public class AiHelpersSettingsTests
{
    [Fact]
    public async Task Off_by_default_and_no_pipe_created()
    {
        Assert.False(new AppSettings().Ai.Enabled);
        Assert.Empty(new AppSettings().Ai.Folders);
        using var w = new AiWorld();
        await w.Ai.StartAsync();
        var vm = w.SettingsPage();
        Assert.False(vm.AiEnabled);
        Assert.False(w.Ai.Enabled);
        Assert.Equal(0, w.PipesOpened);
    }

    [Fact]
    public async Task Turning_on_starts_the_pipe_and_off_stops_it()
    {
        using var w = new AiWorld();
        var vm = w.SettingsPage();
        vm.AiEnabled = true;
        await vm.AiSwitching;
        Assert.True(w.Ai.Enabled);
        Assert.True(w.Settings.Ai.Enabled);
        Assert.Equal((1, 0), (w.PipesOpened, w.PipesClosed));

        vm.AiEnabled = false;
        await vm.AiSwitching;
        Assert.False(w.Ai.Enabled);
        Assert.False(w.Settings.Ai.Enabled);
        Assert.Equal((1, 1), (w.PipesOpened, w.PipesClosed));
    }

    [Fact]
    public async Task Switch_saved_on_comes_back_on_at_start()
    {
        using var w = new AiWorld(new AppSettings { Ai = new AiSettings { Enabled = true } });
        await w.Ai.StartAsync();
        Assert.True(w.Ai.Enabled);
        Assert.Equal(1, w.PipesOpened);
    }

    [Fact]
    public async Task Adding_documents_or_onedrive_folder_shows_the_problem()
    {
        using var w = new AiWorld();
        var vm = w.SettingsPage();
        foreach (var bad in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                     Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                 })
        {
            w.Dialogs.FolderAnswer = bad;
            await vm.AddAiFolderCommand.ExecuteAsync(null);
            Assert.Equal(AiReach.FolderProblem(bad), w.Dialogs.Errors[^1]);
        }
        Assert.Empty(vm.AiFolders);
        Assert.Empty(w.Settings.Ai.Folders);
    }

    [Fact]
    public async Task New_ai_folder_is_read_only()
    {
        using var w = new AiWorld();
        var vm = w.SettingsPage();
        w.Dialogs.FolderAnswer = Directory.CreateDirectory(w.Dir.Combine("Work")).FullName;
        await vm.AddAiFolderCommand.ExecuteAsync(null);
        var row = Assert.Single(vm.AiFolders);
        Assert.True(row.ReadOnly);
        Assert.Equal("Work", row.Name);
        Assert.Equal(new AiFolder("Work", w.Dialogs.FolderAnswer, true), Assert.Single(w.Settings.Ai.Folders));

        // the same folder twice is not added again; another folder with the same name gets its own name
        await vm.AddAiFolderCommand.ExecuteAsync(null);
        Assert.Single(vm.AiFolders);
        w.Dialogs.FolderAnswer = Directory.CreateDirectory(w.Dir.Combine("other", "Work")).FullName;
        await vm.AddAiFolderCommand.ExecuteAsync(null);
        Assert.Equal(["Work", "Work 2"], vm.AiFolders.Select(f => f.Name));

        row.ReadOnly = false;
        Assert.False(w.Settings.Ai.Folders[0].ReadOnly);
        vm.RemoveAiFolderCommand.Execute(row);
        Assert.Equal(["Work 2"], w.Settings.Ai.Folders.Select(f => f.Name));
    }

    [Fact]
    public async Task Forget_removes_the_client_row()
    {
        using var w = new AiWorld();
        w.Ai.Clients.Remember(new AiClientIdentity(new string('b', 64), "claude.exe", @"C:\Tools\claude.exe", null, null, false));
        var vm = w.SettingsPage();
        var row = Assert.Single(vm.AiClients);
        Assert.Equal("claude.exe", row.Label);
        Assert.Equal(@"C:\Tools\claude.exe", row.Program);
        await vm.ForgetAiClientCommand.ExecuteAsync(row);
        Assert.Empty(vm.AiClients);
        Assert.Empty(w.Ai.Clients.All);
    }

    [Fact]
    public void Setup_line_points_next_to_Ferry_exe()
    {
        using var w = new AiWorld();
        var vm = w.SettingsPage();
        var shim = Path.Combine(AppContext.BaseDirectory, "ferry-mcp.exe");
        Assert.Equal(shim, AiHelpersService.DefaultShimPath);
        Assert.Equal($"claude mcp add ferry -- \"{shim}\"", vm.SetupLine);
        using var json = JsonDocument.Parse(vm.SetupJson);
        Assert.Equal(shim, json.RootElement.GetProperty("mcpServers").GetProperty("ferry").GetProperty("command").GetString());
    }

    // ---- site editor ----

    [Fact]
    public void Ai_on_requires_a_remote_folder()
    {
        var e = SiteEditorViewModel.New();
        e.Name = "Box";
        e.Host = "10.9.8.7";
        Assert.False(e.AiEnabled);
        Assert.True(e.IsValid);
        Assert.Null(e.AiRemoteFolderError);
        e.AiEnabled = true;
        Assert.Equal("Choose the folder on this site the AI may use", e.AiRemoteFolderError);
        Assert.False(e.IsValid);
        e.AiRemoteFolder = "/srv/ai";
        Assert.Null(e.AiRemoteFolderError);
        Assert.True(e.IsValid);
    }

    [Fact]
    public void Ps5_prefills_the_ai_folder_from_push_target()
    {
        Assert.Equal(Site.DefaultPushTarget, SiteEditorViewModel.Ps5().AiRemoteFolder);
        var e = SiteEditorViewModel.New();
        e.PushTarget = "/data/games";
        e.Kind = SiteKind.PS5;
        Assert.Equal("/data/games", e.AiRemoteFolder);
        Assert.False(e.AiEnabled); // pre-filled, still off

        var typed = SiteEditorViewModel.New();
        typed.AiRemoteFolder = "/mine";
        typed.Kind = SiteKind.PS5;
        Assert.Equal("/mine", typed.AiRemoteFolder);
    }

    [Fact]
    public async Task Unticking_drops_the_site()
    {
        using var w = new AiWorld();
        var dropped = new List<Guid>();
        var sites = new SitesViewModel(w.Sites, w.Dialogs, dropAiSite: id => { dropped.Add(id); return Task.CompletedTask; });
        w.Dialogs.SiteEditor = e =>
        {
            e.Name = "Box";
            e.Host = "10.9.8.7";
            e.AiEnabled = true;
            e.AiRemoteFolder = "/srv/ai";
            return true;
        };
        await sites.AddCommand.ExecuteAsync(null);
        var site = Assert.Single(w.Sites.Sites);
        Assert.True(site.AiEnabled);
        Assert.Equal("/srv/ai", site.AiRemoteFolder);
        Assert.Empty(dropped);

        w.Dialogs.SiteEditor = e => { e.AiEnabled = false; return true; };
        await sites.EditCommand.ExecuteAsync(sites.Sites[0]);
        Assert.False(Assert.Single(w.Sites.Sites).AiEnabled);
        Assert.Equal([site.Id], dropped);
    }
}

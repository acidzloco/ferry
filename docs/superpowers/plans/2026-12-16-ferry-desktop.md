# Ferry Desktop Implementation Plan (Plan 2 of 3)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A good-looking, friendly Windows app on top of Ferry.Core: dual-pane browser, transfer queue, built-in server, saved sites (with PS5 preset), settings — client and server in ONE window.

**Architecture:** `Ferry.App` (Avalonia 12 class library, MVVM with CommunityToolkit.Mvvm) holds all view models and views and stays platform-neutral so Android (Plan 3) and macOS reuse it. `Ferry.Desktop` is the thin Windows head (Program.cs, DPAPI secret store). View models never touch Avalonia types except through `IUiDispatcher`, `IDialogService` and `ITicker`, so they are unit-tested without a UI; a few Avalonia.Headless tests prove the views render.

**Tech Stack:** .NET 10, Avalonia 12.2.x, FluentAvaloniaUI 3.1.x (Fluent/Windows 11 look, NavigationView, ContentDialog), CommunityToolkit.Mvvm 8.4.x, Avalonia DataGrid, System.Security.Cryptography.ProtectedData (DPAPI), xUnit v3 + Avalonia.Headless.XUnit 12.2.x for UI tests, existing Ferry.Core.

**Spec:** `docs/superpowers/specs/2026-12-16-ferry-ftp-design.md` (§5.5 UI, §5.6 secrets). Plan 1: `docs/superpowers/plans/2026-12-16-ferry-core.md`.

## Global Constraints

- ONE app: client and server in the same window (user hard requirement).
- `Ferry.App` must not reference Windows-only APIs (DPAPI lives in `Ferry.Desktop`).
- Dark theme by default, accent colour teal `#14B8A6`; light theme selectable. Clean > feature-dense (anti-goal: FileZilla clutter).
- Default conflict action **Ask** → dialog: Overwrite / Skip / Rename + "Do this for all".
- Queue parallelism = `min(Settings.Parallelism (default 2), site.MaxConnections)`.
- PS5 preset: FTP, port **2121**, user `anonymous`, empty password, MaxConnections **1**.
- Server settings default from `FtpServerOptions` (port 2121, passive 40000–40100, TLS required for non-LAN). Server does NOT autostart unless the user ticks "Start server when Ferry opens".
- Plain-FTP-from-outside must show a warning (spec anti-goal).
- App data: `%AppData%\Ferry\` → `settings.json`, `sites.json`, `users.json`, `server.pfx`, `secrets.dat`.
- Passwords only in `secrets.dat` (DPAPI CurrentUser). Never in JSON, never in logs.
- Worker-thread events (TransferItem, FtpServer) reach view models only via `IUiDispatcher` or the `ITicker` poll.

## Review Focus

1. **Cross-thread UI updates** — TransferItem/FtpServer events fire on worker threads; touching bound collections there crashes Avalonia. → Task 6 `QueueViewModelTests.Rows_update_only_on_ticker` and Task 8 `ServerViewModelTests.Activity_goes_through_dispatcher`.
2. **Editing a site must keep its pin** unless host/port/protocol changed (Plan 1 minor M4). → Task 9 `SitesViewModelTests.Edit_keeps_pin_unless_endpoint_changes`.
3. **Ask conflicts for a 300-file folder** — one dialog with "Do this for all", not 300 dialogs. → Task 6 `QueueViewModelTests.Apply_to_all_answers_remaining_conflicts`.
4. **Navigating into a folder without access / a removed USB drive** — pane shows an error line, does not crash, stays on the previous folder. → Task 4 `LocalPaneTests.Access_denied_keeps_previous_folder`.
5. **Remote connection lost while browsing** (PS5 turned off) — browse pane shows "Disconnected — Reconnect", queue keeps retrying independently. → Task 5 `RemotePaneTests.Lost_connection_sets_disconnected_state`.

---

## File Structure

```
src/Ferry.App/
  Ferry.App.csproj                 # Avalonia lib: Avalonia, FluentAvaloniaUI, DataGrid, CommunityToolkit.Mvvm, ref Ferry.Core
  App.axaml / App.axaml.cs         # theme, resources, composition root (AppServices)
  AppServices.cs                   # builds stores/services from AppPaths + platform ISecretStore
  Services/
    AppPaths.cs  AppSettings.cs  SettingsStore.cs
    IUiDispatcher.cs  AvaloniaUiDispatcher.cs
    ITicker.cs  AvaloniaTicker.cs
    IDialogService.cs  DialogService.cs        # ContentDialog-based
    LocalFileSystem.cs  Format.cs              # bytes/speed/eta text
  ViewModels/
    MainViewModel.cs
    FileEntryViewModel.cs  FilePaneViewModel.cs  LocalPaneViewModel.cs  RemotePaneViewModel.cs
    ConnectionViewModel.cs  QueueViewModel.cs  TransferRowViewModel.cs
    ServerViewModel.cs  SitesViewModel.cs  SiteEditorViewModel.cs  SettingsViewModel.cs
  Views/
    MainWindow.axaml(.cs)  BrowsePage.axaml(.cs)  ServerPage.axaml(.cs)
    SitesPage.axaml(.cs)  SettingsPage.axaml(.cs)  FilePaneView.axaml(.cs)  QueueView.axaml(.cs)
    Dialogs/ (TrustDialog, ConflictDialog, UserDialog, SiteDialog content controls)
src/Ferry.Desktop/
  Ferry.Desktop.csproj  Program.cs  DpapiSecretStore.cs  app.manifest  Assets/ferry.ico
tests/Ferry.App.Tests/
  Ferry.App.Tests.csproj           # xunit.v3 + Avalonia.Headless.XUnit; refs Ferry.App, Ferry.Desktop
  Fakes/ FakeDialogs.cs  ImmediateDispatcher.cs  ManualTicker.cs  LocalServer.cs
```

---

### Task 1: Scaffold Ferry.App / Ferry.Desktop / Ferry.App.Tests + headless smoke

**Files:** Create the three projects, `App.axaml`, `Views/MainWindow.axaml`, `ViewModels/MainViewModel.cs`, `Program.cs`, `tests/.../TestAppBuilder.cs`, `tests/.../MainWindowTests.cs`.

**Interfaces:**
- Produces: `MainViewModel { ObservableCollection<NavItem> Pages; NavItem SelectedPage; }` with `record NavItem(string Key, string Title, string Icon)` keys `browse`, `server`, `sites`, `settings` (titles: "Browse", "Server", "Sites", "Settings").

- [ ] **Step 1:** Create projects: `Ferry.App` (classlib net10.0, `<AvaloniaUseCompiledBindingsByDefault>true`), `Ferry.Desktop` (WinExe net10.0, ref Ferry.App, Avalonia.Desktop), `Ferry.App.Tests` (xunit.v3, Avalonia.Headless.XUnit, refs App + Desktop). Add to sln. Packages: Avalonia 12.2.x, Avalonia.Controls.DataGrid, FluentAvaloniaUI 3.1.x, CommunityToolkit.Mvvm 8.4.x, Avalonia.Fonts.Inter.
- [ ] **Step 2: Failing headless test** `MainWindow_shows_four_pages`: create `MainWindow` with `MainViewModel`, show it, assert a `NavigationView` with menu items "Browse", "Server", "Sites", "Settings" exists and Browse is selected.
- [ ] **Step 3:** `dotnet test tests/Ferry.App.Tests` → FAIL.
- [ ] **Step 4:** Implement App (FluentAvaloniaTheme, dark, accent `#14B8A6`), MainWindow with NavigationView bound to `Pages`, placeholder page content, Program.cs (`BuildAvaloniaApp().UsePlatformDetect().WithInterFont()`).
- [ ] **Step 5:** Test → PASS; `dotnet run --project src/Ferry.Desktop` opens a window (manual glance, then close).
- [ ] **Step 6:** Commit `feat(app): scaffold Avalonia app, desktop head and UI tests`.

### Task 2: AppPaths, AppSettings, SettingsStore

**Interfaces:**
- `sealed class AppPaths(string root) { static AppPaths Default; /* %AppData%\Ferry */ string Settings, Sites, Users, Certificate, Secrets; }`
- `sealed class AppSettings { int Parallelism = 2; ConflictAction DefaultConflict = Ask; string Theme = "Dark"; string? LastLocalPath; ServerSettings Server = new(); }`
- `sealed class ServerSettings { int Port = 2121; int PassiveFirst = 40000; int PassiveLast = 40100; string? PassiveAddress; bool RequireTlsForNonLan = true; bool StartWithApp; FtpServerOptions ToOptions(); }`
- `sealed class SettingsStore(string path) { AppSettings Load(); void Save(AppSettings s); }` — corrupt/missing file → defaults (never throws on load).

- [ ] Tests (`SettingsStoreTests`): defaults when missing; roundtrip all fields; corrupt JSON → defaults; `ToOptions()` copies port/passive/TLS and parses PassiveAddress (invalid string → null).
- [ ] RED → implement → GREEN → commit `feat(app): settings and app paths`.

### Task 3: DpapiSecretStore (Ferry.Desktop)

**Interfaces:** `sealed class DpapiSecretStore(string path) : ISecretStore` — dictionary serialized to JSON, whole blob protected with `ProtectedData.Protect(..., DataProtectionScope.CurrentUser)`, written atomically (tmp + move). Unreadable file → empty store + keeps a `.bad` copy.

- [ ] Tests: set/get/remove roundtrip across instances; file bytes do not contain the secret (UTF-8 and UTF-16); corrupt file → empty, `.bad` exists.
- [ ] RED → implement → GREEN → commit `feat(desktop): DPAPI secret store`.

### Task 4: LocalFileSystem, Format, LocalPaneViewModel

**Interfaces:**
- `sealed record LocalEntry(string Name, string FullPath, bool IsDirectory, long Size, DateTime? Modified)`
- `static class LocalFileSystem { IReadOnlyList<LocalEntry> Drives(); IReadOnlyList<LocalEntry> List(string dir); }` — `List` skips hidden+system entries; throws `UnauthorizedAccessException`/`DirectoryNotFoundException` to caller.
- `static class Format { string Bytes(long); string Speed(double bytesPerSec); string Eta(TimeSpan?); }` — `Bytes(0)="0 B"`, `Bytes(1536)="1.5 KB"`, `Bytes(42_100_000_000)="39.2 GB"` (1024-based, 1 decimal, invariant culture); `Speed(38*1024*1024)="38.0 MB/s"`; `Eta(null)="—"`, `Eta(7m12s)="7:12"`, `Eta(1h2m3s)="1:02:03"`.
- `sealed partial class FileEntryViewModel(string Name, string FullPath, bool IsDirectory, long Size, DateTimeOffset? Modified) { string SizeText; string ModifiedText; string Icon; }`
- `abstract partial class FilePaneViewModel : ObservableObject { [ObservableProperty] string Path; ObservableCollection<FileEntryViewModel> Entries; [ObservableProperty] string? Error; [ObservableProperty] bool IsBusy; ObservableCollection<FileEntryViewModel> Selected; IAsyncRelayCommand<FileEntryViewModel> OpenCommand; IAsyncRelayCommand UpCommand; IAsyncRelayCommand RefreshCommand; Task<bool> NavigateAsync(string path); }` — on failure sets `Error`, keeps previous `Path`/`Entries`, returns false. Folders sorted first, then name (ordinal ignore case). "This PC" (empty path) lists drives.
- `sealed class LocalPaneViewModel : FilePaneViewModel` + `CreateFolderAsync(name)`, `RenameAsync(entry, newName)`, `DeleteAsync(entries)` (asks `IDialogService.ConfirmAsync` first).

- [ ] Tests (`FormatTests`, `LocalPaneTests`): Format values above; navigate temp dir lists files+dirs dirs-first; Up from drive root → "This PC" drive list; `Access_denied_keeps_previous_folder` (navigate to a non-existent path → Error set, Path unchanged); delete asks confirm and respects "no".
- [ ] RED → implement → GREEN → commit `feat(app): local pane and formatting`.

### Task 5: ConnectionViewModel + RemotePaneViewModel

**Interfaces:**
- `interface IDialogService { Task<bool> ConfirmAsync(string title, string message); Task<bool> TrustAsync(string host, string fingerprint, bool changed); Task<(ConflictAction Action, bool ForAll)?> AskConflictAsync(string name, string direction); Task<string?> PromptAsync(string title, string initial); Task ShowErrorAsync(string title, string message); }`
- `sealed class DialogCertificateTrust(IDialogService d) : ICertificateTrust`
- `sealed partial class ConnectionViewModel : ObservableObject { ConnectionViewModel(SiteStore sites, IDialogService dialogs, Func<AppSettings> settings); [ObservableProperty] bool IsConnected; [ObservableProperty] string Title; ConnectionProfile? Profile; Guid? SiteId; TransferQueue? Queue; Task ConnectAsync(ConnectionProfile profile, Guid? siteId, CancellationToken ct); Task DisconnectAsync(); Func<IRemoteFileSystem> CreateRemote; event Action? Connected; }` — browse uses its own remote; queue uses `CreateRemote` with parallelism `min(settings.Parallelism, profile.MaxConnections)`; after first-use trust on a saved site → `sites.UpdatePin`; profile for queue/browse after that carries the pin (no second prompt). `FingerprintMismatchException` → `dialogs.TrustAsync(changed:true)` shown as red warning; connect fails unless user accepts (then pin updated).
- `sealed class RemotePaneViewModel : FilePaneViewModel` (uses `ConnectionViewModel` remote) + `IsDisconnected`, `ReconnectCommand`, create/rename/delete like local. Any `IOException`/`FtpException` during browse → `IsDisconnected=true`, `Error="Disconnected — "+message`.

- [ ] Tests with `LocalServer` fixture (starts a Ferry.Core `FtpServer` on loopback, Port=0, temp root, user ali/rahsia123): connect + list root; FTPS unknown cert → `TrustAsync` called once, pin saved to site, queue workers never prompt again; mismatch → `TrustAsync(changed:true)`, decline → not connected; MaxConnections=1 → queue parallelism 1; `Lost_connection_sets_disconnected_state` (stop server, refresh → IsDisconnected, Reconnect after restart works).
- [ ] RED → implement → GREEN → commit `feat(app): connections and remote pane`.

### Task 6: QueueViewModel + TransferRowViewModel

**Interfaces:**
- `interface ITicker { event Action Tick; }` (Avalonia impl: DispatcherTimer 250 ms); `ManualTicker` fake with `Fire()`.
- `sealed partial class TransferRowViewModel : ObservableObject { Guid Id; string Name; string DirectionIcon; double Percent; string ProgressText /* "1.2 GB / 4.0 GB" */; string SpeedText; string EtaText; TransferState State; string? Error; void Refresh(TransferItem item); }`
- `sealed partial class QueueViewModel : ObservableObject { QueueViewModel(ITicker ticker, IDialogService dialogs); void Attach(TransferQueue q); ObservableCollection<TransferRowViewModel> Rows; string Summary /* "3 running · 12 queued · 38.0 MB/s" */; commands Pause(row), Resume(row), Cancel(row), RetryFailed, ClearFinished; }` — on each Tick: add rows for new items, `Refresh` all, then handle the first item in `NeedsDecision` by asking (one dialog at a time); if `ForAll` → `Resolve` every NeedsDecision item with that action and remember it for later NeedsDecision items of this queue.

- [ ] Tests: `Rows_update_only_on_ticker` (item changes on worker thread do not change rows until `Fire()`); percent/progress/speed text; `Apply_to_all_answers_remaining_conflicts` (5 uploads over existing remote files → exactly 1 dialog, all 5 Completed with Overwrite); dialog cancelled → items stay NeedsDecision and are not asked again until "Retry"; ClearFinished removes Completed/Skipped/Cancelled.
- [ ] RED → implement → GREEN → commit `feat(app): transfer queue view model with conflict prompt`.

### Task 7: Transfers from panes (buttons + drag-drop targets)

**Interfaces:** `BrowseViewModel { LocalPaneViewModel Local; RemotePaneViewModel Remote; ConnectionViewModel Connection; QueueViewModel Queue; QuickConnect fields Host, Port, Protocol, User, Password; IAsyncRelayCommand QuickConnectCommand, UploadCommand, DownloadCommand; Task UploadPathsAsync(IEnumerable<string> localPaths, string remoteDir); Task DownloadEntriesAsync(IEnumerable<FileEntryViewModel> remote, string localDir); }` — folders use `EnqueueFolder*Async`; when the queue goes idle, the target pane refreshes. Protocol change updates Port to `ConnectionProfile.DefaultPort` unless the user typed a port.

- [ ] Tests: upload selection (2 files + 1 folder) → remote has all, remote pane refreshed; download selection into local pane folder; quick connect with Protocol=Sftp sets port 22; Upload without connection → error text "Connect to a server first", nothing enqueued.
- [ ] RED → implement → GREEN → commit `feat(app): upload/download from panes`.

### Task 8: ServerViewModel

**Interfaces:** `sealed partial class ServerViewModel : ObservableObject { ServerViewModel(AppPaths paths, Func<AppSettings> settings, Action<AppSettings> save, UserStore users, IUiDispatcher ui, IDialogService dialogs); bool IsRunning; string StatusText; IReadOnlyList<string> Addresses /* "LAN 192.168.1.20:2121", "Tailscale 100.x.y.z:2121" */; string Fingerprint; ObservableCollection<SessionRowViewModel> Sessions; ObservableCollection<string> Activity /* max 500, newest first */; ObservableCollection<FtpUser> Users; IAsyncRelayCommand StartCommand, StopCommand; AddUserCommand, EditUserCommand, RemoveUserCommand, KickCommand; string? Warning; }` — Warning = "Plain FTP from outside is unsafe…" when `RequireTlsForNonLan` is off; "Add a user first" when no users and Start pressed (start refused). Settings edits (port, passive range, public address, TLS, start-with-app) saved immediately; changing them while running shows "Restart the server to apply".

- [ ] Tests: start → IsRunning, FluentFTP client logs in as added user; start with no users → refused + warning; `Activity_goes_through_dispatcher` (events from server thread land via `IUiDispatcher.Post`, verified with a recording dispatcher); kick removes session; TLS-off warning; Activity capped at 500.
- [ ] RED → implement → GREEN → commit `feat(app): server page view model`.

### Task 9: SitesViewModel + SiteEditorViewModel

**Interfaces:** `SitesViewModel { ObservableCollection<SiteRowViewModel> Sites /* grouped by Folder */; AddCommand, AddPs5Command, EditCommand, DeleteCommand, ConnectCommand; event Action<Site>? ConnectRequested; }`; `SiteEditorViewModel { Name, Host, Port, Protocol, User, Password, PrivateKeyPath, Folder, MaxConnections; bool IsValid; ConnectionProfile ToProfile(string? existingPin, ConnectionProfile? before); }` — pin kept only if Host, Port and Protocol are unchanged.

- [ ] Tests: `Edit_keeps_pin_unless_endpoint_changes`; AddPs5 pre-fills port 2121 / Ftp / anonymous / MaxConnections 1 / Name "PS5"; invalid (empty host, port 0 or >65535) → IsValid false; delete asks confirm; password goes to secret store (JSON lacks it).
- [ ] RED → implement → GREEN → commit `feat(app): sites view models with PS5 preset`.

### Task 10: Views — Browse, Server, Sites, Settings pages + dialogs

**Files:** all `Views/*.axaml`, `Services/DialogService.cs`, `AvaloniaUiDispatcher.cs`, `AvaloniaTicker.cs`, `AppServices.cs`, `SettingsViewModel.cs`.

Layout (spec §5.5): NavigationView left; **Browse** = top quick-connect bar (Sites dropdown, host, port, protocol combo, user, password, Connect/Disconnect) · two `FilePaneView`s side by side (path breadcrumb box, Up, Refresh, New folder; DataGrid Name/Size/Modified; double-click opens; Delete/F2/F5 keys) · ⇆ Upload/Download buttons between panes · bottom `QueueView` (DataGrid rows with progress bar, speed, ETA, pause/resume/cancel) with summary line. Drag-drop: local→remote uploads, remote→local downloads, files dropped from Windows Explorer onto the remote pane upload. **Server** = big Start/Stop toggle with status dot, address list with copy buttons, fingerprint, users list, sessions list with Kick, activity log, settings expander. **Sites** = grouped list cards with Connect/Edit/Delete, "+ Site", "+ PS5". **Settings** = theme (Dark/Light), parallelism (1–4), default conflict (Ask/Overwrite/Skip/Rename), about. Dialogs via FluentAvalonia `ContentDialog`.

- [ ] Headless tests: each page renders with its view model (find key controls by `Name`: `QuickConnectHost`, `LocalPane`, `RemotePane`, `QueueGrid`, `ServerToggle`, `SitesList`); Browse page drag-drop handler calls `UploadPathsAsync` (invoke handler directly with fake data object); keyboard F5 refreshes focused pane.
- [ ] RED → implement → GREEN → manual look (`dotnet run`), screenshot to `docs/screenshots/` → commit `feat(app): pages, dialogs and drag-drop`.

### Task 11: Composition, persistence wiring, publish, docs

- [ ] Wire `AppServices` (real paths, DpapiSecretStore, stores, view models), save LastLocalPath / site last paths on exit, server autostart setting.
- [ ] Test `AppServices_builds_from_temp_paths` (headless: full MainWindow with real services over a temp AppPaths, no exceptions, server not running).
- [ ] `dotnet publish src/Ferry.Desktop -c Release -r win-x64 --self-contained -p:PublishSingleFile=true` → `Ferry.exe`; app icon; README: run/publish, Tailscale subnet-router recipe (phone outside → PS5 2121 via 4090), manual test checklist (laptop ↔ 4090 LAN, FTPS outside via Tailscale, PS5 2121 with MaxConnections 1, 10 GB file pause/resume, Wi-Fi drop).
- [ ] Write `AUDIT.md` for Gemini/DeepSeek: architecture map, threat model, where the rulings and deferred minors are, how to run tests.
- [ ] Full test suites green, Release 0 warnings → commit `feat(desktop): composition, publish and docs`.

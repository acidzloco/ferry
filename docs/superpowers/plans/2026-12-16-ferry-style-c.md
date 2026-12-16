# Ferry Style C UI Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Re-skin Ferry to the approved Style C "Featured card" look, add the Overview page, site kinds and the viewer's "host locked" state, and fix the two remote-screen UI bugs, without removing any behaviour.

**Architecture:** Design tokens live in one resource dictionary with dark and light variants; views use only token keys and named style classes. New view models (Overview, breadcrumbs) are plain MVVM and tested headless. The `Paused` protocol message is opt-in via `Hello.Features`, so the wire stays compatible both ways with v0.5.x.

**Tech Stack:** .NET 10, Avalonia 12.2.2, FluentAvaloniaUI 3.1.0, CommunityToolkit.Mvvm 8.4.2, xunit 2.9.3 (Screen/Core), xunit.v3 + Avalonia.Headless.XUnit (App).

**Spec:** `docs/mockups/chosen-style-c.md` (including its 2026-12-16 addendum); mock `docs/mockups/overview-c-featured.html`.

## Global Constraints

- Delete nothing existing: Browse keeps drag-drop (between panes and from Explorer), F5, F2, Del, conflict dialog, queue, the "Always on" card, settings. Every existing test stays (moved only if a view is rebuilt, never dropped).
- No hard-coded colour hex in `src/Ferry.App/Views/**/*.axaml` except `Themes/Tokens.axaml`; Light theme maps every token.
- No live screen thumbnails; no fake online states ("Saved · not connected" unless Browse is connected to that site).
- Play = launch an installed app only (Moonlight for PC; chiaki-ng, else PS Remote Play, for PS5); hidden with "not installed" tooltip otherwise. Never bundle or download.
- AI helpers card: explanation + "Turn on in Settings" only. No server, no tools.
- Screen protocol `Version` stays 1. `Paused` goes only to viewers whose `Hello.Features` contains `"paused"`.
- Site `Kind`: old sites.json → PC; `+ PS5` preset → PS5; View screen hidden for PS5 and Phone; never guessed from name/port.
- Minimum window 900×560: no clipped breadcrumb, no truncated button label.
- Screenshots: off-screen only (FERRY_SCREENSHOTS), demo path neutral (no username, no `C:\ai`).
- `dotnet build -c Release` 0 warnings; all tests green; version 0.6.0 when done.
- Secrets never in code/JSON/logs; test servers on loopback; never capture the real desktop.

## Review Focus

1. Long names (site name 60 chars, path 40 segments deep) at 900×560 — expect ellipsis/scroll, never overlap or clipped buttons. Test in Task 6 (breadcrumb overflow) and Task 5 (device card name).
2. Light theme — every page readable; test in Task 1 scans views for hex and resolves every token in both variants.
3. sites.json from v0.5.x (no Kind, no ScreenPort) — loads as PC, keeps pins. Test in Task 2.
4. Mixed versions — v0.5 viewer ↔ new host, new viewer ↔ v0.5 host. Tests in Task 3.
5. Overview with zero sites and with the server stopped — no empty grid, honest states. Test in Task 4.

---

### Task 1: Design tokens and base styles

**Files:**
- Create: `src/Ferry.App/Themes/Tokens.axaml` (ResourceDictionary with `ThemeDictionaries` Dark/Light), `src/Ferry.App/Themes/Styles.axaml`
- Modify: `src/Ferry.App/App.axaml` (merge both; accent `#5fe3c0`)
- Test: `tests/Ferry.App.Tests/ThemeTests.cs`

**Interfaces:**
- Produces brush keys: `Ferry.Bg`, `Ferry.Sidebar`, `Ferry.Card`, `Ferry.CardRaised`, `Ferry.Line`, `Ferry.LineInner`, `Ferry.Ink`, `Ferry.Ink2`, `Ferry.Muted`, `Ferry.Mint`, `Ferry.MintHover`, `Ferry.OnMint`, `Ferry.Amber`, `Ferry.Violet`, `Ferry.Red`, `Ferry.Offline`, `Ferry.RowHover`, `Ferry.RowSelected`; font keys `Ferry.UiFont`, `Ferry.MonoFont`.
- Produces style classes: `Border.card`, `Border.glyph`, `Button.primary`, `Button.ghost`, `Button.small`, `Button.danger`, `TextBlock.title` (30), `TextBlock.hero` (42), `TextBlock.cardTitle` (16.5), `TextBlock.meta` (12.5 muted), `TextBlock.mono`, `Border.pill`.

- [ ] **Step 1: Write the failing tests** — `Every_token_resolves_in_dark_and_light` (for each key above, `Application.Current.TryGetResource(key, ThemeVariant.Dark/Light, out _)` is true and the two Light/Dark `Ferry.Bg` differ); `Views_use_tokens_not_hex` (regex `#[0-9A-Fa-f]{6,8}\b` over every `src/Ferry.App/Views/**/*.axaml`; offenders listed in the failure message).
- [ ] **Step 2: Run** `dotnet test tests/Ferry.App.Tests --filter ThemeTests` — Expected: FAIL (keys missing; ScreenViewerWindow/Banner hex found).
- [ ] **Step 3: Implement** tokens with the doc's values (dark) and a light set (bg `#f6f8fa`, card `#ffffff`, line `#d8dee4`, ink `#0f1720`, ink-2 `#334155`, muted `#5b6775`, mint `#0f9f7f`, on-mint `#ffffff`, amber `#b7791f`, violet `#6d5bd0`, red `#d1242f`); styles per the doc's shape rules (radius 16/11/9, buttons 40/34 tall, glyph 38×38). Replace hex in existing views with token keys.
- [ ] **Step 4: Run** the two tests and the whole App suite — Expected: PASS.
- [ ] **Step 5: Commit** `feat(ui): Style C design tokens and base styles`.

### Task 2: Site kind

**Files:**
- Modify: `src/Ferry.Core/Sites/Site.cs`, `src/Ferry.Core/Sites/SiteStore.cs` (Save takes kind), `src/Ferry.App/ViewModels/SiteEditorViewModel.cs`, `src/Ferry.App/Views/Dialogs/SiteEditorView.axaml`, `src/Ferry.App/ViewModels/SitesViewModel.cs`
- Test: `tests/Ferry.Core.Tests/SiteStoreTests.cs`, `tests/Ferry.App.Tests/SitesViewModelTests.cs`

**Interfaces:**
- Produces: `public enum SiteKind { PC, PS5, Phone, Other }` (Ferry.Core.Sites); `Site.Kind { get; init; } = SiteKind.PC`; `SiteEditorViewModel.Kind`, `SiteEditorViewModel.Kinds`; `SiteRowViewModel.CanViewScreen` false when Kind is PS5 or Phone; `static bool SiteKinds.HasScreen(SiteKind)`.

- [ ] **Step 1: Failing tests** — Core: `Old_sites_without_kind_load_as_pc` (raw v0.5 JSON without `Kind`), `Kind_round_trips`. App: `Ps5_preset_sets_kind_ps5`, `View_screen_hidden_for_ps5_and_phone` (rows of each kind; PC/Other true), `Editor_saves_the_chosen_kind`.
- [ ] **Step 2: Run** Core + App filters — Expected: FAIL (no `Kind`).
- [ ] **Step 3: Implement**; enum serialized as string (`JsonStringEnumConverter` on the property) so files stay readable.
- [ ] **Step 4: Run** Core + App suites — Expected: PASS.
- [ ] **Step 5: Commit** `feat(sites): device kind (PC/PS5/Phone/Other)`.

### Task 3: Paused message, opt-in

**Files:**
- Modify: `src/Ferry.Screen/Protocol/ScreenMessage.cs` (`Hello.Features`, `Paused`, `MessageType.Paused`), `src/Ferry.Screen/Protocol/ScreenCodec.cs`, `src/Ferry.Screen/Host/ScreenServer.cs` (send on pause/back), `src/Ferry.Screen/Viewer/ScreenClient.cs` (send feature; surface event), `src/Ferry.Screen/Viewer/IScreenConnection.cs`, `src/Ferry.App/ViewModels/ScreenViewerViewModel.cs`
- Test: `tests/Ferry.Screen.Tests/ScreenCodecTests.cs`, `ScreenServerTests.cs`, `ScreenClientTests.cs`, `tests/Ferry.App.Tests/ScreenViewerViewModelTests.cs`

**Interfaces:**
- Produces: `Hello(int Version, string DeviceName, byte[] DevicePublicKey) { string[]? Features { get; init; } }`; `public sealed record Paused(bool On) : ScreenMessage`; `ScreenProtocol.FeaturePaused = "paused"`; `IScreenConnection.PausedChanged` (`event Action<bool>?`); `ScreenViewerViewModel.IsHostPaused` and StatusText `"Host screen locked — waiting…"` while paused.

- [ ] **Step 1: Failing tests** —
  - Codec: `Hello_without_features_still_reads` (v0.5 header bytes), `Paused_round_trips`.
  - Server: `A_viewer_that_knows_paused_is_told_when_the_picture_stops_and_comes_back` (RawViewer with Features ⇒ `Paused(true)` then `Paused(false)` then frames); `A_viewer_without_the_feature_never_gets_paused` (RawViewer without Features: unavailable 300 ms, available again ⇒ next message is a Frame, never Paused).
  - Client: `ScreenClient_sends_the_paused_feature`, `ScreenClient_streams_from_a_host_that_never_sends_paused` (existing host behaviour with the feature ignored — a host option `SendPaused=false` stands in for a v0.5 host).
  - App: `Viewer_shows_host_locked_while_paused_and_clears_after`.
- [ ] **Step 2: Run** Screen + App filters — Expected: FAIL.
- [ ] **Step 3: Implement**; host sends `Paused(true)` when the pause is logged (after the first frame) and `Paused(false)` when the picture is back; nothing else changes on the wire. `ScreenServerOptions.SendPaused` (default true) exists only to model an old host in tests.
- [ ] **Step 4: Run** Screen + App suites — Expected: PASS.
- [ ] **Step 5: Commit** `feat(screen): tell new viewers when the host screen is locked`.

### Task 4: Overview view model and app launcher

**Files:**
- Create: `src/Ferry.App/ViewModels/OverviewViewModel.cs`, `src/Ferry.App/Services/IAppLauncher.cs`, `src/Ferry.App/Services/AppLauncher.cs` (Windows: App Paths registry + known install folders), `src/Ferry.App/Services/MachineInfo.cs`
- Modify: `src/Ferry.App/ViewModels/MainViewModel.cs` (page "overview" first and default; 6 pages), `src/Ferry.App/AppServices.cs`
- Test: `tests/Ferry.App.Tests/OverviewViewModelTests.cs`, `MainWindowTests.cs`

**Interfaces:**
- Consumes: `SitesViewModel.Sites`, `BrowseViewModel.ConnectSiteAsync(Site)`, `BrowseViewModel.Connection.SiteId/IsConnected`, `ServerViewModel.IsRunning/ActualPort`, `RemoteScreenViewModel.IsListening/IsSharing/SessionDevice`, `SitesViewModel` view-screen action, `SiteKind`.
- Produces: `OverviewViewModel(MainViewModel main, IAppLauncher launcher, MachineInfo machine)`; `ThisPc` (`Name`, `Description`, `Address`, `ServerText`, `ScreenText`); `Devices` (`ObservableCollection<DeviceCardViewModel>`: `Name`, `Kind`, `Subtitle`, `Address` mono, `StatusText`, `IsOnline`, `CanFiles`, `CanViewScreen`, `CanPlay`, `PlayTooltip`); commands `FilesCommand(DeviceCardViewModel)`, `ViewScreenCommand`, `PlayCommand`, `OpenScreenPageCommand`, `AddDeviceCommand`, `OpenSettingsCommand`; `IAppLauncher { string? Find(LaunchApp app); void Launch(string path, string? args); }`, `enum LaunchApp { Moonlight, ChiakiNg, PsRemotePlay }`; `MachineInfo(string Name, string Os, string? Gpu, string? TailscaleIp, string? LanIp)` (Gpu from a delegate set by Ferry.Desktop; null on headless).

- [ ] **Step 1: Failing tests** — `This_pc_uses_the_real_machine_name_and_server_state`, `Each_saved_site_is_a_device_card_with_its_kind`, `Status_is_saved_not_connected_unless_browse_is_connected_to_it`, `Files_opens_browse_connected_to_that_site` (SelectedPage = browse; ConnectSiteAsync called), `View_screen_hidden_for_ps5_and_phone`, `Play_disabled_with_tooltip_when_the_app_is_missing`, `Play_launches_moonlight_for_a_pc` (fake launcher records path), `No_sites_shows_an_add_prompt_not_an_empty_grid`, `Server_stopped_says_so`, `Overview_is_the_first_and_default_page` (MainWindowTests: 6 pages in order overview, browse, server, screen, sites, settings).
- [ ] **Step 2: Run** — Expected: FAIL.
- [ ] **Step 3: Implement**; Tailscale IP = first local IPv4 in 100.64.0.0/10, LAN IP = first private IPv4 on an Up interface; Moonlight search: App Paths `Moonlight.exe`, `%ProgramFiles%\Moonlight Game Streaming\Moonlight.exe`; chiaki-ng: App Paths `chiaki.exe`, `%LocalAppData%\Programs\chiaki-ng\chiaki.exe`; PS Remote Play: `%ProgramFiles(x86)%\Sony\PS Remote Play\RemotePlay.exe`.
- [ ] **Step 4: Run** App suite — Expected: PASS.
- [ ] **Step 5: Commit** `feat(ui): Overview view model, device cards, app launcher`.

### Task 5: Shell and Overview page

**Files:**
- Create: `src/Ferry.App/Views/OverviewPage.axaml(.cs)`, `src/Ferry.App/Views/Sidebar` content inside `MainWindow.axaml`
- Modify: `src/Ferry.App/Views/MainWindow.axaml(.cs)` (brand, nav styling, bottom status lines + version), `MainViewModel` (status line properties)
- Test: `tests/Ferry.App.Tests/PagesTests.cs`, `MainWindowTests.cs`

**Interfaces:**
- Consumes: Task 1 tokens/classes, Task 4 view models.
- Produces: `MainViewModel.StatusNetwork` ("Tailscale 100.x.y.z" / "LAN 192.168.x.y" / "Offline"), `MainViewModel.StatusServer` ("Server on · 2121" / "Server off"), `MainViewModel.VersionText`.

- [ ] **Step 1: Failing tests** — headless `Overview_renders_featured_card_and_devices` (texts present: machine name, "Your devices", device names), `Overview_fits_900x560` (window 900×560: every Button's text not trimmed — `DesiredSize.Width <= Bounds.Width` for its TextBlock — and no control's bounds exceed the page's), `Long_device_name_ellipsizes` (60-char name), `Sidebar_shows_server_and_network_status_and_version`.
- [ ] **Step 2: Run** — Expected: FAIL.
- [ ] **Step 3: Implement** layout per the doc (2-column grid that drops to one column below 1100 px wide; dashed AI-helpers strip; Add device ghost button).
- [ ] **Step 4: Run** App suite — Expected: PASS.
- [ ] **Step 5: Commit** `feat(ui): Style C shell and Overview page`.

### Task 6: Browse restyle (two panes kept)

**Files:**
- Create: `src/Ferry.App/ViewModels/BreadcrumbViewModel.cs`
- Modify: `src/Ferry.App/ViewModels/FilePaneViewModel.cs` (`Breadcrumbs`, `GoToCommand`), `src/Ferry.App/Views/BrowsePage.axaml`, `FilePaneView.axaml(.cs)`, `QueueView.axaml`
- Test: `tests/Ferry.App.Tests/BreadcrumbTests.cs`, existing `BrowseViewModelTests`, `LocalPaneTests`, `RemotePaneTests`, `QueueViewModelTests` unchanged

**Interfaces:**
- Produces: `record Breadcrumb(string Label, string Path)`; `FilePaneViewModel.Breadcrumbs` (`ObservableCollection<Breadcrumb>`, rebuilt on `Path` change); `GoToCommand(Breadcrumb)` → `NavigateAsync(b.Path)`; per-row quick action = the existing transfer command for that pane (Local: "Send", Remote: "Get"; folders: "Open").

- [ ] **Step 1: Failing tests** — `Windows_path_splits_into_drive_and_folders` (`C:\Users\x\Downloads` → `C:`, `Users`, `x`, `Downloads` with cumulative paths), `Unix_remote_path_starts_at_root` (`/data/games` → `/`, `data`, `games`), `Root_alone_is_one_crumb`, `Clicking_a_crumb_navigates_there`, `Deep_path_fits_900x560` (40 segments: crumb bar scrolls horizontally, last crumb visible), `Drag_between_panes_still_queues_a_transfer` (existing test kept green, not rewritten).
- [ ] **Step 2: Run** — Expected: FAIL (no Breadcrumbs).
- [ ] **Step 3: Implement**; rows 11/20 padding, column header NAME/SIZE/MODIFIED (11 px uppercase muted), file glyph colours via Kind of entry (folder amber, `.pkg` violet), selected row 3 px mint bar; queue: one 6 px mint progress bar with `% · MB/s` + Pause/Cancel, collapsed "No transfers" bar when empty.
- [ ] **Step 4: Run** App suite — Expected: PASS (all old Browse tests unchanged).
- [ ] **Step 5: Commit** `feat(ui): Style C Browse (breadcrumbs, rows, transfer bar)`.

### Task 7: Server, Sites, Settings, Remote screen, viewer, sharing notice

**Files:**
- Modify: `ServerPage.axaml`, `SitesPage.axaml`, `SettingsPage.axaml`, `RemoteScreenPage.axaml`, `ScreenViewerWindow.axaml`, `SharingBannerWindow.axaml(.cs)`, `Dialogs/*.axaml`
- Create: `src/Ferry.App/Views/BannerPlacement.cs`
- Test: `tests/Ferry.App.Tests/BannerPlacementTests.cs`, `PagesTests.cs`

**Interfaces:**
- Produces: `static PixelPoint BannerPlacement.BottomRight(PixelRect workingArea, double scaling, Size clientSize, int marginDip = 16)`.

- [ ] **Step 1: Failing tests** — `Bottom_right_at_100_percent`, `Bottom_right_at_150_percent_on_4k` (working area 3840×2112 at (0,0), scaling 1.5, client 360×64 dip ⇒ (3840−540−24, 2112−96−24)), `Bottom_right_on_a_monitor_left_of_primary` (negative X area), `Viewer_status_text_is_fully_visible_at_min_width` (480×320: status TextBlock's left edge ≥ its container's padding, first characters not clipped), `Remote_screen_page_fits_900x560`.
- [ ] **Step 2: Run** — Expected: FAIL.
- [ ] **Step 3: Implement**; banner `WindowStartupLocation=Manual`, placement applied after the first layout pass (`SizeChanged` once real size is known, and on `ScalingChanged`), on the primary screen's working area; pages restyled with cards/classes (Add user = primary, Remove = danger text); viewer: Style C header bar with left padding 14, paused overlay "Host screen locked — waiting…" over the frozen picture.
- [ ] **Step 4: Run** App suite — Expected: PASS.
- [ ] **Step 5: Commit** `feat(ui): Style C for Server, Sites, Settings, Remote screen and viewer; notice placement fix`.

### Task 8: Screenshots, README, v0.6.0

**Files:**
- Modify: `tests/Ferry.App.Tests/ScreenshotTests.cs`, `README.md`, `docs/screenshots/*.png`, `src/Ferry.Desktop/Ferry.Desktop.csproj` (0.6.0), `docs/mockups/chosen-style-c.md` (tick the acceptance list)

- [ ] **Step 1: Failing test** — `Screenshot_demo_path_is_neutral` (the demo folder the screenshot test uses contains neither `Environment.UserName` nor `\ai\`): demo under `<system drive>\FerryDemo`, deleted after; skipped with a message if it can't be created.
- [ ] **Step 2: Run** — Expected: FAIL (TempDir path contains the user name).
- [ ] **Step 3: Implement**; render all 6 pages plus a light-theme Overview; update README screenshots and the UI section; version 0.6.0.
- [ ] **Step 4: Run** full suite, `dotnet build -c Release` (0 warnings), `FERRY_SCREENSHOTS=docs/screenshots dotnet test --filter ScreenshotTests`; inspect every PNG for paths/user names.
- [ ] **Step 5: Commit** `docs: Style C screenshots; version 0.6.0`.

Then: final whole-branch review (fresh reviewer, most capable model), one fix pass, owner's live check (banner at 150%, viewer paused overlay on a real Win+L), merge + tag v0.6.0 on the owner's go.

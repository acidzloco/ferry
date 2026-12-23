# Malaysia Map Overview + Drag & Drop Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** PC Overview and Android Home become a live map of Malaysia (devices = ports, transfers = ferries), and files dropped on a device are sent there.

**Architecture:** `MapScene`/`MapLayout` are pure data and maths; `FerryMapControl` draws a scene with a cached land bitmap; `MapViewModel` builds scenes on the UI tick from the queues, server sessions and `DevicePresence`. `DeviceSender` keeps one `ConnectionViewModel` per device, so trust prompts, conflict questions and the PS5 lease are the ones Browse already uses. All of it lives in `Ferry.App`; `Ferry.Mobile` reuses it.

**Tech Stack:** .NET 10, Avalonia 12.2.2, CommunityToolkit.Mvvm 8.4.2, FluentAvaloniaUI 3.1.0 (desktop), xUnit + Avalonia.Headless.XUnit, FakeTimeProvider. No new package.

**Spec:** `docs/superpowers/specs/2026-12-23-malaysia-map-overview-design.md`

## Global Constraints

- Branch `feat/malaysia-map`; local commits only. No merge, tag or push without the owner's word. Version **0.14.0**.
- Map space **1060 × 620**. PC scales *cover*, phone *fit width*.
- Position = transferred ÷ total. Unknown size: mid-route, no percentage. Queued/paused/needs decision: no ferry.
- At most **3** ferries per route, then "+N more". 13th device on: list only.
- Presence: every **30 s**, only while the page is shown; connect limit **2 s**; two misses = offline; PS5 and public addresses never probed.
- Last-seen pictures: at most **480 px**, memory only, never on disk.
- Own picture: PNG/JPG/WebP, at most **40 MB** and **100 megapixels**, saved as PNG at most **2560 px**.
- Frames: **30**/s PC, **20**/s phone while a ferry moves; none when idle, hidden, minimised or in the background.
- Ferry never opens, installs or runs a received file.
- Colours only through `Ferry.Map.*` in `Tokens.axaml` (dark + light). UI text is English. 0 warnings; all four test projects green.
- Nothing personal in the repo: sample names only (FERRY-PC, Rig 4090, Phone, PS5).

## Review Focus

1. **Site host is a name, not an IP** (`rig.local`, a DDNS name): resolve first, probe only if every address is LAN/Tailscale. Task 3.
2. **A device is deleted or edited while its transfer runs or its drop is connecting:** ferry and port go, no exception, the site is not re-created. Tasks 4 and 6.
3. **A dropped folder with subfolders, or an empty folder:** the whole tree arrives under `Ferry`; empty folder is created. Task 6.
4. **A second drop while the first is still connecting:** both arrive, one connection. Task 6.
5. **`/Ferry` cannot be made** (read-only user, SFTP server whose `/` is not writable): one message naming the folder and the site setting; nothing queued. Task 6.

## Files

| New | Responsibility |
|---|---|
| `src/Ferry.App/Map/MapScene.cs`, `MapLayout.cs` | records; ports, routes, scaling, labels |
| `src/Ferry.App/Map/MalaysiaMap.cs` + `Assets/malaysia-map.json` | loads the coastline |
| `src/Ferry.App/Map/FerryMapControl.cs` | drawing |
| `src/Ferry.App/Services/DevicePresence.cs`, `DeviceSender.cs`, `LastScreens.cs`, `OverviewMapStore.cs` | as named |
| `src/Ferry.App/ViewModels/MapViewModel.cs` | scene from live state |
| `src/Ferry.App/Views/DeviceTile.axaml` | one device in the bottom row / list |
| `src/Ferry.Mobile/Views/HomeView.axaml`, `MapFullView.axaml`, `SendToView.axaml`, `ViewModels/HomeViewModel.cs` | phone |

Main edits: `OverviewViewModel`, `OverviewPage.axaml`, `QueueViewModel`, `AppServices`, `MobileComposition`, `ShellViewModel`, `MainView.axaml`, `Site`, `SiteStore`, `SiteEditorViewModel`, `Tokens.axaml`, `MainActivity`.

Every task ends with: run the named test project, expect all green and 0 warnings, then `git commit` with the message given.

---

### Task 1: Map data and layout

**Files:** Create `Map/MapScene.cs`, `Map/MapLayout.cs`, `Map/MalaysiaMap.cs`, `Assets/malaysia-map.json`; modify `tools/make_malaysia_map.py` (arguments: source, output; header naming Natural Earth and its URL), `THIRD_PARTY_NOTICES.md`. Test: `tests/Ferry.App.Tests/MapLayoutTests.cs`.

**Produces:**
```csharp
public readonly record struct MapPoint(double X, double Y);
public enum DeviceLook { Pc, Phone, Ps5, Other }
public sealed record MapPort(Guid Id, string Name, string Place, MapPoint At, DeviceLook Look, bool IsOnline, bool IsThisDevice, bool IsGold);
public sealed record MapFerry(Guid Id, Guid From, Guid To, double? Progress, string Label);
public sealed record MapMore(Guid From, Guid To, int Count);
public sealed record MapScene(IReadOnlyList<MapPort> Ports, IReadOnlyList<MapFerry> Ferries, IReadOnlyList<MapMore> More) { public static MapScene Empty { get; } }
public sealed record PortSlot(string Place, MapPoint At, bool IsGold = false);
public readonly record struct MapView(double Scale, double OffsetX, double OffsetY); // screen = map * Scale + Offset
public static class MapLayout {
  public const double Width = 1060, Height = 620; public const int MaxPerRoute = 3;
  public static IReadOnlyList<PortSlot> Slots { get; }  // 12, spec order
  public static IReadOnlyDictionary<Guid,int> Assign(IReadOnlyList<Guid> sites, IReadOnlyDictionary<Guid,int> saved, bool phone);
  public static MapPoint At(MapPoint from, MapPoint to, double t);
  public static MapView Cover(double w, double h); public static MapView FitWidth(double w, double h);
  public static (IReadOnlyList<MapFerry> Shown, IReadOnlyList<MapMore> More) Limit(IReadOnlyList<MapFerry> all);
}
public static class MalaysiaMap { public static (string Malaysia, string Neighbours) Paths { get; } }
```
`Guid.Empty` is this device. Slot coordinates come from longitude/latitude with the script's projection: `X = 36 + (lon − 99.4) · 49.5`, `Y = 130 + (7.5 − lat) · 49.5`. The route is a quadratic Bézier whose control point is the midpoint moved 18 % of the route length toward (560, 330), the open sea.

- [ ] Write tests: `Slots.Count == 12`, first is Kuantan, second is Labuan and the only gold one; `Assign` gives this device 0 (PC) or 1 (phone), keeps a saved slot when another site is deleted, skips taken slots, leaves the 13th device out; `At(a,b,0) == a`, `At(a,b,1) == b`, `At(a,b,.5) == At(b,a,.5)` within 0.01; `Cover(2120,620)` has scale 2 and is centred; `FitWidth(530,900)` has scale 0.5; `Limit` with 5 on one route gives 3 + `Count 2`, and the opposite direction is its own route; both `MalaysiaMap.Paths` parse with `Geometry.Parse` and are not empty.
- [ ] Run `dotnet test tests/Ferry.App.Tests --filter FullyQualifiedName~MapLayoutTests`; expect a build error.
- [ ] Generate the asset, implement, run again; expect green.
- [ ] Commit `feat(map): Malaysia map data, ports and routes`.

### Task 2: `FerryMapControl`

**Files:** Create `Map/FerryMapControl.cs`; modify `Tokens.axaml` (`Ferry.Map.Sea1`, `Sea2`, `Land`, `LandEdge`, `Neighbour`, `Route`, `Ferry`, `Port`, `PortOff`, `Gold`, `Text`; dark and light). Test: `FerryMapControlTests.cs`.

**Consumes:** Task 1. **Produces:** `public sealed class FerryMapControl : Control` with styled properties `Scene` (MapScene), `Backdrop` (Bitmap?), `FitWidthMode` (bool), `Animate` (bool, default true), `FrameRate` (int, default 30), `ShowNames` (bool, default true); `internal int LandBuilds`, `internal int FramesRequested`; `public MapView View { get; }`; `event Action? ViewChanged`.

- [ ] Write headless tests: 100 renders at one size give `LandBuilds == 1`; a resize or theme change adds one; an empty scene, `Animate = false`, `IsVisible = false` or a minimised window leaves `FramesRequested` unchanged; a moving ferry requests frames; a ferry taken away at 100 % shows one arrival ring; rendering a scene whose ferry names an unknown port does not throw; dark and light renders differ.
- [ ] Run; expect failure. Implement: land into a `RenderTargetBitmap` keyed by (pixel size, theme, backdrop); a `DispatcherTimer` at `1000 / FrameRate` ms that exists only while needed. Between ticks the ferry eases toward the reported position and never passes it.
- [ ] Look at a dark and a light PNG beside `docs/mockups/overview-malaysia-map.html`; fix what differs. Commit `feat(map): draw the live map`.

### Task 3: `DevicePresence`

**Files:** Create `Services/DevicePresence.cs`. Test: `DevicePresenceTests.cs`.

**Produces:**
```csharp
public enum Presence { Saved, Connected, Offline }
public sealed class DevicePresence(Func<IReadOnlyList<Site>> sites, Func<Guid, bool> inUse, Func<Guid, bool?> pushOnline,
    Func<IReadOnlyList<DiscoveredHost>> found, TimeProvider time,
    Func<string, int, CancellationToken, Task<bool>>? probe = null,
    Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null) : IDisposable
{ public Presence Of(Guid site); public bool IsActive { get; set; } public event Action? Changed; internal Task CheckNowAsync(); }
```
Order: `inUse` → Connected. PS5 → `pushOnline` (true Connected, false Offline, null Saved). Discovery address match → Connected. LAN/Tailscale → probe. Anything else → Saved. Sites are checked in parallel.

- [ ] Write tests: each rule; probe count is 0 for a PS5 and for 8.8.8.8; a name resolving to one LAN and one public address is not probed; one miss keeps Connected, two give Offline, a hit returns Connected; `IsActive = false` stops the 30 s timer, `true` checks at once; a site deleted during a check is dropped quietly; `Changed` is raised only on a real change; the default probe against a real `LocalServer`, 10 times, leaves the login throttle's tracked addresses at 0 and a later login works.
- [ ] Run, implement, run. Commit `feat(app): know which devices are reachable`.

### Task 4: `MapViewModel`

**Files:** Create `ViewModels/MapViewModel.cs`. Modify `QueueViewModel` (expose sources). Test: `MapViewModelTests.cs`.

**Consumes:** Tasks 1 and 3. **Produces:**
```csharp
// QueueViewModel
public IReadOnlyList<(Guid? Site, TransferItem Item)> LiveItems();   // Browse, Push, AI and (Task 6) device sends
// MapViewModel
public MapScene Scene { get; }  public double BytesPerSecond { get; }  public string Headline { get; }  // "173 MB/s" or "Calm"
public string SubLine { get; }  // "3 ferries in transit" / "1 ferry in transit" / "Nothing in transit"
public DeviceActivity ActivityOf(Guid site); // record(int Running, int Waiting, int Failed, double BytesPerSecond, double? Progress, string Text)
```
- [ ] Write tests: one ferry per running item for each source; upload goes from this device, download toward it; 25 of 100 bytes = 0.25; `TotalBytes` 0 gives `Progress == null`; queued, paused and needs-decision give no ferry but count in `Waiting`; failed counts in `Failed`; a server session with a transfer whose IP matches a site gives an unknown-size ferry labelled *receiving* or *sending*, and none when it does not match; a Quick Connect transfer (no site) gives speed but no ferry; deleting a site mid-transfer removes port and ferry without an exception; no work reads `Calm`.
- [ ] Run, implement, run. Commit `feat(map): turn live transfers into ferries`.

### Task 5: PC Overview page

**Files:** Modify `OverviewViewModel.cs`, `OverviewPage.axaml(.cs)`, `AppServices.cs`, `Site.cs` (`SiteKinds.HasScreen` also true for Phone: phones can share their screen since 0.13.0). Create `Views/DeviceTile.axaml`. Test: `OverviewViewModelTests`, `OverviewPageTests`, `ScreenshotTests`.

**Consumes:** Tasks 1–4. **Produces:** `OverviewViewModel.Map`, `.Connected`, `.NotConnected` (collections of `DeviceCardViewModel`), `.ShowNotConnected`; `DeviceCardViewModel.Presence`, `.Activity`, `.OpenCommand` (screen if it has one, else files). `IsOnline` becomes `Presence == Connected`.

- [ ] Update the existing Overview tests to the new layout first, keeping one assertion per old function: Files, View screen, Play + chooser, RustDesk, Push toggle, staging folder, Rescan now, Push anyway, AI strip + Stop, Add device, Remote screen, Share.
- [ ] Add tests: a connected device sits in `Connected`, others in `NotConnected` behind "2 not connected"; a device's `OpenCommand` opens the viewer for a PC and files for a PS5; leaving the page sets `DevicePresence.IsActive = false`; at 900 × 560 and at page width < 820 the small-map layout shows and nothing is clipped; every port can be reached with Tab and has an accessible name.
- [ ] Run, implement (ports are `Button`s in a `Canvas` placed by `FerryMapControl.View`), run. View the dark, light and 900 × 560 PNGs.
- [ ] Commit `feat(app): Overview is a live map of Malaysia`.

### Task 6: `DeviceSender` and PC drag & drop

**Files:** Create `Services/DeviceSender.cs`. Modify `Site.cs` (`string DropFolder = "/Ferry"`), `SiteStore.cs` (`UpdateDropFolder(Guid, string)`; `Save` keeps it), `SiteEditorViewModel` + its view (*Dropped files go to*; hidden for a PS5; must start with `/`), `QueueViewModel` (`AttachSender`, conflict pop-up covers its queues), `OverviewPage.axaml.cs`, `AppServices.cs` (create; pause and close on shutdown). Test: `DeviceSenderTests.cs`.

**Produces:**
```csharp
public sealed record SendResult(bool Ok, string? Message, int Files);
public sealed class DeviceSender : IAsyncDisposable {
  public DeviceSender(SiteStore sites, Func<ConnectionViewModel> newConnection, PushHub? push, Func<Guid, Presence> presence, IFileSystem? local = null);
  public Task<SendResult> SendAsync(Guid site, IReadOnlyList<string> paths, CancellationToken ct);
  public IReadOnlyList<(Site Site, TransferQueue Queue)> Queues { get; }  public event Action? QueuesChanged; }
```
Messages (exact): Phone unreachable: `{name} is not receiving files. On the phone: Settings → Share from this phone → Start.` PC/Other unreachable: `{name} is not answering. Start its Ferry server and try again.` Folder refused: `{name} would not let Ferry make {folder}. Change "Dropped files go to" in the site's settings.` PS5 with Push: files are copied to a `.ferrypart` name in the staging folder and renamed when whole, so Push never picks up half a file; an existing staging file asks first.

- [ ] Write tests against `LocalServer`: a file lands in `/Ferry` with the same bytes; the folder is made once; Browse's connection, path and queue stay untouched; a tree and an empty folder arrive; two drops at once share one connection and both arrive; an existing name asks through `FakeDialogs` and Skip leaves the old bytes; each message above, with nothing queued; a read-only user gives the folder message; site deleted while connecting gives `Ok == false`; PS5 without Push uses the lease and never opens a second connection; PS5 offline with Push accepts; `.ps1`, `.bat`, `.exe` and `.apk` are only stored and `FakeLauncher.Launched` stays empty.
- [ ] Page tests: drag over a port or tile sets `Send 3 files to Phone`; a drop calls `SendAsync` once; a drop on the sea does nothing.
- [ ] Run, implement, run. Commit `feat(app): drop files on a device to send them`.

### Task 7: `LastScreens`

**Files:** Create `Services/LastScreens.cs`. Modify `ScreenViewerViewModel` (hand over the last frame on close), `AppServices`, `MobileComposition`, `DeviceTile`, `OverviewPage`. Test: `LastScreensTests.cs`.

**Produces:** `public sealed class LastScreens(TimeProvider time) { void Put(Guid site, DecodedFrame frame); (Bitmap Picture, DateTimeOffset At)? Get(Guid site); void Remove(Guid site); event Action<Guid>? Changed; static string Age(TimeSpan t); }`; `ScreenViewerTarget` gains `Guid? SiteId`.

- [ ] Write tests: 1920 × 1080 is stored 480 × 270 and 1080 × 1920 is stored 270 × 480; a small frame is not enlarged; closing a viewer stores one picture, closing before any frame stores none; site delete removes it; the app folder has no new file afterwards; `Age` gives `just now`, `12 min ago`, `3 h ago`; the map shows at most 4, newest first.
- [ ] Run, implement, run. Commit `feat(app): last-seen screens on the Overview, in memory only`.

### Task 8: `OverviewMapStore` and Edit map

**Files:** Create `Services/OverviewMapStore.cs`. Modify `IDialogService` (`Task<string?> PickPictureAsync(string title)`, both implementations and the fake), `OverviewViewModel`, `OverviewPage`. Test: `OverviewMapStoreTests.cs`, `OverviewPageTests`.

**Produces:** `OverviewMapStore(AppPaths paths)` with `Slots`, `UseOwnPicture`, `Animate`, `Bitmap? Picture`, `MapPoint? PortAt(Guid)`, `void MovePort(Guid, MapPoint)` (0–1, clamped), `void ResetPorts()`, `Task<string?> SetPictureAsync(Stream)` (null = OK, else the message), `void UseMalaysia()`, `Save()`.

- [ ] Write tests: round trip; Malaysia and own-picture ports are separate; a damaged `overview.json` becomes `overview.json.bad` and gives defaults; a JPG with EXIF GPS is saved with no `Exif` bytes; 4000 px becomes 2560; over 40 MB, over 100 megapixels (read from the header, before decoding) and random bytes each give a message and keep the current map; deleting the original changes nothing.
- [ ] Page tests: Edit map shows Done and Cancel; arrow keys move the focused port; Cancel restores; drop-to-send is off while editing.
- [ ] Run, implement, run. Commit `feat(app): own map picture and movable ports`.

### Task 9: Android Home

**Files:** Create `HomeViewModel.cs`, `HomeView.axaml`, `MapFullView.axaml`. Modify `ShellViewModel.cs` (`MobileTab { Home, Files, Queue, Settings }`), `MainView.axaml` (tab icons), `MobileComposition.cs`, `FilesView.axaml` (drawn icons instead of `▸` and `·`). Test: `tests/Ferry.Mobile.Tests/HomeTests.cs`; existing Sites tests move to Home.

**Produces:** `HomeViewModel` with `Map`, `Connected`, `NotConnected`, `Found`, `IsMapOpen`, `OpenMapCommand`, `CloseMapCommand`.

- [ ] Write tests at 412 × 915: Home is the first tab; the map takes 40 % ± 2; add/edit/delete, Play, RustDesk and Found-on-network still work; rows are ≥ 64 px high; a row tap opens Files and its Screen button the viewer; Back order is full map → any tab to Home → leave; going to the background stops frames and presence checks.
- [ ] Run, implement (`FitWidthMode`, `FrameRate = 20`), run. View the PNGs. Commit `feat(mobile): Home with the live map`.

### Task 10: Phone sending: drag inside Ferry, and Share → Ferry

**Files:** Create `SendToView.axaml`, `Services/SharedFiles.cs` (`record SharedFile(string Name, long? Size, Func<Stream> Open)`, exposed as a read-only `IFileSystem` under `share:`). Modify `FilesView.axaml(.cs)`, `ShellViewModel`, `MobileComposition`, `MainActivity.cs`. Test: `SendToTests.cs`, `ManifestTests.cs`.

- [ ] Write tests: a long press then move shows the device strip and a drop sends the selected files, while a long press without a move still starts selection; an incoming share opens *Send to* with the device list and a pick sends all files; sharing with no devices saved says `Add a device first`; a permission already gone gives `Android no longer lets Ferry read {name}. Share it again.`; a shared name such as `../../x` or `a/b` is reduced to its last part; only `content:` streams are taken, and `file:` is refused so another app cannot make Ferry send its own private files; the manifest test pins `SEND` and `SEND_MULTIPLE` with no new permission.
- [ ] Run, implement (Avalonia pointer capture; no system drag), run; build the APK with `dotnet build src/Ferry.Android`. Commit `feat(mobile): send files by drag or from Share`.

### Task 11: Release preparation

**Files:** `README.md`, `docs/USER_GUIDE*` if present, roadmap, `CHANGELOG*` if present, `Directory.Build.props` (0.14.0), screenshots.

- [ ] Correct the lines saying the phone only views: control works both ways. Describe the map, dropping, Share → Ferry, the `Ferry` folder, *never runs received files*, and what *connected* means.
- [ ] `AUDIT.md`, deferred list: remove the Pause→Resume item (fixed in 51161fa) and the SFTP resume-size item (`UploadOnceAsync` asks the server for the size before every resume).
- [ ] Render new screenshots with sample data and look at each one.
- [ ] Run `dotnet test Ferry.sln -c Release`, then build PC and APK. Expect 0 warnings and all green.
- [ ] Review the whole branch diff against the spec; fix what is found. Commit `docs: v0.14.0`.
- [ ] Give the owner the hand test: PC ↔ phone ↔ PS5 with real files, Share from Gallery, and 10 minutes on Home with a transfer running.

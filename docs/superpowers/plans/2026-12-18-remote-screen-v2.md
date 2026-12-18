# Remote screen v2 — implementation plan

Spec: `docs/superpowers/specs/2026-12-18-remote-screen-v2-design.md`. Ledger:
`docs/superpowers/plans/2026-12-18-remote-screen-v2-ledger.md` (status per task, deviations, deferred minors).

Rules for every task: tests first (RED), then the smallest code to pass (GREEN), then tidy (REFACTOR). Neutral demo
values only (192.168.1.20, "Trading PC", "Laptop"). No key codes / positions in logs. `ScreenProtocol.Version` stays 1.
After each task: the touched test project green; at the end the full suite green and `dotnet build -c Release` with
0 warnings (warnings are errors).

## Tasks

1. **Protocol** (`Ferry.Screen/Protocol`): `FeatureMonitors`, `FeatureControl`; `MonitorEntry`; messages `MonitorList`,
   `SelectMonitor`, `ControlState`, `Pointer` (+ `PointerAction`, `MouseButton`), `Key`, `ReleaseAll`; codec mapping.
   Tests: round-trip each; header-only (payload refused); accept-set refuses them.
2. **InputRouter** (`Ferry.Screen/Host`): `IInputInjector`, `IHostInputGuard`; router with allowed/paused gate,
   validation + clamping, 64-event queue with move coalescing, 60 Hz move pacing, held tracker + `ReleaseAll`,
   500 ms host-mouse priority, Ctrl+Alt+Del filter, flood signal. Pure: `Offer(msg, now)` / `Pump(now)`.
3. **Viewer helpers** (`Ferry.Screen/Viewer`): `ViewportMap` (letterbox → 0..65535 or null; clamped variant for
   drags) and `ViewerInput` (16 ms move coalescing, flush order, backlog 64 → drop + pending `ReleaseAll`).
4. **Server — monitor picker**: options + ctor `monitors`; `MonitorList` after first config / switch / policy change;
   `SelectMonitor` gating, validation, debounce, fallback; `SetViewerMayChooseMonitor`; logging.
5. **Server — control**: ctor `inputFactory`, `guard`; `ActiveCanControl`, `ControlActive`, `SetControl`; input pump
   task; stops on toggle/hotkey/pause/end/flood with `ControlState(false, reason)` + release; logging.
6. **Client**: `ScreenClient(wantMonitors, wantControl)` features; `MonitorsChanged`, `ControlChanged` events;
   `SelectMonitorAsync`, `SendInputAsync`; `IScreenConnection` defaults. Tests against a real `ScreenServer`.
7. **Windows**: `Input/PointerMath` (tested), `SendInputInjector`, `HostInputGuard` (hotkey + `WH_MOUSE_LL`, smoke
   test start/stop), monitor entries from `DxgiDuplicationSet.ListMonitors()`.
8. **App host side**: `ScreenSettings.ViewerMayChooseMonitor`; `RemoteScreenViewModel` (setting, control toggle,
   Stop control, texts); Remote screen page + banner; `App`/`AppServices`/`Program` wiring. Tests.
9. **App viewer side**: `KeyMap` (Avalonia → VK/extended), `ScreenViewerViewModel` (monitors, control, input API,
   focus loss), `ScreenViewerWindow` (picker, chip, pointer/keyboard handlers). Tests (VM + headless window).
10. **Mobile**: phone announces `monitors` only; picker on the phone viewer. Test.
11. **Docs**: USER-GUIDE, README (picker + per-session control, no "always allow" for input), AUDIT (rules + new
    accepted risk), roadmap status, owner checklist (below).
12. **Finish**: full suite + Release 0 warnings, independent review, fixes test-first, ledger, local commits (no push).

## Owner checklist — real two-PC setup (host = Trading PC, viewer = Laptop)

| # | Do | Expect |
|---|---|---|
| 1 | Host: Remote screen on, share **All monitors**, tick **Viewer may choose monitor**. Laptop: View screen | Picker in the viewer header |
| 2 | Laptop: pick **Monitor 2** | Only monitor 2 shows within ~1 s; host log `monitor switch → Monitor 2 …` |
| 3 | Host: untick the setting (or pick Monitor 1 on the host) | Picker disappears on the laptop; picture follows the host |
| 4 | View-only: move the mouse on the host | The host cursor (with its shape: I-beam over text) moves in the laptop's picture |
| 5 | Laptop: try to click/type before control is allowed | Nothing happens on the host |
| 6 | Host: **Allow control for this session** | Banner: "Laptop is controlling your mouse and keyboard — Ctrl+Alt+F12 stops"; laptop chip "Control on" |
| 7 | Laptop: open Notepad on the host, type a line with arrows/Home/End/Delete | Text and navigation correct (arrows don't type numbers) |
| 8 | Laptop: hold **Ctrl**, close the viewer (or pull the network) | On the host, Ctrl is not stuck (type a letter in Notepad: plain letter) |
| 9 | Reconnect from the laptop | Control is **off** again (new session) |
| 10 | Allow control, then press **Ctrl+Alt+F12** on the host | Control stops at once; laptop shows "The host stopped control" |
| 11 | Allow control, move the host's own mouse while the laptop moves it | Host hand wins for ~½ s, no tug-of-war |
| 12 | Allow control, laptop presses Win+L on the host... or lock the host | Session pauses, control stops; after unlock it must be allowed again |
| 13 | Old Ferry 0.11 viewer → new host, and new viewer → old 0.11 host | Both connect and stream; no picker / control UI appears |
| 14 | Phone (Android) viewer on the new host with the setting on | Picker works on the phone; no control option anywhere |
| 15 | Click in the black bars of the viewer (window wider than the picture) | Nothing is clicked on the host |
| 16 | Allow control, laptop presses **Win+L**; unlock the host, then type in Notepad on the host itself | Win key is not stuck (letters type normally, no Start menu shortcuts) — a key-up sent to the secure desktop can be lost |
| 17 | Allow control, laptop drags a window, host presses **Ctrl+Alt+F12** mid-drag | Drag ends; the host's own cursor does not jump |
| 18 | Allow control, switch monitors from the laptop a few times | Control stays on (no "screen locked" message on a switch) |

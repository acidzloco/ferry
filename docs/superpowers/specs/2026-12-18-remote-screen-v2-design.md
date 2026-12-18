# Remote screen v2 — design (viewer-side monitor picker + per-session input control)

Status: design for the v0.12 backlog item 2 (`2026-12-16-ferry-roadmap.md`). Built on the v1 brief
(`docs/proposals/2026-12-16-remote-screen-brief.md`, its security rules still hold) and the agreed ideas doc
(`docs/proposals/2026-12-18-remote-screen-v2-ideas.md`, sections A, B, C + "Open questions — answered").
Where this spec departs from the ideas doc it says so and why (§9).

## 1. Goals / non-goals

Goals
- A viewer can pick which host monitor it watches, **only if the host lets it** (one boolean, host's own scope is the
  upper bound).
- A viewer can control the host's mouse and keyboard, **only after the host turns it on for that session** (one
  toggle, off at the start of every session, never remembered, never "always allow").
- Old hosts and old viewers keep working unchanged (feature flags; `ScreenProtocol.Version` stays 1).
- Android viewer: picker yes (useful on a phone), control **no** (it never announces `"control"`).

Non-goals (v2.0): clipboard, file drop over the screen channel, Unicode/IME text injection, touch control on Android,
Ctrl+Alt+Del / UAC / sign-in screen control (needs a service — same limitation as v1), separate mouse-only /
keyboard-only toggles, multiple controllers.

## 2. Protocol additions (all additive)

Feature strings in the viewer's `Hello.Features`:
- `ScreenProtocol.FeatureMonitors = "monitors"` — the viewer understands `MonitorList` and may send `SelectMonitor`.
- `ScreenProtocol.FeatureControl = "control"` — the viewer understands `ControlState` and may send `Pointer`, `Key`,
  `ReleaseAll`.

The host never announces anything: a viewer learns that a host supports a feature when the host sends the first
message of it (`MonitorList` / `ControlState`). An old host never sends them, so the viewer shows no picker and no
control UI. An old viewer never announces them, so the host never sends them and never accepts the viewer's new types
(the reader's accept-set refuses them before reading their length — protocol error, connection closed).

New message types (appended to `MessageType`, existing numbers unchanged):

| # | Type | Direction | Fields | Notes |
|---|---|---|---|---|
| 14 | `MonitorList` | host → viewer | `Monitors: MonitorEntry[]`, `Selected: int` (−1 = all), `CanChoose: bool` | sent after the first `VideoConfig`, after every switch, and when the host changes the policy/scope. ≤ 16 entries, names ≤ 64 chars (host clips) |
| 15 | `SelectMonitor` | viewer → host | `Index: int` (−1 = all) | validated by the host; refused → host answers with the current `MonitorList` |
| 16 | `ControlState` | host → viewer | `Allowed: bool`, `Reason: string?` | on allow / stop / any reset. Merges the ideas doc's `ControlState` + `ControlRevoked` (§9) |
| 17 | `Pointer` | viewer → host | `Action` (Move, Down, Up, Wheel, HWheel), `X`, `Y` (0..65535), `Button` (Left, Right, Middle, X1, X2), `Delta` | coords normalised to the picture being shown |
| 18 | `Key` | viewer → host | `Vk`, `Scan`, `Down`, `Extended` | Windows virtual-key; `Scan` 0 = host derives it (`MapVirtualKey`) |
| 19 | `ReleaseAll` | viewer → host | — | host lifts every key/button it is holding for this viewer |

`MonitorEntry(Index, Name, Width, Height, Primary)` — `Index` is the host's capture index (same order as
`ScreenScope.MonitorIndex`). All new messages are header-only (no payload), go through `ScreenMessage`/`ScreenCodec`
and the same 64 KB header limit.

## 3. Monitor picker

Host setting: **"Viewer may choose monitor"** (`ScreenSettings.ViewerMayChooseMonitor`, saved, default off). Shown
under the monitor choice on the Remote screen page; enabled only when the host shares **All monitors**.

`CanChoose = ViewerMayChooseMonitor && host scope == All monitors && the viewer announced "monitors"`.

Effective scope of a session = host scope, unless `CanChoose` and the viewer picked one (`ViewerChoice`), then that.
- Host turns the setting off, or picks a single monitor → `ViewerChoice` is dropped, capture follows the host, a new
  `MonitorList { CanChoose = false }` hides the viewer's picker.
- `SelectMonitor` accepted only when `CanChoose`, index is −1 or a monitor that exists now, and ≥ 500 ms after the
  last accepted one (debounce). Anything else → current `MonitorList` back (the viewer UI snaps back), nothing logged
  beyond a short "monitor choice refused".
- Accepted → the existing switch path (`PendingScope`: restart capture, `VideoConfig`, keyframe, timing reset, sound
  untouched), then `MonitorList` with the new `Selected`. Log: `monitor switch → Monitor 2 (1920×1080)`.
- The chosen monitor can't be captured (unplugged before/while switching) → fall back to the host scope, send
  `MonitorList`, log it; the viewer shows "Monitor 2 is not available — showing all monitors". Mid-stream loss uses the
  existing pause/timeout rules (v1).

Viewer: a dropdown in the header ("All monitors", "Monitor 1 — 1920×1080 (main)", …), visible only while the last
`MonitorList` said `CanChoose`; at most one `SelectMonitor` per 500 ms (latest choice wins).

## 4. Input control

### Host

- Toggle **"Allow control for this session"** on the Remote screen page, enabled only while a viewer that announced
  `"control"` is streaming (and this PC can inject input — Windows). Default off every session; not saved; turning it
  on never survives the session. No checkbox in the approval dialog (one toggle — decided).
- While on: the always-on-top banner says **"<device> is controlling your mouse and keyboard — Ctrl+Alt+F12 stops"**
  with a **Stop control** button (Stop sharing stays). Tray tooltip says the same.
- Stops (each sends `ControlState(false, reason)`, lifts held input, logs `control stopped (<reason>)`, never re-arms):
  host toggles off / Stop control / **Ctrl+Alt+F12** (global hotkey, works while the viewer moves the pointer) /
  host screen paused (lock, UAC, sign-in) / session ends (Bye, disconnect, Stop sharing, revoke, mode off) /
  input flood (§4.3).
- Log only `control started by <device> (<ip>)` and `control stopped (<reason>)` — never key codes or positions.
- AI helpers / MCP: nothing new; the gateway has no screen or input tools (AUDIT rule, unchanged).

### Platform pieces (Windows, `Ferry.Screen.Windows/Input`)

- `SendInputInjector : IInputInjector` — `SendInput` with `MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK` always
  (plain ABSOLUTE maps to the primary monitor only). Target rect = the shared monitor's desktop rect, or the bounding
  box of all monitors (= what the picture shows). Mapping (pure, tested):
  `vx = rect.X + x·(rect.W−1)/65535`, then `ax = (vx − SM_XVIRTUALSCREEN)·65535 / (SM_CXVIRTUALSCREEN−1)` (same for y).
  Keys: `KEYEVENTF_EXTENDEDKEY` when `Extended`; `Scan` 0 → `MapVirtualKeyW(vk, MAPVK_VK_TO_VSC)`.
- `HostInputGuard : IHostInputGuard` — one thread with a message loop, only while control is on:
  `RegisterHotKey(Ctrl+Alt+F12, MOD_NOREPEAT)` → `StopRequested`; `WH_MOUSE_LL` → `LocalMouse` for events without
  `LLMHF_INJECTED`/`LLMHF_LOWER_IL_INJECTED` (the host user's own hand). If the hotkey can't be registered (another
  app owns it) the host logs it and the banner/page buttons still stop control.

### 4.3 Router (`Ferry.Screen/Host/InputRouter`, platform-neutral, fully unit-tested)

- Drops everything while not allowed or paused (a few events in flight after a stop are normal: dropped silently).
- Validates: `X`,`Y` clamped to 0..65535; `Button` and `Action` must be defined enum values; wheel `Delta` clamped to
  ±1200; `Vk` 1..254 else dropped; `Scan` ≤ 0xFFFF.
- Queue ≤ 64 events; consecutive `Move`s coalesce (latest wins). Overflow = flood → control stops ("too much input").
- Moves applied at most every 16 ms (~60 Hz); clicks/keys go straight through, in order, after the move before them.
- **Held tracker**: keys (vk + extended — left and right Ctrl are separate) and buttons that are down. A button-up never
  moves the pointer. `ReleaseAll` (viewer message, stop, pause,
  disconnect, monitor switch) clears the queue and injects key-up / button-up for each held one.
- **Host mouse priority**: for 500 ms after the host user's own mouse moved, viewer `Move`, `Down` and wheel events
  are dropped (`Up` of a held button still goes through, so nothing sticks). Keys are not affected.
- **Ctrl+Alt+Del**: a `Delete` down while Ctrl and Alt are held is dropped (Windows ignores injected SAS anyway; this
  keeps it explicit and tested). Win+L is allowed — the host locks, the session pauses, control stops.

### Viewer (`ScreenViewerViewModel` + window; `Ferry.Screen/Viewer/ViewerInput`)

- Shown only after `ControlState(true)`: header chip "Control on — move into the picture" / "Controlling".
- **Viewport-mapped, no pointer lock**: only events inside the letterboxed picture are sent (`ViewportMap`, pure,
  tested; black bars send nothing). Leaving the picture → no more events, normal local cursor. A press inside the
  picture captures the pointer until release, so drags past the edge clamp to the picture edge.
- Keys are sent while the window is active and the pointer is over the picture (or a button is held); handled keys are
  marked `Handled` so header buttons don't react. Avalonia `Key` → Windows VK + extended via a fixed table (tested).
  OS-reserved combos (Win key, Alt+Tab, Ctrl+Alt+Del) stay with the viewer PC — documented.
- **Focus loss / pointer leaves while keys held** → `ReleaseAll` (not a revoke). `ControlState(false)` → stop sending,
  show the reason.
- `ViewerInput`: moves coalesced to one per 16 ms; other events flush the pending move first. Outgoing backlog ≤ 64;
  if full, events are dropped and a `ReleaseAll` is sent as soon as there's room (no stuck keys).
- The host cursor is already drawn into every frame by the v1 capture (`CursorBlender`), so the viewer sees the real
  host cursor and its shape, also while view-only. The local cursor stays visible (§9).

## 5. Host API changes

- `ScreenServerOptions`: `ViewerMayChooseMonitor` (live), `SendMonitors` / `SendControl` (true; false only to model an
  older host in tests).
- `ScreenServer` ctor: optional `monitors: Func<IReadOnlyList<MonitorEntry>>`, `inputFactory: Func<IInputInjector>`,
  `guard: IHostInputGuard`. New members: `SetViewerMayChooseMonitor(bool)`, `ActiveCanControl`, `ControlActive`,
  `SetControl(bool)`; `ActiveChanged` also fires on control changes.
- `IScreenConnection`: events `MonitorsChanged`, `ControlChanged`; methods `SelectMonitorAsync`, `SendInputAsync`
  (pointer/key/release-all). Default interface implementations keep older fakes compiling.
- `ScreenClient(..., wantMonitors, wantControl)` — desktop: both; Android: monitors only.

## 6. Security review (against AUDIT "Rules for later features")

- Per session only, never always: control state lives in the session object; a new session starts with it off; the
  setting isn't in `settings.json`. Tested.
- Visible banner + hotkey: banner text and Stop control while on; Ctrl+Alt+F12 global hotkey; Stop sharing also ends it.
- Off unless the host turns it on for that session: router drops all input until `SetControl(true)` on that session.
- Input only after login + approval + streaming: the new types are accepted only in the streaming read loop of a
  viewer that announced `"control"`; never during Waiting/Auth (handshake readers accept only their own types).
- Secure desktop: paused → control stops, router drops. Elevated windows: Windows UIPI blocks a normal-integrity
  Ferry from injecting into them — documented limitation, not worked around.
- Accepted risk (new, AUDIT): while control is on, the viewer acts as the host user (it can use any app, Ferry's own
  pages included). That is what "allow control" means; it ends with the session and needs the host's click again.
- Flood: ≤ 64 queued events, coalesced moves, 60 Hz pacing; flood stops control.
- Privacy: no key codes, positions or monitor pixels in logs.

## 7. Tests (written first)

Screen.Tests: codec round-trip for the 6 messages + refusal of new viewer types without the feature; picker over the
wire (old viewer gets no MonitorList and is closed if it sends SelectMonitor; CanChoose gating; out-of-range / too fast
→ current list; switch → VideoConfig then MonitorList; host turns setting off / picks one monitor → follows host;
start failure → fallback); control over the wire (no ControlState to old viewer; input before allow dropped; allow →
injected; stop → ControlState(false) + key-ups; disconnect with Ctrl held → key-up; pause → stop; new session starts
off; flood → stop); `InputRouter` unit tests (clamp, coalesce, 60 Hz, held tracker, priority grace, Ctrl+Alt+Del,
enum validation); `ViewerInput` (coalescing, ordering, backlog → ReleaseAll); `ViewportMap`; Windows pointer math;
client events/feature list; guard start/stop smoke.
App.Tests: host VM (setting saved + gating, control toggle only with capable session, resets per session, banner text,
Stop control); viewer VM (picker visibility/selection, control chip, focus loss → ReleaseAll, ControlState(false));
Avalonia key table; headless window: picker + control chip visible, pointer in black bars sends nothing.
Mobile.Tests: the phone's Hello announces `monitors` but not `control`.

## 8. Manual (owner, two PCs) — see the checklist in the plan

## 9. Departures from the ideas doc / open questions

1. **Cursor message (C1) not added.** The v1 capture already reads DXGI `PointerPosition` + `GetFramePointerShape`
   and draws the real cursor (shape included) into every frame (`DesktopDuplicationCapture` + `CursorBlender`). A
   separate `Cursor` message would draw it twice. Open question: a separate message could make the cursor move
   smoother than the frame rate — only worth it if the owner sees lag on the real setup.
2. **`ControlRevoked` merged into `ControlState(false, reason)`** — one message, same information.
3. **Pause revokes control** (rather than suspending): after an unlock the host must allow again. Safer; matches
   "never re-arms automatically".
4. **Local cursor stays visible** while controlling (two cursors: yours now, the host's in the picture a moment later).
   Hiding it feels laggy on Wi-Fi. Open question for the owner after real use.
5. **Viewer sends `Scan` = 0**; the host derives it from the VK with the host's layout (ideas: "VK codes only, host's
   layout"). The field stays in the protocol for a later layout-independent mode.
6. **Picker policy has one boolean** (decided) — the ideas doc's three-way choice is not built.
7. Open: approval-dialog checkbox "also allow control" — not built (one toggle on the page, decided). Could come later
   if the owner finds going to the page slow.
8. **Viewer `ReleaseAll` is queued in order** (not applied the moment it arrives): a click sent just before it is still
   delivered, then everything held is lifted. Only when the queue is full is it applied at once. Found while testing.
9. **Keys go to the host only while the pointer is over the picture (or a button is held)** — the spec's rule, kept
   strictly: typing with the pointer over the header stays on the viewer PC. If the owner finds this surprising after
   real use, "while the window is active" is a one-line change (open question).
10. **The viewer's picker sends at most one `SelectMonitor` per 500 ms itself** (first now, latest after the wait), so
    quick clicking never hits the host's limit.

# Remote screen v2 — ideas for the design (monitor picker + input control)

Status: idea list from DeepSeek for the v0.12 backlog item 2 (see
`docs/superpowers/specs/2026-12-16-ferry-roadmap.md`). Not a plan yet — for review and to
combine with anything Gemini adds. Grounded in the current protocol
(`src/Ferry.Screen/Protocol/ScreenMessage.cs`, Version 1, feature flags via `Hello.Features`,
host `ScreenScope(int? MonitorIndex)`).

Rules that stay: own code only (no RustDesk/chiaki code), viewer never gets input without the
host turning it on for that session, nothing secret logged, AI helpers never get input.

---

## A. Viewer-side monitor picker

### Protocol (all additive, feature-flagged; no version bump)

- Viewer `Hello.Features` gains `"monitors"` (and `"control"` later) — a host that doesn't see it
  keeps today's behaviour and never sends the new messages, so old viewers never get a type
  they can't parse (same trick as `FeaturePaused`/`FeatureAudio`).
- Host → viewer after `VideoConfig` (only to viewers with the feature, and only when the host
  policy allows): `MonitorList { monitors: [{ index, name, width, height, primary }], selected }`.
  Name example: `"\\.\DISPLAY1 — 1920×1080 (primary)"`; index = the same 0-based order the host
  uses for capture (EnumDisplayMonitors order), so it equals the host's `MonitorIndex`.
- Viewer → host: `SelectMonitor { index }` (`-1` = all monitors when the host policy is
  "all monitors"). Host validates: in range, still attached; then switches capture and sends a
  fresh `VideoConfig` + keyframe (same path as the existing monitor switch).
- Host → viewer on refusal or the monitor disappearing mid-session: `MonitorChanged { index,
  reason }` (or simply a new `MonitorList` with the real state) so the viewer UI doesn't lie.

### Host policy

- New choice on the host Remote Screen page next to the existing scope: **who may choose the
  monitor**: `Only me (host)` (today's behaviour) / `Viewer may choose (all monitors only)`
  / `Viewer may choose (any monitor)`. Default `Only me`.
- The host's own single-monitor choice stays a hard limit: if host picked one monitor, the
  viewer gets no picker.
- Multi-monitor capture with different DPI/scaling: keep sending real pixel dimensions in
  `MonitorList` so the viewer can scale its window; the wire `VideoConfig` still describes the
  current stream only.

### Behaviour / edge cases

- Picker lives in the viewer window header: a dropdown (disabled while not connected) + a hint
  "host lets you choose". Hidden when the host doesn't advertise.
- Debounce: at most one `SelectMonitor` per ~500 ms; host ignores (or answers with current
  `MonitorList`) anything faster — stops capture thrash.
- Monitor unplugged while viewed → host falls back (host's default scope), sends `MonitorList`
  again + keyframe; viewer shows a toast "Monitor 2 disconnected — switched to …".
- Switching monitor must preserve the audio stream (no AudioState bounce) and reset timing like
  the existing switch path (jitter buffer/keyframe gate).
- Log only `monitor switch → index (name)`; no frame data.
- Tests: codec round-trip for the new messages; host refuses out-of-range index; old viewer
  (no feature) receives no MonitorList and can't select; old host (no feature) → viewer hides
  the picker; policy gate (host "Only me" rejects SelectMonitor).

---

## B. Input control (mouse + keyboard)

### Protocol

- Feature `"control"` in the viewer's `Hello.Features`; host only offers control to such viewers.
- Host → viewer: `ControlState { allowed: bool }` (sent when the host turns it on/off for the
  session, and on any reset). Default off.
- Viewer → host (only while allowed): a small, coalescible event set:
  - `Pointer { kind: move | down | up | wheel | hwheel, x, y, button, delta }`
    — `x,y` normalised 0..65535 inside the *currently shared* monitor (or the whole virtual
    desktop when sharing all monitors, with the host mapping to the real virtual-screen rect).
  - `Key { vk, scan, down }` — virtual-key + scan code; host replays with `SendInput`.
- Host → viewer: `ControlRevoked { reason }` when the host stops it, the screen locks/pauses,
  or the host user hits the stop hotkey; viewer releases capture and goes back to view-only.
- Hard caps: pointer coalescing at ~60 Hz (latest position wins, never queue), at most 64
  queued key events, message size limits as today.

### Host UX / safety

- Off by default every session — no "always allow" for input (AUDIT rule). Turn-on lives on the
  Remote Screen page ("Allow control for this session") and/or a second checkbox in the approval
  dialog ("Allow this device to control mouse & keyboard") — per session only.
- Visible banner on the host while allowed: `<device> is controlling your mouse and keyboard —
  press Ctrl+Alt+F12 (or click Stop control) to stop`. Hotkey works even when the viewer holds
  the pointer; stopping it sends `ControlRevoked` and never re-arms automatically.
- While the host screen is `Paused` (locked / UAC / sign-in), the host drops all input events
  and sends ControlRevoked/Paused — input never reaches a secure desktop.
- Block dangerous keys: no Ctrl+Alt+Del, no Secure Attention sequences; Win+L will lock the
  host → session pauses (that's fine, just don't crash); filter Alt+Tab? No — desktop control
  should allow ordinary keys, keep it simple: VK codes only, no Unicode injection needed for v1
  (keyboard layout mismatch is the host's layout — note it in the docs).
- Input only accepted after the viewer is authenticated and the session is Streaming; never
  during Waiting/Auth.
- Viewer side: "click to control" — clicking the viewer grabs the pointer (captured), Esc or
  losing focus releases it; overlay text "Controlling — Esc releases". Hide the local cursor
  and draw a proxy cursor at the last sent position (DXGI duplication has no cursor; keep it
  simple: the viewer draws its own arrow at the normalised position).
- Log: `control started by <device>/<ip>` and `control stopped (<why>)` only — never key codes.
- AI helpers / MCP: no control tools (roadmap rule), nothing in the MCP gateway.

### Tests worth writing first

- Round-trip of the new messages; HostInputRouter: drops events when `allowed == false`,
  when paused, when session not streaming; clamps coordinates; coalesces pointer moves.
- Key filter: Ctrl+Alt+Del never generated; check the mapping table for a handful of keys.
- Feature negotiation: viewer without `"control"` → host never sends ControlState and ignores
  any pointer/key frame (protocol error → close); host without the feature → viewer has no
  control UI.
- Viewer "Esc releases" state machine; `ControlRevoked` clears capture and disables input.
- UI/VM tests for the picker and the control toggle; old-protocol compatibility test.

### Open questions — answered (owner + Gemini review, 2026-12-18)

- **Monitor picker policy**: one boolean "Viewer may choose monitor" on top of the host's existing
  `ScreenScope` (host's scope is the upper bound). Host on All monitors → viewer may pick any monitor
  or All; host on one monitor → the picker is hidden on the viewer.
- **Coordinates**: normalised 0..65535. Windows note: `SendInput` + `MOUSEEVENTF_ABSOLUTE` alone maps
  to the primary monitor only; when sharing monitor 2 or All monitors the host must map to the
  virtual-desktop rect (`SM_XVIRTUALSCREEN`/`SM_CXVIRTUALSCREEN` …) and set `MOUSEEVENTF_VIRTUALDESK`,
  or convert to the target monitor's virtual coordinates.
- **Input toggles**: one toggle ("Allow control for this session") for v2.0 — mouse + keyboard together.
- **Viewer focus loss**: release the pointer capture only, do not revoke — but always send
  `ReleaseAll` (host releases every held key/button; see C3).

---

## C. Add-ons from Gemini review (agreed)

1. **Real host cursor, even view-only.** DXGI Desktop Duplication exposes `PointerPosition` in
   `DXGI_OUTDUPL_FRAME_INFO` and `GetFramePointerShape` / `PointerShapeBufferSize`. Send a light
   `Cursor { visible, x, y, shapeId }` message (normalised, only when changed) so the viewer sees
   where the host's own cursor is (and its shape: I-beam, hand, resize) — including while control is
   off. Keep the shape payload small (small PNG/bitmap, capped; resend only on change).
2. **Viewport-mapped mouse, no FPS-style pointer lock.** Map movement only inside the video area,
   accounting for letterboxing/aspect-ratio (clicks in black bars must not send wrong coordinates).
   Leaving the video area (to the header / monitor picker) returns to a normal local cursor — no Esc
   needed.
3. **Held-key tracker on the host (no stuck Ctrl/Shift/click).** Host keeps the set of `vk` and
   mouse buttons that are down; whenever `ReleaseAll`, `ControlRevoked`, `Paused`, focus loss or a
   disconnect happens, it synthesises `KEYEVENTF_KEYUP` / mouse-up for everything still held.
4. **`KEYEVENTF_EXTENDEDKEY` flag in `Key`.** Arrow keys, Home/End/PgUp/PgDn, Insert/Delete, right
   Ctrl/Alt and numpad Enter need the extended flag in `SendInput` — add `extended` to
   `Key { vk, scan, down, extended }` so navigation keys don't turn into numpad digits on the host.
5. **Host physical-mouse priority (~500 ms grace).** If the host user moves the local mouse while a
   viewer controls, pause viewer pointer injection for ~500 ms so the two cursors don't fight.
   Detection options to decide in the plan: low-level mouse hook (`WH_MOUSE_LL`) or polling
   `GetCursorPos` against the last injected position.
6. **Android viewer stays view-only for v2.0**: `Ferry.Mobile` does not advertise `"control"` in
   `Hello.Features` (desktop-centric capture/Esc UI would break on touch); tap-to-click / virtual
   touchpad can come later.

Extra proposal messages from C3/C4: `ReleaseAll` (viewer → host) and the `extended` field on `Key`.

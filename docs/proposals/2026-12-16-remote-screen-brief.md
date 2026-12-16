# Remote Screen — v1 design brief (proposal, for Claude to turn into a plan)

Status: proposal only, no code. Reviewer: DeepSeek. Owner asked for built-in screen
sharing in Ferry itself (no RustDesk window, no RustDesk code). This brief fixes the
v1 scope and the security rules so the implementation plan can be written against it.

## Scope

v1 = **view-only** remote screen: a Ferry Windows viewer (laptop) watches the 4090's
desktop over the trusted network. v2 = mouse/keyboard control. Android viewer comes
after v1 works (Phase 4 order, unless the owner asks to pull it forward).

Out of scope for v1/v2: audio, file transfer over the screen channel (Ferry already
does files), clipboard sync, multi-monitor switching UI, UAC/login screen (needs a
background service like RustDesk installs — later), phone-as-host.

Not gaming: [Play] stays Moonlight/chiaki. Target: 15-20 fps at 1080p long edge,
< 200 ms glass-to-glass on LAN, ~2-4 Mbit/s adaptive.

## Licence rule

Own code only. No RustDesk / moonlight-common-c / chiaki code (AGPL/GPL). Permitted:
Windows OS APIs — Windows.Graphics.Capture (or DXGI Desktop Duplication) for capture,
Media Foundation H.264 encoder/decoder MFTs, System.Net.Sockets, existing
CertificateProvider / pinning. If a third-party MIT wrapper is wanted (e.g. Vortice),
name it in the plan first; do not add dependencies silently.

## Components (new project `src/Ferry.Screen`, net10.0-windows, no Avalonia deps)

- `ScreenProtocol`: length-prefixed messages, UTF-8 JSON header + binary payload.
  Types: Hello(version, deviceName), Auth{method, proof}, AuthResult, AllowRequest
  (host→dialog), AllowDecision, VideoConfig{codec,width,height,fps,maxBitrate},
  Frame{ptsMs, key:bool, data}, RequestKeyframe, Bye. Hard limits enforced before any
  allocation: max frame 8 MB, max message 64 KB, version mismatch → reject.
- `ScreenServer`: listens on TCP port 2122 (configurable), TLS via the existing server
  certificate (TLS 1.2/1.3). Accepts a connection only when `NetworkTrust.Classify` is
  Local / Tailscale / HomeLan — Untrusted refused before TLS, same rule as FTP. One
  session at a time. State machine: Connected → Authed → AwaitingHost → Streaming.
- `IScreenCapture` (Windows impl: Windows.Graphics.Capture; DXGI fallback if WGC is
  blocked) and `IEncoder` (Media Foundation H.264; hardware MFT preferred, software MFT
  fallback; IDR every 2 s and on RequestKeyframe).
- `ScreenClient`: connects, TLS with the site's pinned fingerprint (reuse TOFU pinning
  and FingerprintMismatchException semantics from FtpRemote), auth, receives frames.
- `IDecoder` (Media Foundation H.264 decoder) + viewer window in `Ferry.App`.

## Auth / pairing (v1) — sharing is authorised by the host user

The host decides who may see its screen. Being on the trusted network is necessary but
never sufficient: nothing is captured until the host user approves.

1. TLS with the same certificate as the FTP server; client pins the fingerprint already
   saved for that site; mismatch = refuse (never auto-trust).
2. Client authenticates with either (a) the Ferry server user password, or (b) a
   6-digit one-time share code shown on the host's Remote Screen page (valid 5 min,
   single use) for a guest who has no password.
3. Host approval dialog: "Allow <device name> (<IP>) to view your screen?" with three
   answers: **Allow once**, **Always allow this device**, **Deny**. "Always allow"
   stores the client's key (see 4) in the host's Allowed devices list. Deny or closing
   the dialog → refuse, nothing is captured.
4. "Always allow" = saved pair: the client generates a key pair, the host stores the
   client's public key under its name. Later connections from that device authenticate
   by key challenge instead of password/code and skip the dialog. Devices can be
   renamed or revoked on the Remote Screen page; revoking deletes the key immediately
   and a revoked device falls back to the normal approval flow.
5. Host sharing scope (chosen on the Remote Screen page, before or during a session):
   all monitors (default), one monitor, or one window (v2 for single-window). The
   viewer sees only the chosen scope.
6. One active viewer at a time; others get Busy and are logged. The host page shows
   the active session (device, IP, since) with a **Stop sharing** button. Idle /
   no-progress 10 s → drop. Log lines carry user/IP/session id, never passwords,
   codes or frame data.
7. Settings: Remote screen mode = **Off** (default, port 2122 not listening) /
   **Ask every time** / **Only my allowed devices** (no dialog for paired devices,
   dialog for everyone else). Separate "Allow control" toggle in v2.
8. Right to revoke is instant: stopping sharing or revoking a device also ends any
   active stream and releases the capture.

## MCP hook (Phase 3) — let the AI helpers see the screen, with consent

The screen capture service is the same one the MCP gateway uses later; no second capture
path. Planned MCP tools (Phase 3, after the MCP gateway exists):

- `screen_snapshot(site)` — one still frame of the host the owner is on, returned as an
  image to the AI. Requires host consent every time (or a short time-boxed grant the
  owner enables in Settings: "Allow AI helpers to see the screen for 5 minutes"), and a
  visible "screen is being shared" indicator on the host while it is active. Rate-limited
  (e.g. max 1 frame per 2 s), and the grant expires by itself.
- `screen_view_start/stop(site)` — later, streams to the AI client only if the client
  supports images; same consent rules.
- No MCP tool may start input control without the v2 host Allow dialog; MCP never gets
  a silent path to control or capture.

Consent + audit: every snapshot is logged (AI client name, time) and the host can stop
it instantly from the Remote Screen page (same Stop sharing / revoke switch). The AI
sees frames only — it never gets mouse/keyboard control through this hook.

## v2 — input control (design only; build after v1 is stable)

Separate host toggle + repeated Allow dialog ("Allow control?"). SendInput for mouse
move/buttons/wheel and keys; viewer captures input only when a Control button is armed;
host shows a strip "Being controlled — press Esc to stop all control"; releasing the
strip sends ControlStop. No Ctrl+Alt+Del/UAC (documented limitation until a service
exists). Rate-limit and coalesce mouse moves (max 120/s); clamp coordinates to screen
bounds; ignore input while host setting off.

## Tests (fail first, same workflow)

- Protocol: roundtrip every message; oversize frame rejected before allocation; unknown
  version refused; truncated header doesn't hang.
- ScreenServer: untrusted network refused before any bytes; wrong password/PIN refused;
  expired or reused PIN refused; Deny stops capture (fake capture asserts Stop called);
  second session Busy; no-progress dropped; TLS required; cert mismatch client refuses.
- NetworkTrust reuse: Tailscale adapter + tailnet peer ok; cafe Public refused.
- Capture/encoder behind interfaces: fake capture + fake encoder drive the state machine
  in tests; real MFT tested on the rig manually.
- Manual boundary: viewer shows the encoder's test pattern → desktop; fps/bitrate
  reported in a status line; 5-minute soak with no leak; popup/deny flow.

## Slices (suggested commits)

1. `Ferry.Screen` protocol + limits + tests.
2. `ScreenServer` + auth/PIN + Allow gate + NetworkTrust + tests (fake capture).
3. Windows capture + Media Foundation encoder, console harness to verify on the rig.
4. Viewer: decoder + window in Ferry.App + "View screen" button (Style C) + settings.
5. Real-device soak + README/PIN UI + manual checklist.
6. (v2) input control slice.

## Open items for the owner (answer before build)

- Viewer platform first: Windows Ferry only, or start the Android viewer right after
  slice 3 so the phone is the first viewer (more work, needs Phase 4 groundwork)?
  Proposed default: Windows viewer first.
- Port number: 2122 (new firewall prompt) vs multiplex on 2121 (no new port, more code)?
  Proposed default: 2122, shown on the Server page next to the FTP port.

## Owner's direction (added 2026-12-16)

"Let it be up to the user or client to share the screen, with authorisation — that is
the best feature." → the host-authorised model above is the design: per-session
Allow/Deny dialog, optional remembered devices (saved pairs) that can be revoked at
any moment, one-time share code for guests, and the host picks which monitor is
shared. Nothing streams without host approval, and the host can stop sharing or
revoke a device instantly.

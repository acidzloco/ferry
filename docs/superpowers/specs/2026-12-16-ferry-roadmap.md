# Ferry roadmap after the Windows app (agreed 2026-12-16)

Source: proposal `docs/proposals/2026-12-16-ferry-hub-review.md`, reviewed by Gemini and DeepSeek,
merged blueprint accepted by the owner. Each phase gets its own design + plan before code.

## Order now (updated 2026-12-16)
1. Remote Screen v1 (view only, Windows host + viewer): done, v0.5.0. Owner is running the real-hardware checklist
   (1080 Ti PC host + laptop viewer now; 4090 capture/encode checks when that machine is free).
2. Style C UI (`docs/mockups/chosen-style-c.md`), own branch, also covering the Remote screen page and viewer window.
3. PS5 Ferry agent v1 (status only), below.
4. Remote screen: sound (owner asked 2026-12-16, after the first LAN view worked), below.
The rest of this page keeps its order after these. Also wanted after S2: reverse connect (offered, not decided).

## Remote screen: sound
- Host: WASAPI loopback capture → AAC via Media Foundation (Windows' own, no new dependency); viewer: WASAPI
  playback synced to the video timestamps.
- Privacy: a separate host switch, **off by default**; the approval dialog says "with sound" when on; the
  sharing notice shows it too. Own design + plan (about 4–5 tasks: capture, encode, protocol, playback, sync).

## PS5 Ferry agent (.elf) v1 — status only (after Style C)
Owner's scope:
- Small C ELF built with ps5-payload-dev (in WSL2 Kali on the dev PC), no dependencies beyond the SDK.
- Tiny TCP/HTTP status endpoint on the LAN, default port **2123**, returning JSON: agent version, firmware,
  hostname, free storage, ftpsrv up/down (probe 127.0.0.1:2121), optional current title. Optional shared-token header.
- Ferry: probe a PS5 site's host on 2121 (and 2123 if present) → Online/Offline on the PS5 card; hide *View screen*
  on PS5 sites (tooltip: "PS5 can't share its screen — use Play").
- Ship the .elf + install steps (where to copy via FTP, how to autoload on nexHEN 13.60) + a test checklist for the
  owner on the console. Small and fail-safe: a failed ftpsrv probe reports "down", never crashes.
- Not in v1: kernel patches, payload-loader changes, screen capture, input.
- PS5 screen streaming stays with ProsperoSunshine + Moonlight or chiaki-ng (owner verified on FW 13.60 nexHEN).
Notes for the design (Claude):
- Testing happens only on the owner's console; nothing can be run from the PC. Before copying, the .elf's SHA-256 and
  `strings` are checked by a second reviewer; the checklist covers load, endpoint, ftpsrv up/down, reboot/autoload.
- Ferry needs to know a site is a PS5: an explicit site kind set by the PS5 preset (old sites: decide in design).
- The status endpoint is readable by anything on the LAN unless the token is on: firmware, hostname and free
  storage are visible. Decide token default in design. Requests are size-capped and time-limited.
- nexHEN 13.60 autoload path and behaviour: research and confirm on the console during design; nothing assumed.

## Phase 1a — Always on (small, big effect)
- Minimize to tray; Start with Windows (HKCU Run key) starting hidden in the tray; server keeps running.
- Fix first: crash when saving fails on exit; ~40 s close with a dead server; global unhandled-error handler.

## Phase 1b — Foundation
- `IFileSystem` (list/stat/openRead/openWrite/setLength/delete/move/rename) + thin Windows impl over System.IO.
  Server VFS and TransferQueue use it. Incremental: keep all tests green, no big-bang stream rewrite.
  Same seam later carries the PS5 backend and Android SAF.
- Server bind choice: LAN + Tailscale adapters only, instead of always `IPAddress.Any`.
- Tailscale: `tailscale status --json` for the device list (name, IP, online) and to confirm a
  100.64.0.0/10 peer is really a tailnet peer before waiving TLS (today all of 100.64/10 is trusted).

## Phase 2 — PS5 inbox (stage-and-push), replaces the /PS5 FTP proxy idea
- Phone/AI upload to a staging folder on the PC at full speed; the PC pushes to the PS5 one at a time
  (one-connection lease, listing cache with short TTL); fast "PS5 offline" instead of hanging.
- Verify: size always. Note (Claude): ftpsrv has no HASH command, so SHA-256 of the PS5 copy means reading
  the whole file back (doubles time for a 40 GB pkg) — make read-back verify optional, off by default;
  SHA-256 is cheap phone→PC when both ends are Ferry.

## Phase 3 — MCP gateway (AI helpers)
- Windows default: named pipe `\\.\pipe\ferry-mcp` (DACL current user) + `ferry-mcp.exe` stdio shim.
  Loopback HTTP (127.0.0.1, Host/Origin check, Bearer) only later for headless/remote.
- Sandbox roots (default empty); saved sites only; every write op (upload, download, overwrite, delete,
  rename) asks the owner with AI name + source → destination + size, no "apply to all"; per-destination
  lock in the queue; per-client token + audit log; kill switch; never return passwords. No screenshot tool in v1.

## Phase 4 — Android + hub
- Android client first (IFileSystem + SAF; MANAGE_EXTERNAL_STORAGE acceptable for sideload), server later
  (foreground service, battery rules). Still ONE app.
- Devices tab: Browse stays default; RustDesk / Moonlight / chiaki-ng buttons only when detected; launch only,
  never bundle GPL/AGPL binaries, no official logos.
- Docs: Tailscale and another VPN (e.g. WireGuard ad-blocker) can't both run on Android — put the ad-block DNS
  in Tailscale's DNS settings instead.

## v0.12 backlog (docs only, agreed 2026-12-18 after the v0.11.0 phone verification)
Not designed yet: each gets a design doc and the owner's approval before code.
1. **Launch buttons on cards (launcher only).**
   - PS5 card → **Stream PS5**: opens chiaki-ng — on Android by intent when it is installed (else a link to its GitHub
     releases page), on Windows when it is found; PC cards → **Moonlight**, **RustDesk**, **PS Remote Play** the same way.
   - Launch only: Ferry starts the other app (intent / process) and passes nothing secret; no AGPL/GPL code, binaries or
     official logos in Ferry. Button shown only when the app is detected, otherwise a quiet "Get …" link.
   - Console-side setup for PS5 Remote Play (offline activation, chiaki account id, PIN): `docs/PS5-REMOTE-PLAY.md`.
   - Android 11+ package visibility: detecting another app needs a `<queries>` entry per package in the manifest (not a
     permission; the manifest test's allowed list stays the same). Package names to confirm when designing.
2. **Remote screen v2.** — *Built and owner-verified on two PCs 2026-12-18 (v0.12.0):* design
   `2026-12-18-remote-screen-v2-design.md`, plan + checklist `plans/2026-12-18-remote-screen-v2.md`.
   - **Viewer-side monitor picker**: new host policy "All monitors — viewer may choose"; the viewer sends a
     `SelectMonitor` message and the host switches capture (the existing monitor-switch path, which already resets
     timing). Feature-flagged in the handshake: a host or viewer that doesn't announce it gets today's behaviour, so
     old hosts keep working and the protocol version doesn't break.
   - **Input control** behind a **per-session Allow** only (AUDIT "Rules for later features": never "always allow",
     visible banner + hotkey on the host to stop at once, off unless the host turns it on for that session). AI
     helpers never get input control.
3. **Viewer sound level.** The viewer has only Mute, and the stream is at the host's Windows volume (WASAPI
   loopback): a quiet host, or a loud external amp on the host, makes the viewer quiet. Add a viewer volume slider
   and/or a host capture gain. Found during the v0.12.0 two-PC test.
4. **Phone touch control.** The phone viewer is view-only (`wantControl: false`, "a touch UI for control is not built"):
   tapping the phone sends nothing. Add touch input for the Android viewer — tap = click, drag = move cursor (or a
   trackpad mode) and a way to type; the phone announces `FeatureControl` only when the user turns control on, and the
   host still allows control per session only (never saved, banner, Ctrl+Alt+F12), as on the PC. Not designed yet.
5. **Android 10 support (test phone: Huawei Mate 20, LYA-AL00, Android 10 / SDK 29, arm64 — the owner's backup phone).**
   The APK is minSdk 30 (Android 11): `INSTALL_FAILED_OLDER_SDK` on the Mate 20. A trial build at
   `SupportedOSPlatformVersion=29.0` fails on API-30-only calls (CA1416): `Environment.IsExternalStorageManager` and
   the two All-files-access settings intents (`src/Ferry.Android/Platform/AndroidStorageAccess.cs`),
   `MediaFormat.KeyLowLatency` (`Platform/MediaCodecDecoder.cs`), and the window-insets APIs (`Window.InsetsController`,
   `IWindowInsetsController.*`, `WindowInsetsControllerBehavior.ShowTransientBarsBySwipe` in `AndroidPlatform.cs` /
   Avalonia). Port: guard each with `OperatingSystem.IsAndroidVersionAtLeast(30)` and give Android 10 its path (SAF
   folders only — no All-files access; low-latency key optional; insets fallback), lower minSdk to 29, rerun the
   Device check on the Mate 20. Not designed yet.

## Release (before GitHub)
- Scrub personal details, MIT licence, SHA256SUMS for downloads; code signing later.

## Cut
- Own relay (option A), /PS5 FTP proxy, screenshot tool v1.

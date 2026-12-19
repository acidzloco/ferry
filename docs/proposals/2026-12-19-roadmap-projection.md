# Ferry roadmap projection after v0.12.0 (2026-12-19)

Merged view of Claude, Gemini and DeepSeek (DeepSeek verified the repo, the tag and the release), built on the ChatGPT
V2 triage (`2026-12-18-ferry-v2-chatgpt-triage.md`) and the roadmap (`../superpowers/specs/2026-12-16-ferry-roadmap.md`).
This is a direction record, not a plan: every item still gets its own design doc and the owner's OK before code.

**Supersedes** in the 2026-12-18 triage: the "Defer" tags on **QUIC** and the **sync engine**. Both are now taken into
V2.0 (below). The rest of the triage stands.

## Done
- **v0.12.0**: tag v0.12.0 = `4e6420f`, GitHub release 2026-12-18 with 6 assets; release digests match
  `publish/win-x64-0.12.0` (Ferry.exe, ferry-mcp.exe) and `publish/android-0.12.0` (the APK). Remote screen v2: viewer-side monitor picker, input control behind a per-session Allow
  (never saved; host banner in `RemoteScreenViewModel`; stop hotkey Ctrl+Alt+F12 in `HostInputGuard`).

## v0.12.x — backlog items (numbers as in the roadmap spec)
1. **Launch buttons — delta only.** Already shipped since Style C (v0.6.0): `LaunchApp { Moonlight, ChiakiNg,
   PsRemotePlay }` in `src/Ferry.App/Services/IAppLauncher.cs`, credits in THIRD_PARTY_NOTICES. Left to do:
   - RustDesk (not in `src` yet);
   - a quiet "Get …" link when the app is not installed — hardcoded URLs;
   - the Android Play button (intent + `<queries>` entries in the manifest).

   Rules stay: fixed enum (allowlist), `Process.Start` without arguments, no other project's code, binaries or logos,
   nothing from config or a site passed to a shell. Note: the app path is read from HKCU first; HKCU is user-writable,
   but that is the same-user threat as any other local malware, accepted.
2. **Remote screen v2** — done in v0.12.0.
3. **Viewer sound level** — design `../superpowers/specs/2026-12-18-viewer-sound-level-design.md`, still a
   draft. Open: the range — 0–200 % (+6 dB, as drafted) or 0–400 % (+12 dB, DeepSeek's suggestion: a host at 10–20 %
   volume is −14 to −20 dB). Plan only after the owner picks.
4. **Phone touch control.** The wire format already carries everything the gestures need — `MouseButton { Left,
   Right, Middle, X1, X2 }` and `PointerAction { Move, Down, Up, Wheel, HWheel }` (`src/Ferry.Screen/Protocol/
   ScreenMessage.cs`) — so no protocol change. Lock the gestures in the design (Gemini): tap = left click, two-finger
   tap or long-press = right click, two-finger drag = scroll, keyboard toggle; one-finger drag = move (direct or
   trackpad, decided in design). Open for design: modifier keys (Ctrl/Shift/Alt) on a phone keyboard.
5. **Android 10 support** (Mate 20, minSdk 29) — guard the API-30-only calls, SAF-only storage on Android 10.

## v0.13 — harden the base (must land before any V2 platform work)
- AUDIT.md deferred findings, in scope:
  - FTP PASV data-channel binding behind NAT;
  - non-link reparse points / OneDrive placeholders (ruling + contract test);
  - `ScreenClient` connect/handshake timeout (and a Bye on version mismatch);
  - sound tail (~500 ms) after lock / switch-off;
  - rare duplicate queue entry on Pause→Resume with 2+ connections.

  Gemini: clean state-machine shutdown now, or it gets harder to debug under QUIC.
- AUDIT.md's other four security deferreds — Claude's proposal, Gemini and DeepSeek agree:
  - into v0.13 (small, security): kick a renamed/removed user's live sessions; rate-limit the activity line for refused
    untrusted connections (per address plus a global cap); approval dialog shows the stored device name and sign-in method, not the self-reported name;
  - stays deferred (UX only): editing the per-account caps (8 sessions / 2 addresses) in the UI.
- LAN discovery (mDNS `_ferry._tcp`) for PC and phone; PS5 stays manual.
- QR / short-code pairing on the existing P-256 device key.
- **ADR only, no code: Device ID = SHA-256 of the public key.** The ADR fixes the bytes: **SPKI DER**
  (SubjectPublicKeyInfo), encoded Base32, with one test vector every platform must pass. Android already sends SPKI
  DER (`KeystoreDeviceSigner`; the private key never leaves the Keystore); .NET has `ExportSubjectPublicKeyInfo()`.
  Not the raw uncompressed P-256 point.
- Capability table per device kind — a declaration for UI hints and MCP scoping, **never** an authorization.
- Android: SAF folders as the default, All-files access optional (Play Store friendly).
- SHA-256 verify after transfer when both ends are Ferry.

## V2.0 — platform (the parts of ChatGPT's spec we keep)
- **FDP** with two transports: **QUIC on desktops that support it** (`System.Net.Quic`: Windows 11 / Server 2022+,
  Linux with libmsquic) and **TCP/TLS on Android** (QUIC `IsSupported` is false there, and on iOS) and as the fallback
  everywhere. No silent downgrade to a weaker transport; fail closed.
- Stream priority: control/input > screen/audio > file transfer > background sync, so a big transfer never blocks
  input or the stop hotkey (on TCP/TLS: separate connections or a scheduler with the same order). No privileged or
  state-changing operations in QUIC 0-RTT.
- **Universal action API**: UI, CLI and MCP call the same services. **Ruling:** session Allow and policy checks live in
  the service layer, never only in the UI, so CLI and MCP have no way around approval — the pattern the MCP approval
  gate already follows.
- Ferry Node runs embedded in the app first; a separate process/service only if needed later.
- Sync starts as one-way backup; two-way with conflict copies later.

## V2.x — only with real demand
- Own relay / rendezvous (self-hostable; cut earlier because Tailscale covers outside access).
- Linux / macOS adapters; iOS.
- Plugin SDK — only after the API is stable and plugins can be sandboxed.

## V3 — voice-first AI (`2026-12-18-ferry-v3-voice-ai-vision.md`)
- Mic → on-device speech-to-text → AI → MCP actions → owner approves → execute.
- Push-to-talk only, mic off by default; AI gets input control only if the host Allows it for that session.

## Not doing
- Re-layout of `src/` into ChatGPT's folder shape (churn on ~1,580 tests).
- Clipboard sync (data-exfiltration channel), session recording, file drag-and-drop into the remote screen.

## Context: kuku-remote (KuKuVM), looked at 2026-12-19
Rust/Tauri remote desktop, AGPL-3.0, created 2026-11-26; ~1.07k stars, 129 forks, 3 watchers; one main author
(~127 of ~141 commits). Feature list overlaps V2 (P2P + relay, MCP gateway with 41 tools, CLI). Cloud control plane and
the macOS VM engine are closed source; release assets carry GitHub attestations.
- It confirms the V2 direction; Ferry's difference stays local-first: no account, no vendor cloud, open code, audit + tests.
- AGPL vs Ferry's MIT: ideas only, **never copy code**. Any read of its auth/E2EE/approval/MCP code is read-only in a
  separate folder, no build, notes in our own words.

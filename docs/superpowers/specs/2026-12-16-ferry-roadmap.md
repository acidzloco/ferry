# Ferry roadmap after the Windows app (agreed 2026-12-16)

Source: proposal `docs/proposals/2026-12-16-ferry-hub-review.md`, reviewed by Gemini and DeepSeek,
merged blueprint accepted by the owner. Each phase gets its own design + plan before code.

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

## Release (before GitHub)
- Scrub personal details, MIT licence, SHA256SUMS for downloads; code signing later.

## Cut
- Own relay (option A), /PS5 FTP proxy, screenshot tool v1.

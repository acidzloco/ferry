# Ferry Phase 1b — File-system seam + security hardening (design, 2026-12-16)

Owner's instruction: start Phase 1b on a new branch; **no UI changes** until a UI mock is chosen.
Source: roadmap Phase 1b (`2026-12-16-ferry-roadmap.md`) + Gemini/DeepSeek review.

## 1. IFileSystem seam (Core)
Why: Android (SAF) and the PS5 inbox need the server and the transfer queue to stop calling System.IO directly.
- `IFileSystem`: exists/stat (size, mtime, is-folder, is-link), list, create folder, open read, open write
  (create/append/at offset), set length, delete file/folder, move/rename, combine/parent of native paths.
- `LocalDiskFileSystem` = today's behaviour (thin over System.IO). `MemoryFileSystem` (tests) proves nothing
  bypasses the seam.
- Server (`VirtualFileSystem` + `FtpSession` file commands) and `TransferQueue` local side go through it.
  Path safety stays in `VirtualFileSystem` (traversal, links/reparse points via `IsLink`).
- Incremental: all existing tests stay green; no stream-pipeline rewrite. App's local pane moves later (Android).

## 2. Network trust (replaces "every 100.64/10 and every 192.168.x.x is safe")
A connection is classified by **where it arrived** (local endpoint's adapter) and **who it is** (remote IP):
- **Local**: loopback.
- **Tailscale**: arrived on the Tailscale adapter AND remote in 100.64.0.0/10 or fd7a:115c:a1e0::/48.
- **Home LAN**: arrived on an adapter whose Windows network profile is **Private or Domain** AND remote is
  private/link-local.
- **Untrusted**: everything else — café/hotel Wi-Fi (Public profile), CGNAT/VPN 100.64 addresses not on the
  Tailscale adapter, internet via port-forward, or profile unknown (fail closed, logged once).
- Plain FTP without TLS is allowed only for Local/Tailscale/Home LAN (existing "Require TLS" setting).
- Windows profile comes from the Network List Manager (COM) in Ferry.Desktop, cached and refreshed when
  addresses change. Other platforms: private ranges = Home LAN (as today) until their head supplies a provider.

## 3. Accept only trusted connections (instead of binding specific adapters)
- New setting `Server.AcceptFrom`: `Trusted` (default) or `Anywhere`. `Trusted` refuses untrusted connections at
  accept time (logged in Activity). `Anywhere` = today's behaviour for router port-forward users (TLS still
  required from outside). No UI yet: settings.json only, documented in README.
- Why not bind per adapter: addresses change (DHCP, Tailscale reconnect) and would need re-binding; checking each
  connection's arrival adapter gives the same protection without that fragility.

## 4. Smaller hardening
- Renaming a server user removes the old account (today the old login keeps working).
- FluentFTP's NullReferenceException on a dead connection is mapped to a network error for **every** remote
  operation (today only listing), so rename/delete/mkdir on a vanished server can't crash the app.

## Not in 1b
Tailscale device discovery (`tailscale status --json`) — needs the Devices tab (UI frozen). PS5 inbox, MCP, Android
are later phases.

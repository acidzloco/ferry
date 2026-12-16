# Ferry — FTP client + server (Windows / Android / PS5) — Design

Date: 2026-12-16 · Status: APPROVED by user 2026-12-16

**Hard requirement (user):** client and server live in ONE app per platform —
never two separate apps. Server is a toggle inside the same window.

**Scope change (user, 2026-12-16):** Windows + Android first. PS5 = a normal FTP
site on nexHEN's port 2121 — no PS5 payload sender, LAN scan or PS5 mode in v1
(§5.4 deferred). Client auto-falls back to LIST; per-site max connections.

**Future (user):** macOS build when they buy a new MacBook (for them + their
kid). Keep Ferry.Core and Ferry.App free of Windows-only APIs (put DPAPI etc.
behind interfaces) so a Ferry.Mac head can be added later without a rewrite.

## 1. Intent

The user wants their own WinSCP-style file-transfer app, but with a modern,
good-looking, friendly GUI, that is **both client and server**, so files move
freely between: lab laptop ↔ RTX 4090 gaming rig ↔ jailbroken PS5 ↔ phone ↔
anywhere outside (over the internet).

Success = they stop reaching for WinSCP/FileZilla/random PS5 tools: one app,
drag-drop, it just works on LAN and from outside, and it's pleasant to look at.

## 2. Goals / Non-goals / Anti-goals

**Goals (v1)**
- Client: FTP, FTPS (explicit + implicit TLS), SFTP.
- Server: FTP + FTPS, hostable from Windows and Android.
- Dual-pane browser (local | remote), drag-drop both ways, transfer queue with
  speed/ETA/pause/resume/retry, resume of interrupted transfers.
- Site manager (saved connections, encrypted passwords).
- PS5 mode: talks to nexHEN's ftpsrv (port 2121) and sends .elf/.bin payloads to
  the ELF loader (port 9021).
- LAN + outside access.
- Windows and Android from one C# codebase.

**Non-goals (v1)**
- Custom PS5 payload/server (v2 only if nexHEN ftpsrv proves too slow/flaky).
- Built-in SFTP *server* (no mature free .NET lib). v1.1 stretch: a button that
  enables Windows' built-in OpenSSH Server.
- SCP, WebDAV, cloud storage, folder sync/mirror, iOS, Linux/macOS builds
  (Avalonia makes these possible later, not shipped now).

**Anti-goals (failure even if it "works")**
- Plain FTP exposed to the internet silently. Unencrypted + non-LAN must warn
  loudly; server option "require TLS for non-LAN clients" defaults ON.
- Anonymous write access, or server sharing the whole disk by default.
- Cluttered FileZilla-style UI. Clean > feature-dense.
- Corrupting files on resume (resume must verify size; offer hash check where
  the server supports it).

## 3. Constraints

- User's stack: Windows 11, .NET 10 SDK installed (10.0.203). Android workload
  NOT installed yet → `dotnet workload install android` + Android SDK/JDK needed
  (user has built Android apps before — wardrive_spike).
- Android build is sideloaded (no Play Store) → `MANAGE_EXTERNAL_STORAGE` is
  acceptable for full file access.
- PS5: FW 13.60, nexHEN. ftpsrv = plain FTP only, port 2121, toggled in nexHEN
  services. ELF loader on 9021. Homebrew FTP servers are quirky (Unix-style LIST,
  limited commands, often no MLSD/EPSV, may dislike parallel connections).
- Outside access: home ISPs in some regions often use CGNAT → port-forwarding may be
  impossible. Recommended path: **Tailscale** (encrypted, no open ports). App
  must also work with plain port-forwarding for those who can.

## 4. Approaches considered

| | Approach | Trade-off | Verdict |
|---|---|---|---|
| A | WPF (.NET) | Matches GpuFanControl, but Windows-only → Android = full rewrite in Kotlin | Dropped once Android was added |
| B | Tauri/Electron web UI | Easy to make pretty; heavy, new stack, worse for multi-GB transfers | Dropped |
| **C** | **Avalonia 11 (.NET 10)** | WPF-like XAML, one C# codebase for Windows + Android; mobile layout needs its own views | **Picked** |

PS5: "own payload" vs "client PS5 mode" → **PS5 mode in v1** because nexHEN
already ships an FTP server the user already uses on 2121.

## 5. Architecture

```
ferry_ftp/
  src/
    Ferry.Core/        # no UI. Protocols, server, queue, settings, crypto
      Remote/          # IRemoteFileSystem + FtpRemote (FluentFTP), SftpRemote (SSH.NET)
      Server/          # own FTP/FTPS server
      Transfer/        # queue, resume, retry, progress
      Ps5/             # PS5 profile quirks, payload sender (TCP 9021), LAN scan
      Sites/           # site manager + secret storage abstraction
    Ferry.App/         # Avalonia shared UI (MVVM, CommunityToolkit.Mvvm)
    Ferry.Desktop/     # Windows head
    Ferry.Android/     # Android head (+ foreground service for server)
  tests/
    Ferry.Core.Tests/  # xUnit
```

### 5.1 Client
- One interface `IRemoteFileSystem` (connect, list, stat, download/upload stream
  with offset, mkdir, rename, delete, chmod-if-supported). Two impls:
  - `FtpRemote` — FluentFTP (MIT). FTP, FTPS explicit/implicit, PASV/EPSV,
    UTF-8, MLSD with LIST fallback.
  - `SftpRemote` — SSH.NET (MIT). Password + key auth (OpenSSH/PuTTY .ppk keys).
- Host key / TLS cert: trust-on-first-use, fingerprint pinned per site; change =
  big warning (like WinSCP/PuTTY).

### 5.2 Server (own implementation, in Ferry.Core)
- RFC 959 core + FEAT, SIZE, MDTM, REST, MLSD/MLST, UTF8, EPSV/PASV, PORT
  (active, optional), AUTH TLS / PBSZ / PROT (RFC 4217), implicit TLS port option.
- Users: username + PBKDF2-hashed password, per-user root folder, read-only flag.
  No anonymous by default.
- Configurable control port (default 2121 to avoid admin rights / conflicts) and
  passive port range (default 40000–40100 — below Windows' reserved dynamic range) — shown in UI for port-forward setup.
- TLS: self-signed cert auto-generated on first run, fingerprint shown in UI so
  the client can pin it.
- Shows connection info: LAN IP, Tailscale IP (if 100.x.x.x present), port.
- Policy: "require TLS for non-LAN clients" (default ON); per-IP failed-login
  throttle; live session list with kick button; activity log.
- Android: runs inside a foreground service with a persistent notification.

### 5.3 Transfers
- Queue with N parallel workers (default 2; PS5 profile forces 1).
- Resume via REST/offset when target partial file exists; verify final size;
  optional hash verify (XCRC/HASH on FTP if server supports, else skip).
- Auto-retry with backoff on network drop; pause/resume per item.
- Folder transfers recurse; conflict prompt (overwrite / skip / rename / resume)
  with "apply to all".

### 5.4 PS5 mode
- Site profile "PS5 (nexHEN)": FTP, port 2121, passive, no TLS, single
  connection, LIST parsing (Unix style), no MLSD, conservative timeouts.
- "Find PS5" — scan local /24 for open 2121 (and 9021) and list hits.
- "Send payload" — pick an .elf/.bin, stream it raw over TCP to <ps5-ip>:9021.
- Shortcut buttons to common nexHEN folders (/data/nexHEN/payloads, plugins, pkgs).

### 5.5 UI (Avalonia, dark Fluent theme, accent colour)
Desktop:
```
┌ Ferry ─────────────────────────────────────────────────────┐
│ [Sites ▾] [Quick connect: host  port  user  pass  ⚡]  [Server ●]│
├───────────────────────────┬───────────────────────────────┤
│ LOCAL  C:\Games\…          │ REMOTE  ps5:/data/…            │
│  📁 dumps                  │  📁 payloads                    │
│  📄 game.pkg  42.1 GB      │  📄 nexHEN-PS5.elf              │
│       ⇆ drag-drop both ways                                  │
├───────────────────────────┴───────────────────────────────┤
│ QUEUE  game.pkg ▓▓▓▓▓░░░ 58%  38 MB/s  ETA 7:12  [⏸][✕]     │
└────────────────────────────────────────────────────────────┘
```
Tabs/side nav: Browse · Server · PS5 · Sites · Settings.
Android: single-pane with a local/remote toggle, bottom nav (Browse, Queue,
Server, PS5, Sites), share-sheet "Send to Ferry".

### 5.6 Secrets
- Saved passwords/keys: DPAPI on Windows, Android Keystore on Android, behind an
  `ISecretStore` interface. Never written in plain text to settings JSON.

## 6. Testing
- xUnit, test-first for Core.
- Server conformance: spin up Ferry server in-process, drive it with FluentFTP
  (FTP + FTPS), check list/upload/download/resume/rename/delete/permissions.
- FtpRemote vs our server + an in-test quirky "PS5-like" fake server (LIST only,
  no MLSD/EPSV) to lock in PS5-mode parsing.
- SftpRemote: integration test against Windows OpenSSH Server on localhost
  (skipped if not installed).
- Manual: user tests real PS5 (2121 + payload send), 4090 rig over LAN, phone
  over Tailscale.

## 7. Build order
1. Core client (FTP/FTPS/SFTP) + transfer queue + tests.
2. Core server + conformance tests.
3. Desktop UI (Windows) → user tests laptop ↔ 4090 rig ↔ PS5.
4. Android head (workload install, mobile views, foreground service).
5. v1.1 stretch: Windows OpenSSH toggle; v2 candidate: own PS5 payload.

## 8. Left to the builder
- Exact Avalonia theme package (FluentAvalonia vs built-in Fluent + custom
  styles), icons, accent colour.
- Internal class layout within each folder.
- Default parallelism / timeouts tuning after real-world tests.

# Ferry — audit brief

For reviewers (Gemini, DeepSeek, anyone). **Report findings; do not edit the code.** One editor per file:
fixes go through the author, each with a failing test first. Put findings in `docs/audit/<your-name>.md` using the
format at the bottom. Security reports from outside: see [SECURITY.md](SECURITY.md).

## What Ferry is

One app with **both** an FTP/FTPS/SFTP client and an FTP/FTPS server (never two apps), plus **remote screen**: a host
shares its screen (and, if switched on, what it plays — never the microphone) to a viewer over TLS; view-only unless the
host allows input control for that one session (v2, 0.12).
Windows now, Android next, macOS later. Use cases: PC ↔ PC on the LAN, phone outside the house → home PC over
Tailscale, PC → PS5 running nexHEN's `ftpsrv` (plain FTP, port 2121, one connection).

- Designs: `docs/superpowers/specs/` · Plans: `docs/superpowers/plans/` (the 0.8.0 audit: `2026-12-17-security-audit-pass.md`)

## Map

| Where | What to read |
|---|---|
| `src/Ferry.Core/Server/FtpSession.cs` | Command loop, AUTH TLS, PROT, PASV/EPSV/PORT, transfers, login limits, write log. **Highest risk.** |
| `src/Ferry.Core/Server/VirtualFileSystem.cs` | Path jail: `..`, drives, `:` streams, device names, trailing dot/space, protected items, links out of the root. Works over a SAF tree too (`saf:<key>` root: the file system's own `Combine`, no System.IO paths; a `saf:` root is refused unless the server's file system is the phone storage one). |
| `src/Ferry.Core/Server/ShareRoot.cs` | Which folders may be shared at all (no drive, system, Startup, AppData, Ferry's own folder). |
| `src/Ferry.Core/Server/{UserStore,PasswordHasher,LoginThrottle,NetworkTrust}.cs` | Accounts, PBKDF2, brute-force limits, what counts as trusted (TLS required otherwise). |
| `src/Ferry.Core/Server/{WriteLog,FolderUsage}.cs` | Record of changes (who/when/path), shared-folder size. |
| `src/Ferry.Core/Remote/{FtpRemote,SftpRemote}.cs` | Client side, certificate / host-key pinning (trust on first use). |
| `src/Ferry.Core/Transfer/TransferQueue.cs` | Parallel transfers, resume, retries, conflicts, `.ferrypart` files. |
| `src/Ferry.Screen/Host/ScreenServer.cs` | Remote screen host: auth (device key / password / one-time code), approval, flow control, sound on/off. |
| `src/Ferry.Screen/Viewer/{ScreenClient,FrameInbox,AvSync}.cs` | Viewer: bounded inbox, A/V sync, lag readout. |
| `src/Ferry.Screen.Windows/` | Desktop Duplication capture, Media Foundation H.264, WASAPI loopback / playback. |
| `src/Ferry.Screen/Host/InputRouter.cs`, `src/Ferry.Screen.Windows/Input/` | v2 input: validation, held-key tracker, caps (64 queued, ~60 Hz moves), host-mouse priority; SendInput, stop hotkey Ctrl+Alt+F12, monitor list. |
| `src/Ferry.Desktop/{DpapiSecretStore.cs,app.manifest}` | Saved secrets (DPAPI, current user); runs asInvoker. |
| `src/Ferry.Core/Ai/` | AI helpers (0.10.0): `AiReach` + `AiPaths` + `JailedFileSystem` (reach and path rules), `AiHelpers*.cs` (the tools: prepare → lock → one popup → queue), `McpBinding` (MCP SDK, nine tools), `AiHelpersHost` (sessions, first connect, kill switch), `AiClientResolver` (who is calling), `DestinationLocks`, `AiIdempotency`, `AiAudit`. **High risk.** |
| `src/Ferry.Desktop/McpPipeHost.cs`, `src/Ferry.McpShim/` | The pipe (current user only, exists only while on) and the stdio shim. |
| `src/Ferry.Core/Storage/{SafFileSystem,CompositeFileSystem,PhonePaths}.cs` | Phone storage (0.11.0): a granted SAF tree by document id; one tree over granted folders + disks; the `saf:` path rules. **High risk.** |
| `src/Ferry.Core/Sites/SealedSecretFile.cs`, `src/Ferry.Android/Platform/Keystore*.cs` | Phone secrets: `secrets.dat` sealed by a Keystore AES-GCM key; the Keystore P-256 screen device key. |
| `src/Ferry.Mobile/` | Phone UI: Back/background rules, sheets (cancel on Back), Files/Queue/Settings/Device check, viewer. |
| `src/Ferry.Android/{AndroidManifest.xml,Platform/}` | Permissions, backup rules, SAF + MediaCodec + AudioTrack + dataSync service glue. |

## Threat model (what must hold)

Every line has tests; the 0.8.0 audit added the ones marked ★.

**Shared-folder confinement (FTP server)**
1. A logged-in user can never read or write outside their folder by any command: `..`, `C:\`, `\\server\share`,
   `\\?\`, `file::$DATA` / `x:stream`, `CON`/`NUL`/`COM1`, trailing dots/spaces, > 260 characters, Unicode look-alikes,
   8.3 short names, junctions/symlinks — including one swapped in mid-session ★. A 20 000-path fuzz and a 1 800-line
   command-parser fuzz run in the suite ★.
2. Hidden + System items (desktop.ini, Thumbs.db, protected folders) are refused by every command, not just hidden from
   listings ★.
3. A shared folder can't expose the PC or a place Windows runs things from: no drive root, Windows, Program Files,
   ProgramData, C:\Users, a whole profile, AppData, Startup (user + all users), the Desktop itself, WindowsApps /
   AppData\Local\Programs, Ferry's own folder, and no directory on PATH (a file dropped there runs by bare name from
   Win+R) — nor any folder that holds one of those — compared by where the path really leads. Refused when saved and
   again at login (hand-edited users.json) ★.
4. A read-only user changes nothing by any command (STOR/APPE/STOU/DELE/RNFR/RNTO/MKD/XMKD/RMD/XRMD/SITE…/MFMT/MFCT,
   also after REST/ALLO) ★. No command makes the server run anything (there is no SITE EXEC/CHMOD) ★.
5. Every completed change is recorded in `logs\server-writes.log` (UTC time, user, address, verb, the user's own path —
   never contents or the real folder; control characters neutralised; 1 MB rotation) ★.
6. One account holds at most 8 sessions from at most 2 addresses at once ★.

**Network and credentials**
7. Outside the trusted network: AUTH TLS before USER/PASS, **and file data only over TLS (PROT P)** — a PROT C data
   command gets 521 before any byte moves or any file is opened ★.
8. A data connection is only accepted from / made to the control connection's address, never to a port below 1024
   (no FTP bounce; a PASV port taken by another address is refused, and a failed upload leaves the file as it was) ★.
9. Wrong passwords are throttled: 5 per address per window (IPv6 counted per /64; the table is bounded and pruned),
   and per account from any address — after 5 failures in 15 minutes every login for that account waits 1 s, doubling
   to 8 s (slowed, never locked out) ★. Passwords are never logged.
10. A server whose certificate or host key changed is never trusted silently.
11. Saved passwords and device keys live only in `secrets.dat` (DPAPI). No password or one-time code reaches any file
    Ferry writes — checked end to end over every file in the data folder ★.

**Remote screen**
12. Nobody views without signing in (device key, Ferry user, or a one-time 5-minute code) **and**, unless the device was
    allowed before, the host clicking Allow. View-only by default: the host injects nothing unless the host user turned
    on *Allow control for this session* for **this** session (off again on every
    new session, after a pause/lock, Stop control, Ctrl+Alt+F12, Stop sharing, or input flood). Input messages from a
    viewer that didn't announce `"control"`, or while control is off, are dropped; an `Up` is only injected for a key
    or button the viewer pressed, and every held one is lifted when control ends ★. A viewer only switches monitors
    when the host allows it, within the host's own choice ★. Logs say when control started/stopped and which monitor
    is shown — never key codes or positions ★.
13. Sound is off by default, is what the host plays (PC: its output device; phone: app playback via Android's
    AudioPlaybackCapture, never the microphone), stops whenever the picture pauses — lock, UAC, or a short capture
    loss ★ — and is never saved to disk.
14. A broken or hostile host can't exhaust the viewer's memory: the incoming queue is capped (64 frames / 48 MB, control
    messages 256); overflow drops to the next keyframe ★. The viewer's lag readout follows clock drift ★.

**The PC itself**
15. Ferry runs as the signed-in user (asInvoker) and asks for elevation in one place only: *Allow…* for Windows Firewall,
    after the owner's click, starts this same exe for that one job ★. It never opens or runs a downloaded or
    received file; the only program it starts is an installed streaming app for "Play" ★,
    and the browser for one fixed address when you press the coffee button ★.
    The Logbook stays on this PC: names, addresses, sizes and outcomes, never passwords, codes, keys, window titles or
    contents ★. Names from other devices are escaped, and refusals are limited so a stranger can't push entries out ★.
16. Resume never corrupts a file: Ferry only resumes bytes it wrote itself.

**PS5 push (0.9.0)**
17. The staging walk never leaves the staging folder: links/junctions, hidden+system items, dot-files/folders and
    partial files are skipped; every path is compared by where it really leads.
18. Push never sends a half upload: a file must be unchanged for 5 s and openable exclusively; an upload to Ferry's
    server that stops part-way is held (persisted) until it completes or the owner presses *Push anyway*.
19. One connection per PS5 at a time (Browse, its queue, Push and the offline check share one lease), released on every
    path — error, cancel, Push off, disconnect, app close — also while waiting for a busy console. Push hands its
    connection from one finished file to the next ready one only while nobody waits for the lease.
20. A file on the PS5 that Ferry didn't put there is never overwritten or appended to without the owner's Overwrite.
    Ferry never deletes staged files.
21. The push record (`%AppData%\Ferry\push\<site id>.json`) holds names, sizes, times and where each file went
    (PS5 host:port + folder) — no contents; an entry proves "Ferry's own copy" only for that same place; it is written atomically
    (temp + move), and a damaged one is treated as empty (worst case: a re-push or a question), never a crash.

**AI helpers / MCP (0.10.0)**
22. Off by default; while off, after *Stop AI helpers* or after turning it off, **no pipe exists**. The pipe
    (`ferry-mcp-<session>-<SID>`) is created with `CurrentUserOnly`, max 4 instances; there is no TCP port.
23. Reach starts empty: AI folders only as added (read-only by default; ShareRoot refusals + OneDrive/cloud
    placeholders), AI sites only when ticked with a non-blank remote folder; Quick Connect never. Every path is refused
    before anything is touched if it has `..`, `.`, `//`, `\`, `:`, control/format characters; local paths also refuse
    device names, trailing dot/space, invalid characters and any link/junction segment, and must really end up inside
    the folder.
24. No tool returns file contents; `list_sites` / `server_status` never return a host, port, user, password,
    fingerprint, IP or share path. No input-control or command tool exists.
25. Every write tool opens exactly one owner popup (Deny default, Allow disabled for 1.5 s, 60 s from when it is shown →
    deny, one open popup per client); an Allow covers that call only. Approved files are re-checked (size + last write)
    before each start/resume; a change fails the item with nothing sent.
26. One writer per destination: Browse, Push and AI queues share destination locks (NFC; case-insensitive locally),
    taken before the popup; an AI hitting a held target is refused `busy`, the owner waits and can cancel the AI item.
27. The kill switch ends every session (open popups count as Deny), cancels every AI transfer and turns AI helpers off.
28. Every connect, tool call, answer and switch is in `logs\ai-helpers.log` (no contents, escaped names); local writes
    also in `server-writes.log`.

**Ferry for Android (0.11.0)**
29. A server can't make the phone write outside a granted folder: `CompositeFileSystem` refuses `..`, NUL/control
    characters and absolute or drive-rooted segments inside `saf:` paths; `SafFileSystem` walks only document ids the
    provider listed under the granted tree.
30. A provider that renames a new file, or a finished download's rename, to dodge a clash ("clip (1).mkv") is treated as
    "already exists": a stray new document is deleted, a renamed one gets its old name back, nothing is written or
    reported under the wrong name. Names that differ only in case count as the same file (shared storage and SD cards
    are case-insensitive), so the user gets the Overwrite/Skip/Rename question instead.
31. A folder revoked in Android's settings, forgotten in Ferry, or on an SD card that was taken out fails its items with
    "Ferry no longer has access to <folder>" (no retries) and disappears from Files (an SD card folder comes back when the
    card does; a revoked one also leaves the saved settings); nothing crashes. Folder downloads skip names the phone
    can't store (':' etc.) and list them, instead of stopping half-way.
32. Phone secrets: site passwords only in `secrets.dat`, sealed with a non-exportable Keystore AES-256-GCM key (12-byte
    IV + tag; tamper → unreadable → moved to `.bad`, store starts empty); the screen device key is a non-exportable
    Keystore P-256 key (StrongBox when present). Neither is in JSON, logs or Device check output.
33. The merged manifest asks only for INTERNET, ACCESS_NETWORK_STATE, MANAGE_EXTERNAL_STORAGE, FOREGROUND_SERVICE,
    FOREGROUND_SERVICE_DATA_SYNC, POST_NOTIFICATIONS, WAKE_LOCK, CHANGE_WIFI_MULTICAST_STATE (mDNS), and — for the
    owner-started screen host — FOREGROUND_SERVICE_MEDIA_PROJECTION and RECORD_AUDIO (Android requires it for
    AudioPlaybackCapture; what apps play, never a microphone) — and CAMERA (the pairing scanner,
    only while it is open; not required to install) — never the microphone/camera service types;
    `allowBackup="false"` and data-extraction rules exclude everything (manifest tests + `aapt2 dump permissions` on
    the built APK).
34. An FTPS server that demands TLS session reuse on the data channel shows "This server requires TLS session reuse…"
    instead of a raw 425/522.
35. The phone viewer speaks the unchanged host protocol (device-key login as on the PC); the decoder is fed nothing
    before an IDR after a start, a size change or a codec error; a damaged SPS or repeated codec errors end the session
    with "This phone can't decode the host's video.", and any other decoder error ends it with a reason — never a crash
    or a frozen picture.

## Rules for later features (decided now)

- **Input control (v2 remote screen, built in 0.12):** Allow is per session. One exception, added later: the
  owner of a PC can turn on *Auto-allow control for allowed devices* (off by default; signed-in paired device keys only,
  never a password or a code; not on phones). A visible banner and a hotkey on the host stop it at once; off unless the host turns it on for that session. The phone
  viewer never asks for control.
- **AI helpers / MCP:** never get input-control or command-execution tools; file access only through the same jail,
  read-only flag and write log as an FTP user, and only after the owner turns it on.
- **Every reparse point is a link (v0.13 ruling):** symlinks, junctions and the ones with no link target at all
  (OneDrive/cloud placeholders, app-execution aliases) are never followed, refused by name unless their resolved target
  is inside the root, and never listed by the AI jail (`LocalDiskFileSystem.ToEntry`; `ReparsePointTests`).
- **Recommended share:** an empty folder made for sharing (e.g. `C:\FerryShare`), not the Desktop, Startup or profile.

## Accepted risks (by design — don't re-report unless you think the grade is wrong)

- **Local attacker races the jail.** Someone already on the PC who swaps a folder for a junction *between* the path
  check and the open can win the race (check-then-open on Windows). Cost: needs local access, which already gives them
  the files. Swaps between commands are refused (tested).
- **Distributed guessing.** One attacker with an IPv6 /48 (free tunnels, many VPS plans) has 65,536 /64 sources, so
  the per-address block alone doesn't stop them; the per-account brake (≤ 8 s per try, at most 50 connections at once)
  limits them to roughly 6 guesses a second per account. Use a long password; keep the default trusted-network-only
  setting unless the server must be reachable from the internet. No lockout on purpose (it would let anyone lock the
  owner out).
- **PASV from the same address.** Another device behind the same public address (shared NAT, CGNAT) can still reach a
  PASV port first: the data TLS session is not tied to the control session. The real client gets 425 and the file is
  untouched (tested), but a download's data could go to that device. Outside the LAN use Tailscale.
- **Loopback counts as local.** A local tunnel (ngrok etc.) on the PC makes outside clients look local, so the TLS
  rules don't apply. Running such a tunnel is the owner's choice.
- **Remote screen on an untrusted network.** It is meant for the home network / Tailscale; the default refuses others.
- **While control is on, the viewer acts as the host user.** Anything the host user could do with mouse and keyboard
  (open a terminal, read files on screen, send messages) the viewer can do until control stops. That is the feature; the
  guards are per-session Allow (or the owner's own *Auto-allow control* setting, see above), the visible banner, Ctrl+Alt+F12 and host-mouse priority. On Android, remote control
  (`FerryControlService`, `BIND_ACCESSIBILITY_SERVICE`) is optional, subscribes to no passive accessibility events,
  never logs keystrokes/coordinates/text, and only accepts input when the owner both enables it in Android Accessibility
  settings and turns on **Allow control (this session)** while screen sharing.
- **UIPI limits control.** Ferry runs unelevated, so Windows drops its injected input to elevated windows, UAC prompts
  and the secure desktop (Ctrl+Alt+Del can't be sent; Ferry also drops it explicitly). Not a bug to report.
- **Stop hotkey taken.** If another program owns Ctrl+Alt+F12, control still works; the log says so and the banner's
  Stop control is the way to stop it.
- **Username timing / success resets the address's failure count.** Low value without a password oracle.
- **The owner can switch off "require TLS outside the LAN"** — then clear data is allowed too (consistent with the switch).
- **AI helpers: identification, not authentication.** The pipe is current-user only, so any program running as the
  owner (malware included) can open it and is shown by its real image path; the gates are the reach (only what the
  owner added) and the per-request popup. A program that copies an allowed one's path is treated as that program.
  Same-user malware can already read the owner's files without Ferry.
- **AI sites: links on the server.** A link or junction that the *site's* server made inside the AI folder is followed
  by that server; Ferry can only check the paths it sends.
- **Third-party Play apps** (Moonlight, chiaki-ng, PS Remote Play) are started from their install folders; their own
  security is theirs. `%LOCALAPPDATA%\Programs` can't be shared, so a shared user can't replace them.

- **Sideloaded test APK (0.11.0).** Signed with the Android debug key and installed by hand; anyone holding the file can
  install it, and a later release key means uninstall/reinstall. Cost: test builds only.
- **All files access is broad.** When the owner turns it on, Ferry can read and write all shared storage on the phone
  (that is what it's for); it is off by default and one switch in Settings.
- **Phone video is converted on the CPU.** The decoder's YUV picture is converted with the PC's BT.709 maths in managed
  code (a GPU surface could pick the wrong matrix or be refused by the codec); costs a few ms per 1080p frame.

## Deferred findings (known, not yet fixed)

Security-relevant:
- The per-account caps (8 sessions / 2 addresses) are not yet editable in the UI.

Fixed in v0.13: non-link reparse points count as links; editing/renaming/removing a user ends its live sessions;
untrusted refusals are logged at most once per address and 10 lines a minute; the viewer's connect and handshake
time out and a protocol version mismatch gets a Bye; the approval dialog shows the saved name and the sign-in
method; sound stops at once on a lock/switch-off (and queued audio is dropped) even while the video loop is busy.

Reliability / UX (selection; full list in the plan final messages in git history):
- LIST argument parsing collapses spaces and treats leading `-` names as flags.
- A failed `FtpServer.StartAsync` leaves `IsRunning` true (the UI recreates the server).
- Total retry backoff is ~15 s; after a router reboot RetryFailed is manual.
- Stopping/starting sound runs on the video loop (short picture hitch on lock/toggle); 5.1/7.1 downmix drops rear channels.
- MfH264Encoder ignores MEError (GPU reset ends the session after 10 s instead of at once).
- Two desktop Push UI tests (`PushServiceTests.Reading_held_files_never_walks_the_staging_folder`,
  `OverviewPageTests.Ps5_push_card_fits_the_minimum_window`) can fail once under load (a background scan racing the
  test's synthetic write event); both pass on rerun.

Every decision taken during the build is in the git history; the ones that change behaviour are listed in the final
message of each plan (the ledgers are not committed).

## Run it

```
dotnet test Ferry.sln                      # all tests must pass
dotnet run --project src/Ferry.Desktop     # the app
dotnet list Ferry.sln package --vulnerable --include-transitive
```
SFTP tests need a local SSH server: see README ("SFTP integration tests"). CI (`.github/workflows/ci.yml`) runs the
Release build with warnings as errors, the tests and the vulnerable-package scan.

## Finding format

```
### <short title>
- Severity: Critical / Important / Minor
- File: path:line
- What happens: <input or situation> → <wrong result>
- How to reproduce: <steps or a test sketch>
- Suggested fix (optional)
```
Critical = data loss, escape from the shared folder, credentials exposed, remote crash. Important = wrong behaviour a
normal user will hit. Minor = everything else.

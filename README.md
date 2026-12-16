# Ferry

Your own WinSCP-style file mover: **FTP/FTPS/SFTP client and FTP/FTPS server in one app**,
for Windows and Android (macOS later). Move files between your PCs, phone and a jailbroken PS5
(nexHEN's ftpsrv on port 2121), on the LAN or from outside.

![Browse](docs/screenshots/browse.png)

## Get it / build it

```
dotnet publish src/Ferry.Desktop -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish/win-x64
```

→ `publish/win-x64/Ferry.exe` (one file, ~54 MB, no .NET install needed). Or run from source:
`dotnet run --project src/Ferry.Desktop`. Settings, sites, server users and the server certificate live in
`%AppData%\Ferry\`; saved passwords are encrypted with Windows DPAPI (`secrets.dat`, readable only by your
Windows account).

## Using it

- **Browse**: type a host (or pick a site) → Connect. Left = this PC, right = the server. Select files and
  press ⬆ / ⬇, or drag between the panes, or drop files from Explorer onto the server pane.
  F5 refresh · Del delete · F2 rename · Backspace up · Enter open. Existing files ask: replace / skip / keep both
  (with "do this for all").
- **Server**: add a user (name, password, shared folder), flip the switch on. The page shows the addresses
  to connect to (LAN and Tailscale) and the certificate fingerprint clients should see.
  Renaming a server user replaces the old account (the old name stops working).
- **Sites**: save connections; **+ PS5** fills in FTP / 2121 / anonymous / 1 connection.
- **Settings**: theme, files at the same time (1–4), default answer when a file exists.

### Always on (tray)

- **Server page → Always on**: *Start Ferry with Windows* starts Ferry hidden in the tray when you sign in and
  turns the server on (needs at least one user). *Keep running in the tray* makes the X button hide Ferry
  while the server or transfers are running; with nothing running, X quits.
- The tray icon is next to the clock — on Windows 11 it may be under the hidden-icons arrow (^).
  Click it to open Ferry; right-click for *Turn server on/off* and *Exit*.
- Only one Ferry runs per Windows user; opening it again brings the running one forward.
- Logs: `%AppData%\Ferry\logs\ferry.log` (rotated at 1 MB, 5 files, passwords and tokens masked).
- Start with Windows runs after you sign in, not before (no Windows service yet).

## Outside the house: phone → PC / 4090 → PS5 (Tailscale)

1. Install Tailscale on the PC that stays home (e.g. the 4090 rig) and on the phone/laptop, same account.
2. Phone → PC: start Ferry's server on the PC, connect from the phone to the PC's `100.x.y.z:2121`
   (shown on the Server page). Tailscale connections are trusted like home ones and the tunnel is encrypted.
3. Phone → PS5 from outside: on the home PC run
   `tailscale up --advertise-routes=192.168.1.0/24` (your LAN range), approve the route in the Tailscale admin
   page, then connect to the PS5's normal home IP on port 2121 from anywhere. No port-forwarding.

## Code layout

| Project | What |
|---|---|
| `src/Ferry.Core` | Everything except UI (below). |
| `src/Ferry.App` | Avalonia 12 UI shared by all platforms: view models (MVVM, no Avalonia types except in `Services/`), pages, dialogs. |
| `src/Ferry.Desktop` | Windows head: `Program.cs`, DPAPI secret store. |

Ferry.Core:

| Area | What |
|---|---|
| `Remote/` | `IRemoteFileSystem` + `FtpRemote` (FluentFTP, FTP/FTPS) + `SftpRemote` (SSH.NET). TLS certs / SSH host keys are pinned on first use; a changed key throws `FingerprintMismatchException`. |
| `Server/` | Ferry's own FTP/FTPS server: per-user root folder (path jail), PBKDF2 passwords, only trusted networks by default (`NetworkTrust`: arrival adapter + Windows network profile), TLS required for the rest, login throttling, resume (REST/APPE), kick. |
| `Storage/` | `IFileSystem`: the one way the server and the transfer queue touch local files (`LocalDiskFileSystem` on Windows; tests run the whole server on an in-memory one). Android storage plugs in here later. |
| `Transfer/` | Queue with N parallel connections, resume, auto-retry (5 attempts), pause/cancel, folder up/download. Downloads land as `*.ferrypart` until complete. Ferry only resumes data it wrote itself; an existing target waits in `NeedsDecision` until the user picks Overwrite / Skip / Rename. |
| `Sites/` | Saved sites; passwords go to an `ISecretStore` (DPAPI / Android Keystore in the app heads), never to JSON. |

## Run the tests

`dotnet test Ferry.sln` runs Ferry.Core.Tests and Ferry.App.Tests (view models against a real local server, plus
headless UI tests). `FERRY_SCREENSHOTS=<folder>` also renders the four pages into PNGs.


```
dotnet test
```

### SFTP integration tests (optional)

They need an SFTP server. A test-only one is in `tools/`:

```
python -m venv .venv && .venv\Scripts\pip install asyncssh
.venv\Scripts\python tools\sftp_test_server.py %TEMP%\sftproot 2222 tester rahsia123
set FERRY_SFTP_TEST=127.0.0.1:2222:tester:rahsia123
dotnet test
```

Without `FERRY_SFTP_TEST` the SFTP tests return early and print "SFTP tests skipped".

## Server defaults

- Control port **2121**, passive ports **40000–40100**. (Windows/Hyper-V often reserve ports in
  49152+; check yours with `netsh int ipv4 show excludedportrange protocol=tcp`.)
- Behind router port-forwarding, set `PassiveAddress` to your public IP so outside clients get it in PASV.
- Limits: 50 connections total, 10 per IP, 60 s to log in, a transfer with no progress for 90 s is aborted.
- **Who may connect** (decided by the network the connection arrived on, not just the address):
  - this PC (loopback) — always;
  - **home networks**: a private address arriving on a network Windows calls *Private* or *Domain*
    (Settings → Network → Network profile type). A *Public* network (café / hotel Wi-Fi) or one Windows
    can't classify is **not** trusted;
  - **Tailscale**: a 100.64.0.0/10 or fd7a:115c:a1e0::/48 address arriving on the Tailscale adapter.
  Everyone else is refused at connect (`421`, logged in Activity). Plain FTP is allowed only for the trusted
  ones; FTPS works for all of them.
- For access from outside, the easy and safe way is **Tailscale** (works behind CGNAT, nothing to
  port-forward). For plain router port-forwarding, set `"AcceptFrom": "Anywhere"` under `"Server"` in
  `%AppData%\Ferry\settings.json` (no UI switch on purpose), forward 2121 and 40000–40100, and use **FTPS** —
  plain FTP from outside is still refused.

## PS5

Just a normal FTP site: host = PS5 IP, port **2121**, protocol FTP, max connections **1**.

## Manual test checklist (real hardware)

- [ ] Laptop ↔ 4090 on the LAN: server on one, client on the other; 10 GB file up and down.
- [ ] Pause a 10 GB transfer at ~50 %, resume → completes, file identical (compare hashes).
- [ ] Pull the Wi-Fi mid-transfer → item retries, then "Retry failed" finishes it.
- [ ] FTPS from outside via Tailscale: first connect shows the fingerprint = the one on the Server page.
- [ ] PS5 site (+ PS5 preset): browse, upload a .pkg, download a save; note whether resume works (SIZE/APPE).
- [ ] PS5: open an **empty** folder (Ferry checks it exists with PWD/CWD; an error here = ftpsrv lacks them).
- [ ] PS5: browse while a transfer runs (Ferry uses 2 connections: browse + 1 transfer). Refused = needs a fix.
- [ ] PS5: switch the PS5 off while browsing → pane should show "Disconnected / Reconnect", not a hang.
- [ ] Server page: kick a session; turn TLS off → warning shows.
- [ ] Tray: server on → X hides to the tray (notice the first time) → tray icon opens it again → right-click Exit quits.
- [ ] Tray: server off and no transfers → X quits Ferry.
- [ ] Start with Windows ticked → sign out and in → Ferry is in the tray, server on, phone can connect.
- [ ] Move Ferry.exe to another folder, run it once → sign out/in → it still starts (Run entry repaired).
- [ ] Sign out of Windows while Ferry runs (with a transfer going) → sign-out is not blocked.
- [ ] Open Ferry twice → the second opens the first window instead of a new copy.

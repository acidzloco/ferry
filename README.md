# <img src="docs/ferry-logo.svg" width="104" align="center" alt="Ferry logo"> Ferry

Your PCs, phone and PS5 as ports on one live map: **drop a file on a device and a ferry carries it there**.
Underneath is a full **FTP/FTPS/SFTP client and FTP/FTPS server in one app**, with remote screen, for Windows,
Android and iPhone, on the LAN or from outside. The PS5 is a jailbroken one (nexHEN's ftpsrv on port 2121).

![Overview](docs/screenshots/overview.png)

**Every device sails its own ship.** Pick from 24, modelled for Ferry; a device that drops off gets sunk.

![A device drops off: its ship is sunk](docs/screenshots/fleet-battle.gif)

![The Shipyard](docs/screenshots/shipyard.png)

**Turn the phone sideways and it is a full-screen monitor of everything you own.** The display stays on.

![The map on a phone held sideways](docs/screenshots/phone-map-sideways.png)

| Browse | Remote screen | Light theme |
|---|---|---|
| ![Browse](docs/screenshots/browse.png) | ![Remote screen](docs/screenshots/screen.png) | ![Overview, light](docs/screenshots/overview-light.png) |

| Android: Home | Files | Remote screen (landscape) |
|---|---|---|
| ![Android home](docs/screenshots/android-home.png) | ![Android files](docs/screenshots/android-files-remote.png) | ![Android viewer](docs/screenshots/android-viewer.png) |

Android, more: [full map](docs/screenshots/android-map.png) · [Share → Ferry](docs/screenshots/android-share.png) · [phone storage](docs/screenshots/android-files-phone.png) · [queue](docs/screenshots/android-queue.png) ·
[settings](docs/screenshots/android-settings.png) · [Device check](docs/screenshots/android-device-check.png) ·
[add PS5](docs/screenshots/android-site-editor-ps5.png)

More: [Logbook](docs/screenshots/logbook.png) · [your own picture as the map](docs/screenshots/overview-own.png) · [Server](docs/screenshots/server.png) · [Sites](docs/screenshots/sites.png) · [Settings](docs/screenshots/settings.png) ·
AI helpers: [Settings](docs/screenshots/settings-ai.png) · [approval](docs/screenshots/ai-approval.png) · [Overview](docs/screenshots/overview-ai-on.png)

**New here? Start with the [user guide](docs/USER-GUIDE.md)** (PC setup, phone setup, remote screen, PS5 push, AI helpers,
troubleshooting).

## Ferry and Ferry Pro

Ferry is free and open source, and stays that way. **Ferry Pro** is a separate version the 3bros are building for people who
want more; it helps to keep the project going. This is how far it is (28 December 2026):

| | Ferry (free) | Ferry Pro |
|---|---|---|
| Files: FTP, FTPS, SFTP, drag onto the map | Yes | Yes |
| Remote screen with sound | up to 60 fps, Full HD | up to 60 fps, with a choice up to 4K *(being tested)* |
| Devices watching one PC at once | 2 | up to 8 *(being tested)* |
| Time limit | None | None |
| Chat with pictures, video and files | – | being tested |
| Voice and video calls | – | being tested |
| Camera during a remote screen session | – | being tested |
| Groups and group calls | – | planned |
| Source code | Public (MIT) | Private |

The free version has no chat, call or microphone code in it. In Pro, chats and calls go from device to device, over your own
network or Tailscale. Pro can't be bought or downloaded yet; news will be here.

**Our promise for the free version:** it stays free and MIT-licensed, and it keeps watching one PC from two devices at once.
We won't take features out of it to sell Pro.

## Why Ships on a Map?

Under the hood, Ferry is built for serious daily work: low-latency screen, app-window, and audio streaming over your own LAN or Tailscale mesh, up to 2 devices at once, and strict opt-in input control per session.

Most remote-desktop dashboards look like spreadsheets with green and red dots. Ferry takes a different turn on the surface: every connected device sails as its own ship across Borneo (`1 device = 1 ship`). Your main host PC can launch as a Soviet-style aircraft carrier with fighter jets on the ski-jump deck, a phone cruises alongside as a light warship, heavy 4K/backup links can fly an Oil Tanker (VLCC), and your PS5 can even sail on a Borneo *Rakit Buluh* or *Perahu Panjang*. Streaming ships sail their routes, idle devices dock at port, and any device that drops offline takes a cannon shot before respawning on reconnect.

All map art, routes, and ship sprites live in swappable theme packs under [`themes/borneo/`](themes/borneo/). Want to add a new hull, swap Borneo for your own coastline, or switch to a minimal flat theme? See [CONTRIBUTING.md](CONTRIBUTING.md) to open a PR without touching a single line of streaming or networking code.

## Get it / build it

```
dotnet publish src/Ferry.Desktop -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish/win-x64
```

```
dotnet publish src/Ferry.McpShim -c Release -r win-x64 -o publish/win-x64
```

→ `publish/win-x64/Ferry.exe` (one file, ~54 MB, no .NET install needed) and, for AI helpers, `ferry-mcp.exe` in the
**same folder** (one NativeAOT file, ~1.5 MB). Build with .NET SDK 10.0.405 or later (runtime 10.0.16, patched for
CVE-2026-111497); the shim's NativeAOT step also needs the Visual Studio C++ build tools ("Desktop development with
C++") and `vswhere.exe` on PATH. Or run from source:
`dotnet run --project src/Ferry.Desktop`. Settings, sites, server users and the server certificate live in
`%AppData%\Ferry\`; saved passwords are encrypted with Windows DPAPI (`secrets.dat`, readable only by your
Windows account).

## Ferry for Android (0.20.0, test build)

The phone app is a **client and, when the owner turns it on, a host**: Home (the live map and your devices), Files (Phone |
Remote), Queue and Settings, the PS5 browse preset and the remote screen viewer with sound and the monitor picker.
Control works both ways, off by default: the phone can control a PC (Settings → *Offer touch control when viewing a PC*,
and the PC must allow it for that session), and a PC can control the phone (below). It connects to Ferry on the PC (FTPS, key login for the screen), any FTP/FTPS/SFTP server and the PS5's
ftpsrv. Two host switches, both off by default: **Share from this phone** (an FTP server over one folder you grant it)
and **Share this phone's screen** (PC viewers see the phone's screen; with sound too — app playback through Android's
own AudioPlaybackCapture, never the microphone; Android asks for the RECORD_AUDIO permission at each screen-share start
and the screen itself only runs through the system "Start recording or casting" consent; optional remote control is off
for every new session and requires both enabling Ferry's Accessibility service in Android settings and turning on
**Allow control (this session)** while sharing). It has no Push and no AI
helpers and never records from a microphone. The camera is used for one thing, **Scan to pair a PC**: it runs only while
the scanner is open and its pictures are never saved or sent; a phone without a camera, or a refused permission, still
has *+ Add site*. Android 10 (API 29) or later, arm64.

**Build** (the one command; Android SDK and the `android` workload needed, see Prerequisites):

```
dotnet build src/Ferry.Android -c Release
```

→ `publish\android-0.20.0\Ferry-0.20.0.apk` and `Ferry-0.20.0.apk.sha256` (`<hex> *Ferry-0.20.0.apk`). Check it with
`certutil -hashfile publish\android-0.20.0\Ferry-0.20.0.apk SHA256` (or `sha256sum`). The test APK is signed with the
Android **debug key**; a later release key is yours and comes from environment variables, never from the repo.
`Ferry.Android` is not in `Ferry.sln`: `dotnet build/test Ferry.sln` keeps working without the Android workload.

**Install:** `adb install -r publish\android-0.20.0\Ferry-0.20.0.apk`, or copy the APK to the phone and open it
(allow "install unknown apps" for your file manager once). Sideload only; there is no store listing.

**Phone storage:** Files → ⋮ → *Add folder…* grants a folder through Android's picker (Download, DCIM, an SD card
folder; the grant survives restarts and can be removed in Settings). Settings → *All files access* → *Allow* adds
"Phone storage" (and SD cards) as whole disks while it is on. Downloads go to the folder chosen in Settings, else the
folder open in Files. A folder that can't resume a write (some cloud providers) restarts the file from 0 instead of
failing. A folder you revoke in Android's settings disappears from Files; its transfers fail with "Ferry no longer has
access to <folder>".

**Secrets on the phone:** site passwords live in `secrets.dat` sealed with an AES-256-GCM key in the Android Keystore
(never exportable); the remote-screen device key is a Keystore P-256 key (StrongBox when the phone has it). Backup and
device transfer exclude everything of Ferry's.

**Device check** (Settings → Device check) tests the parts the Windows tests can't reach, on your phone: the device key
(sign + verify), the secret store (seal + read back), storage (1 MiB write/read, resume or restart, rename, delete in a
granted folder), the video decoder (a bundled 320×240 clip in Ferry mint), sound (a 1 s 440 Hz tone at 20 %) and the
declared permissions. The [screenshot](docs/screenshots/android-device-check.png) is rendered on the PC with test fakes;
only your phone's run counts.

**Prerequisites (owner's machine):** .NET SDK 10.0.405+, `dotnet workload install android`, Android SDK at
`C:\Android\sdk` with `platforms;android-36` and `build-tools;36.0.0`, user env `ANDROID_HOME=C:\Android\sdk`, JDK 21
(`JAVA_HOME`, e.g. Temurin 21). No emulator needed.

## Ferry for iPhone (0.20.0, test build)

The same phone app: the live map, scan to pair, files both ways, and the remote screen with sound and touch control.
An iPhone **views and controls other devices; it does not share its own screen or files**. iPhone or iPad with iOS 16
or later. Downloads show in the Files app under *On My iPhone* → *Ferry*. iOS stops transfers soon after you leave
Ferry: they are paused, and you resume them in *Queue*.

It is not in the App Store. `Ferry.ipa` is built on GitHub's Macs (`.github/workflows/ios.yml`); install it from a PC
with a sideloading tool such as Sideloadly and your own Apple ID. With a free Apple ID, Apple lets it run for 7 days,
then you install it again. Check the file first: `certutil -hashfile Ferry.ipa SHA256`.

> 🎯 **Our goal: 100 customers, then iPhone gets more.** iPhone is a test build for now; Windows and Android come first.
> Past 100 Ferry Pro customers, the plan is to pay for Apple's developer program, so Ferry no longer has to be installed
> again every 7 days, and to put more work into the iPhone app. Want it sooner?
> [Buy the 3 bros a coffee](https://buymeacoffee.com/acidz) ☕

## Using it

### Pair your devices

No address, user name or password to type. On the PC: *Overview* or *Sites* → **Add device**.

- **Phone:** *Home* → *Scan to pair a PC*, point it at the code, *Pair*; then press **Allow** on the PC.
- **Another PC:** open *Add device* on both and choose one from the list on the other. The chosen PC shows a 6-digit
  number; type it on the other, then press **Allow** on the PC that showed it.

Each device gets its own account and key, so *Settings* → *Paired devices* → **Remove** cuts off a lost phone without
changing anyone's password. Ferry keeps the home and the Tailscale address of a paired device and uses the one that
answers, after its certificate proved it is that device. The code works once, for at most 5 minutes, and only while the
panel is open; it holds no password. Pairing itself works on the home network or over Tailscale, never from elsewhere.

**Network check** in the same panel says what keeps others out: sharing that is off, a network Windows calls *Public*,
or Windows Firewall. **Allow…** adds rules for this `Ferry.exe` (home networks and Tailscale only) and switches off
rules that block it. That button is the only place where Ferry asks for administrator rights, and Windows shows its own
prompt. *Check* on a saved device tests a real connection and names the likely cause when it fails.

- **Overview** (the start page): a live map. Every saved device is a port, this PC is one too, and each file under way is
  a ferry at its real percentage. **Drop files or folders on a device** (its port, picture or tile) and Ferry sends them:
  no connecting, no choosing a path. They land in a `Ferry` folder there (*Dropped files go to* in the site editor);
  existing files ask first. **Ferry only stores what it receives: it never opens or runs it.** After you view a device's
  screen, its last picture stays on the map until Ferry closes (in memory only, never saved).
  **Edit map** moves the ports or uses your own picture instead of Malaysia.
- Below the map, a tile per connected device: **Files** opens it in Browse, **Screen** opens Ferry's viewer, **Play**
  starts Moonlight (PC) or an installed PS5 remote-play app — chiaki-ng, Orbit Play, PXPlay or PS Remote Play
  (greyed out with a hint if none is; a small **▾** next to Play picks which one when more than one is installed,
  Orbit Play is opt-in only).
  *Connected* means Ferry reached it a moment ago: files or a session in use, LAN discovery, or its port answered (no
  login; only LAN and Tailscale addresses are tried, only while the page is open). A PS5 is never tried, because it
  serves one connection: it shows *Connected* only while Browse or Push is using it.
- **Browse**: type a host (or pick a site) → Connect. Left = this PC, right = the server. The path is
  clickable (✎ to type one: Enter goes, Esc cancels). Select files and press ⬆ / ⬇, hover a row for its
  **Send** / **Get** / **Open** button, or drag between the panes, or drop files from Explorer onto the server pane.
  F5 refresh · Del delete · F2 rename · Backspace up · Enter open. Existing files ask: replace / skip / keep both
  (with "do this for all").
- **Server**: add a user (name, password, shared folder), flip the switch on. The page shows the addresses
  to connect to (LAN and Tailscale) and the certificate fingerprint clients should see.
  Renaming a server user replaces the old account (the old name stops working).
- **Sites**: save connections with a device kind (PC / PS5 / Phone / Other); **+ PS5** fills in
  FTP / 2121 / anonymous / 1 connection. *View screen* is offered for PC and Other only.
- **Shipyard**: all the ships of the theme. Choose a device, press a ship: the map shows it at once and remembers it.
  *Default for this kind* goes back to the theme's choice.
- **Logbook**: who connected, when, which files moved, who had control and who was refused, newest first. It is kept on
  this PC only (`logbook.jsonl`, 512 KB at most, the oldest lines go first) and never holds passwords, share codes, typed
  keys, window titles or file contents. PS5 push and AI helpers keep their own records. *Clear* empties it.
- **Settings**: theme, files at the same time (1–4), default answer when a file exists, and **AI helpers** (below).

### Always on (tray)

- **Server page → Always on**: *Start Ferry with Windows* starts Ferry hidden in the tray when you sign in and
  turns the server on (needs at least one user). *Keep running in the tray* makes the X button hide Ferry
  while the server or transfers are running; with nothing running, X quits.
- The tray icon is next to the clock — on Windows 11 it may be under the hidden-icons arrow (^).
  Click it to open Ferry; right-click for *Turn server on/off* and *Exit*.
- Only one Ferry runs per Windows user; opening it again brings the running one forward.
- Logs: `%AppData%\Ferry\logs\ferry.log` (rotated at 1 MB, 5 files, passwords and tokens masked).
- Start with Windows runs after you sign in, not before (no Windows service yet).

## Use it fairly

Ferry is for your own devices, and for people who know and agree. It is not for spying: do not set it up on somebody
else's device without telling them. In many places that is also a crime. Ferry shows a notice while a screen is watched,
has no hidden mode, and we will not add one.

**Think someone watches your PC?** Look for Ferry near the clock, open *Remote screen*, set *Mode* to *Off*, and remove
every device under *Allowed devices*. The *Logbook* shows who connected, unless somebody cleared it.

## Remote screen

Watch another PC's screen from Ferry on a PC or phone — view only unless the host allows control **for that session**.
A PC's owner can choose *Auto-allow control for allowed devices*, for a PC nobody sits at; it is off until they turn it on.
The viewer may pick a monitor if the host lets it.
Built in, nothing else to install: Windows' own screen capture (DXGI) and H.264 (Media Foundation; the GPU
encoder when there is one).

**On the PC to be viewed (host): Remote screen page**

- **Mode**: *Off* (default; nothing listens) · *Ask every time* (every viewer signs in, then you click
  Allow once / Always allow this device / Deny) · *Only my allowed devices* (devices you chose "Always allow"
  for come straight in; anyone else still has to be allowed by you). No answer within 30 s = Deny.
- **Who can sign in**: a Ferry user of this PC (the same users as the FTP server), or a **share code**.
- **Share code**: *New share code* gives 6 digits for a guest without a Ferry user. One use, 5 minutes,
  burnt after 3 wrong tries, cancelled when you switch Off; you still allow the guest. Codes are never saved or logged.
- **Allowed devices**: the devices you chose to always allow. *Remove* makes one ask again (and cuts it off
  if it is watching); *Rename* changes how it is listed.
- While someone watches, a small always-on-top notice in the corner says who, with **Stop sharing** (also when
  an allowed device came in without asking); the tray tooltip says it too, and the tray menu has *Stop screen
  sharing*. The page shows who, from where and since when. Up to 2 devices can watch at once, with no time limit.
- Connections that haven't signed in are limited (3 per address, 8 in all); an unanswered connection can't
  take a viewer's place.
- **Share**: all monitors (side by side, as Windows arranges them) or one monitor. **Port** 2122 (FTP uses 2121).
- **Viewer may choose monitor** (saved, off by default; only while sharing *All monitors* — your choice is the limit):
  the viewer gets a picker (all monitors or one) in its window. Untick it, or pick one monitor yourself, and the
  picture follows your choice again. The log notes each switch.
- **Allow control for this session** (on the live-session card, only when the viewer can take control): the viewer
  uses this PC's mouse and keyboard. With several viewers there is one switch for each, by name. While you share a
  single app window, clicks and keys go to that app only. **Off at the start of every session**, unless the owner of this PC turned on *Auto-allow control for allowed devices* (off by default, paired devices only; phones do not have it). While it is
  on, the corner notice and tray say "*Laptop* is controlling your mouse and keyboard — Ctrl+Alt+F12 stops", with a
  **Stop control** button. Drag the notice out of the way, or press **–** to make it small; it can't be hidden while
  someone watches, and opens again when somebody new watches or gets control. **Ctrl+Alt+F12** on this PC stops it at once, as do Stop control, Stop sharing, a locked
  screen (allow again after unlocking) and the session ending. Your own mouse wins: for ½ s after you move it, the
  viewer's moves and clicks are dropped. Keys held by the viewer are lifted when control stops or the viewer leaves (no
  stuck Ctrl). Not reachable: Ctrl+Alt+Del, UAC prompts, the sign-in screen and windows of programs running as
  administrator (Windows blocks injected input there). The log says when control started and stopped, never what was
  typed. AI helpers never get input control.
- **Trusted networks only**: this PC, your home network and Tailscale can ask; anything else is refused,
  even if the FTP server is set to accept from anywhere. From outside, use Tailscale (section below).
- Locked screen, UAC prompts and the sign-in screen are never shown. A short one is waited out (the viewer
  keeps the last picture, dimmed, with *Host screen locked — waiting…*); if the screen stays unavailable for
  30 s (locked, signed out, the shared monitor unplugged) the session ends and the viewer is told why. An older
  Ferry on either side still works; it just shows no locked note.

**On the viewing PC: Sites → View screen**

Save the host as a site (its FTP login is reused; *Screen port* in the site editor if the host doesn't use
2122), then **View screen**. The first time, check the
certificate fingerprint against the host's Server page; it is remembered for that site. If the host doesn't
know this device yet you sign in (Ferry user or share code), then wait for the host to allow. The window
shows fps, Mbit/s and lag; *Refresh* asks for a fresh full picture; closing it ends the session.
If the host lets you choose, a **monitor picker** sits in the header. When the host allows control, a chip says
*Control on*: point into the picture and the host's mouse and keyboard follow (clicks in the black bars do nothing;
keys go to the host only while the pointer is over the picture). Win key, Alt+Tab and Ctrl+Alt+Del stay with your own
PC. Switching to another window lifts any keys you were holding on the host.

**Sound (optional, off by default)**

- Host: Remote screen page → **Share sound (what this PC plays)** — *Viewers hear this PC's speakers/headphones
  output. Never the microphone.* It is saved, and turning it on or off takes effect at once, even mid-session.
- While it is on, the approval says "… wants to view your screen **with sound**", and the corner notice / tray say
  "… is viewing your screen · with sound" while sound is actually being sent. A viewer on an older Ferry gets the
  picture only.
- Viewer: the sound plays in step with the picture ("sync wins": it waits for its picture, at most 400 ms; past that
  it runs slightly ahead and the log says so). The header has a **Mute** button (remembered per site; a new site
  starts unmuted), a **Sound level** slider 0–200 % next to it (remembered per site, 100 % = unchanged, soft limiter
  above 100 %, double-click = 100 %; not Mute) and the status line reads e.g. "sound 60 ms behind". No sound device on the viewer → the picture
  still streams and the status says "no sound device".
- Locked screen / UAC: the sound stops with the picture. Plugging in headphones on the host mid-session moves the
  capture to them. Sound goes over the same encrypted connection as the picture (Opus, 128 kbit/s); nothing is saved.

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
| `src/Ferry.Screen` | Remote screen, portable (no Windows or Avalonia types; the Android viewer reuses it): TLS + length-prefixed protocol, device keys (ECDSA P-256 signing a fresh 32-byte nonce bound to the host certificate fingerprint), share codes, allowed devices, `ScreenServer` (host) and `ScreenClient` (viewer). |
| `src/Ferry.Screen.Windows` | Windows capture and codecs (Vortice, MIT): DXGI Desktop Duplication per adapter/output, cursor, scaling, NV12, Media Foundation H.264 encode (GPU first, software fallback) and decode. |
| `src/Ferry.Desktop` | Windows head: `Program.cs`, DPAPI secret store, plugs the Windows screen capture/decoder into the app; the AI helpers pipe (`McpPipeHost`, current user only) and process lookup. |
| `src/Ferry.McpShim` | `ferry-mcp.exe`: what an AI program starts; pumps its stdin/stdout to Ferry's pipe. No other code. |
| `src/Ferry.Mobile` | The phone UI (Avalonia, `net10.0`, no Android types): shell with Back handling, sheets instead of dialogs, Home/Files/Queue/Settings/Device check pages, the viewer with pinch-zoom; `IPlatform` is what the head supplies. Tested headless on Windows. |
| `src/Ferry.Android` | Android head (`net10.0-android`, not in `Ferry.sln`): activity, manifest, Keystore sealer and device key, Storage Access Framework documents, MediaCodec decoder, AudioTrack output, the dataSync transfer service. Thin glue behind `Ferry.Mobile`'s interfaces. |
| `tools/ScreenHarness` | Manual tool: `--monitors`, `--pattern` (encoder benchmark on a synthetic picture), `--capture` (real screen, owner only, prints a warning). Never run by tests. |

Ferry.Core:

| Area | What |
|---|---|
| `Remote/` | `IRemoteFileSystem` + `FtpRemote` (FluentFTP, FTP/FTPS) + `SftpRemote` (SSH.NET). TLS certs / SSH host keys are pinned on first use; a changed key throws `FingerprintMismatchException`. |
| `Server/` | Ferry's own FTP/FTPS server: per-user root folder (path jail), PBKDF2 passwords, only trusted networks by default (`NetworkTrust`: arrival adapter + Windows network profile), TLS required for the rest, login throttling, resume (REST/APPE), kick. |
| `Storage/` | `IFileSystem`: the one way the server and the transfer queue touch local files (`LocalDiskFileSystem` on Windows; tests run the whole server on an in-memory one). On the phone: `SafFileSystem` (a granted folder through `ISafDocuments`) and `CompositeFileSystem` (granted folders + disks under one tree; rejects `..`, control characters and absolute paths inside `saf:` paths). |
| `Transfer/` | Queue with N parallel connections, resume, auto-retry (5 attempts), pause/cancel, folder up/download. Downloads land as `*.ferrypart` until complete. Ferry only resumes data it wrote itself; an existing target waits in `NeedsDecision` until the user picks Overwrite / Skip / Rename. |
| `Sites/` | Saved sites; passwords go to an `ISecretStore` (DPAPI / Android Keystore in the app heads), never to JSON. |
| `Ai/` | AI helpers: reach (`AiReach`, `JailedFileSystem`), the nine MCP tools (`AiHelpers`, `McpBinding`), approvals, idempotency, destination locks, who is calling (`AiClientResolver`), sessions and the kill switch (`AiHelpersHost`), audit. |

## Run the tests

`dotnet test Ferry.sln` runs Ferry.Core.Tests, Ferry.Screen.Tests, Ferry.App.Tests (view models against a real local
server, plus headless UI tests) and Ferry.Mobile.Tests (the phone UI headless at 412×915, phone storage on fakes,
transfers against a loopback server). `FERRY_SCREENSHOTS=<folder>` also renders the pages into PNGs (the phone pages as
`android-*.png` at 2.625×), off-screen.
Remote screen tests use synthetic pictures only; they never capture the desktop. The codec tests run on the GPU
encoder when there is one, and always on the software one. `FERRY_SOAK=1` adds a 5-minute loopback soak
(`FERRY_SOAK_MINUTES` to change it): viewers connect, stream and leave over and over; handles and memory must stay flat.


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

Remote Play on the console (offline activation with Elf Arsenal, chiaki-ng pairing, the save-data trap and the
PIN `curl` commands): **[docs/PS5-REMOTE-PLAY.md](docs/PS5-REMOTE-PLAY.md)**. Ferry's **Play** button only starts
a PS5 remote-play client you already have installed — chiaki-ng, Orbit Play, PXPlay or PS Remote Play (no code or
binaries bundled — see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)). With two or more installed, a small **▾**
next to **Play** picks which one; the choice is remembered (`Ps5PlayApp` in `settings.json`, default `Auto` =
chiaki-ng, then PXPlay, then PS Remote Play). Orbit Play is opt-in only: `Auto` uses it just when nothing else is
installed. If the chosen app is uninstalled, Play falls back to `Auto` and the tooltip says what will start.

A PS5 site is an FTP site with the **PS5** preset: host = PS5 IP, port **2121**, protocol FTP, max connections **1**.
The console's FTP server (ftpsrv) serves one client at a time, so for a PS5 site Ferry uses **one connection in all**:
Browse, its transfers and Push take turns. While someone else has it, Browse shows *PS5 busy: pushing x.pkg (34%)*
(a status, not an error) and continues when it's free; Browse lets the connection go after 10 s without use.
Push keeps its connection from one staged file to the next (one login for a whole folder); if Browse is waiting, Push
finishes the file it is on, lets go, and Browse gets its turn before the next file.

### PS5 push (stage-and-push)

Put files in the PS5's **staging folder** on this PC and Ferry sends them to the console when it is on.

- Each PS5 site has a staging folder (default `C:\FerryStaging\<site name>`, created when you save the site) and a
  target folder on the console (default `/data/ferry`, created once if missing). Push is **off** until you tick it
  (Sites → edit, or the Push box on the PS5 card). *Verify by reading back* is optional and slow.
- The PS5 card shows the state: *All sent*, *3 waiting · pushing x.pkg 34%*, *PS5 offline — 3 waiting*,
  *PS5 not answering (busy?)*, *Login refused — check the site*, *Target folder problem: …*, *Push off*.
  **Open staging folder**, **Rescan now** (look again now, retry a fixed target folder) and, for uploads that stopped
  part-way, **Push anyway**.
- A file is pushed once it has been unchanged for 5 s and nothing else has it open. Partial files (`*.ferrypart`,
  `*.tmp`), dot-files and dot-folders, hidden+system files and links are never pushed.
- Upload from your phone straight into the staging folder: add a Ferry server user whose folder is (or contains) the
  staging folder; the Server page marks it *→ PS5 name*. A phone upload is pushed only after it **completes**; one that
  stops part-way is held until it finishes or you press *Push anyway*.
- PS5 off: Ferry checks it (connect + greeting within 2 s) every 10 s, then 30 s, then 60 s — back to 10 s when a new
  file is staged. One log line per change.
- Resume: an interrupted push of the same file version continues where it stopped (APPE). A file Ferry pushed in an
  earlier version is replaced. A file already on the PS5 that Ferry didn't put there is left alone: same size counts
  as sent; otherwise the Transfers list asks **Overwrite / Skip** in the row.
- Ferry never deletes staged files. What was sent is kept in `%AppData%\Ferry\push\<site id>.json` (names, sizes,
  times and the PS5 folder they went to — no contents). Cancel on a push row is remembered for that version of the file;
  a push that failed shows on the card (*1 failed*) and is tried once more the next time Ferry starts.

## AI helpers (MCP)

AI programs on this PC — Claude Code, Claude Desktop, anything that speaks MCP — can use Ferry to **list** folders and
sites you chose and **queue transfers**, and they ask you before every change. They can't read file contents, run
commands, see or control the screen, or reach anything you didn't add.

- **Off by default.** Settings → AI helpers → On. While off (and after *Stop AI helpers*) there is nothing to connect
  to: no pipe, no port. The switch is remembered.
- **Connect a program** — Claude Code, once, in a terminal (Settings shows the exact line with your path):
  `claude mcp add ferry -- "C:\path\to\ferry-mcp.exe"`. Other apps: `{"mcpServers": {"ferry": {"command":
  "C:\\path\\to\\ferry-mcp.exe"}}}`. `ferry-mcp.exe` sits next to `Ferry.exe` and only passes bytes to Ferry's
  pipe (current Windows user only); with Ferry closed or AI helpers off it says so and exits.
- **First connect:** Ferry shows the program's full path (and what it calls itself) and asks Allow / Deny; Allow is
  remembered by that path — a program at another path asks again. *AI programs you allowed* lists them, with
  **Forget**. This is **identification, not a password**: any program running as you can open the pipe; what protects
  you is the reach below and the question before every change.
  Some AI programs give up connecting after ~30 s; if you answered after that, just let it retry — it is remembered.
- **Reach starts empty.** *Folders an AI may use*: none until you add one, each **read-only** until you untick it
  (Documents/profile/system folders and OneDrive are refused, like server shares). Sites: tick *AI helpers may use this
  site* in the site editor and choose its one folder (a PS5 suggests its Push target). Quick Connect is never reachable.
- **Every change asks.** Upload, download, new folder, rename, delete: one popup per request, showing who asks, from
  where to where, how much, and what will be left out or asked again. **Deny is the default** (Enter and Esc deny),
  Allow works after 1.5 s, and with no answer it denies after 60 s on screen. *Deny & disconnect* also ends that
  program's session. An Allow covers exactly that request — no "allow all". A file that changes after you allowed it is
  not sent (*changed since approval*).
- **Its transfers** show in the Transfers list as *AI: claude.exe → Box*; an existing file is answered in the row
  (Overwrite / Skip). If you and an AI aim at the same file, the second one waits (*waiting: claude.exe is writing
  this*) and your row can **Cancel AI's transfer**. PS5: AI helpers share the one connection with Browse and Push.
- **Kill switch:** *Stop AI helpers* on the Overview card or in the tray menu ends every AI session, cancels every AI
  transfer and turns AI helpers off.
- **Log:** `%AppData%\Ferry\logs\ai-helpers.log` — every connect, tool call, answer and switch (no contents, no
  passwords); changes in local folders also go to `server-writes.log`, like the FTP server's.

## Manual test checklist (real hardware)

- [ ] Laptop ↔ 4090 on the LAN: server on one, client on the other; 10 GB file up and down.
- [ ] Pause a 10 GB transfer at ~50 %, resume → completes, file identical (compare hashes).
- [ ] Pull the Wi-Fi mid-transfer → item retries, then "Retry failed" finishes it.
- [ ] FTPS from outside via Tailscale: first connect shows the fingerprint = the one on the Server page.
- [ ] PS5 site (+ PS5 preset): browse, upload a .pkg, download a save; note whether resume works (SIZE/APPE).
- [ ] PS5: open an **empty** folder (Ferry checks it exists with PWD/CWD; an error here = ftpsrv lacks them).
- [ ] PS5: browse while a transfer runs → *PS5 busy: transferring x (n%)*, then the listing (one connection in all).
- [ ] PS5: switch the PS5 off while browsing → pane should show "Disconnected / Reconnect", not a hang.
- [ ] PS5 card Play: with chiaki-ng + Orbit Play both installed the ▾ next to Play lists both (Orbit Play opt-in);
      pick Orbit Play → Play starts `OrbitPlay.exe`; restart Ferry → still Orbit Play; uninstall it → Play falls
      back to chiaki-ng and the tooltip names it.
- [ ] Server page: kick a session; turn TLS off → warning shows.
- [ ] Tray: server on → X hides to the tray (notice the first time) → tray icon opens it again → right-click Exit quits.
- [ ] Tray: server off and no transfers → X quits Ferry.
- [ ] Start with Windows ticked → sign out and in → Ferry is in the tray, server on, phone can connect.
- [ ] Move Ferry.exe to another folder, run it once → sign out/in → it still starts (Run entry repaired).
- [ ] Sign out of Windows while Ferry runs (with a transfer going) → sign-out is not blocked.
- [ ] Open Ferry twice → the second opens the first window instead of a new copy.

### PS5 push on the real console

- [ ] New PS5 site: staging folder defaults to `C:\FerryStaging\<name>` and exists after Save; target `/data/ferry`.
- [ ] Tick Push, drop a .pkg in the staging folder → card *1 waiting · pushing …%* → *All sent*; file on the PS5 at
      `/data/ferry` with the same size (and hash, with Verify on).
- [ ] Server user rooted at the staging folder (Server page shows *→ PS5 name*); upload a file from the phone → pushed
      only after the phone's upload finishes.
- [ ] Kill the phone's Wi-Fi mid-upload → card lists it under *upload stopped part-way*; not pushed; *Push anyway* sends it.
- [ ] Console off (rest mode / off) → *PS5 offline — N waiting* within ~2 s of the first try; activity log has one
      line, not one per retry.
- [ ] Console back on → push starts by itself within 10–60 s (or at once with *Rescan now*).
- [ ] Browse the PS5 during a push → *PS5 busy: pushing x.pkg (n%)*, then the listing; never two connections.
- [ ] Pull the network cable mid-.pkg → item retries; after reconnect it **resumes** (APPE) — compare hashes.
- [ ] Put a different file with the same name on the PS5 first → the Transfers row asks Overwrite / Skip; Skip leaves it.
- [ ] Close Ferry mid-.pkg → reopen → the push resumes; the PS5 is not left with a stuck session.

### AI helpers (real use)

- [ ] AI helpers off → `claude mcp add ferry -- "…\ferry-mcp.exe"` → Claude Code reports Ferry isn't running/AI helpers off.
- [ ] Turn on → Claude Code connects → first-connect popup shows Claude's real path → Allow; Settings lists it; reconnect
      doesn't ask again; Forget → next connect asks again.
- [ ] Ask Claude to list a PS5 AI folder **while Push runs** → listing arrives after the current file; never two
      connections to the PS5 (console's ftpsrv shows one client).
- [ ] Ask Claude to upload a file → exactly one popup → press Enter → denied, nothing written, Claude is told "denied".
- [ ] Ask again → Allow (after 1.5 s) → row *AI: claude.exe → …* → done; `server-writes.log` / `ai-helpers.log` have it.
- [ ] Start a big AI download, press **Stop AI helpers** in the tray mid-transfer → transfer cancelled, no `.ferrypart`
      left, AI helpers off in Settings, Claude can't reconnect.

### Remote screen (real hardware)

- [ ] Harness, on the host, by you: `dotnet run --project tools/ScreenHarness -- --monitors`, then
      `-- --capture 10 shot.bmp` (prints a warning, waits 5 s, captures YOUR screen; delete the file after).
- [ ] 4090 → laptop on the LAN: host *Ask every time*, laptop Sites → View screen → fingerprint matches the
      host's Server page → sign in → Allow once → picture within ~2 s; check the fps / Mbit/s / lag line.
- [ ] All monitors vs one monitor (change *Share* while watching → the picture switches).
- [ ] Win+L for a few seconds → picture comes back by itself; stay locked > 30 s → viewer told "screen can't be shown".
- [ ] Unplug (or turn off) a monitor on the host while watching → picture keeps going / recovers.
- [ ] Deny → viewer says "The host declined." Do nothing for 30 s → the same (timeout = Deny).
- [ ] Always allow this device → reconnect → no prompt in *Only my allowed devices*, but the corner notice + tray tooltip
      show it (also with Ferry hidden in the tray). Remove it mid-stream → viewer is cut off.
- [ ] Share code on a second device: wrong code 3 times → code is burnt; new code works once only.
- [ ] Stop sharing from the page and from the tray; turn mode Off mid-stream → viewer told, nothing listens on 2122.
- [ ] Tailscale from outside (phone hotspot): laptop → 4090's `100.x.y.z` works; the same from a non-Tailscale address is refused.

### Remote screen v2: picker + control (real hardware)

The 18-step two-PC checklist (host = Trading PC, viewer = Laptop) is in
[the v2 plan](docs/superpowers/plans/2026-12-18-remote-screen-v2.md#owner-checklist--real-two-pc-setup-host--trading-pc-viewer--laptop):
picker, cursor shape, no input before Allow, navigation keys, no stuck Ctrl, control off on reconnect, Ctrl+Alt+F12,
host mouse priority, lock, old 0.11 peers both ways, phone picker without control, black bars.

### Remote screen sound (real hardware)

- [ ] Harness, on the host, by you: `dotnet run --project tools/ScreenHarness -c Release -- --sound 20` with nothing
      playing for 10 s, then a video for 10 s → prints callbacks / silent buffers / packets / peak dBFS per second and
      the mean Opus encode time (target < 2 ms per 20 ms frame). Silence must send 0 packets. Nothing is recorded.
      `-- --speaker-check` opens the default output and plays 1 s of silence (and says whether it follows the
      default device).
- [ ] Share sound on → YouTube on the host (someone talking on camera) → lips and voice line up on the viewer; the
      status line says "sound … ms behind" (about 60–100); while nothing plays on the host it says "no sound coming in".
- [ ] MT5 alert on the host → heard on the viewer.
- [ ] Plug headphones into the host mid-session → sound follows (log: "sound device changed"), picture unaffected.
- [ ] Win+L with sound playing → sound stops with the picture; unlock → both come back together.
- [ ] Switch *Share sound* off mid-session → sound stops, the corner notice drops "· with sound"; on again → back.
- [ ] Viewer Mute → silent at once; close and reopen the site → still muted; another site → unmuted.
- [ ] Host Windows volume low → viewer Sound level 200 % is clearly louder, a loud song doesn't crackle; 100 % sounds
  like before; close and reopen the site → same level; another site → 100 %. Phone: same, volume keys still work.
- [ ] Viewer PC with its speakers disabled (no output device) → picture streams, status says "no sound device".
- [ ] Unplug or plug headphones on the viewer mid-session → sound moves to the new default device, picture unaffected.
- [ ] Watch with sound for 2 hours (clock drift between the PCs) → still audible and the status stays "… ms behind".

### Map and dropping (real devices)

- [ ] Drop a file from Explorer on the phone's port (phone: Settings → Share from this phone → Start) → a ferry leaves, the
      percentage matches Queue, the file is in `Ferry` on the phone. Drop it again → Ferry asks.
- [ ] The same with a folder, and on a second PC. Turn that PC's server off → Ferry says so and queues nothing.
- [ ] Drop on the PS5 with Push on, then with Push off → it arrives; never two connections on the console.
- [ ] Edit map → own photo → Done → restart Ferry → still there. Back to Malaysia → the ports are where they were.

### Pairing (real devices)

- [ ] Phone, home Wi-Fi: scan → *Pair* → *Allow* on the PC → files and screen both work, nothing typed.
- [ ] The first scan asks for the camera. Refuse it → Ferry offers to set the PC up by hand. The camera indicator of
      Android goes off as soon as the code is read, on Back, and when you leave Ferry.
- [ ] Two PCs: choose, type the number, *Allow* → each shows the other on its map. A wrong number says so.
- [ ] *Deny*, and closing the panel half-way → nothing new under Paired devices, Users or Sites on either side.
- [ ] Phone on mobile data with Tailscale on both → the same device connects; back home it uses the home address.
- [ ] A PC whose firewall blocks Ferry → the check says so → *Allow…* → one Windows prompt → the other device gets in.
- [ ] *Remove* the phone while it downloads → the download stops, and it can't come back without pairing again.

### Android (on the phone)

1. Install: `adb install -r Ferry-0.20.0.apk` (or copy and open the APK). First run, no crash, portrait.
2. Settings → Device check: all six pass (restart once for item 2).
3. Add the PC (FTPS) → trust prompt → browse → download a 1 GB file to a granted folder; kill Wi-Fi halfway →
   resumes. Upload a folder back. Same with SFTP to a server you have.
4. All files on → "Phone storage" appears → download there; All files off → it disappears.
5. Add the PS5 (FTP 2121) → browse `/data`, download a small file, upload one, rename, delete.
6. Screen: 4090 host → first time asks password/share code → host popup → Always allow → stream; close and reopen
   → no prompt (key login). Rotate. Pinch-zoom. Lock the PC → "Host screen locked — waiting…".
7. Sound: host sound on → hear it in step; mute → reopen → still muted; another app's sound takes focus → mutes.
8. Background: start a 1 GB download, screen off → notification shows progress, completes. Viewer → home →
   host shows the viewer left.
9. `aapt2 dump permissions` on the APK → only the listed permissions: the screen host's FOREGROUND_SERVICE_MEDIA_PROJECTION and RECORD_AUDIO (AudioPlaybackCapture, never a microphone) and CAMERA (the pairing scanner, only while it is open) are there, never FOREGROUND_SERVICE_CAMERA or FOREGROUND_SERVICE_MICROPHONE.
10. Back: viewer → closes the session; Files in a folder → up one; Files at the top → Home; full map → Home; Home → Ferry exits, no hang.
11. A PS5 site made on the phone opens on the PC with Push off and Browse working; the PC asks for a staging folder
    before Push can be turned on.
12. Case-only clash: Download has `img_0001.jpg`, download `IMG_0001.JPG` → Ferry asks Overwrite/Skip/Rename (no
    `IMG_0001 (1).JPG`).
13. SD card: grant a folder on it, start a transfer, take the card out → item fails "Ferry no longer has access to …",
    the folder leaves Files; card back in → it returns.
14. Settings → Forget a folder while a transfer into it runs → item fails with the access message, no crash.
15. A cloud folder (Drive / Nextcloud) as the download folder: download, kill Wi-Fi halfway → restarts from 0 and the
    file in the cloud app is complete. Android 16 phone: Back on Home (predictive Back) exits cleanly.
16. Gallery → Share → Ferry: one photo, then ten → pick the PC → all arrive in its `Ferry` folder with their names.
    Press Back twice while ten big ones are on their way → they still finish.
17. Files → Phone: long-press a file, move it up onto a device in the strip → it arrives. Scrolling still works.
18. Home with a big transfer for 10 minutes → the ferry moves with the percentage; the phone stays cool.

## Credits

Built with **3bros** (Claude, Gemini, DeepSeek).

The PS5 **Play** buttons only start a client you already installed — credit to their makers:
[chiaki-ng](https://github.com/chiaki-ng/chiaki-ng), [PXPlay / PSPlay](https://github.com/streamingdv/PSPlay-Application-Hosting),
[Orbit Play](https://github.com/saawant12/orbit-play-ps5) and Sony's PS Remote Play. Ferry bundles no code, binaries or
logos from them (see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)).

## Support

Ferry is free and open source, a hobby project. If you like it, you can
[buy the crew a coffee](https://buymeacoffee.com/acidz). Welcome, never needed.

## License

MIT — see [LICENSE](LICENSE). Third-party components keep their own licences; see
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

You can change Ferry and share your own version. Please give it its own name and icon: see the
[name and logo policy](TRADEMARK_POLICY.md). Improvements are welcome back here: see [CONTRIBUTING.md](CONTRIBUTING.md).

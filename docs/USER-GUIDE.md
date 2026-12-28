# Ferry — user guide

Ferry moves files between your PCs, your phone and a jailbroken PS5, shows a PC's screen (with sound) on another PC
or on the phone, pushes games to the PS5 when it is on, and lets AI programs on your PC queue transfers — always asking
you first. This guide is the "how do I…" version; the [README](../README.md) has every detail.

Contents: [1. PC setup](#1-pc-setup) · [2. Phone setup](#2-phone-setup) · [3. Remote screen](#3-remote-screen) ·
[4. PS5 push](#4-ps5-push) · [5. AI helpers (MCP)](#5-ai-helpers-mcp) · [6. Troubleshooting](#6-troubleshooting)

> Screenshots are rendered by Ferry's tests with demo data (made-up names and addresses), never from a real desktop.

---

## 1. PC setup

![Overview](screenshots/overview.png)

1. **Run Ferry.** `Ferry.exe` is one file; put it anywhere (for example `C:\Tools\Ferry\`). Settings, sites and the
   server certificate live in `%AppData%\Ferry\`. Saved passwords are encrypted for your Windows account only.
2. **Make a server user** — *Server* page → *Add user*: a name (for example `ferry`), a password, and the folder this
   user may use. Use a folder made for sharing (for example `C:\FerryShare`), not your Desktop or user profile —
   Ferry refuses whole drives, system folders and its own folder.
3. **Turn the server on** (the switch at the top). The page shows:
   - the **addresses** to connect to: your LAN address (for example `192.168.1.20`) and, with Tailscale, a `100.x.y.z`
     address; the port is **2121**;
   - the **certificate fingerprint** — the phone shows the same one the first time it connects with FTPS. Check they
     match.

   ![Server page](screenshots/server.png)
4. **Always on (optional)** — *Server* page → *Always on*: *Start Ferry with Windows* (starts hidden in the tray with
   the server on) and *Keep running in the tray*. The tray icon may be under the ^ arrow next to the clock.
5. **Connect your devices** — *Overview* → **Add device**. A phone scans the code (section 2). For another PC, open *Add
   device* on both, choose the other one from the list, type the 6-digit number it shows and press **Allow** there. That
   is all: no address, user or password. If *Network check* in that window shows an orange dot, press its button; *Allow…*
   for Windows Firewall brings up one Windows prompt. A PS5 or a server without Ferry is set up by hand (same window, or
   *Sites*). A lost device: *Settings* → *Paired devices* → **Remove**.

   Then **drop files or folders on
   it** on the **Overview** map. Ferry connects by itself and a ferry shows how far they are. They land in a folder named
   `Ferry` on that device (change it under *Dropped files go to* in the site). Existing files ask first. Ferry only stores
   what it receives; it never opens or runs it. The other device must be receiving: on a PC its *Server* is on, on a
   phone *Settings* → *Share from this phone* → *Start*.
   *Files* on its tile opens **Browse**: this PC on the left, the server on the right. Drag between them, or select and press ⬆ / ⬇.

   ![Browse](screenshots/browse.png)

6. **Your own map (optional)** — *Overview* → *Edit map*: drag the ports, or *Use my own picture…*. *Back to Malaysia*
   brings the first map back.

Who may connect to your server: this PC, your **home network** (a network Windows calls *Private*), and **Tailscale**.
Everyone else is refused. Plain FTP works only for those; FTPS works for all of them.

---

## 2. Phone setup

Ferry for Android is a client and, when you turn it on, a host: it connects to Ferry on your PC, to other
FTP/FTPS/SFTP servers and to the PS5, and it can share a folder as an FTP server or share the phone's screen (with the
phone's app sound, through Android's own capture prompts, and optional per-session remote control via Android
Accessibility) to Ferry on a PC. It never uses the microphone. The camera runs only
while you scan a PC's code, and its pictures are never saved or sent.
Screen capture only runs while you start sharing, after Android's "Start recording or casting" prompt; remote control
is always off at the start of a session and only works if you enable **Ferry remote control** in Android Accessibility
settings (for sideloaded APKs on Android 13+, open App info → ⋮ → *Allow restricted settings* first if the toggle is
greyed out) and turn on **Allow control (this session)**. Android 10 or later.

| Home | Files (PC) | Files (phone) |
|---|---|---|
| ![Home](screenshots/android-home.png) | ![Remote files](screenshots/android-files-remote.png) | ![Phone files](screenshots/android-files-phone.png) |

1. **Install** — copy `Ferry-0.20.0.apk` to the phone and open it (allow "install unknown apps" for your file manager
   once), or from the PC: `adb install -r Ferry-0.20.0.apk`. Check the file's SHA-256 against the `.sha256` next to it.
2. **Give Ferry a folder** — *Files* → ⋮ → *Add folder…* → pick a folder (Download, DCIM, a folder on the SD card) →
   *Use this folder* → *Allow*. Ferry only sees the folders you add; you can remove one in *Settings*. For the whole
   phone storage, *Settings* → *All files access* → *Allow* (off by default).
3. **Add your PC** — on the PC open Ferry and press **Add device**. On the phone *Home* → **Scan to pair a PC**, allow the
   camera, point it at the code, press *Pair*, then press **Allow** on the PC. Done: files and screen both work.

   Without a camera, or for a server that is not Ferry: *Home* → *+ Add site*:

   | Field | What to put |
   |---|---|
   | Name | anything, e.g. `Gaming PC` |
   | Kind | PC |
   | Protocol | **FTPS** (FTP also works at home) |
   | Host | the PC's address from its Server page, e.g. `192.168.1.20` (or its `100.x.y.z` Tailscale address) |
   | Port | 2121 |
   | User / Password | the **server user** you made on the PC (step 1.2) — not your Windows password |

   *Save*, then tap the PC. With FTPS the first time shows the PC's fingerprint: compare it with the Server page → *Trust*.
4. **Move files** — *Files* has two sides: **Phone** and **Remote**. Tap a folder to open it, tap a file to select it
   (tap and hold to select several). On Remote → *Download to Phone*. On Phone, select → *Upload*. Downloads go to the folder set in *Settings* →
   *Downloads go to*, or else the phone folder open in Files.
   Quicker: **hold a phone file and move it** onto a device in the strip that appears on top. Or from any app (Gallery,
   WhatsApp…): **Share → Ferry → pick a device**. Both land in the `Ferry` folder on that device.

   ![Share to Ferry](screenshots/android-share.png)
5. **Queue** shows progress; transfers keep going with the screen off (Ferry shows a notification — allow
   notifications when asked). Pause, resume and cancel are on each row.

   ![Queue](screenshots/android-queue.png)
6. **Device check** — *Settings* → *Device check* tests this phone's key store, storage, video decoder, sound and
   permissions in a few seconds. Run it once after installing; all six should be ✓.

   ![Device check](screenshots/android-device-check.png)

**iPhone:** install `Ferry-0.20.0.ipa` from a PC with a sideloading tool such as Sideloadly and an Apple ID (a free one
lasts 7 days, then install again over the old one). If the iPhone refuses it, turn on *Settings* → *General* →
*Date & Time* → *Set Automatically* first; more in the README. It views and controls other devices; it does not share its own screen or files.

**Home** shows the live map (tap it for the whole screen or turn the phone sideways, swipe, *Edit map*) and your devices. Tap a device for
its files, *Screen* for its screen, ⋮ for **Edit**, **Check connection** and **Delete**. Back button: the screen viewer or the full map closes;
in Files it goes up a folder, then to Home; on Home it leaves Ferry.

---

## 3. Remote screen

View another PC's screen. View only, unless the host allows control **for that session**. For a PC nobody
sits at, its owner can turn on *Auto-allow control for allowed devices*: paired devices then get the mouse and keyboard
without a click each time. It is off by default. Use Ferry only on your own devices, or with people who know and agree. Built into Ferry, nothing else to install.

![Remote screen](screenshots/screen.png)

**On the PC you want to see (the host):** *Remote screen* page →

- **Sharing one app window**: its menus and dialogs are shown too, cut off where they reach outside the window. If the
  window is resized on the shared PC, choose it again in the viewer, so the picture and the clicks fit.
- **Several charts, sharp**: on the shared PC keep each chart window maximised, one over the other, never minimised. Open one
  viewer for each and tile them on the PC you watch from. Small windows on the shared PC give small, soft pictures.
- **Watching charts**: keep the chart window open on the watched PC. A window that is minimised there is not redrawn, so the
  viewer keeps seeing its last picture. A chart in a browser (TradingView) can also stop when another window covers
  it completely or its tab is not in front: give it a window of its own and leave a part of it in view. To save CPU on your own PC, close viewers you do not need: a minimised one still works.
- **Not for scalping**: a remote picture is always a little late, more on a slow network. Watch and plan here, but place
  fast orders (M1 scalping, news) on the trading PC itself or in your broker's app.
- **Mode**: *Ask every time* (you click Allow once / Always allow this device / Deny) or *Only my allowed devices*.
  *Off* (the default) means nothing listens.
- **Who can sign in**: a Ferry server user of that PC, or a one-time **share code** (*New share code*: 6 digits,
  5 minutes, one use) for a guest.
- **Share sound** (optional): viewers hear what the PC plays — never the microphone.
- **Viewer may choose monitor** (optional, only while sharing *All monitors*): the viewer gets a monitor picker.
- While someone watches, a notice in the corner says who, with **Stop sharing**. The remote screen port is **2122**.
- **Allow control for this session** (on the page while someone is watching; one switch per viewer): that viewer may use your mouse and
  keyboard until the session ends. It is off again next time. The notice then says "… is controlling your mouse and
  keyboard" and has **Stop control**; **Ctrl+Alt+F12** stops it at once too, and so does locking the screen. When you
  move your own mouse, yours wins. Ctrl+Alt+Del, UAC prompts and programs running as administrator can't be controlled.
- **The notice is in the way?** Drag it anywhere, or press **–** to make it small (*Show* opens it again). It stays on
  screen while someone watches, so nobody can be watched without knowing, and opens again by itself when somebody new watches
  or gets control.

**From another PC:** *Overview* → the PC's tile → *Screen*. **From the phone:** *Home* → the PC → *Screen*.
The first time you sign in (server user or share code) and the host clicks Allow; after *Always allow this device* the
phone comes straight in next time. On the phone the picture turns landscape; pinch to zoom, double-tap to fit,
*Mute* for the sound. If the host lets you, pick a monitor from the header (PC and phone).

**Sound level:** next to *Mute* there is a slider, 0–200 % (100 % = as the host sends it). Use it when the host is
quiet — for example its Windows volume is low because it has a loud amp. Above 100 % loud peaks are softened instead of
crackling. The level is remembered per site. 0 % is quiet but is not *Mute*; *Mute* keeps its own setting. On the PC,
double-click the slider to go back to 100 %; on the phone the volume keys still work on top.

**Controlling:** when the host allows it, the header shows *Control on*. Point into the picture and
click and type as on the host; clicks in the black bars do nothing, and keys go to the host only while the pointer is
over the picture. Win key, Alt+Tab and Ctrl+Alt+Del stay with your own PC. From the phone, turn on
*Settings* → *Offer touch control when viewing a PC* first; the PC must allow it for that session too.

![Phone viewer](screenshots/android-viewer.png)

A locked host screen, UAC prompts and the sign-in screen are never shown: you see *Host screen locked — waiting…*.

---

## 4. PS5 push

The PS5 runs ftpsrv (nexHEN) on port **2121**. Add it with **+ Add PS5** (on the PC or the phone): FTP, port 2121,
user `anonymous`, one connection. Browse and transfers work from both.

![Add PS5 on the phone](screenshots/android-site-editor-ps5.png)

**Push (PC only)** — drop files into a folder on the PC and Ferry sends them to the PS5 when it is on:

1. On the PC: *Sites* → the PS5 → *Edit* → **Staging folder** (default `C:\FerryStaging\<name>`) and **Target** on the
   console (default `/data/ferry`) → tick **Push** → *Save*.
2. Copy files into the staging folder. A file goes once it has been unchanged for 5 seconds. The PS5 card on the
   Overview shows *3 waiting · pushing x.pkg 34%*, *All sent*, or *PS5 offline — 3 waiting* (Ferry keeps checking).
3. **From the phone into the push:** on the PC, give a server user a folder that is (or contains) the staging folder;
   upload from the phone into it. The file is pushed after the upload **completes**.

A PS5 site made on the phone has Push **off** and no staging folder; it browses fine. To push with it, open it on the
PC, set a staging folder, then turn Push on — Ferry won't turn Push on without one.

The PS5 serves one connection at a time: while Push is sending, Browse shows *PS5 busy: pushing x.pkg (34%)* and waits
its turn.

### Remote Play (chiaki-ng, Orbit Play, PXPlay)

*Play* on a PS5 card opens chiaki-ng when it is installed (then PXPlay, then PS Remote Play). Installed more than one
of them? A small **▾** next to *Play* lists the ones you have and saves which one Play starts; Orbit Play is listed
too but never picked automatically while another client is installed. Getting the console ready the first time —
offline account activation with Elf Arsenal, the account id to paste into chiaki, the save-data trap and
the PIN `curl` commands — is in [PS5 Remote Play with chiaki-ng](PS5-REMOTE-PLAY.md). Orbit Play is an alternative
client: its account setup is experimental and can break saves — don't use it on the profile that owns your saves.

---

## 5. AI helpers (MCP)

AI programs on your PC (Claude Code, Claude Desktop, anything that speaks MCP) can **list** folders and sites you choose
and **queue transfers** — and Ferry asks you before every change. They can't read file contents, run commands, or see
or control the screen. PC only.

![AI helpers settings](screenshots/settings-ai.png)

1. *Settings* → **AI helpers** → **On** (off by default; while off there is nothing to connect to).
2. **Connect the program** — Settings shows the exact line with your path. Claude Code, once, in a terminal:

   ```
   claude mcp add ferry -- "C:\path\to\ferry-mcp.exe"
   ```

   Other programs: `{"mcpServers": {"ferry": {"command": "C:\\path\\to\\ferry-mcp.exe"}}}`. `ferry-mcp.exe` must sit
   next to `Ferry.exe`.
3. **First connect**: Ferry shows the program's full path → *Allow* (remembered for that path; *Forget* in Settings).
4. **Choose what it may reach**: *Folders an AI may use* (each **read-only** until you untick it) and, per site,
   *AI helpers may use this site* with its one folder. Nothing is reachable until you add it.
5. **Every change asks**: one popup per upload/download/new folder/rename/delete, **Deny** by default, Allow after
   1.5 s, no answer = deny after 60 s. *Deny & disconnect* also ends the program's session.

   ![AI approval](screenshots/ai-approval.png)
6. **Kill switch**: *Stop AI helpers* (Overview card or tray menu) ends every AI session and cancels its transfers.

Everything AI helpers do is in `%AppData%\Ferry\logs\ai-helpers.log` (no file contents, no passwords).

---

## 6. Troubleshooting

### Can't log in / can't connect

| What you see | What it means | What to do |
|---|---|---|
| `Code: 530 Message: Login incorrect` (then *Not connected*) | The server got your connection but refused the **user name or password**. | Use a **server user** from the PC's *Server* page (not your Windows login), with its password. Forgot it? PC → *Server* → edit the user → set a new password, then on the phone *Home* → ⋮ → *Edit* the site and type it again. Passwords are case-sensitive (user names aren't). |
| `421` / *connection refused* right after connecting | The PC's server doesn't trust the network you came from. | The phone must be on the **same home Wi-Fi** (a network Windows calls *Private* — Settings → Network → your network → *Private*), or use **Tailscale**. Mobile data or a café Wi-Fi without Tailscale is refused on purpose. |
| Connect just times out | The phone can't reach the PC at all. | Check the address on the PC's Server page and that the server switch is on. On the PC, *Add device* → *Network check* → *Allow…* lets Ferry through Windows Firewall. *Check connection* on the phone (⋮) or *Check* under *Sites* says which part does not answer. Phone and PC on the same Wi-Fi (not a guest network that isolates devices). |
| *That device no longer lets this one in* | It was removed under *Paired devices* on the other side. | Pair the two again. |
| *Add device* doesn't list the other PC | It must have *Add device* open too, on the same home network. Some routers and VPNs block this search. | Check that both show an address like `192.168.…`, turn off a VPN that blocks the local network, or set it up by hand under *Sites*. |
| "This server requires TLS session reuse…" | An FTPS server (e.g. FileZilla Server) insists on a TLS feature Ferry doesn't do from the phone. | Turn off "require TLS session resumption" on that server, or use SFTP. Ferry's own server doesn't need it. |
| A different fingerprint than the Server page | Someone else answered, or the PC's certificate changed. | Don't trust it. If you renewed the certificate yourself, the new one is on the Server page. |

### VPN on the phone (ad blockers, WireGuard, work VPN)

A VPN app on the phone can send Ferry's traffic into the tunnel instead of your home Wi-Fi. Then the PC either can't
be reached (timeout) or sees the connection come from the VPN's address and refuses it (421).

- Exclude Ferry from the VPN (most VPN apps have *split tunnelling* / *excluded apps*), or allow LAN access in the VPN
  app, or turn the VPN off while using Ferry at home.
- A DNS-only ad blocker (Private DNS) doesn't affect Ferry when you connect by IP address.
- Android runs **one VPN at a time**: with Tailscale on, a WireGuard ad-blocker VPN can't run too — put the ad-block
  DNS server in Tailscale's DNS settings instead.
- Away from home: use **Tailscale** on the PC and the phone (same account) and connect to the PC's `100.x.y.z`
  address. Tailscale connections are trusted like home ones and encrypted. To reach the PS5 from outside, run
  `tailscale up --advertise-routes=192.168.1.0/24` (your home range) on the home PC and approve the route in the
  Tailscale admin page; then use the PS5's normal home address.

### On the phone

| What you see | What to do |
|---|---|
| "Ferry no longer has access to *folder*" | The folder's permission was removed (Android settings, *Forget*, or the SD card was taken out). Add the folder again in *Files* → ⋮ → *Add folder…*, or put the card back. |
| A download in a cloud folder (Drive, Nextcloud) starts again from 0 after a break | Normal: those folders can't continue a file part-way, so Ferry restarts it. |
| "Skipped unsafe name(s) from the server: …" | Those files have names a phone can't store (for example with `:`). Rename them on the server, or download them on a PC. |
| No notification / transfers stop with the screen off | Allow Ferry's notifications when asked. Android 15 limits background transfers to about 6 hours a day; Ferry pauses them then — resume in *Queue*. |
| "This phone can't decode the host's video." | Run *Settings* → *Device check*; if *Video decoder* fails, this phone's decoder can't play the host's stream. |
| Something else | *Settings* → *Share log* sends Ferry's log (no passwords, codes or file contents) — look it over before sharing. |

### On the PC

- **PS5 busy / PS5 offline** — the PS5 serves one connection; wait, or check the PS5 is on and ftpsrv is running.
- **No Push controls on a PS5 card** — a PS5 site made on the phone has no staging folder yet: edit it on the PC and
  choose one, then tick Push.
- **Logs** — `%AppData%\Ferry\logs\` (`ferry.log`, `server-writes.log`, `ai-helpers.log`). They contain user names,
  folder paths and IP addresses (never passwords): don't post them in public.

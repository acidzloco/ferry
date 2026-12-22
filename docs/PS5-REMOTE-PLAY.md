# PS5 Remote Play with chiaki-ng (jailbroken console)

Ferry's **Play / Stream PS5** button only starts an installed PS5 remote-play client — chiaki-ng, or, if you
picked it with the **▾** menu, Orbit Play / PXPlay / PS Remote Play; everything the console side needs lives here:
activate a **jailbroken PS5 (FW 13.60)** user profile offline with **Elf Arsenal**, then pair and stream
with **chiaki-ng** on a PC.

This guide follows **MODDED WARFARE**'s video
[“Account Activation & Remote Play Setup on a Jailbroken PS5”](https://www.youtube.com/watch?v=lywvo3p5_x8).
All credit for the method goes to him. Go watch it and give it a like. This README adds the parts
that took us hours to work out: the byte order of the chiaki Account-ID, how save data is bound to
the account id, why the PIN request fails, and a set of `curl` commands for automating the whole
flow.

> **Nothing is hosted here.** Download every payload from its own upstream project.
> Use this only on a console and save data you own. Offline activation changes account flags on
> the console. Read the [save data gotcha](#gotcha-2-save-data-is-bound-to-the-low-32-bits-of-the-account-id)
> **before** you activate a profile that already has saves.

---

## Contents

- [Tested setup](#tested-setup)
- [What you need](#what-you-need)
- [How the pieces fit](#how-the-pieces-fit)
- [Step by step](#step-by-step)
- [Playing from outside your network](#playing-from-outside-your-network-not-tested-here)
- [The 4 gotchas](#the-4-gotchas)
- [Helpers: converting account ids](#helpers-converting-account-ids)
- [Automating with curl](#automating-with-curl)
- [Troubleshooting table](#troubleshooting-table)
- [Test results](#test-results)
- [Open items](#open-items)
- [Credits](#credits)

---

## Tested setup

| Item | Version / note |
|---|---|
| Console | PS5, firmware **13.60**, jailbroken |
| Payload loader | **Payload Manager (`pldmgr`)**, web UI on port `8084`. **No HEN loaded** — OnionHEN and nexHEN both broke saves/Remote Play when loaded on this console |
| Payload | **Elf Arsenal v1.6.23** (web panel on port `6969`). The v1.6.22 mirror build was also downloaded |
| PC client | **chiaki-ng** (Ferry's Play can also start **Orbit Play** — an alternative client, opt-in via the ▾ menu; its account setup is experimental and can break saves, so don't use it on the save-owner profile) |
| Network | Same LAN. Remote Play from outside the network was **not** tested |

Placeholders used in this guide:

| Placeholder | Meaning |
|---|---|
| `<PS5_IP>` | your console's LAN IP (give it a DHCP reservation so it stays the same) |
| `0x1122334455667788` | example 64-bit account id (hex) |
| `iHdmVUQzIhE=` | the matching chiaki PSN Account-ID (little-endian base64) |
| `0x55667788` / `1432778632` | the matching save-data `ACCOUNT_ID` (low 32 bits, hex / decimal) |

---

## What you need

| Thing | Where to get it |
|---|---|
| Jailbroken PS5 with a payload loader (`pldmgr`, `elfldr`, OnionHEN payloads…) | your jailbreak |
| **Elf Arsenal** (`elf-arsenal.elf`) | official: [git.etawen.dev/soniciso/elf-arsenal](https://git.etawen.dev/soniciso/elf-arsenal) (Releases). Mirror: [github.com/bsk193/elf-arsenal-mirror](https://github.com/bsk193/elf-arsenal-mirror) |
| **chiaki-ng** for your PC | [chiaki-ng.github.io](https://chiaki-ng.github.io/) / its GitHub releases |
| A USB stick (exFAT/FAT32) | to get the ELF onto the console |
| A PC or phone browser on the same network | to use the Elf Arsenal web panel |

### Make sure you actually downloaded an ELF

The official release page sits behind a **Cloudflare challenge**. With `curl`/`wget`, or a
download manager, you can end up with a small **HTML page saved as `.elf`**. Download it in a real
browser and check the magic bytes before copying it to USB:

```bash
head -c 4 elf-arsenal.elf | xxd        # must be: 7f 45 4c 46  (".ELF")
```

```powershell
Format-Hex .\elf-arsenal.elf -Count 4   # 7F 45 4C 46
```

For reference, the official v1.6.23 build we tested was 4,937,952 bytes,
SHA-256 `20cdb0979ce627aff8e684a4506e18390a72492d5e3aa15ecef0bfe1bca08bb5`.

---

## How the pieces fit

```
 PC / phone browser                      PS5 (jailbroken)
 ───────────────────                     ─────────────────────────────────────────
 curl / browser ──── :8084 ───────────▶  Payload Manager (pldmgr)  ── loads ──┐
                                                                              ▼
 curl / browser ──── :6969 ───────────▶  Elf Arsenal web panel
                                           ├─ PSN Tools → Offline Activation   (sets account id + flags)
                                           └─ Remote Play → Generate PIN       (8-digit PIN + Account-ID)
 chiaki-ng ───────── Remote Play ─────▶  PS5 Remote Play daemon  (register with PIN, then stream)
```

The rule that holds it together: **one account id everywhere.** The profile's activation id, the
id that owns its saves, and the Account-ID you type into chiaki must all be the same 64-bit
number. chiaki just writes it in a different encoding.

---

## Step by step

### 1. Put Elf Arsenal on the USB stick

Copy the ELF to the root of the USB stick and plug it into the console. It shows up as
`/mnt/usb0/<file name>`.

> Tip: rename it to `elf-arsenal.elf` (no spaces). If you keep spaces in the name, you must
> URL-encode them as `%20` in the API call below.

### 2. Launch it through Payload Manager

From the console UI (Payload Manager → scan USB payloads → launch), or from your PC:

```bash
curl -s -X POST -H 'X-PLDMGR-Request: 1' \
  'http://<PS5_IP>:8084/loadpayload:%2Fmnt%2Fusb0%2Felf-arsenal.elf'
```

- The path after `loadpayload:` must be **URL-encoded** (`/` → `%2F`, space → `%20`).
- Without the `X-PLDMGR-Request: 1` header you get **403**. Using GET instead of POST gives **405**.
  A path pldmgr won't accept gives **400**.
- The panel comes up on `http://<PS5_IP>:6969` after a few seconds. Use it from a PC or phone; the
  on-console browser works but is slow.

Any other loader works too, e.g. `nc -q0 <PS5_IP> 9021 < elf-arsenal.elf` against elfldr.

### 3. Pick the right account id (read this first)

If the profile **already has saves**, you must activate it with **the same account id those saves
were created under**. Use any other id and every save on that profile stops mounting (see
[Gotcha 2](#gotcha-2-save-data-is-bound-to-the-low-32-bits-of-the-account-id)).

- **Profile with existing saves:** use the original id. Its low 32 bits equal the saves'
  `ACCOUNT_ID`.
- **Fresh profile with no saves:** any `0x`-prefixed 16-hex-digit id works. Write it down, because
  every save you make from now on is tied to it.

### 4. Offline activation

Elf Arsenal → **PSN Tools → Offline Activation** → choose the user slot → enter the id
(`0x1122334455667788`) → **Activate**. Or with curl:

```bash
curl -s 'http://<PS5_IP>:6969/api/offact/activate?slot=1&id=0x1122334455667788'
curl -s 'http://<PS5_IP>:6969/api/offact'     # check: flags 4098, activated: true
```

On our console the slot went from `flags: 6` to `flags: 4098` (`activated: true`).
**Reboot the console** afterwards.

### 5. Enable Remote Play on the PS5

Log in as the activated user, then go to **Settings → System → Remote Play → Enable Remote Play
→ ON**. This switch only becomes usable once the user is activated. You only need to do it once
per user.

### 6. Generate a Remote Play PIN

Keep the **activated user in the foreground** on the console. Then:

Elf Arsenal → **Remote Play** → **Generate PIN**, or:

```bash
curl -s -X POST 'http://<PS5_IP>:6969/api/remoteplay/pin'
curl -s 'http://<PS5_IP>:6969/api/remoteplay/status'
# {"state":"waiting","pin":"1234 5678","account_id":"iHdmVUQzIhEA","seconds_left":119}
```

The PIN is valid for about **120 seconds**. The state goes `waiting` → `paired` once chiaki
registers. If it goes `failed` after ~15–20 s, see [Gotcha 3](#gotcha-3-the-pin-request-fails-if-the-foreground-user-is-not-activated).

### 7. Register the console in chiaki-ng

chiaki-ng → **Register Console**:

| Field | Value |
|---|---|
| Host | `<PS5_IP>` |
| PSN Account-ID (base64) | `iHdmVUQzIhE=` (**fix the last character**: the panel shows `iHdmVUQzIhEA`; see [Gotcha 1](#gotcha-1-chiakis-psn-account-id-is-little-endian-base64)) |
| Remote Play PIN | the 8 digits **without the space**, e.g. `12345678` |
| Console | **PS5** |

Press **Register**. The panel status should switch to `paired`.

### 8. Stream

Click the registered console in chiaki-ng. On our setup the log showed
`StreamConnection received streaminfo` and video decoding started at **1920×1080**.

### 9. (Optional) Autostart Elf Arsenal on boot

If you use OnionHEN's payload folder, upload over FTP:

```
/data/OnionHEN/payloads/elf-arsenal.elf
/data/OnionHEN/payloads/elf-arsenal.elf.auto_start     (empty marker file)
```

Otherwise, launch it from your payload manager after each boot (step 2).
The marker only works while OnionHEN itself is loaded — without a HEN, `/data/OnionHEN/payloads/` is
not read and Elf Arsenal stays down after a reboot until you launch it from pldmgr.

---

## Playing from outside your network (not tested here)

Remote Play needs TCP 9295 plus UDP to the console. Three ways, in order of usefulness:

1. **Tailscale subnet router — no port forwarding.** On the home PC run
   `tailscale up --advertise-routes=192.168.1.0/24` (your console's LAN range), approve the route in
   the Tailscale admin page, and keep the phone/laptop on the same tailnet with routes accepted. The
   remote client then connects to the console's normal LAN IP. Latency depends on home upload speed
   and NAT; wiring the PS5 to the router helps, and a Tailscale relayed connection (DERP) is slow.
2. **Port forwarding + DDNS** — forward the Remote Play ports to the console (see your router docs /
   portforward.com for the list), give the console a DHCP reservation, and use DDNS (router built-in,
   DuckDNS, Cloudflare) if your public IP changes. If the router's WAN IP differs from whatismyip,
   you're behind CGNAT and this will not work.
3. **Through a PC** — run chiaki-ng on the home PC and view that PC's screen remotely (Ferry's remote
   screen, or any remote-desktop tool). Works from anywhere but it is a double hop: fine for a quick
   look, not for playing.

---

## The 4 gotchas

### Gotcha 1: chiaki's PSN Account-ID is little-endian base64

chiaki wants the 64-bit account id as **8 bytes in little-endian order, base64-encoded**:

```
account id     0x1122334455667788
bytes (BE)     11 22 33 44 55 66 77 88
bytes (LE)     88 77 66 55 44 33 22 11     ← chiaki wants this order
base64 (LE)    iHdmVUQzIhE=                ← correct
base64 (BE)    ESIzRFVmd4g=                ← wrong: HTTP 403 + 0x80108b02 (Invalid PSN ID)
```

**Elf Arsenal shows `iHdmVUQzIhEA`, with `A` as the last character instead of `=`.** The first 11
characters are right. The panel seems to encode a trailing zero byte as well: base64 of the 8 LE
bytes plus `00` is exactly `iHdmVUQzIhEA`. Change the last character to `=` before pasting it into
chiaki.

If chiaki says **`HTTP 403` / `0x80108b02 (Invalid PSN ID)`**, the id it sent doesn't match the
console's activation id. Either the byte order is wrong, or you activated with a different id. It
does **not** mean PSN rejected you, because there is no PSN involved.

### Gotcha 2: save data is bound to the low 32 bits of the account id

Saves are **per user** and tied to the account id they were created under. If you activate a
profile with a different id, games say the save data is **corrupted**, and the kernel log shows:

```
[libSceSaveData] Failed to mount SAVEDATASARCxxxx(0x809f8053)
```

The link between the two is the **low 32 bits**:

```
activation id        0x1122334455667788
low 32 bits          0x55667788  = 1432778632   ← the saves' ACCOUNT_ID
```

What happened to us: we first activated the profile with the id of the PSN account that OnionHEN
was signed in with. Pairing and streaming worked fine, but a game's saves immediately showed as
corrupted. The saves' `ACCOUNT_ID` matched the low 32 bits of a **different** id, the profile's
original one. **Re-activating with the original id fixed it straight away. Nothing was deleted
and nothing was lost.**

- Don't delete or "repair" saves when you see this. Activate with the correct id first.
- Remote Play works with any id. Your saves only work with one.
- **On our console any HEN loaded re-broke it.** After reverting the activation, loading OnionHEN again
  (or nexHEN instead) brought the same failure back — the HEN brings its own PSN account id. The
  working state here is **pldmgr only, no HEN loaded**; load Elf Arsenal straight from the payload
  manager. If you use a HEN for something else, don't keep it loaded while playing saves or
  streaming.

### Gotcha 3: the PIN request fails if the foreground user is not activated

Symptom: `POST /api/remoteplay/pin` → status goes `waiting` → **`failed` after ~15–20 s**. The
Remote Play daemon restarts and the console shows an **ErrorDialog** at "Register Device".

Fix:
1. `GET /api/offact`. The user that is **currently logged in on the console** must show
   `flags: 4098, activated: true`.
2. If it shows `flags: 6`, the activation was lost (this can happen after a sign-out or an
   account-tools action). Activate again with the **same id** and reboot.
3. Make sure that user is in the foreground, then request a new PIN.

### Gotcha 4: chiaki "stale session" errors

| chiaki message | What it means | Fix |
|---|---|---|
| `0x80108b10 (Remote is already in use)` followed by `Takion hasn't received init ack yet` / `Senkusha connect timeout` | a previous Remote Play session is still held on the console | close chiaki completely, wait a few seconds, connect **once** (don't spam retries) |
| `Remote disconnected from StreamConnection with reason "Server shutting down"` | something on the console restarted the Remote Play daemon (for us, a PSN sign-in) | reconnect |

---

## Helpers: converting account ids

**Hex → chiaki Account-ID** (Python 3):

```bash
python3 -c "import base64,struct,sys;print(base64.b64encode(struct.pack('<Q',int(sys.argv[1],16))).decode())" 0x1122334455667788
# iHdmVUQzIhE=
```

**chiaki / panel string → hex.** This also accepts the panel's `...A` form:

```bash
python3 -c "import base64,struct,sys;print(hex(struct.unpack('<Q',base64.b64decode(sys.argv[1][:11]+'='))[0]))" iHdmVUQzIhEA
# 0x1122334455667788
```

**PowerShell** equivalents:

```powershell
$h = '1122334455667788'                                    # hex, without 0x
[Convert]::ToBase64String([BitConverter]::GetBytes([Convert]::ToUInt64($h,16)))   # iHdmVUQzIhE=
'0x{0:x8} = {0}' -f [Convert]::ToUInt32($h.Substring(8),16)                       # save ACCOUNT_ID: 0x55667788 = 1432778632
```

---

## Automating with curl

Full flow from a PC shell. Set your values at the top:

```bash
#!/usr/bin/env bash
set -euo pipefail
export MSYS_NO_PATHCONV=1             # Git Bash on Windows: stop it rewriting /mnt/... paths
PS5=192.168.x.x                       # <PS5_IP>
ID=0x1122334455667788                 # account id (save owner!)
SLOT=1                                # user slot to activate
ELF='/mnt/usb0/elf-arsenal.elf'       # path on the console

# 1) launch Elf Arsenal via Payload Manager (:8084) — path must be URL-encoded
ENC=$(python3 -c "import urllib.parse,sys;print(urllib.parse.quote(sys.argv[1],safe=''))" "$ELF")
curl -fsS -X POST -H 'X-PLDMGR-Request: 1' "http://$PS5:8084/loadpayload:$ENC"; echo
sleep 5

# 2) offline activation (:6969) + check (expect flags 4098, activated true)
curl -fsS "http://$PS5:6969/api/offact/activate?slot=$SLOT&id=$ID"; echo
curl -fsS "http://$PS5:6969/api/offact"; echo
# -> on a first-time activation: reboot the console, set Settings > System > Remote Play >
#    Enable Remote Play = ON, relaunch Elf Arsenal (step 1), then continue.
read -r -p "First-time activation? Reboot + enable Remote Play + relaunch Elf Arsenal, then press Enter. Otherwise just press Enter. "

# 3) Remote Play PIN + poll until paired/failed
curl -fsS -X POST "http://$PS5:6969/api/remoteplay/pin"; echo
python3 -c "import base64,struct,sys;print('chiaki Account-ID:',base64.b64encode(struct.pack('<Q',int(sys.argv[1],16))).decode())" "$ID"
for i in $(seq 1 60); do
  S=$(curl -s "http://$PS5:6969/api/remoteplay/status")
  echo "$S"
  case "$S" in *'"paired"'*|*'"failed"'*) break;; esac
  sleep 3
done
```

### Endpoint reference (as used here)

| Port | Service | Endpoint | Method | Notes |
|---|---|---|---|---|
| 8084 | Payload Manager | `/loadpayload:<url-encoded path>` | POST | header `X-PLDMGR-Request: 1` required |
| 6969 | Elf Arsenal | `/api/offact` | GET | slots, `flags`, `activated` |
| 6969 | Elf Arsenal | `/api/offact/activate?slot=N&id=0x…` | GET | 16 hex digits, `0x` prefix |
| 6969 | Elf Arsenal | `/api/remoteplay/pin` | POST | starts a 120 s pairing window |
| 6969 | Elf Arsenal | `/api/remoteplay/status` | GET | `waiting` / `paired` / `failed`, `pin`, `account_id`, `seconds_left` |
| 6769 | PS5 Account Tools (separate payload, optional) | `/api/accounts` | GET | per-user `activated`, `signedIn`, `accountIdB64`; useful as a cross-check |
| 2121 | FTP server | — | — | for copying payloads / the `.auto_start` marker |

Endpoints are undocumented and may change between payload versions. They're listed as observed on
Elf Arsenal v1.6.23.

---

## Troubleshooting table

| Symptom | Likely cause | Fix |
|---|---|---|
| Downloaded `.elf` is ~5 KB / doesn't start with `7f 45 4c 46` | Cloudflare challenge page saved instead of the ELF | download in a browser, or use the mirror; check magic bytes |
| pldmgr returns 403 | missing `X-PLDMGR-Request: 1` header | add the header |
| pldmgr returns 405 | used GET | use POST |
| pldmgr returns 400 | path not URL-encoded / not a path pldmgr accepts | encode `/` as `%2F`, spaces as `%20`; load from `/mnt/usb0/…` |
| Remote Play switch greyed out on the PS5 | user not activated (or not rebooted after activating) | activate, reboot |
| PIN goes `failed` in ~15–20 s, ErrorDialog at Register Device | foreground user not activated | Gotcha 3 |
| chiaki `HTTP 403` + `0x80108b02 (Invalid PSN ID)` | big-endian base64, wrong last char, or id ≠ activation id | Gotcha 1 |
| Game says save data corrupted, `0x809f8053` in kernel log | profile activated with a different id than the saves' owner | Gotcha 2: re-activate with the original id |
| chiaki `0x80108b10 (Remote is already in use)` | stale session | Gotcha 4 |
| Stream drops with "Server shutting down" | Remote Play daemon restarted on the console | reconnect |

---

## Test results

Everything below was verified live on one console (FW 13.60) on the same LAN.

| # | Test | Result |
|---|---|---|
| 1 | Download Elf Arsenal: official link via script | ❌ got Cloudflare HTML page, not an ELF |
| 2 | Elf Arsenal v1.6.23 (official, via browser/other source) + v1.6.22 mirror | ✅ valid ELF files |
| 3 | Launch Elf Arsenal from USB via `pldmgr` API (`POST /loadpayload:…` + header) | ✅ panel up on `:6969` |
| 4 | Offline Activation of slot 1 (`flags 6 → 4098`, `activated: true`) | ✅ |
| 5 | Enable Remote Play in PS5 Settings after activation + reboot | ✅ |
| 6 | PIN via `POST /api/remoteplay/pin`, status `waiting → paired` | ✅ |
| 7 | chiaki-ng Register Console with **little-endian** base64 Account-ID | ✅ paired |
| 8 | chiaki-ng Register Console with **big-endian** base64 Account-ID | ❌ `403` + `0x80108b02 Invalid PSN ID` (expected) |
| 9 | Streaming in chiaki-ng | ✅ 1920×1080, video decoding |
| 10 | Activation with an id ≠ save owner (OnionHEN's PSN account id) | ⚠️ pairs + streams, but **saves fail to mount** (`0x809f8053`) |
| 11 | Re-activate with the save-owner id | ✅ saves mount again, nothing lost |
| 12 | PIN request with foreground user **not** activated | ❌ `failed` after ~15–20 s, daemon restart (expected) |
| 13 | Stale session (`0x80108b10`) → close chiaki, reconnect once | ✅ recovered |
| 14 | PSN sign-in on a **new** user profile (not activated) | ✅ worked; saves remain on the original (activated) user |
| 15 | Load OnionHEN after the revert, then play | ❌ saves/Remote Play broken again (HEN carries its own PSN id) |
| 16 | Load nexHEN instead of OnionHEN | ❌ same failure — any HEN breaks it on this console |
| 17 | `.auto_start` marker in `/data/OnionHEN/payloads/` across a reboot **without** a HEN | ❌ Elf Arsenal did not start (marker only read with OnionHEN loaded) |
| 18 | `PS5 Account Tools` `accountIdB64` vs chiaki Account-ID | ✅ same value (little-endian base64) on both ids tested |

---

## Open items

- **Remote Play outside the LAN**: not tested; see [Playing from outside your network](#playing-from-outside-your-network-not-tested-here)
  for the three options (Tailscale subnet router, port forward + DDNS, through a PC).
- **Panel's trailing `A`**: cosmetic bug in Elf Arsenal's Account-ID output (v1.6.23). Not yet
  reported upstream.
- **Sony's official PS Remote Play app**: not tested with an offline-activated profile.
- **Reading a save's `ACCOUNT_ID`**: this guide doesn't yet document a simple, reliable way to read
  it before activating. If you're unsure, use the id the profile originally had.
- **PSN sign-in on the original profile**: after all the activation changes it only worked on a
  freshly created profile. We haven't worked out why. PSN sign-in is **not** needed for LAN Remote
  Play with chiaki-ng: pairing and streaming were done on the activated profile.
- **NP "fake sign-in"** step from the video: skipped. The video warns it can corrupt a profile.
  Only try it on a profile you can afford to lose.
- **Other firmware versions**: only 13.60 tested.

---

## Credits

- **MODDED WARFARE**: original method and video,
  [“Account Activation & Remote Play Setup on a Jailbroken PS5”](https://www.youtube.com/watch?v=lywvo3p5_x8)
- **Elf Arsenal**: soniciso ([git.etawen.dev/soniciso/elf-arsenal](https://git.etawen.dev/soniciso/elf-arsenal))
- **chiaki-ng**: the chiaki-ng project and the original Chiaki authors
- **Payload Manager / OnionHEN / elfldr**: their respective developers in the PS5 scene

Corrections and test reports from other firmware versions are welcome. Please open an issue or a PR.

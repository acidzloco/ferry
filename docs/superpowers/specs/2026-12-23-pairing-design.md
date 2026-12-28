# Pairing (QR and number), reach check, one device with two addresses: design (v0.15)

Status: approved by the owner (go-ahead given 2026-12-23) · 2026-12-23 · builds on v0.14 (`feat/malaysia-map`)

## Why

Connecting two devices today means typing an address, a protocol, two ports, a user and a password, and one
wrong field looks the same as a blocked firewall. The goal: **install, pair, send a file in one minute**, without
knowing what an IP address is.

## Goals

- Phone to PC: scan a QR code. PC to PC: pick the name, type a 6-digit number.
- One pairing sets up files and screen, both ways if both owners agree.
- A paired device works at home (LAN) and away (Tailscale) without editing anything.
- When a device cannot be reached, Ferry says which cause is likely and offers the fix it can make.
- A lost device can be removed in one place, without changing anyone else's password.

## Not in this version

P2P, relay or any Ferry server (Tailscale stays the way in from outside; both devices need it installed and signed
in); a temporary QR for guests; pairing two phones; pairing a PS5; pairing from a link; clipboard sync.

It must never: accept a pairing nobody at the host approved, listen for pairings when nobody asked, open Ferry to
the internet, or give mouse and keyboard control. Control still asks every session.

## Approaches

| How the phone reads the code | Good | Bad |
|---|---|---|
| **A. Scanner inside Ferry (chosen)** | Works on every phone, one smooth flow | Needs the camera permission; the "no camera" statement changes |
| B. The phone's camera app opens a Ferry link | No new permission | Many camera apps do not open custom links |
| C. Google's code scanner | No new permission | Needs Google Play services |

| How PC to PC is confirmed | Good | Bad |
|---|---|---|
| Type a code the host made earlier | Familiar | An impostor on the Wi-Fi can receive the code and pass it on |
| **Type a number made from both devices' keys (chosen)** | An impostor produces a different number | The number appears only after the other PC has connected |

## What people see

**PC, "Add device"** (Overview and Sites):

    Add a device                                     closes in 4:32
      [QR]   Phone: open Ferry, tap Scan
             PC:    open Ferry, Add device, choose "Desk PC"

      Let the new device:  [x] send and get files in  D:\Ferry  [Change]
                           [x] see this screen
      Network check:  OK

**Phone:** Scan, then "Pair with Desk PC?", then Pair. The PC asks "Pixel wants to pair", Allow or Deny.

**Second PC:** Add device lists PCs that have the panel open. Choosing one makes the *host* show a 6-digit number;
type it on the second PC. When it matches, the second PC says "Now press Allow on Desk PC".

Both sides then show the result of a real connection test: `Files OK · Screen OK`, or the cause (see Reach check).
The device appears on the map like any other.

## Pairing exchange

- A separate TLS listener, port 2123 (any free port if taken), that exists **only while the panel is open**, at most
  5 minutes. It accepts only addresses `NetworkTrust` trusts, handles one pairing at a time, and closes after one
  success or three failures. While open, the mDNS TXT record carries `pair=<port>`.
- Both sides prove their existing P-256 device key with a signature bound to the TLS certificate
  (`ChannelBinding`). DeviceId (ADR 0001) names the record; it grants nothing.
- **QR**: version, name, LAN and Tailscale addresses, port, host certificate fingerprint, and a random 128-bit
  one-time token. The phone refuses a host whose certificate differs, before it sends the token. The QR never holds a
  password or a private key.
- **Number**: the joining PC first commits to a random nonce, the host sends its own, then the first is revealed.
  Both compute six digits from SHA-256 over the host fingerprint, the host's and the joiner's device keys and both
  nonces. The number is typed on and compared by the joining PC, which stops on a mismatch. It is never sent.
- Nothing is saved or granted until Allow is pressed on the host. A cancel, timeout or lost connection before the end
  leaves nothing behind on either side.

## What a pairing creates

- **On the side that gives access:** an account for that device alone, with a random password, limited to the chosen
  folder; and, when "see this screen" is ticked, an entry in `AllowedDevices`, so viewing does not ask again.
  The panel offers to turn on Server or Remote screen if a ticked item needs it; it never does so silently.
- **On the side that receives it:** a normal site (FTPS, right ports, both fingerprints pinned) with the password in
  the platform secret store.
- **Both ways:** the joining device shows the same two ticks for itself. On a phone they are off unless phone sharing
  is already set up.
- **Folder:** the first account's folder if there is one, else a new `Ferry` folder in Downloads. `ShareRoot` rules apply.
- Pairing again replaces the old account and site for that DeviceId, never adds a second. Sites typed by hand are
  not touched.

**Paired devices** (Settings, PC and phone): name, date, files/screen, **Remove**. Remove deletes the account and the
screen permission and ends live sessions at once. The other device keeps its site and is told access was removed.

## One device, two addresses

A paired site stores its LAN and Tailscale addresses and its DeviceId. When connecting, Ferry tries the address LAN
discovery reports for that DeviceId, then the saved LAN address, then Tailscale after a short head start. The pinned
certificate decides whether it is the right machine: with several addresses a mismatch means "someone else's device
has that address here", so Ferry tries the next, and warns only if none match. No password is sent before that check.
A running transfer does not change route; a retry or resume may.

## Reach check (small Network Doctor)

**On this PC:** Server on, Remote screen on, ports open, network marked Public (Ferry refuses those), Windows Firewall
rules for this Ferry.exe. **Allow** adds inbound rules for this program through one Windows admin prompt: private
networks, and Tailscale addresses. A rule that blocks this exact Ferry.exe is listed and removed in the same step,
because a block beats an allow. Ferry never changes the firewall without that button. The rule follows the exe's path, so
a Ferry started from a new folder is checked again.

**From the other device:** the only real proof is a connection, so a saved device gets **Check connection**:

| Result | What Ferry says |
|---|---|
| Connected | OK, with the route (LAN or Tailscale) |
| Refused | The device is on, but Files or Remote screen is off there |
| No answer | It is asleep, off, on another network, or its firewall blocks Ferry. Open Ferry there and run the check |

## Camera

Android asks for the camera the first time Scan is tapped. The camera runs only while the scanner is on screen; frames
are decoded in memory and never saved or sent. If refused, manual setup still works. README, user guide, manifest
comment and the permission self-check change from "no camera" to exactly this. `CAMERA` is a permission, not a required
feature, so phones without one can install Ferry.

## Left to the builder

Message format, class names, how addresses are raced, layout details. One QR library may be added if its licence is
MIT or Apache-2.0 and it has no native code; it goes in THIRD_PARTY_NOTICES. No unsafe code.

## Tests that decide it is done

- Wrong certificate, used, expired or wrong token, wrong number, Deny, timeout and a dropped connection each leave no
  account, no allowed device and no site.
- An impostor between two PCs gives different numbers on the two sides.
- The pairing port is closed before the panel opens, after it closes, and after success; untrusted addresses are refused.
- Remove ends a live file session and a live screen session.
- LAN address owned by a stranger: Ferry reaches the right device over Tailscale and sends the stranger no password.
- Sites from 0.14 load and connect unchanged; a 0.14 device is simply not offered for pairing.
- By hand: a real phone scan, two real PCs, home Wi-Fi then mobile data, a blocked firewall fixed by Allow.

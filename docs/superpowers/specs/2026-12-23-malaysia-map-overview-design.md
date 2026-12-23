# Malaysia map Overview (PC) and Home (Android) — design (v0.14)

Status: approved by the owner 2026-12-23, with drag & drop moved into this part · next: Multi View, then shared clipboard

Looks to match: `docs/mockups/overview-malaysia-map.html` (tab 4) and `docs/mockups/android-home-map.html` (option B).
They are throwaway mockups with sample data: copy the look, not the code.

## Why

The Overview works but looks basic: cards of text, nothing moves, nothing says "Ferry". The owner wants a wow moment
when the app opens, one that says at a glance that this is a Malaysian app and still tells you something true.

Ferry started from the idea of RustDesk, with more capability wanted: files, screens, PS5 and AI helpers in one app. Only
the idea is shared; RustDesk is AGPL and none of its code is used.

## The idea

Devices are ports on a real map of Malaysia. Each transfer is a ferry crossing Laut China Selatan, and **its position on
the route is the real percentage**. Under the map: the devices that are alive now.

## Goals

- PC Overview: large map, total speed, last-seen screen pictures, connected devices along the bottom.
- Android: a **Home** tab replaces Sites: small map of all Malaysia on top, connected devices as a list below.
- Malaysia is the default map. Anyone can use their own picture instead, drag the ports, and go back to Malaysia.
- Drag a file onto a device and it goes there. No connecting, no choosing a path: this is more than an FTP client.
- Everything the Overview and Sites pages can do today is still reachable.

## Not in this part

- Multi View, and dropping a file on a live screen (next part). Until then a click on a screen opens today's viewer.
- Running scripts or any received file (see *The Ferry folder*).
- Changes to remote control. It already works both ways (PC → phone since v0.13.1; phone → PC with *Offer touch control*
  on) and must keep working from the new pages. Transfers between two other devices (this Ferry cannot see them).
- More than one viewer per host. PS5 picture inside Ferry (it stays in chiaki-ng / the chosen Play app).

## Must not happen

- An invented state: no ferry without a transfer, no "Connected" without a check, no made-up percentage.
- A screen captured or a host's only viewer slot taken because the Overview is open.
- A hot phone or a busy PC because of the animation.

## Approaches

1. **One map control drawn by Ferry, used by both apps — chosen by the owner.** `Ferry.Mobile` already references
   `Ferry.App`, so one control serves both. No new package. Cost: the animation is rewritten from the mockup.
2. The HTML mockup in an embedded browser: fastest, but a browser engine in the app, heavier, more attack surface.
3. Separate PC and Android versions: each tuned, but double the work and they drift apart.

## What is on the map

**Map space.** Everything uses one 1060 × 620 map space, scaled to the control: *cover* for the PC, *fit width* for the
phone. Ports and routes are stored and tested in map space, never in pixels.

**Coastline.** Natural Earth 1:10m (public domain), Malaysia in mint, neighbours dim. Built once by
`tools/make_malaysia_map.py` into an app asset (about 32 KB); the 13 MB source is not committed. Credited in
`THIRD_PARTY_NOTICES.md`. KLCC and Gunung Kinabalu are two small drawn marks.

**Ports.** All default ports face Laut China Selatan so routes stay at sea: Kuantan, Labuan, Kuching, Kota Kinabalu,
Johor, Bintulu, Kuala Terengganu, Miri, Kota Bharu, Kudat, Mersing, Sibu. This device starts at Kuantan on a PC and at
Labuan on a phone. Saved sites take the next free port in that order and keep it. Labuan's name is gold (owner's pick).
From the 13th device on, a device is only in the list, not on the map.

**Ferries.** One per running file.

| Source | Ferry |
|---|---|
| Browse queue, PS5 Push, AI helpers | between this device and the site; position = transferred ÷ total |
| Upload/download on Ferry's own server | matched to a site by IP address; the size is not known, so the ferry waits mid-route, labelled *receiving* / *sending* with no percentage. No matching site: no ferry |
| Queued, paused, waiting for a decision | no ferry; counted in the device's line |

At most three ferries per route, then "+4 more". On arrival: one ring at the port, then the ferry goes. A failed
transfer has no ring; its device says *1 failed*.

**Last-seen pictures.** When a viewer closes, its last frame is scaled to at most 480 px and shown at that device with
its age (*Seen 12 min ago*). It is kept **in memory only**, never written to disk, because it can show bank, trading or
chat windows. It goes when Ferry closes or the site is deleted. No picture yet: a device drawing. The PC map shows at
most four, newest first. PS5 always uses its drawing.

## What "connected" means

Today a card is online only while Browse is connected to it, so at most one device ever is. New
`DevicePresence` service (`Ferry.App/Services`, used by both apps):

1. Browse is connected to it, or it has an open session on this Ferry's server → **connected**.
2. PS5: never probed (its server takes one connection). It uses the Push service's own status when Push is on;
   otherwise it is *Saved*.
3. Seen in LAN discovery at the site's address → **connected**.
4. Otherwise one TCP connect to the site's port, 2 s limit, closed at once, no login. Only for private LAN and Tailscale
   addresses; a public address is never probed and stays *Saved* until used.

Checks run every 30 s, and only while the Overview/Home is on screen. Two misses in a row make a device offline, so one
dropped packet does not make it flicker.

The probe must not trip our own server: a connect with no login may not count as a failed login or add a write-log line.
A test pins this.

## PC Overview

```
┌ 173 MB/s                              [Edit map] [+ Add device] ┐
│ 3 ferries in transit                                             │
│   Semenanjung  ·····⛴·····  Labuan · Sabah                       │
│        ⛴ ·········⛴······  Sarawak                               │
├──────────────┬──────────────┬──────────────┬─────────────────────┤
│ FERRY-PC     │ Rig 4090     │ Phone        │ (connected only)    │
│ ~~~~~        │ ~~~~~        │ ~~~~~        │                     │
│ [Files][Share]│[Files][Screen][▾]│ [Files] │                     │
└ 2 not connected ▸                               AI helpers are off ┘
```

- Headline: total speed, or **Calm** when nothing moves.
- Click a device's picture or port: opens its screen if it has one, else its files.
- Bottom: this PC first, then connected devices; more than five scroll sideways. The small wave is that device's speed.
- *2 not connected ▸* opens the rest with the same actions, so an offline device is never lost.
- ▾ holds what today's cards have: Play and its app choice, RustDesk, PS5 Push on/off, staging folder, Rescan now, held
  files with *Push anyway*, edit site.
- The AI line keeps the connected count, **Stop AI helpers** and the settings link.
- Under 820 px of page width (the 900 × 560 minimum window) the page uses the phone layout: small map, list below.

## Android Home

- Tabs: **Home**, Files, Queue, Settings, now with icons. Back from any tab goes to Home; Back on Home leaves the app.
- Top 40 %: all of Malaysia, ports and ferries, no pictures and no port names except Labuan. A tap opens the map full
  screen, where it can be swiped sideways and shows the names; Back closes it.
- Below: connected devices as rows (picture or drawing, name, what it is doing, progress bar). Tap = Files. The row's
  Screen button opens the viewer. ⋮ = Edit, Delete, Play, RustDesk, as today.
- Then *Not connected*, *Found on your network*, **+ Add site**, **+ Add PS5**. Nothing from Sites is lost.
- Rows are at least 64 px high: they are drop targets.

## Drag & drop

**PC → any device.** Drop files or folders from Explorer on a port, a screen picture or a device in the bottom row. The
target lights up and says *Send 3 files to Phone*. Ferry connects by itself and queues the upload; Browse keeps its own
connection and folder. A PS5 gets the files through its staging folder when Push is on, otherwise through the one-
connection lease it already has.

**Phone → any device.** Inside Ferry: long-press a file in Files, drag it to the device strip that appears at the top.
From any other app: **Share → Ferry → pick a device**. Android does not reliably allow dragging between apps, so Share
is the main way. Shared files are read through the permission Android gives with the share; nothing else is opened.

**When it cannot work,** say why and what to do, before anything is queued: *Phone is not receiving files. On the phone:
Settings → Share from this phone → Start.* An offline device refuses the drop, except a PS5 with Push on, which keeps it
waiting as today.

**Existing files** use today's question (overwrite, skip, rename). Never a silent overwrite.

## The Ferry folder

- Dropped files land in a folder named `Ferry` in the device's shared folder, made on first use. Per device it can be
  changed in the site editor (*Dropped files go to*). A PS5 keeps its push target.
- **It only holds files. Ferry never opens, installs or runs anything in it**, not on arrival and not later. The server
  accepts files from the network, so running what arrives would let anyone who can upload take over the machine.
- The owner wants to run scripts from this folder one day. That is a separate feature with its own design: the owner
  picks a script on that same machine, sees its contents and presses Run each time. No remote trigger and no AI trigger.

## Edit map

PC: the **Edit map** button. Phone: ⋮ on the full-screen map.

- **Use my own picture**: PNG, JPG or WebP. Decoded, scaled to at most 2560 px and saved again as PNG in Ferry's own
  folder, so location data in a photo is dropped and the original can be moved or deleted. Over 40 MB or 100 megapixels,
  or unreadable: a plain message, and the current map stays. A dark layer keeps text readable.
- **Move ports**: drag them; Done or Cancel. With the keyboard: Tab to a port, arrow keys.
- **Back to Malaysia** and **Reset ports**. Malaysia and the own picture remember their ports separately.
- **Animation**: On / Off. Off, or when the system asks for reduced motion: ferries stand at their real position and
  move only when the percentage does.

Saved in `overview.json` beside the settings (ports as 0–1 fractions). Missing or damaged: Malaysia with default ports,
and the damaged file is kept as `.bad`, as Ferry does elsewhere. Nothing is synced; each device has its own map.

## Building blocks

| Piece | Where | Does |
|---|---|---|
| `MapScene` + `MapLayout` | `Ferry.App/Map` | Pure data and maths: ports, routes, ferry positions, label placement. No UI types, fully unit tested |
| `FerryMapControl` | `Ferry.App/Map` | Draws a `MapScene`. Sea and land are cached as one bitmap per size and theme; only routes, ferries and rings are redrawn |
| `MapViewModel` | `Ferry.App/ViewModels` | Turns queues, server sessions and presence into a `MapScene` on the existing UI tick |
| `DevicePresence` | `Ferry.App/Services` | The rules above; injected clock, probe and discovery |
| `DeviceSender` | `Ferry.App/Services` | Drop on a device: own connection per device, Ferry folder, preflight message, queue; its queue feeds the map |
| `LastScreens` | `Ferry.App/Services` | In-memory pictures per site |
| `OverviewMapStore` | `Ferry.App/Services` | `overview.json` and the own picture |

Ports are real buttons laid over the drawing, so keyboard, screen readers and tooltips work. Port names sit clear of one
another; when ferry labels would overlap, the later one moves below its ferry, then hides (its row still names it).

**Cost limits.** 30 frames a second on the PC and 20 on the phone while a ferry moves; none when nothing moves, the page
is hidden, the window is minimised or the app is in the background. Building the mockup showed why the land must be
cached: redrawing it each frame made rendering time out.

**Theme.** New `Ferry.Map.*` colours in `Tokens.axaml`, dark and light. No colour literals in the views.

## Tests

- `MapLayout`: position for 0, 50 and 100 %; direction both ways; port order; 13th device; three-ferry limit; labels.
- `MapViewModel`: each transfer source; queued shows no ferry; unknown size shows no percentage; server session matched
  and not matched by IP; failed has no ring.
- `DevicePresence`: every rule; PS5 and public addresses are never probed (fake probe counts zero); two misses; stops
  when hidden; a probe against the real `FtpServer` leaves no failed login.
- `DeviceSender`: folder made once; own connection, Browse untouched; PS5 via Push or lease, never a second connection;
  offline and not-sharing messages queue nothing; name clash asks; a dropped `.ps1`, `.bat`, `.exe` or `.apk` is only
  stored; Android share intent with one file, many files, and a permission already gone.
- `LastScreens`: nothing written under the app folder; gone on site delete.
- `OverviewMapStore`: round trip, damaged file, metadata dropped, oversized and broken pictures, original deleted.
- Pages: existing Overview, Push, AI and Sites behaviours still reachable; 900 × 560; light theme; Back rules on phone.
- `FerryMapControl`: land bitmap is built once for 100 frames; no frame requested when idle or hidden.
- README screenshots taken again (they are still v0.10.0), sample data only.
- By hand: PC + phone + PS5 with real transfers; 10 minutes on Home with a transfer running, phone not hot.

## Build order

1. Map data, `MapScene`, `MapLayout`
2. `FerryMapControl` with cached land, both themes
3. `DevicePresence`
4. `MapViewModel` with all transfer sources
5. PC Overview, everything from the old page moved over
6. `DeviceSender` and PC drag & drop
7. `LastScreens`
8. `OverviewMapStore` and Edit map
9. Android Home and tab icons
10. Phone drag to device and Share → Ferry
11. Screenshots, user guide, notices, version 0.14.0. README and roadmap still say the phone is view only: correct them

Work happens on branch `feat/malaysia-map`. Merge, tag and push only when the owner says so.

## Claude's calls, for the owner to check

- Last-seen pictures live in memory only and are gone after a restart.
- "Connected" includes devices that merely answer on the network, not only the one open in Browse.
- PS5 without Push shows *Saved*, since checking it would use its only connection.
- An upload from the phone into this PC's server shows a ferry without a percentage, because FTP does not send the size.
- The port order, Kuantan for a PC and Labuan for a phone, and the frame rates.

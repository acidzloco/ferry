# Ferry UI direction — chosen: Style C "Featured card" (2026-12-16)

Source mock (approved by owner): `docs/mockups/overview-c-featured.html`
(open in a browser; click sidebar / add `#browse` to see the Files page).

This is a visual/UX spec for the Avalonia app (`src/Ferry.App`). It is a re-skin plus one
new page (Overview). Behaviour, Core, bindings and tests stay as they are; do not add
features here. Phase 1b (IFileSystem + security hardening) comes first; this UI pass
follows on its own branch, test-first, per-file one editor.

## Hard constraints (from the owner + DeepSeek review)

- **No live screen thumbnails** on cards in this pass. Plain status + address only.
- **`View screen` / `Screen` button = launch RustDesk** to that device (view-only via Ferry
  is a later phase). If RustDesk is not installed, the button opens a short dialog with a
  link, it does not install anything.
- **`Play` button = launch Moonlight (PC) / chiaki-ng or PS Remote Play (PS5)** if detected;
  hidden or disabled with a "not installed" tooltip when missing. Never bundle those apps.
- **AI helpers card is off by default**: it explains what MCP is and points at Settings —
  no server, no tools in this pass.
- Ferry stays MIT: launch external apps only, no code copied from AGPL/GPL projects.
- Delete nothing existing: Browse keeps every behaviour (drag-drop, F5, F2, Del, conflict
  dialog, queue, "Always on" card on Server page, settings). This is a visual pass plus
  the new Overview page.

## Design tokens (lift from the mock, CSS → Avalonia resources)

Colors (dark only for now; keep Light theme readable with an equivalent light set):

| Token | Value | Use |
|---|---|---|
| bg base | `#0f1215` | window background |
| bg sidebar | `#0a0d10` (with faint teal/violet radial glows at 6-10% alpha) | nav pane |
| card | `#171d24` | cards, panes, list container |
| card hover / raised | `#1c232b` | hover row, inputs |
| line | `#252e38` | 1px borders, dividers (`#1e262e` inner) |
| ink | `#f1f5f8` | headings, primary text |
| ink-2 | `#c3cdd6` | body text |
| muted | `#8391a0` | labels, metadata |
| mint (accent) | `#5fe3c0` (hover `#8ff0d6`, ink on mint `#052019`) | primary buttons, active nav, progress |
| amber | `#f0b35a` | folders, phone glyph |
| violet | `#b4a4ff` | PS5 glyph, .pkg files |
| red | `#ff7b72` | destructive (not used in mock yet) |

Type: `"Segoe UI Variable Display"/"Segoe UI"` for UI, sizes — page title 30 (semi-bold,
-0.6 letter-spacing), hero device name 42/720, card title 16.5, body 14.5, metadata 12.5,
mono values `"Cascadia Code"/Consolas` 12-13.5. Mono for addresses, sizes, paths, progress.

Shape: radius 16 (cards/panes), 11 (buttons, inputs), 9-10 (small buttons, glyph tiles),
999 (status pills). Buttons: 40px tall default / 34px small; glyph tile 38x38 (`#1d2530`).
Spacing: main padding 30/36, card padding 16-26, grid gap 14-18. Sidebar 220 wide.

## Layout rules

- **New page `Overview` = first nav item and default page** when Ferry opens. Existing nav
  order after it: Browse, Server, Sites, Settings (keep their current pages; just re-skin).
- Sidebar: brand (mint rounded square "F" + "Ferry"), 5 nav items with icons (19px,
  stroke 1.6), active item = teal text + teal icon + 10% teal pill, no boxes. Bottom:
  status lines (Tailscale connected / Server on · 2121) + version.
- **Overview** (Monitor/Operate surface, no marketing framing):
  - Header: "Your devices" 30px + one-line subtitle; right: `+ Add device` (ghost btn).
  - 2-column grid: left = **featured card** for this PC (4090): status pill "Online",
    "· Tailscale <ip>", name 42px, one-line description (OS · GPU · server port),
    3-column key/value strip (Role / Transfers / MCP), row of buttons:
    `Files` (primary mint) · `View screen` · `Play`.
  - right column = stacked device cards (PS5, Phone, Laptop): glyph tile, name, subtitle
    (model/FW), status dot + word on the right, mono address line, buttons `Files`/`Play`
    (PS5 has Files + Play; phone has Files; offline laptop has none). Offline = grey dot,
    `#55616d`.
  - full-width dashed-border strip below: "AI helpers are off" + one sentence + C/G/D
    avatar dots + `Turn on in Settings` button (navigates to Settings).
  - Device data source for now: this PC = local machine name (Environment.MachineName) and
    actual server state/port; PS5/Phone/Laptop entries come from saved **sites** (each site
    = a device card with its protocol/port); Tailscale IP list is Phase 1b discovery —
    until then show the saved host. Do not invent fake online states: derive `Online` from
    the site's last known state or show "Saved · not connected".
- **Browse** (restyle of the existing page, mock C #browse):
  - Header "Files" + subtitle `<site> · <proto> · connected/not connected`, Disconnect
    button at right.
  - Segmented control `This PC` | `<site>` switching between the local pane and the remote
    pane in ONE wide pane (drop zone line at the bottom: "Drop files here to upload to …").
  - Breadcrumbs as mono path segments (`C:` › `Users` › `acidz` › `Downloads`), not an
    editable text box; clicking a segment navigates; clicking the last opens nothing extra.
  - Rows: 11px/20px padding, 14px text, file icon 17px (amber folder, violet .pkg, grey
    file), mono size + modified right-aligned, per-row quick action (`Open` / `Send` /
    `Get`), hover `#1b222a`, selected `#1a2a2b` + 3px mint inset bar. Column header row
    (NAME / SIZE / MODIFIED) in 11px uppercase muted.
  - Transfers: single 6px mint progress bar with `% · MB/s` mono + Pause/Cancel small
    buttons, pinned under the pane; when empty, collapse to a thin bar "No transfers".
- Server, Sites, Settings pages: same tokens (cards instead of default controls, 1px
  borders, mono values, Add user as primary mint, Remove as red text button, etc.). No
  layout rework required in this pass.

## Acceptance checklist (headless screenshots at 1280x800, FERRY_SCREENSHOTS)

- [x] Overview renders with the real local device + saved sites; no placeholder online
      states; `Play` disabled with tooltip when the app is not installed; `View screen` (Ferry's own
      viewer, always available) is hidden on PS5/Phone sites.
- [x] `Files` on a device card opens Browse with that site selected.
- [x] Browse still passes every existing view-model test; new layout has no clipped
      breadcrumb and no truncated button label at 900x560 minimum window size.
- [x] Light theme: all tokens mapped, contrast readable (no hard-coded dark hex in views).
- [x] Screenshots re-rendered into `docs/screenshots/` from off-screen frames only; demo
      path in screenshots is a neutral path (no `C:\ai\...` or username).
- [x] All existing tests + new snapshot/layout tests green; `dotnet build -c Release` 0
      warnings.
      (v0.6.0: 590 tests — Screen 153, Core 196, App 241; every page also tested at 900x560.)

## Suggested test-first slices (one commit each)

1. Theme resources (`Tokens.axaml` + light/dark variants) + style for Button/Card/NavItem.
2. Overview page + `OverviewViewModel` (real this-PC device, saved sites list, open site → Browse).
3. Browse restyle (segmented pane switch, breadcrumbs, rows, transfer bar).
4. Server / Sites / Settings token pass.
5. Off-screen screenshots + README screenshots + checklist above.

## Addendum 2026-12-16 — after Remote Screen v1 (owner-approved)

The owner approved these changes to the doc above (Remote Screen v1 shipped in v0.5.0/v0.5.1, after this doc was written):

1. **View screen** opens **Ferry's own viewer** (site's screen port). The RustDesk launch above is dropped.
2. **Sidebar, 6 items:** Overview (default) · Browse · Server · Remote screen · Sites · Settings.
3. **Featured "This PC" card:** no View screen to itself; it shows remote-screen state (Off / Listening /
   *X is viewing*) and a button to the Remote screen page.
4. **Site kind:** new `Kind` on sites (PC / PS5 / Phone / Other). Old sites.json without it = **PC**; the
   `+ PS5` preset sets PS5. Never guessed from name or port. **View screen hidden for PS5 and Phone.**
   Card glyphs come from Kind.
5. **"Host screen locked — waiting…"** on the viewer: a `Paused` protocol message, sent only to viewers that
   say they understand it (`Hello.Features` contains `"paused"`). Protocol `Version` stays 1: the current
   codec rejects any other version, so a bump would break old viewers and old hosts both ways.
   Tests: new host + viewer without the feature never gets `Paused` and streams; new viewer + host that never
   sends it streams.
6. Fix in the same pass: sharing notice placement at 150% DPI, viewer status bar text clipped at the left,
   Style C look for the Remote screen page and viewer window.

Owner's notes kept: neutral demo paths in screenshots, a 900×560 minimum-size test, **v0.6.0** when Style C is
done (before the Security Audit Pass).

**Ruling (Claude): Browse stays two panes (This PC | site), restyled.** The mock's single pane with a
segmented switch would remove drag between panes, which the "Delete nothing existing" constraint above
protects. Breadcrumbs, rows, column header, per-row action and the transfer bar from the mock apply to each
pane. Cost if wrong: the single-pane layout is a later, separate change.

# Contributing to Ferry

## Before you send a change

- **Found a better way?** Please send it back as a pull request, so everyone who uses Ferry gets it. For a big change, open an
  issue first.
- **Only send work you have the right to share.** If part of it comes from somewhere else, say where and under which licence.
- **Your contribution is licensed under the [MIT License](LICENSE)**, like the rest of this repository. You keep your copyright.
- **It may be used in both Ferry and Ferry Pro.** Ferry Pro is a separate, closed-source version that is planned to be sold.
  If you don't want your work used there, please don't send it.
- **You get credit.** Your name stays in the commit history, and copyright and licence notices are kept.
- **You get an answer.** If a change isn't accepted, we say why.

Using the Ferry name or logo in your own version? See the [name and logo policy](TRADEMARK_POLICY.md).

## Adding a Ship or Map Theme

All fleet visuals live under `themes/` and are decoupled from streaming, input, and networking code.

### Add a new ship to `themes/borneo/`

1. Drop a transparent top-down or side-profile SVG into `themes/borneo/ships/<ship_id>.svg` (square `viewBox="0 0 128 128"`, bow facing right `+X` so route rotation aligns automatically).
   - A side-view picture works too: a square transparent PNG (bow right), plus an `art` block in `theme.json`: `waterline` and `box` as fractions of the picture, `material` (`wood`/`steel`), optional `muzzle` and `sink` (`roll`, `dive`, `ghost`; default: breaks in two). The built-in ships are modelled in `tools/fleet/` (`blender -b --factory-startup -P tools/fleet/ships.py -- <out>`, then `python tools/fleet/pack.py <out> themes/borneo`).
2. Register the ship in `themes/borneo/theme.json` under `ships` with `id`, `label`, `sprite`, `anchor` (`[0.5, 0.5]` recommended), and `scale` (`0.8`–`1.4`).
3. Optional: assign it as a default in `defaultsByDeviceKind` (`desktop`, `laptop`, `tablet`, `phone`, `ps5`, or `other`).
4. Record the asset source and license (MIT or CC0 / Public Domain only) in `themes/borneo/LICENSE-ASSETS.md`.
5. Verify all three device states on the map: `streaming` (sailing along route), `idle` (docked at port), and `offline` (cannon-shot hit animation on disconnect).

### Create a new theme pack

1. Copy `themes/borneo/` to `themes/<your_theme_id>/`.
2. Update `id`, `name`, `map.svg`, and normalized (`0.0`–`1.0`) coordinates in `routes.json` with 8 route slots so every concurrent device gets its own lane.
3. Keep PRs asset-only when adding themes or ships so reviews stay fast and safe.

### Ship Class Traffic Roles (Suggested)

| Ship Class | Asset ID | Suggested Traffic Role |
| --- | --- | --- |
| Soviet Carrier | `carrier_ussr` | Main host PC / core server |
| Oil Tanker (VLCC) | `tanker` | Heavy 4K streams, large files, or continuous backup |
| Light Warship | `warship_light` | Operator workstation or control phone |
| Pirate Ship / Ferry | `pirate_ship` / `ferry` | Daily laptop or secondary tablet screen |
| Rakit Buluh / Perahu Panjang | `rakit_buluh` / `perahu_panjang` | PS5, small phone, or casual edge node |

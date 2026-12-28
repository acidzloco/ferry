"""Shrinks the renders into the theme and writes each ship's art numbers into theme.json.
python tools/fleet/pack.py <render folder> themes/borneo"""
import sys, json, glob, os
from PIL import Image
src, theme = sys.argv[1:3]; SIZE = 384
LABEL = {"pirate_ship": "Pirate Ship", "jong_nusantara": "Jong Nusantara", "battleship": "Battleship", "ocean_liner": "Ocean Liner",
         "offshore_supply": "Offshore Supply Vessel", "container_ship": "Container Ship", "cruise_ship": "Cruise Ship",
         "perahu_panjang": "Perahu Panjang", "rakit_buluh": "Rakit Buluh", "lancang_diraja": "Lancang Diraja", "lanun_sulu": "Lanun Sulu", "bot_kolek": "Bot Kolek",
         "kapal_hantu": "Kapal Hantu", "naga_laut": "Naga Laut", "kapal_wap": "Kapal Wap", "carrier_ussr": "Soviet Carrier", "warship_light": "Light Warship",
         "kapal_selam": "Kapal Selam", "stealth": "Stealth", "ferry": "Ferry", "tanker": "Oil Tanker (VLCC)", "speedboat": "Speedboat", "jetski": "Jet Ski", "mini_sub": "Mini-Sub"}
SCALE = {"battleship": 1.1, "ocean_liner": 1.12, "container_ship": 1.12, "cruise_ship": 1.12, "carrier_ussr": 1.2, "tanker": 1.15, "speedboat": .85, "jetski": .7, "mini_sub": .8, "bot_kolek": .88, "rakit_buluh": .85, "naga_laut": 1.12}
MUZZLE = {"battleship": [.95, .47], "pirate_ship": [.74, .62], "warship_light": [.87, .53], "stealth": [.84, .5], "naga_laut": [.93, .33]}
SINK = {"perahu_panjang": "roll", "bot_kolek": "roll", "speedboat": "roll", "jetski": "roll", "mini_sub": "dive", "offshore_supply": "roll", "kapal_selam": "dive", "naga_laut": "dive", "kapal_hantu": "ghost"}
STEEL = {"battleship", "ocean_liner", "offshore_supply", "container_ship", "cruise_ship", "carrier_ussr", "warship_light", "kapal_selam", "stealth", "ferry", "tanker", "speedboat", "jetski", "mini_sub"}
path = os.path.join(theme, "theme.json"); t = json.load(open(path, encoding="utf-8"))
for f in sorted(glob.glob(src + "/*.png")):
    i = os.path.basename(f)[:-4]; im = Image.open(f).convert("RGBA").resize((SIZE, SIZE), Image.LANCZOS)
    b = im.getchannel("A").point(lambda a: 255 if a > 40 else 0).getbbox()
    im.save(os.path.join(theme, "ships", i + ".png"), optimize=True)
    art = {"waterline": json.load(open(f[:-4] + ".json"))["waterline"], "box": [round(x / SIZE, 3) for x in b], "material": "steel" if i in STEEL else "wood"}
    if i in MUZZLE: art["muzzle"] = MUZZLE[i]
    if i in SINK: art["sink"] = SINK[i]
    ship = {"id": i, "label": LABEL[i], "sprite": f"ships/{i}.png", "anchor": [.5, .5], "scale": SCALE.get(i, 1.0), "art": art}
    at = next((k for k, s in enumerate(t["ships"]) if s["id"] == i), None)
    if at is None: t["ships"].append(ship)
    else: t["ships"][at] = ship
json.dump(t, open(path, "w", encoding="utf-8", newline="\n"), indent=2, ensure_ascii=False); print(len(t["ships"]), "ships")

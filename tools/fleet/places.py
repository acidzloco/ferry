"""Landmarks for the map. blender -b --factory-startup -P tools/fleet/places.py -- <out folder> [names]"""
import sys, os, math, random, json
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from kit import *
from ships2 import _prism, _roof

def _palm(x, y, z, s=1.0, seed=1):
    trunk = mat("ptrunk", "#8A6540", .8, vary=.2, planks=6); leaf = mat("pleaf", "#2FA05A", .6, vary=.25); rnd = random.Random(seed); lean = (rnd.random()-.5)*.5*s
    tube(bend([(x, y, z), (x+lean*.3, y, z+.7*s), (x+lean, y, z+1.5*s)]), .07*s, trunk, .045*s)
    for i in range(9):
        a = i*math.tau/9+rnd.random()*.3; d = Vector((math.cos(a), math.sin(a), 0)); p = Vector((x+lean, y, z+1.5*s)); n = Vector((-d.y, d.x, 0))
        c = [p, p+d*.35*s+Vector((0, 0, .2*s)), p+d*.72*s+Vector((0, 0, .06*s)), p+d*.98*s+Vector((0, 0, -.3*s))]; w = [.02, .13, .1, .01]
        V = [q+n*w[j]*s*o for j, q in enumerate(c) for o in (-1, 1)]; mesh("frond", V, [(2*j, 2*j+1, 2*j+3, 2*j+2) for j in range(3)], leaf, smooth=True, solid=.02)

def terminal():
    wh = mat("fwhite", "#F8FAF9", .4, vary=.03); teal = mat("fteal", "#119B8A", .4, .05, vary=.05); dk = mat("ftile", "#0F1215", .4); mint = mat("fmint", "#5EEAD4", .4, emit=.3); gl = mat("tglass", "#1D5A6E", .08, .4); lit = mat("tlit", "#FFD07A", emit=1.1)
    deck = mat("tdeckw", "#B98555", .8, vary=.2, stripes=4); pile = mat("tpile", "#5A4636", .8, vary=.3); con = mat("tcon", "#C9CFD2", .8, vary=.08); gold = mat("gold", "#E8B040", .3, .85); org = mat("oorg", "#FF7A1A", .5); red = mat("jred", "#C8342B", .5); steel = mat("tst", "#5C6B7A", .4, .4)
    box((-.4, .3, .55), (10.2, 4.6, .3), con, .05); box((-.4, .3, .83), (10.3, 4.7, .06), deck, .01); box((6.1, -.6, .62), (3.2, 1.5, .22), deck, .03)   # quay and finger pier
    for x in [-5.2+i*1.15 for i in range(10)]: [tube([(x, y, -.9), (x, y, .6)], .13, pile) for y in (-1.8, .2)]
    for x in (5.3, 6.3, 7.4): [tube([(x, y, -.9), (x, y, 1.05 if y < -1 else .7)], .11, pile) for y in (-1.25, .05)]
    for x in [-5.0+i*1.3 for i in range(8)]: tube([(x, -2.08, .35), (x, -2.2, .35)], .2, dk, n=16)
    _prism([(-4.3, .88), (-4.3, 2.55), (2.7, 2.95), (2.9, .88)], 2.6, wh, y=.7, bevel=.05)                                   # hall
    for i in range(12): x = -4.0+i*.56; box((x, -.62, 1.05), (.44, .05, 1.15), lit if i % 4 != 1 else gl, .01)
    box((-.7, -.63, 2.28), (6.7, .06, .14), teal, .01)
    N = 40; V = []                                                                                                       # sweeping wave roof
    for i in range(N+1):
        u = i/N; x = -5.2+7.95*u; z = 2.75+.42*math.sin(u*math.pi*2.6-.7)+.95*u*u
        V += [(x, -1.55, z-.12), (x, .7, z+.28), (x, 2.7, z-.12), (x, 2.6, z-.3), (x, .7, z+.08), (x, -1.45, z-.3)]
    F = [(6*i+j, 6*i+6+j, 6*i+6+(j+1) % 6, 6*i+(j+1) % 6) for i in range(N) for j in range(6)]; mesh("wave", V, F+[tuple(range(6)), tuple(range(6*N+5, 6*N-1, -1))], teal, smooth=False); tube([V[6*i] for i in range(N+1)], .055, mint)
    for x, t in ((-4.9, 2.55), (-2.4, 2.9), (.3, 2.7), (2.45, 3.6)): tube([(x, -1.4, .85), (x, -1.4, t)], .06, wh); tube([(x, -1.4, t-.7), (x+.45, -1.45, t-.02)], .035, wh)
    box((3.35, 1.0, .88), (1.05, 1.05, 4.4), wh, .06, taper=.86); box((3.35, 1.0, 5.2), (1.7, 1.7, .16), wh, .04); box((3.35, 1.0, 5.34), (1.42, 1.42, .72), gl, .05, taper=1.14); box((3.35, 1.0, 6.04), (1.95, 1.95, .16), teal, .05)   # control tower
    [tube([(3.35+a*.75, 1.0-.77, 5.36), (3.35+a*.84, 1.0-.86, 6.06)], .03, wh) for a in (-.95, -.33, .33, .95)]
    tube([(3.35, 1.0, 6.2), (3.35, 1.0, 7.7)], .05, steel, .02); box((3.35, 1.0, 6.75), (.8, .1, .14), wh, .02, rot=.5); ball((3.35, 1.0, 7.72), .1, mat("redl", "#FF3B30", emit=5))
    box((3.35, .47, 3.72), (1.0, .08, 1.3), dk, .05); box((3.12, .41, 3.87), (.2, .05, 1.0), mint, .01); box((3.4, .41, 4.67), (.66, .05, .2), mint, .01); box((3.32, .41, 4.27), (.5, .05, .18), wh, .01)   # Ferry's own F
    tube([(-3.0, -1.35, 3.62), (-3.0, -1.3, 3.62)], .5, wh, n=30); tube([(-3.0, -1.42, 3.62), (-3.0, -1.35, 3.62)], .42, dk, n=30); tube([(-3.0, -1.45, 3.62), (-3.0, -1.45, 3.92)], .03, mint); tube([(-3.0, -1.45, 3.62), (-2.8, -1.45, 3.55)], .03, mint); tube([(-3.0, -1.2, 2.7), (-3.0, -1.2, 3.3)], .07, wh)   # clock
    tube([(4.6, -.5, .95), (5.6, -.6, 1.5), (7.3, -.6, 1.75)], .05, wh); [tube([(4.8+i*.42, -1.2, .75), (4.8+i*.42, -1.2, 1.12)], .025, wh, n=6) for i in range(7)]; tube([(4.8, -1.2, 1.12), (7.4, -1.2, 1.12)], .025, wh)
    box((6.0, -.55, 1.55), (2.6, .75, .5), gl, .05); box((6.0, -.55, 2.05), (2.75, .9, .08), teal, .03); [tube([(x, -.55, .75), (x, -.55, 1.55)], .06, wh) for x in (5.0, 6.9)]                                       # covered gangway
    tube([(7.45, -.6, .7), (7.45, -.6, 2.3)], .07, red); ball((7.45, -.6, 2.42), .17, mat("bcn", "#5BFF9A", emit=1.5))
    for i, x in enumerate((-4.9, -3.6, -1.2, .2, 1.6)): _palm(x, -1.75, .86, .9 if i % 2 else 1.1, i+3)
    for x in (-2.2, 2.4): tube([(x, -1.95, .86), (x, -1.95, 2.0)], .03, steel); ball((x, -1.95, 2.08), .1, lit)
    for i, c in enumerate((org, teal, red, wh)): box((-.6+i*.3, -1.85, .87), (.2, .2, .26+.05*(i % 2)), c, .03)
    for i, x in enumerate((-4.6, -4.2, -3.8)): tube([(x, 2.3, .9), (x, 2.3, 4.9)], .03, wh); sail([(x, 2.3, 4.9), (x-.0+.75, 2.2, 4.85), (x+.75, 2.2, 4.4), (x, 2.3, 4.45)], (0, -.1, 0), (red, wh, mint)[i])
    return dict(width_units=14.6, centre=(1.0, 0, 3.0), pitch=12)

def twin_towers():
    st = mat("wst", "#C7D6DE", .22, .55, vary=.05); ring = mat("wring", "#EEF5F8", .3, .3); gl = mat("wgl", "#27637D", .1, .5); lit = mat("wlit", "#FFD88A", emit=1.2); pod = mat("wpod", "#D9D2C4", .6, vary=.06); teal = mat("neon", "#22F0D0", emit=1.5); spire = mat("wsp", "#F4FAFD", .2, .6); grass = mat("wgr", "#2E8E57", .9, vary=.2); water = mat("wwa", "#3BC3DE", .1, emit=.25)
    rnd = random.Random(4); tube([(0, 0, -.12), (0, 0, .02)], 4.3, grass, n=48); tube([(0, -2.5, 0), (0, -2.5, .06)], 1.2, water, n=32); [tube([(x, -2.5, .05), (x, -2.5, .5+.3*(i % 2))], .05, ring, .01) for i, x in enumerate((-.7, -.35, 0, .35, .7))]
    _prism([(-3.0, 0), (-2.9, 1.0), (2.9, 1.0), (3.0, 0)], 2.2, pod, bevel=.05); [box((-2.7+i*.36, -1.12, .25), (.22, .04, .5), lit if i % 4 else gl, .01) for i in range(16)]; tube([(-.0, -.9, .9), (0, -.9, 1.2)], .8, gl, .3, 24)
    def star(x, z0, z1, r0, r1, m, pts=8, dip=.86, lift=0):                      # eight-lobed plan
        n = pts*4; V = []
        for z, r in ((z0, r0), (z1, r1)):
            for i in range(n): a = i*math.tau/n+math.pi/8; q = r*(dip+(1-dip)*abs(math.cos(a*pts/2))); V.append((x+q*math.cos(a), q*math.sin(a), z))
        mesh("star", V, [(i, (i+1) % n, n+(i+1) % n, n+i) for i in range(n)]+[tuple(range(n))[::-1], tuple(range(n, 2*n))], m)
    for x in (-1.62, 1.62):
        z = .9
        for k, (hgt, r) in enumerate(((6.6, 1.06), (1.35, .92), (1.0, .76), (.75, .58), (.55, .40))):
            floors = max(2, int(hgt/.27)); f = hgt/floors
            for i in range(floors): star(x, z, z+f*.62, r*.965, r*.965, lit if rnd.random() < .33 else gl); star(x, z+f*.62, z+f, r, r, st); z += f
            star(x, z-.03, z+.07, r*1.05, r*1.03, ring)
        tube([(x, 0, z), (x, 0, z+.5)], .3, st, .15, 20); [tube([(x, 0, z+.5+.16*i), (x, 0, z+.58+.16*i)], .17-.025*i, ring, n=16) for i in range(4)]; tube([(x, 0, z+.4), (x, 0, z+2.0)], .07, spire, .02); ball((x, 0, z+1.25), .15, spire); ball((x, 0, z+2.02), .06, teal)
    for z in (4.55, 4.85): box((0, 0, z), (1.6, .42, .2), gl, .02); box((0, 0, z+.2), (1.65, .5, .06), ring, .01)
    tube([(0, 0, 4.55), (-.95, 0, 2.6)], .075, ring); tube([(0, 0, 4.55), (.95, 0, 2.6)], .075, ring); ball((0, 0, 4.5), .15, ring)
    for i, (x, y) in enumerate(((-3.4, -1.3), (3.4, -1.3), (-2.3, -2.3), (2.3, -2.3), (-1.55, -3.1), (1.55, -3.1))): _palm(x, y, 0, .8, i+20)
    return dict(width_units=15.2, centre=(0, 0, 6.2), yaw=14, pitch=9)

PLACES = {f.__name__: f for f in (terminal, twin_towers)}
if __name__ == "__main__":
    args = sys.argv[sys.argv.index("--")+1:]; out = os.path.abspath(args[0]); os.makedirs(out, exist_ok=True)
    for name in args[1:] or PLACES:
        reset(); wl = render(os.path.join(out, name+".png"), **PLACES[name]())
        with open(os.path.join(out, name+".json"), "w") as f: json.dump({"waterline": round(wl, 4)}, f)
        print("DONE", name)

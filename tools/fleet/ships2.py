"""The second half of Ferry's fleet. Used by ships.py."""
import math, random
from kit import *

def _s(a, b, x): x = max(0, min(1, (x-a)/(b-a))); return x*x*(3-2*x)
def _wood():
    return dict(teak=mat("teak", "#8A4E28", .65, vary=.32, planks=4.2, bump=.3), low=mat("jlow", "#3E2519", .8, vary=.4, planks=4.2), deck=mat("deck", "#B4854C", .8, vary=.2, stripes=3),
        gold=mat("gold", "#E8B040", .3, .85), red=mat("jred", "#A62B24", .55, vary=.15), mast=mat("mast", "#7A5230", .7), rope=mat("rope", "#4A3522", .9), black=mat("black", "#17120F", .6),
        atap=mat("atap", "#8F7440", .95, vary=.45, stripes=7, bump=.5), glow=mat("glow", "#FFA338", emit=1.5), cream=mat("cream", "#E9D3A2", .7, vary=.15), green=mat("jgreen", "#1F6B57", .55))
def _navy():
    return dict(steel=mat("steel", "#9AA9B6", .5, .15, vary=.13), dk=mat("steeldk", "#5C6B7A", .5, .2, vary=.12), red=mat("bred", "#8C2B26", .6, vary=.2), blk=mat("boot", "#1A1D21", .5),
        glass=mat("glass", "#0F2E40", .1, .3), white=mat("white", "#EDF1F4", .5), gun=mat("gun", "#3C464F", .35, .6), teal=mat("teal", "#2DD4BF", emit=.3), lit=mat("lit", "#FFD27A", emit=1.4), redl=mat("redl", "#FF3B30", emit=6))
def _roof(x, z, w, d, hh, m, ridge, horn=0.0):
    v = [(x-w/2, -d/2, z), (x+w/2, -d/2, z), (x+w/2, d/2, z), (x-w/2, d/2, z), (x-w/2-.2, 0, z+hh), (x+w/2+.2, 0, z+hh)]
    mesh("roof", v, [(0,1,5,4), (2,3,4,5), (1,2,5), (3,0,4), (3,2,1,0)], m, solid=.05); tube([v[4], v[5]], .05, ridge)
    if horn:
        for q, s in ((4, -1), (5, 1)): tube([v[q], (v[q][0]+s*.22, 0, v[q][2]+horn)], .045, ridge, .012)
def _man(x, y, z, shirt, skin, s=1.0):
    tube([(x, y, z), (x, y, z+.42*s)], .13*s, shirt, .10*s); ball((x, y, z+.56*s), .115*s, skin)
def _prism(prof, w, m, y=0, bevel=.03, taper=1.0):
    n = len(prof); v = [(a, y+s*w/2, b) for s in (-1, 1) for a, b in prof]
    return mesh("prism", v, [tuple(range(n)), tuple(range(2*n-1, n-1, -1))]+[(i, i+n, (i+1)%n+n, (i+1)%n) for i in range(n)], m, bevel=bevel)
AX = lambda a: (Vector((math.cos(a), math.sin(a), 0)), Vector((math.sin(a), -math.cos(a), 0)))

def perahu_panjang():
    w = _wood(); skin = mat("skin", "#9C6240", .7); blk = w["black"]; white = mat("bone", "#F4EEDF", .6); org = mat("beak", "#F08A24", .4); shirts = [w["red"], w["green"], mat("sh3", "#2F6FB5", .7), mat("sh4", "#E8A32C", .7)]
    h = Hull(11.6, lambda u: max(.05, .72*(1-abs(2*u-1)**3.4)), lambda u: .72+1.35*abs(2*u-1)**3.2, lambda u: -.42+.75*abs(2*u-1)**4, rake_bow=1.4, rake_stern=1.0, full=.45)
    h.build([(.05, w["low"]), (lambda u: .74, w["teak"]), (lambda u: .9, blk), (lambda u: 9, w["red"])], deck_t=.7, deck_mat=w["deck"]); h.rail(1.0, .05, w["gold"]); h.rail(.74, .03, w["cream"])
    for i in range(19):                                 # woven triangle band
        u = .12+i*.0422; p = h.at(u, .82); ball((p.x, p.y-.02, p.z), .05, w["cream"] if i % 2 else w["gold"])
    b = h.at(1, 1)                                      # hornbill prow
    tube(bend([b+Vector((-.25, 0, -.1)), b+Vector((.1, 0, .5)), b+Vector((.12, 0, 1.0)), b+Vector((.42, 0, 1.28))]), .2, blk, .17, 12)
    H = b+Vector((.5, 0, 1.36)); ball(H, .27, blk); ball(H+Vector((.05, -.21, .06)), .075, white); ball(H+Vector((.07, -.27, .06)), .035, blk)
    tube([H+Vector((.12, 0, 0)), H+Vector((.62, 0, .0)), H+Vector((1.02, 0, -.26))], .15, org, .02); tube([H+Vector((-.05, 0, .22)), H+Vector((.3, 0, .34)), H+Vector((.55, 0, .52))], .12, w["red"], .03)
    s = h.at(0, 1)
    for k in range(5): tube([s+Vector((.1, 0, -.1)), s+Vector((-.35-.13*k, 0, .55+.24*k)), s+Vector((-.75+.02*k, 0, .8+.38*k))], .06, white if k % 2 else blk, .025)
    for i in range(7):                                  # paddlers, all on the stroke
        x = -3.1+i*1.0; _man(x, -.1, .45, shirts[i % 4], skin, 1.35); ball((x, -.1, 1.29), .165, w["cream"], .45)
        tube([(x+.02, -.22, .95), (x+.28, -.8, .62), (x+.12, -.98, .1)], .035, w["mast"]); box((x+.10, -1.0, -.42), (.2, .05, .55), w["mast"], .02)
    tube([(4.1, 0, .9), (4.1, 0, 2.0)], .03, w["mast"]); sail([(4.1, 0, 2.0), (3.35, -.1, 1.9), (3.35, -.1, 1.5), (4.1, 0, 1.45)], (0, -.12, 0), w["red"])
    return dict(width_units=14.4, centre=(.2, 0, 1.5))

def rakit_buluh():
    w = _wood(); bam = [mat("bam%d" % i, c, .5, vary=.18, stripes=1.4) for i, c in enumerate(("#C9A548", "#B58F38", "#A9B04A"))]; cut = mat("cut", "#F0DFA0", .8); leaf = mat("leaf", "#4C8C3A", .8, vary=.3); skin = mat("skin", "#9C6240", .7); pot = mat("pot", "#B5573A", .7)
    rnd = random.Random(3)
    for lay, z in ((0, -.18), (1, .14)):
        for i in range(9):
            y = -1.5+i*.375; a = -3.9-rnd.random()*.35; b = 3.9+rnd.random()*.45; tube([(a, y, z), (b, y, z)], .19, bam[(i+lay) % 3], n=12); tube([(b-.02, y, z), (b+.02, y, z)], .15, cut, n=12); tube([(a-.02, y, z), (a+.02, y, z)], .15, cut, n=12)
            for k in range(6): x = a+.6+k*1.35; tube([(x-.02, y, z), (x+.02, y, z)], .205, w["mast"], n=12)
    for x in (-3.0, -.9, 1.4, 3.1): tube([(x, -1.75, .38), (x, 1.75, .38)], .1, bam[1]); [tube([(x-.08, -1.55+i*.75, -.35), (x+.08, -1.55+i*.75, .5)], .05, w["rope"]) for i in range(5)]
    for x in (-2.3, .5):
        for y in (-1.0, 1.0): tube([(x, y, .3), (x, y, 2.15)], .075, bam[0])
    box((-.9, 1.0, .4), (2.8, .06, 1.6), w["atap"], .01); box((-1.75, -1.0, .4), (1.1, .06, 1.55), w["atap"], .01); _roof(-.9, 2.1, 3.7, 2.9, 1.15, w["atap"], bam[1], .3)
    for i in range(5): tube([(-2.5+i*.8, -1.42, 2.14), (-2.55+i*.8, 0, 3.27)], .03, bam[1])
    tube([(.6, -1.35, 2.1), (.6, -1.35, 1.75)], .01, w["rope"], n=4); ball((.6, -1.35, 1.6), .17, w["glow"], 1.2)
    _man(2.35, -.3, .4, w["red"], skin, 1.9); tube([(2.35, -.3, 1.5), (2.35, -.3, 1.62)], .42, w["atap"], .05, 16); tube([(1.95, -.65, 3.1), (2.75, -.75, .8), (3.2, -1.7, -1.3)], .045, bam[0])
    ball((-3.3, -.7, .65), .3, pot); tube([(-3.3, -.7, .9), (-3.3, -.7, 1.05)], .14, pot, .2); ball((-2.8, -1.2, .55), .2, leaf)
    for i in range(5): tube([(1.25+i*.1, -1.05, .45), (1.2+i*.13, -1.15, .75)], .07, w["gold"] if i % 2 else leaf, .03)
    tube([(3.6, .6, .3), (3.6, .6, 3.5)], .05, bam[0], .03); sail([(3.6, .6, 3.5), (2.7, .5, 3.4), (2.75, .5, 2.95), (3.6, .6, 2.9)], (0, -.14, 0), w["red"])
    return dict(width_units=10.4, centre=(0, 0, 1.4), yaw=26, pitch=12)

def lancang_diraja():
    w = _wood(); yel = mat("yel", "#F2B822", .5, vary=.1); yc = mat("yc", "#FFD23F", .9, vary=.12); g = w["gold"]; wh = mat("bone", "#F4EEDF", .6); redm = mat("rm", "#C2281F", .5)
    h = Hull(10.6, lambda u: max(.06, 1.15*(1-abs(2*u-.98)**3.0)), lambda u: 1.05+1.5*abs(2*u-1)**2.8, lambda u: -.8+.95*abs(2*u-1)**5, rake_bow=1.5, rake_stern=1.1, full=.44)
    h.build([(.10, w["low"]), (lambda u: .62, w["teak"]), (lambda u: .70, redm), (lambda u: 9, yel)], deck_t=.8, deck_mat=w["deck"]); h.rail(1, .07, g); h.rail(.70, .04, g); h.rail(.62, .04, g)
    for i in range(17): u = .1+i*.05; p = h.at(u, .85); ball((p.x, p.y-.02, p.z), .075, redm if i % 2 else w["green"])
    b = h.at(1, 1); neck = [b+Vector((-.5, 0, -.35)), b+Vector((.05, 0, .3)), b+Vector((.0, 0, 1.0)), b+Vector((.35, 0, 1.55))]; tube(bend(neck), .30, yel, .22, 14)   # naga head
    H = b+Vector((.6, 0, 1.68)); ball(H, .32, yel, .85); tube([H+Vector((.1, 0, .05)), H+Vector((.85, 0, .12))], .2, yel, .12); tube([H+Vector((.1, 0, -.16)), H+Vector((.72, 0, -.27))], .12, redm, .07)
    for s in (-1, 1): ball(H+Vector((.12, .23*s, .16)), .085, wh); ball(H+Vector((.15, .30*s, .16)), .045, w["black"]); tube([H+Vector((-.1, .12*s, .2)), H+Vector((-.55, .25*s, .55)), H+Vector((-.62, .3*s, .95))], .065, g, .015); tube([H+Vector((.8, .08*s, .2)), H+Vector((1.15, .2*s, .5)), H+Vector((1.0, .3*s, .75))], .025, redm, .008)
    for i in range(7): p = neck[0].lerp(neck[1], i/6) if i < 4 else neck[1].lerp(neck[2], (i-3)/3); tube([p+Vector((-.22, 0, .05)), p+Vector((-.52, 0, .28))], .08, redm, .01)
    s = h.at(0, 1); tube(bend([s+Vector((.3, 0, -.2)), s+Vector((-.2, 0, .5)), s+Vector((.05, 0, 1.2)), s+Vector((-.45, 0, 1.75)), s+Vector((-.9, 0, 1.6))]), .22, yel, .05, 12)
    box((-1.1, 0, 1.0), (3.1, 1.5, .18), redm, .03); [tube([(x, y, 1.1), (x, y, 2.55)], .065, g) for x in (-2.5, -1.55, -.6, .3) for y in (-.72, .72)]   # royal pavilion
    _roof(-1.1, 2.5, 3.6, 2.2, .7, yel, g, .35); _roof(-1.1, 3.15, 2.2, 1.35, .62, yel, g, .4)
    for i in range(12): sail([(-2.85+i*.3, -1.12, 2.52), (-2.56+i*.3, -1.12, 2.52), (-2.62+i*.3, -1.14, 2.27), (-2.79+i*.3, -1.14, 2.27)], (0, -.03, 0), redm if i % 2 else yc, n=5)
    box((-1.1, .1, 1.18), (.7, .6, .35), g, .05); box((-1.4, .1, 1.5), (.12, .6, .7), g, .04)
    for x, z in ((1.25, 3.3), (-3.6, 3.5)):              # three-tier royal umbrellas
        tube([(x, -.2, 1), (x, -.2, z+.75)], .035, g)
        for k in range(3): tube([(x, -.2, z-.02+k*.32), (x, -.2, z+.24+k*.32)], .62-.17*k, yc, .06, 20); tube([(x, -.2, z-.06+k*.32), (x, -.2, z-.01+k*.32)], .63-.17*k, redm, n=20)
    wv, nv = AX(math.radians(28)); tube([(2.7, 0, 1), (2.7, 0, 5.6)], .11, w["mast"], .05); c = Vector((2.7, 0, 3.75))+nv*.2
    sail([c-wv*1.05+Vector((0, 0, 1.45)), c+wv*1.05+Vector((0, 0, 1.45)), c+wv*1.25-Vector((0, 0, 1.3)), c-wv*1.25-Vector((0, 0, 1.3))], nv*.6, yc); tube([c-wv*1.2+Vector((0, 0, 1.45)), c+wv*1.2+Vector((0, 0, 1.45))], .05, w["mast"])
    sail([(2.7, 0, 6.0), (1.5, -.2, 5.8), (2.7, 0, 5.5), (2.7, 0, 5.5)], (0, -.12, 0), redm); tube([(2.7, 0, 5.5), (2.7, 0, 6.05)], .02, g)
    for i in range(8): x = -2.9+i*.78; tube([(x, -.95, 1.15), (x-.35, -2.3, -.25)], .035, w["mast"]); box((x-.4, -2.35, -.55), (.18, .05, .4), g, .02)
    return dict(width_units=13.6, centre=(.35, 0, 2.6))

def lanun_sulu():
    w = _wood(); rc = mat("rc", "#B3221C", .95, vary=.28, scale=2.2); iron = mat("iron", "#23262A", .35, .8); bone = mat("bone", "#F4EEDF", .6); dkw = mat("lanun", "#4A2A1A", .7, vary=.35, planks=4.5, bump=.3)
    h = Hull(11, lambda u: max(.06, 1.15*(1-abs(2*u-.96)**3.2)), lambda u: 1.15+1.0*abs(2*u-1)**2.6, lambda u: -.8+.8*abs(2*u-1)**5, rake_bow=1.9, rake_stern=1.0, full=.42)
    h.build([(.1, w["low"]), (lambda u: .82, dkw), (lambda u: 9, w["black"])], deck_t=.8, deck_mat=w["deck"]); h.rail(1, .06, w["red"]); h.rail(.82, .04, w["gold"])
    for row, (z, y) in enumerate(((.95, -1.1), (.55, -1.12))):                # two banks of oars
        for i in range(13): x = -3.3+i*.5+row*.25; tube([(x, y+.1, z), (x-.45, y-1.05, z-.95-.1*row)], .028, w["mast"], n=6); box((x-.5, y-1.15, z-1.3-.1*row), (.15, .04, .42), w["cream"], .01)
    for i in range(9): x = -2.8+i*.62; p = h.at((x+5.5)/11, .92); tube([(x, p.y-.03, p.z+.02), (x, p.y-.09, p.z+.02)], .25, w["red"] if i % 2 else w["cream"], n=20); ball((x, p.y-.1, p.z+.02), .08, w["gold"])  # shields
    b = h.at(1, 1); tube([b+Vector((-.6, 0, -.5)), b+Vector((.4, 0, .3)), b+Vector((.9, 0, 1.0))], .16, dkw, .03); [tube([b+Vector((.1+.2*i, 0, .1+.28*i)), b+Vector((.45+.2*i, 0, .0+.28*i))], .05, bone, .005) for i in range(4)]
    tube([(3.3, -.2, 1.75), (4.7, -.25, 1.95)], .13, iron, .11, 14); box((3.4, -.2, 1.3), (.6, .4, .4), dkw, .03)
    box((-3.1, 0, 1.2), (1.9, 1.5, .8), dkw, .03); _roof(-3.1, 2.0, 2.4, 2.1, .7, w["atap"], w["red"], .3)
    wv, nv = AX(math.radians(30))
    for x, top, sw, hh in ((-1.2, 6.2, 1.6, 3.3), (1.75, 6.6, 1.7, 3.6)):
        for o in (-.35, .35): tube([(x+o, o*.8, 1), (x, 0, top)], .08, w["mast"], .06)
        up = Vector((0, 0, 1)); t = math.radians(16); e = wv*math.cos(t)-up*math.sin(t); f = up*math.cos(t)+wv*math.sin(t); c = Vector((x, 0, top-.3-hh/2))+nv*.25
        q = [c-e*sw+f*hh/2, c+e*sw+f*hh/2, c+e*sw-f*hh/2, c-e*sw-f*hh/2]; sail(q, nv*.65, rc, torn=.08, seed=int(x*10), holes=2)
        for a, z in ((q[0], q[1]), (q[3], q[2])): d = (z-a).normalized()*.2; tube([a-d, z+d], .06, w["mast"])
        if x > 0:                                                               # crossed kris
            k = c+nv*.85
            for s in (-1, 1): tube([k+wv*s*(.7-.2*i)+up*(-.75+.25*i)+wv*(.06 if i % 2 else -.06) for i in range(7)], .07, w["gold"], .03); ball(k+wv*s*.75-up*.82, .12, w["gold"])
        sail([(x, 0, top+.55), (x-1.2, -.2, top+.35), (x, 0, top+.05), (x, 0, top+.05)], (0, -.14, 0), w["black"]); tube([(x, 0, top), (x, 0, top+.6)], .025, w["mast"])
    return dict(width_units=13.4, centre=(.1, 0, 2.75))

def bot_kolek():
    w = _wood(); cols = [mat("kb%d" % i, c, .5, vary=.08) for i, c in enumerate(("#1E6FB8", "#F4EFE0", "#D8342B", "#F5B82E", "#178A6B"))]; cl = mat("cl", "#F3E9D0", .95, vary=.18); skin = mat("skin", "#9C6240", .7); net = mat("net", "#3E7F78", .95, vary=.5, planks=8, stripes=8)
    h = Hull(8.6, lambda u: max(.05, 1.0*(1-abs(2*u-1)**2.8)), lambda u: .85+1.25*abs(2*u-1)**2.6, lambda u: -.6+.95*abs(2*u-1)**4, rake_bow=1.1, rake_stern=1.0, full=.45)
    h.build([(.06, cols[4]), (lambda u: .5, cols[1]), (lambda u: .58, cols[2]), (lambda u: .86, cols[0]), (lambda u: .92, cols[3]), (lambda u: 9, cols[2])], deck_t=.7, deck_mat=w["deck"]); h.rail(1, .05, cols[1])
    for i in range(15):                                                         # east-coast flower band
        u = .12+i*.054; p = h.at(u, .72); [ball((p.x+.075*math.cos(a*1.257), p.y-.02, p.z+.075*math.sin(a*1.257)), .042, cols[3 if i % 2 else 1]) for a in range(5)]; ball((p.x, p.y-.05, p.z), .035, cols[2])
    for sg, u in ((1, 1), (-1, 0)):                                             # bangau heads
        b = h.at(u, 1); pts = [b+Vector((-.25*sg, 0, -.2)), b+Vector((.05*sg, 0, .4)), b+Vector((-.1*sg, 0, .85)), b+Vector((.25*sg, 0, 1.15))]; tube(bend(pts), .13, cols[3 if sg > 0 else 0], .08); ball(pts[-1], .13, cols[2]); tube([pts[-1], pts[-1]+Vector((.5*sg, 0, -.06))], .06, cols[3], .01); ball(pts[-1]+Vector((.03*sg, -.11, .04)), .03, w["black"])
    tube([(.5, 0, .4), (.35, 0, 5.4)], .085, w["mast"], .045); wv, nv = AX(math.radians(20)); c = Vector((.35, 0, 3.2))+nv*.15; up = Vector((0, 0, 1))
    q = [c-wv*1.5+up*2.5, c+wv*1.15+up*1.2, c+wv*1.5-up*1.5, c-wv*1.75-up*1.2]; sail(q, nv*.6, cl)
    for a, b in ((q[0], q[1]), (q[3], q[2])): tube([a, b], .05, w["mast"])
    for i, m in ((1, cols[2]), (2, cols[0])): sail([q[0].lerp(q[3], .3*i)+nv*.03, q[1].lerp(q[2], .3*i)+nv*.03, q[1].lerp(q[2], .3*i+.08)+nv*.03, q[0].lerp(q[3], .3*i+.08)+nv*.03], nv*(.42+.13*i), m)
    _man(-2.2, -.1, .5, cols[2], skin, 1.6); tube([(-2.2, -.1, 1.42), (-2.2, -.1, 1.56)], .36, w["atap"], .04, 16); tube([(-2.0, -.3, 1.05), (-3.0, -.9, .6), (-3.6, -1.1, -.7)], .05, w["mast"])
    ball((-1.0, -.1, .7), .5, net, .55); [ball((-1.35+.23*i, -.5, .82), .07, cols[3]) for i in range(4)]; box((2.0, 0, .55), (.8, .7, .4), cols[4], .04)
    return dict(width_units=10.6, centre=(0, 0, 2.05))

def kapal_hantu():
    g = mat("ghost", "#3E8F7C", .7, vary=.45, planks=4.5, bump=.4, emit=.12); dk = mat("ghostdk", "#1B3F3A", .8, vary=.5, planks=4.5, bump=.4, emit=.08); cl = mat("ghostcl", "#A8F0D8", .95, vary=.35, emit=.28); lt = mat("ghostlt", "#4DF0B8", emit=.6); bone = mat("gbone", "#C9F5E4", .6, emit=.1); weed = mat("weed", "#2D6B4A", .9, vary=.4)
    h = Hull(9.4, lambda u: 1.2*(1-max(0, (u-.45)/.55)**2.6)*(.72+.28*_s(0, .35, u)), lambda u: 1.3+1.6*_s(.36, 0, u)+.5*_s(.7, .82, u)+.06*math.sin(u*70), lambda u: -.95, rake_bow=2.0, rake_stern=.75, full=.42)
    h.build([(.3, dk), (99, g)], deck_t=.84, deck_mat=dk); h.rail(1, .06, dk)
    rnd = random.Random(8)
    for i in range(6): u = .2+i*.1; p = h.at(u, h.t_at(u, .75)); box((p.x, p.y-.0, .6), (.28, .12, .3), lt, .02)
    for i in range(4): u = .05+i*.05; z = h.sheer(u)-.6; p = h.at(u, h.t_at(u, z)); box((p.x, p.y-.02, z-.12), (.18, .09, .3), lt, .02)
    for i in range(14): u = .06+i*.065; p = h.at(u, 1); tube([p+Vector((0, -.05, 0)), p+Vector((.03, -.12, -.5-rnd.random()*.6))], .035, weed, .008)
    for i in range(9): p = h.at(.3+i*.06, .5); tube([p+Vector((-.1, -.02, -.2)), p+Vector((.05, -.05, .25))], .05, dk)      # showing ribs
    wv, nv = AX(math.radians(38)); up = Vector((0, 0, 1))
    for i, (x, top, z1, z0, sw) in enumerate(((-2.6, 5.9, 5.4, 3.6, 1.35), (-.1, 7.7, 7.0, 3.5, 1.75), (2.4, 5.2, 4.8, 3.0, 1.35))):
        tube([(x, 0, 1), (x-.3, 0, top)], .14, dk, .05); c = Vector((x-.2, 0, 0))+nv*.2; tube([c-wv*(sw+.2)+up*z1, c+wv*(sw+.2)+up*(z1+.15)], .055, dk)
        sail([c-wv*sw+up*z1, c+wv*sw+up*(z1+.12), c+wv*sw*1.15+up*z0, c-wv*sw*1.15+up*z0], nv*.7, cl, torn=.42, seed=i+20, holes=7); shrouds((x-.25, -.05, top*.8), [(x-.8+j*.4, -1.15, 1.7 if x > -2 else 2.6) for j in range(4)], dk)
    tube([(3.6, 0, 1.7), (6.0, 0, 2.8)], .11, dk, .04); S = Vector((4.75, 0, 1.55)); ball(S, .36, bone); box(S+Vector((.1, 0, -.5)), (.34, .34, .3), bone, .05)
    for s in (-1, 1): ball(S+Vector((.24, .16*s, .04)), .1, lt)
    for x, z in ((-4.6, 3.0), (-4.0, 3.0), (3.2, 2.3)): tube([(x, -.65, z), (x, -.65, z+.4)], .03, dk); ball((x, -.65, z+.55), .17, lt, 1.25)
    return dict(width_units=12.6, centre=(.5, 0, 3.6))

def naga_laut():
    sc = mat("scale", "#168A78", .35, .15, vary=.25, planks=5, stripes=5); be = mat("belly", "#F0C95A", .5, planks=5); red = mat("nred", "#D43A2A", .5, vary=.15); g = mat("gold", "#E8B040", .3, .85); w = _wood(); wh = mat("bone", "#F4EEDF", .5); fire = mat("fire", "#FF7A12", emit=.7); fire2 = mat("fire2", "#FFC83A", emit=.6); eye = mat("eye", "#FFE83A", emit=2)
    h = Hull(8.6, lambda u: max(.1, 1.2*(1-abs(2*u-1)**3)), lambda u: 1.2+.9*abs(2*u-1)**2.5, lambda u: -.8+.5*abs(2*u-1)**4, rake_bow=.8, rake_stern=.8, full=.42)
    h.build([(.15, be), (lambda u: .9, sc), (lambda u: 9, g)], deck_t=.82, deck_mat=w["deck"]); h.rail(1, .07, g)
    for r in range(4):                                                          # overlapping scales
        for i in range(20): u = .06+i*.045+(r % 2)*.022; p = h.at(u, h.t_at(u, .32+r*.23)); 
        for i in range(20):
            u = .06+i*.045+(r % 2)*.022; z = .32+r*.21
            if z < h.sheer(u)-.25: p = h.at(u, h.t_at(u, z)); ball((p.x, p.y+.10, p.z), .17, sc if (i+r) % 5 else g, .9)
    b = h.at(1, 1); N = [b+Vector(v) for v in ((-.7, 0, -.9), (.15, 0, .0), (.45, 0, .9), (.2, 0, 1.75), (.35, 0, 2.5), (.95, 0, 2.95))]; N = bend(N, 4)
    tube(N, .56, sc, .36, 18); tube([p+Vector((.14, -.05, -.05)) for p in N], .46, be, .28, 16)
    for i in range(0, 20, 2): d = (N[min(i+1, 20)]-N[max(i-1, 0)]).normalized(); n_ = Vector((-d.z, 0, d.x)); tube([N[i]+n_*.3, N[i]+n_*.85+Vector((-.15, 0, .1))], .15, red, .01)
    H = N[-1]+Vector((.15, 0, .12)); ball(H, .5, sc, .85); tube([H+Vector((.1, 0, .12)), H+Vector((.75, 0, .16)), H+Vector((1.35, 0, .05))], .36, sc, .2, 16); tube([H+Vector((.1, 0, -.22)), H+Vector((.7, 0, -.42)), H+Vector((1.15, 0, -.62))], .2, be, .12, 12)
    for i in range(5): [tube([H+Vector((.5+i*.18, s*.2, -.02)), H+Vector((.52+i*.18, s*.2, -.24))], .05, wh, .005) for s in (-1, 1)]
    for s in (-1, 1): ball(H+Vector((.28, .36*s, .26)), .13, eye); ball(H+Vector((.34, .46*s, .27)), .055, w["black"]); tube([H+Vector((-.15, .2*s, .35)), H+Vector((-.7, .4*s, .8)), H+Vector((-.85, .5*s, 1.4))], .11, g, .02); tube([H+Vector((1.25, .15*s, .15)), H+Vector((1.6, .4*s, .55)), H+Vector((1.35, .6*s, 1.0))], .035, red, .01); [tube([H+Vector((-.3, .3*s, -.1+.2*k)), H+Vector((-.95, .5*s, -.2+.35*k))], .1, red, .01) for k in range(3)]
    F = H+Vector((1.35, 0, -.25)); [ball(F+Vector((.15+.24*i, .07*math.sin(i*2), -.05*i)), .13+.055*i, fire if i > 1 else fire2) for i in range(5)]; [ball(F+Vector((.2+.24*i, -.16, -.05*i)), .08+.035*i, fire2) for i in range(4)]
    s = h.at(0, 1); T = [s+Vector(v) for v in ((.6, 0, -.6), (-.3, 0, .1), (-.75, 0, 1.0), (-.35, 0, 1.8), (-.9, 0, 2.5))]; T = bend(T, 5); tube(T, .42, sc, .08, 14)
    for a in (-.5, 0, .5): tube([T[-1], T[-1]+Vector((-.6*math.cos(a), 0, .55+.6*math.sin(a)))], .14, red, .01)
    wv, nv = AX(math.radians(32)); up = Vector((0, 0, 1)); tube([(-.2, 0, 1), (-.3, 0, 6.0)], .13, w["mast"], .06); c = Vector((-.25, 0, 3.9))+nv*.2; cl = mat("nsail", "#F2D27A", .95, vary=.2, planks=1.6)
    sail([c-wv*1.5+up*1.7, c+wv*1.5+up*1.7, c+wv*1.85-up*1.6, c-wv*1.85-up*1.6], nv*.8, cl); tube([c-wv*1.75+up*1.7, c+wv*1.75+up*1.7], .06, w["mast"]); D = c+nv*.98
    tube([D+wv*(.75*math.cos(a/16*math.pi*1.7))*(1-a/40)+up*(.75*math.sin(a/16*math.pi*1.7))*(1-a/40) for a in range(17)], .11, red, .03)
    box((-2.4, 0, 1.2), (1.4, 1.3, .7), w["teak"], .03); _roof(-2.4, 1.9, 1.9, 1.8, .7, red, g, .35)
    return dict(width_units=14.6, centre=(1.1, 0, 2.75))

def kapal_wap():
    wh = mat("cwhite", "#F5EFE0", .5, vary=.06); red = mat("wred", "#B3302A", .5, vary=.1); cop = mat("copper", "#C8713A", .25, .85, vary=.12); br = mat("gold", "#E8B040", .3, .85); w = _wood(); blk = mat("oblk", "#1B1E22", .6); lit = w["glow"]; low = mat("wlow", "#23463F", .6, vary=.2); st = mat("steam", "#F4F7F8", 1, emit=.25)
    h = Hull(10.4, lambda u: 1.25*(1-max(0, (u-.6)/.4)**2.4)*(.85+.15*_s(0, .1, u)), lambda u: .85+.5*_s(.75, 1, u), lambda u: -.6+.35*_s(.1, 0, u), rake_bow=.6, rake_stern=-.1, full=.25)
    h.build([(.12, low), (.2, br), (99, wh)], deck_t=.96, deck_mat=w["deck"]); h.rail(1, .06, red)
    for k, (x0, x1, d) in enumerate(((-3.6, 3.2, 1.9), (-3.4, 2.6, 1.75), (-1.0, 1.6, 1.3))):
        z = .85+k*.95; box(((x0+x1)/2, 0, z), (x1-x0, d, .82), wh, .03); box(((x0+x1)/2, 0, z+.82), (x1-x0+.5, d+.7, .09), red if k == 2 else w["deck"], .02); n = int((x1-x0)/.42)
        for i in range(n): box((x0+.25+i*(x1-x0-.5)/(n-1), -d/2-.005, z+.25), (.2, .03, .38), lit if (i+k) % 4 else blk, .02)
        for i in range(n+1): x = x0-.15+i*(x1-x0+.3)/n; tube([(x, -d/2-.3, z), (x, -d/2-.3, z+.82)], .028, wh, n=6); box((x, -d/2-.3, z+.68), (.22, .04, .13), br, .01)
        for q in (.12, .3): tube([(x0-.15, -d/2-.3, z+q), (x1+.15, -d/2-.3, z+q)], .018, wh, n=5)
    box((1.6, 0, 3.68), (.9, .95, .75), wh, .03); box((1.62, 0, 3.92), (.92, .99, .3), blk, .02); _roof(1.6, 4.43, 1.2, 1.3, .4, red, br, .2)
    for y in (-.45, .45):                                                       # twin copper stacks, crown tops
        tube([(-.3, y, 3.6), (-.3, y, 6.2)], .22, cop, .2, 18); tube([(-.3, y, 6.15), (-.3, y, 6.5)], .2, blk, .36, 18); [tube([(-.3, y, z), (-.3, y, z+.09)], .24, br, n=18) for z in (4.1, 5.0, 5.9)]
    X, R = -4.75, 1.3                                                           # stern wheel
    for y in (-.85, .85):
        tube([(X+R*math.cos(i*math.tau/28), y, .75+R*math.sin(i*math.tau/28)) for i in range(29)], .06, red); tube([(X+R*.6*math.cos(i*math.tau/28), y, .75+R*.6*math.sin(i*math.tau/28)) for i in range(29)], .04, br)
        for i in range(12): a = i*math.tau/12; tube([(X, y, .75), (X+R*math.cos(a), y, .75+R*math.sin(a))], .035, red)
    for i in range(12): a = i*math.tau/12; p, q = Vector((X+R*.72*math.cos(a), 0, .75+R*.72*math.sin(a))), Vector((X+R*1.08*math.cos(a), 0, .75+R*1.08*math.sin(a))); mesh("paddle", [(p.x, -.9, p.z), (q.x, -.9, q.z), (q.x, .9, q.z), (p.x, .9, p.z)], [(0,1,2,3)], w["teak"], solid=.05)
    tube([(X, -1.0, .75), (X, 1.0, .75)], .1, cop); tube([(X, -1.0, .75), (-3.0, -1.05, .95)], .07, cop); tube([(4.4, 0, 1.1), (4.4, 0, 2.9)], .035, w["mast"]); sail([(4.4, 0, 2.9), (3.5, -.1, 2.8), (3.5, -.1, 2.35), (4.4, 0, 2.3)], (0, -.13, 0), red); ball((4.75, 0, 1.5), .14, br)
    return dict(width_units=13, centre=(-.55, 0, 3.05))

def _jet(x, y, z, m, glass, s=1.0, ang=0.0):
    R = Matrix.Rotation(ang, 3, "Z"); P = lambda a, b, c: Vector((x, y, z))+R @ Vector((a*s, b*s, c*s))
    tube([P(-.75, 0, .2), P(.35, 0, .22), P(.95, 0, .17)], .13*s, m, .02*s, 10); ball(P(.28, 0, .32), .11*s, glass, .8)
    for q in (-1, 1): mesh("wing", [P(.3, .08*q, .2), P(-.45, .7*q, .2), P(-.62, .7*q, .2), P(-.5, .08*q, .2)], [(0,1,2,3)], m, solid=.03*s); mesh("tail", [P(-.4, .1*q, .25), P(-.72, .18*q, .62), P(-.88, .18*q, .62), P(-.76, .1*q, .25)], [(0,1,2,3)], m, solid=.03*s); mesh("stab", [P(-.55, .08*q, .2), P(-.85, .38*q, .2), P(-.98, .38*q, .2), P(-.8, .08*q, .2)], [(0,1,2,3)], m, solid=.03*s)

def carrier_ussr():
    n = _navy(); dk = mat("fdeck", "#4E5860", .8, vary=.15); jet = mat("jet", "#6FA3C7", .45, .2, vary=.1); yel = mat("oyel", "#FFC62E", .5); red = mat("sred", "#D6322A", .5); org = mat("oorg", "#FF7A1A", .5)
    h = Hull(12.8, lambda u: 1.15*(1-max(0, (u-.55)/.45)**2.3)*(.8+.2*_s(0, .15, u)), lambda u: 1.35+.25*_s(.8, 1, u), lambda u: -.8+.4*_s(.1, 0, u), rake_bow=1.4, rake_stern=-.2, full=.25, flare=1.2)
    h.build([(-.1, n["red"]), (.08, n["blk"]), (99, n["steel"])]); h.rail(lambda u: h.t_at(u, .75), .04, n["dk"], .05, .9)
    N = 40; ramp = lambda x: 1.45+(max(0, x-3.6)/2.9)**2*.95                   # flight deck with ski-jump
    wy = lambda x: 1.75 if -5.6 < x < 2.2 else (1.75-.55*_s(2.2, 5.0, x) if x >= 2.2 else 1.45)
    V = []; [V.extend([(x, -wy(x), ramp(x)), (x, wy(x), ramp(x)), (x, wy(x)*.93, ramp(x)-.24), (x, -wy(x)*.93, ramp(x)-.24)]) for x in (-6.35+i*12.85/N for i in range(N+1))]
    F = []; [F.extend([(a, a+4, a+5, a+1), (a+1, a+5, a+6, a+2), (a+2, a+6, a+7, a+3), (a+3, a+7, a+4, a)]) for a in range(0, 4*N, 4)]; F += [(0,1,2,3), (4*N+3, 4*N+2, 4*N+1, 4*N)]; mesh("fd", V, F, None, mats=[dk, n["steel"]], idx=[0 if i % 4 == 0 else 1 for i in range(4*N)]+[1, 1])
    for i in range(26): x = -5.8+i*.47; tube([(x, -.15, ramp(x)+.015), (x+.26, -.15, ramp(x+.26)+.015)], .03, yel, n=5)
    for s in (-1,): tube([(x, wy(x)*s*.93, ramp(x)+.02) for x in (-6.2+i*.5 for i in range(26))], .028, n["white"], n=5)
    for i in range(22): x = -5.6+i*.5; box((x, -1.68 if x < 2 else -1.4, .98), (.22, .05, .16), n["lit"] if i % 3 else n["blk"], 0) if x < 4.5 else None
    for i in range(14): x = -5.2+i*.72; tube([(x, -1.0, .9), (x, -1.62, 1.24)], .04, n["dk"], n=6) if x < 4 else None
    y = .95; box((-.3, y, 1.45), (3.7, 1.0, .75), n["steel"], .04); box((-.1, y, 2.2), (2.9, .9, .6), n["steel"], .04); box((.75, y, 2.8), (1.1, .95, .5), n["steel"], .04); box((.78, y, 2.95), (1.14, 1.0, .2), n["glass"], .02)
    for i in range(9): box((-1.6+i*.34, y-.51, 1.85), (.16, .03, .14), n["lit"] if i % 3 else n["blk"], 0)
    box((-.75, y, 2.8), (.95, .75, .85), n["steel"], .05, taper=.85, rake=-.12); box((-.85, y, 3.6), (.8, .6, .16), n["blk"], .03); tube([(.4, y, 3.3), (.35, y, 4.0)], .3, n["steel"], .2, 16); tube([(.35, y, 4.0), (.3, y, 5.5)], .05, n["dk"], .02)
    box((.33, y, 4.05), (1.15, .1, .62), n["dk"], .03, rot=.35); [tube([(.3-q, y, z), (.3+q, y, z)], .022, n["dk"]) for z, q in ((4.9, .42), (5.2, .28))]; ball((.3, y, 5.52), .06, n["redl"]); ball((1.1, y, 3.5), .2, n["white"]); ball((-1.7, y, 2.5), .24, n["white"])
    v = [Vector((-.35, y-.47, 2.5))+Vector((math.sin(a*math.pi/5)*(.2 if a % 2 == 0 else .085), 0, math.cos(a*math.pi/5)*(.2 if a % 2 == 0 else .085))) for a in range(10)]; mesh("star", v, [tuple(range(10))], red, solid=.03)
    for x, yy, a in ((-5.0, -.95, .55), (-3.9, -.95, .55), (-2.8, -.95, .55), (2.4, .75, -.3), (3.3, .5, -.3)): _jet(x, yy, 1.47, jet, n["glass"], .82, a)
    _jet(5.2, -.45, ramp(5.2)+.02, jet, n["glass"], .9); box((-1.2, -1.1, 1.47), (.35, .22, .2), yel, .03); box((1.3, -1.1, 1.47), (.35, .22, .2), org, .03)
    H = Vector((-5.3, .8, 1.5)); ball(H+Vector((0, 0, .28)), .24, org); tube([H+Vector((-.1, 0, .32)), H+Vector((-.85, 0, .4))], .07, org, .03); [tube([H+Vector((-.7*math.cos(a), -.7*math.sin(a), .62)), H+Vector((.7*math.cos(a), .7*math.sin(a), .62))], .02, n["blk"], n=4) for a in (.4, 1.97)]
    return dict(width_units=15.2, centre=(.15, 0, 2.05), pitch=11)

def warship_light():
    n = _navy(); org = mat("oorg", "#FF7A1A", .5); dkd = mat("fdeck", "#4E5860", .8, vary=.15)
    h = Hull(11, lambda u: .98*(1-max(0, (u-.45)/.55)**2.1)*(.75+.25*_s(0, .2, u)), lambda u: 1.0+.75*_s(.35, 1, u), lambda u: -.7+.3*_s(.1, 0, u), rake_bow=1.6, rake_stern=-.25, full=.27, flare=.9)
    h.build([(-.1, n["red"]), (.05, n["blk"]), (99, n["steel"])], deck_t=.97, deck_mat=dkd); h.rail(1, .03, n["dk"])
    for i in range(3): p = h.at(.82+i*.018, h.t_at(.82, 1.0)); box((p.x, p.y-.015, .85), (.12, .03, .36), n["white"] if i != 1 else n["teal"], 0, rot=.35)
    x = 3.0; tube([(x, 0, 1.4), (x, 0, 1.62)], .5, n["dk"], n=22); _prism([(x-.6, 1.62), (x-.5, 2.2), (x+.05, 2.28), (x+.6, 1.85), (x+.6, 1.62)], .85, n["steel"]); tube([(x+.4, 0, 1.98), (x+1.75, 0, 2.4)], .07, n["gun"], .05); tube([(x+1.7, 0, 2.385), (x+1.85, 0, 2.43)], .075, n["blk"])
    for i in range(4): [box((1.85+i*.22, y, 1.45), (.17, .2, .12), n["dk"], .01) for y in (-.35, -.1, .15)]
    _prism([(-1.6, 1.0), (-1.35, 2.25), (1.1, 2.35), (1.55, 1.3)], 1.6, n["steel"]); _prism([(-.4, 2.25), (-.25, 3.05), (.75, 3.05), (1.15, 2.3)], 1.4, n["steel"]); _prism([(-.2, 2.62), (-.17, 2.88), (.88, 2.88), (1.05, 2.62)], 1.44, n["glass"], bevel=.01)
    _prism([(-.2, 3.05), (.05, 4.5), (.35, 4.5), (.6, 3.05)], .6, n["steel"]); box((.2, 0, 4.5), (.6, .6, .06), n["dk"], .01); box((.2, 0, 4.72), (1.0, .1, .22), n["dk"], .03, rot=.6); tube([(.2, 0, 4.5), (.2, 0, 5.9)], .03, n["dk"], .012); tube([(-.2, 0, 5.3), (.6, 0, 5.3)], .018, n["dk"]); ball((.2, 0, 5.9), .06, n["redl"]); ball((.2, -.42, 3.75), .17, n["white"]); ball((-.75, -.3, 2.6), .27, n["white"])
    _prism([(-1.45, 2.2), (-1.55, 3.2), (-.95, 3.2), (-.75, 2.2)], .8, n["steel"]); _prism([(-1.56, 3.2), (-1.57, 3.38), (-.97, 3.38), (-.95, 3.2)], .74, n["blk"], bevel=.01); box((-1.25, 0, 2.85), (.72, .83, .1), n["teal"], .01)
    for i in range(2): [tube([(-2.35+i*.45, y, 1.15), (-1.95+i*.45, y-.35, 1.65)], .12, n["dk"], n=12) for y in (-.45,)]
    _prism([(-3.4, 1.0), (-3.3, 1.95), (-2.0, 1.95), (-1.6, 1.0)], 1.3, n["steel"]); tube([(-2.7, 0, 1.95), (-2.7, 0, 2.2)], .2, n["dk"]); ball((-2.7, 0, 2.4), .24, n["white"]); tube([(-2.6, 0, 2.32), (-1.95, 0, 2.42)], .05, n["gun"])
    box((-4.45, 0, 1.12), (1.8, 1.3, .04), dkd, .01); H = Vector((-4.35, 0, 1.2)); ball(H+Vector((.1, 0, .32)), .3, org, .85); ball(H+Vector((.28, 0, .36)), .22, n["glass"], .8); tube([H+Vector((-.1, 0, .38)), H+Vector((-1.05, 0, .52))], .1, org, .035); tube([H+Vector((-1.05, 0, .3)), H+Vector((-1.1, 0, .85))], .03, org); [tube([H+Vector((.1-.95*math.cos(a), -.95*math.sin(a), .72)), H+Vector((.1+.95*math.cos(a), .95*math.sin(a), .72))], .02, n["blk"], n=4) for a in (.3, 1.87)]
    _rib = mat("rib", "#E9622B", .5); ball((-.6, -.92, 1.5), .14, _rib); tube([(-.95, -.92, 1.5), (-.3, -.92, 1.5)], .13, _rib)
    tube([(-5.35, 0, 1.0), (-5.5, 0, 2.0)], .02, n["dk"]); sail([(-5.5, 0, 2.0), (-6.15, -.1, 1.95), (-6.15, -.1, 1.55), (-5.44, 0, 1.55)], (0, -.12, 0), mat("ens", "#12A594", .8))
    return dict(width_units=12.8, centre=(-.1, 0, 2.05))

def kapal_selam():
    hull = mat("sub", "#2C3A44", .4, .25, vary=.12); dk = mat("subdk", "#1A242B", .5, .2, vary=.1); red = mat("bred", "#8C2B26", .6, vary=.2); brass = mat("gold", "#E8B040", .3, .85); glass = mat("lglass2", "#7FE7FF", .1, emit=1.0); teal = mat("teal", "#2DD4BF", emit=.5); wh = mat("white", "#EDF1F4", .5); rl = mat("redl", "#FF3B30", emit=6)
    N, M = 60, 28; V, F, I = [], [], []; rad = lambda u: 1.12*min(1, (max(0, 1-(1-u/.16)**2))**.5 if u < .16 else 1)*(1 if u < .5 else math.cos((u-.5)/.5*math.pi/2)**.62)
    for i in range(N+1):
        u = i/N; x = 5.8-11.6*u; r = max(.02, rad(u))
        for j in range(M): a = math.tau*j/M; V.append((x, r*math.cos(a), .12+r*math.sin(a)*.95))
    for i in range(N):
        for j in range(M): F.append((i*M+j, i*M+(j+1) % M, (i+1)*M+(j+1) % M, (i+1)*M+j)); I.append(1 if V[i*M+j][2] < -.15 else 0)
    mesh("sub", V, F, None, smooth=True, mats=[hull, red], idx=I)
    box((.2, 0, 1.05), (7.6, .75, .16), dk, .05); [box((-3.2+i*.4, -.0, 1.19), (.2, .55, .04), hull, 0) for i in range(18)]
    P = [(-.25, 1.15), (-.1, 2.75), (1.55, 2.75), (1.85, 1.15)]; _prism(P, .72, hull, bevel=.2); _prism([(-.1, 2.72), (-.08, 2.84), (1.52, 2.84), (1.55, 2.72)], .6, dk, bevel=.03); [box((1.3-i*.32, -.35, 2.3), (.17, .06, .2), glass, .02) for i in range(4)]; box((.75, -.365, 1.75), (1.6, .03, .1), teal, 0)
    for s in (-1, 1): mesh("plane", [(1.25, .3*s, 2.05), (1.1, 1.35*s, 2.05), (.6, 1.35*s, 2.05), (.45, .3*s, 2.05)], [(0,1,2,3)], dk, solid=.09)
    for x, t in ((.95, 4.35), (.6, 3.9), (.25, 3.6)): tube([(x, 0, 2.8), (x, 0, t)], .055, brass if x > .9 else dk)
    tube([(.95, 0, 4.3), (1.28, 0, 4.35)], .09, brass, .1); ball((1.3, 0, 4.35), .09, glass); box((.6, 0, 3.9), (.55, .08, .16), wh, .02, rot=.5); ball((.25, 0, 3.65), .06, rl)
    _prism([(-4.4, .7), (-5.1, 2.15), (-5.65, 2.15), (-5.6, .5)], .14, hull); _prism([(-4.5, -.3), (-5.2, -1.3), (-5.6, -1.3), (-5.6, -.2)], .14, red); [mesh("st", [(-4.5, .3*s, .12), (-5.1, 1.35*s, .12), (-5.55, 1.35*s, .12), (-5.5, .2*s, .12)], [(0,1,2,3)], dk, solid=.1) for s in (-1, 1)]
    for k in range(5): a = k*math.tau/5; mesh("blade", [(-5.8, .1*math.cos(a), .12+.1*math.sin(a)), (-5.75, .72*math.cos(a-.18), .12+.72*math.sin(a-.18)), (-5.95, .72*math.cos(a+.25), .12+.72*math.sin(a+.25))], [(0,1,2)], brass, solid=.04)
    [ball((4.75-i*.5, -.93+.0*i-.12*min(1, i), .45), .1, glass) for i in range(3)]; [tube([(4.2, -.75, .75+q*.0), (4.9, -.55, .75)], .05, dk) for q in (0,)]
    return dict(width_units=13, centre=(0, 0, 1.45))

def stealth():
    b = mat("sth", "#28313A", .35, .35, vary=.06); d = mat("sthd", "#141A20", .3, .4); neon = mat("neon", "#22F0D0", emit=3); g = mat("sthg", "#0A1F28", .08, .5); mg = mat("neon2", "#FF3D9A", emit=2.5)
    def loft(secs, m):                                                          # faceted: each section = x, [(y, z)...] left side
        k = len(secs[0][1]); V = [(x, s*y, z) for x, pr in secs for s in (-1, 1) for y, z in pr]; F = []
        for i in range(len(secs)-1):
            for q in range(k-1): a, c = i*2*k, (i+1)*2*k; F += [(a+q, c+q, c+q+1, a+q+1), (a+k+q+1, c+k+q+1, c+k+q, a+k+q)]
            a, c = i*2*k, (i+1)*2*k; F.append((a+k-1, c+k-1, c+2*k-1, a+2*k-1))
        F += [tuple(list(range(k))+list(range(2*k-1, k-1, -1))), tuple((len(secs)-1)*2*k+q for q in list(range(k-1, -1, -1))+list(range(k, 2*k)))]; mesh("facet", V, F, m, bevel=.015)
    loft([(-5.4, [(.7, -.7), (1.15, .35), (.75, 1.0)]), (-2, [(.8, -.8), (1.3, .35), (.8, 1.15)]), (2, [(.55, -.8), (1.0, .4), (.6, 1.2)]), (4.6, [(.18, -.75), (.42, .5), (.25, 1.05)]), (6.2, [(.02, -.7), (.03, .3), (.02, .55)])], b)
    loft([(-3.3, [(.8, 1.0), (.55, 1.9)]), (-1.5, [(.85, 1.05), (.45, 2.75)]), (.4, [(.75, 1.1), (.40, 2.7)]), (2.4, [(.5, 1.1), (.08, 1.35)])], d); loft([(.55, [(.60, 1.9), (.44, 2.45)]), (.95, [(.60, 1.85), (.35, 2.4)]), (1.75, [(.45, 1.5), (.24, 1.85)])], g)
    for z, y0, m in ((.37, 1.0, neon),): tube([(-5.4, -1.16, .36), (-2, -1.32, .36), (2, -1.02, .41), (4.6, -.44, .51), (6.15, -.05, .32)], .045, m); 
    tube([(-3.3, -.57, 1.92), (-1.5, -.47, 2.77), (.4, -.42, 2.72), (2.4, -.1, 1.38)], .03, neon); [tube([(-2.8+i*.55, -.80+.0*i, 1.35), (-2.55+i*.55, -.72, 1.75)], .035, mg if i == 1 else neon) for i in range(4)]
    loft([(3.0, [(.36, 1.08), (.12, 1.55)]), (3.75, [(.3, 1.02), (.06, 1.2)])], d); tube([(3.55, 0, 1.33), (4.85, 0, 1.62)], .06, b, .045); ball((4.88, 0, 1.63), .06, neon)
    _prism([(-2.2, 2.4), (-2.3, 3.7), (-1.95, 3.7), (-1.25, 2.6)], .16, d); ball((-2.12, 0, 3.78), .06, mg); [box((-4.9+i*.3, 0, 1.0), (.12, .9, .03), neon, 0) for i in range(4)]
    return dict(width_units=13.2, centre=(.35, 0, 1.2))

def ferry():
    wh = mat("fwhite", "#F8FAF9", .4, vary=.03); teal = mat("fteal", "#119B8A", .4, .05, vary=.05); mint = mat("fmint", "#5EEAD4", .4, emit=.2); dk = mat("ftile", "#0F1215", .4); gl = mat("fglass", "#143642", .1, .4); lit = mat("clit", "#FFD98A", emit=1.4); org = mat("oorg", "#FF7A1A", .5); deck = mat("fdk", "#C08B55", .8, vary=.12, stripes=4); low = mat("flow", "#0B4A48", .6, vary=.1); cars = [mat("car%d" % i, c, .3) for i, c in enumerate(("#E8463A", "#F5B82E", "#2F7FD6", "#F2F2EE"))]
    h = Hull(11, lambda u: 1.35*(1-max(0, (u-.68)/.32)**2.3)*(.9+.1*_s(0, .08, u)), lambda u: 1.35+.5*_s(.74, 1, u), lambda u: -.7+.35*_s(.1, 0, u), rake_bow=1.0, rake_stern=-.1, full=.2, flare=.6)
    h.build([(.0, low), (.08, wh), (.72, teal), (99, wh)], deck_t=.97, deck_mat=deck); h.rail(1, .04, wh); h.rail(lambda u: h.t_at(u, .82), .045, mint, .0, .98)
    for i in range(9): u = .14+i*.062; p = h.at(u, h.t_at(u, 1.05)); box((p.x, p.y+.02, .92), (.46, .1, .33), dk, .03); (box((p.x, p.y-.03, .92), (.34, .06, .17), cars[i % 4], .04), box((p.x-.02, p.y-.03, 1.07), (.2, .05, .1), gl, .02)) if i % 3 != 2 else None
    for k, (x0, x1, d) in enumerate(((-4.7, 3.1, 2.3), (-4.2, 2.6, 2.1))):
        z = 1.35+k*.78; _prism([(x0, z), (x0+.1, z+.7), (x1-.35, z+.7), (x1, z)], d, wh, bevel=.06); _prism([(x0+.35, z+.2), (x0+.37, z+.52), (x1-.23, z+.52), (x1-.07, z+.2)], d+.03, gl, bevel=.02); box(((x0+x1)/2-.1, 0, z+.7), (x1-x0+.1, d+.22, .07), wh, .02)
        for i in range(15): (box((x0+.7+i*(x1-x0-1.5)/14, -d/2-.018, z+.26), (.3, .02, .2), lit, .01) if (i*3+k) % 5 < 3 else None); box((x0+.93+i*(x1-x0-1.5)/14, -d/2-.02, z+.2), (.05, .02, .32), wh, 0)
    z = 2.98; _prism([(.7, z), (.75, z+.68), (2.0, z+.68), (2.35, z)], 2.5, wh, bevel=.06); _prism([(.95, z+.22), (.96, z+.55), (2.1, z+.55), (2.27, z+.22)], 2.54, gl, bevel=.02); box((1.4, 0, z+.68), (1.55, 2.6, .07), teal, .02)
    _prism([(1.0, z+.7), (.75, z+1.9), (1.0, z+1.9), (1.45, z+.7)], .16, wh); box((.95, 0, z+1.5), (.8, .1, .12), dk, .02, rot=.5); ball((.88, 0, z+2.0), .06, mint); ball((1.75, -.6, z+.95), .17, wh)
    _prism([(-2.9, z), (-3.2, z+1.75), (-1.75, z+1.55), (-1.3, z)], 1.0, teal, bevel=.1); _prism([(-3.2, z+1.72), (-3.24, z+1.95), (-1.8, z+1.75), (-1.75, z+1.52)], .9, dk, bevel=.04)
    box((-2.28, -.5, z+.42), (.82, .06, .95), dk, .05); X = -2.28; box((X-.17, -.55, z+.55), (.15, .05, .68), mint, .01); box((X+.05, -.55, z+1.08), (.55, .05, .15), mint, .01); box((X+.0, -.55, z+.82), (.42, .05, .13), wh, .01)   # Ferry's own F
    for x in (-.7, .1, -4.0): tube([(x-.25, -1.02, z+.02), (x-.25, -1.12, z+.5)], .025, wh); tube([(x+.25, -1.02, z+.02), (x+.25, -1.12, z+.5)], .025, wh); ball((x, -1.12, z+.25), .16, org, .8); tube([(x-.25, -1.12, z+.25), (x+.25, -1.12, z+.25)], .15, org)
    for i in range(3): u = .8+i*.05; p = h.at(u, h.t_at(u, 1.2)); tube([p+Vector((0, .02, 0)), p+Vector((0, -.05, 0))], .085, gl, n=14)
    tube([(-5.4, 0, 1.4), (-5.6, 0, 2.5)], .025, wh); sail([(-5.6, 0, 2.5), (-6.35, -.1, 2.42), (-6.33, -.1, 1.98), (-5.52, 0, 2.0)], (0, -.12, 0), mint)
    return dict(width_units=13, centre=(-.2, 0, 2.15))

def tanker():
    red = mat("tred", "#B3231F", .5, .1, vary=.1); low = mat("tlow", "#3A2A2E", .6, vary=.2); wh = mat("cwhite", "#F1F3F0", .45, vary=.04); dk = mat("tdeck", "#8E4A3A", .8, vary=.18); pipe = mat("pipe", "#D9DEE0", .3, .5); yel = mat("oyel", "#FFC62E", .5); gl = mat("cglass", "#10242E", .1, .4); lit = mat("clit", "#FFD98A", emit=1.4); org = mat("oorg", "#FF7A1A", .5); blk = mat("oblk", "#1B1E22", .7); grn = mat("tgrn", "#2C8C6B", .5)
    h = Hull(13.2, lambda u: 1.25*(1-max(0, (u-.75)/.25)**2.5)*(.72+.28*_s(0, .14, u)), lambda u: 1.05+.35*_s(.88, .95, u), lambda u: -.95+.6*_s(.1, 0, u), rake_bow=.35, rake_stern=-.2, full=.17)
    h.build([(-.05, low), (.0, wh), (99, red)], deck_t=.97, deck_mat=dk); h.rail(1, .035, wh)
    for i in range(27): p, q = h.at(.18+i*.029, 1), h.at(.18+(i+1)*.029, 1); tube([p, p+Vector((0, 0, .2))], .011, wh, n=4); tube([p+Vector((0, 0, .2)), q+Vector((0, 0, .2))], .011, wh, n=4)
    for k, y in enumerate((-.35, -.1, .15, .4)): tube([(-3.0, y, 1.38), (5.2, y, 1.38)], .075, (pipe, yel, pipe, grn)[k], n=12)
    for i in range(12): tube([(-2.8+i*.7, -.5, 1.05), (-2.8+i*.7, -.5, 1.36), (-2.8+i*.7, .55, 1.36), (-2.8+i*.7, .55, 1.05)], .035, wh)
    for i in range(6): x = -2.4+i*1.3; [tube([(x, y, 1.02), (x, y, 1.27)], .2, red, n=18) for y in (-.85, .85)]; [tube([(x, y, 1.27), (x, y, 1.31)], .22, wh, n=18) for y in (-.85, .85)]; tube([(x+.55, -.7, 1.05), (x+.55, -.7, 1.75)], .045, yel); ball((x+.55, -.7, 1.8), .08, org)
    for y in (-1.05, -.75, -.45): pass
    for i in range(5): tube([(.7+i*.2, -.4, 1.4), (.7+i*.2, -1.15, 1.4), (.7+i*.2, -1.18, 1.2)], .065, (yel, pipe, grn, pipe, yel)[i]); ball((.7+i*.2, -1.18, 1.4), .09, org)
    tube([(1.95, .5, 1), (1.95, .5, 2.7)], .1, wh); tube([(1.95, .5, 2.6), (.6, 0, 3.4)], .07, wh, .04); tube([(.6, 0, 3.4), (.6, 0, 2.2)], .012, blk, n=4)
    for k in range(5): box((-4.55, 0, 1.0+k*.42), (1.75-.05*k, 1.9, .39), wh, .03); box((-4.55, 0, 1.37+k*.42), (1.85, 2.05, .04), wh, .01); [box((-5.2+i*.24, -.96, 1.14+k*.42), (.12, .02, .15), lit if (i*2+k) % 5 < 3 else gl, 0) for i in range(6)]
    box((-4.35, 0, 3.12), (1.2, 2.75, .46), wh, .04); box((-4.33, 0, 3.24), (1.23, 2.79, .22), gl, .02); box((-4.35, 0, 3.58), (1.4, 2.85, .07), wh, .02); tube([(-4.3, 0, 3.6), (-4.3, 0, 4.9)], .045, wh, .02); box((-4.3, 0, 4.3), (.7, .08, .12), wh, .02, rot=.5); tube([(-4.65, 0, 4.6), (-3.95, 0, 4.6)], .02, wh); ball((-3.95, -.6, 3.82), .16, wh)
    _prism([(-6.1, 1.0), (-6.1, 4.0), (-5.5, 4.0), (-5.45, 1.0)], .95, red, bevel=.07); _prism([(-6.12, 3.95), (-6.12, 4.35), (-5.52, 4.35), (-5.5, 3.95)], .9, blk, bevel=.04); box((-5.8, 0, 3.4), (.68, .99, .22), wh, .01); ball((-5.35, -1.02, 1.85), .19, org); tube([(-5.7, -1.02, 1.85), (-5.0, -1.02, 1.85)], .18, org)
    tube([(5.8, 0, 1.4), (5.8, 0, 3.2)], .05, wh, .03); tube([(5.55, 0, 2.7), (6.05, 0, 2.7)], .02, wh); [tube([(5.3+q, -.4, 1.35), (5.3+q, .4, 1.35)], .16, blk, n=12) for q in (0,)]
    return dict(width_units=14.8, centre=(-.05, 0, 1.75), pitch=10)

def speedboat():
    bl = mat("sbl", "#0E7FE0", .15, .1); wh = mat("fwhite", "#F8FAF9", .3, vary=.02); org = mat("sorg", "#FF6B1A", .3); gl = mat("sgl", "#0C2B3A", .05, .5); dk = mat("oblk", "#1B1E22", .4); foil = mat("foil", "#D5DDE2", .15, .8); seat = mat("seat", "#F2E3C4", .7); skin = mat("skin", "#9C6240", .7); lit = mat("neon", "#22F0D0", emit=2)
    lift = 1.0; h = Hull(8.6, lambda u: 1.05*(1-max(0, (u-.35)/.65)**2.2), lambda u: lift+1.0+.42*u*u, lambda u: lift-.25+.55*u**3, rake_bow=2.3, rake_stern=.1, full=.36, flare=.8)
    h.build([(lambda u: .42, wh), (lambda u: .52, org), (lambda u: .86, bl), (lambda u: 9, wh)], deck_t=.97, deck_mat=wh); h.rail(1, .035, foil); h.rail(.47, .02, lit, .02, .9)
    Z = lift+1.0; _prism([(1.7, Z+.15), (.55, Z+.95), (.4, Z+.95), (.2, Z+.05)], 1.45, gl, bevel=.05); _prism([(.6, Z+.9), (-1.9, Z+1.05), (-2.2, Z+.92), (.5, Z+.8)], 1.5, bl, bevel=.04); [tube([(-1.8, y, Z), (-1.95, y, Z+.95)], .05, wh) for y in (-.68, .68)]
    box((-1.0, 0, Z-.1), (2.2, 1.45, .12), dk, .02); [box((x, y, Z), (.5, .45, .3), seat, .06) for x in (-.4, -1.35) for y in (-.35, .35)]; [box((x-.24, y, Z+.25), (.12, .45, .4), seat, .05) for x in (-.4, -1.35) for y in (-.35, .35)]; _man(-.35, -.35, Z+.2, org, skin, .95)
    _prism([(-2.5, Z+.0), (-3.2, Z+.85), (-3.55, Z+.85), (-3.3, Z)], .1, bl, y=-.75); _prism([(-2.5, Z+.0), (-3.2, Z+.85), (-3.55, Z+.85), (-3.3, Z)], .1, bl, y=.75); box((-3.35, 0, Z+.8), (.45, 1.75, .07), org, .02)
    for y in (-.4, .4): box((-4.45, y, Z-.55), (.5, .42, .95), dk, .1); box((-4.45, y, Z+.15), (.53, .45, .08), org, .02); tube([(-4.45, y, Z-.5), (-4.55, y, -.35)], .08, dk, .06); tube([(-4.35, y, -.35), (-4.85, y, -.35)], .1, foil, .03)
    for x in (1.7, -2.4): [tube([(x, s*.75, lift+.1), (x-.25, s*1.05, -.3)], .07, foil, .05) for s in (-1, 1)]; mesh("foil", [(x+.15, -1.35, -.3), (x+.15, 1.35, -.3), (x-.5, 1.2, -.3), (x-.5, -1.2, -.3)], [(0,1,2,3)], foil, solid=.07)
    [box((2.0+.38*i, -.0, h.sheer(.5+.23+.04*i)-.02), (.2, .7-.13*i, .03), org, 0) for i in range(3)]; tube([(3.4, 0, Z+.35), (3.75, 0, Z+.38)], .03, foil)
    return dict(width_units=10.6, centre=(-.15, 0, 1.55))

def jetski():
    lime = mat("jlime", "#B6F02A", .2, .05); blk = mat("oblk", "#1B1E22", .4); wh = mat("fwhite", "#F8FAF9", .3, vary=.02); mag = mat("jmag", "#FF2E88", .25); teal = mat("neon", "#22F0D0", emit=2); gl = mat("sgl", "#0C2B3A", .05, .5); foil = mat("foil", "#D5DDE2", .15, .8)
    skin = mat("skin", "#9C6240", .7); suit = mat("suit", "#20303C", .7); vest = mat("sorg", "#FF6B1A", .4); seat = mat("jseat", "#2A2F36", .8); spray = mat("jspray", "#E9FAFF", .6, emit=.15)
    h = Hull(6.4, lambda u: .95*(1-max(0, (u-.45)/.55)**2.2), lambda u: .75+.55*u*u, lambda u: -.35+.75*u**3, rake_bow=1.5, rake_stern=.1, full=.4, flare=.6)
    h.build([(lambda u: .45, wh), (lambda u: .56, mag), (lambda u: 9, blk)], deck_t=.97, deck_mat=blk); h.rail(1, .06, lime); h.rail(.5, .025, teal, .03, .9)
    _prism([(3.0, 1.2), (1.5, 2.0), (.75, 2.15), (.35, 1.45), (.2, .8), (2.4, .85)], .95, lime, bevel=.16); _prism([(2.3, 1.35), (1.45, 1.83), (1.1, 1.75), (1.5, 1.2)], .98, blk, bevel=.05); _prism([(1.35, 2.02), (.85, 2.65), (.72, 2.62), (.8, 2.1)], .8, gl, bevel=.03)
    _prism([(.4, .8), (.35, 1.4), (-.6, 1.5), (-2.3, 1.72), (-2.55, 1.55), (-2.45, .8)], .72, lime, bevel=.12); tube(bend([(.35, 0, 1.45), (-.5, 0, 1.52), (-1.2, 0, 1.6), (-2.35, 0, 1.82)]), .27, seat, .24, 14); tube([(-2.35, -.25, 1.75), (-2.75, -.25, 2.0), (-2.75, .25, 2.0), (-2.35, .25, 1.75)], .045, foil)
    for i in range(3): box((-2.0+i*.28, -.372, 1.05), (.16, .03, .32), mag if i == 1 else blk, .02)
    tube([(.75, 0, 2.1), (.55, 0, 2.42)], .08, blk); tube([(.5, -.55, 2.45), (.55, 0, 2.45), (.5, .55, 2.45)], .05, blk); [tube([(.5, y, 2.45), (.47, y*1.25, 2.45)], .075, mag) for y in (-.52, .52)]
    H = Vector((-.95, 0, 1.75)); S = Vector((-.45, 0, 2.85))                    # rider leaning into it
    for y in (-.3, .3): tube(bend([H+Vector((0, y*.6, .1)), Vector((-.1, y*1.25, 1.75)), Vector((-.45, y*1.5, 1.0))]), .16, suit, .11, 12); tube([(-.5, y*1.5, .95), (-.15, y*1.5, .92)], .1, wh); tube(bend([S+Vector((0, y, -.05)), Vector((-.05, y*1.5, 2.4)), Vector((.48, y*1.6, 2.48))]), .1, skin, .075, 12)
    tube([H, H.lerp(S, .5), S], .27, vest, .32, 16); ball(S+Vector((0, 0, .02)), .3, vest, .6); ball(H, .28, suit); tube([S, S+Vector((.1, 0, .3))], .1, skin); ball(S+Vector((.17, 0, .5)), .29, mag); ball(S+Vector((.27, 0, .48)), .235, gl, .7); tube([S+Vector((-.1, 0, .72)), S+Vector((.35, 0, .72))], .04, teal)
    tube([(-3.1, 0, .2), (-3.4, 0, .22)], .2, blk, .16, 16)
    rnd = random.Random(5)
    for i in range(34):                                                         # rooster tail
        f = rnd.random(); ball((-3.4-f*1.9, (rnd.random()-.5)*.6*f, .2+math.sin(f*2.2)*1.55*(.75+.4*rnd.random())), .06+.12*rnd.random()*(1-f*.4), spray)
    return dict(width_units=9.8, centre=(-.95, 0, 1.6))

def mini_sub():
    org = mat("morg", "#FF8A1E", .35, .05, vary=.05); wh = mat("fwhite", "#F8FAF9", .3, vary=.02); dk = mat("subdk", "#1A242B", .5, .2, vary=.1); foil = mat("foil", "#D5DDE2", .15, .8); teal = mat("neon", "#22F0D0", emit=2); lamp = mat("mlamp", "#FFF1B8", emit=2); grey = mat("ogrey", "#6E7A82", .6, .2, vary=.15); yel = mat("oyel", "#FFC62E", .5); dome = mat("mdome", "#3FA9C9", .05, .25); shine = mat("mshine", "#E8FBFF", .2, emit=.6); skin = mat("skin", "#9C6240", .7); rl = mat("redl", "#FF3B30", emit=6)
    tube([(-2.9, 0, .55), (-2.5, 0, .55), (1.3, 0, .55), (1.75, 0, .55)], 1.12, org, n=36); ball((-2.75, 0, .55), 1.12, org); [tube([(x-.06, 0, .55), (x+.06, 0, .55)], 1.17, wh, n=36) for x in (-2.35, -.2)]
    ball((1.95, 0, .55), 1.1, dome); tube([(1.55, 0, .55), (1.8, 0, .55)], 1.19, foil, n=36); [ball((1.75+.75*math.cos(a), -1.0*math.cos(a*.6)*.85, .85+.55*math.sin(a)), .075, shine) for a in (.9, 1.15, 1.4)]
    for k in range(8): a = k*math.tau/8; ball((1.7, 1.17*math.cos(a), .55+1.17*math.sin(a)), .07, dk)
    for x in (-1.75, -.85): tube([(x, -1.02, .7), (x, -1.17, .72)], .3, foil, n=24); tube([(x, -1.12, .7), (x, -1.2, .72)], .21, teal, n=24)
    _prism([(-1.9, 1.5), (-1.7, 2.45), (-.25, 2.45), (.15, 1.5)], .95, wh, bevel=.12); tube([(-1.0, 0, 2.4), (-1.0, 0, 2.65)], .38, org, n=22); tube([(-1.0, 0, 2.65), (-1.0, 0, 2.72)], .42, dk, n=22); box((-.95, -.485, 1.85), (.9, .03, .16), teal, 0)
    tube([(-1.55, 0, 2.45), (-1.55, 0, 3.6)], .035, dk); ball((-1.55, 0, 3.63), .075, rl); box((-1.55, 0, 3.15), (.4, .06, .13), wh, .02, rot=.5); tube([(-.45, 0, 2.45), (-.45, 0, 3.2), (-.15, 0, 3.2)], .06, yel)
    for s in (-1, 1):                                                           # skids, ballast pods, thrusters
        tube([(-2.7, .8*s, -1.0), (1.6, .8*s, -1.0), (2.2, .8*s, -.75)], .1, dk); [tube([(x, .55*s, -.4), (x, .8*s, -1.0)], .07, dk) for x in (-2.2, -.4, 1.1)]; tube([(-2.4, 1.05*s, -.25), (.9, 1.05*s, -.25)], .24, grey, n=18); ball((.9, 1.05*s, -.25), .24, yel); ball((-2.4, 1.05*s, -.25), .24, yel)
        tube([(-3.1, 1.15*s, .75), (-2.5, 1.15*s, .75)], .36, dk, .4, 22); tube([(-3.13, 1.15*s, .75), (-3.05, 1.15*s, .75)], .3, foil, n=22)
        tube([(1.4, .5*s, 1.75), (1.75, .5*s, 1.95)], .17, dk, .2); ball((1.8, .5*s, 1.97), .18, lamp); ball((1.75, .75*s, -.42), .15, lamp)
        tube(bend([(1.5, .8*s, -.55), (2.5, .95*s, -.75), (3.1, .9*s, -.1), (3.85, .8*s, -.3)]), .095, yel, .07, 12); [ball(p, .15, dk) for p in ((2.5, .95*s, -.75), (3.1, .9*s, -.1), (3.85, .8*s, -.3))]
        for q in (-1, 1): tube([(3.85, .8*s, -.3), (4.15, .8*s, -.3+.24*q), (4.45, .8*s, -.3+.07*q)], .055, foil, .03)
    _prism([(-3.2, .9), (-3.95, 1.9), (-4.35, 1.9), (-4.0, .6)], .14, org); _prism([(-3.2, .2), (-3.95, -.8), (-4.35, -.8), (-4.0, .5)], .14, org); tube([(-3.7, 0, .55), (-4.15, 0, .55)], .3, dk, .2, 18)
    return dict(width_units=10.6, centre=(-.05, 0, 1.2))

MORE = (jetski, mini_sub, perahu_panjang, rakit_buluh, lancang_diraja, lanun_sulu, bot_kolek, kapal_hantu, naga_laut, kapal_wap, carrier_ussr, warship_light, kapal_selam, stealth, ferry, tanker, speedboat)

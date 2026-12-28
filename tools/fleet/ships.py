"""Ferry's own ship designs. blender -b --factory-startup -P tools/fleet/ships.py -- <out folder> [ship ids]"""
import sys, os, math, random, json
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from kit import *
from ships2 import MORE

def clamp(x, a=0, b=1): return max(a, min(b, x))
def smooth(a, b, x): x = clamp((x-a)/(b-a)); return x*x*(3-2*x)

def pirate_ship():
    dark = mat("dark", "#5A3320", .7, vary=.35, planks=5, bump=.3)
    red = mat("redband", "#8E2A22", .65, vary=.3, planks=5)
    low = mat("low", "#33211A", .8, vary=.4, planks=5)
    gold = mat("gold", "#E2A93B", .3, .85)
    deck = mat("deck", "#A9763F", .8, vary=.2, stripes=3)
    mast = mat("mast", "#6B4327", .7, vary=.2)
    cloth = mat("cloth", "#EADFC4", .95, vary=.22, scale=2.2, bump=.15)
    black = mat("black", "#14110F", .5); iron = mat("iron", "#23262A", .35, .8)
    rope = mat("rope", "#3B2A1C", .9); glow = mat("glow", "#FF9A2E", emit=1.5); bone = mat("bone", "#F4EEDF", emit=.35)
    h = Hull(9.2, lambda u: 1.28*(1-max(0, (u-.45)/.55)**2.6)*(.72+.28*smooth(0, .35, u)),
             lambda u: 1.35 + 1.75*smooth(.36, .0, u) + .55*smooth(.70, .82, u) + .25*u*u,
             lambda u: -1.05 + .5*max(0, u-.8)*5*.6, rake_bow=2.1, rake_stern=.75, full=.42)
    h.build([(.12, low), (.62, dark), (1.02, red), (99, dark)], deck_t=lambda u: .84, deck_mat=deck)
    for t, r in ((1.0, .065), (.86, .045)): h.rail(t, r, gold)
    h.rail(lambda u: h.t_at(u, .62), .045, gold); h.rail(lambda u: h.t_at(u, .14), .05, dark)
    for i in range(7):                                   # gun ports with their guns run out
        u = .20 + i*.088; p = h.at(u, h.t_at(u, .82))
        box((p.x, p.y+.02, .68), (.30, .12, .30), black, .01)
        box((p.x, p.y-.10, .99), (.32, .24, .04), red, .01)
        tube([(p.x, p.y+.1, .83), (p.x+.04, p.y-.42, .86)], .085, iron, .07)
    for i in range(5):                                   # lit cabin windows
        u = .03 + i*.045; z = h.sheer(u) - .62; p = h.at(u, h.t_at(u, z))
        box((p.x, p.y, z-.17), (.24, .09, .36), gold, .02); box((p.x, p.y-.035, z-.12), (.16, .08, .26), glow, .01)
    for x, z in ((-4.55, 3.15), (-4.0, 3.2)):
        tube([(x, -.7, z), (x, -.7, z+.45)], .03, gold); ball((x, -.7, z+.58), .16, glow, 1.25)
    tube([(3.6, 0, 1.75), (5.0, 0, 2.35), (6.35, 0, 2.95)], .12, mast, .05)
    ball((4.72, 0, 1.75), .26, gold, 1.1); tube([(4.72, 0, 1.7), (4.2, 0, .9)], .16, gold, .05)
    A = math.radians(38); wv = Vector((math.cos(A), math.sin(A), 0)); nv = Vector((math.sin(A), -math.cos(A), 0))
    for mi, (x, top, spec) in enumerate(((-2.75, 6.4, ((5.8, 4.35, 1.15, 1.5),)),
                                         (-.15, 8.3, ((7.75, 6.15, 1.25, 1.6), (5.95, 3.1, 1.75, 2.15))),
                                         (2.45, 7.3, ((6.85, 5.45, 1.05, 1.4), (5.25, 2.85, 1.5, 1.85))))):
        tube([(x, 0, 1), (x-.12, 0, top)], .15, mast, .06, 12)
        for si, (z1, z0, w1, w0) in enumerate(spec):
            c = Vector((x, 0, 0)) + nv*.2
            for z, w in ((z1, w1),): tube([c - wv*(w+.18) + Vector((0, 0, z)), c + wv*(w+.18) + Vector((0, 0, z))], .06, mast)
            up, dn = Vector((0, 0, z1)), Vector((0, 0, z0))
            sail([c-wv*w1+up, c+wv*w1+up, c+wv*w0+dn, c-wv*w0+dn], nv*(.75+.1*si), cloth, torn=.16, seed=mi*7+si, holes=2+si, droop=.25)
            if mi == 1 and si == 1:                      # skull on the main sail
                k = c + nv*.99 + Vector((0, 0, 4.72)); f = nv*.05
                ball(k, .46, black, 1.0); box(k + Vector((0, 0, -.66)), (.46, .40, .34), black, .06, A)
                for s in (-1, 1): ball(k + wv*.18*s + nv*.40 + Vector((0, 0, -.03)), .13, bone)
                for s in (-1, 1): tube([k - wv*.85*s + Vector((0, 0, -.95)) + f, k + wv*.85*s + Vector((0, 0, -.25)) - nv*.1], .07, black)
        for s in (-1,): shrouds((x-.1, -.05, top*.78), [(x-.85+i*.35, -1.22, 1.75 if x > -2 else 2.7) for i in range(4)], rope)
        ball((x-.12, 0, top), .09, gold)
        tube([(x-.05, 0, top*.72), (x-.05, 0, top*.72+.28)], .34, dark, .42, 14)
    fl = mat("flag", "#101014", .9)
    sail([(-.27, 0, 9.15), (-1.95, -.2, 9.2), (-1.95, -.2, 8.25), (-.27, 0, 8.2)], (.1, -.3, .12), fl, torn=.12, seed=4)
    tube([(-.27, 0, 8.2), (-.27, 0, 9.3)], .035, mast)
    ball((-1.05, -.34, 8.85), .19, bone); tube([(-1.4, -.36, 8.45), (-.7, -.36, 8.66)], .04, bone); tube([(-1.4, -.36, 8.66), (-.7, -.36, 8.45)], .04, bone)
    for a, b, c in (((6.2, 0, 2.95), (2.45, 0, 6.3), (3.5, -.25, 2.7)), ((5.3, 0, 2.55), (2.45, 0, 4.7), (2.95, -.25, 2.3))):
        sail([b, b, a, c], (.1, -.45, 0), cloth, torn=.05, seed=9); tube([a, b], .015, rope, n=5)
    tube([(2.4, 0, 7.2), (-.2, 0, 8.2), (-2.8, 0, 6.3), (-4.6, 0, 3.3)], .014, rope, n=5)
    return dict(width_units=12.6, centre=(.45, 0, 4.0))

def jong_nusantara():
    teak = mat("teak", "#8A4E28", .65, vary=.32, planks=4.2, bump=.3); low = mat("jlow", "#3E2519", .8, vary=.4, planks=4.2)
    cream = mat("cream", "#E9D3A2", .7, vary=.15); red = mat("jred", "#A62B24", .55, vary=.15); green = mat("jgreen", "#1F6B57", .55)
    gold = mat("gold", "#E8B040", .3, .85); deck = mat("deck", "#B4854C", .8, vary=.2, stripes=3)
    mast = mat("mast", "#7A5230", .7); rope = mat("rope", "#4A3522", .9); atap = mat("atap", "#8F7440", .95, vary=.45, stripes=7, bump=.5)
    mat_sail = mat("tanja", "#D9A24E", .95, vary=.25, planks=3.4, scale=2.4); mat_sail2 = mat("tanja2", "#B4452C", .95, vary=.25, planks=3.4, scale=2.4)
    glow = mat("glow", "#FFA338", emit=1.5); dark = mat("black", "#17120F", .6)
    h = Hull(9.8, lambda u: 1.45*(1-abs(2*u-.96)**3.2*.93 if u < 1 else 0), lambda u: 1.25 + 1.75*abs(2*u-1)**2.6 + .35*u**4,
             lambda u: -1.05 + 1.1*abs(2*u-1)**5, rake_bow=1.7, rake_stern=1.3, full=.44)
    h.half = lambda u: max(.06, 1.45*(1-abs(2*u-.96)**3.0))
    h.build([(.12, low), (lambda u: .80, teak), (lambda u: .88, red), (lambda u: 1.1, cream)], deck_t=.84, deck_mat=deck)
    for t, r, m in ((1.0, .075, gold), (.88, .05, green), (.80, .05, gold)): h.rail(t, r, m)
    h.rail(lambda u: max(.05, h.t_at(u, .5)), .05, low, .04, .95)
    for i in range(13):                                  # carved lotus studs along the red band
        u = .13+i*.061; p = h.at(u, .84); ball((p.x, p.y-.03, p.z), .075, gold)
    p = h.at(.93, .72); ball((p.x, p.y-.04, p.z), .23, cream); ball((p.x+.04, p.y-.2, p.z), .12, dark)   # the bow's eye
    for sgn, u in ((1, 1.0), (-1, 0.0)):                 # curled stem and stern heads
        b = h.at(u, 1.0); pts = []
        for k in range(22):
            a = k/21*math.pi*1.65; r = .62*(1-k/21*.68)
            pts.append((b.x + sgn*(math.sin(a)*r*.9 + .05), 0, b.z - .15 + .62 - math.cos(a)*r))
        tube(pts, .17, gold if sgn > 0 else red, .06, 12)
    box((-3.15, 0, 1.5), (2.2, 1.7, .95), teak, .04); box((-3.15, 0, 2.42), (2.3, 1.8, .07), gold, .02)   # stern house, two attap roofs
    for z, w, d, hh in ((2.45, 2.75, 2.3, .75), (3.12, 1.6, 1.4, .72)):
        x = -3.15; v = [(x-w/2, -d/2, z), (x+w/2, -d/2, z), (x+w/2, d/2, z), (x-w/2, d/2, z), (x-w/2-.28, 0, z+hh), (x+w/2+.28, 0, z+hh)]
        mesh("roof", v, [(0,1,5,4), (2,3,4,5), (1,2,5), (3,0,4), (3,2,1,0)], atap, solid=.05)
        tube([v[4], v[5]], .06, gold)
        for q in (4, 5): tube([v[q], (v[q][0] + (.25 if q == 5 else -.25), 0, v[q][2]+.32)], .05, gold, .015)
    for i in range(4): box((-3.95+i*.52, -.86, 1.72), (.26, .06, .42), glow, .01)
    for x in (-4.3, -1.95, 4.0): ball((x, -.95 if x < 0 else -.4, 2.25 if x < 0 else 2.75), .13, glow, 1.3)
    tube([(-4.15, -1.25, 1.9), (-4.65, -1.45, -.9)], .07, mast); box((-4.68, -1.45, -1.0), (.55, .07, 1.15), teak, .02)  # quarter rudder
    A = math.radians(26); wv = Vector((math.cos(A), math.sin(A), 0)); nv = Vector((math.sin(A), -math.cos(A), 0))
    for i, (x, top, w, hgt, m) in enumerate(((-3.0, 6.3, 1.15, 2.1, mat_sail2), (-1.0, 7.9, 1.62, 3.7, mat_sail), (1.35, 8.2, 1.68, 3.95, mat_sail2), (3.35, 6.6, 1.18, 2.9, mat_sail))):
        tube([(x, 0, 1), (x+.1, 0, top)], .14, mast, .07, 12); ball((x+.1, 0, top+.05), .1, gold)
        tilt = math.radians(20); up = Vector((0, 0, 1)); e = wv*math.cos(tilt) - up*math.sin(tilt); f = up*math.cos(tilt) + wv*math.sin(tilt)
        c = Vector((x+.12, 0, top - .35 - hgt/2)) + nv*.22   # canted tanja sail: yard peaks aft, low corner forward
        cs = [c - e*w + f*hgt/2, c + e*w + f*hgt/2, c + e*w - f*hgt/2, c - e*w - f*hgt/2]
        sail(cs, nv*.62, m, torn=.0)
        for a, b in ((cs[0], cs[1]), (cs[3], cs[2])): d = (b-a).normalized()*.25; tube([a-d, b+d], .065, mast)
        tube([cs[3], (x-1.1, -.9, 1.7)], .014, rope, n=5); tube([(x+.1, 0, top), (x-.9, -1.2, 1.7)], .016, rope, n=5); tube([(x+.1, 0, top), (x+.9, -1.2, 1.7)], .016, rope, n=5)
        pen = [(x+.1, 0, top+.65), (x+.1, 0, top+.65), (x-1.25, -.25, top+.35), (x+.1, 0, top+.2)]
        tube([(x+.1, 0, top), (x+.1, 0, top+.7)], .025, mast); sail(pen, (0, -.15, .1), green if i % 2 else red)
    return dict(width_units=13.2, centre=(.1, 0, 3.75))

def battleship():
    steel = mat("steel", "#9AA9B6", .5, .15, vary=.13); dk = mat("steeldk", "#5C6B7A", .5, .2, vary=.12); red = mat("bred", "#8C2B26", .6, vary=.2)
    blk = mat("boot", "#1A1D21", .5); wood = mat("bdeck", "#B08A58", .8, vary=.15, stripes=4); gun = mat("gun", "#3C464F", .35, .6)
    glass = mat("glass", "#0F2E40", .1, .3); lit = mat("lit", "#FFD27A", emit=1.4); white = mat("white", "#EDF1F4", .5); redl = mat("redl", "#FF3B30", emit=6); teal = mat("teal", "#2DD4BF", emit=.3)
    h = Hull(11.4, lambda u: 1.12*(1-max(0, (u-.42)/.58)**2.3)*(.60+.40*smooth(0, .30, u)), lambda u: .95 + .95*smooth(.55, 1, u)**1.3 + .12*smooth(.2, 0, u),
             lambda u: -.85 + .25*smooth(.1, 0, u), rake_bow=1.25, rake_stern=-.35, full=.30, flare=.5)
    h.build([(-.12, red), (.10, blk), (99, steel)], deck_t=.97, deck_mat=wood)
    h.rail(1.0, .035, dk); h.rail(lambda u: h.t_at(u, .62), .05, dk, .16, .74)
    for i in range(22):
        u = .1+i*.037; p = h.at(u, h.t_at(u, .42)); ball((p.x, p.y, p.z), .045, lit if i % 3 else glass)
    p = h.at(.9, .62); tube([p + Vector((0, -.02, .22)), p + Vector((0, -.05, -.22))], .05, blk); tube([p + Vector((-.17, -.04, -.1)), p + Vector((0, -.06, -.26)), p + Vector((.17, -.04, -.1))], .045, blk)
    def turret(x, z, d, s=1.0, elev=14):
        tube([(x, 0, z-.45), (x, 0, z+.08)], .66*s, dk, n=24)
        box((x-.08*d, 0, z+.08), (1.55*s, 1.25*s, .50*s), steel, .06, taper=.82, rake=-.10*d*s)
        box((x-.52*d*s, 0, z+.58*s), (.22*s, 1.3*s, .12), dk, .02)
        e = math.radians(elev)
        for y in (-.36, 0, .36):
            a = Vector((x+.58*d*s, y*s, z+.32*s)); q = Vector((d*math.cos(e), 0, math.sin(e)))
            tube([a, a+q*.45*s], .12*s, dk, .10*s); tube([a+q*.4*s, a+q*1.75*s], .085*s, gun, .06*s, 12); tube([a+q*1.70*s, a+q*1.85*s], .082*s, blk, n=12)
    turret(3.35, 1.32, 1); turret(2.02, 1.78, 1, elev=18); turret(-3.75, 1.20, -1)
    box((-.45, 0, .9), (4.3, 1.75, .55), steel, .05); box((-.35, 0, 1.45), (3.5, 1.45, .45), steel, .05)      # superstructure
    box((.72, 0, 1.9), (1.25, 1.2, .75), steel, .05, taper=.9); box((.76, 0, 2.62), (1.45, 1.4, .10), dk, .02)
    box((.72, 0, 2.7), (1.0, 1.05, .55), steel, .05, taper=.92); box((.78, 0, 2.83), (1.04, 1.09, .17), glass, .02)
    box((.70, 0, 3.25), (1.3, 1.3, .08), dk, .02); box((.62, 0, 3.3), (.72, .75, .65), steel, .04, taper=.8); box((.66, 0, 3.52), (.70, .75, .13), glass, .02)
    box((.60, 0, 3.92), (1.0, .95, .07), dk, .02); tube([(.6, 0, 3.95), (.6, 0, 4.25)], .24, steel, .2, 16); tube([(.6, -.85, 4.38), (.6, .85, 4.38)], .10, dk, n=12)
    tube([(.5, 0, 4.2), (.42, 0, 6.0)], .06, dk, .025)
    for z, w in ((4.95, .55), (5.4, .38)): tube([(.45-w, 0, z), (.45+w, 0, z)], .025, dk)
    box((.44, 0, 5.05), (.75, .10, .34), dk, .02, rot=.5); ball((.42, 0, 6.03), .07, redl)
    for x, s in ((-.75, 1), (-1.75, .92)):                                                             # raked funnels
        tube([(x, 0, 1.85), (x-.22, 0, 3.35*s+.15)], .43*s, steel, .37*s, 24); tube([(x-.19, 0, 3.05*s+.1), (x-.235, 0, 3.4*s+.15)], .405*s, blk, .39*s, 24)
        tube([(x-.12, 0, 2.68*s), (x-.145, 0, 2.84*s)], .435*s, teal, n=24)
    box((-2.55, 0, 1.4), (.85, 1.0, .85), steel, .04, taper=.85); tube([(-2.55, 0, 2.2), (-2.62, 0, 4.4)], .055, dk, .02); tube([(-2.95, 0, 3.7), (-2.25, 0, 3.7)], .022, dk)
    for x in (-1.95, -1.15, -.35, .45, 1.2):                                                           # secondary guns
        ball((x, -.98, 1.18), .21, dk, .85); e = Vector((.35, -.45, .30)); a = Vector((x, -1.05, 1.24))
        for o in (-.05, .05): tube([a+Vector((o, 0, 0)), a+Vector((o, 0, 0))+e], .030, gun, .022, 6)
    for x in (-1.6, -.5):
        box((x, -.86, 1.95), (.72, .26, .20), white, .08); tube([(x-.3, -.72, 1.9), (x-.3, -.92, 2.4)], .02, dk); tube([(x+.3, -.72, 1.9), (x+.3, -.92, 2.4)], .02, dk)
    tube([(.42, 0, 5.8), (5.4, 0, 2.0)], .010, blk, n=4); tube([(.42, 0, 5.8), (-2.62, 0, 4.4), (-5.5, 0, 1.3)], .010, blk, n=4)
    tube([(-5.45, 0, 1.0), (-5.6, 0, 2.3)], .025, dk); sail([(-5.6, 0, 2.3), (-6.45, -.1, 2.25), (-6.43, -.1, 1.75), (-5.55, 0, 1.75)], (0, -.12, .06), mat("ens", "#12A594", .8))
    n = 26                                                                                             # railing
    for i in range(n):
        u = .05+i*.9/n; p = h.at(u, 1.0); tube([p, p+Vector((0, 0, .22))], .011, white, n=4)
    tube([h.at(.05+i*.9/n, 1.0)+Vector((0, 0, .22)) for i in range(n)], .011, white, n=4)
    return dict(width_units=13.4, centre=(-.1, 0, 2.4))

def _windows(h, z, u0, u1, n, m, size=(.10, .03, .10), zf=None):
    for i in range(n):
        u = u0+(u1-u0)*i/(n-1); q = h.at(u, h.t_at(u, z)); box((q.x, q.y-.005, z), size, m, 0)

def _railing(h, m, u0=.05, u1=.95, n=30, hgt=.2):
    for i in range(n+1):
        q = h.at(u0+(u1-u0)*i/n, 1.0); tube([q, q+Vector((0, 0, hgt))], .010, m, n=4)
    for k in (.5, 1): tube([h.at(u0+(u1-u0)*i/n, 1.0)+Vector((0, 0, hgt*k)) for i in range(n+1)], .009, m, n=4)

def _dome(x, y, z, r, m): tube([(x, y, z), (x, y, z+r)], r*.45, m, n=12); ball((x, y, z+r*1.7), r, m)

def _lifeboat(x, y, z, hullm, topm, s=1.0):
    ball((x, y, z), .15*s, hullm, .8); tube([(x-.24*s, y, z), (x+.24*s, y, z)], .14*s, hullm, n=12); ball((x-.24*s, y, z), .14*s, hullm); ball((x+.24*s, y, z), .14*s, hullm)
    box((x, y, z+.08*s), (.42*s, .2*s, .1*s), topm, .03)

def ocean_liner():
    navy = mat("lnavy", "#1B2740", .4, .1, vary=.08); red = mat("lred", "#93302A", .6, vary=.15); cream = mat("lcream", "#F2EAD8", .5, vary=.05)
    gold = mat("lgold", "#D9A441", .35, .7); fun = mat("lfun", "#E0962B", .5, vary=.08); blk = mat("lblk", "#17181C", .5); wood = mat("lwood", "#B9864F", .8, vary=.15, stripes=4)
    win = mat("lwin", "#FFC46B", emit=1.0); glass = mat("lglass", "#26394A", .15, .3); mast = mat("lmast", "#8A5A34", .7); rope = mat("lrope", "#4A4238", .9); teal = mat("lteal", "#159C8C", .5)
    h = Hull(12.6, lambda u: 1.0*(1-max(0, (u-.5)/.5)**2.4)*(.45+.55*smooth(0, .24, u)), lambda u: 1.12+.42*smooth(.72, 1, u)+.22*smooth(.2, 0, u), lambda u: -.75+.5*smooth(.09, 0, u), rake_bow=.35, rake_stern=-.55, full=.28)
    h.build([(-.02, red), (.03, cream), (lambda u: .93, navy), (lambda u: 9, cream)], deck_t=.985, deck_mat=wood)
    h.rail(.93, .022, gold); h.rail(1.0, .025, cream); _railing(h, cream)
    _windows(h, .62, .08, .93, 46, win, (.055, .03, .055)); _windows(h, .84, .08, .93, 46, win, (.055, .03, .055))
    for k, (x0, x1, w) in enumerate(((-4.1, 3.7, 1.62), (-3.6, 3.35, 1.46), (-3.0, 3.0, 1.26))):
        z = 1.1+k*.36; box(((x0+x1)/2, 0, z), (x1-x0, w, .33), cream, .03); box(((x0+x1)/2, 0, z+.31), (x1-x0+.14, w+.16, .05), wood if k == 2 else cream, .01)
        n = int((x1-x0)/.19)
        for i in range(n): box((x0+.12+i*(x1-x0-.24)/(n-1), -w/2-.006, z+.10), (.095, .02, .14), win if (i*7+k) % 5 else glass, 0)
        if k < 2:
            for i in range(0, n+1, 2): tube([(x0+i*(x1-x0)/n, -w/2-.09, z), (x0+i*(x1-x0)/n, -w/2-.09, z+.33)], .011, cream, n=4)
    box((2.75, 0, 2.2), (.8, 1.5, .34), cream, .04); box((2.8, 0, 2.31), (.76, 1.54, .14), glass, .01); box((2.75, 0, 2.54), (.95, 1.62, .05), wood, .01)
    for i in range(3):
        x = 1.65-i*1.75; r = Vector((-.34, 0, 1.75)); a = Vector((x, 0, 2.15))
        tube([a, a+r*.72], .33, fun, .33, 28); tube([a+r*.72, a+r], .335, blk, .335, 28); tube([a+r*.98, a+r*1.02], .36, blk, .36, 28); tube([a+r*.60, a+r*.66], .345, teal, n=28)
        tube([a+Vector((.36, 0, 0)), a+r+Vector((.36, 0, 0))], .025, gold, n=6)
        for s in (-1, 1): tube([a+r*.9, (x+.8*s-.2, -.6, 2.2)], .008, rope, n=4)
        for o in (-.55, .62): tube([(x+o, -.38, 2.15), (x+o, -.38, 2.5)], .06, cream, n=10); ball((x+o+.03, -.42, 2.55), .10, cream)
    for i in range(7): _lifeboat(-2.6+i*.86, -.80, 2.36, cream, wood, .95); 
    for i in range(7):
        for o in (-.26, .26): tube([(-2.6+i*.86+o, -.6, 2.18), (-2.6+i*.86+o, -.72, 2.62), (-2.6+i*.86+o, -.86, 2.58)], .014, cream, n=5)
    for x, top in ((4.35, 4.9), (-4.65, 4.6)):
        tube([(x, 0, 1.2), (x-.32, 0, top)], .06, mast, .025); tube([(x-.05, 0, 1.75), (x+(.95 if x > 0 else -.9), 0, 2.6)], .03, mast, .02)
        for s in (-1, 1): tube([(x-.28, 0, top*.9), (x+s*.55, -.7, 1.4)], .008, rope, n=4)
    tube([(4.03, 0, 4.85), (-4.97, 0, 4.55)], .008, rope, n=4); tube([(4.03, 0, 4.85), (6.2, 0, 1.6)], .008, rope, n=4)
    tube([(4.35, 0, 2.7), (4.3, 0, 2.95)], .13, mast, .15, 12)
    tube([(-6.25, 0, 1.3), (-6.55, 0, 2.2)], .02, mast); sail([(-6.55, 0, 2.2), (-7.2, -.1, 2.12), (-7.15, -.1, 1.72), (-6.42, 0, 1.75)], (0, -.12, .05), teal)
    return dict(width_units=15, centre=(-.35, 0, 2.1))

def offshore_supply():
    red = mat("ored", "#D8391F", .4, .1, vary=.06); low = mat("olow", "#1F4E5A", .6, vary=.15); white = mat("owhite", "#F4F3EC", .45, vary=.04); blk = mat("oblk", "#1B1E22", .7)
    glass = mat("oglass", "#10242E", .1, .4); grey = mat("ogrey", "#6E7A82", .6, .2, vary=.15); wood = mat("owood", "#8C6A45", .9, vary=.3, stripes=5); yel = mat("oyel", "#FFC62E", .5); org = mat("oorg", "#FF7A1A", .45)
    lit = mat("olit", "#FFD98A", emit=1.4); teal = mat("oteal", "#18B8A4", .5); beacon = mat("obea", "#FF4A3A", emit=3)
    h = Hull(10.2, lambda u: 1.45*(1-max(0, (u-.55)/.45)**2.5)*(.9+.1*smooth(0, .1, u)), lambda u: 1.15+1.35*smooth(.50, .60, u)+.45*smooth(.6, 1, u), lambda u: -.95+.5*smooth(.12, 0, u), rake_bow=1.35, rake_stern=.25, full=.24, flare=1.0)
    h.build([(.02, low), (.09, white), (99, red)], deck_t=lambda u: h.t_at(u, .92) if u < .54 else .93, deck_mat=wood)
    h.rail(1.0, .06, white, .57, 1.0); h.rail(1.0, .06, blk, 0, .52); h.rail(lambda u: h.t_at(u, .62), .055, blk, .02, .80)
    for i in range(8): u = .05+i*.085; q = h.at(u, h.t_at(u, .42)); tube([(q.x, q.y+.02, .42), (q.x, q.y-.12, .42)], .19, blk, n=18); tube([(q.x, q.y-.10, .42), (q.x, q.y-.13, .42)], .09, red, n=14)
    for i in range(3): u = .60+i*.022; q = h.at(u, h.t_at(u, 1.25)); box((q.x, q.y-.012, 1.05), (.09, .03, .95), white, 0)
    _windows(h, 1.85, .66, .90, 8, lit, (.12, .04, .12))
    q = h.at(.9, h.t_at(.9, 1.35)); tube([q+Vector((0, -.05, .2)), q+Vector((0, -.09, -.2))], .045, blk); tube([q+Vector((-.16, -.08, -.08)), q+Vector((0, -.1, -.24)), q+Vector((.16, -.08, -.08))], .04, blk)
    for k, (x, l, w, z, hh) in enumerate(((1.75, 2.7, 2.15, 2.35, .62), (1.65, 2.35, 2.0, 2.97, .55), (1.75, 1.95, 2.2, 3.52, .16))):
        box((x, 0, z), (l, w, hh), white, .05)
        if k < 2:
            for i in range(6): box((x-l/2+.28+i*(l-.55)/5, -w/2-.004, z+.2), (.18, .03, .2), lit if i % 3 else glass, .01)
    box((1.8, 0, 3.66), (1.75, 1.95, .62), glass, .06, taper=1.12); box((1.8, 0, 4.26), (2.15, 2.35, .16), white, .05)
    for i in range(6): x = .95+i*.34; tube([(x, -.985, 3.66), (x-(.35-x+1.45)*0, -1.09, 4.28)], .03, white, n=6)
    for i in range(7): tube([(.62+i*.33, -1.12, 4.4), (.62+i*.33, -1.12, 4.62)], .012, white, n=4)
    tube([(.62, -1.12, 4.62), (2.65, -1.12, 4.62)], .012, white, n=4)
    for x in (1.35, 1.95): tube([(x, -.3, 4.4), (x-.05*(1.65-x), 0, 6.1)], .035, blk, .025); tube([(x, .3, 4.4), (x, 0, 6.1)], .035, blk, .025)
    for i in range(6): z = 4.65+i*.26; tube([(1.36, -.24+i*.04, z), (1.94, -.24+i*.04, z+.24)], .018, blk, n=5); tube([(1.36, -.24+i*.04, z), (1.94, -.24+i*.04, z)], .018, blk, n=5)
    box((1.65, 0, 6.08), (.8, .5, .05), blk, .01); tube([(1.65, 0, 6.1), (1.65, 0, 6.75)], .025, blk); ball((1.65, 0, 6.78), .07, beacon); box((1.65, 0, 6.25), (.75, .08, .12), white, .02, rot=.5)
    _dome(.95, -.5, 4.4, .22, white); _dome(2.4, .3, 4.4, .18, white)
    for x, d in ((2.55, 1), (.75, -1)):                      # fire monitors
        tube([(x, -.75, 4.4), (x, -.75, 4.75)], .06, red); tube([(x-.12*d, -.75, 4.75), (x+.42*d, -.82, 5.02)], .07, red, .045)
    for y in (-.62, .62): tube([(.12, y, 2.3), (.02, y, 4.35)], .2, blk if y > 0 else red, .17, 18); tube([(.03, y, 4.2), (.0, y, 4.5)], .175, blk, .165, 18)
    _lifeboat(.62, -1.25, 2.72, org, white, 1.7); tube([(.25, -1.0, 2.6), (.25, -1.1, 3.3), (.25, -1.32, 3.25)], .035, white); tube([(1.0, -1.0, 2.6), (1.0, -1.1, 3.3), (1.0, -1.32, 3.25)], .035, white)
    for i, (x, y, m, l) in enumerate(((-4.0, .35, teal, 1.0), (-4.0, -.55, yel, .9), (-2.75, .35, org, 1.1), (-2.7, -.55, grey, 1.0), (-1.55, .3, yel, .8))): box((x, y, .95), (l, .75, .62+.14*(i % 2)), m, .04)
    for x in (-1.6, -.95): tube([(x, -.95, 1.32), (x, -.1, 1.32)], .32, grey, n=20); tube([(x, -1.0, 1.32), (x, -.92, 1.32)], .42, yel, n=20)
    tube([(-.55, .8, 1.0), (-.55, .8, 3.1)], .13, yel); tube([(-.55, .8, 3.0), (-2.4, .3, 4.15), (-3.45, 0, 3.55)], .09, yel, .05); tube([(-3.45, 0, 3.55), (-3.45, 0, 2.1)], .012, blk, n=4); box((-3.45, 0, 2.0), (.14, .1, .14), yel, .02)
    tube([(-4.95, -1.2, 1.3), (-4.95, 1.2, 1.3)], .17, grey, n=16)
    return dict(width_units=12.6, centre=(-.1, 0, 2.75))

def container_ship():
    hull = mat("chull", "#12806F", .4, .1, vary=.07); low = mat("clow", "#8E2D27", .6, vary=.15); white = mat("cwhite", "#F1F3F0", .45, vary=.04); deck = mat("cdeck", "#7A3B30", .8, vary=.15); glass = mat("cglass", "#10242E", .1, .4)
    lit = mat("clit", "#FFD98A", emit=1.4); org = mat("corg", "#FF7A1A", .45); blk = mat("cblk", "#1A1D21", .6); yel = mat("cyel", "#FFC62E", .5); mint = mat("cmint", "#5EEAD4", .5)
    cols = [mat("k%d" % i, c, .55, .1, vary=.10, stripes=11) for i, c in enumerate(("#D9482B", "#E8A32C", "#2F6FB5", "#E6E4DA", "#2A9D8F", "#7A3E9D", "#B7352D", "#56707F"))]
    h = Hull(12.8, lambda u: 1.12*(1-max(0, (u-.66)/.34)**2.4)*(.72+.28*smooth(0, .14, u)), lambda u: 1.0+.75*smooth(.84, .93, u)+.15*u, lambda u: -.85+.55*smooth(.1, 0, u), rake_bow=.95, rake_stern=-.25, full=.2, flare=.9)
    h.build([(-.1, low), (-.04, white), (99, hull)], deck_t=.96, deck_mat=deck)
    h.rail(1.0, .035, white); h.rail(lambda u: h.t_at(u, .62), .035, mint, .22, .80); _railing(h, white, .86, .99, 8)
    ball((5.6, 0, -.55), .30, low, .8); tube([(4.6, 0, -.55), (5.6, 0, -.55)], .30, low, n=16)
    rnd = random.Random(11)
    for b in range(10):                                      # container bays
        x = -2.95+b*.80; tiers = (4, 5, 5, 6, 5, 5, 4, 5, 4, 3)[b]; rows = 5 if b < 8 else 3+(b == 8)
        for r in range(rows):
            for t in range(tiers - (rnd.random() < .3)): box((x, (r-(rows-1)/2)*.37, 1.12+t*.34), (.73, .345, .325), rnd.choice(cols), .012)
        if b % 2 == 0: tube([(x-.40, -1.0, 1.0), (x-.40, -1.0, 2.5)], .025, white, n=6); tube([(x-.40, -1.0, 2.5), (x-.40, 1.0, 2.5)], .025, white, n=6)
    for k in range(6): 
        box((-4.45, 0, 1.05+k*.40), (1.35-.03*k, 1.7, .38), white, .03); box((-4.45, 0, 1.40+k*.40), (1.45, 1.82, .035), white, .01)
        for i in range(5): box((-4.95+i*.25, -.856, 1.18+k*.40), (.12, .02, .14), lit if (i+k) % 3 else glass, 0)
    box((-4.4, 0, 3.47), (1.1, 2.5, .44), white, .04); box((-4.38, 0, 3.58), (1.12, 2.54, .22), glass, .02); box((-4.4, 0, 3.92), (1.3, 2.65, .07), white, .02)
    tube([(-4.4, 0, 3.95), (-4.4, 0, 5.1)], .045, white, .025); box((-4.4, 0, 4.55), (.7, .07, .1), white, .01, rot=.5); _dome(-4.0, -.6, 3.98, .15, white); tube([(-4.7, 0, 4.8), (-4.1, 0, 4.8)], .02, white)
    box((-5.45, 0, 1.0), (.62, 1.0, 2.65), hull, .06); box((-5.45, 0, 3.6), (.64, 1.02, .38), blk, .05); box((-5.45, 0, 3.28), (.65, 1.03, .16), mint, .01)
    _lifeboat(-5.35, -.92, 1.75, org, org, 1.3); tube([(5.35, 0, 1.6), (5.35, 0, 3.4)], .05, white, .03); tube([(5.1, 0, 2.9), (5.6, 0, 2.9)], .02, white)
    return dict(width_units=14.4, centre=(-.1, 0, 1.75))

def cruise_ship():
    white = mat("uwhite", "#F7F8F6", .35, vary=.03); teal = mat("uteal", "#13A08F", .4, .1); navy = mat("unavy", "#173B57", .4); low = mat("ulow", "#1B4965", .6); glass = mat("uglass", "#1C5566", .08, .4)
    lit = mat("ulit", "#FFD58A", emit=1.2); org = mat("uorg", "#FF7A1A", .45); wood = mat("uwood", "#C79A62", .8, vary=.1, stripes=4); pool = mat("upool", "#35D0F0", .1, emit=.5); coral = mat("ucoral", "#FF6B5A", .5); dk = mat("udk", "#5B6B76", .6)
    h = Hull(13, lambda u: 1.15*(1-max(0, (u-.60)/.40)**2.2)*(.80+.20*smooth(0, .12, u)), lambda u: 1.45+.55*smooth(.72, 1, u), lambda u: -.7+.4*smooth(.1, 0, u), rake_bow=1.6, rake_stern=-.1, full=.2, flare=.6)
    h.build([(.02, low), (.10, teal), (99, white)], deck_t=.97, deck_mat=wood)
    h.rail(1.0, .035, white); _railing(h, white, .78, .99, 12)
    for a, b, r, m in ((.62, .16, .055, teal), (.50, .12, .045, coral)):   # sweeping ribbon on the bow
        h.rail(lambda u, a=a, b=b: h.t_at(u, a+(u-.55)**2*5.2*b/.16), r, m, .55, .97, both=False)
    _windows(h, .55, .05, .86, 50, navy, (.06, .03, .06)); _windows(h, .88, .05, .80, 44, lit, (.09, .03, .09))
    for k in range(6):
        z = 1.42+k*.33; x0 = -5.9+.16*k; x1 = 3.5-.36*k; w = 2.1-.03*k
        box(((x0+x1)/2, 0, z), (x1-x0, w-.24, .32), navy if k else white, .01); box(((x0+x1)/2, 0, z+.28), (x1-x0+.1, w, .055), white, .01)
        n = int((x1-x0)/.235)
        for i in range(n+1):
            x = x0+i*(x1-x0)/n; box((x, -w/2+.06, z), (.03, .13, .30), white, 0)
            if i < n and (i*5+k*3) % 7 < 3 and k: box((x+.118, -w/2+.115, z+.04), (.13, .02, .2), lit, 0)
        if k: box(((x0+x1)/2, -w/2+.01, z), (x1-x0, .015, .10), glass, 0)
        box((x1-.02, 0, z+.07), (.30, w*.9, .16), glass, .05)
    for i in range(9): _lifeboat(-4.9+i*.88, -1.14, 1.60, org, white, 1.25)
    z = 3.42; box((-1.5, 0, z), (7.4, 1.8, .06), wood, .01); box((1.0, 0, z), (1.5, 1.95, .42), white, .10, taper=.92, rake=-.12); box((1.12, 0, z+.12), (1.46, 2.0, .18), glass, .05)
    box((-1.2, -.1, z+.05), (1.5, 1.0, .05), pool, .02)
    for i in range(9): box((-2.0+i*.2, -.78, z+.06), (.09, .2, .05), coral if i % 2 else teal, 0)
    pts = [(-3.0+.45*math.cos(a/3), -.2+.45*math.sin(a/3), z+1.15-a*.045) for a in range(25)]; tube(pts, .075, coral); tube([(-3.0, -.2, z), (-3.0, -.2, z+1.3)], .06, white)
    box((-4.35, 0, z), (1.35, 1.0, .35), white, .05)      # swept twin fin funnel
    for y in (-.32, .32):
        v = [(-4.0, z+.3), (-4.75, z+1.55), (-5.35, z+1.55), (-4.95, z+.3)]
        mesh("fin", [(a, y+s*.09, b) for s in (-1, 1) for a, b in v], [(0,1,2,3), (7,6,5,4), (0,4,5,1), (1,5,6,2), (2,6,7,3), (3,7,4,0)], teal, bevel=.03)
    tube([(-4.86, -.42, z+1.05), (-4.86, .42, z+1.05)], .10, coral, n=12)
    v = [(.9, z+.4), (.45, z+1.5), (.25, z+1.5), (.3, z+.4)]
    mesh("mast", [(a, s*.09, b) for s in (-1, 1) for a, b in v], [(0,1,2,3), (7,6,5,4), (0,4,5,1), (1,5,6,2), (2,6,7,3), (3,7,4,0)], white, bevel=.02)
    box((.38, 0, z+1.1), (.7, .5, .04), white, .01); tube([(.35, 0, z+1.5), (.32, 0, z+2.1)], .02, dk); _dome(1.35, -.4, z+.4, .17, white); _dome(-.3, -.3, z+.05, .2, white); _dome(-3.75, -.4, z+.05, .18, white)
    return dict(width_units=14.6, centre=(-.1, 0, 2.1))

SHIPS = {f.__name__: f for f in (pirate_ship, jong_nusantara, battleship, ocean_liner, offshore_supply, container_ship, cruise_ship) + MORE}
if __name__ == "__main__":
    args = sys.argv[sys.argv.index("--")+1:] if "--" in sys.argv else ["out"]
    out = os.path.abspath(args[0]); os.makedirs(out, exist_ok=True)
    for name in args[1:] or SHIPS:
        reset(); view = SHIPS[name](); wl = render(os.path.join(out, name + ".png"), **view)
        with open(os.path.join(out, name + ".json"), "w") as f: json.dump({"waterline": round(wl, 4)}, f)
        print("DONE", name)

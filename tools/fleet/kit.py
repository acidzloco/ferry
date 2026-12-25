"""Shared parts for Ferry's own fleet models. Bow points +X, waterline is z=0, the camera looks from -Y."""
import bpy, math, random
from mathutils import Vector, Matrix

def reset():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    _mats.clear()

_mats = {}
def mat(name, color, rough=0.6, metal=0.0, vary=0.0, planks=0.0, emit=0.0, scale=3.0, bump=0.0, stripes=0.0):
    """A procedural material: vary = blotchy shade changes, planks/stripes = dark seams per unit of height / length."""
    if name in _mats: return _mats[name]
    m = bpy.data.materials.new(name); m.use_nodes = True
    nt = m.node_tree; N = nt.nodes; L = nt.links
    b = next(n for n in N if n.type == "BSDF_PRINCIPLED")
    c = tuple(int(color[i:i+2], 16) / 255 for i in (1, 3, 5))
    c = tuple(x / 12.92 if x <= .04045 else ((x + .055) / 1.055) ** 2.4 for x in c) + (1,)
    b.inputs["Base Color"].default_value = c
    b.inputs["Roughness"].default_value = rough
    b.inputs["Metallic"].default_value = metal
    if emit:
        b.inputs["Emission Color"].default_value = c
        b.inputs["Emission Strength"].default_value = emit
    fac = None
    tc = N.new("ShaderNodeTexCoord")
    def math_(op, a, v=None):
        n = N.new("ShaderNodeMath"); n.operation = op
        L.new(a, n.inputs[0])
        if v is not None:
            if hasattr(v, "links"): L.new(v, n.inputs[1])
            else: n.inputs[1].default_value = v
        return n.outputs[0]
    if vary or bump:
        mp = N.new("ShaderNodeMapping"); mp.inputs["Scale"].default_value = (.35, 1, 1.6)
        L.new(tc.outputs["Object"], mp.inputs[0])
        t = N.new("ShaderNodeTexNoise"); t.inputs["Scale"].default_value = scale; t.inputs["Detail"].default_value = 6
        L.new(mp.outputs[0], t.inputs["Vector"])
        noise = t.outputs[0]
        fac = math_("ADD", math_("MULTIPLY", math_("SUBTRACT", noise, .5), vary * 4), 1.0)
        if bump:
            bp = N.new("ShaderNodeBump"); bp.inputs["Strength"].default_value = bump
            L.new(noise, bp.inputs["Height"]); L.new(bp.outputs[0], b.inputs["Normal"])
    sep = N.new("ShaderNodeSeparateXYZ"); L.new(tc.outputs["Object"], sep.inputs[0])
    for k, ax in ((planks, 2), (stripes, 0)):
        if not k: continue
        seam = math_("GREATER_THAN", math_("FRACT", math_("ADD", math_("MULTIPLY", sep.outputs[ax], k), 100)), .14)
        dim = math_("ADD", math_("MULTIPLY", seam, .5), .5)
        fac = dim if fac is None else math_("MULTIPLY", fac, dim)
    if fac is not None:
        h = N.new("ShaderNodeHueSaturation"); h.inputs["Color"].default_value = c
        L.new(fac, h.inputs["Value"]); L.new(h.outputs[0], b.inputs["Base Color"])
    _mats[name] = m
    return m

def mesh(name, verts, faces, m, smooth=False, solid=0.0, bevel=0.0, mats=None, idx=None):
    me = bpy.data.meshes.new(name); me.from_pydata([tuple(v) for v in verts], [], faces); me.validate(); me.update()
    o = bpy.data.objects.new(name, me); bpy.context.scene.collection.objects.link(o)
    for x in (mats or [m]): me.materials.append(x)
    for i, p in enumerate(me.polygons):
        p.use_smooth = smooth
        if idx: p.material_index = idx[i]
    if solid:
        s = o.modifiers.new("s", "SOLIDIFY"); s.thickness = solid; s.offset = 0
    if bevel:
        s = o.modifiers.new("b", "BEVEL"); s.width = bevel; s.segments = 2; s.limit_method = "ANGLE"
    return o

def box(at, size, m, bevel=.03, rot=0.0, taper=1.0, rake=0.0):
    """Box standing on `at` (centre of its base). taper narrows the top, rake shifts the top along X."""
    x, y, z = at; a, b, h = size[0]/2, size[1]/2, size[2]
    v = [Vector((sx*a, sy*b, 0)) for sx, sy in ((-1,-1),(1,-1),(1,1),(-1,1))]
    v += [Vector((sx*a*taper + rake, sy*b*taper, h)) for sx, sy in ((-1,-1),(1,-1),(1,1),(-1,1))]
    R = Matrix.Rotation(rot, 3, "Z")
    v = [R @ p + Vector(at) for p in v]
    return mesh("box", v, [(3,2,1,0),(4,5,6,7),(0,1,5,4),(1,2,6,5),(2,3,7,6),(3,0,4,7)], m, bevel=bevel)

def tube(pts, r, m, r2=None, n=10):
    """Round bar through points; r2 = radius at the far end."""
    pts = [Vector(p) for p in pts]; r2 = r if r2 is None else r2
    V, F = [], []
    for i, p in enumerate(pts):
        d = (pts[min(i+1, len(pts)-1)] - pts[max(i-1, 0)]).normalized()
        a = d.cross(Vector((0, 0, 1)) if abs(d.z) < .9 else Vector((0, 1, 0))).normalized(); b = d.cross(a)
        q = r + (r2 - r) * i / max(1, len(pts)-1)
        for j in range(n):
            t = 2*math.pi*j/n; V.append(p + (a*math.cos(t) + b*math.sin(t))*q)
    for i in range(len(pts)-1):
        for j in range(n):
            k = (j+1) % n; F.append((i*n+j, i*n+k, (i+1)*n+k, (i+1)*n+j))
    F += [tuple(range(n))[::-1], tuple(range((len(pts)-1)*n, len(pts)*n))]
    return mesh("tube", V, F, m, smooth=n > 6)

def bend(pts, k=7):
    """More points along a smooth curve through pts, for necks and tails."""
    P = [Vector(p) for p in pts]; P = [P[0]*2-P[1]]+P+[P[-1]*2-P[-2]]; out = []
    for i in range(1, len(P)-2):
        a, b, c, d = P[i-1:i+3]
        for j in range(k):
            t = j/k; out.append(.5*(b*2+(c-a)*t+(a*2-b*5+c*4-d)*t*t+(b*3-a-c*3+d)*t**3))
    return out+[P[-2]]

def ball(at, r, m, squash=1.0):
    n, k = 20, 12; V, F = [], []
    for i in range(k+1):
        for j in range(n):
            a, t = math.pi*i/k, 2*math.pi*j/n
            V.append(Vector(at) + Vector((math.sin(a)*math.cos(t)*r, math.sin(a)*math.sin(t)*r, math.cos(a)*r*squash)))
    for i in range(k):
        for j in range(n):
            F.append((i*n+j, (i+1)*n+j, (i+1)*n+(j+1)%n, i*n+(j+1)%n))
    return mesh("ball", V, F, m, smooth=True)

class Hull:
    """A lofted hull. half(u) and sheer(u), keel(u) shape it; u runs stern(0) to bow(1), t runs keel(0) to rail(1)."""
    def __init__(s, length, half, sheer, keel, rake_bow=1.0, rake_stern=.4, full=.38, flare=0.0):
        s.L, s.half, s.sheer, s.keel, s.rb, s.rs, s.full, s.flare = length, half, sheer, keel, rake_bow, rake_stern, full, flare
    def at(s, u, t, side=-1, out=0.0):
        x0, x1 = -s.L/2 + s.rs*(1-t), s.L/2 - s.rb*max(0, 1-t)**1.3
        w = s.half(u) * (max(t, 0)**s.full) * (1 + s.flare*(t-.6)*max(0, u-.6)*2.5)
        return Vector((x0 + (x1-x0)*u, side*(w + out), s.keel(u) + (s.sheer(u) - s.keel(u))*t))
    def t_at(s, u, z): return (z - s.keel(u)) / (s.sheer(u) - s.keel(u))
    def build(s, bands, deck_t=.88, deck_mat=None, nu=150, nt=110, thick=.07):
        """bands: [(top z or t callable, material)] from the keel up."""
        mats = [b[1] for b in bands]
        for side in (-1, 1):
            V, F, I = [], [], []
            for i in range(nu+1):
                for j in range(nt+1): V.append(s.at(i/nu, j/nt, side))
            for i in range(nu):
                for j in range(nt):
                    a = i*(nt+1)+j; f = (a, a+nt+1, a+nt+2, a+1)
                    F.append(f if side < 0 else f[::-1])
                    u, t = (i+.5)/nu, (j+.5)/nt; z = s.at(u, t).z
                    I.append(next((k for k, b in enumerate(bands) if (t < b[0](u) if callable(b[0]) else z < b[0])), len(bands)-1))
            mesh("hull", V, F, None, smooth=True, solid=thick, mats=mats, idx=I)
        # transom
        V = [s.at(0, j/nt, sd) for j in range(nt+1) for sd in (-1, 1)]
        mesh("transom", V, [(2*j, 2*j+1, 2*j+3, 2*j+2) for j in range(nt)], mats[-1], solid=thick)
        if deck_mat:
            V = [s.at(i/nu, deck_t(i/nu) if callable(deck_t) else deck_t, sd) for i in range(nu+1) for sd in (-1, 1)]
            mesh("deck", V, [(2*i, 2*i+2, 2*i+3, 2*i+1) for i in range(nu)], deck_mat)
    def rail(s, t, r, m, u0=0.0, u1=1.0, n=48, out=.02, both=True):
        f = t if callable(t) else (lambda u: t)
        for sd in ((-1, 1) if both else (-1,)):
            tube([s.at(u0+(u1-u0)*i/n, f(u0+(u1-u0)*i/n), sd, out) for i in range(n+1)], r, m, n=8)

def sail(corners, billow, m, n=22, torn=0.0, seed=1, holes=0, droop=.0):
    """Patch between corners (top-left, top-right, bottom-right, bottom-left) blown along `billow`."""
    rnd = random.Random(seed); a, b, c, d = [Vector(p) for p in corners]; w = Vector(billow)
    cut = [rnd.random()*torn for _ in range(n+1)]
    V, F = [], []
    for i in range(n+1):
        for j in range(n+1):
            u, v = j/n, i/n*(1 - cut[j])
            p = (a*(1-u)+b*u)*(1-v) + (d*(1-u)+c*u)*v
            p += w * (math.sin(math.pi*u)**.8 * math.sin(math.pi*min(1, .12+v*.8))**.8)
            p += Vector((0, 0, droop*math.sin(math.pi*u)*v))
            V.append(p)
    gone = set()
    for _ in range(holes):
        x, y = rnd.randrange(3, n-4), rnd.randrange(4, n-4); r = rnd.choice((1, 1.6, 2))
        gone |= {(i, j) for i in range(n) for j in range(n) if (i-y)**2 + ((j-x)*1.3)**2 <= r*r}
    for i in range(n):
        for j in range(n):
            if (i, j) not in gone: q = i*(n+1)+j; F.append((q, q+1, q+n+2, q+n+1))
    return mesh("sail", V, F, m, smooth=True, solid=.03)

def shrouds(top, bases, m, rungs=9, r=.012):
    top = Vector(top); bases = [Vector(b) for b in bases]
    for b in bases: tube([top, b], r, m, n=5)
    for k in range(1, rungs):
        f = k/rungs; tube([top.lerp(bases[0], f), top.lerp(bases[-1], f)], r*.7, m, n=4)

def render(path, width_units=13.0, centre=(0, 0, 2.6), px=1024, yaw=22, pitch=8, samples=64):
    sc = bpy.context.scene
    for e in ("BLENDER_EEVEE", "BLENDER_EEVEE_NEXT"):
        try: sc.render.engine = e; break
        except TypeError: pass
    try: sc.eevee.taa_render_samples = samples; sc.eevee.use_raytracing = True
    except AttributeError: pass
    cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam")); sc.collection.objects.link(cam); sc.camera = cam
    cam.data.type = "ORTHO"; cam.data.ortho_scale = width_units; cam.data.clip_end = 200
    y, p = math.radians(yaw), math.radians(pitch)
    d = Vector((math.sin(y)*math.cos(p), -math.cos(y)*math.cos(p), math.sin(p)))
    cam.location = Vector(centre) + d*40; roll = math.atan(math.tan(y)*math.sin(p))   # keeps the waterline level in the picture
    cam.rotation_euler = ((-d).to_track_quat("-Z", "Y") @ Matrix.Rotation(-roll, 3, "Z").to_quaternion()).to_euler()
    def sun(direction, power, colour, angle=6):
        l = bpy.data.lights.new("sun", "SUN"); l.energy = power; l.color = colour; l.angle = math.radians(angle)
        o = bpy.data.objects.new("sun", l); sc.collection.objects.link(o)
        o.rotation_euler = Vector(direction).to_track_quat("-Z", "Y").to_euler()
    sun((-.55, .75, -.8), 4.0, (1, .90, .74))
    sun((.7, -.8, -.35), 2.4, (.6, .8, 1))
    sun((.35, 1, -.25), 1.1, (1, .95, .88), 20)
    w = bpy.data.worlds.new("w"); sc.world = w; w.use_nodes = True
    bg = next(n for n in w.node_tree.nodes if n.type == "BACKGROUND")
    bg.inputs[0].default_value = (.42, .58, .75, 1); bg.inputs[1].default_value = .6
    sc.render.film_transparent = True
    sc.render.resolution_x = sc.render.resolution_y = px
    sc.render.image_settings.file_format = "PNG"; sc.render.image_settings.color_mode = "RGBA"
    sc.view_settings.view_transform = "Standard"
    sc.render.filepath = path
    bpy.ops.render.render(write_still=True)
    return .5 + centre[2]*math.cos(p)*math.cos(roll)/width_units

import bpy, bmesh, math

# =====================================================================
#  Collections
# =====================================================================
def get_col(name, parent):
    c = bpy.data.collections.get(name)
    if c is None:
        c = bpy.data.collections.new(name)
        parent.children.link(c)
    return c

ROOT = get_col("Ship", bpy.context.scene.collection)
C_EXT = get_col("Ship_Exterior", ROOT)
C_INT = get_col("Ship_Interior", ROOT)
C = {k: get_col("Ship_" + k, C_INT) for k in
     ("Deck1", "Deck2", "Deck3", "UpperBridge", "LowerBridge", "TorpedoBay", "Vertical", "Doors", "Ceilings", "Windows")}
for c in [C_EXT] + list(C.values()):
    for o in list(c.objects):
        me = o.data
        bpy.data.objects.remove(o, do_unlink=True)
        if me and me.users == 0:
            bpy.data.meshes.remove(me)

# =====================================================================
#  Mesh helpers
# =====================================================================
class Part:
    def __init__(self, name, col):
        self.name, self.col, self.bm = name, col, bmesh.new()

    def box(self, a, b):
        x0, y0, z0 = (min(a[i], b[i]) for i in range(3))
        x1, y1, z1 = (max(a[i], b[i]) for i in range(3))
        if x1 - x0 < 1e-4 or y1 - y0 < 1e-4 or z1 - z0 < 1e-4:
            return self
        v = [self.bm.verts.new(p) for p in ((x0, y0, z0), (x1, y0, z0), (x1, y1, z0), (x0, y1, z0),
                                            (x0, y0, z1), (x1, y0, z1), (x1, y1, z1), (x0, y1, z1))]
        for f in ((0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)):
            self.bm.faces.new([v[i] for i in f])
        return self

    def loft(self, rings, caps=True):
        rs = [[self.bm.verts.new(p) for p in r] for r in rings]
        n = len(rs[0])
        for r0, r1 in zip(rs, rs[1:]):
            for i in range(n):
                j = (i + 1) % n
                self.bm.faces.new((r0[i], r0[j], r1[j], r1[i]))
        if caps:
            self.bm.faces.new(rs[0][::-1])
            self.bm.faces.new(rs[-1])
        return self

    def prism(self, pts, axis, a, b):
        """Extrude a 2D polygon along an axis. pts are (y,z) for X, (x,z) for Y, (x,y) for Z."""
        def P(u, v, w):
            return {'X': (w, u, v), 'Y': (u, w, v), 'Z': (u, v, w)}[axis]
        return self.loft([[P(u, v, a) for u, v in pts], [P(u, v, b) for u, v in pts]])

    def cyl(self, cu, cv, r, a, b, segs=8, axis='Z'):
        off = math.pi / segs
        pts = [(cu + r * math.cos(off + 2 * math.pi * i / segs), cv + r * math.sin(off + 2 * math.pi * i / segs))
               for i in range(segs)]
        return self.prism(pts, axis, a, b)

    def fin(self, ra, rb, ta, tb, tvec, tip_scale=0.5):
        """Slab between a root chord (ra, rb) and a tip chord (ta, tb), thickness along tvec."""
        vs = []
        for p, s in ((ra, 1), (rb, 1), (tb, tip_scale), (ta, tip_scale)):
            vs.append([tuple(p[i] + sg * tvec[i] * s / 2 for i in range(3)) for sg in (-1, 1)])
        lo = [self.bm.verts.new(v[0]) for v in vs]
        hi = [self.bm.verts.new(v[1]) for v in vs]
        for i in range(4):
            j = (i + 1) % 4
            self.bm.faces.new((lo[i], lo[j], hi[j], hi[i]))
        self.bm.faces.new(lo[::-1])
        self.bm.faces.new(hi)
        return self

    def finish(self):
        if not self.bm.faces:
            self.bm.free()
            return None
        bmesh.ops.recalc_face_normals(self.bm, faces=self.bm.faces)
        me = bpy.data.meshes.new(self.name)
        self.bm.to_mesh(me)
        self.bm.free()
        o = bpy.data.objects.new(self.name, me)
        self.col.objects.link(o)
        return o


def slab(part, x0, y0, x1, y1, z0, z1, holes=()):
    cl = lambda v, a, b: min(max(v, a), b)
    xs = sorted({x0, x1, *[cl(v, x0, x1) for h in holes for v in (h[0], h[2])]})
    ys = sorted({y0, y1, *[cl(v, y0, y1) for h in holes for v in (h[1], h[3])]})
    for i in range(len(xs) - 1):
        for j in range(len(ys) - 1):
            cx, cy = (xs[i] + xs[i + 1]) / 2, (ys[j] + ys[j + 1]) / 2
            if any(h[0] < cx < h[2] and h[1] < cy < h[3] for h in holes):
                continue
            part.box((xs[i], ys[j], z0), (xs[i + 1], ys[j + 1], z1))


# =====================================================================
#  Rooms, doors
# =====================================================================
T = 0.1                 # each room carries half of a 0.2 m wall
DOOR_H = 2.3
DOORS = []
OPENINGS = []           # every hole cut in a wall: doors and windows
WINDOWS = []

def door(name, x, y, z, n, kind='door', w=None):
    """n = 'Y' for a wall at constant y, 'X' for a wall at constant x."""
    w = w or {'door': 1.4, 'airlock': 1.6, 'bulkhead': 1.4}[kind]
    DOORS.append(dict(name=name, x=x, y=y, z=z, n=n, kind=kind, w=w))
    OPENINGS.append(dict(n=n, x=x, y=y, z0=z, z1=z + DOOR_H, w=w))

def window(name, n, fixed, s, a, w, z0, z1, out_len, glass_off, shell):
    """Window in the room wall at x (n='X') or y (n='Y') = fixed, looking out along s (+1/-1).
    a = centre along the wall, out_len = tunnel length to the hull, shell = hull object to cut."""
    OPENINGS.append(dict(n=n, x=fixed if n == 'X' else a, y=a if n == 'X' else fixed, z0=z0, z1=z1, w=w))
    WINDOWS.append(dict(name=name, n=n, fixed=fixed, s=s, a=a, w=w, z0=z0, z1=z1,
                        out_len=out_len, glass_off=glass_off, shell=shell))

def wall_line(part, n, fixed, t0, t1, lo, hi, z0, z1):
    ds = [d for d in OPENINGS if d['n'] == n
          and abs((d['y'] if n == 'Y' else d['x']) - fixed) < 0.16
          and lo + 0.05 < (d['x'] if n == 'Y' else d['y']) < hi - 0.05
          and d['z0'] >= z0 - 0.01 and d['z1'] <= z1 + 0.01]
    cols = {}
    for d in ds:
        cols.setdefault(round(d['x'] if n == 'Y' else d['y'], 3), []).append(d)

    def seg(a0, a1, za, zb):
        if a1 - a0 < 1e-3 or zb - za < 1e-3:
            return
        if n == 'Y':
            part.box((a0, t0, za), (a1, t1, zb))
        else:
            part.box((t0, a0, za), (t1, a1, zb))
    cur = lo
    for a in sorted(cols):
        w = max(d['w'] for d in cols[a])
        seg(cur, a - w / 2, z0, z1)
        zc = z0
        for d in sorted(cols[a], key=lambda d: d['z0']):
            seg(a - w / 2, a + w / 2, zc, d['z0'])
            zc = d['z1']
        seg(a - w / 2, a + w / 2, zc, z1)
        cur = a + w / 2
    seg(cur, hi, z0, z1)

def room(name, col, x0, y0, x1, y1, zf, h=3.3, floor=True, ceil=False, floor_holes=(), ceil_holes=()):
    W = Part(name + "_Walls", col)
    wall_line(W, 'Y', y0, y0, y0 + T, x0, x1, zf, zf + h)
    wall_line(W, 'Y', y1, y1 - T, y1, x0, x1, zf, zf + h)
    wall_line(W, 'X', x0, x0, x0 + T, y0 + T, y1 - T, zf, zf + h)
    wall_line(W, 'X', x1, x1 - T, x1, y0 + T, y1 - T, zf, zf + h)
    W.finish()
    if floor:
        F = Part(name + "_Floor", col)
        slab(F, x0, y0, x1, y1, zf - 0.2, zf, floor_holes)
        F.finish()
    if ceil:
        K = Part(name + "_Ceiling", C["Ceilings"])
        slab(K, x0, y0, x1, y1, zf + h, zf + h + 0.2, ceil_holes)
        K.finish()

def build_doors():
    J = 0.12
    for d in DOORS:
        kind, n, w, z = d['kind'], d['n'], d['w'], d['z']
        depth = {'door': 0.3, 'airlock': 1.0, 'bulkhead': 0.4}[kind]
        lt = {'door': 0.08, 'airlock': 0.12, 'bulkhead': 0.14}[kind]
        prefix = {'door': 'Door', 'airlock': 'Airlock', 'bulkhead': 'Hatchway'}[kind]
        a, c = (d['x'], d['y']) if n == 'Y' else (d['y'], d['x'])

        def B(part, a0, a1, b0, b1, z0, z1):
            if n == 'Y':
                part.box((a0, b0, z0), (a1, b1, z1))
            else:
                part.box((b0, a0, z0), (b1, a1, z1))
        F = Part(f"{prefix}_{d['name']}_Frame", C["Doors"])
        B(F, a - w / 2, a - w / 2 + J, c - depth / 2, c + depth / 2, z, z + DOOR_H)
        B(F, a + w / 2 - J, a + w / 2, c - depth / 2, c + depth / 2, z, z + DOOR_H)
        B(F, a - w / 2 + J, a + w / 2 - J, c - depth / 2, c + depth / 2, z + DOOR_H - J, z + DOOR_H)
        if kind == 'airlock':
            B(F, a - w / 2 + J, a + w / 2 - J, c - depth / 2, c + depth / 2, z, z + 0.03)
        F.finish()
        cs = [c] if kind != 'airlock' else [c - depth / 2 + lt / 2 + 0.02, c + depth / 2 - lt / 2 - 0.02]
        for k, cc in enumerate(cs):
            for side, (a0, a1) in (("L", (a - w / 2 + J, a)), ("R", (a, a + w / 2 - J))):
                L = Part(f"{prefix}_{d['name']}_Leaf{'AB'[k]}_{side}", C["Doors"])
                B(L, a0, a1, cc - lt / 2, cc + lt / 2, z + 0.03, z + DOOR_H - J)
                L.finish()

# =====================================================================
#  Small prop helpers
# =====================================================================
def ladder(part, x, y, z0, z1, along='X'):
    r, hw = 0.03, 0.25
    for s in (-1, 1):
        if along == 'X':
            part.box((x + s * hw - r, y - r, z0), (x + s * hw + r, y + r, z1))
        else:
            part.box((x - r, y + s * hw - r, z0), (x + r, y + s * hw + r, z1))
    zz = z0 + 0.3
    while zz < z1 - 0.05:
        if along == 'X':
            part.box((x - hw, y - 0.02, zz - 0.02), (x + hw, y + 0.02, zz + 0.02))
        else:
            part.box((x - 0.02, y - hw, zz - 0.02), (x + 0.02, y + hw, zz + 0.02))
        zz += 0.3

def railing(part, x0, y0, x1, y1, z, h=1.0):
    r = 0.03
    L = math.hypot(x1 - x0, y1 - y0)
    for zz in (z + h, z + h * 0.5):
        part.box((min(x0, x1) - r, min(y0, y1) - r, zz - r), (max(x0, x1) + r, max(y0, y1) + r, zz + r))
    n = max(1, math.ceil(L / 1.5))
    for i in range(n + 1):
        px, py = x0 + (x1 - x0) * i / n, y0 + (y1 - y0) * i / n
        part.box((px - r, py - r, z), (px + r, py + r, z + h))

def chair(p, x, y, z, face='N'):
    p.box((x - 0.1, y - 0.1, z), (x + 0.1, y + 0.1, z + 0.35))
    p.box((x - 0.27, y - 0.27, z + 0.35), (x + 0.27, y + 0.27, z + 0.47))
    bx, by = {'N': (0, -1), 'S': (0, 1), 'E': (-1, 0), 'W': (1, 0)}[face]
    if bx:
        p.box((x + bx * 0.27, y - 0.27, z + 0.47), (x + bx * 0.19, y + 0.27, z + 1.05))
    else:
        p.box((x - 0.27, y + by * 0.27, z + 0.47), (x + 0.27, y + by * 0.19, z + 1.05))

def console(p, x0, y0, x1, y1, z, h=1.0):
    p.box((x0, y0, z), (x1, y1, z + h))
    p.box((x0 + 0.06, y0 + 0.06, z + h), (x1 - 0.06, y1 - 0.06, z + h + 0.05))

def long_console(p, y0, y1, z):
    p.prism([(-1, z), (1, z), (1, z + 0.6), (0.5, z + 1.6), (-0.5, z + 1.6), (-1, z + 0.6)], 'Y', y0, y1)

def bunk(p, x0, y0, x1, y1, z):
    p.box((x0, y0, z + 0.35), (x1, y1, z + 0.5))
    p.box((x0, y0, z + 1.35), (x1, y1, z + 1.5))
    for px in (x0, x1 - 0.06):
        for py in (y0, y1 - 0.06):
            p.box((px, py, z), (px + 0.06, py + 0.06, z + 1.9))

def crates(p, x0, y0, x1, y1, z, seed=1):
    k = seed
    y = y0
    while y < y1 - 0.9:
        x = x0
        while x < x1 - 0.9:
            k = (k * 1103515245 + 12345) & 0x7fffffff
            s = 0.8 + (k % 5) * 0.12
            hh = 0.7 + (k >> 4) % 4 * 0.35
            if (k >> 8) % 4:
                p.box((x, y, z), (x + s, y + s, z + hh))
            x += 1.5
        y += 1.5

# =====================================================================
#  Layout constants
# =====================================================================
Z1, Z2, Z3 = 5.0, 1.5, -2.0            # deck floor heights (Deck 1 top, Deck 3 bottom)
ZLB, ZUB = -10.85, 14.05               # lower / upper bridge floors
COCKPIT_Y0, COCKPIT_Y1, COCKPIT_HW = 2.7, 6.0, 1.5   # upper bridge cockpit: from the bridge's front wall to the window
STAIR_HOLE = (-1.4, -17.5, 1.4, -12.8)
SHAFT_HOLE = (-0.9, -10.2, 0.9, -7.8)
LOW_AFT_HOLE = (-0.7, -4.5, 0.7, -3.1)
UP_AFT_HOLE = (-0.7, -20.5, 0.7, -19.3)
D1, D2, D3 = C["Deck1"], C["Deck2"], C["Deck3"]

# ---------------- doors (declared first: rooms cut their walls from this list) -------------
for zf, dk in ((Z1, "D1"), (Z2, "D2"), (Z3, "D3")):
    for s, sd in ((-1, "Port"), (1, "Stbd")):
        door(f"{dk}_Stairwell_{sd}", s * 1.5, -12.0, zf, 'X', 'airlock', 1.4)
        door(f"{dk}_Hall_AftRoom_{sd}", s * 2.5, -18, zf, 'Y', 'airlock')        # reactor / reactor gallery / brig
        door(f"{dk}_Hall_SideRoom_{sd}", s * 3.5, -14.5, zf, 'X', 'door')
        door(f"{dk}_SideRoom_AftRoom_{sd}", s * 7.0, -18, zf, 'Y', 'door')
        door(f"{dk}_Hall_FwdRoom_{sd}", s * 2.5, -5.5, zf, 'Y', 'airlock' if dk == "D3" else 'door')
    door(f"{dk}_LadderShaft", 0, -7.7, zf, 'Y', 'bulkhead')
for s, sd in ((-1, "Port"), (1, "Stbd")):
    door(f"D2_Mess_Corridor_{sd}" if s < 0 else f"D2_Medbay_Corridor_{sd}", s * 7.45, -5.5, Z2, 'Y', 'door')
    door(f"D2_SensorRoom_Corridor_{sd}", s * 5.9, 3.0, Z2, 'X', 'door')
    door(f"D2_Corridor_Mid_Fwd_{sd}", s * 7.45, 12.4, Z2, 'Y', 'airlock')
    door(f"D2_Corridor_ForwardHall_{sd}", s * 7.45, 59, Z2, 'Y', 'airlock')
    door(f"D1_TorpedoControl_SideRoom_{sd}", s * 5.9, 3.0, Z1, 'X', 'door')
door("D2_Engine_Reactor", 0, -31, Z2, 'Y', 'airlock')
door("D2_ForwardHall_Observation", 0, 72, Z2, 'Y', 'airlock')
door("D1_TorpedoControl_Catwalk", 0, 12.4, Z1, 'Y', 'airlock')
door("D1_Catwalk_ForwardLanding", 0, 59, Z1, 'Y', 'airlock')
door("D3_Magazine_TorpedoBay", 0, 12.4, Z3, 'Y', 'airlock')
for i in range(4):
    door(f"D3_BrigCell_{i + 1}", -5.1 + 2.55 * i + 1.275, -23, Z3, 'Y', 'door', 1.3)

# ---------------- windows (declared before rooms so walls get their openings) -------------
window("Observation", 'Y', 84.0, 1, 0.0, 6.8, -0.2, 3.6, 2.2, 1.85, "Ext_Hull")
for s, sd in ((-1, "Port"), (1, "Stbd")):
    for i, (ya, yb) in enumerate(((-19.5, -13.5), (-12.3, -7.9), (-6.8, -0.6))):
        window(f"UpperBridge_{sd}_{i + 1}", 'X', s * 2.5, s, (ya + yb) / 2, yb - ya, 15.25, 16.6, 1.2, 0.85, "Ext_Sail")
    for i, (ya, yb) in enumerate(((-15.6, -10.6), (-7.2, 0.0))):
        window(f"LowerBridge_{sd}_{i + 1}", 'X', s * 2.2, s, (ya + yb) / 2, yb - ya, -9.9, -9.0, 1.35, 1.05, "Ext_LowerBridgeGondola")
window("LowerBridge_Front", 'Y', 1.0, 1, 0.0, 2.4, -9.9, -9.0, 2.8, 2.45, "Ext_LowerBridgeGondola")
# Upper bridge cockpit: a nose alcove ahead of the bridge with a forward window in the sail's nose.
OPENINGS.append(dict(n='Y', x=0.0, y=COCKPIT_Y0, z0=ZUB, z1=ZUB + 3.15, w=COCKPIT_HW * 2 - 0.2))
window("UpperBridge_Front", 'Y', COCKPIT_Y1, 1, 0.0, 2.6, ZUB + 0.85, ZUB + 2.75, 0.55, 0.45, "Ext_Sail")

# ---------------- Deck 2 (main deck, the only one reaching the bow) -------------
room("D2_EngineRoom", D2, -3.5, -58, 3.5, -31, Z2, ceil=True)
room("D2_ReactorRoom", D2, -5.1, -31, 5.1, -18, Z2, h=6.8, ceil=True, ceil_holes=[UP_AFT_HOLE])
room("D2_Workshop", D2, -9, -31, -5.1, -18, Z2)
room("D2_LifeSupport", D2, 5.1, -31, 9, -18, Z2)
room("D2_Hall", D2, -3.5, -18, 3.5, -5.5, Z2, floor_holes=[STAIR_HOLE, SHAFT_HOLE])
room("D2_MessHall", D2, -9, -18, -3.5, -5.5, Z2)
room("D2_Medbay", D2, 3.5, -18, 9, -5.5, Z2)
room("D2_SensorRoom", D2, -5.9, -5.5, 5.9, 12.4, Z2)
for s, sd in ((-1, "Port"), (1, "Stbd")):
    xa, xb = sorted((s * 9, s * 5.9))
    room(f"D2_Corridor_{sd}_Mid", D2, xa, -5.5, xb, 12.4, Z2)
    room(f"D2_Corridor_{sd}_Fwd", D2, xa, 12.4, xb, 59, Z2, ceil=True)
room("D2_ForwardHall", D2, -9, 59, 9, 72, Z2, ceil=True, ceil_holes=[(-2, 59, 2, 62.5)])
room("D2_Observation", D2, -4, 72, 4, 84, -1.0, h=5.8, ceil=True)

# ---------------- Deck 1 (upper) -------------
room("D1_CrewQuarters_Port_A", D1, -9, -31, -5.1, -18, Z1, ceil=True)
room("D1_CrewQuarters_Stbd_A", D1, 5.1, -31, 9, -18, Z1, ceil=True)
room("D1_Hall", D1, -3.5, -18, 3.5, -5.5, Z1, ceil=True, floor_holes=[STAIR_HOLE, SHAFT_HOLE], ceil_holes=[SHAFT_HOLE])
room("D1_CrewQuarters_Port_B", D1, -9, -18, -3.5, -5.5, Z1, ceil=True)
room("D1_Washroom", D1, 3.5, -18, 9, -5.5, Z1, ceil=True)
room("D1_TorpedoControl", D1, -5.9, -5.5, 5.9, 12.4, Z1, ceil=True)
room("D1_Armory", D1, -9, -5.5, -5.9, 12.4, Z1, ceil=True)
room("D1_CaptainsCabin", D1, 5.9, -5.5, 9, 12.4, Z1, ceil=True)
room("D1_ForwardLanding", D1, -2, 59, 2, 62.5, Z1, ceil=True, floor_holes=[(-0.5, 61.0, 0.5, 62.3)])

# ---------------- Deck 3 (lower) -------------
for i in range(4):
    room(f"D3_BrigCell_{i + 1}", D3, -5.1 + 2.55 * i, -31, -5.1 + 2.55 * (i + 1), -23, Z3)
room("D3_BrigGuardRoom", D3, -5.1, -23, 5.1, -18, Z3)
room("D3_Cargo_Port_A", D3, -9, -31, -5.1, -18, Z3)
room("D3_Cargo_Stbd_A", D3, 5.1, -31, 9, -18, Z3)
room("D3_Hall", D3, -3.5, -18, 3.5, -5.5, Z3, floor_holes=[SHAFT_HOLE])
room("D3_CargoHold", D3, -9, -18, -3.5, -5.5, Z3)
room("D3_MachineShop", D3, 3.5, -18, 9, -5.5, Z3)
room("D3_TorpedoMagazine", D3, -9, -5.5, 9, 12.4, Z3, floor_holes=[LOW_AFT_HOLE])

# ---------------- Torpedo bay, shafts, bridges -------------
room("TorpedoBay", C["TorpedoBay"], -5.9, 12.4, 5.9, 59, -7.3, h=15.6, ceil=True)
V = C["Vertical"]
room("Stairwell", V, -1.5, -17.6, 1.5, -11.2, Z3, h=10.3, floor=False)
room("LadderShaft_Main", V, -1, -10.3, 1, -7.7, -8.4, h=22.25, floor=False)
room("LadderShaft_LowerAft", V, -0.8, -4.6, 0.8, -3.0, -8.4, h=6.2, floor=False)
room("LadderShaft_UpperAft", V, -0.8, -20.6, 0.8, -19.2, 8.5, h=5.35, floor=False)
room("LowerBridge", C["LowerBridge"], -2.2, -16.5, 2.2, 1.0, ZLB, h=2.45, ceil=True, ceil_holes=[SHAFT_HOLE, LOW_AFT_HOLE])
room("UpperBridge", C["UpperBridge"], -2.5, -21.2, 2.5, 2.7, ZUB, h=3.15, ceil=True, floor_holes=[SHAFT_HOLE, UP_AFT_HOLE])
room("UpperBridge_Cockpit", C["UpperBridge"], -COCKPIT_HW, COCKPIT_Y0, COCKPIT_HW, COCKPIT_Y1, ZUB, h=3.15, ceil=True)
build_doors()

# ---------------- stairs -------------
for zf, nm in ((Z3, "Stairs_Deck3_to_Deck2"), (Z2, "Stairs_Deck2_to_Deck1")):
    p = Part(nm, V)
    for i in range(1, 11):
        top = zf + i * 0.175
        ya = -12.8 - (i - 1) * 0.36
        p.box((0.1, ya - 0.36, max(top - 0.35, zf)), (1.4, ya, top))
    p.box((-1.4, -17.5, zf + 1.6), (1.4, -16.4, zf + 1.75))
    for j in range(1, 11):
        top = zf + 1.75 + j * 0.175
        ya = -16.4 + (j - 1) * 0.36
        p.box((-1.4, ya, top - 0.35), (-0.1, ya + 0.36, top))
    p.finish()
p = Part("Stairs_Spine", V)
p.box((-0.06, -16.4, Z3), (0.06, -12.8, 8.3))
p.finish()

# ---------------- ladders and hatches -------------
p = Part("Ladder_Main_LowerBridge_to_UpperBridge", V); ladder(p, 0, -10.05, ZLB, ZUB + 1.1); p.finish()
p = Part("Ladder_LowerAft_Deck3_to_LowerBridge", V); ladder(p, 0, -4.35, ZLB, Z3 + 1.1); p.finish()
p = Part("Ladder_UpperAft_ReactorGallery_to_UpperBridge", V); ladder(p, 0, -20.35, Z1, ZUB + 1.4); p.finish()
p = Part("Ladder_TorpedoBay_Floor_to_Catwalk", V); ladder(p, 1.3, 12.62, -7.3, Z1 + 1.1); p.finish()
p = Part("Ladder_ForwardLanding_to_Deck2", V); ladder(p, 0, 62.15, Z2, Z1 + 1.1); p.finish()
p = Part("Ladder_ReactorGallery_to_Deck2", V); ladder(p, 4.5, -21.08, Z2, Z1 + 1.1); p.finish()
for nm, zz in (("LowerBridge", -8.3), ("Deck3", Z3), ("Deck2", Z2), ("Deck1", Z1), ("SailTrunk", 8.45), ("UpperBridge", ZUB)):
    p = Part(f"Hatch_MainShaft_{nm}", C["Doors"]); p.box((-0.9, -9.85, zz - 0.08), (0.9, -7.8, zz)); p.finish()
p = Part("Hatch_LowerAftShaft_Deck3", C["Doors"]); p.box((-0.7, -4.15, Z3 - 0.08), (0.7, -3.1, Z3)); p.finish()
p = Part("Hatch_UpperAftShaft_UpperBridge", C["Doors"]); p.box((-0.7, -20.15, ZUB + 0.22), (0.7, -19.3, ZUB + 0.3)); p.finish()
p = Part("Hatch_UpperAftShaft_Reactor", C["Doors"]); p.box((-0.7, -20.15, 8.37), (0.7, -19.3, 8.45)); p.finish()

# =====================================================================
#  Props
# =====================================================================
# --- Engine room
p = Part("D2_EngineRoom_Props", D2)
for s in (-1, 1):
    for k in range(4):
        ya = -56.5 + k * 6.4
        p.box((s * 3.35, ya, Z2), (s * 2.3, ya + 5.2, Z2 + 2.3))
        p.cyl(s * 2.9, Z2 + 2.75, 0.3, ya, ya + 5.2, 8, 'Y')
console(p, -1.2, -57.7, 1.2, -57.0, Z2, 1.1)
p.finish()

# --- Reactor room (two decks tall) with gallery on Deck 1 level
p = Part("D2_ReactorRoom_Props", D2)
p.cyl(0, -25.5, 2.0, Z2, 8.3, 8)
p.cyl(0, -25.5, 2.8, Z2, Z2 + 0.5, 8)
p.cyl(0, -25.5, 2.8, 7.6, 8.3, 8)
for s in (-1, 1):
    console(p, s * 4.9, -26.7, s * 4.2, -24.3, Z2, 1.1)
console(p, -1.2, -22.3, 1.2, -21.7, Z2, 1.1)        # forward of the core, clear of the engine room door
p.finish()
p = Part("D1_ReactorGallery", D1)
p.box((-5.0, -21.0, Z1 - 0.15), (5.0, -18.1, Z1))
railing(p, -5.0, -21.0, 4.15, -21.0, Z1)
p.finish()

# --- Workshop / life support
p = Part("D2_Workshop_Props", D2)
p.box((-8.85, -30.5, Z2), (-8.1, -19.5, Z2 + 0.9))
for k in range(4):
    p.box((-5.9, -30.3 + k * 2.4, Z2), (-5.3, -28.6 + k * 2.4, Z2 + 2.0))
p.finish()
p = Part("D2_LifeSupport_Props", D2)
for k in range(5):
    p.cyl(8.05, -29.8 + k * 2.3, 0.8, Z2, Z2 + 2.7, 8)
console(p, 5.3, -27, 5.9, -23, Z2, 1.1)
p.finish()

# --- Mess hall
p = Part("D2_MessHall_Props", D2)
p.box((-8.85, -17.0, Z2), (-8.2, -6.6, Z2 + 0.9))            # galley counter
for yc in (-15.0, -11.75, -8.5):
    p.box((-6.35, yc - 1.1, Z2 + 0.7), (-5.45, yc + 1.1, Z2 + 0.76))
    p.box((-5.98, yc - 0.9, Z2), (-5.82, yc + 0.9, Z2 + 0.7))
    for bx in (-6.95, -5.2):
        p.box((bx, yc - 1.1, Z2 + 0.38), (bx + 0.35, yc + 1.1, Z2 + 0.45))
        p.box((bx + 0.1, yc - 0.9, Z2), (bx + 0.25, yc + 0.9, Z2 + 0.38))
p.finish()

# --- Medbay
p = Part("D2_Medbay_Props", D2)
for yc in (-15.5, -12.2, -8.9):
    p.box((7.85, yc - 1.0, Z2 + 0.5), (8.85, yc + 1.0, Z2 + 0.65))
    p.box((8.1, yc - 0.8, Z2), (8.6, yc + 0.8, Z2 + 0.5))
console(p, 3.7, -9.5, 4.3, -6.3, Z2, 0.9)
p.finish()

# --- Sensor room (Deck 2) and torpedo control (Deck 1): long central console + seats
for nm, col, zf in (("D2_SensorRoom_Props", D2, Z2), ("D1_TorpedoControl_Props", D1, Z1)):
    p = Part(nm, col)
    long_console(p, -1.6, 9.5, zf)
    for k in range(5):
        chair(p, -1.6, -0.6 + k * 2.2, zf, 'E')
        chair(p, 1.6, -0.6 + k * 2.2, zf, 'W')
    for s in (-1, 1):
        console(p, s * 5.75, 5.2, s * 5.15, 11.6, zf, 1.1)
        console(p, s * 5.75, -4.8, s * 5.15, 0.8, zf, 1.1)
    p.finish()

# --- Forward corridor props: nothing, kept clear

# --- Forward hall with thruster control stations
p = Part("D2_ForwardHall_Props", D2)
for s, sd in ((-1, "Port"), (1, "Stbd")):
    console(p, s * 8.85, 63.6, s * 8.2, 66.6, Z2, 1.1)
    chair(p, s * 7.6, 65.1, Z2, 'W' if s < 0 else 'E')
p.box((-3.5, 65.0, Z2 + 0.38), (3.5, 65.5, Z2 + 0.45))
p.box((-3.3, 65.15, Z2), (3.3, 65.35, Z2 + 0.38))
for k in range(5):
    p.box((-4.8 + k * 0.7, 59.15, Z2), (-4.2 + k * 0.7, 59.65, Z2 + 2.0))
p.finish()

# --- Observation lounge (sunken floor)
p = Part("D2_Observation_Props", D2)
slab(p, -3.9, 72.1, 3.9, 73.4, Z2 - 0.2, Z2)
for i in range(1, 14):
    top = Z2 - i * (2.5 / 14)
    ya = 73.4 + (i - 1) * 0.28
    p.box((-0.8, ya, top - 0.3), (0.8, ya + 0.28, top))
railing(p, -3.9, 73.4, -0.85, 73.4, Z2)
railing(p, 0.85, 73.4, 3.9, 73.4, Z2)
for s in (-1, 1):
    p.box((s * 3.85, 77.5, -1.0), (s * 3.25, 83.5, -0.55))
p.box((-2.5, 82.6, -1.0), (2.5, 83.2, -0.55))
p.finish()

# --- Crew quarters
for s, sd in ((-1, "Port"), (1, "Stbd")):
    p = Part(f"D1_CrewQuarters_{sd}_A_Props", D1)
    for k in range(5):
        xa, xb = sorted((s * 8.85, s * 7.95))
        bunk(p, xa, -30.6 + k * 2.5, xb, -28.6 + k * 2.5, Z1)
    for k in range(6):
        xa, xb = sorted((s * 5.25, s * 5.75))
        p.box((xa, -30.4 + k * 1.6, Z1), (xb, -29.6 + k * 1.6, Z1 + 2.0))
    p.finish()
p = Part("D1_CrewQuarters_Port_B_Props", D1)
for k in range(5):
    bunk(p, -8.85, -17.5 + k * 2.4, -7.95, -15.5 + k * 2.4, Z1)
p.box((-6.3, -10.8, Z1 + 0.7), (-5.2, -8.4, Z1 + 0.76))
p.box((-5.85, -10.4, Z1), (-5.65, -8.8, Z1 + 0.7))
for k in range(3):
    chair(p, -6.75, -10.3 + k * 0.7, Z1, 'E')
    chair(p, -4.75, -10.3 + k * 0.7, Z1, 'W')
p.finish()

# --- Washroom
p = Part("D1_Washroom_Props", D1)
for k in range(6):
    p.box((7.5, -16.4 + k * 1.3, Z1), (8.9, -16.34 + k * 1.3, Z1 + 2.0))
for k in range(5):
    p.box((8.3, -16.0 + k * 1.3, Z1), (8.85, -15.3 + k * 1.3, Z1 + 0.45))
p.box((3.7, -10.2, Z1 + 0.6), (4.25, -6.0, Z1 + 0.9))
for k in range(3):
    p.box((3.75 + 0, -8.2 + k * 0.0, Z1), (3.75, -8.2, Z1))
p.box((7.4, -9.2, Z1), (8.9, -9.14, Z1 + 2.1))
p.box((7.4, -7.6, Z1), (8.9, -7.54, Z1 + 2.1))
p.finish()

# --- Armory / captain's cabin
p = Part("D1_Armory_Props", D1)
for k in range(5):
    p.box((-8.85, -4.8 + k * 3.3, Z1), (-8.3, -2.2 + k * 3.3, Z1 + 2.1))
p.box((-6.6, 6.0, Z1), (-6.1, 11.5, Z1 + 0.9))
p.finish()
p = Part("D1_CaptainsCabin_Props", D1)
p.box((7.9, 9.6, Z1 + 0.35), (8.85, 11.7, Z1 + 0.55))
p.box((7.9, 9.6, Z1), (8.85, 11.7, Z1 + 0.35))
p.box((6.1, 6.0, Z1 + 0.7), (6.8, 8.0, Z1 + 0.76))
p.box((6.15, 6.1, Z1), (6.25, 7.9, Z1 + 0.7))
chair(p, 7.3, 7.0, Z1, 'W')
p.box((8.3, -4.8, Z1), (8.85, -1.5, Z1 + 2.0))
p.box((6.4, -4.9, Z1 + 0.4), (8.0, -4.2, Z1 + 0.5))
p.finish()

# --- Brig
p = Part("D3_Brig_Props", D3)
for i in range(4):
    x = -5.1 + 2.55 * i
    p.box((x + 0.2, -30.8, Z3), (x + 1.0, -28.8, Z3 + 0.45))
console(p, -1.2, -20.9, 1.2, -20.2, Z3, 0.9)
chair(p, 0, -21.4, Z3, 'N')
p.finish()

# --- Cargo and machine shop
p = Part("D3_Cargo_Props", D3)
crates(p, -8.8, -30.7, -5.4, -19.5, Z3, 3)
crates(p, 5.4, -30.7, 8.8, -19.5, Z3, 7)
crates(p, -8.8, -16.0, -5.2, -6.2, Z3, 11)             # leaves the aft door clear
p.finish()
p = Part("D3_MachineShop_Props", D3)
p.box((8.1, -17.3, Z3), (8.85, -6.3, Z3 + 0.9))
for k in range(3):
    p.box((5.3, -16.6 + k * 3.6, Z3), (6.6, -14.8 + k * 3.6, Z3 + 1.3))
p.finish()

# --- Torpedo magazine: racks of spare torpedoes
p = Part("D3_TorpedoMagazine_Props", D3)
for s in (-1, 1):
    for ya, yb in ((-4.5, 2.5), (4.0, 11.0)):
        for ix in range(3):
            for iz in range(3):
                p.cyl(s * (6.5 + ix * 0.8), Z3 + 0.45 + iz * 0.75, 0.3, ya, yb, 8, 'Y')
        for yy in (ya + 0.5, yb - 0.7):
            xa, xb = sorted((s * 6.0, s * 8.6))
            p.box((xa, yy, Z3), (xb, yy + 0.2, Z3 + 2.5))
p.finish()

# --- Torpedo bay: 16 launch tubes, Deck 1 catwalk, Deck 3 gantry
p = Part("TorpedoBay_LaunchTubes", C["TorpedoBay"])
for k in range(8):
    for s in (-1, 1):
        p.cyl(s * 3.3, 17.22 + k * 5.3, 1.4, -7.3, 8.3, 12)
p.finish()
p = Part("TorpedoBay_Catwalk_Deck1", C["TorpedoBay"])
p.box((-0.9, 12.5, Z1 - 0.15), (0.9, 58.9, Z1))
railing(p, -0.9, 12.5, -0.9, 58.9, Z1)
railing(p, 0.9, 13.7, 0.9, 58.9, Z1)
p.finish()
p = Part("TorpedoBay_Gantry_Deck3", C["TorpedoBay"])
p.box((-1.5, 12.5, Z3 - 0.15), (0.95, 15.3, Z3))
railing(p, -1.5, 15.3, 0.95, 15.3, Z3)
railing(p, -1.5, 12.5, -1.5, 15.3, Z3)
p.finish()

# --- Lower bridge
p = Part("LowerBridge_Props", C["LowerBridge"])
for s in (-1, 1):
    console(p, s * 2.05, -15.5, s * 1.45, -11.2, ZLB, 1.0)
    console(p, s * 2.05, -6.8, s * 1.45, -5.2, ZLB, 1.0)
    console(p, s * 2.05, -2.3, s * 1.45, 0.2, ZLB, 1.0)
    chair(p, s * 0.6, -0.6, ZLB, 'N')
console(p, -1.3, 0.25, 1.3, 0.85, ZLB, 0.95)
console(p, -1.0, -16.35, 1.0, -15.8, ZLB, 1.0)
p.finish()

# --- Upper bridge: long, narrow take on a starship bridge
UB = C["UpperBridge"]
# Screens either side of the cockpit opening, over the navigation stations in the front corners.
p = Part("UpperBridge_Viewscreen", UB)
for s in (-1, 1):
    xa, xb = sorted((s * 1.6, s * 2.35))
    p.box((xa, 2.5, ZUB + 1.25), (xb, 2.58, ZUB + 2.55))
p.finish()
p = Part("UpperBridge_Nav", UB)
for s in (-1, 1):
    console(p, s * 2.4, 1.9, s * 1.65, 2.6, ZUB, 0.95)
p.finish()
# The helm: one seat in the cockpit, behind a low console so the pilot sees out of the window.
p = Part("UpperBridge_Helm", UB)
chair(p, 0, 3.5, ZUB, 'N')
console(p, -1.0, 4.5, 1.0, 5.0, ZUB, 0.75)
p.finish()
p = Part("UpperBridge_CaptainsChair", UB)
p.cyl(0, -3.6, 0.9, ZUB, ZUB + 0.15, 8)
chair(p, 0, -3.6, ZUB + 0.15, 'N')
for s in (-1, 1):
    p.box((s * 0.3, -3.85, ZUB + 0.6), (s * 0.48, -3.3, ZUB + 0.8))
p.finish()
p = Part("UpperBridge_TacticalRail", UB)
console(p, -0.7, -5.75, 0.7, -5.3, ZUB, 1.1)        # walkways pass either side of it
p.finish()
p = Part("UpperBridge_SideStations", UB)
for s in (-1, 1):
    console(p, s * 2.38, -6.6, s * 1.9, -0.6, ZUB, 1.0)   # standing stations: the room is too narrow for seats and a walkway
p.finish()
p = Part("UpperBridge_LadderWell_Rails", UB)
railing(p, -1.0, -10.2, -1.0, -7.8, ZUB)
railing(p, 1.0, -10.2, 1.0, -7.8, ZUB)
p.finish()
p = Part("UpperBridge_AftPlatform", UB)
slab(p, -2.4, -21.1, 2.4, -12.0, ZUB, ZUB + 0.3, [UP_AFT_HOLE])
p.box((-1.0, -12.0, ZUB), (1.0, -11.65, ZUB + 0.15))
for s in (-1, 1):
    railing(p, s * 2.4, -12.0, s * 1.05, -12.0, ZUB + 0.3)
p.finish()
p = Part("UpperBridge_AftStations", UB)
for s in (-1, 1):
    console(p, s * 2.38, -18.6, s * 1.9, -13.0, ZUB + 0.3, 1.0)
console(p, -0.6, -16.6, 0.6, -14.4, ZUB + 0.3, 0.9)
p.finish()

# =====================================================================
#  Exterior shell: Typhoon proportions, hard-edged plating
# =====================================================================
def section(hw, zt, zb):
    h = zt - zb
    r = [(0.72 * hw, zt), (0.94 * hw, zt - 0.15 * h), (hw, zt - 0.36 * h),
         (hw, zb + 0.33 * h), (0.83 * hw, zb + 0.13 * h), (0.55 * hw, zb)]
    return r + [(-x, z) for x, z in reversed(r)]

STATIONS = [(-84, 7.5, 6.0, -5.0), (-78, 9.0, 7.5, -6.2), (-62, 11.0, 9.0, -8.0), (-50, 11.8, 9.6, -8.6),
            (70, 11.8, 9.6, -8.6), (78, 10.6, 8.6, -7.8), (86, 7.0, 5.5, -4.5)]
p = Part("Ext_Hull", C_EXT)
p.loft([[(x, y, z) for x, z in section(hw, zt, zb)] for y, hw, zt, zb in STATIONS])
p.finish()

MID = section(11.8, 9.6, -8.6)[:6]
def edge_plate(part, A, B, y0, y1, t=0.3, inset=0.12):
    dx, dz = B[0] - A[0], B[1] - A[1]
    L = math.hypot(dx, dz)
    nx, nz = -dz / L, dx / L
    A2 = (A[0] + dx * inset - nx * 0.05, A[1] + dz * inset - nz * 0.05)
    B2 = (B[0] - dx * inset - nx * 0.05, B[1] - dz * inset - nz * 0.05)
    poly = [A2, B2, (B2[0] + nx * t, B2[1] + nz * t), (A2[0] + nx * t, A2[1] + nz * t)]
    part.prism(poly, 'Y', y0, y1)
    part.prism([(-x, z) for x, z in poly], 'Y', y0, y1)

p = Part("Ext_ArmorPlates_Upper", C_EXT)
for ya, yb in ((-47, -30), (11, 26), (28, 43), (45, 60), (62, 69)):
    edge_plate(p, MID[0], MID[1], ya, yb, 0.35, 0.1)
p.finish()
p = Part("Ext_ArmorPlates_Shoulder", C_EXT)
for ya, yb in ((-48, -24), (-21, 9), (12, 40), (43, 69)):
    edge_plate(p, MID[1], MID[2], ya, yb, 0.3, 0.08)
p.finish()
p = Part("Ext_ArmorPlates_Side", C_EXT)
for ya, yb in ((-48, -34), (-31, -4), (-1, 20), (23, 47), (50, 62)):
    edge_plate(p, MID[2], MID[3], ya, yb, 0.4, 0.1)
p.finish()
p = Part("Ext_ArmorPlates_Lower", C_EXT)
for ya, yb in ((-48, -22), (6, 36), (39, 69)):
    edge_plate(p, MID[3], MID[4], ya, yb, 0.3, 0.1)
for ya, yb in ((-46, -24), (8, 68)):
    edge_plate(p, MID[4], MID[5], ya, yb, 0.3, 0.12)
p.finish()

p = Part("Ext_DorsalSpine", C_EXT)
p.prism([(-6.2, 9.55), (6.2, 9.55), (5.5, 10.0), (-5.5, 10.0)], 'Y', 11, 70)
p.prism([(-6.2, 9.55), (6.2, 9.55), (5.5, 10.0), (-5.5, 10.0)], 'Y', -46, -28)
p.loft([[(-5.5, 70, 9.55), (5.5, 70, 9.55), (5.5, 70, 10.0), (-5.5, 70, 10.0)],
        [(-3.5, 76, 9.0), (3.5, 76, 9.0), (3.5, 76, 9.2), (-3.5, 76, 9.2)]])
p.finish()
for k in range(8):
    for s, sd in ((-1, "L"), (1, "R")):
        q = Part(f"Ext_MissileHatch_{sd}{k + 1}", C_EXT)
        q.cyl(s * 3.3, 17.22 + k * 5.3, 1.6, 10.0, 10.2, 8)
        q.finish()

p = Part("Ext_AftDeckBlock", C_EXT)
p.loft([[(-5.5, -60, 8.4), (5.5, -60, 8.4), (4.2, -60, 10.3), (-4.2, -60, 10.3)],
        [(-5.8, -48, 9.4), (5.8, -48, 9.4), (4.5, -48, 10.6), (-4.5, -48, 10.6)],
        [(-5.0, -46, 9.4), (5.0, -46, 9.4), (4.5, -46, 9.7), (-4.5, -46, 9.7)]])
p.finish()

# --- Sail (bridge tower)
def plan(w, ya, yf, z, nose=4.0):
    return [(-w, ya + 3, z), (-0.5 * w, ya, z), (0.5 * w, ya, z), (w, ya + 3, z),
            (w, yf - nose, z), (0.45 * w, yf, z), (-0.45 * w, yf, z), (-w, yf - nose, z)]
p = Part("Ext_Sail", C_EXT)
p.loft([plan(4.3, -27.0, 8.0, 9.5), plan(3.7, -26.5, 7.2, 13.8), plan(3.35, -26.0, 6.6, 17.6), plan(2.5, -25.0, 5.2, 18.3)])
p.finish()
p = Part("Ext_SailCollar", C_EXT)
p.loft([plan(5.6, -30.0, 11.0, 9.5), plan(5.0, -29.0, 10.0, 10.5), plan(4.4, -28.0, 9.0, 10.9)])
p.finish()
p = Part("Ext_Masts", C_EXT)
for x, y, w, h in ((0, -2, 0.5, 5.5), (0.9, -6, 0.3, 4.0), (-0.9, -9, 0.35, 6.5), (0, -13, 0.6, 3.5), (0.6, -18, 0.2, 5.0)):
    p.box((x - w / 2, y - w / 2, 18.2), (x + w / 2, y + w / 2, 18.3 + h))
p.box((-1.2, -13.6, 21.8), (1.2, -12.4, 22.3))
p.finish()

# --- Ventral gondola (lower bridge)
p = Part("Ext_LowerBridgeGondola", C_EXT)
p.loft([plan(3.5, -21.0, 3.7, -8.5, 2.0), plan(3.3, -20.6, 3.5, -10.4, 2.0), plan(2.7, -20.0, 3.2, -11.5, 2.0)])
p.finish()

# --- Engines: four boxy nacelles with nozzles
def oct_ring(cx, cz, r, y):
    off = math.pi / 8
    return [(cx + r * math.cos(off + i * math.pi / 4), y, cz + r * math.sin(off + i * math.pi / 4)) for i in range(8)]
for i, (cx, cz) in enumerate(((-6.25, 5.07), (-6.25, -2.08), (6.25, 5.07), (6.25, -2.08))):
    p = Part(f"Ext_Engine{i + 1}", C_EXT)
    p.loft([oct_ring(cx, cz, 1.2, -45), oct_ring(cx, cz, 2.35, -49), oct_ring(cx, cz, 2.35, -78),
            oct_ring(cx, cz, 2.6, -79), oct_ring(cx, cz, 2.6, -85), oct_ring(cx, cz, 2.2, -86.5)])
    p.finish()
    p = Part(f"Ext_Engine{i + 1}_Nozzle", C_EXT)
    outer = [oct_ring(cx, cz, 2.0, -86.5), oct_ring(cx, cz, 2.15, -89.5)]
    inner = [oct_ring(cx, cz, 1.7, -89.5), oct_ring(cx, cz, 1.3, -86.6)]
    p.loft(outer + inner, caps=False)
    p.cyl(cx, cz, 1.3, -86.9, -86.6, 8, 'Y')
    p.finish()

# --- Fins and planes
p = Part("Ext_DorsalFin", C_EXT)
p.fin((0, -83, 5.5), (0, -64, 8.6), (0, -82, 15.5), (0, -73, 15.5), (0.9, 0, 0))
p.finish()
p = Part("Ext_VentralFin", C_EXT)
p.fin((0, -82, -4.5), (0, -66, -7.8), (0, -81, -12.0), (0, -73, -12.0), (0.9, 0, 0))
p.finish()
for s, sd in ((-1, "L"), (1, "R")):
    p = Part(f"Ext_SternPlane_{sd}", C_EXT)
    p.fin((s * 7.0, -83, 0.5), (s * 8.5, -70, 0.5), (s * 15.5, -82, 0.5), (s * 15.5, -75.5, 0.5), (0, 0, 0.7))
    p.finish()
    p = Part(f"Ext_Winglet_Upper_{sd}", C_EXT)
    p.fin((s * 11.2, -44, 5.5), (s * 11.2, -30, 5.5), (s * 18.0, -43, 8.6), (s * 18.0, -36, 8.6), (0, 0, 0.6))
    p.finish()
    p = Part(f"Ext_Winglet_Lower_{sd}", C_EXT)
    p.fin((s * 10.8, -34, -4.2), (s * 10.8, -21, -4.2), (s * 16.5, -33, -7.2), (s * 16.5, -27, -7.2), (0, 0, 0.6))
    p.finish()
    p = Part(f"Ext_BowPlane_{sd}", C_EXT)
    p.fin((s * 11.6, 49.5, 1.5), (s * 11.6, 56.5, 1.5), (s * 17.0, 50.5, 1.5), (s * 17.0, 54.5, 1.5), (0, 0, 0.6))
    p.finish()
    p = Part(f"Ext_ThrusterPod_{sd}", C_EXT)
    p.prism([(s * 11.6, 0.3), (s * 12.8, 0.3), (s * 13.3, 0.9), (s * 13.3, 2.1), (s * 12.8, 2.7), (s * 11.6, 2.7)], 'Y', 63.6, 66.7)
    xa, xb = sorted((s * 13.3, s * 13.6))
    p.box((xa, 64.4, 1.0), (xb, 65.9, 2.0))
    p.finish()

# --- Nose: observation canopy and chin block
p = Part("Ext_NoseBlocks", C_EXT)
for s in (-1, 1):
    xa, xb = sorted((s * 4.2, s * 6.3))
    p.loft([[(xa, 80, -3.5), (xb, 80, -3.5), (xb, 80, 4.2), (xa, 80, 4.2)],
            [(xa, 87.2, -2.6), (xb - s * 0.9, 87.2, -2.6), (xb - s * 0.9, 87.2, 3.3), (xa, 87.2, 3.3)]])
p.loft([[(-3.4, 80, -5.2), (3.4, 80, -5.2), (3.4, 80, -1.2), (-3.4, 80, -1.2)],
        [(-2.6, 88.0, -3.8), (2.6, 88.0, -3.8), (2.6, 88.0, -1.4), (-2.6, 88.0, -1.4)]])
p.finish()

# =====================================================================
#  Windows: glass, frame tunnel, and a real hole through the shell
# =====================================================================
glass = bpy.data.materials.get("Glass") or bpy.data.materials.new("Glass")
glass.use_nodes = True
bsdf = glass.node_tree.nodes.get("Principled BSDF")
bsdf.inputs["Base Color"].default_value = (0.55, 0.8, 0.95, 1.0)
bsdf.inputs["Alpha"].default_value = 0.2
bsdf.inputs["Roughness"].default_value = 0.05
glass.diffuse_color = (0.55, 0.8, 0.95, 0.3)
for attr, val in (("surface_render_method", "BLENDED"), ("blend_method", "BLEND")):
    try:
        setattr(glass, attr, val)
    except Exception:
        pass

cutters = {}
for wd in WINDOWS:
    n, fixed, s, a, w, z0, z1 = (wd[k] for k in ("n", "fixed", "s", "a", "w", "z0", "z1"))
    def P3(a0, a1, d0, d1, za, zb):
        return ((d0, a0, za), (d1, a1, zb)) if n == 'X' else ((a0, d0, za), (a1, d1, zb))
    d0, d1, t = fixed - s * T, fixed + s * wd["out_len"], 0.08
    F = Part(f"Window_{wd['name']}_Frame", C["Windows"])
    F.box(*P3(a - w / 2 - t, a + w / 2 + t, d0, d1, z1, z1 + t))
    F.box(*P3(a - w / 2 - t, a + w / 2 + t, d0, d1, z0 - t, z0))
    F.box(*P3(a - w / 2 - t, a - w / 2, d0, d1, z0, z1))
    F.box(*P3(a + w / 2, a + w / 2 + t, d0, d1, z0, z1))
    F.finish()
    g = fixed + s * wd["glass_off"]
    G = Part(f"Window_{wd['name']}_Glass", C["Windows"])
    G.box(*P3(a - w / 2, a + w / 2, g - 0.025, g + 0.025, z0, z1))
    G.finish().data.materials.append(glass)
    cutters.setdefault(wd["shell"], []).append(P3(a - w / 2, a + w / 2, fixed + s * 0.3, fixed + s * (wd["out_len"] + 2.0), z0, z1))

for shell, boxes in cutters.items():
    obj = bpy.data.objects[shell]
    cp = Part("_window_cutter", C_EXT)
    for a, b in boxes:
        cp.box(a, b)
    cut = cp.finish()
    m = obj.modifiers.new("cut", 'BOOLEAN')
    m.operation, m.object, m.solver = 'DIFFERENCE', cut, 'EXACT'
    bpy.context.view_layer.update()
    dg = bpy.context.evaluated_depsgraph_get()
    new = bpy.data.meshes.new_from_object(obj.evaluated_get(dg))
    obj.modifiers.remove(m)
    old = obj.data
    obj.data = new
    bpy.data.meshes.remove(old)
    new.name = shell
    cme = cut.data
    bpy.data.objects.remove(cut, do_unlink=True)
    bpy.data.meshes.remove(cme)
    # the boolean leaves tunnel walls where the cutter was: drop them, keep only the hole
    bm = bmesh.new()
    bm.from_mesh(new)
    eps = 1e-3
    norm = [(tuple(min(a[i], b[i]) for i in range(3)), tuple(max(a[i], b[i]) for i in range(3))) for a, b in boxes]
    def on_cutter(c):
        for lo, hi in norm:
            if all(lo[i] - eps <= c[i] <= hi[i] + eps for i in range(3)) and \
               any(abs(c[i] - lo[i]) < eps or abs(c[i] - hi[i]) < eps for i in range(3)):
                return True
        return False
    dead = [f for f in bm.faces if on_cutter(f.calc_center_median())]
    bmesh.ops.delete(bm, geom=dead, context='FACES')
    bm.to_mesh(new)
    bm.free()

result = {"windows": len(WINDOWS), "exterior_objects": len(C_EXT.objects),
          "interior_objects": sum(len(c.objects) for c in C.values()),
          "doors": len(DOORS)}

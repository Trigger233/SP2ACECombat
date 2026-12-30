"""Build the compact AC5 M27a tunnel-arena pack.

Keeps the complete tunnel and a city-core accent, shaping the source terrain
down to sea level along a hand-designed island outline. The runtime replaces
the source land atlases with one continuous procedural ground material.
"""
import io
import math
import json
import re
import struct
import sys
import zipfile
from pathlib import Path

from build_assets import encode_png, parse_mtl, parse_obj, read_tga_rgb

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(Path(__file__).resolve().parent))
import acm_parse
DEFAULT_INPUT = ROOT.parent / "ac5-map-build" / "out" / "ac5_m27a.zip"
DEFAULT_OUTPUT = ROOT / "assets" / "assets.pack"
EXTRAS_ROOT = ROOT / "assets" / "extras"
GATE_ROOT = ROOT / "assets" / "extras_gate"
HD_ROOT = ROOT / "assets" / "hd"


def load_glb(path):
    """Read the JSON and BIN chunks of a binary glTF (.glb)."""
    with open(str(path), "rb") as f:
        magic, version, length = struct.unpack("<4sII", f.read(12))
        if magic != b"glTF":
            raise ValueError("not a GLB file: " + str(path))
        doc = {}
        while f.tell() < length:
            clen, ctype = struct.unpack("<II", f.read(8))
            chunk = f.read(clen)
            if ctype == 0x4E4F534A:
                doc["json"] = json.loads(chunk.decode("utf-8"))
            elif ctype == 0x004E4942:
                doc["bin"] = chunk
    return doc["json"], doc.get("bin", b"")


def glb_accessor(j, b, index):
    """Decode a (non-sparse, non-normalized) glTF accessor into tuples."""
    acc = j["accessors"][index]
    bv = j["bufferViews"][acc["bufferView"]]
    comp = {5120: "b", 5121: "B", 5122: "h", 5123: "H", 5125: "I", 5126: "f"}[acc["componentType"]]
    ncomp = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4}[acc["type"]]
    fmt = "<" + comp * ncomp
    size = struct.calcsize(fmt)
    stride = bv.get("byteStride", size)
    off = bv.get("byteOffset", 0) + acc.get("byteOffset", 0)
    out = []
    for i in range(acc.get("count", 0)):
        vals = struct.unpack_from(fmt, b, off + i * stride)
        out.append(vals[0] if ncomp == 1 else vals)
    return out


def f22a_bake_light(body_normals, body_uvs, body_indices,
                    gear_normals, gear_uvs, gear_indices, size=1024):
    """Bake a soft body-space light into UV space for the AC7 F-22A.

    The tunnel interior is effectively unlit for URP/Lit objects (the AC7
    diffuse turned almost black there), so the light is baked into the D
    textures instead. Normals are already rotated into our frame
    (X span, Y up, Z forward); UVs are glTF top-left (same layout as the D
    PNG). Returns (8-bit L PIL image, fraction of covered texels)."""
    import numpy as np
    from PIL import Image, ImageFilter
    shade = np.ones((size, size), dtype=np.float32)
    cover = np.zeros((size, size), dtype=bool)
    light = np.array([-0.22, 0.85, 0.45], dtype=np.float32)
    light /= np.linalg.norm(light)
    fill = np.array([0.25, -0.65, 0.40], dtype=np.float32)
    fill /= np.linalg.norm(fill)

    def raster(normals, uvs, indices):
        n = np.array(normals, dtype=np.float32)
        t = np.array(uvs, dtype=np.float32) * size
        for k in range(0, len(indices), 3):
            a, b, c = indices[k], indices[k + 1], indices[k + 2]
            x0, y0 = t[a]; x1, y1 = t[b]; x2, y2 = t[c]
            den = (y1 - y2) * (x0 - x2) + (x2 - x1) * (y0 - y2)
            if abs(den) < 1e-9:
                continue
            minx = max(0, int(math.floor(min(x0, x1, x2))))
            maxx = min(size - 1, int(math.ceil(max(x0, x1, x2))))
            miny = max(0, int(math.floor(min(y0, y1, y2))))
            maxy = min(size - 1, int(math.ceil(max(y0, y1, y2))))
            if maxx < minx or maxy < miny:
                continue
            xs = np.arange(minx, maxx + 1, dtype=np.float32) + 0.5
            ys = np.arange(miny, maxy + 1, dtype=np.float32) + 0.5
            gx, gy = np.meshgrid(xs, ys)
            w0 = ((y1 - y2) * (gx - x2) + (x2 - x1) * (gy - y2)) / den
            w1 = ((y2 - y0) * (gx - x2) + (x0 - x2) * (gy - y2)) / den
            w2 = 1.0 - w0 - w1
            mask = (w0 >= -0.0005) & (w1 >= -0.0005) & (w2 >= -0.0005)
            if not mask.any():
                continue
            nv = (n[a][None, None, :] * w0[..., None]
                  + n[b][None, None, :] * w1[..., None]
                  + n[c][None, None, :] * w2[..., None])
            nv /= (np.linalg.norm(nv, axis=2, keepdims=True) + 1e-6)
            nd = np.clip((nv * light).sum(axis=2), 0.0, 1.0)
            fd = np.clip((nv * fill).sum(axis=2), 0.0, 1.0)
            s = 0.47 + 0.50 * nd + 0.10 * fd
            sub = shade[miny:maxy + 1, minx:maxx + 1]
            sub[mask] = s[mask]
            cover[miny:maxy + 1, minx:maxx + 1] |= mask

    raster(body_normals, body_uvs, body_indices)
    raster(gear_normals, gear_uvs, gear_indices)
    img = Image.fromarray(np.clip(shade * 255.0, 0, 255).astype(np.uint8), "L")
    return img.filter(ImageFilter.GaussianBlur(1.2)), float(cover.mean())

MAGIC = b"AC5FTN01"
CHUNK_Z = 8192.0
TERRAIN_SIDE = 513
TERRAIN_X = range(4, 9)
TERRAIN_Z = range(1, 13)

# Object selection: the tunnel corridor (x around -8785) and the dense city
# core just north of the tunnel. The rest of the 131 km-source plateau is gone.
TUNNEL_X_MIN = -10500.0
TUNNEL_X_MAX = -7300.0
TUNNEL_Z_MIN = -53000.0
TUNNEL_Z_BELOW = 23500.0
CITY_Z_MIN = 23500.0
CITY_Z_MAX = 33000.0
# 2026-12-30: raised from 30.0 to 50.0. The city has 9 valid structures whose
# base sits on top of already-included high-rise buildings (glass curtain-wall
# panels y 1168.7..1340.6 and roof/platform slabs y 1158.7..1168.7), i.e.
# 38.7..48.7 m above the terrain. The old 30 m limit wrongly dropped them
# (builder printed floating=9). The next largest base-terrain difference among
# all city/tunnel objects is 27.0 m, so 50.0 adds exactly those 9 pieces.
FLOATING_BASE_LIMIT = 50.0

# Island outline: a long capsule around the tunnel ridge, widened by an ellipse
# under the northern city. Outside the core, heights fall to sea level over a
# 2500-local (about 1 km at scale 0.4) coastal belt.
RIDGE_X = -8785.0
RIDGE_Z_MIN = -51320.0
RIDGE_Z_MAX = 23000.0
RIDGE_RADIUS = 2800.0
CITY_CX = -11500.0
CITY_CZ = 27000.0
CITY_RX = 11000.0
CITY_RZ = 8000.0
COAST_WIDTH = 2500.0
# Broad lobes turn the long tunnel ridge into an irregular island instead of a
# straight-sided capsule. They only add terrain where nothing is placed.
EXTRA_LOBES = (
    (-8785.0, -49500.0, 6000.0, 4500.0),
    (-7800.0, -36000.0, 5200.0, 8000.0),
    (-9800.0, -12000.0, 5000.0, 9000.0),
    (-7800.0, 8000.0, 5200.0, 9000.0),
)

# Original m27a tunnel door leaves. mode 0 = normally open, closes when the
# player approaches; mode 1 = normally closed, opens when approached.
# 2026-12-30: the four leaves in single-lane sections (504, 385, 360, 311;
# 504/311 are the south/north end gates) are now mode 1 (open on approach);
# the six remaining mode-0 leaves are the dual-lane high-low bar gates. Values are the
# tunnel centerline X where the leaf closes; panels are currently parked off to
# one side and slide laterally into the center. The four portal/standalone
# panels (460/443/478/401) have no adjacent high-low bar.
DOOR_SPECS = {
    "object504.obj": (1, -8785.1),
    "object505.obj": (0, -8621.3),
    "object476.obj": (0, -8621.3),
    "object477.obj": (0, -8785.1),
    "object392.obj": (0, -8786.9),
    "object385.obj": (1, -8623.1),
    "object360.obj": (1, -8785.1),
    "object354.obj": (0, -8621.3),
    "object317.obj": (0, -8621.3),
    "object311.obj": (1, -8785.1),
    "object478.obj": (1, -8785.1),
    "object401.obj": (1, -8785.1),
    "object460.obj": (1, -8595.5),
    "object443.obj": (1, -8595.5),
}
# Normal behavior: the 6 remaining dual-lane high-low-bar leaves (mode 0) stay
# open and close on approach; the 8 mode-1 leaves (4 portal/standalone + the
# 4 single-lane leaves 504/385/360/311) stay closed and open on approach.
# Set True only for the all-closed visibility test.
ALL_DOORS_START_CLOSED = False

# Ten AC5 AA-gun vehicles (m14a pkg09, already at 0.25 world scale) along the
# tunnel. X hugs the left wall (the model is rotated -90 deg in game, so it
# extends -6.6..+9.4 m in X); Y is the local tunnel floor plus 1.4 m wheel
# clearance; Z is the source tunnel Z. Format: (x, y, z).
AA_GUN_PLACEMENTS = [
    (-8813.7, 790.8, -48000.0),
    (-8656.2, 255.6, -30000.0),
    # Ground units reduced 12 -> 8 (the straight hall keeps one, and one
    # extra gun each at the south end and mid tunnel).
    (-8843.2, 825.2, 12000.0),
    # One AA gun inside each of the five gate halls (H1..H5), on the floor
    # near a side wall so the mirrored lane holes stay clear.
    (-8545.0, 790.8, -46720.0),   # H1 (floor 789.4)
    (-8865.0, 612.4, -39220.0),   # H2 (floor 611.0)
    (-8545.0, 629.0, 1740.0),     # H3 (floor 627.6)
    (-8865.0, 825.2, 13040.0),    # H4 (floor 823.8)
    (-8545.0, 973.3, 18180.0),    # H5 (floor 971.9)
]

# Second (mirrored) lane through the same tunnel. Every simple tube segment
# (128/155/157 m wide, >=300 m long) gets a reflected copy about the vertical
# plane x = MIRROR_LANE_X0, so the "unused" hole of each gate hall wall becomes
# a real parallel passage. Wide gate halls and junction blocks are shared.
# -8704.2 is the mid-plane: originals are 2 m off the exact hole centres, small
# enough to stay inside the 128 m doorways.
# Exact hole-to-hole shift for the 128 m tubes: every pair of gate-wall holes
# is 163.8 m apart (left -8785.1 / right -8621.3, or -8786.9 / -8623.1 at H3).
# Copying a tube with this shift (instead of a fixed-plane reflection) lands the
# mirrored mouth exactly in the opposite octagonal hole -- no crescent gap.
MIRROR_LANE_X0 = -8704.2
MIRROR_LANE_DX = 163.8
# The long straight tube is 155 m wide (holes at -8814.8 and -8595.5, 219.3 m
# apart). Its copy is a true reflection about the mid-plane of those two holes.
STRAIGHT_MIRROR_X = -8705.15
# 2026-12-30 (third revision, user: "这么小间隙你让我怎么钻"): keep the
# 20 x 12 m centre pillar every 512 m and add a LONGITUDINAL divider wall at
# the pillar centre line x = STRAIGHT_MIRROR_X, 12 m thick in X and full
# height. Instead of a small hole, the wall now fills ONE ENTIRE 512 m
# interval between two pillars; the NEXT interval is left completely open
# (a 512 m lane-change window); the one after that has a wall again, etc.
# Even cell index = wall, odd cell index = open.
STRAIGHT_WALL_THICKNESS = 12.0      # X thickness of the longitudinal divider
STRAIGHT_PILLAR_HALF_X = 10.0       # existing pillar: 20 m wide in X
STRAIGHT_PILLAR_HALF_Z = 6.0        # existing pillar: 12 m long in Z


def load_height_grid(z):
    hoff = z.read("height_offsets.bin")
    hdata = z.read("heights.bin")
    grid = [[0] * TERRAIN_SIDE for _ in range(TERRAIN_SIDE)]
    for py in range(16):
        for px in range(16):
            p = hoff[py * 16 + px]
            base = p * 1089
            for hy in range(33):
                row = grid[py * 32 + hy]
                for hx in range(33):
                    row[px * 32 + hx] = hdata[base + hx + hy * 33]
    return grid


def terrain_height(grid, x, z):
    fx = (x + 65536.0) / 131072.0 * (TERRAIN_SIDE - 1)
    fz = (z + 65536.0) / 131072.0 * (TERRAIN_SIDE - 1)
    ix = max(0, min(TERRAIN_SIDE - 2, int(fx)))
    iz = max(0, min(TERRAIN_SIDE - 2, int(fz)))
    tx = max(0.0, min(1.0, fx - ix))
    tz = max(0.0, min(1.0, fz - iz))
    a = grid[iz][ix] * (1.0 - tx) + grid[iz][ix + 1] * tx
    b = grid[iz + 1][ix] * (1.0 - tx) + grid[iz + 1][ix + 1] * tx
    return (a * (1.0 - tz) + b * tz) * 20.0


def core_margin(x, z):
    rz = max(RIDGE_Z_MIN, min(RIDGE_Z_MAX, z))
    capsule = RIDGE_RADIUS - math.hypot(x - RIDGE_X, z - rz)
    q = math.hypot((x - CITY_CX) / CITY_RX, (z - CITY_CZ) / CITY_RZ)
    ellipse = (1.0 - q) * min(CITY_RX, CITY_RZ)
    best = max(capsule, ellipse)
    for cx, cz, rx, rz in EXTRA_LOBES:
        q = math.hypot((x - cx) / rx, (z - cz) / rz)
        best = max(best, (1.0 - q) * min(rx, rz))
    return best


def island_mask(x, z):
    d = core_margin(x, z)
    if d <= -COAST_WIDTH:
        return 0.0
    if d >= 0.0:
        return 1.0
    t = (d + COAST_WIDTH) / COAST_WIDTH
    return t * t * (3.0 - 2.0 * t)


def _section_at(shells, zc):
    """Return (xmin, xmax, ymin, ymax) of the tunnel shell at plane z=zc."""
    pts = []
    for z0, z1, tris in shells:
        if zc < z0 - 1.0 or zc > z1 + 1.0:
            continue
        for a, b, c in tris:
            az = a[2] - zc
            bz = b[2] - zc
            cz = c[2] - zc
            if (az > 0 and bz > 0 and cz > 0) or (az < 0 and bz < 0 and cz < 0):
                continue
            for p, q in ((a, b), (b, c), (c, a)):
                pz = p[2] - zc
                qz = q[2] - zc
                if (pz > 0 and qz > 0) or (pz < 0 and qz < 0):
                    continue
                if abs(qz - pz) < 1e-9:
                    continue
                t = pz / (pz - qz)
                if t < -1e-6 or t > 1.0 + 1e-6:
                    continue
                pts.append((p[0] + (q[0] - p[0]) * t, p[1] + (q[1] - p[1]) * t))
    if len(pts) < 4:
        return None
    xs = [p[0] for p in pts]
    ys = [p[1] for p in pts]
    return (min(xs), max(xs), min(ys), max(ys))


def _load_hd_png(name):
    """Optional RealESRGAN-upscaled replacement, assets/hd/<name>.png."""
    path = HD_ROOT / (name + ".png")
    if not path.exists():
        return None
    try:
        from PIL import Image
    except Exception:
        return None
    im = Image.open(path).convert("RGB")
    return im.size[0], im.size[1], im.tobytes()


def build(input_zip, output_pack):
    z = zipfile.ZipFile(str(input_zip))
    names = set(z.namelist())
    xml = z.read("objects.xml").decode("utf-8", "replace")
    objects = []
    for m in re.finditer(
            r'<object x="([-0-9.eE]+)" y="([-0-9.eE]+)" z="([-0-9.eE]+)" file="([^"]+)"',
            xml):
        objects.append((float(m.group(1)), float(m.group(2)), float(m.group(3)), m.group(4)))

    source_grid = load_height_grid(z)
    chunks = {}
    doors = []
    doors_used = 0
    objects_used = 0
    skipped_outside = 0
    skipped_floating = 0
    skipped_asset = 0
    skipped_coplanar = 0
    outside_core = 0
    skipped_gallery = 0
    straight_tex_path = None
    track_nodes = []
    mirror_zones = []
    race_shell_tris = []
    map_tris = []
    for ox, oy, oz, obj_path in objects:
        in_tunnel = (TUNNEL_X_MIN <= ox <= TUNNEL_X_MAX and
                     TUNNEL_Z_MIN <= oz < TUNNEL_Z_BELOW)
        in_city = CITY_Z_MIN <= oz <= CITY_Z_MAX
        if not (in_tunnel or in_city):
            skipped_outside += 1
            continue
        if "transparent" in obj_path or obj_path not in names:
            skipped_asset += 1
            continue
        base = obj_path.rsplit(".", 1)[0]
        mtl_path = base + ".mtl"
        if mtl_path not in names:
            skipped_asset += 1
            continue
        material_tex = parse_mtl(z.read(mtl_path).decode("utf-8", "replace"))
        verts, uvs, faces = parse_obj(z.read(obj_path).decode("utf-8", "replace"))
        if not faces:
            skipped_asset += 1
            continue
        door_spec = DOOR_SPECS.get(Path(obj_path).name)
        if door_spec is not None:
            mode, center_x = door_spec
            xs = [ox + v[0] for v in verts]
            ys = [oy + v[1] for v in verts]
            zs = [oz + v[2] for v in verts]
            panel_center_x = (min(xs) + max(xs)) / 2.0
            trigger = (center_x, (min(ys) + max(ys)) / 2.0, (min(zs) + max(zs)) / 2.0)
            closed_offset_x = center_x - panel_center_x
            # Vertical opening: lift the leaf its full height plus a margin so
            # it clears the doorway top and hides behind the wall above it.
            open_lift_y = (max(ys) - min(ys)) + 3.0
            parts = {}
            for material, corners in faces:
                tex_file = material_tex.get(material)
                if not tex_file:
                    continue
                tex_path = "objects/" + tex_file.replace("\\", "/").split("/")[-1]
                if tex_path not in names:
                    continue
                pts = [verts[c[0]] for c in corners]
                a, b, c2 = pts[0], pts[1], pts[2]
                ab = (b[0] - a[0], b[1] - a[1], b[2] - a[2])
                ac = (c2[0] - a[0], c2[1] - a[1], c2[2] - a[2])
                nx = ab[1] * ac[2] - ab[2] * ac[1]
                ny = ab[2] * ac[0] - ab[0] * ac[2]
                nz = ab[0] * ac[1] - ab[1] * ac[0]
                if nx * nx + ny * ny + nz * nz < 1e-8:
                    continue
                bucket = parts.setdefault(tex_path, {"pos": [], "uv": [], "idx": []})
                base_index = len(bucket["pos"])
                for vi, ti in corners:
                    p = verts[vi]
                    bucket["pos"].append((ox + p[0], oy + p[1], oz + p[2]))
                    bucket["uv"].append(uvs[ti] if ti < len(uvs) else (0.0, 0.0))
                for i in range(1, len(corners) - 1):
                    bucket["idx"].extend((base_index, base_index + i, base_index + i + 1))
            if parts:
                doors_used += 1
                for tex_path, bucket in parts.items():
                    doors.append({
                        "texture_path": tex_path, "mode": mode,
                        "closed_offset_x": closed_offset_x,
                        "open_lift_y": open_lift_y,
                        "trigger_center": trigger, "pos": bucket["pos"],
                        "uv": bucket["uv"], "idx": bucket["idx"],
                    })
                    # Second leaf for the OTHER hole of the same wall (the
                    # "parked" column): it stays put (closed_offset_x = 0, mesh
                    # already at that hole) and uses the opposite logic, so at
                    # every gate one hole closes on approach while the other
                    # opens on approach.
                    # The two outermost wall holes (door504 south end, door311
                    # north end) have no mirror lane behind them; keep their
                    # second leaf permanently shut (lift 0) so the hole is never
                    # exposed.
                    at_outer_end = (abs(trigger[2] + 47112.6) < 2.0 or
                                    abs(trigger[2] - 18952.6) < 2.0 or
                                    abs(trigger[2] - 2568.6) < 2.0 or
                                    abs(trigger[2] - 12791.4) < 2.0)
                    doors.append({
                        "texture_path": tex_path, "mode": 1 - mode,
                        "closed_offset_x": 0.0,
                        "open_lift_y": 0.0 if at_outer_end else open_lift_y,
                        "trigger_center": (center_x - closed_offset_x, trigger[1], trigger[2]),
                        "pos": bucket["pos"],
                        "uv": bucket["uv"], "idx": bucket["idx"],
                    })
            else:
                skipped_asset += 1
            continue
        object_base = oy + min(v[1] for v in verts)
        if object_base - terrain_height(source_grid, ox, oz) > FLOATING_BASE_LIMIT:
            skipped_floating += 1
            continue
        if core_margin(ox, oz) < 0.0:
            outside_core += 1
        chunk_index = int(math.floor((oz + 100000.0) / CHUNK_Z))
        fxs = [ox + v[0] for v in verts]
        fys = [oy + v[1] for v in verts]
        fzs = [oz + v[2] for v in verts]
        # Centerline nodes for the enemy-aircraft track: every shell piece of
        # the original lane (tubes, offsets and S-bends). Halls are bridged
        # between their entry/exit holes with the explicit nodes added below.
        if (in_tunnel and (max(fzs) - min(fzs)) >= 100.0 and
                min(fzs) > -50600.0 and max(fzs) < 23040.0 and
                110.0 <= (max(fxs) - min(fxs)) <= 230.0 and
                (max(fys) - min(fys)) <= 300.0 and
                abs(min(fxs) + 8704.0) > 0.6 and abs(max(fxs) + 8704.0) > 0.6):
            zm = (min(fzs) + max(fzs)) * 0.5
            ymin = min(fys)
            # 0.13.46: floor height of a sloped shell piece. The old code only
            # used vertices within 1 m of the lowest y, so on a ramp piece the
            # node took the low-end height for the whole z-mid; FloorAt then
            # interpolated too low and enemy planes ended up under the floor.
            # Take the lowest vertex at each end of the piece and interpolate.
            zlo = min(fzs); zhi = max(fzs)
            lo_ys = [fys[i] for i in range(len(fys)) if abs(fzs[i] - zlo) < 1.0]
            hi_ys = [fys[i] for i in range(len(fys)) if abs(fzs[i] - zhi) < 1.0]
            ylo = min(lo_ys) if lo_ys else ymin
            yhi = min(hi_ys) if hi_ys else ymin
            if zhi - zlo > 1.0:
                floor_mid = ylo + (yhi - ylo) * (zm - zlo) / (zhi - zlo)
            else:
                floor_mid = ymin
            track_nodes.append((zm, (min(fxs) + max(fxs)) * 0.5, floor_mid))
        # Tunnel shell triangles for the race line: sample the real
        # cross-section centre at arbitrary z instead of cutting corners
        # between the sparse SU-47 track nodes.
        is_race_shell = (in_tunnel and (max(fzs) - min(fzs)) >= 100.0 and
                         min(fzs) > -50700.0 and max(fzs) < 23600.0 and
                         110.0 <= (max(fxs) - min(fxs)) <= 230.0 and
                         (max(fys) - min(fys)) <= 300.0 and
                         abs(min(fxs) + 8704.0) > 0.6 and abs(max(fxs) + 8704.0) > 0.6)
        if is_race_shell:
            rtr = []
            for material, corners in faces:
                if len(corners) < 3:
                    continue
                rpts = [(ox + verts[c[0]][0], oy + verts[c[0]][1], oz + verts[c[0]][2])
                        for c in corners]
                for i in range(1, len(rpts) - 1):
                    rtr.append((rpts[0], rpts[i], rpts[i + 1]))
            if rtr:
                race_shell_tris.append((min(fzs), max(fzs), rtr))
        # Mirror-lane copy: reflect only the actual tunnel SHELL pieces
        # (>=100 m long) about the tunnel mid-plane.
        #  - Skip the wide shared rooms: their two half-objects meet exactly at
        #    x = -8704.0, so mirroring either half would just overlay the other
        #    half (z-fighting flicker) and duplicate the whole room.
        #  - Skip the H3->H4 stretch (z 2560..12800): there the original lane
        #    itself moves from the right hole to the left hole through an
        #    S-curved transition, so a mirrored copy would cross it (the X seen
        #    in the screenshot). That stretch stays single-lane; the unused
        #    mirror-side doors on H3 north / H4 south are locked shut below.
        #  - Doors/beams/small pillars (<100 m) are excluded by the length test.
        #  - The stretches nearest the two portal mouths stay single-lane.
        mirror_lane = False
        if (in_tunnel and
                (max(fzs) - min(fzs)) >= 100.0 and
                max(fzs) > -47104.0 and min(fzs) < 18944.0 and
                abs(min(fxs) + 8704.0) > 0.6 and abs(max(fxs) + 8704.0) > 0.6 and
                not (min(fzs) >= 2560.0 and max(fzs) <= 12800.0)):
            mirror_lane = True
        # Long straight run: the original tube (-8672.8..-8518.1) and its full
        # mirror image (-8890.2..-8735.6) form ONE symmetric double-lane hall.
        # Remove the whole inner half of the tube roof on both sides: the
        # vertical inner wall (-8672.8, y 254.2..321.9) AND the sloped inner
        # roof face (-8672.8,y321.9 -> -8650,y351.7). The mirror copy skips the
        # mirrored faces automatically. Only then can the bridge roof span
        # -8758.4..-8650 at y351.7 with no sky slit at the sloped roof edges.
        is_straight_tube = (in_tunnel and
                            145.0 <= (max(fxs) - min(fxs)) <= 165.0 and
                            abs((min(fxs) + max(fxs)) * 0.5 + 8595.5) < 3.0 and
                            -32256.0 <= oz <= -8192.0)
        mirror_zone_dx = 0.0
        if mirror_lane and not is_straight_tube:
            mirror_zone_dx = (MIRROR_LANE_DX
                              if (min(fxs) + max(fxs)) * 0.5 < MIRROR_LANE_X0
                              else -MIRROR_LANE_DX)
        used = False
        map_piece = bool(in_tunnel and (max(fzs) - min(fzs)) >= 100.0 and
                         min(fzs) > -51300.0 and max(fzs) < 23700.0)
        for material, corners in faces:
            tex_file = material_tex.get(material)
            if not tex_file:
                continue
            tex_path = "objects/" + tex_file.replace("\\", "/").split("/")[-1]
            if tex_path not in names:
                continue
            pts = [verts[c[0]] for c in corners]
            a, b, c2 = pts[0], pts[1], pts[2]
            ab = (b[0] - a[0], b[1] - a[1], b[2] - a[2])
            ac = (c2[0] - a[0], c2[1] - a[1], c2[2] - a[2])
            nx = ab[1] * ac[2] - ab[2] * ac[1]
            ny = ab[2] * ac[0] - ab[0] * ac[2]
            nz = ab[0] * ac[1] - ab[1] * ac[0]
            if nx * nx + ny * ny + nz * nz < 1e-8:
                continue
            # The south portal shell (object327) has 5 large faces that lie
            # exactly on the source heightfield surface; rendering both the
            # dark shell and the green terrain at the same depth z-fights.
            # Drop those coplanar faces; the terrain covers them.
            if is_straight_tube and all(ox + p[0] <= -8650.0 + 1.2 for p in pts):
                skipped_gallery += 1
                continue
            if max(fys) <= 1400.0:
                coplanar = True
                coplanar_tol = 14.0 if (oz >= 23040.0 or oz <= -50688.0) else 6.0
                for p in pts:
                    if abs((oy + p[1]) - terrain_height(source_grid, ox + p[0], oz + p[2])) > coplanar_tol:
                        coplanar = False
                        break
                if coplanar:
                    skipped_coplanar += 1
                    continue
            if is_straight_tube and straight_tex_path is None:
                straight_tex_path = tex_path
            key = (chunk_index, tex_path)
            bucket = chunks.setdefault(
                key, {"pos": [], "uv": [], "idx": [], "zmin": 1e99, "zmax": -1e99})
            base_index = len(bucket["pos"])
            for vi, ti in corners:
                p = verts[vi]
                bucket["pos"].append((ox + p[0], oy + p[1], oz + p[2]))
                bucket["uv"].append(uvs[ti] if ti < len(uvs) else (0.0, 0.0))
                zz = oz + p[2]
                bucket["zmin"] = min(bucket["zmin"], zz)
                bucket["zmax"] = max(bucket["zmax"], zz)
            for i in range(1, len(corners) - 1):
                bucket["idx"].extend((base_index, base_index + i, base_index + i + 1))
            if mirror_lane:
                mbase = len(bucket["pos"])
                copy_dx = MIRROR_LANE_DX if (min(fxs) + max(fxs)) * 0.5 < MIRROR_LANE_X0 else -MIRROR_LANE_DX
                for vi, ti in corners:
                    p = verts[vi]
                    wx = ox + p[0]
                    mx = (2.0 * STRAIGHT_MIRROR_X - wx) if is_straight_tube else (wx + copy_dx)
                    bucket["pos"].append((mx, oy + p[1], oz + p[2]))
                    bucket["uv"].append(uvs[ti] if ti < len(uvs) else (0.0, 0.0))
                for i in range(1, len(corners) - 1):
                    bucket["idx"].extend((mbase, mbase + i, mbase + i + 1))
            if map_piece:
                wp = [(ox + verts[c[0]][0], oz + verts[c[0]][2]) for c in corners]
                for i in range(1, len(corners) - 1):
                    map_tris.append((wp[0], wp[i], wp[i + 1]))
                if mirror_lane:
                    copy_dx_m = MIRROR_LANE_DX if (min(fxs) + max(fxs)) * 0.5 < MIRROR_LANE_X0 else -MIRROR_LANE_DX
                    mp = []
                    for ci2, ti2 in corners:
                        wx = ox + verts[ci2][0]
                        wz = oz + verts[ci2][2]
                        mx = (2.0 * STRAIGHT_MIRROR_X - wx) if is_straight_tube else (wx + copy_dx_m)
                        mp.append((mx, wz))
                    for i in range(1, len(mp) - 1):
                        map_tris.append((mp[0], mp[i], mp[i + 1]))
            used = True
        if used:
            objects_used += 1
            if mirror_lane:
                mirror_zones.append((min(fzs), max(fzs),
                                     1.0 if is_straight_tube else 0.0, mirror_zone_dx))
        else:
            skipped_asset += 1

    # --- Enemy aircraft track: whole-tunnel centerline of the ORIGINAL lane.
    # Shell middles come from the loop above; the wide halls are bridged between
    # their entry/exit hole centres (stage heights = hall floor). The runtime
    # offset-copies this line into a two-way loop (+/- 22 m) with small U-turns.
    hall_walls = [
        (-47104.0, -8785.1, 789.4), (-46080.0, -8621.3, 789.4),
        (-39424.0, -8621.3, 611.0), (-38400.0, -8785.1, 611.0),
        (-33792.0, -8785.1, 254.2), (-32256.0, -8595.5, 254.2),
        (-8192.0, -8595.5, 254.2), (-6656.0, -8785.1, 254.2),
        (1536.0, -8786.9, 627.6), (2560.0, -8623.1, 627.6),
        (12800.0, -8785.1, 823.8), (13824.0, -8621.3, 823.8),
        (17920.0, -8621.3, 971.9), (18944.0, -8785.1, 971.9),
    ]
    centers = list(track_nodes)
    for zz, xx, ff in hall_walls:
        if not any(abs(t[0] - zz) < 30.0 and abs(t[1] - xx) < 1.5 for t in centers):
            centers.append((zz, xx, ff))
    centers.append((-50400.0, -8785.1, 1103.3))
    centers.append((23000.0, -8785.1, 1120.0))
    centers.sort()
    dedup = []
    for t in centers:
        if dedup and abs(t[0] - dedup[-1][0]) < 40.0 and abs(t[1] - dedup[-1][1]) < 1.5:
            continue
        dedup.append(t)
    track_src = ROOT / "src" / "Ac5EnemyTrackData.cs"
    tlines = [
        "namespace SP2AC5Tunnel",
        "{",
        "    // Generated by tools/build_arena_assets.py from the tunnel shell objects.",
        "    // { z, laneCenterX, floorY }, arena-local, south -> north.",
        "    internal static class Ac5EnemyTrackData",
        "    {",
        "        internal static readonly float[][] Nodes = new float[][]",
        "        {",
    ]
    for t in dedup:
        tlines.append("            new float[] { %.1ff, %.1ff, %.1ff }," % t)
    tlines += ["        };", "    }", "}", ""]
    track_src.write_text("\n".join(tlines), encoding="utf-8")
    print("enemy track nodes=%d written to %s" % (len(dedup), track_src.name))

    mirror_src = ROOT / "src" / "Ac5MirrorLaneData.cs"
    mlines = [
        "namespace SP2AC5Tunnel",
        "{",
        "    // Generated by tools/build_arena_assets.py from the mirrored tunnel shells.",
        "    // { zMin, zMax, straightAxis, copyDx }: straightAxis=1 reflects about",
        "    // STRAIGHT_MIRROR_X, otherwise the mirror lane centre is x + copyDx.",
        "    internal static class Ac5MirrorLaneData",
        "    {",
        "        internal static readonly float[][] Zones = new float[][]",
        "        {",
    ]
    for z0, z1, axis, dx in sorted(mirror_zones):
        mlines.append("            new float[] { %.1ff, %.1ff, %.1ff, %.1ff }," % (z0, z1, axis, dx))
    mlines += ["        };", "    }", "}", ""]
    mirror_src.write_text("\n".join(mlines), encoding="utf-8")
    print("mirror zones=%d written to %s" % (len(mirror_zones), mirror_src.name))

    # --- Race station line: real tunnel cross-section centres sampled from
    # city (north, +z) to the south portal (-z). Mirrored lanes come from the
    # exact mirror zones; wide shared rooms are skipped.
    race_gate_height = 50.0
    z_hi, z_lo = 23000.0, -50400.0
    step = 20.0
    samples = []
    zz = z_hi
    while zz >= z_lo - 1e-6:
        sec = _section_at(race_shell_tris, zz)
        if sec is None:
            samples.append([zz, None, None])
        else:
            samples.append([zz, (sec[0] + sec[1]) * 0.5, sec[2]])
        zz -= step
    idx = 0
    while idx < len(samples):
        if samples[idx][1] is not None:
            idx += 1
            continue
        j = idx
        while j < len(samples) and samples[j][1] is None:
            j += 1
        prev = samples[idx - 1] if idx > 0 and samples[idx - 1][1] is not None else None
        nxt = samples[j] if j < len(samples) else None
        for kk in range(idx, j):
            if prev is not None and nxt is not None:
                t = (kk - (idx - 1)) / float(j - (idx - 1))
                samples[kk][1] = prev[1] + (nxt[1] - prev[1]) * t
                samples[kk][2] = prev[2] + (nxt[2] - prev[2]) * t
            elif prev is not None:
                samples[kk][1] = prev[1]
                samples[kk][2] = prev[2]
            elif nxt is not None:
                samples[kk][1] = nxt[1]
                samples[kk][2] = nxt[2]
        idx = j

    rpts = [(s[1], s[2] + race_gate_height, s[0]) for s in samples if s[1] is not None]
    rcum = [0.0]
    for i in range(1, len(rpts)):
        rcum.append(rcum[-1] + math.dist(rpts[i - 1], rpts[i]))
    race_total = rcum[-1]

    def race_pos(d):
        d = max(0.0, min(race_total, d))
        lo, hi = 0, len(rcum) - 1
        while lo < hi - 1:
            mid = (lo + hi) // 2
            if rcum[mid] <= d:
                lo = mid
            else:
                hi = mid
        seg = rcum[lo + 1] - rcum[lo]
        t = (d - rcum[lo]) / seg if seg > 1e-9 else 0.0
        a, b = rpts[lo], rpts[lo + 1]
        return (a[0] + (b[0] - a[0]) * t,
                a[1] + (b[1] - a[1]) * t,
                a[2] + (b[2] - a[2]) * t)

    def race_dir(d):
        a = race_pos(max(0.0, d - 25.0))
        b = race_pos(min(race_total, d + 25.0))
        vx, vy, vz = b[0] - a[0], b[1] - a[1], b[2] - a[2]
        length = math.sqrt(vx * vx + vy * vy + vz * vz) or 1.0
        return (vx / length, vy / length, vz / length)

    race_skip = [(-47104.0, -46080.0), (-39424.0, -38400.0), (1536.0, 2560.0),
                 (12800.0, 13824.0), (17920.0, 18944.0),
                 (-33792.0, -32256.0), (-8192.0, -6656.0)]
    race_bounds = [-46080.0, -39424.0, -38400.0, -33792.0, -32256.0,
                   -8192.0, -6656.0, 1536.0, 13824.0, 17920.0]

    def race_skip_z(zc):
        for h0, h1 in race_skip:
            if h0 - 100.0 < zc < h1 + 100.0:
                return True
        for b in race_bounds:
            if abs(zc - b) < 100.0:
                return True
        return False

    guess = max(2, int(round(race_total / 1000.0)) + 1)
    race_stations = []
    for ci in range(guess):
        d = race_total * ci / float(guess - 1)
        sx, sy, sz = race_pos(d)
        if race_skip_z(sz):
            continue
        zone = None
        for z0, z1, axis, dx in mirror_zones:
            if z0 <= sz <= z1:
                zone = (axis, dx)
                break
        mx = float("nan")
        if zone is not None:
            axis, dx = zone
            mx = (2.0 * STRAIGHT_MIRROR_X - sx) if axis > 0.5 else (sx + dx)
        tang = race_dir(d)
        if len(race_stations) == 0 and d < 1e-6:
            rx, ry, rz = -8785.1, 1320.0, 26000.0
            rdir = (0.0, 0.0, -1.0)
        else:
            rd = max(0.0, d - 450.0)
            rx, ry, rz = race_pos(rd)
            rdir = race_dir(rd)
        race_stations.append([sx, sy, sz, mx, tang[0], tang[1], tang[2],
                              rx, ry, rz, rdir[0], rdir[1], rdir[2]])

    rs = ROOT / "src" / "Ac5RaceStationData.cs"
    rlines = [
        "namespace SP2AC5Tunnel",
        "{",
        "    // Generated by tools/build_arena_assets.py from the real tunnel cross-sections.",
        "    // Race direction: city (north) -> south portal, arena-local.",
        "    // { x, y, z, mirrorX (NaN = single lane), dirX, dirY, dirZ,",
        "    //   restartX, restartY, restartZ, restartDirX, restartDirY, restartDirZ }",
        "    internal static class Ac5RaceStationData",
        "    {",
        "        internal static readonly float[][] Stations = new float[][]",
        "        {",
    ]
    for row in race_stations:
        vals = [("float.NaN" if v != v else "%.1ff" % v) for v in row]
        rlines.append("            new float[] { %s }," % ", ".join(vals))
    rlines += ["        };", "    }", "}", ""]
    rs.write_text("\n".join(rlines), encoding="utf-8")
    print("race stations=%d total=%.0fm dual=%d written to %s" %
          (len(race_stations), race_total,
           sum(1 for r in race_stations if r[3] == r[3]), rs.name))

    # --- Detailed tunnel minimap data -------------------------------------
    # Rasterise the actual final tunnel shell footprint (original + mirror
    # lanes + wide halls, doors/props/city excluded) to a tall plan-view PNG,
    # and export the dense 20 m race centerline for the runtime turn hint.
    if map_tris:
        from PIL import Image, ImageDraw, ImageFilter, ImageChops
        # X viewport follows the real lane centerline (+/- 420 m) so the wide
        # north/south portal wings do not squash the corridor into a thin
        # sliver; they are simply clipped at the map edge.
        cl_x = [s[1] for s in samples if s[1] is not None]
        map_min_x = min(cl_x) - 420.0
        map_max_x = max(cl_x) + 420.0
        map_min_z = min(p[1] for tri in map_tris for p in tri)
        map_max_z = max(p[1] for tri in map_tris for p in tri)
        map_min_z -= 8.0
        map_max_z += 8.0

        # 0.13.46: keep the real floor height of each sample too. The enemy
        # track uses it directly (the old sparse-node FloorAt under-estimated
        # sloped floors and let planes dive through the tunnel floor).
        cl = sorted((s[0], s[1], s[2]) for s in samples if s[1] is not None)
        map_w, map_h = 256, 8192
        mask = Image.new("L", (map_w, map_h), 0)
        draw = ImageDraw.Draw(mask)
        sx = (map_w - 1) / (map_max_x - map_min_x)
        sy = (map_h - 1) / (map_max_z - map_min_z)
        for tri in map_tris:
            poly = []
            for px, pz in tri:
                poly.append(((px - map_min_x) * sx, (map_max_z - pz) * sy))
            draw.polygon(poly, fill=255)
        edge = ImageChops.subtract(mask, mask.filter(ImageFilter.MinFilter(5)))
        img = Image.new("RGBA", (map_w, map_h), (0, 0, 0, 0))
        fill_layer = Image.new("RGBA", (map_w, map_h), (52, 150, 88, 105))
        edge_layer = Image.new("RGBA", (map_w, map_h), (165, 255, 185, 235))
        img.paste(fill_layer, mask=mask)
        img.paste(edge_layer, mask=edge)
        # bright centerline guide on top of the footprint
        guide = ImageDraw.Draw(img)
        guide_pts = [((xx - map_min_x) / (map_max_x - map_min_x) * (map_w - 1),
                      (map_max_z - zz) / (map_max_z - map_min_z) * (map_h - 1))
                     for zz, xx, _fy in cl]
        guide.line(guide_pts, fill=(210, 255, 220, 230), width=2)
        img_path = ROOT / "assets" / "tunnel_minimap.png"
        img.save(img_path, optimize=True)
        print("tunnel minimap: %dx%d png=%d triangles=%d bounds x %.1f..%.1f z %.1f..%.1f"
              % (map_w, map_h, img_path.stat().st_size, len(map_tris),
                 map_min_x, map_max_x, map_min_z, map_max_z))

        map_lines = [
            "namespace SP2AC5Tunnel",
            "{",
            "    // Generated by tools/build_arena_assets.py from the real tunnel geometry.",
            "    // bounds match assets/tunnel_minimap.png (north/+z at the top).",
            "    internal static class Ac5TunnelMapData",
            "    {",
            "        internal const float MinX = %.1ff;" % map_min_x,
            "        internal const float MaxX = %.1ff;" % map_max_x,
            "        internal const float MinZ = %.1ff;" % map_min_z,
            "        internal const float MaxZ = %.1ff;" % map_max_z,
            "        // { z, xCenter, floorY } of the original lane, z ascending (20 m step).",
            "        internal static readonly float[][] Centerline = new float[][]",
            "        {",
        ]
        for zz, xx, fy in cl:
            map_lines.append("            new float[] { %.1ff, %.1ff, %.1ff }," % (zz, xx, fy))
        map_lines += ["        };", "    }", "}", ""]
        map_src = ROOT / "src" / "Ac5TunnelMapData.cs"
        map_src.write_text("\n".join(map_lines), encoding="utf-8")
        print("tunnel centerline samples=%d written to %s" % (len(cl), map_src.name))
    else:
        print("tunnel minimap: no triangles captured")

    # Open gallery joining the straight lane and its mirror lane: floor,
    # ceiling, the original 20 x 12 m centre pillar every 512 m, and a
    # longitudinal divider wall at the pillar centre line. One whole 512 m
    # pillar-to-pillar interval is wall, the next one is left completely open
    # (a full 512 m lane-change window), the next is wall again, etc.
    # (2026-12-30: user rejected the transverse cross-walls, then the small
    # 72 m gaps in the longitudinal wall; now the walls alternate by interval.)
    if straight_tex_path is not None:
        gxL = 2.0 * STRAIGHT_MIRROR_X - (-8672.8)   # -8737.5 floor span (between inner walls)
        gxR = -8672.8
        gxLc = 2.0 * STRAIGHT_MIRROR_X - (-8650.0)  # -8760.3 ceiling span (where both flat roofs start)
        gxRc = -8650.0
        yF = 254.2
        yC = 351.7
        # Longitudinal divider at the pillar centre line (hall centre).
        wall_x0 = STRAIGHT_MIRROR_X - STRAIGHT_WALL_THICKNESS * 0.5
        wall_x1 = STRAIGHT_MIRROR_X + STRAIGHT_WALL_THICKNESS * 0.5
        pillar_x0 = STRAIGHT_MIRROR_X - STRAIGHT_PILLAR_HALF_X
        pillar_x1 = STRAIGHT_MIRROR_X + STRAIGHT_PILLAR_HALF_X
        pillar_count = 0
        wall_pieces = 0
        open_intervals = 0
        gz = -32256.0
        while gz < -8192.0 - 1e-6:
            gze = gz + 512.0
            zc = (gz + gze) * 0.5
            cell_index = int(round((gz - (-32256.0)) / 512.0))
            ci = int(math.floor((zc + 100000.0) / CHUNK_Z))
            gb = chunks.setdefault((ci, straight_tex_path),
                                   {"pos": [], "uv": [], "idx": [], "zmin": 1e99, "zmax": -1e99})

            def gquad_uv(p0, p1, p2, p3, uv0, uv1, uv2, uv3):
                base = len(gb["pos"])
                for (px, py, pz), (u, v) in zip((p0, p1, p2, p3), (uv0, uv1, uv2, uv3)):
                    gb["pos"].append((px, py, pz))
                    gb["uv"].append((u, v))
                    gb["zmin"] = min(gb["zmin"], pz)
                    gb["zmax"] = max(gb["zmax"], pz)
                gb["idx"].extend((base, base + 1, base + 2, base + 1, base + 3, base + 2))

            def gquad(p0, p1, p2, p3):
                gquad_uv(p0, p1, p2, p3,
                         (p0[0] / 96.0, p0[2] / 96.0), (p1[0] / 96.0, p1[2] / 96.0),
                         (p2[0] / 96.0, p2[2] / 96.0), (p3[0] / 96.0, p3[2] / 96.0))

            gquad((gxL, yF, gz), (gxR, yF, gz), (gxL, yF, gze), (gxR, yF, gze))
            gquad((gxLc, yC, gz), (gxRc, yC, gz), (gxLc, yC, gze), (gxRc, yC, gze))

            # --- Original 20 x 12 m centre pillar at the cell start. ---
            pz0 = gz - STRAIGHT_PILLAR_HALF_Z
            pz1 = gz + STRAIGHT_PILLAR_HALF_Z
            for wz in (pz0, pz1):
                gquad_uv((pillar_x0, yF, wz), (pillar_x1, yF, wz),
                         (pillar_x0, yC, wz), (pillar_x1, yC, wz),
                         (pillar_x0 / 96.0, yF / 24.0), (pillar_x1 / 96.0, yF / 24.0),
                         (pillar_x0 / 96.0, yC / 24.0), (pillar_x1 / 96.0, yC / 24.0))
            for wx in (pillar_x0, pillar_x1):
                gquad_uv((wx, yF, pz0), (wx, yF, pz1), (wx, yC, pz0), (wx, yC, pz1),
                         (pz0 / 96.0, yF / 24.0), (pz1 / 96.0, yF / 24.0),
                         (pz0 / 96.0, yC / 24.0), (pz1 / 96.0, yC / 24.0))
            pillar_count += 1

            # --- Longitudinal divider: wall, open, wall, open...
            # One whole cell is either filled between its two pillars or left
            # completely open for changing lanes. The straight texture is
            # 256x64, so 96 m x 24 m per tile keeps square texels:
            # side faces u = z, v = y. The wall ends are hidden against the
            # pillar faces (the last cell ends at the north hall wall), so
            # only the two long side faces are needed.
            if cell_index % 2 == 0:
                az = gz + STRAIGHT_PILLAR_HALF_Z
                bz = -8192.0 if gze >= -8192.0 - 1e-6 else gze - STRAIGHT_PILLAR_HALF_Z
                for wx in (wall_x0, wall_x1):
                    gquad_uv((wx, yF, az), (wx, yF, bz), (wx, yC, az), (wx, yC, bz),
                             (az / 96.0, yF / 24.0), (bz / 96.0, yF / 24.0),
                             (az / 96.0, yC / 24.0), (bz / 96.0, yC / 24.0))
                wall_pieces += 1
            else:
                open_intervals += 1
            gz = gze
        print("straight gallery: texture=%s floor x %.1f..%.1f ceiling x %.1f..%.1f, "
              "%d pillars every 512 m + %d longitudinal wall intervals at x %.2f..%.2f "
              "(%d whole 512 m intervals left open, alternating wall/open)" %
              (straight_tex_path, gxL, gxR, gxLc, gxRc, pillar_count, wall_pieces,
               wall_x0, wall_x1, open_intervals))

    source_tex_paths = set(k[1] for k in chunks) | set(d["texture_path"] for d in doors)
    tex_names = sorted(source_tex_paths,
                       key=lambda p: int(Path(p).stem.replace("tex", "")))
    object_textures = []
    for tex_path in tex_names:
        stem = Path(tex_path).stem
        hd = _load_hd_png(stem)
        if hd is not None:
            w, h, rgb = hd
        else:
            w, h, rgb = read_tga_rgb(z.read(tex_path))
        object_textures.append((stem, w, h, encode_png(w, h, rgb)))

    # The runtime builds its own seamless arena ground; these atlases only keep
    # the existing AC5FTN01 pack schema valid and are not sampled by the island.
    land_textures = []
    for i in range(4):
        path = "land%03d.tga" % i
        w, h, rgb = read_tga_rgb(z.read(path))
        land_textures.append(("land%03d" % i, w, h, encode_png(w, h, rgb)))

    # Add the maintenance truck extracted from m27ald.bin. It is still in the
    # original 4x units, so it uses scale 0.25.
    all_chunks = {}
    for (ci, tex_path), bucket in chunks.items():
        all_chunks[(ci, tex_names.index(tex_path))] = bucket
    extras_added = 0

    def add_extra_asset(root, name, obj_rel, tga_rel, positions, yaw_deg, scale):
        nonlocal extras_added
        hd = _load_hd_png(name)
        if hd is not None:
            w, h, rgb = hd
        else:
            w, h, rgb = read_tga_rgb((root / tga_rel).read_bytes())
        object_textures.append((name, w, h, encode_png(w, h, rgb)))
        tex_idx = len(object_textures) - 1
        text = (root / obj_rel).read_text(encoding="utf-8", errors="replace")
        verts, uvs, faces = parse_obj(text)
        rad = math.radians(yaw_deg)
        cs, sn = math.cos(rad), math.sin(rad)
        for tx, ty, tz in positions:
            ci = int(math.floor((tz + 100000.0) / CHUNK_Z))
            bucket = all_chunks.setdefault(
                (ci, tex_idx),
                {"pos": [], "uv": [], "idx": [], "zmin": 1e99, "zmax": -1e99})
            for material, corners in faces:
                if len(corners) < 3:
                    continue
                pts = [verts[c[0]] for c in corners]
                a, b, c2 = pts[0], pts[1], pts[2]
                ab = (b[0] - a[0], b[1] - a[1], b[2] - a[2])
                ac = (c2[0] - a[0], c2[1] - a[1], c2[2] - a[2])
                nx = ab[1] * ac[2] - ab[2] * ac[1]
                ny = ab[2] * ac[0] - ab[0] * ac[2]
                nz = ab[0] * ac[1] - ab[1] * ac[0]
                if nx * nx + ny * ny + nz * nz < 1e-8:
                    continue
                base_index = len(bucket["pos"])
                for vi, ti in corners:
                    p = verts[vi]
                    xs = p[0] * scale
                    ys = p[1] * scale
                    zs = p[2] * scale
                    xr = xs * cs + zs * sn
                    zr = -xs * sn + zs * cs
                    zz = tz + zr
                    bucket["pos"].append((tx + xr, ty + ys, zz))
                    bucket["uv"].append(uvs[ti] if ti < len(uvs) else (0.0, 0.0))
                    bucket["zmin"] = min(bucket["zmin"], zz)
                    bucket["zmax"] = max(bucket["zmax"], zz)
                for i in range(1, len(corners) - 1):
                    bucket["idx"].extend((base_index, base_index + i, base_index + i + 1))
            extras_added += 1

    # One maintenance truck on the left rail of the long straight. The m27a.mmb
    # CRANE record at raw (-246.4, 1016.4, -43563.4) is the closest match.
    add_extra_asset(EXTRAS_ROOT, "maint_vehicle_pkg38", "maint_vehicle_pkg38/obj/maint_vehicle.obj",
                    "maint_vehicle_pkg38/tga/tex.tga",
                    [(-8648.297, 260.744, -10890.161)], 0.0, 0.25)

    # Shape the source heightfield: bytes are kept exact wherever the island
    # core is active, and smoothstep down to zero only in the empty coastal belt.
    shaped = []
    for iy in range(TERRAIN_SIDE):
        row = []
        zz = -65536.0 + iy * 256.0
        for ix in range(TERRAIN_SIDE):
            xx = -65536.0 + ix * 256.0
            src = source_grid[iy][ix]
            row.append(max(0, min(255, int(round(src * island_mask(xx, zz))))))
        shaped.append(row)

    toff = z.read("tex_offsets.bin")
    tind = z.read("tex_indices.bin")
    terrain_chunks = []
    for py in TERRAIN_Z:
        for px in TERRAIN_X:
            hbytes = bytearray()
            for hy in range(33):
                row = shaped[py * 32 + hy]
                for hx in range(33):
                    hbytes.append(row[px * 32 + hx])
            if max(hbytes) == 0:
                continue
            off = toff[py * 16 + px]
            tiles = tind[off * 2:off * 2 + 512]
            if len(tiles) != 512:
                raise SystemExit("terrain chunk %d,%d out of range" % (px, py))
            for k in range(256):
                if tiles[k * 2 + 1] >= 4 or tiles[k * 2] >= 225:
                    raise SystemExit("bad terrain tile at patch %d,%d k=%d: %d,%d"
                                     % (px, py, k, tiles[k * 2], tiles[k * 2 + 1]))
            terrain_chunks.append((px, py, bytes(hbytes), tiles))

    out = bytearray()
    out += MAGIC

    def put_texture_list(items):
        nonlocal out
        out.extend(struct.pack("<I", len(items)))
        for name, w, h, png in items:
            nb = name.encode("ascii")
            out += struct.pack("<H", len(nb)) + nb
            out += struct.pack("<II", w, h)
            out += struct.pack("<I", len(png)) + png

    put_texture_list(object_textures)
    put_texture_list(land_textures)

    chunk_ids = sorted(set(k[0] for k in all_chunks))
    out += struct.pack("<I", len(chunk_ids))
    total_verts = 0
    total_tris = 0
    for ci in chunk_ids:
        subs = [(texture, b) for (c, texture), b in sorted(all_chunks.items()) if c == ci]
        zmin = min(b["zmin"] for _, b in subs)
        zmax = max(b["zmax"] for _, b in subs)
        out += struct.pack("<ffI", zmin, zmax, len(subs))
        for tex_idx, b in subs:
            out += struct.pack("<II", tex_idx, len(b["pos"]))
            for p, uv in zip(b["pos"], b["uv"]):
                out += struct.pack("<3f2f", p[0], p[1], p[2], uv[0], uv[1])
            out += struct.pack("<I", len(b["idx"]))
            out += struct.pack("<%dI" % len(b["idx"]), *b["idx"])
            total_verts += len(b["pos"])
            total_tris += len(b["idx"]) // 3

    out += struct.pack("<I", len(terrain_chunks))
    for px, py, hbytes, tiles in terrain_chunks:
        out += struct.pack("<ii", px, py)
        out += hbytes
        out += tiles

    # Optional dynamic-door section appended after the terrain chunks. Each
    # record is one movable leaf (a two-texture door is split into two records
    # that share the same mode/offset/trigger center):
    #   int textureIndex, int mode, float closedOffsetX, float openLiftY,
    #   float triggerX,Y,Z, int vertexCount, (3f pos + 2f uv)*, int indexCount, ints*
    out += struct.pack("<I", len(doors))
    for door in doors:
        door_mode = 1 if ALL_DOORS_START_CLOSED else door["mode"]
        out += struct.pack("<ii", tex_names.index(door["texture_path"]), door_mode)
        out += struct.pack("<f", door["closed_offset_x"])
        out += struct.pack("<f", door["open_lift_y"])
        t = door["trigger_center"]
        out += struct.pack("<3f", t[0], t[1], t[2])
        out += struct.pack("<I", len(door["pos"]))
        for p, uv in zip(door["pos"], door["uv"]):
            out += struct.pack("<3f2f", p[0], p[1], p[2], uv[0], uv[1])
        out += struct.pack("<I", len(door["idx"]))
        out += struct.pack("<%dI" % len(door["idx"]), *door["idx"])

    # AA gun prop section (appended after doors):
    #   int present
    #   ushort nameLen, name, int w, int h, int pngLen, png
    #   int vertexCount, (3f pos + 2f uv)*, int indexCount, ints*
    #   int instanceCount, (3f x,y,z)*
    aa_dir = ROOT / "assets" / "extras_aa" / "aa_gun_pkg09"
    aa_hd = _load_hd_png("aa_gun")
    if aa_hd is not None:
        aw, ah, aa_rgb = aa_hd
    else:
        aw, ah, aa_rgb = read_tga_rgb((aa_dir / "tga" / "tex.tga").read_bytes())
    aa_png = encode_png(aw, ah, aa_rgb)
    aa_acm = acm_parse.parse_acm((aa_dir / 'raw/acm_2.acm').read_bytes())
    aa_pos = []
    aa_uv = []
    aa_idx = []
    for blk in aa_acm["blocks"]:
        pts = blk["pos"]
        uvs = blk["uv"]
        n = blk["n"]
        if n < 3 or len(pts) < n or len(uvs) < n:
            continue
        for i in range(n - 2):
            if (i % 2) == 0:
                tri = (i, i + 1, i + 2)
            else:
                tri = (i, i + 2, i + 1)
            base = len(aa_pos)
            for k in tri:
                p = pts[k]
                aa_pos.append((p[0] * 0.25, p[1] * 0.25, p[2] * 0.25))
                aa_uv.append((uvs[k][0], uvs[k][1]))
            aa_idx.extend((base, base + 1, base + 2))
    out += struct.pack("<I", 1)
    aa_name = b"aa_gun"
    out += struct.pack("<H", len(aa_name)) + aa_name
    out += struct.pack("<III", aw, ah, len(aa_png)) + aa_png
    out += struct.pack("<I", len(aa_pos))
    for p, uv in zip(aa_pos, aa_uv):
        out += struct.pack("<3f2f", p[0], p[1], p[2], uv[0], uv[1])
    out += struct.pack("<I", len(aa_idx))
    out += struct.pack("<%dI" % len(aa_idx), *aa_idx)
    out += struct.pack("<I", len(AA_GUN_PLACEMENTS))
    for p in AA_GUN_PLACEMENTS:
        out += struct.pack("<3f", p[0], p[1], p[2])

    # --- AC7 F-22A enemy aircraft mesh (FModel glTF static mesh, LOD0).
    # Source: assets/extras_ac7/Nimbus/Content/Vehicles/Aircraft/f22a/
    # f22a_SM.glb, body primitive (material f22a_00_Decal_Inst), 38054 verts /
    # 26588 tris. glTF axes are +X nose, +Y up, +Z wing; rotate to our
    # forward=+Z as (x,y,z) -> (-z, y, x) and scale x10 (FModel exported at
    # 1/10 size: 19.0 m long / 13.6 m span / 4.1 m high), then centre.
    # glTF UVs are top-left, so V is flipped for Unity / the pack. The Canopy1
    # primitive closes the cockpit opening (opaque dark tint from the body
    # texture) and f22a_GearOff_SM.glb supplies the closed gear covers. A soft
    # body-space light is baked into the three D textures: the tunnel interior
    # has no usable scene light for URP/Lit (the plane turned black), so the
    # enemy material uses the unlit shader with the baked lighting instead.
    # The 00_N normal map is kept in the pack for the optional lit path.
    # Three AC7 liveries (00, 01, 02a) are packed for random selection.
    ac7_root = ROOT / "assets" / "extras_ac7" / "Nimbus" / "Content" / "Vehicles" / "Aircraft" / "f22a"
    ac7_glb = ac7_root / "f22a_SM.glb"
    if not ac7_glb.exists():
        raise SystemExit("missing AC7 F-22A model: " + str(ac7_glb))
    ac7_j, ac7_bin = load_glb(ac7_glb)
    ac7_prims = {}
    for pr in ac7_j["meshes"][0]["primitives"]:
        mat = pr.get("material")
        if mat is not None:
            ac7_prims[ac7_j["materials"][mat].get("name")] = pr
    if "f22a_00_Decal_Inst" not in ac7_prims:
        raise SystemExit("F-22A body primitive (f22a_00_Decal_Inst) not found")
    ac7_scale = 10.0

    def ac7_transform(p):
        return (-p[2] * ac7_scale, p[1] * ac7_scale, p[0] * ac7_scale)

    def ac7_rot_normal(n):
        v = (-n[2], n[1], n[0])
        ln = math.sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]) or 1.0
        return (v[0] / ln, v[1] / ln, v[2] / ln)

    ac7_body_pos = glb_accessor(ac7_j, ac7_bin, ac7_prims["f22a_00_Decal_Inst"]["attributes"]["POSITION"])
    ac7_tmp = [ac7_transform(p) for p in ac7_body_pos]
    ac7_min = [min(p[k] for p in ac7_tmp) for k in range(3)]
    ac7_max = [max(p[k] for p in ac7_tmp) for k in range(3)]
    ac7_c = [(ac7_min[k] + ac7_max[k]) * 0.5 for k in range(3)]
    ac7_vertices = []
    ac7_uvs = []
    ac7_idx = []

    def ac7_add(positions, uvs, indices, force_uv=None):
        base = len(ac7_vertices)
        for p in positions:
            t = ac7_transform(p)
            ac7_vertices.append((t[0] - ac7_c[0], t[1] - ac7_c[1], t[2] - ac7_c[2]))
        for uv in uvs:
            u = force_uv[0] if force_uv is not None else uv[0]
            v = force_uv[1] if force_uv is not None else uv[1]
            ac7_uvs.append((u, 1.0 - v))
        for i in indices:
            ac7_idx.append(base + int(i))

    # Main airframe.
    ac7_body_uv_raw = glb_accessor(ac7_j, ac7_bin, ac7_prims["f22a_00_Decal_Inst"]["attributes"]["TEXCOORD_0"])
    ac7_body_idx_raw = glb_accessor(ac7_j, ac7_bin, ac7_prims["f22a_00_Decal_Inst"]["indices"])
    ac7_body_norm = [ac7_rot_normal(n) for n in
                     glb_accessor(ac7_j, ac7_bin, ac7_prims["f22a_00_Decal_Inst"]["attributes"]["NORMAL"])]
    ac7_add(ac7_body_pos, ac7_body_uv_raw, ac7_body_idx_raw)
    # Canopy glass (Canopy1 primitive): the source glass material is a
    # translucent shader; the pack's single material stays opaque, so the glass
    # is mapped to a dark tinted patch of the body texture. This closes the
    # cockpit opening (no CX/CP interior needed under an opaque canopy).
    if "f22a_Canopy1_Inst" in ac7_prims:
        can = ac7_prims["f22a_Canopy1_Inst"]
        ac7_add(glb_accessor(ac7_j, ac7_bin, can["attributes"]["POSITION"]),
                [(0.56, 0.06)] * len(glb_accessor(ac7_j, ac7_bin, can["attributes"]["POSITION"])),
                glb_accessor(ac7_j, ac7_bin, can["indices"]),
                force_uv=(0.56, 0.06))
    # Closed gear doors (f22a_GearOff_SM.glb): the 422-vertex cover set that
    # is separate from the body in the AC7 export. Same body livery/UVs.
    ac7_gear_glb = ac7_root / "f22a_GearOff_SM.glb"
    ac7_gear_norm = []
    ac7_gear_uv_raw = []
    ac7_gear_idx_raw = []
    if ac7_gear_glb.exists():
        ac7_gj, ac7_gbin = load_glb(ac7_gear_glb)
        ac7_gp = ac7_gj["meshes"][0]["primitives"][0]
        ac7_gear_uv_raw = glb_accessor(ac7_gj, ac7_gbin, ac7_gp["attributes"]["TEXCOORD_0"])
        ac7_gear_idx_raw = glb_accessor(ac7_gj, ac7_gbin, ac7_gp["indices"])
        ac7_gear_norm = [ac7_rot_normal(n) for n in
                         glb_accessor(ac7_gj, ac7_gbin, ac7_gp["attributes"]["NORMAL"])]
        ac7_add(glb_accessor(ac7_gj, ac7_gbin, ac7_gp["attributes"]["POSITION"]),
                ac7_gear_uv_raw, ac7_gear_idx_raw)
    # Bake form light (top/front key + soft fill) into UV space from the real
    # mesh normals. Canopy is excluded: it is mapped to a dark glass patch.
    ac7_shade_img, ac7_shade_cov = f22a_bake_light(
        ac7_body_norm, ac7_body_uv_raw, ac7_body_idx_raw,
        ac7_gear_norm, ac7_gear_uv_raw, ac7_gear_idx_raw)
    ac7_textures = []
    from PIL import Image
    import numpy as np
    ac7_tint = np.array([1.0, 0.975, 0.93], dtype=np.float32)
    for ac7_nm, ac7_rel in (("f22a_o", "00/f22a_00_D.png"),
                            ("f22a_r", "01/f22a_01_D.png"),
                            ("f22a_b", "02a/f22a_02a_D.png")):
        ac7_raw = Image.open(io.BytesIO((ac7_root / ac7_rel).read_bytes())).convert("RGB")
        ac7_w, ac7_h = ac7_raw.size
        ac7_light = np.asarray(ac7_shade_img.resize(ac7_raw.size, Image.BILINEAR)).astype(np.float32) / 255.0
        ac7_arr = np.asarray(ac7_raw).astype(np.float32)
        ac7_out = np.clip(ac7_arr * ac7_light[..., None] * ac7_tint[None, None, :], 0.0, 255.0).astype(np.uint8)
        ac7_buf = io.BytesIO()
        Image.fromarray(ac7_out, "RGB").save(ac7_buf, "PNG", optimize=True)
        ac7_data = ac7_buf.getvalue()
        ac7_textures.append((ac7_nm, ac7_w, ac7_h, ac7_data))
    ac7_norm_data = (ac7_root / "00" / "f22a_00_N.png").read_bytes()
    ac7_norm_w, ac7_norm_h = struct.unpack(">II", ac7_norm_data[16:24])
    out += struct.pack("<I", 1)
    out += struct.pack("<I", len(ac7_textures))
    for ac7_nm, ac7_w, ac7_h, ac7_data in ac7_textures:
        ac7_name = ac7_nm.encode("ascii")
        out += struct.pack("<H", len(ac7_name)) + ac7_name
        out += struct.pack("<III", ac7_w, ac7_h, len(ac7_data)) + ac7_data
    out += struct.pack("<I", len(ac7_vertices))
    for p, uv in zip(ac7_vertices, ac7_uvs):
        out += struct.pack("<3f2f", p[0], p[1], p[2], uv[0], uv[1])
    out += struct.pack("<I", len(ac7_idx))
    out += struct.pack("<%dI" % len(ac7_idx), *ac7_idx)
    # Optional normal map for the URP/Lit enemy-plane material (shared by all
    # liveries; AC7's 00_N applies to the same UV layout as 01/02a).
    out += struct.pack("<I", 1)
    ac7_nname = b"f22a_n"
    out += struct.pack("<H", len(ac7_nname)) + ac7_nname
    out += struct.pack("<III", ac7_norm_w, ac7_norm_h, len(ac7_norm_data)) + ac7_norm_data
    print("F-22A mesh: %d verts %d tris (body + canopy + gear covers), span %.1f m length %.1f m, %d liveries + normal map, baked light coverage %.1f%%" %
          (len(ac7_vertices), len(ac7_idx) // 3, ac7_max[0] - ac7_min[0],
           ac7_max[2] - ac7_min[2], len(ac7_textures), ac7_shade_cov * 100.0))

    # --- AC5 SU-47 standard missile (MSSL) mesh: raw acm/su47_standard_missile_lod0
    # 118 tris from triangle strips, nose at -z in source; same raw scale as the body,
    # 180-degree yaw so forward = +z, centred. Length ~4.79 m with the 26.8 m
    # SU-47 body. Shared weapon texture weapon_opaque.png (128x64).
    miss_root = ROOT / "assets" / "extras_missile" / "src"
    miss_hd = HD_ROOT / "su47_missile.png"
    if miss_hd.exists():
        miss_png = miss_hd.read_bytes()
    else:
        miss_png = (miss_root / "png" / "weapon_opaque.png").read_bytes()
    miss_w, miss_h = struct.unpack(">II", miss_png[16:24])
    miss_acm = acm_parse.parse_acm((miss_root / "acm" / "su47_standard_missile_lod0.acm").read_bytes())
    # This missile's ACM source is NOT in the 4x dynamic scale: its raw
    # coordinates already match the old OBJ (raw x/y ~3.34 m, z ~23.89 m).
    m_all = [tuple(c for c in v) for blk in miss_acm["blocks"] for v in blk["pos"]]
    mxs = [v[0] for v in m_all]; mys = [v[1] for v in m_all]; mzs = [v[2] for v in m_all]
    mcx = (min(mxs) + max(mxs)) * 0.5
    mcy = (min(mys) + max(mys)) * 0.5
    mcz = (min(mzs) + max(mzs)) * 0.5
    ms = 4.79 / (max(mzs) - min(mzs))
    mpos = []
    muv2 = []
    midx = []
    for blk in miss_acm["blocks"]:
        pts = blk["pos"]
        uvs = blk["uv"]
        n = blk["n"]
        if n < 3 or len(pts) < n or len(uvs) < n:
            continue
        for i in range(n - 2):
            if (i % 2) == 0:
                tri = (i, i + 1, i + 2)
            else:
                tri = (i, i + 2, i + 1)
            base = len(mpos)
            for k in tri:
                p = pts[k]
                mpos.append((-(p[0] - mcx) * ms, (p[1] - mcy) * ms, -(p[2] - mcz) * ms))
                muv2.append((uvs[k][0], uvs[k][1]))
            midx.extend((base, base + 1, base + 2))
    out += struct.pack("<I", 1)
    miss_name = b"su47_missile"
    out += struct.pack("<H", len(miss_name)) + miss_name
    out += struct.pack("<III", miss_w, miss_h, len(miss_png)) + miss_png
    out += struct.pack("<I", len(mpos))
    for p, uv in zip(mpos, muv2):
        out += struct.pack("<3f2f", p[0], p[1], p[2], uv[0], uv[1])
    out += struct.pack("<I", len(midx))
    out += struct.pack("<%dI" % len(midx), *midx)

    # --- AC5 SAM launcher (m27a dynamic pkg23, LOD0 sam.obj): tracked chassis
    # with four raised launch rails. Same source axes/scale as the AA gun.
    # Appended after the missile section (new pack section, read as "sam").
    sam_dir = ROOT / "assets" / "extras_sam"
    sam_hd = _load_hd_png("sam")
    if sam_hd is not None:
        sw, sh, sam_rgb = sam_hd
    else:
        sw, sh, sam_rgb = read_tga_rgb((sam_dir / "tex.tga").read_bytes())
    sam_png = encode_png(sw, sh, sam_rgb)
    sam_acm = acm_parse.parse_acm((sam_dir / 'raw/acm_2.acm').read_bytes())
    sam_pos = []
    sam_uv = []
    sam_idx = []
    for blk in sam_acm["blocks"]:
        pts = blk["pos"]
        uvs = blk["uv"]
        n = blk["n"]
        if n < 3 or len(pts) < n or len(uvs) < n:
            continue
        for i in range(n - 2):
            if (i % 2) == 0:
                tri = (i, i + 1, i + 2)
            else:
                tri = (i, i + 2, i + 1)
            base = len(sam_pos)
            for k in tri:
                p = pts[k]
                sam_pos.append((p[0] * 0.25, p[1] * 0.25, p[2] * 0.25))
                sam_uv.append((uvs[k][0], uvs[k][1]))
            sam_idx.extend((base, base + 1, base + 2))
    out += struct.pack("<I", 1)
    sam_name = b"sam"
    out += struct.pack("<H", len(sam_name)) + sam_name
    out += struct.pack("<III", sw, sh, len(sam_png)) + sam_png
    out += struct.pack("<I", len(sam_pos))
    for p, uv in zip(sam_pos, sam_uv):
        out += struct.pack("<3f2f", p[0], p[1], p[2], uv[0], uv[1])
    out += struct.pack("<I", len(sam_idx))
    out += struct.pack("<%dI" % len(sam_idx), *sam_idx)
    # SAM reuses the AA gun placements; no own instance list.
    out += struct.pack("<I", 0)

    # --- AC5 Arkbird (White Bird) BOSS body (m24a pkg00, LOD0).
    # Appended after the SAM section as a new "boss" section.
    # The exported OBJ is already in AC5 world units (raw * 0.25); do not
    # scale it again. AC5's nose is -z; flip X and Z (180-degree yaw) so the
    # nose points +z in SP2. Keep the source origin so the remaining m24a
    # packages can later be placed with their mmb offsets (raw * 0.25, same
    # flip). Only the body is packed in this first version.
    boss_dir = ROOT / "assets" / "extras_arkbird" / "pkg00_arkbird_body"
    boss_hd = _load_hd_png("arkbird_body")
    if boss_hd is not None:
        bw, bh, boss_rgb = boss_hd
    else:
        bw, bh, boss_rgb = read_tga_rgb((boss_dir / "tga" / "tex.tga").read_bytes())
    boss_png = encode_png(bw, bh, boss_rgb)
    # The supplied OBJ was written assuming every ACM block is an n-gon fan.
    # These blocks are actually triangle strips (why the OBJ preview had many
    # holes). Read the raw ACM and triangulate each block as a strip:
    # (0,1,2), (2,1,3), (2,3,4), ... with alternating winding.
    boss_acm = acm_parse.parse_acm((boss_dir / "raw" / "acm_2.acm").read_bytes())
    boss_pos = []
    boss_uv = []
    boss_idx = []
    for blk in boss_acm["blocks"]:
        pts = blk["pos"]
        uvs = blk["uv"]
        n = blk["n"]
        if n < 3 or len(pts) < n or len(uvs) < n:
            continue
        for i in range(n - 2):
            if (i % 2) == 0:
                tri = (i, i + 1, i + 2)
            else:
                tri = (i, i + 2, i + 1)
            base = len(boss_pos)
            for k in tri:
                p = pts[k]
                boss_pos.append((-p[0] * 0.25, p[1] * 0.25, -p[2] * 0.25))
                boss_uv.append((uvs[k][0], uvs[k][1]))
            boss_idx.extend((base, base + 1, base + 2))
    out += struct.pack("<I", 1)          # presentBoss
    out += struct.pack("<I", 1)          # one part in the first version
    boss_name = b"arkbird_body"
    out += struct.pack("<H", len(boss_name)) + boss_name
    out += struct.pack("<III", bw, bh, len(boss_png)) + boss_png
    out += struct.pack("<3f", 0.0, 0.0, 0.0)   # part offset (source origin)
    out += struct.pack("<I", len(boss_pos))
    for p, uv in zip(boss_pos, boss_uv):
        out += struct.pack("<3f2f", p[0], p[1], p[2], uv[0], uv[1])
    out += struct.pack("<I", len(boss_idx))
    out += struct.pack("<%dI" % len(boss_idx), *boss_idx)

    output_pack.parent.mkdir(parents=True, exist_ok=True)
    output_pack.write_bytes(out)
    print("objects total=%d used=%d skipped_outside=%d floating=%d asset=%d core_warnings=%d"
          % (len(objects), objects_used, skipped_outside, skipped_floating, skipped_asset, outside_core))
    print("coplanar portal faces skipped=%d" % skipped_coplanar)
    print("extra static props added=%d (1 maintenance truck)" % extras_added)
    print("doors used=%d parts=%d" % (doors_used, len(doors)))
    print("AA gun mesh: %d verts %d tris, instances=%d"
          % (len(aa_pos), len(aa_idx) // 3, len(AA_GUN_PLACEMENTS)))
    print("SU-47 missile mesh: %d verts %d tris, length %.2f m"
          % (len(mpos), len(midx) // 3, (max(mzs) - min(mzs)) * ms))
    print("SAM launcher mesh: %d verts %d tris, texture %dx%d"
          % (len(sam_pos), len(sam_idx) // 3, sw, sh))
    bxs = [p[0] for p in boss_pos]
    bys = [p[1] for p in boss_pos]
    bzs = [p[2] for p in boss_pos]
    print("Arkbird body mesh: %d verts %d tris, texture %dx%d, bbox %.1f..%.1f / %.1f..%.1f / %.1f..%.1f"
          % (len(boss_pos), len(boss_idx) // 3, bw, bh,
             min(bxs), max(bxs), min(bys), max(bys), min(bzs), max(bzs)))
    print("object vertices=%d triangles=%d chunks=%d textures=%d"
          % (total_verts, total_tris, len(chunk_ids), len(object_textures)))
    print("terrain chunks=%d (masked; zero-sea chunks skipped) atlases=%d"
          % (len(terrain_chunks), len(land_textures)))
    print("wrote %s (%d bytes)" % (output_pack, len(out)))


if __name__ == "__main__":
    input_zip = Path(sys.argv[1]) if len(sys.argv) > 1 else DEFAULT_INPUT
    output_pack = Path(sys.argv[2]) if len(sys.argv) > 2 else DEFAULT_OUTPUT
    build(input_zip, output_pack)

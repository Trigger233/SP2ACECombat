"""Build the full AC5 M27a Sudentor fortress pack for SP2 AC5 Tunnel.

Includes AC5 heightmap terrain around the fortress strip, all non-transparent
object models and both object textures and the four terrain atlases.
"""
import math
import re
import struct
import sys
import zipfile
from pathlib import Path

from build_assets import encode_png, parse_mtl, parse_obj, read_tga_rgb

ROOT = Path(__file__).resolve().parent.parent
DEFAULT_INPUT = ROOT.parent / "ac5-map-build" / "out" / "ac5_m27a.zip"
DEFAULT_OUTPUT = ROOT / "assets" / "assets.pack"

MAGIC = b"AC5FTN01"
CHUNK_Z = 8192.0
TERRAIN_PX = range(0, 16)
TERRAIN_PY = range(0, 16)


def build(input_zip, output_pack):
    z = zipfile.ZipFile(str(input_zip))
    names = set(z.namelist())
    xml = z.read("objects.xml").decode("utf-8", "replace")
    objects = []
    for m in re.finditer(
            r'<object x="([-0-9.eE]+)" y="([-0-9.eE]+)" z="([-0-9.eE]+)" file="([^"]+)"',
            xml):
        objects.append((float(m.group(1)), float(m.group(2)), float(m.group(3)), m.group(4)))

    chunks = {}
    objects_used = 0
    skipped = 0
    for ox, oy, oz, obj_path in objects:
        if "transparent" in obj_path or obj_path not in names:
            skipped += 1
            continue
        base = obj_path.rsplit(".", 1)[0]
        mtl_path = base + ".mtl"
        if mtl_path not in names:
            skipped += 1
            continue
        material_tex = parse_mtl(z.read(mtl_path).decode("utf-8", "replace"))
        verts, uvs, faces = parse_obj(z.read(obj_path).decode("utf-8", "replace"))
        if not faces:
            continue
        chunk_index = int(math.floor((oz + 100000.0) / CHUNK_Z))
        used = False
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
            used = True
        if used:
            objects_used += 1
        else:
            skipped += 1

    tex_names = sorted(set(k[1] for k in chunks),
                       key=lambda p: int(Path(p).stem.replace("tex", "")))
    object_textures = []
    for tex_path in tex_names:
        w, h, rgb = read_tga_rgb(z.read(tex_path))
        object_textures.append((Path(tex_path).stem, w, h, encode_png(w, h, rgb)))
        print("object texture %-6s %dx%d" % (Path(tex_path).stem, w, h))

    # Four reconstructed 1024x1024 land atlases from the AC5 location zip.
    land_textures = []
    for i in range(4):
        path = "land%03d.tga" % i
        w, h, rgb = read_tga_rgb(z.read(path))
        land_textures.append(("land%03d" % i, w, h, encode_png(w, h, rgb)))
        print("land atlas land%03d %dx%d" % (i, w, h))

    hoff = z.read("height_offsets.bin")
    hdata = z.read("heights.bin")
    toff = z.read("tex_offsets.bin")
    tind = z.read("tex_indices.bin")

    terrain_chunks = []
    for py in TERRAIN_PY:
        for px in TERRAIN_PX:
            p = hoff[py * 16 + px]
            hbytes = hdata[p * 1089:p * 1089 + 1089]
            off = toff[py * 16 + px]
            tiles = tind[off * 2:off * 2 + 512]
            if len(hbytes) != 1089 or len(tiles) != 512:
                raise SystemExit("terrain chunk %d,%d out of range" % (px, py))
            # Validate per-tile encoding: tile number followed by atlas number.
            for k in range(256):
                if tiles[k * 2 + 1] >= 4 or tiles[k * 2] >= 225:
                    raise SystemExit("bad terrain tile at patch %d,%d k=%d: %d,%d"
                                     % (px, py, k, tiles[k * 2], tiles[k * 2 + 1]))
            terrain_chunks.append((px, py, hbytes, tiles))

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

    chunk_ids = sorted(set(k[0] for k in chunks))
    out += struct.pack("<I", len(chunk_ids))
    total_verts = 0
    total_tris = 0
    for ci in chunk_ids:
        subs = [(tex_names.index(t), b) for (c, t), b in sorted(chunks.items()) if c == ci]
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
        print("object chunk %03d z %.0f..%.0f submeshes=%d" % (ci, zmin, zmax, len(subs)))

    out += struct.pack("<I", len(terrain_chunks))
    for px, py, hbytes, tiles in terrain_chunks:
        out += struct.pack("<ii", px, py)
        out += hbytes
        out += tiles

    output_pack.parent.mkdir(parents=True, exist_ok=True)
    output_pack.write_bytes(out)
    print("objects total=%d used=%d skipped=%d" % (len(objects), objects_used, skipped))
    print("object vertices=%d triangles=%d chunks=%d object textures=%d"
          % (total_verts, total_tris, len(chunk_ids), len(object_textures)))
    print("terrain chunks=%d atlases=%d" % (len(terrain_chunks), len(land_textures)))
    print("wrote %s (%d bytes)" % (output_pack, len(out)))


if __name__ == "__main__":
    input_zip = Path(sys.argv[1]) if len(sys.argv) > 1 else DEFAULT_INPUT
    output_pack = Path(sys.argv[2]) if len(sys.argv) > 2 else DEFAULT_OUTPUT
    build(input_zip, output_pack)

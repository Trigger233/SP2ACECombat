"""Build the combined tunnel asset pack for SP2 AC5 Tunnel from the AC5 m27a location zip.

Usage:
    python build_assets.py [input_ac5_m27a.zip] [output_pack]
"""
import io
import math
import struct
import sys
import zipfile
import zlib
from pathlib import Path


ROOT = Path(__file__).resolve().parent.parent
DEFAULT_INPUT = ROOT.parent / "ac5-map-build" / "out" / "ac5_m27a.zip"
DEFAULT_OUTPUT = ROOT / "assets" / "assets.pack"
PREVIEW_DIR = ROOT / "previews"

MAGIC = b"AC5TUN01"
CHUNK_Z = 8192.0
TUNNEL_OBJECT_X = (-9100.0, -8500.0)
TUNNEL_OBJECT_Z = (-54000.0, 22500.0)


def read_tga_rgb(data):
    """Decode an uncompressed 24/32-bit TGA to (width, height, RGB bytes)."""
    if len(data) < 18:
        raise ValueError("TGA too short")
    id_len, cmap, typ = data[0], data[1], data[2]
    width, height, bpp, desc = struct.unpack_from("<HHBB", data, 12)
    if typ != 2 or bpp not in (24, 32):
        raise ValueError("unsupported TGA type=%d bpp=%d" % (typ, bpp))
    offset = 18 + id_len
    pixel = bpp // 8
    rows = []
    for y in range(height):
        row = data[offset + y * width * pixel:offset + (y + 1) * width * pixel]
        rgb = bytearray(width * 3)
        for x in range(width):
            b = row[x * pixel]
            g = row[x * pixel + 1]
            r = row[x * pixel + 2]
            rgb[x * 3:x * 3 + 3] = bytes((r, g, b))
        rows.append(bytes(rgb))
    if not (desc & 0x20):
        rows.reverse()
    return width, height, b"".join(rows)


def encode_png(width, height, rgb):
    raw = bytearray()
    for y in range(height):
        raw.append(0)
        raw += rgb[y * width * 3:(y + 1) * width * 3]

    def chunk(tag, payload):
        c = struct.pack(">I", len(payload)) + tag + payload
        return c + struct.pack(">I", zlib.crc32(tag + payload) & 0xffffffff)

    return (b"\x89PNG\r\n\x1a\n"
            + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(bytes(raw), 9))
            + chunk(b"IEND", b""))


def parse_obj(text):
    verts = []
    uvs = []
    faces = []  # (material_name, [ (vertex_index, uv_index), ... ])
    material = ""
    for line in text.splitlines():
        if line.startswith("v "):
            p = line.split()
            verts.append((float(p[1]), float(p[2]), float(p[3])))
        elif line.startswith("vt "):
            p = line.split()
            uvs.append((float(p[1]), float(p[2])))
        elif line.startswith("usemtl "):
            material = line.split(None, 1)[1].strip()
        elif line.startswith("f "):
            corners = []
            for token in line.split()[1:]:
                parts = token.split("/")
                vi = int(parts[0]) - 1
                ti = int(parts[1]) - 1 if len(parts) > 1 and parts[1] else 0
                corners.append((vi, ti))
            if len(corners) >= 3:
                faces.append((material, corners))
    return verts, uvs, faces


def parse_mtl(text):
    result = {}
    current = None
    for line in text.splitlines():
        line = line.strip()
        if line.startswith("newmtl "):
            current = line.split(None, 1)[1].strip()
            result.setdefault(current, None)
        elif line.startswith("map_Kd ") and current is not None:
            result[current] = line.split(None, 1)[1].strip()
    return result


def build_pack(input_zip, output_pack):
    z = zipfile.ZipFile(str(input_zip))
    names = set(z.namelist())
    xml = z.read("objects.xml").decode("utf-8", "replace")
    objects = []
    import re
    for m in re.finditer(r'<object x="([-0-9.eE]+)" y="([-0-9.eE]+)" z="([-0-9.eE]+)" file="([^"]+)"', xml):
        x, y, zz = float(m.group(1)), float(m.group(2)), float(m.group(3))
        if TUNNEL_OBJECT_X[0] <= x <= TUNNEL_OBJECT_X[1] and TUNNEL_OBJECT_Z[0] <= zz <= TUNNEL_OBJECT_Z[1]:
            objects.append((x, y, zz, m.group(4)))

    # Group triangles by chunk + texture. Skip the transparent entrance panels
    # (flat sheets, not tunnel surface) so we only export the actual tube.
    chunks = {}
    skipped_transparent = 0
    skipped_missing = 0
    objects_used = 0
    for ox, oy, oz, obj_path in objects:
        if "transparent" in obj_path:
            skipped_transparent += 1
            continue
        if obj_path not in names:
            skipped_missing += 1
            continue
        base = obj_path.rsplit(".", 1)[0]
        mtl_path = base + ".mtl"
        if mtl_path not in names:
            skipped_missing += 1
            continue
        material_tex = parse_mtl(z.read(mtl_path).decode("utf-8", "replace"))
        verts, uvs, faces = parse_obj(z.read(obj_path).decode("utf-8", "replace"))
        if not faces:
            continue
        used = False
        chunk_index = int(math.floor((oz + 100000.0) / CHUNK_Z))
        for material, corners in faces:
            tex_file = material_tex.get(material)
            if not tex_file:
                continue
            tex_path = "objects/" + tex_file.replace("\\", "/").split("/")[-1]
            if tex_path not in names:
                continue
            # skip degenerate faces
            pts = [verts[c[0]] for c in corners]
            a = pts[0]
            b = pts[1]
            c2 = pts[2]
            ab = (b[0] - a[0], b[1] - a[1], b[2] - a[2])
            ac = (c2[0] - a[0], c2[1] - a[1], c2[2] - a[2])
            nx = ab[1] * ac[2] - ab[2] * ac[1]
            ny = ab[2] * ac[0] - ab[0] * ac[2]
            nz = ab[0] * ac[1] - ab[1] * ac[0]
            if nx * nx + ny * ny + nz * nz < 1e-8:
                continue
            key = (chunk_index, tex_path)
            bucket = chunks.setdefault(key, {"pos": [], "uv": [], "idx": [], "zmin": 1e99, "zmax": -1e99})
            base_index = len(bucket["pos"])
            for vi, ti in corners:
                p = verts[vi]
                bucket["pos"].append((ox + p[0], oy + p[1], oz + p[2]))
                uv = uvs[ti] if ti < len(uvs) else (0.0, 0.0)
                bucket["uv"].append(uv)
                zz = oz + p[2]
                if zz < bucket["zmin"]:
                    bucket["zmin"] = zz
                if zz > bucket["zmax"]:
                    bucket["zmax"] = zz
            for i in range(1, len(corners) - 1):
                bucket["idx"].extend((base_index, base_index + i, base_index + i + 1))
            used = True
        if used:
            objects_used += 1

    if not chunks:
        raise SystemExit("no tunnel geometry found")

    # Collect and convert only the textures that are actually referenced.
    tex_names = sorted(set(k[1] for k in chunks), key=lambda p: int(Path(p).stem.replace("tex", "")))
    textures = []
    for i, tex_path in enumerate(tex_names):
        w, h, rgb = read_tga_rgb(z.read(tex_path))
        png = encode_png(w, h, rgb)
        textures.append((Path(tex_path).stem, w, h, png))
        print("texture %-6s %dx%d png=%d bytes" % (Path(tex_path).stem, w, h, len(png)))

    out = bytearray()
    out += MAGIC
    out += struct.pack("<I", len(textures))
    for name, w, h, png in textures:
        nb = name.encode("ascii")
        out += struct.pack("<H", len(nb)) + nb
        out += struct.pack("<II", w, h)
        out += struct.pack("<I", len(png)) + png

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
            out += struct.pack("<I", tex_idx)
            out += struct.pack("<I", len(b["pos"]))
            for p, uv in zip(b["pos"], b["uv"]):
                out += struct.pack("<3f2f", p[0], p[1], p[2], uv[0], uv[1])
            out += struct.pack("<I", len(b["idx"]))
            out += struct.pack("<%dI" % len(b["idx"]), *b["idx"])
            total_verts += len(b["pos"])
            total_tris += len(b["idx"]) // 3
        print("chunk %03d z %.0f..%.0f submeshes=%d" % (ci, zmin, zmax, len(subs)))

    output_pack.parent.mkdir(parents=True, exist_ok=True)
    output_pack.write_bytes(out)
    print("objects in selection: %d, used: %d, skipped transparent: %d, skipped missing: %d"
          % (len(objects), objects_used, skipped_transparent, skipped_missing))
    print("vertices: %d, triangles: %d, chunks: %d, textures: %d"
          % (total_verts, total_tris, len(chunk_ids), len(textures)))
    print("wrote %s (%d bytes)" % (output_pack, len(out)))


if __name__ == "__main__":
    input_zip = Path(sys.argv[1]) if len(sys.argv) > 1 else DEFAULT_INPUT
    output_pack = Path(sys.argv[2]) if len(sys.argv) > 2 else DEFAULT_OUTPUT
    build_pack(input_zip, output_pack)

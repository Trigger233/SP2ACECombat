"""Minimal AC5 ACM (version 5) geometry reader: positions + UVs per triangle/quad block."""
import struct

PRE_BLOCK = bytes.fromhex('0501000100800164')
TERM = bytes.fromhex('000000110000001704040001')

class AcmError(Exception): pass

def parse_acm(data):
    if len(data) < 0x90 or data[:4] != b'ACM\x00':
        raise AcmError('not ACM')
    version = struct.unpack_from('<I', data, 4)[0]
    node_count = struct.unpack_from('<I', data, 0x10)[0]
    node_off = struct.unpack_from('<I', data, 0x14)[0]
    end_nodes = struct.unpack_from('<I', data, 0x1C)[0]
    footer_off = struct.unpack_from('<I', data, 0x4C)[0]
    footer_off = min(footer_off, len(data) - 32) if footer_off else len(data) - 32
    blocks = []
    pos = end_nodes if 0x50 <= end_nodes < len(data) else 0x50 + node_count * 64
    # geometry preamble: 16 zero bytes + 8-byte tag (22 00 00 60 00 00 00 00 in samples)
    pos += 24  # geometry preamble: 16-byte header + 8-byte tag
    guard = 0
    while pos + 16 <= footer_off and guard < 100000:
        guard += 1
        if data[pos:pos + 8] == PRE_BLOCK:
            n, m = struct.unpack_from('<II', data, pos + 8)
            if n <= 0 or n > 256:
                raise AcmError(f'bad n={n} at {pos:#x}')
            p = pos + 16
            if data[p:p + 4] != bytes((1, 0x80, n & 0xff, 0x68)):
                raise AcmError(f'no h packet at {p:#x}: {data[p:p+8].hex()}')
            p += 4
            pos_list = []
            for i in range(n):
                x, y, z = struct.unpack_from('<fff', data, p)
                pos_list.append((x, y, z)); p += 12
            if data[p:p + 4] != bytes((2, 0x80, n & 0xff, 0x69)):
                raise AcmError(f'no i packet at {p:#x}: {data[p:p+8].hex()}')
            p += 4
            # skip the index packet payload by locating the next marker (03 c0 n 6e)
            marker3 = bytes((3, 0xc0, n & 0xff, 0x6e))
            q = data.find(marker3, p, footer_off)
            if q < 0:
                raise AcmError(f'no n packet after {p:#x}')
            p = q + 4 + 4 * n
            if data[p:p + 4] != bytes((4, 0x80, n & 0xff, 0x64)):
                raise AcmError(f'no uv packet at {p:#x}: {data[p:p+8].hex()}')
            p += 4
            uvs = []
            for i in range(n):
                u, v = struct.unpack_from('<ff', data, p)
                uvs.append((u, v)); p += 8
            if data[p:p + 12] != TERM:
                if data[p:p + 12] != bytes(12):
                    q = data.find(TERM, p, p + 32)
                    if q < 0:
                        raise AcmError(f'no term at {p:#x}: {data[p:p+16].hex()}')
                    p = q
            p += 12
            blocks.append({'pos': pos_list, 'uv': uvs, 'n': n, 'm': m})
            pos = p
        elif data[pos:pos + 4] == b'\x00\x00\x00\x00':
            pos += 4
        else:
            # unknown chunk (node boundary/other tables): jump to next geometry block if nearby
            q = data.find(PRE_BLOCK, pos + 1, min(footer_off, pos + 0x2000))
            if q >= 0:
                pos = q
            else:
                break
    return {'version': version, 'node_count': node_count, 'blocks': blocks, 'footer_off': footer_off,
            'tail': struct.unpack_from('<8f', data, footer_off) if footer_off + 32 <= len(data) else None}

if __name__ == '__main__':
    import sys
    from pathlib import Path
    for p in sys.argv[1:]:
        d = Path(p).read_bytes()
        try:
            r = parse_acm(d)
            vs = [v for b in r['blocks'] for v in b['pos']]
            xs = [v[0] for v in vs]; ys = [v[1] for v in vs]; zs = [v[2] for v in vs]
            print(p, 'ver', r['version'], 'nodes', r['node_count'], 'blocks', len(r['blocks']),
                  'verts', len(vs), 'bbox', (min(xs), max(xs)), (min(ys), max(ys)), (min(zs), max(zs)),
                  'tail', tuple(round(t, 2) for t in r['tail']) if r['tail'] else None)
        except Exception as e:
            print(p, 'ERROR', e)

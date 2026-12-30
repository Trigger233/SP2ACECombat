"""Generate tileable AC5 ground textures (albedo + tangent-space normal map).

Outputs (embedded into SP2AC5Tunnel.dll by build.ps1):
  assets/ground_albedo.png  2048x2048 RGB
  assets/ground_normal.png  2048x2048 RGB (tangent-space, +Y up)

Usage:
  C:\\Users\\29151\\.dsh\\dsh-runtimes\\dsh-primary-runtime\\dependencies\\python\\python.exe \
      tools\\build_ground_textures.py
"""
import sys
from pathlib import Path

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parent.parent
OUT_DIR = ROOT / "assets"
SIZE = 2048


def tile_noise(size, period, seed):
    """Periodic smooth value noise in [0,1], tileable across the full image."""
    rng = np.random.default_rng(seed)
    lattice = rng.random((period, period), dtype=np.float32)
    xs = (np.arange(size, dtype=np.float32) + 0.5) * period / size
    xi = np.floor(xs).astype(np.int64)
    xf = xs - xi
    xf = xf * xf * (3.0 - 2.0 * xf)
    xi0 = xi % period
    xi1 = (xi + 1) % period
    a = lattice[np.ix_(xi0, xi0)]
    b = lattice[np.ix_(xi0, xi1)]
    c = lattice[np.ix_(xi1, xi0)]
    d = lattice[np.ix_(xi1, xi1)]
    wx = xf[None, :]
    wy = xf[:, None]
    top = a * (1.0 - wx) + b * wx
    bot = c * (1.0 - wx) + d * wx
    return (top * (1.0 - wy) + bot * wy).astype(np.float32)


def smoothstep(a, b, x):
    t = np.clip((x - a) / (b - a), 0.0, 1.0)
    return t * t * (3.0 - 2.0 * t)


def main():
    n = SIZE
    broad = tile_noise(n, 4, 101)
    mid = tile_noise(n, 10, 211)
    fine = tile_noise(n, 28, 307)
    finer = tile_noise(n, 72, 401)
    micro = tile_noise(n, 180, 503)
    speck = tile_noise(n, 420, 601)

    nval = broad * 0.40 + mid * 0.28 + fine * 0.18 + finer * 0.09 + micro * 0.05
    t = smoothstep(0.25, 0.78, nval)
    dark = np.array([0.15, 0.21, 0.10], dtype=np.float32)
    light = np.array([0.37, 0.43, 0.22], dtype=np.float32)
    col = dark[None, None, :] * (1.0 - t[:, :, None]) + light[None, None, :] * t[:, :, None]

    dry = smoothstep(0.52, 0.80, tile_noise(n, 7, 409)) * 0.42
    dry_col = np.array([0.41, 0.35, 0.23], dtype=np.float32)
    col = col * (1.0 - dry[:, :, None]) + dry_col[None, None, :] * dry[:, :, None]

    rock = smoothstep(0.62, 0.86, tile_noise(n, 5, 733) * 0.65 + finer * 0.35) * 0.30
    rock_col = np.array([0.29, 0.28, 0.25], dtype=np.float32)
    col = col * (1.0 - rock[:, :, None]) + rock_col[None, None, :] * rock[:, :, None]

    shade = 0.88 + 0.16 * fine + 0.08 * (speck - 0.5)
    col = col * shade[:, :, None]
    albedo = np.clip(col * 255.0 + 0.5, 0, 255).astype(np.uint8)
    Image.fromarray(albedo, "RGB").save(OUT_DIR / "ground_albedo.png", compress_level=6)

    # Height used only for the tangent-space normal map (surface micro relief).
    h = (tile_noise(n, 48, 811) * 0.55 + tile_noise(n, 120, 907) * 0.30 +
         tile_noise(n, 256, 1009) * 0.15)
    strength = 5.5
    dx = (np.roll(h, -1, axis=1) - np.roll(h, 1, axis=1)) * 0.5 * strength
    dy = (np.roll(h, -1, axis=0) - np.roll(h, 1, axis=0)) * 0.5 * strength
    nx = -dx
    ny = -dy
    nz = np.ones_like(nx)
    inv = 1.0 / np.sqrt(nx * nx + ny * ny + nz * nz)
    normal = np.stack([nx * inv * 0.5 + 0.5, ny * inv * 0.5 + 0.5, nz * inv * 0.5 + 0.5], axis=-1)
    normal = np.clip(normal * 255.0 + 0.5, 0, 255).astype(np.uint8)
    Image.fromarray(normal, "RGB").save(OUT_DIR / "ground_normal.png", compress_level=6)

    for name in ("ground_albedo.png", "ground_normal.png"):
        p = OUT_DIR / name
        print("%-22s %dx%d  %.1f KB" % (name, n, n, p.stat().st_size / 1024.0))


if __name__ == "__main__":
    main()

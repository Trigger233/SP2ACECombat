"""Second HD pass: double the RealESRGAN-x4 textures (x4 tiled -> Lanczos /2).

Reads assets/hd/<name>.png (v1, already x4 of the originals), backs them up to
assets/hd_x4_v1/ once, then writes assets/hd/<name>.png at 2x v1 dimensions
(effectively x8 of the original textures).

The x4 pass is tiled (with context margin) so 2048x2048 -> 8192x8192 never has
to fit in VRAM; each tile's x4 result is immediately downscaled to x2 and
written into the output buffer.

Run with the ComfyUI embedded Python (torch + spandrel + Pillow):
  D:\\ComfyUI\\python_embeded\\python.exe tools\\upscale_textures_x2.py
"""
import argparse
import shutil
import sys
from pathlib import Path

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parent.parent
MODEL_PATH = Path(r"D:\ComfyUI\ComfyUI\models\upscale_models\RealESRGAN_x4plus.pth")
HD_DIR = ROOT / "assets" / "hd"
BACKUP_DIR = ROOT / "assets" / "hd_x4_v1"


def upscale_x4_tiled(model, img, device, tile=384, context=32):
    W, H = img.size
    out = np.zeros((H * 4, W * 4, 3), dtype=np.float32)
    for y0 in range(0, H, tile):
        y1 = min(H, y0 + tile)
        for x0 in range(0, W, tile):
            x1 = min(W, x0 + tile)
            cx0 = max(0, x0 - context)
            cx1 = min(W, x1 + context)
            cy0 = max(0, y0 - context)
            cy1 = min(H, y1 + context)
            crop = img.crop((cx0, cy0, cx1, cy1))
            arr = np.asarray(crop, dtype=np.float32) / 255.0
            tensor = np.ascontiguousarray(arr.transpose(2, 0, 1)[None, ...])
            import torch
            t = torch.from_numpy(tensor).to(device)
            with torch.no_grad():
                r = model(t)
            r = r.clamp(0.0, 1.0).squeeze(0).permute(1, 2, 0).cpu().numpy()
            ox0 = (x0 - cx0) * 4
            ox1 = (x1 - cx0) * 4
            oy0 = (y0 - cy0) * 4
            oy1 = (y1 - cy0) * 4
            out[y0 * 4:y1 * 4, x0 * 4:x1 * 4, :] = r[oy0:oy1, ox0:ox1, :]
            del t, r
    return Image.fromarray((out * 255.0 + 0.5).astype(np.uint8), "RGB")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--only", default="")
    ap.add_argument("--force", action="store_true")
    args = ap.parse_args()
    import torch
    from spandrel import ModelLoader

    if not torch.cuda.is_available():
        raise SystemExit("CUDA not available")
    device = torch.device("cuda")
    model = ModelLoader().load_from_file(str(MODEL_PATH)).eval().to(device)
    BACKUP_DIR.mkdir(parents=True, exist_ok=True)
    only = set(x.strip() for x in args.only.split(",") if x.strip())
    outs = sorted(HD_DIR.glob("*.png"))
    for p in outs:
        name = p.stem
        if only and name not in only:
            continue
        target = BACKUP_DIR / p.name
        if not target.exists():
            shutil.copy2(p, target)
        v1 = Image.open(target).convert("RGB")
        hi4 = upscale_x4_tiled(model, v1, device)
        hi2 = hi4.resize((v1.size[0] * 2, v1.size[1] * 2), Image.LANCZOS)
        hi2.save(p, format="PNG", compress_level=6)
        print("done %-22s %s -> %s  %.1f KB" % (
            name, v1.size, hi2.size, p.stat().st_size / 1024.0))


if __name__ == "__main__":
    main()

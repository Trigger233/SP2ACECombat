"""AI-upscale the AC5 arena textures with RealESRGAN x4 (spandrel/torch).

Writes RGB PNGs to assets/hd/<name>.png. tools/build_arena_assets.py picks
these up automatically (falling back to the original source texture if a
particular HD file is missing). The original source textures stay untouched.

Run with the ComfyUI embedded Python (it has torch + spandrel + Pillow):
  D:\\ComfyUI\\python_embeded\\python.exe tools\\upscale_textures.py --force
"""
import argparse
import sys
import zipfile
from pathlib import Path

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parent.parent
TOOLS = ROOT / "tools"
sys.path.insert(0, str(TOOLS))
from build_assets import read_tga_rgb  # noqa: E402

SRC_ZIP = ROOT.parent / "ac5-map-build" / "out" / "ac5_m27a.zip"
MODEL_PATH = Path(r"D:\ComfyUI\ComfyUI\models\upscale_models\RealESRGAN_x4plus.pth")
OUT_DIR = ROOT / "assets" / "hd"


def tga_image(data):
    w, h, rgb = read_tga_rgb(data)
    return Image.frombytes("RGB", (w, h), rgb)


def collect_tasks():
    tasks = []
    z = zipfile.ZipFile(str(SRC_ZIP))
    for i in range(12):
        name = "tex%03d" % i
        tasks.append((name, tga_image(z.read("objects/%s.tga" % name))))
    tasks.append((
        "maint_vehicle_pkg38",
        tga_image((ROOT / "assets" / "extras" / "maint_vehicle_pkg38" / "tga" / "tex.tga").read_bytes())))
    tasks.append((
        "aa_gun",
        tga_image((ROOT / "assets" / "extras_aa" / "aa_gun_pkg09" / "tga" / "tex.tga").read_bytes())))
    tasks.append((
        "sam",
        tga_image((ROOT / "assets" / "extras_sam" / "tex.tga").read_bytes())))
    su_src = ROOT / "assets" / "extras_su47" / "src" / "png_opaque"
    for name, fn in (("su47_o", "select_o__06_tex.png"),
                     ("su47_r", "select_r__06_tex.png"),
                     ("su47_b", "select_b__06_tex.png")):
        tasks.append((name, Image.open(su_src / fn).convert("RGB")))
    tasks.append((
        "su47_missile",
        Image.open(ROOT / "assets" / "extras_missile" / "src" / "png" / "weapon_opaque.png").convert("RGB")))
    tasks.append((
        "arkbird_body",
        tga_image((ROOT / "assets" / "extras_arkbird" / "pkg00_arkbird_body" / "tga" / "tex.tga").read_bytes())))
    return tasks


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--force", action="store_true")
    ap.add_argument("--only", default="")
    args = ap.parse_args()

    import torch
    from spandrel import ModelLoader

    if not torch.cuda.is_available():
        raise SystemExit("CUDA is not available in this Python")
    if not MODEL_PATH.exists():
        raise SystemExit("missing upscale model: %s" % MODEL_PATH)
    device = torch.device("cuda")
    model = ModelLoader().load_from_file(str(MODEL_PATH))
    model.eval()
    model = model.to(device)
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    only = set(x.strip() for x in args.only.split(",") if x.strip())

    for name, img in collect_tasks():
        if only and name not in only:
            continue
        out_path = OUT_DIR / (name + ".png")
        if out_path.exists() and not args.force:
            print("skip %-22s %s -> %s (exists)" % (name, img.size, Image.open(out_path).size))
            continue
        arr = np.asarray(img.convert("RGB"), dtype=np.float32) / 255.0
        tensor = torch.from_numpy(arr).permute(2, 0, 1).unsqueeze(0).to(device)
        with torch.no_grad():
            result = model(tensor)
        result = result.clamp(0.0, 1.0).squeeze(0).permute(1, 2, 0).cpu().numpy()
        hi = Image.fromarray((result * 255.0 + 0.5).astype(np.uint8), "RGB")
        hi.save(out_path, format="PNG", compress_level=6)
        print("done %-22s %s -> %s  %.1f KB" % (
            name, img.size, hi.size, out_path.stat().st_size / 1024.0))


if __name__ == "__main__":
    main()

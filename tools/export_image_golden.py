"""生成重复图片判定黄金样本，并调用 PySide 版核心算法导出期望结果。

脚本内可直接改路径常量，也可用命令行参数覆盖：
    py -3.12 export_image_golden.py [--images-dir DIR] [--output FILE]
"""

from __future__ import annotations

import argparse
import json
import math
import random
import sys
from pathlib import Path

REFERENCE_ROOT = r"D:\python-app\old_python"
GOLDEN_DIR = Path(r"D:\python-app\tests\golden")
IMAGES_DIR = GOLDEN_DIR / "images"
OUTPUT = GOLDEN_DIR / "image_golden.json"

sys.path.insert(0, REFERENCE_ROOT)

from PIL import Image, ImageDraw, ImageFilter  # noqa: E402

from app.core import image_duplicate as ref  # noqa: E402


def scene(width: int, height: int, seed: int) -> Image.Image:
    rng = random.Random(seed)
    img = Image.new("RGB", (width, height))
    px = img.load()
    for y in range(height):
        for x in range(width):
            r = int(255 * x / max(1, width - 1))
            g = int(255 * y / max(1, height - 1))
            b = int(128 + 100 * math.sin((x + y) / 37.0))
            px[x, y] = (r, g, max(0, min(255, b)))
    draw = ImageDraw.Draw(img)
    for _ in range(12):
        x0 = rng.randrange(width)
        y0 = rng.randrange(height)
        x1 = min(width - 1, x0 + rng.randrange(width // 8, width // 2))
        y1 = min(height - 1, y0 + rng.randrange(height // 8, height // 2))
        color = (rng.randrange(256), rng.randrange(256), rng.randrange(256))
        kind = rng.randrange(3)
        if kind == 0:
            draw.rectangle((x0, y0, x1, y1), outline=color, width=3)
        elif kind == 1:
            draw.ellipse((x0, y0, x1, y1), outline=color, width=3)
        else:
            draw.line((x0, y0, x1, y1), fill=color, width=4)
    return img


def photo_like(width: int, height: int, seed: int) -> Image.Image:
    rng = random.Random(seed)
    img = Image.new("RGB", (width, height))
    px = img.load()
    for y in range(height):
        for x in range(width):
            r = 128 + 90 * math.sin(x / 41.0 + seed) + 35 * math.cos(y / 57.0)
            g = 120 + 80 * math.sin((x + y) / 73.0 + seed * 0.3)
            b = 140 + 70 * math.cos((x - y) / 49.0)
            px[x, y] = (
                max(0, min(255, int(r))),
                max(0, min(255, int(g))),
                max(0, min(255, int(b))),
            )
    draw = ImageDraw.Draw(img)
    for _ in range(25):
        x0 = rng.randrange(width)
        y0 = rng.randrange(height)
        x1 = x0 + rng.randrange(20, width // 3)
        y1 = y0 + rng.randrange(20, height // 3)
        color = (rng.randrange(256), rng.randrange(256), rng.randrange(256))
        draw.rounded_rectangle((x0, y0, x1, y1), radius=18, fill=color)
    return img.filter(ImageFilter.GaussianBlur(2.0))


def noise_image(width: int, height: int, seed: int) -> Image.Image:
    rng = random.Random(seed)
    img = Image.new("RGB", (width, height))
    img.putdata([(rng.randrange(256), rng.randrange(256), rng.randrange(256)) for _ in range(width * height)])
    return img


def build_fixtures(images_dir: Path) -> None:
    images_dir.mkdir(parents=True, exist_ok=True)
    # 清掉本脚本上次生成的图片（仅限脚本自己的输出目录）。
    for old in images_dir.glob("*"):
        if old.is_file():
            old.unlink()

    base = scene(640, 480, 7)
    base.save(images_dir / "grad_sunset.png")
    base.save(images_dir / "grad_sunset_q90.jpg", quality=90)
    base.save(images_dir / "grad_sunset_q60.jpg", quality=60)
    base.resize((480, 360), Image.Resampling.LANCZOS).save(images_dir / "grad_sunset_480.png")
    base.resize((480, 360), Image.Resampling.LANCZOS).save(images_dir / "grad_sunset_480_q80.jpg", quality=80)
    brighter = base.point(lambda v: min(255, int(v * 1.06 + 4)))
    brighter.save(images_dir / "grad_sunset_bright_q90.jpg", quality=90)

    photo = photo_like(1200, 800, 3)
    photo.save(images_dir / "photo_like_1200.jpg", quality=92)
    photo.save(images_dir / "photo_like_1200_q70.jpg", quality=70)
    photo.resize((800, 533), Image.Resampling.LANCZOS).save(images_dir / "photo_like_800.png")
    photo.resize((800, 533), Image.Resampling.LANCZOS).save(images_dir / "photo_like_800_q85.jpg", quality=85)

    chess = scene(500, 500, 11)
    chess.save(images_dir / "square_500.png")
    chess.save(images_dir / "square_500.webp", quality=95)
    chess.save(images_dir / "square_500_lossless.webp", lossless=True)
    chess.save(images_dir / "square_500.bmp")
    chess.save(images_dir / "square_500.tiff")

    noise = noise_image(256, 256, 5)
    noise.save(images_dir / "noise_a.png")
    noise.save(images_dir / "noise_a_q95.jpg", quality=95)
    changed = noise.copy()
    draw = ImageDraw.Draw(changed)
    draw.rectangle((40, 40, 90, 90), fill=(250, 10, 10))
    changed.save(images_dir / "noise_changed.png")

    photo_like(900, 300, 21).save(images_dir / "wide_900x300.jpg", quality=88)
    photo_like(300, 900, 22).save(images_dir / "tall_300x900.png")
    scene(400, 400, 31).resize((200, 200), Image.Resampling.LANCZOS).save(images_dir / "small_200.jpg", quality=90)
    scene(16, 16, 41).save(images_dir / "tiny_16.png")
    scene(50, 50, 42).save(images_dir / "small_50.png")

    gray = base.convert("L")
    gray.save(images_dir / "gray_400.png")
    gray.resize((400, 300), Image.Resampling.LANCZOS).save(images_dir / "gray_400.jpg", quality=90)

    rgba = scene(320, 320, 51).convert("RGBA")
    alpha = Image.linear_gradient("L").resize((320, 320))
    rgba.putalpha(alpha)
    rgba.save(images_dir / "rgba_320.png")


def export(images_dir: Path, output: Path) -> None:
    names = sorted(p.name for p in images_dir.iterdir() if p.is_file())
    images = []
    for name in names:
        path = str(images_dir / name)
        meta, notes = ref.compute_hash(path)
        entry: dict = {"name": name, "meta": meta, "notes": notes}
        # 便于定位缩放差异：导出 pHash 的 32x32 灰度输入。
        try:
            entry["phash_input_32"] = [
                int(v)
                for v in ref._load_image_array(path, (32, 32), "L").flatten().tolist()
            ]
        except Exception as exc:  # pragma: no cover - 损坏夹具才会走到
            entry["phash_input_error"] = f"{type(exc).__name__}: {exc}"
        images.append(entry)

    # 选一组可以覆盖不同格式/尺寸/近似程度的图片做两两对照。
    pair_names = [
        "grad_sunset.png", "grad_sunset_q90.jpg", "grad_sunset_q60.jpg",
        "grad_sunset_480.png", "grad_sunset_480_q80.jpg", "grad_sunset_bright_q90.jpg",
        "photo_like_1200.jpg", "photo_like_1200_q70.jpg", "photo_like_800.png",
        "photo_like_800_q85.jpg", "square_500.png", "square_500.webp",
        "square_500_lossless.webp", "square_500.bmp", "square_500.tiff",
        "noise_a.png", "noise_a_q95.jpg", "noise_changed.png",
        "gray_400.png", "gray_400.jpg", "rgba_320.png", "wide_900x300.jpg",
        "tall_300x900.png", "small_200.jpg", "tiny_16.png", "small_50.png",
    ]
    pair_names = [n for n in pair_names if (images_dir / n).exists()]
    thresholds = ref.Thresholds()
    pairs = []
    for i, a in enumerate(pair_names):
        for b in pair_names[i + 1:]:
            path_a, path_b = str(images_dir / a), str(images_dir / b)
            mean_ssim, min_ssim = ref._compute_ssim_full(path_a, path_b, thresholds.ssim_size)
            has_diff, max_area = ref._has_significant_local_diff(
                path_a, path_b, thresholds.local_diff_size,
                thresholds.local_pixel, thresholds.local_min_area,
            )
            is_dup, info = ref.is_truly_duplicate(path_a, path_b, thresholds)
            pairs.append({
                "a": a, "b": b,
                "mean_ssim": mean_ssim, "min_ssim": min_ssim,
                "max_area": max_area, "has_diff": has_diff,
                "is_duplicate": is_dup,
                "mean_pass": info["mean_pass"],
                "min_pass": info["min_pass"],
                "area_pass": info["area_pass"],
            })

    payload = {
        "generator": "tools/export_image_golden.py",
        "reference_root": REFERENCE_ROOT,
        "constants": {
            "max_hash_dim": ref.MAX_HASH_DIM,
            "large_image_pixel_threshold": ref.LARGE_IMAGE_PIXEL_THRESHOLD,
            "ssim_size": list(thresholds.ssim_size),
            "local_diff_size": list(thresholds.local_diff_size),
            "ssim_mean": thresholds.ssim_mean,
            "ssim_min": thresholds.ssim_min,
            "local_pixel": thresholds.local_pixel,
            "local_min_area": thresholds.local_min_area,
        },
        "images": images,
        "pairs": pairs,
    }
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(payload, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"fixtures: {len(images)} images, pairs: {len(pairs)} -> {output}")


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--images-dir", default=str(IMAGES_DIR))
    parser.add_argument("--output", default=str(OUTPUT))
    parser.add_argument("--skip-fixtures", action="store_true")
    args = parser.parse_args()
    images_dir = Path(args.images_dir)
    output = Path(args.output)
    if not args.skip_fixtures:
        build_fixtures(images_dir)
    export(images_dir, output)


if __name__ == "__main__":
    main()

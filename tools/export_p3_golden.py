"""导出 P3（图片查重）黄金样本：查重树、扫描结果、候选对、缓存与报告。

脚本顶部常量可直接改路径，也可用命令行参数覆盖：
    py -3.12 export_p3_golden.py [--tree DIR] [--output FILE]
"""

from __future__ import annotations

import argparse
import json
import os
import shutil
import sys
import tempfile
from pathlib import Path

REFERENCE_ROOT = r"D:\python-app\old_python"
GOLDEN_DIR = Path(r"D:\python-app\tests\golden")
IMAGES_DIR = GOLDEN_DIR / "images"
TREE_DIR = GOLDEN_DIR / "p3tree"
OUTPUT = GOLDEN_DIR / "p3_golden.json"

sys.path.insert(0, REFERENCE_ROOT)

from app.core import image_duplicate as ref  # noqa: E402

LAYOUT = {
    "A/grad_sunset.png": "grad_sunset.png",
    "A/grad_sunset_q90.jpg": "grad_sunset_q90.jpg",
    "A/photo_like_1200.jpg": "photo_like_1200.jpg",
    "A/square_500.png": "square_500.png",
    "A/noise_a.png": "noise_a.png",
    "A/gray_400.png": "gray_400.png",
    "A/sub/grad_sunset_480.png": "grad_sunset_480.png",
    "A/sub/photo_like_800.png": "photo_like_800.png",
    "A/sub/noise_changed.png": "noise_changed.png",
    "A/sub/small_200.jpg": "small_200.jpg",
    "B/grad_sunset.png": "grad_sunset.png",
    "B/photo_like_1200_q70.jpg": "photo_like_1200_q70.jpg",
    "B/square_500.webp": "square_500.webp",
    "B/noise_a_q95.jpg": "noise_a_q95.jpg",
    "B/gray_400.jpg": "gray_400.jpg",
    "B/deep/grad_sunset_q60.jpg": "grad_sunset_q60.jpg",
    "B/deep/grad_sunset_bright_q90.jpg": "grad_sunset_bright_q90.jpg",
    "B/deep/tiny_16.png": "tiny_16.png",
    "B/deep/rgba_320.png": "rgba_320.png",
}


def rel(path: str, base: Path) -> str:
    return str(Path(path).resolve().relative_to(base.resolve())).replace("\\", "/")


def build_tree(tree: Path) -> None:
    if tree.exists():
        shutil.rmtree(tree)
    for target_rel, source_name in LAYOUT.items():
        target = tree / target_rel
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(IMAGES_DIR / source_name, target)


def dump_scan(result: ref.ScanResult, tree: Path) -> dict:
    groups = []
    for group in result.groups:
        groups.append({
            "images": [
                {
                    "path": rel(im.path, tree),
                    "width": im.width,
                    "height": im.height,
                    "filesize": im.filesize,
                    "mtime_nonzero": bool(im.mtime),
                }
                for im in group.images
            ],
            "keep": group.keep,
            "mean_ssim": round(group.mean_ssim(), 9),
            "min_ssim": round(group.min_ssim(), 9),
            "max_area": group.max_area(),
            "diagnostics": sorted(
                [
                    {
                        "left": rel(d.left, tree),
                        "right": rel(d.right, tree),
                        "mean_pass": d.mean_pass,
                        "min_pass": d.min_pass,
                        "area_pass": d.area_pass,
                    }
                    for d in group.diagnostics
                ],
                key=lambda x: (x["left"], x["right"]),
            ),
        })
    return {
        "groups": groups,
        "folder_stats": [
            {
                "path": rel(s.path, tree),
                "label": s.label,
                "total": s.total,
                "duplicated": s.duplicated,
            }
            for s in result.folder_stats
        ],
        "folder_summary": result.folder_summary,
        "folder_scope": result.folder_scope,
        "folder_duplicates": {
            rel(key, tree): sorted(rel(p, tree) for p in values)
            for key, values in sorted(result.folder_duplicates.items())
        },
        "path_to_stat": {
            rel(path, tree): (
                None
                if stat is None
                else {"path": rel(stat.path, tree), "label": stat.label}
            )
            for path, stat in sorted(result.path_to_stat.items())
        },
        "roots": [rel(r, tree) for r in result.roots],
        "total_files": result.total_files,
        "cache_hits": result.cache_hits,
        "computed": result.computed,
        "candidate_pairs": result.candidate_pairs,
        "filtered_pairs": result.filtered_pairs,
        "confirmed_pairs": result.confirmed_pairs,
        "warning_total": result.warning_total,
        "error": result.error,
        "cancelled": result.cancelled,
    }


def meta_json(meta: dict) -> dict:
    return {
        "phash": meta["phash"],
        "dhash": meta["dhash"],
        "whash": meta["whash"],
        "colorhash": meta["colorhash"],
        "width": int(meta["width"]),
        "height": int(meta["height"]),
        "filesize": int(meta["filesize"]),
    }


def export_cache_scenarios() -> dict:
    scenes: dict = {}
    tmp = Path(tempfile.mkdtemp(prefix="sakura-p3-cache-"))
    try:
        cache_path = tmp / "image_hashes.json"
    finally:
        pass
    base = {
        "phash": "0123456789abcdef",
        "dhash": "fedcba9876543210",
        "whash": "0011223344556677",
        "colorhash": "8899aabbccddeef",
    }
    metas = {}
    for index in range(1, 5):
        meta = dict(base)
        meta["phash"] = f"{index:016x}"
        meta["width"] = 100 * index
        meta["height"] = 50 * index
        meta["filesize"] = 1000 * index
        metas[index] = meta
    c = ref.HashCache(str(cache_path), limit=2)
    c.put("k1", metas[1])
    c.put("k2", metas[2])
    c.put("k1", metas[3])  # 命中/覆盖后移到末尾
    hit = c.get("k1")
    c.put("k3", metas[4])
    before_trim_count = len(c)
    save_ok = c.save()
    saved_text = cache_path.read_text(encoding="utf-8") if cache_path.exists() else ""
    reloaded = ref.HashCache(str(cache_path), limit=2)
    reloaded.load()
    scenes["lru_save"] = {
        "hit_phash": hit["phash"] if hit else None,
        "before_trim_count": before_trim_count,
        "save_ok": save_ok,
        "saved_text": saved_text,
        "reloaded_keys": list(reloaded._entries.keys()),
    }

    # 旧格式（顶层直接是 key -> entry）
    legacy_path = tmp / "legacy.json"
    legacy_payload = {
        "kA": metas[1],
        "kB": {"phash": "x"},  # 缺字段，加载时忽略
        "kC": metas[2],
    }
    legacy_path.write_text(json.dumps(legacy_payload, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    legacy = ref.HashCache(str(legacy_path), limit=10)
    legacy.load()
    scenes["legacy"] = {"keys": list(legacy._entries.keys())}

    # 版本不匹配
    mismatch_path = tmp / "mismatch.json"
    mismatch_path.write_text(json.dumps({"version": 99, "entries": {"kA": metas[1]}}), encoding="utf-8")
    mismatch = ref.HashCache(str(mismatch_path), limit=10)
    mismatch.load()
    scenes["version_mismatch"] = {"keys": list(mismatch._entries.keys())}

    # 损坏 JSON
    broken_path = tmp / "broken.json"
    broken_path.write_text("{bad", encoding="utf-8")
    broken = ref.HashCache(str(broken_path), limit=10)
    broken.load()
    scenes["broken"] = {"keys": list(broken._entries.keys())}

    # 清空
    scenes["clear"] = {"ok": reloaded.clear(), "exists_after": cache_path.exists(), "count": len(reloaded)}
    shutil.rmtree(tmp, ignore_errors=True)
    return scenes


def export_meta(images_dir: Path) -> dict:
    names = sorted(p.name for p in images_dir.iterdir() if p.is_file())
    metas: dict = {}
    for name in names:
        path = str(images_dir / name)
        meta, _notes = ref.compute_hash(path)
        if meta is None:
            continue
        metas[name] = {"meta": meta_json(meta)}
    return {"names": names, "metas": metas}


def export_pairs(images_dir: Path, metas: dict) -> list:
    path_meta = {
        str(images_dir / name): data["meta"]
        for name, data in metas.items()
    }
    scenarios = []
    for p_tol, f_tol in ((0, 2), (2, 2), (2, 0), (7, 2), (1, 1)):
        filtered, bucket_count, truncated = ref.build_candidate_pairs(path_meta, p_tol, f_tol)
        scenarios.append({
            "phash_tolerance": p_tol,
            "fine_tolerance": f_tol,
            "bucket_pairs": bucket_count,
            "truncated": truncated,
            "pairs": sorted(
                [Path(a).name, Path(b).name] for a, b in filtered
            ),
        })
    return scenarios


def export_report(groups: list, tree: Path) -> dict:
    rows = ref.build_report_rows(groups)
    mapped = []
    for row in rows:
        mapped.append({
            "group": row["group"],
            "role": row["role"],
            "path": rel(row["path"], tree),
            "resolution": row["resolution"],
            "width": row["width"],
            "height": row["height"],
            "size_bytes": row["size_bytes"],
            "size": row["size"],
            "modified": row["modified"],
            "mean_ssim": row["mean_ssim"],
            "min_ssim": row["min_ssim"],
            "max_diff_area": row["max_diff_area"],
            "keep_path": rel(row["keep_path"], tree) if row["keep_path"] else "",
        })
    tmp = Path(tempfile.mkdtemp(prefix="sakura-p3-report-"))
    csv_path = tmp / "report.csv"
    json_path = tmp / "report.json"
    ref.export_report(groups, str(csv_path))
    ref.export_report(groups, str(json_path))
    csv_text = csv_path.read_text(encoding="utf-8-sig")
    json_payload = json.loads(json_path.read_text(encoding="utf-8"))
    json_payload.pop("generated_at", None)
    shutil.rmtree(tmp, ignore_errors=True)
    return {
        "rows": mapped,
        "csv_text": csv_text.replace("\r\n", "\n"),
        "json_items": json_payload,
    }


def export(tree: Path) -> dict:
    build_tree(tree)
    thresholds = ref.Thresholds()
    config_two = ref.ScanConfig(
        folder_a=str(tree / "A"),
        folder_b=str(tree / "B"),
        recursive=True,
        workers=1,
        use_cache=False,
    )
    two = ref.run_scan(config_two)
    config_single = ref.ScanConfig(
        folder_a=str(tree / "A"),
        folder_b="",
        recursive=True,
        workers=1,
        use_cache=False,
    )
    single = ref.run_scan(config_single)

    cache_keys = []
    for name in ("A/grad_sunset.png", "B/noise_a_q95.jpg", "A/sub/small_200.jpg"):
        path = str(tree / name)
        stat = os.stat(path)
        cache_keys.append({
            "path": name,
            "size": stat.st_size,
            "mtime_repr": repr(stat.st_mtime),
            "key": ref.HashCache.make_key(path, stat),
        })

    image_meta = export_meta(IMAGES_DIR)
    size_cases = [0, 1, 1023, 1024, 1536, 10 * 1024 * 1024 + 12345, 5 * 1024 ** 3]
    size_formatted = [[v, ref.format_size(v)] for v in size_cases]
    ext_cases = [
        ["", ".jpg .jpeg .png .bmp .webp .tiff"],
        [".JPG, png;gif", ".jpg, .png, .gif"],
        ["jpeg .TIFF", ".jpeg, .tiff"],
    ]
    ext_formatted = [[text, sorted(ref.parse_extensions(text))] for text, _ in ext_cases]

    return {
        "generator": "tools/export_p3_golden.py",
        "tree": str(tree),
        "thresholds": {
            "ssim_mean": thresholds.ssim_mean,
            "ssim_min": thresholds.ssim_min,
            "local_pixel": thresholds.local_pixel,
            "local_min_area": thresholds.local_min_area,
        },
        "two_folder": dump_scan(two, tree),
        "single_folder": dump_scan(single, tree),
        "report_two": export_report(two.groups, tree),
        "cache": export_cache_scenarios(),
        "cache_keys": cache_keys,
        "meta": image_meta,
        "pair_scenarios": export_pairs(IMAGES_DIR, image_meta["metas"]),
        "format_size": size_formatted,
        "parse_extensions": ext_formatted,
    }


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--tree", default=str(TREE_DIR))
    parser.add_argument("--output", default=str(OUTPUT))
    args = parser.parse_args()
    payload = export(Path(args.tree))
    output = Path(args.output)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(payload, ensure_ascii=False, indent=1), encoding="utf-8")
    print(
        f"tree={args.tree} two_groups={len(payload['two_folder']['groups'])} "
        f"single_groups={len(payload['single_folder']['groups'])} -> {output}"
    )


if __name__ == "__main__":
    main()

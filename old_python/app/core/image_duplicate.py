"""图片：重复图片查找的核心算法与哈希缓存。

纯 Python 模块，不依赖 Qt，便于脱离界面做断言测试。图像处理依赖
（Pillow / numpy / scipy / scikit-image / ImageHash / PyWavelets）按需惰性
加载，避免拖慢应用启动；缺失时由 ``MissingDependency`` 给出可安装的提示。

判定流程与参考脚本一致，共三层：
1. pHash 分桶，同桶两两组成候选对；
2. dHash / wHash / colorHash 必须全部相同；
3. 组合判定：平均 SSIM >= 阈值、局部最小 SSIM >= 阈值、
   最大连通局部差异区域 < 阈值。
"""

from __future__ import annotations

import csv
import json
import os
import re
import time
from datetime import datetime
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor, as_completed
from dataclasses import dataclass, field
from pathlib import Path
from threading import Lock
from typing import Callable

IMAGE_EXTENSIONS = frozenset(
    {".jpg", ".jpeg", ".png", ".bmp", ".webp", ".tiff"}
)
DEFAULT_EXTENSIONS_TEXT = ".jpg .jpeg .png .bmp .webp .tiff"
CACHE_FILENAME = "image_hashes.json"
CACHE_VERSION = 1
CACHE_LIMIT = 200_000

LARGE_IMAGE_PIXEL_THRESHOLD = 50_000_000
MAX_HASH_DIM = 1024
MAX_BUCKET_PAIRS = 500_000
MAX_WARNINGS = 200
MAX_HASH_TOLERANCE = 7  # 分段索引最多 8 段，保证鸽巢原理成立

_HEAVY: dict | None = None
_HEAVY_LOCK = Lock()


class MissingDependency(RuntimeError):
    """缺少图像处理依赖。"""


def _heavy() -> dict:
    """惰性加载重依赖（只在真正开始查重时执行一次）。"""
    global _HEAVY
    if _HEAVY is None:
        with _HEAVY_LOCK:
            if _HEAVY is None:
                try:
                    import imagehash
                    import numpy as np
                    from PIL import Image
                    from scipy import ndimage
                    from skimage.metrics import structural_similarity
                except ImportError as exc:
                    raise MissingDependency(str(exc)) from exc
                Image.MAX_IMAGE_PIXELS = 200_000_000
                _HEAVY = {
                    "imagehash": imagehash,
                    "np": np,
                    "Image": Image,
                    "ndimage": ndimage,
                    "ssim": structural_similarity,
                }
    return _HEAVY


# ============================================================
# 数据结构
# ============================================================
@dataclass(frozen=True)
class Thresholds:
    ssim_mean: float = 0.99
    ssim_min: float = 0.85
    local_pixel: int = 10
    local_min_area: int = 80
    ssim_size: tuple[int, int] = (256, 256)
    local_diff_size: tuple[int, int] = (1024, 1024)
    # 前两层的汉明距离容差：0 = 哈希必须完全相等（与参考脚本一致）。
    # fine_tolerance 同时作用于 dHash / wHash / colorHash 三项。
    phash_tolerance: int = 2
    fine_tolerance: int = 2


@dataclass
class ScanConfig:
    folder_a: str = ""
    folder_b: str = ""
    recursive: bool = True
    extensions: frozenset[str] = IMAGE_EXTENSIONS
    workers: int = 8
    use_cache: bool = True
    cache_path: str = ""
    cache_limit: int = CACHE_LIMIT
    thresholds: Thresholds = field(default_factory=Thresholds)


@dataclass(frozen=True)
class ImageInfo:
    path: str
    width: int = 0
    height: int = 0
    filesize: int = 0
    mtime: float = 0.0

    @property
    def pixels(self) -> int:
        return self.width * self.height


@dataclass(frozen=True)
class PairDiagnostic:
    left: str
    right: str
    mean_ssim: float
    min_ssim: float
    max_area: int
    mean_pass: bool
    min_pass: bool
    area_pass: bool


@dataclass
class DuplicateGroup:
    """一组重复图片。images[keep] 是建议保留的一张，其余为建议删除项。"""

    images: list[ImageInfo] = field(default_factory=list)
    keep: int = 0
    diagnostics: list[PairDiagnostic] = field(default_factory=list)

    @property
    def keep_image(self) -> ImageInfo | None:
        if 0 <= self.keep < len(self.images):
            return self.images[self.keep]
        return None

    def duplicates(self) -> list[ImageInfo]:
        return [
            image
            for index, image in enumerate(self.images)
            if index != self.keep
        ]

    def mean_ssim(self) -> float:
        if not self.diagnostics:
            return 0.0
        return sum(d.mean_ssim for d in self.diagnostics) / len(
            self.diagnostics
        )

    def min_ssim(self) -> float:
        if not self.diagnostics:
            return 0.0
        return min(d.min_ssim for d in self.diagnostics)

    def max_area(self) -> int:
        if not self.diagnostics:
            return 0
        return max(d.max_area for d in self.diagnostics)


@dataclass(frozen=True)
class FolderStat:
    """一个文件夹（根目录或一级子目录）的图片重复分布统计。"""

    path: str
    label: str
    total: int
    duplicated: int  # 与其它文件夹存在重复的图片数

    @property
    def ratio(self) -> float:
        return self.duplicated / self.total if self.total else 0.0


@dataclass
class ScanResult:
    groups: list[DuplicateGroup] = field(default_factory=list)
    folder_stats: list[FolderStat] = field(default_factory=list)
    folder_summary: str = ""
    folder_scope: str = ""  # roots（两个根目录）或 subdirs（一级子目录）
    path_to_stat: dict[str, FolderStat | None] = field(default_factory=dict)
    # 本次扫描的根目录，用于清理后判断空目录可以回溯到哪一层
    roots: list[str] = field(default_factory=list)
    # 分组 key -> 该文件夹内「已在对面存在」的图片路径，供按文件夹批量清理
    folder_duplicates: dict[str, list[str]] = field(default_factory=dict)
    total_files: int = 0
    cache_hits: int = 0
    computed: int = 0
    candidate_pairs: int = 0
    filtered_pairs: int = 0
    confirmed_pairs: int = 0
    warnings: list[str] = field(default_factory=list)
    warning_total: int = 0
    error: str = ""
    cancelled: bool = False
    elapsed: float = 0.0


# ============================================================
# 缓存
# ============================================================
class HashCache:
    """哈希缓存：path+大小+mtime 为键，JSON 文件原子写入、LRU 淘汰。

    同时兼容参考脚本的旧格式（顶层直接是 ``key -> hash`` 的字典）。
    """

    REQUIRED = (
        "phash", "dhash", "whash", "colorhash",
        "width", "height", "filesize",
    )

    def __init__(self, path: str = "", limit: int = CACHE_LIMIT) -> None:
        self.path = Path(path) if path else None
        self.limit = max(1, int(limit))
        self._entries: dict[str, dict] = {}

    @staticmethod
    def make_key(path: str, stat: os.stat_result) -> str:
        return f"{path}_{stat.st_size}_{stat.st_mtime}"

    @classmethod
    def is_valid(cls, entry: object) -> bool:
        return isinstance(entry, dict) and all(
            key in entry for key in cls.REQUIRED
        )

    def load(self) -> None:
        self._entries = {}
        if self.path is None or not self.path.is_file():
            return
        try:
            data = json.loads(self.path.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            return
        if not isinstance(data, dict):
            return
        if "version" in data:
            if data.get("version") != CACHE_VERSION:
                return
            raw = data.get("entries", {})
        else:
            raw = data
        if isinstance(raw, dict):
            self._entries = {
                key: value
                for key, value in raw.items()
                if self.is_valid(value)
            }

    def get(self, key: str) -> dict | None:
        value = self._entries.get(key)
        if value is None:
            return None
        # 命中后移到末尾，实现简易 LRU
        self._entries[key] = self._entries.pop(key)
        return value

    def put(self, key: str, value: dict) -> None:
        self._entries.pop(key, None)
        self._entries[key] = value

    def save(self) -> bool:
        if self.path is None:
            return False
        entries = self._entries
        if len(entries) > self.limit:
            keys = list(entries)[-self.limit:]
            entries = {key: entries[key] for key in keys}
        payload = {"version": CACHE_VERSION, "entries": entries}
        tmp = self.path.with_name(self.path.name + ".tmp")
        try:
            self.path.parent.mkdir(parents=True, exist_ok=True)
            with tmp.open("w", encoding="utf-8") as handle:
                json.dump(
                    payload, handle, ensure_ascii=False,
                    separators=(",", ":"),
                )
            os.replace(tmp, self.path)
            self._entries = entries
            return True
        except (OSError, TypeError, ValueError):
            try:
                tmp.unlink(missing_ok=True)
            except OSError:
                pass
            return False

    def clear(self) -> bool:
        self._entries = {}
        if self.path is None:
            return True
        try:
            self.path.unlink(missing_ok=True)
            return True
        except OSError:
            return False

    def __len__(self) -> int:
        return len(self._entries)


# ============================================================
# 工具
# ============================================================
def parse_extensions(text: str) -> frozenset[str]:
    """把界面输入解析成扩展名集合；空输入回退到默认集合。"""
    result: set[str] = set()
    for token in re.split(r"[,;\s]+", text.strip()):
        if not token:
            continue
        token = token.lower()
        if not token.startswith("."):
            token = "." + token
        result.add(token)
    return frozenset(result) or IMAGE_EXTENSIONS


def format_size(size: int) -> str:
    value = float(max(0, int(size)))
    for unit in ("B", "KB", "MB", "GB"):
        if value < 1024 or unit == "GB":
            if unit == "B":
                return f"{int(value)} B"
            return f"{value:.1f} {unit}"
        value /= 1024
    return f"{value:.1f} GB"


_DRIVE_REMOTE = 4


def is_network_path(path: str) -> bool:
    """判断文件是否位于网络位置（UNC 路径或映射网络驱动器）。

    Windows 回收站是每本地卷的机制，网络共享上没有回收站；这类路径不能
    依赖 ``QFile.moveToTrash()`` 的返回值判断是否真的可恢复。
    """
    text = str(path).replace("/", "\\")
    upper = text.upper()
    if upper.startswith("\\\\?\\UNC\\"):
        return True
    if text.startswith("\\\\") and not upper.startswith("\\\\?\\"):
        return True
    if os.name == "nt" and len(text) >= 2 and text[1] == ":":
        try:
            import ctypes

            return (
                ctypes.windll.kernel32.GetDriveTypeW(text[:3])
                == _DRIVE_REMOTE
            )
        except Exception:
            return False
    return False


def delete_permanently(path: str) -> tuple[bool, str]:
    """永久删除单个文件（网络位置专用）；返回 (是否成功, 失败原因)。

    先直接删，遇到只读 / 占用时去掉只读属性并重试，与参考脚本一致。
    """
    import stat as stat_module

    last_error = ""
    for attempt in range(3):
        try:
            os.remove(path)
            return True, ""
        except OSError as exc:
            last_error = str(exc)
            try:
                os.chmod(path, stat_module.S_IWRITE)
            except OSError:
                pass
            if attempt < 2:
                time.sleep(0.3)
    return False, last_error


def _is_really_empty(folder: str) -> bool:
    """目录里既没有文件也没有子目录。"""
    try:
        with os.scandir(folder) as entries:
            return next(entries, None) is None
    except OSError:
        return False


def remove_empty_dirs(paths: list[str], roots: list[str] | None = None) -> list[str]:
    """删除因清理而变空的目录，返回被删除的目录列表。

    ``paths`` 是刚被删除的文件路径；从它们的父目录开始向上回溯，只有
    「完全没有内容」（没有文件、没有子目录）的目录才会被移除。``roots``
    是本次扫描的根目录，根目录及其上层目录一律不动，避免把用户选择的
    文件夹本身删掉。
    """
    stops = {
        os.path.normcase(os.path.abspath(root))
        for root in (roots or [])
        if str(root).strip()
    }
    if not stops:
        # 没有扫描根目录作边界时不动目录，避免一路回溯到盘符根
        return []
    removed: list[str] = []
    seen: set[str] = set()
    for path in paths:
        folder = os.path.dirname(os.path.abspath(path))
        while True:
            key = os.path.normcase(folder)
            if key in stops or key in seen:
                break
            seen.add(key)
            if not os.path.isdir(folder) or not _is_really_empty(folder):
                break
            try:
                os.rmdir(folder)
            except OSError:
                break
            removed.append(folder)
            parent = os.path.dirname(folder)
            if parent == folder:
                break
            folder = parent
    return removed


def collect_images(
    root: str, recursive: bool, extensions: frozenset[str]
) -> list[str]:
    path = Path(root)
    iterator = path.rglob("*") if recursive else path.glob("*")
    files: list[str] = []
    for candidate in iterator:
        try:
            if candidate.is_file() and candidate.suffix.lower() in extensions:
                files.append(str(candidate))
        except OSError:
            continue
    return files


def _load_image_array(path: str, size: tuple[int, int], mode: str = "L"):
    heavy = _heavy()
    with heavy["Image"].open(path) as image:
        image.load()
        image = image.convert(mode)
        image = image.resize(size, heavy["Image"].Resampling.LANCZOS)
        return heavy["np"].array(image)


# ============================================================
# 三层判定
# ============================================================
def compute_hash(path: str) -> tuple[dict | None, list[str]]:
    """计算单张图片的四类哈希与元信息；失败返回 (None, 警告列表)。"""
    heavy = _heavy()
    Image = heavy["Image"]
    imagehash = heavy["imagehash"]
    notes: list[str] = []

    try:
        stat = os.stat(path)
        if stat.st_size < 100:
            return None, notes

        with Image.open(path) as image:
            image.draft("RGB", (512, 512))
            image.load()

            total_px = image.width * image.height
            if total_px > LARGE_IMAGE_PIXEL_THRESHOLD:
                notes.append(
                    f"超大图 {image.width}×{image.height} "
                    f"({total_px / 1e6:.1f}M 像素)"
                )
            orig_w, orig_h = image.width, image.height
            if image.width > MAX_HASH_DIM or image.height > MAX_HASH_DIM:
                image.thumbnail(
                    (MAX_HASH_DIM, MAX_HASH_DIM),
                    Image.Resampling.LANCZOS,
                )
            image = image.convert("RGB")
            meta = {
                "phash": str(imagehash.phash(image)),
                "dhash": str(imagehash.dhash(image)),
                "whash": str(imagehash.whash(image)),
                "colorhash": str(imagehash.colorhash(image)),
                "width": orig_w,
                "height": orig_h,
                "filesize": stat.st_size,
            }
        return meta, notes
    except Exception as exc:  # 损坏图 / 超大图 / 权限问题统一记为警告
        return None, [f"读取失败：{type(exc).__name__}: {exc}"]


def _compute_ssim_full(
    path1: str, path2: str, size: tuple[int, int]
) -> tuple[float, float]:
    heavy = _heavy()
    try:
        a = _load_image_array(path1, size, "L")
        b = _load_image_array(path2, size, "L")
        score, ssim_map = heavy["ssim"](a, b, full=True)
        return float(score), float(ssim_map.min())
    except Exception:
        return 0.0, 0.0


def _has_significant_local_diff(
    path1: str,
    path2: str,
    size: tuple[int, int],
    pixel_threshold: int,
    min_region_area: int,
) -> tuple[bool, int]:
    heavy = _heavy()
    np = heavy["np"]
    try:
        a = _load_image_array(path1, size, "L").astype(np.int16)
        b = _load_image_array(path2, size, "L").astype(np.int16)
        binary = np.abs(a - b) > pixel_threshold
        if not binary.any():
            return False, 0
        labeled, num = heavy["ndimage"].label(
            binary, structure=np.ones((3, 3))
        )
        if num == 0:
            return False, 0
        sizes = heavy["ndimage"].sum(binary, labeled, range(1, num + 1))
        max_area = int(sizes.max())
        return max_area >= min_region_area, max_area
    except Exception:
        return False, 0


def is_truly_duplicate(
    path1: str, path2: str, thresholds: Thresholds
) -> tuple[bool, dict]:
    mean_score, min_score = _compute_ssim_full(
        path1, path2, thresholds.ssim_size
    )
    has_diff, max_area = _has_significant_local_diff(
        path1,
        path2,
        thresholds.local_diff_size,
        thresholds.local_pixel,
        thresholds.local_min_area,
    )
    info = {
        "mean_ssim": mean_score,
        "min_ssim": min_score,
        "max_area": max_area,
        "mean_pass": mean_score >= thresholds.ssim_mean,
        "min_pass": min_score >= thresholds.ssim_min,
        "area_pass": not has_diff,
    }
    is_dup = info["mean_pass"] and info["min_pass"] and info["area_pass"]
    return is_dup, info


def check_pair(
    pair: tuple[str, str], thresholds: Thresholds
) -> tuple[str, str, bool, dict]:
    p1, p2 = pair
    try:
        is_dup, info = is_truly_duplicate(p1, p2, thresholds)
        return p1, p2, is_dup, info
    except Exception:
        return p1, p2, False, {}


def hash_distance(left: str, right: str) -> int:
    """两个十六进制感知哈希之间的汉明距离；非法输入退化为相等比较。"""
    a, b = str(left or ""), str(right or "")
    length = max(len(a), len(b))
    a, b = a.rjust(length, "0"), b.rjust(length, "0")
    try:
        return sum(
            bin(int(x, 16) ^ int(y, 16)).count("1") for x, y in zip(a, b)
        )
    except ValueError:
        return 0 if a == b else length * 4


def _segment_keys(phash: str, segments: int) -> list[tuple[int, str]]:
    """把 pHash 切成若干段，返回 (段序号, 段内容) 作为索引键。"""
    text = (phash or "").rjust(16, "0")
    bounds = [round(i * len(text) / segments) for i in range(segments + 1)]
    return [
        (index, text[bounds[index]:bounds[index + 1]])
        for index in range(segments)
    ]


def build_candidate_pairs(
    meta_by_path: dict[str, dict],
    phash_tolerance: int = 2,
    fine_tolerance: int = 2,
) -> tuple[list[tuple[str, str]], int, bool]:
    """第一层 pHash 近似检索 + 第二层精细过滤。

    ``phash_tolerance=0`` 时退回精确分桶（与参考脚本一致）；大于 0 时按
    鸽巢原理把 64 位 pHash 切成 ``容差+1`` 段建索引——汉明距离不超过容差的
    两张图至少有一段完全相同，因此不会漏对，也不必全表两两比较。
    第二层 dHash / wHash / colorHash 三项都允许 ``fine_tolerance`` 位差异，
    第三层 SSIM 继续严格把关。
    """
    p_tol = max(0, min(MAX_HASH_TOLERANCE, int(phash_tolerance)))
    f_tol = max(0, int(fine_tolerance))

    buckets: dict[tuple, list[str]] = defaultdict(list)
    if p_tol == 0:
        for path, meta in meta_by_path.items():
            buckets[("exact", meta["phash"])].append(path)
    else:
        segments = p_tol + 1
        for path, meta in meta_by_path.items():
            for key in _segment_keys(meta["phash"], segments):
                buckets[key].append(path)

    pairs: set[tuple[str, str]] = set()
    truncated = False
    for paths in buckets.values():
        if len(paths) < 2:
            continue
        paths = sorted(paths)
        for i in range(len(paths)):
            for j in range(i + 1, len(paths)):
                if len(pairs) >= MAX_BUCKET_PAIRS:
                    truncated = True
                    break
                pairs.add((paths[i], paths[j]))
            if truncated:
                break
        if truncated:
            break

    filtered: list[tuple[str, str]] = []
    for p1, p2 in sorted(pairs):
        h1, h2 = meta_by_path.get(p1), meta_by_path.get(p2)
        if h1 is None or h2 is None:
            continue
        if p_tol and hash_distance(h1["phash"], h2["phash"]) > p_tol:
            continue
        same = (
            h1["dhash"] == h2["dhash"]
            and h1["whash"] == h2["whash"]
            and h1["colorhash"] == h2["colorhash"]
        )
        if not same:
            # 完全相同走快速路径，只有存在差异时才计算汉明距离
            if (
                hash_distance(h1["dhash"], h2["dhash"]) > f_tol
                or hash_distance(h1["whash"], h2["whash"]) > f_tol
                or hash_distance(h1["colorhash"], h2["colorhash"]) > f_tol
            ):
                continue
        filtered.append((p1, p2))
    return filtered, len(pairs), truncated


def lowest_quality_index(images: list[ImageInfo]) -> int:
    """画质最低的图片索引：文件体积小者优先，体积相同再比像素数。"""
    if not images:
        return -1
    return min(
        range(len(images)),
        key=lambda i: (images[i].filesize, images[i].pixels, images[i].path),
    )


def build_groups(
    confirmed: list[tuple[str, str, dict]],
    infos: dict[str, ImageInfo],
) -> list[DuplicateGroup]:
    """把确认的重复对合并成连通分量，避免同一张图被多次建议删除。"""
    parent: dict[str, str] = {}

    def find(path: str) -> str:
        parent.setdefault(path, path)
        root = path
        while parent[root] != root:
            root = parent[root]
        while parent[path] != root:
            parent[path], path = root, parent[path]
        return root

    def union(a: str, b: str) -> None:
        ra, rb = find(a), find(b)
        if ra != rb:
            parent[rb] = ra

    diagnostics: list[PairDiagnostic] = []
    for p1, p2, info in confirmed:
        union(p1, p2)
        diagnostics.append(
            PairDiagnostic(
                left=p1,
                right=p2,
                mean_ssim=float(info.get("mean_ssim", 0.0)),
                min_ssim=float(info.get("min_ssim", 0.0)),
                max_area=int(info.get("max_area", 0)),
                mean_pass=bool(info.get("mean_pass", True)),
                min_pass=bool(info.get("min_pass", True)),
                area_pass=bool(info.get("area_pass", True)),
            )
        )

    clusters: dict[str, list[str]] = defaultdict(list)
    for path in list(parent):
        clusters[find(path)].append(path)

    groups: list[DuplicateGroup] = []
    for paths in clusters.values():
        if len(paths) < 2:
            continue
        path_set = set(paths)
        images = [infos[p] for p in paths if p in infos]
        if len(images) < 2:
            continue
        # 画质优先：文件体积大的保留，体积相同再比像素数，最后按路径稳定排序
        images.sort(key=lambda im: (-im.filesize, -im.pixels, im.path))
        group_diags = [
            diag
            for diag in diagnostics
            if diag.left in path_set and diag.right in path_set
        ]
        groups.append(
            DuplicateGroup(images=images, keep=0, diagnostics=group_diags)
        )

    groups.sort(key=lambda group: (-len(group.images), group.images[0].path))
    return groups


def build_folder_stats(
    files: list[str],
    groups: list[DuplicateGroup],
    folder_a: str,
    folder_b: str = "",
) -> tuple[
    list[FolderStat],
    str,
    str,
    dict[str, FolderStat | None],
    dict[str, list[str]],
]:
    """统计文件夹之间的包含关系，帮助判断该往哪个方向合并。

    两文件夹模式按主 / 对比根目录分组；单文件夹模式按一级子目录分组。
    duplicated 指「同一重复组里存在另一个分组的图片」的文件数。
    """
    root_a = os.path.normcase(os.path.abspath(folder_a))
    root_b = (
        os.path.normcase(os.path.abspath(folder_b))
        if folder_b.strip()
        else ""
    )
    scope = "roots" if root_b else "subdirs"

    def key_of(path: str) -> str:
        normalized = os.path.normcase(os.path.abspath(path))
        if root_b:
            if normalized == root_b or normalized.startswith(root_b + os.sep):
                return root_b
            return root_a
        try:
            parts = Path(path).relative_to(root_a).parts
        except ValueError:
            return root_a
        if len(parts) >= 2:
            return os.path.normcase(
                os.path.abspath(os.path.join(root_a, parts[0]))
            )
        return root_a

    totals: dict[str, int] = defaultdict(int)
    for path in files:
        totals[key_of(path)] += 1

    cross_paths: set[str] = set()
    for group in groups:
        paths = [image.path for image in group.images]
        keys = {path: key_of(path) for path in paths}
        for path in paths:
            if any(
                keys[other] != keys[path]
                for other in paths
                if other != path
            ):
                cross_paths.add(path)

    duplicated: dict[str, int] = defaultdict(int)
    for path in cross_paths:
        duplicated[key_of(path)] += 1

    # 每个文件夹里「已在对面存在」的具体文件，按路径排序保证结果稳定
    folder_duplicates: dict[str, list[str]] = defaultdict(list)
    for path in sorted(cross_paths):
        folder_duplicates[key_of(path)].append(path)

    def label_of(key: str) -> str:
        name = Path(key).name or key
        if root_b:
            if key == root_a:
                return f"主文件夹 · {name}"
            if key == root_b:
                return f"对比文件夹 · {name}"
        elif key == root_a:
            return "根目录"
        return name

    stats = [
        FolderStat(
            path=key,
            label=label_of(key),
            total=count,
            duplicated=duplicated.get(key, 0),
        )
        for key, count in totals.items()
    ]
    stats.sort(key=lambda item: (-item.total, item.path))
    by_key = {item.path: item for item in stats}

    def percent(item: FolderStat) -> str:
        return f"{item.ratio * 100:.0f}%"

    summary = ""
    if stats:
        if root_b:
            stat_a, stat_b = by_key.get(root_a), by_key.get(root_b)
            name_a = Path(root_a).name or root_a
            name_b = Path(root_b).name or root_b
            pieces = []
            if stat_a:
                pieces.append(
                    f"主文件夹「{name_a}」共 {stat_a.total} 张图片 / "
                    f"{stat_a.duplicated} 张存在于另一文件夹"
                    f"（{percent(stat_a)}）"
                )
            if stat_b:
                pieces.append(
                    f"对比文件夹「{name_b}」共 {stat_b.total} 张图片 / "
                    f"{stat_b.duplicated} 张存在于另一文件夹"
                    f"（{percent(stat_b)}）"
                )
            summary = "；".join(pieces) + "。"
            if stat_a and stat_b:
                ratio_a, ratio_b = stat_a.ratio, stat_b.ratio
                if ratio_b >= 0.8 and ratio_b - ratio_a >= 0.1:
                    summary += (
                        f" → 对比文件夹「{name_b}」的内容基本都能在主文件夹"
                        f"中找到，更像子集，建议以「{name_a}」为准合并。"
                    )
                elif ratio_a >= 0.8 and ratio_a - ratio_b >= 0.1:
                    summary += (
                        f" → 主文件夹「{name_a}」的内容基本都能在对比文件夹"
                        f"中找到，更像子集，建议以「{name_b}」为准合并。"
                    )
                else:
                    summary += (
                        " → 两边各有独立内容，不构成明显子集关系，"
                        "建议逐组核对后再合并。"
                    )
        else:
            pieces = [
                f"「{item.label}」共 {item.total} 张 / "
                f"{item.duplicated} 张存在于其它目录（{percent(item)}）"
                for item in stats[:4]
            ]
            summary = "；".join(pieces)
            if len(stats) > 4:
                summary += f"…… 共 {len(stats)} 个目录"
            summary += "。"
            best = max(stats, key=lambda item: item.ratio)
            if best.duplicated:
                summary += (
                    f" → 「{best.label}」被包含比例最高"
                    f"（{percent(best)}），合并时优先保留其它目录。"
                )
            else:
                summary += " → 各目录之间未发现跨目录重复。"

    path_to_stat = {path: by_key.get(key_of(path)) for path in files}
    return stats, summary, scope, path_to_stat, dict(folder_duplicates)


# ============================================================
# 扫描流水线
# ============================================================
def run_scan(
    config: ScanConfig,
    on_stage: Callable[[str, int, int], None] | None = None,
    is_cancelled: Callable[[], bool] | None = None,
) -> ScanResult:
    """执行完整查重。GUI 侧把 on_stage / is_cancelled 接到信号即可。"""
    started = time.monotonic()
    result = ScanResult()

    def report(stage: str, done: int, total: int) -> None:
        if on_stage is not None:
            on_stage(stage, done, total)

    def cancelled() -> bool:
        return bool(is_cancelled and is_cancelled())

    def add_warning(message: str) -> None:
        result.warning_total += 1
        if len(result.warnings) < MAX_WARNINGS:
            result.warnings.append(message)

    try:
        _heavy()
    except MissingDependency as exc:
        result.error = (
            f"缺少图像处理依赖：{exc}。请执行 pip install -r requirements.txt"
        )
        return result

    roots = [config.folder_a.strip()]
    if config.folder_b.strip():
        roots.append(config.folder_b.strip())
    for root in roots:
        if not root or not Path(root).is_dir():
            result.error = f"文件夹不存在：{root or '（未选择）'}"
            return result
    result.roots = [os.path.abspath(root) for root in roots if root]

    report("扫描文件", 0, 0)
    files: list[str] = []
    seen: set[str] = set()
    for root in roots:
        for file_path in collect_images(
            root, config.recursive, config.extensions
        ):
            key = os.path.normcase(os.path.abspath(file_path))
            if key in seen:
                continue
            seen.add(key)
            files.append(file_path)
    files.sort()
    result.total_files = len(files)
    if not files:
        result.error = "所选文件夹中没有找到支持的图片。"
        result.elapsed = time.monotonic() - started
        return result
    if cancelled():
        result.cancelled = True
        result.elapsed = time.monotonic() - started
        return result

    cache = HashCache(config.cache_path, config.cache_limit)
    if config.use_cache:
        cache.load()

    meta_by_path: dict[str, dict] = {}
    infos: dict[str, ImageInfo] = {}
    pending: list[tuple[str, str]] = []

    report("检查缓存", 0, len(files))
    for file_path in files:
        try:
            stat = os.stat(file_path)
        except OSError as exc:
            add_warning(f"{file_path} | 无法读取文件信息：{exc}")
            continue
        infos[file_path] = ImageInfo(path=file_path, filesize=stat.st_size)
        cache_key = HashCache.make_key(file_path, stat)
        cached = cache.get(cache_key) if config.use_cache else None
        if cached is not None:
            meta_by_path[file_path] = cached
            result.cache_hits += 1
            infos[file_path] = ImageInfo(
                path=file_path,
                width=int(cached.get("width", 0)),
                height=int(cached.get("height", 0)),
                filesize=stat.st_size,
                mtime=stat.st_mtime,
            )
        else:
            pending.append((file_path, cache_key))
            infos[file_path] = ImageInfo(
                path=file_path,
                filesize=stat.st_size,
                mtime=stat.st_mtime,
            )
    result.computed = len(pending)

    confirmed: list[tuple[str, str, dict]] = []
    stop = False
    executor = ThreadPoolExecutor(max_workers=max(1, int(config.workers)))
    try:
        if pending:
            report("计算哈希", 0, len(pending))
            futures = {
                executor.submit(compute_hash, file_path): (
                    file_path,
                    cache_key,
                )
                for file_path, cache_key in pending
            }
            done = 0
            last_emit = 0.0
            for future in as_completed(futures):
                file_path, cache_key = futures[future]
                done += 1
                try:
                    meta, notes = future.result()
                except Exception as exc:
                    meta, notes = None, [f"计算失败：{exc}"]
                for note in notes:
                    add_warning(f"{file_path} | {note}")
                if meta is not None:
                    meta_by_path[file_path] = meta
                    if config.use_cache:
                        cache.put(cache_key, meta)
                    existing = infos.get(file_path)
                    infos[file_path] = ImageInfo(
                        path=file_path,
                        width=int(meta["width"]),
                        height=int(meta["height"]),
                        filesize=(
                            existing.filesize
                            if existing
                            else int(meta["filesize"])
                        ),
                        mtime=existing.mtime if existing else 0.0,
                    )
                if cancelled():
                    stop = True
                    break
                now = time.monotonic()
                if now - last_emit >= 0.06 or done == len(pending):
                    report("计算哈希", done, len(pending))
                    last_emit = now

        if config.use_cache:
            # 中途停止也保存已算出的部分，下一次扫描可直接复用
            report("保存缓存", 0, 0)
            if not cache.save():
                add_warning("哈希缓存写入失败（不影响本次结果）")

        if stop or cancelled():
            result.cancelled = True
        else:
            filtered, bucket_count, truncated = build_candidate_pairs(
                meta_by_path,
                config.thresholds.phash_tolerance,
                config.thresholds.fine_tolerance,
            )
            result.candidate_pairs = bucket_count
            result.filtered_pairs = len(filtered)
            if truncated:
                add_warning(
                    f"pHash 同桶候选对超过 {MAX_BUCKET_PAIRS} 条，已截断"
                )
            report("查找候选", 0, 0)

            if filtered:
                report("组合校验", 0, len(filtered))
                pair_futures = {
                    executor.submit(check_pair, pair, config.thresholds): pair
                    for pair in filtered
                }
                done = 0
                last_emit = 0.0
                for future in as_completed(pair_futures):
                    done += 1
                    try:
                        p1, p2, is_dup, info = future.result()
                    except Exception:
                        p1 = p2 = ""
                        is_dup, info = False, {}
                    if is_dup and p1:
                        confirmed.append((p1, p2, info))
                    if cancelled():
                        stop = True
                        break
                    now = time.monotonic()
                    if now - last_emit >= 0.06 or done == len(filtered):
                        report("组合校验", done, len(filtered))
                        last_emit = now

            result.confirmed_pairs = len(confirmed)
            if not stop and not cancelled():
                report("整理结果", 0, 0)
                result.groups = build_groups(confirmed, infos)
                (
                    result.folder_stats,
                    result.folder_summary,
                    result.folder_scope,
                    result.path_to_stat,
                    result.folder_duplicates,
                ) = build_folder_stats(
                    files,
                    result.groups,
                    roots[0],
                    roots[1] if len(roots) > 1 else "",
                )
            else:
                result.cancelled = True
    finally:
        # 取消时等待已开始的任务收尾，避免 QThread 被强制终止后残留线程
        executor.shutdown(wait=stop, cancel_futures=stop)

    result.elapsed = time.monotonic() - started
    return result


# ============================================================
# 报告导出
# ============================================================
_REPORT_FIELDS = (
    "group", "role", "path", "resolution", "width", "height",
    "size_bytes", "size", "modified", "mean_ssim", "min_ssim",
    "max_diff_area", "keep_path",
)


def build_report_rows(groups: list[DuplicateGroup]) -> list[dict]:
    rows: list[dict] = []
    for index, group in enumerate(groups, 1):
        keep = group.keep_image
        for position, image in enumerate(group.images):
            rows.append(
                {
                    "group": index,
                    "role": "保留" if position == group.keep else "重复",
                    "path": image.path,
                    "resolution": f"{image.width}×{image.height}",
                    "width": image.width,
                    "height": image.height,
                    "size_bytes": image.filesize,
                    "size": format_size(image.filesize),
                    "modified": (
                        datetime.fromtimestamp(image.mtime).strftime(
                            "%Y-%m-%d %H:%M:%S"
                        )
                        if image.mtime
                        else ""
                    ),
                    "mean_ssim": f"{group.mean_ssim():.6f}",
                    "min_ssim": f"{group.min_ssim():.6f}",
                    "max_diff_area": group.max_area(),
                    "keep_path": keep.path if keep else "",
                }
            )
    return rows


def export_report(groups: list[DuplicateGroup], target: str) -> bool:
    """按扩展名导出 CSV（UTF-8 BOM）或 JSON 报告。"""
    rows = build_report_rows(groups)
    path = Path(target)
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        if path.suffix.lower() == ".json":
            payload = {
                "generated_at": datetime.now().isoformat(timespec="seconds"),
                "groups": len(groups),
                "items": rows,
            }
            path.write_text(
                json.dumps(payload, ensure_ascii=False, indent=2),
                encoding="utf-8",
            )
        else:
            with path.open("w", encoding="utf-8-sig", newline="") as handle:
                writer = csv.DictWriter(handle, fieldnames=_REPORT_FIELDS)
                writer.writeheader()
                writer.writerows(rows)
        return True
    except (OSError, ValueError, TypeError):
        return False

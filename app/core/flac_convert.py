"""WAV 转 FLAC：递归扫描、转码，非 WAV 文件原样复制。"""

from __future__ import annotations

import os
import shutil
import subprocess
from dataclasses import dataclass
from pathlib import Path

from .media_check import check_file, is_supported

_UNITS = ("B", "KB", "MB", "GB", "TB")


@dataclass(frozen=True)
class ConvertItem:
    """一个源文件及其对应的目标路径。"""

    source: Path
    target: Path


@dataclass(frozen=True)
class ItemResult:
    """单个文件的处理结果。"""

    source: Path | None
    target: Path
    original_size: int | None
    result_size: int | None
    ok: bool
    detail: str = ""


def format_size(size: int) -> str:
    """把字节数格式化为 ``1.2GB`` 这样的短文本。"""
    value = float(max(0, size))
    unit = 0
    while value >= 1024 and unit < len(_UNITS) - 1:
        value /= 1024
        unit += 1
    if unit == 0:
        return f"{int(value)}B"
    return f"{value:.1f}{_UNITS[unit]}"


def collect_convert_items(
    source_root: str | Path,
    target_root: str | Path,
) -> list[ConvertItem]:
    """递归收集源目录中的文件，WAV 在目标目录中映射为同名 FLAC。"""
    source_root = Path(source_root)
    target_root = Path(target_root)
    items: list[ConvertItem] = []

    for current, _dirs, names in os.walk(source_root):
        for name in sorted(names, key=str.casefold):
            source = Path(current) / name
            target = target_root / source.relative_to(source_root)
            if source.suffix.lower() == ".wav":
                target = target.with_suffix(".flac")
            items.append(ConvertItem(source, target))

    items.sort(key=lambda item: str(item.source).casefold())
    return items


def collect_flac_files(root: str | Path) -> list[Path]:
    """递归收集目录下的 FLAC 文件，供「仅校验」使用。"""
    files: list[Path] = []
    for current, _dirs, names in os.walk(root):
        for name in names:
            path = Path(current) / name
            if path.suffix.lower() == ".flac":
                files.append(path)

    files.sort(key=lambda path: str(path).casefold())
    return files


def convert_to_flac(
    ffmpeg: str,
    source: str | Path,
    target: str | Path,
    timeout: int = 1800,
) -> tuple[bool, str]:
    """把源音频转码为 FLAC，返回 (是否成功, 错误详情)。"""
    target = Path(target)
    try:
        target.parent.mkdir(parents=True, exist_ok=True)
    except OSError as exc:
        return False, f"无法创建目标文件夹：{exc}"

    command = [
        ffmpeg,
        "-y",
        "-loglevel", "error",
        "-threads", "1",
        "-i", str(source),
        "-map_metadata", "0",
        "-vn",
        "-compression_level", "5",
        str(target),
    ]

    try:
        result = subprocess.run(command, **_run_kwargs(timeout))
    except FileNotFoundError:
        return False, "找不到 FFmpeg，可执行文件不存在。"
    except subprocess.TimeoutExpired:
        return False, f"转码超时（超过 {timeout} 秒）。"
    except OSError as exc:
        return False, f"无法启动 FFmpeg：{exc}"

    if result.returncode != 0:
        detail = (result.stderr or "").strip()
        return False, detail or f"FFmpeg 返回码 {result.returncode}"

    return True, ""


def copy_file(source: str | Path, target: str | Path) -> tuple[bool, str]:
    """把非 WAV 文件原样复制到目标位置。"""
    target = Path(target)
    try:
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, target)
    except OSError as exc:
        return False, f"复制失败：{exc}"
    return True, ""


def verify_flac(ffmpeg: str, path: str | Path) -> tuple[bool, str]:
    """用 FFmpeg 解码校验 FLAC 是否完整。"""
    return check_file(ffmpeg, path)


def copy_and_verify(
    ffmpeg: str,
    source: str | Path,
    target: str | Path,
    on_verify=None,
) -> tuple[bool, str, bool]:
    """复制非 WAV 文件；完整性校验名单内的格式在复制成功后再校验。

    返回 (是否成功, 失败详情, 是否执行了校验)。
    """
    ok, detail = copy_file(source, target)
    if not ok:
        return False, detail, False
    if not is_supported(source):
        return True, "", False
    if on_verify is not None:
        on_verify()
    ok, detail = verify_flac(ffmpeg, target)
    if ok:
        return True, "", True
    message = f"复制后校验失败：{detail}" if detail else "复制后校验失败。"
    return False, message, True


def _run_kwargs(timeout: int) -> dict:
    kwargs: dict = {
        "stdout": subprocess.DEVNULL,
        "stderr": subprocess.PIPE,
        "text": True,
        "timeout": timeout,
    }
    if os.name == "nt":
        # 打包为 windowed 程序时避免每次调用都闪出控制台窗口
        kwargs["creationflags"] = getattr(subprocess, "CREATE_NO_WINDOW", 0)
    return kwargs

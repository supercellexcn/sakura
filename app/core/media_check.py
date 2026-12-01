"""使用 FFmpeg 校验图片/音频文件能否完整解码。"""

from __future__ import annotations

import os
import subprocess
from pathlib import Path

SUPPORTED_EXTENSIONS = {
    ".jpg",
    ".jpeg",
    ".png",
    ".wav",
    ".mp3",
    ".flac",
}


def is_supported(path: str | Path) -> bool:
    return Path(path).suffix.lower() in SUPPORTED_EXTENSIONS


def collect_supported_files(root: str | Path) -> list[Path]:
    """递归收集目录下支持校验的文件。"""
    root = Path(root)
    files: list[Path] = []

    for current, _dirs, names in os.walk(root):
        for name in names:
            path = Path(current) / name
            if is_supported(path):
                files.append(path)

    files.sort(key=lambda item: str(item).casefold())
    return files


def check_file(
    ffmpeg: str,
    path: str | Path,
    timeout: int = 300,
) -> tuple[bool, str]:
    """调用 FFmpeg 解码到 null，判断文件是否完整。

    返回 (是否通过, 错误详情)。不抛异常，方便逐文件展示结果。
    """
    command = [
        ffmpeg,
        "-v", "error",
        "-i", str(path),
        "-f", "null",
        "-",
    ]

    kwargs: dict = {
        "stdout": subprocess.DEVNULL,
        "stderr": subprocess.PIPE,
        "text": True,
        "timeout": timeout,
    }
    if os.name == "nt":
        # 打包为 windowed 程序时避免每次调用都闪出控制台窗口
        kwargs["creationflags"] = getattr(subprocess, "CREATE_NO_WINDOW", 0)

    try:
        result = subprocess.run(command, **kwargs)
    except FileNotFoundError:
        return False, "找不到 FFmpeg，可执行文件不存在。"
    except subprocess.TimeoutExpired:
        return False, f"校验超时（超过 {timeout} 秒）。"
    except OSError as exc:
        return False, f"无法启动 FFmpeg：{exc}"

    if result.returncode != 0:
        detail = (result.stderr or "").strip()
        return False, detail or f"FFmpeg 返回码 {result.returncode}"

    return True, ""

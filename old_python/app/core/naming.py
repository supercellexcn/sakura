"""Windows 文件名/文件夹名校验与清理。"""

from __future__ import annotations

import re
from pathlib import Path

INVALID_CHARS = set('<>:"/\\|?*')
_RESERVED_NAMES = {
    "CON", "PRN", "AUX", "NUL",
    *(f"COM{i}" for i in range(1, 10)),
    *(f"LPT{i}" for i in range(1, 10)),
}

# 与 VoiceLinks 的「复制为有效文件名」同一套替换：非法字符换成等宽全角符号，
# 保留标题原貌，而不是统一打成下划线。
_VALID_NAME_MAP = {
    "/": "／",
    "\\": "＼",
    ":": "：",
    "*": "＊",
    "?": "？",
    '"': "＂",
    "<": "＜",
    ">": "＞",
    "|": "｜",
}

MAX_TITLE_LENGTH = 120

# 目标名已被其它条目占用时追加的标记（文件夹与文件共用）
DUPLICATE_SUFFIX = "+已存在同名作品"

# 压缩分卷尾缀：整体保留，不当作普通扩展名拆掉
_VOLUME_SUFFIX_PATTERNS = (
    re.compile(r"\.part\d+\.(?:rar|zip|7z|tar|gz)$", re.IGNORECASE),
    re.compile(r"\.(?:7z|zip|rar|tar)\.\d{3}$", re.IGNORECASE),
    re.compile(r"\.[rz]\d{2,3}$", re.IGNORECASE),
    re.compile(r"\.\d{3}$"),
)


def invalid_chars(text: str) -> str:
    """返回文本里不能用于 Windows 文件名的字符。"""
    bad = {char for char in text if char in INVALID_CHARS or ord(char) < 32}
    return "".join(sorted(bad))


def validate_separator(text: str) -> str | None:
    """校验用户输入的分隔符；合法时返回 None。"""
    if not text:
        return "分隔符不能为空"
    bad = invalid_chars(text)
    if bad:
        return f"分隔符包含非法字符：{bad}"
    return None


def validate_filename(name: str) -> str | None:
    """校验完整的文件名/文件夹名；合法时返回 None。"""
    if not name:
        return "名称不能为空"
    bad = invalid_chars(name)
    if bad:
        return f"名称包含非法字符：{bad}"
    if name in (".", ".."):
        return "名称不能是 . 或 .."
    if name != name.rstrip(" ."):
        return "名称不能以空格或句点结尾"
    base = name.split(".")[0].strip().upper()
    if base in _RESERVED_NAMES:
        return "名称是 Windows 保留名称"
    return None


def to_valid_filename(text: str, max_length: int = MAX_TITLE_LENGTH) -> str:
    """把作品标题转成 Windows 可用的文件夹名。

    规则参考 VoiceLinks 的「复制为有效文件名」：非法字符替换成等宽全角符号，
    再去掉控制字符、首尾空格与句点、避开 Windows 保留名，过长时截断。
    与 `sanitize_component()` 的区别是保留标题可读性，不做 `_` 化。
    """
    parts = []
    for char in text:
        if ord(char) < 32 or ord(char) == 127:
            parts.append(" ")
        else:
            parts.append(_VALID_NAME_MAP.get(char, char))
    name = " ".join("".join(parts).split())
    name = name.strip(" .")
    if len(name) > max_length:
        name = name[:max_length].rstrip(" .")
    if name.split(".")[0].strip().upper() in _RESERVED_NAMES:
        name = f"_{name}"
    return name


def split_file_suffix(name: str) -> tuple[str, str]:
    """把文件名拆成（主名, 需保留的尾缀）。

    普通文件保留最后一个扩展名；压缩分卷保留卷标识
    （`.part1.rar` / `.r00` / `.7z.001` 等），确保改名后仍能按卷解压。
    """
    for pattern in _VOLUME_SUFFIX_PATTERNS:
        match = pattern.search(name)
        if match and name[: match.start()]:
            return name[: match.start()], match.group(0)

    stem, dot, ext = name.rpartition(".")
    if dot and stem and ext:
        return stem, f".{ext}"
    return name, ""


def resolve_file_target(
    parent: Path, base: str, suffix: str
) -> tuple[Path, bool]:
    """文件目标路径：重名时在扩展名之前追加 `+已存在同名作品`。"""
    target = parent / f"{base}{suffix}"
    if not target.exists():
        return target, False

    candidate = parent / f"{base}{DUPLICATE_SUFFIX}{suffix}"
    counter = 1
    while candidate.exists():
        candidate = parent / f"{base}{DUPLICATE_SUFFIX}({counter}){suffix}"
        counter += 1
    return candidate, True


def sanitize_component(text: str, replacement: str = "_") -> str:
    """把任意文本清理成可用于文件名的片段。"""
    text = re.sub(r'[<>:"/\\|?*\x00-\x1f]', replacement, text)
    text = text.strip(" .")
    if text.split(".")[0].strip().upper() in _RESERVED_NAMES:
        text = f"_{text}"
    return text

"""文件名乱码恢复（GBK 被误按 Shift_JIS 显示的场景）。"""

from __future__ import annotations

import os
from dataclasses import dataclass
from pathlib import Path

from .naming import invalid_chars


@dataclass
class RenameItem:
    path: Path
    kind: str
    new_name: str
    valid: bool = True
    reason: str = ""
    status: str = "待处理"


def fix_encoding(text: str) -> str | None:
    """按原脚本逻辑恢复乱码；没有变化或无法恢复时返回 None。"""
    try:
        raw = text.encode("gbk", errors="ignore")
        fixed = raw.decode("shift_jis")
    except UnicodeError:
        return None

    if not fixed or fixed == text:
        return None
    return fixed


def _validate_name(text: str) -> tuple[bool, str]:
    if text in (".", ".."):
        return False, "名称为 . 或 .."
    bad = invalid_chars(text)
    if bad:
        return False, f"新名称包含非法字符：{bad}"
    if text != text.rstrip(" ."):
        return False, "新名称以空格或句点结尾"
    return True, ""


def collect_renames(root: Path) -> list[RenameItem]:
    """从深到浅扫描待恢复的文件和目录，不修改磁盘。"""
    items: list[RenameItem] = []

    for current, dirnames, filenames in os.walk(root, topdown=False):
        current_path = Path(current)

        for filename in filenames:
            fixed = fix_encoding(filename)
            if not fixed:
                continue
            valid, reason = _validate_name(fixed)
            items.append(
                RenameItem(
                    path=current_path / filename,
                    kind="文件",
                    new_name=fixed,
                    valid=valid,
                    reason=reason,
                )
            )

        for dirname in dirnames:
            fixed = fix_encoding(dirname)
            if not fixed:
                continue
            valid, reason = _validate_name(fixed)
            items.append(
                RenameItem(
                    path=current_path / dirname,
                    kind="目录",
                    new_name=fixed,
                    valid=valid,
                    reason=reason,
                )
            )

    return items


def apply_renames(root: Path) -> list[RenameItem]:
    """执行恢复；返回每项的结果，仅修改有效且不冲突的名称。"""
    items = collect_renames(root)

    for item in items:
        if not item.valid:
            item.status = f"跳过：{item.reason}"
            continue
        if not item.path.exists():
            item.status = "跳过：源文件不存在"
            continue

        target = item.path.with_name(item.new_name)
        if target.exists():
            item.status = "跳过：目标已存在"
            continue

        try:
            item.path.rename(target)
            item.status = "成功"
        except OSError as exc:
            item.status = f"失败：{exc}"

    return items

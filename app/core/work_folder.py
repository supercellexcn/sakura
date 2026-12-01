"""作品文件夹内部的标题文件夹整理。

规则：
- 目录里只有一个条目且是文件夹 → 直接把它改名成有效文件名；
- 其它情况（多个条目 / 混有文件 / 空目录）→ 先建临时文件夹，把其余条目全部
  移进去，再把临时文件夹改名成有效文件名。
"""

from __future__ import annotations

import os
from dataclasses import dataclass
from pathlib import Path

from .naming import to_valid_filename

_STATUS_DONE = "done"
_STATUS_KEPT = "kept"
_STATUS_FAILED = "failed"

_TEMP_NAME = ".__sakura_tmp__"

# 目标名已被其它文件夹占用时追加的标记
DUPLICATE_SUFFIX = "+已存在同名作品"


def resolve_target(parent: Path, name: str) -> tuple[Path, bool]:
    """返回可用的目标路径与是否因为重名追加了标记。

    重名时依次尝试 `名称+已存在同名作品`、`名称+已存在同名作品(1)`……
    与「按声优归类」的同名处理保持一致，不覆盖已有文件夹。
    """
    target = parent / name
    if not target.exists():
        return target, False

    candidate = parent / f"{name}{DUPLICATE_SUFFIX}"
    counter = 1
    while candidate.exists():
        candidate = parent / f"{name}{DUPLICATE_SUFFIX}({counter})"
        counter += 1
    return candidate, True


@dataclass(frozen=True)
class TitleResult:
    status: str
    target: str = ""
    detail: str = ""

    @property
    def ok(self) -> bool:
        return self.status in (_STATUS_DONE, _STATUS_KEPT)


def organize_title_folder(folder: Path, title: str) -> TitleResult:
    """把 `folder` 整理成「只有一个以标题命名的子文件夹」。"""
    if not folder.is_dir():
        return TitleResult(_STATUS_FAILED, detail="作品文件夹不存在")

    target_name = to_valid_filename(title)
    if not target_name:
        return TitleResult(_STATUS_FAILED, detail="标题为空，无法生成文件夹名")

    try:
        entries = sorted(folder.iterdir(), key=lambda path: path.name.casefold())
    except OSError as exc:
        return TitleResult(_STATUS_FAILED, target_name, f"读取目录失败：{exc}")

    target = folder / target_name

    # 只有一个子文件夹：直接改名
    if len(entries) == 1 and entries[0].is_dir():
        source = entries[0]
        if source.name == target_name:
            return TitleResult(_STATUS_KEPT, target_name, "已是标题文件夹")
        # Windows 不区分大小写：仅大小写不同时 target.exists() 也为真，
        # 这种情况应该改名而不是报冲突。
        case_only = os.path.normcase(str(source)) == os.path.normcase(str(target))
        if target.exists() and not case_only:
            return TitleResult(_STATUS_FAILED, target_name, "目标文件夹已存在")
        try:
            os.rename(source, target)
        except OSError as exc:
            return TitleResult(_STATUS_FAILED, target_name, f"重命名失败：{exc}")
        return TitleResult(_STATUS_DONE, target_name, f"由「{source.name}」改名")

    if len(entries) == 1 and entries[0].name == target_name:
        return TitleResult(_STATUS_KEPT, target_name, "已是标题文件夹")

    return _gather_into_title(folder, entries, target_name)


def _gather_into_title(
    folder: Path, entries: list[Path], target_name: str
) -> TitleResult:
    target = folder / target_name
    temp = folder / _TEMP_NAME
    counter = 1
    while temp.exists():
        temp = folder / f"{_TEMP_NAME}{counter}"
        counter += 1

    try:
        temp.mkdir()
    except OSError as exc:
        return TitleResult(_STATUS_FAILED, target_name, f"无法创建文件夹：{exc}")

    moved: list[tuple[Path, Path]] = []
    planned = [entry for entry in entries if entry != temp]
    try:
        for entry in planned:
            destination = temp / entry.name
            os.rename(entry, destination)
            moved.append((entry, destination))
    except OSError as exc:
        _rollback(moved)
        _remove_if_empty(temp)
        return TitleResult(_STATUS_FAILED, target_name, f"移动文件失败：{exc}")

    if target.exists():
        _rollback(moved)
        _remove_if_empty(temp)
        return TitleResult(_STATUS_FAILED, target_name, "目标文件夹已存在")

    try:
        os.rename(temp, target)
    except OSError as exc:
        # 保留已移动的内容，交给用户手工处理，不做二次搬运
        return TitleResult(
            _STATUS_FAILED,
            target_name,
            f"改名失败（内容已收进 {temp.name}）：{exc}",
        )

    if not planned:
        return TitleResult(_STATUS_DONE, target_name, "新建空标题文件夹")
    return TitleResult(_STATUS_DONE, target_name, f"新建并移入 {len(planned)} 项")


def _rollback(moved: list[tuple[Path, Path]]) -> None:
    for source, destination in reversed(moved):
        try:
            os.rename(destination, source)
        except OSError:
            pass


def _remove_if_empty(path: Path) -> None:
    try:
        path.rmdir()
    except OSError:
        pass

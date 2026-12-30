"""文件：文件夹对比与双向搬运。

判定行为移植自参考脚本 ``findNotExists.py``：分别对两个根目录递归
``os.walk``，收集所有子文件夹的相对路径（不含根目录自身），求差集得到
「A 有 B 没有」与「B 有 A 没有」两组。本模块只负责纯逻辑，不依赖 Qt，
便于用 ``tools/test_folder_compare.py`` 做断言自测。

搬运时保持参考脚本输出的相对路径：A 独有的 ``x/y`` 会落到 B 的 ``x/y``，
缺失的上级目录自动创建。搬运方式支持移动（源端不再保留）与复制
（两端最终都拥有这些文件夹）。
"""

from __future__ import annotations

import os
import shutil
from dataclasses import dataclass
from typing import Callable, Iterable

__all__ = [
    "MODE_COPY",
    "MODE_MOVE",
    "Comparison",
    "Difference",
    "TransferOutcome",
    "compare_roots",
    "fold_nested",
    "scan_relative_dirs",
    "transfer_folder",
    "validate_roots",
]

MODE_MOVE = "move"
MODE_COPY = "copy"


@dataclass(frozen=True)
class Difference:
    """一条差异记录。"""

    side: str  # "a"：存在于 A、B 缺失；"b"：存在于 B、A 缺失
    relative: str  # 参考脚本输出的相对目录路径
    source: str  # 源绝对路径
    target: str  # 目标绝对路径（保持相对路径）
    folded: bool = False  # 上级差异已包含本项，无需单独搬运


@dataclass(frozen=True)
class Comparison:
    """一次对比的完整结果。"""

    root_a: str
    root_b: str
    differences: tuple[Difference, ...] = ()

    def only_in(self, side: str) -> list[Difference]:
        return [item for item in self.differences if item.side == side]

    def executable(self) -> list[Difference]:
        """折叠掉嵌套子项后，真正需要单独搬运的记录。"""
        return [item for item in self.differences if not item.folded]


@dataclass(frozen=True)
class TransferOutcome:
    """单个文件夹的搬运结果。"""

    ok: bool
    status: str  # 已完成：已移动 / 已复制 / 已跳过：… / 失败：…
    reason: str
    source: str
    target: str


# ---------------- 扫描与差集 ----------------

def _norm(relative: str) -> str:
    """比较用归一化：Windows 大小写 / 分隔符差异不产生假差异。

    只用于比较，展示与搬运始终使用原始相对路径，因此判定结果与参考脚本
    在常见场景下一致，同时避免 ``RJ/ABC`` 与 ``RJ/abc`` 被误判为两条差异。
    """
    return os.path.normcase(relative.replace("/", os.sep)).casefold().rstrip(os.sep)


def scan_relative_dirs(
    root: str,
    progress: Callable[[int], None] | None = None,
    cancelled: Callable[[], bool] | None = None,
) -> list[str]:
    """递归收集 root 下所有子文件夹的相对路径（不含根自身）。"""
    if not root or not os.path.isdir(root):
        return []

    found: list[str] = []
    for dirpath, _dirnames, _filenames in os.walk(root):
        if cancelled is not None and cancelled():
            break
        relative = os.path.relpath(dirpath, root)
        if relative != os.curdir:
            found.append(relative)
        if progress is not None:
            progress(len(found))
    return found


def fold_nested(relatives: Iterable[str]) -> list[str]:
    """折叠嵌套路径：只保留最上层的差异目录，避免重复搬运。

    例如 ``{"x", "x/y", "x/y/z"}`` 折叠为 ``["x"]``；整棵目录树只需搬一次。
    """
    items = list(relatives)
    norms = {_norm(item) for item in items}

    def has_ancestor(item: str) -> bool:
        parent = os.path.dirname(_norm(item))
        while parent and parent not in (os.curdir, os.sep):
            if parent in norms:
                return True
            parent = os.path.dirname(parent)
        return False

    kept = [item for item in items if not has_ancestor(item)]
    return sorted(kept, key=lambda item: _norm(item))


def _safe_relative(relative: str) -> bool:
    """拒绝绝对路径、``..`` 越界与空路径。"""
    if not relative or os.path.isabs(relative):
        return False
    parts = relative.replace("\\", "/").split("/")
    return bool(parts) and all(part not in ("", os.curdir, "..") for part in parts)


def _within(path: str, root: str) -> bool:
    path_norm = os.path.normcase(os.path.abspath(path))
    root_norm = os.path.normcase(os.path.abspath(root)).rstrip(os.sep)
    return path_norm.startswith(root_norm + os.sep)


def _build_differences(
    root_a: str,
    root_b: str,
    only_a: Iterable[str],
    only_b: Iterable[str],
) -> tuple[Difference, ...]:
    # 根路径统一绝对化，结果里的源 / 目标路径可直接用于确认框清单
    root_a = os.path.abspath(root_a)
    root_b = os.path.abspath(root_b)
    records: list[Difference] = []
    for side, source_root, target_root, relatives in (
        ("a", root_a, root_b, list(only_a)),
        ("b", root_b, root_a, list(only_b)),
    ):
        top = {_norm(item) for item in fold_nested(relatives)}
        for relative in relatives:
            records.append(
                Difference(
                    side=side,
                    relative=relative,
                    source=os.path.join(source_root, relative),
                    target=os.path.join(target_root, relative),
                    folded=_norm(relative) not in top,
                )
            )
    return tuple(records)


def compare_roots(
    root_a: str,
    root_b: str,
    progress: Callable[[int], None] | None = None,
    cancelled: Callable[[], bool] | None = None,
) -> Comparison:
    """对比两个根目录，返回双向差异。"""
    root_a = os.path.abspath(root_a) if root_a else root_a
    root_b = os.path.abspath(root_b) if root_b else root_b
    result = Comparison(root_a=root_a, root_b=root_b)
    if cancelled is not None and cancelled():
        return result

    a_dirs = scan_relative_dirs(root_a, progress, cancelled)
    if cancelled is not None and cancelled():
        return result
    b_dirs = scan_relative_dirs(root_b, progress, cancelled)
    if cancelled is not None and cancelled():
        return result

    a_map = {_norm(item): item for item in a_dirs}
    b_map = {_norm(item): item for item in b_dirs}
    only_a = sorted(
        (item for key, item in a_map.items() if key not in b_map),
        key=_norm,
    )
    only_b = sorted(
        (item for key, item in b_map.items() if key not in a_map),
        key=_norm,
    )
    return Comparison(
        root_a=root_a,
        root_b=root_b,
        differences=_build_differences(root_a, root_b, only_a, only_b),
    )


def validate_roots(root_a: str, root_b: str) -> str | None:
    """对比 / 搬运前的根目录校验，返回错误说明；通过时返回 None。"""
    if not root_a or not root_b:
        return "请选择两个文件夹。"
    if not os.path.isdir(root_a):
        return "文件夹 A 不存在或不是目录。"
    if not os.path.isdir(root_b):
        return "文件夹 B 不存在或不是目录。"

    norm_a = os.path.normcase(os.path.abspath(root_a)).rstrip(os.sep)
    norm_b = os.path.normcase(os.path.abspath(root_b)).rstrip(os.sep)
    if norm_a == norm_b:
        return "两个文件夹不能相同。"
    if norm_a.startswith(norm_b + os.sep) or norm_b.startswith(norm_a + os.sep):
        return "两个文件夹不能互相包含，请选择两个独立的目录。"
    return None


# ---------------- 搬运 ----------------

def transfer_folder(
    source_root: str,
    target_root: str,
    relative: str,
    mode: str,
) -> TransferOutcome:
    """把一个差异文件夹移动或复制到对方目录下的同一相对位置。

    目标已存在时跳过（不覆盖）；源已消失、越界路径与 IO 错误都返回失败结果，
    由调用方逐项写日志，不会中断整批任务。
    """
    if not _safe_relative(relative):
        return TransferOutcome(
            False, "失败：非法相对路径", "相对路径越界", relative, ""
        )
    if mode not in (MODE_MOVE, MODE_COPY):
        return TransferOutcome(
            False, "失败：未知搬运方式", f"未知方式：{mode}", relative, ""
        )

    source = os.path.abspath(os.path.join(source_root, relative))
    target = os.path.abspath(os.path.join(target_root, relative))
    if not _within(source, source_root) or not _within(target, target_root):
        return TransferOutcome(
            False, "失败：路径越界", "源或目标不在根目录内", source, target
        )
    if not os.path.isdir(source):
        return TransferOutcome(
            False, "失败：源文件夹已不存在", "源文件夹已不存在", source, target
        )
    if os.path.lexists(target):
        return TransferOutcome(
            True, "已跳过：目标已存在", "目标已存在，未覆盖", source, target
        )

    try:
        os.makedirs(os.path.dirname(target), exist_ok=True)
        if mode == MODE_MOVE:
            shutil.move(source, target)
            status = "已完成：已移动"
        else:
            shutil.copytree(source, target)
            status = "已完成：已复制"
    except (OSError, shutil.Error) as exc:
        return TransferOutcome(
            False, f"失败：{exc}", str(exc), source, target
        )
    return TransferOutcome(True, status, "", source, target)

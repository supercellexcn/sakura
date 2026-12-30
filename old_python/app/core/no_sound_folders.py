"""音声：查找并清理「无音效」文件夹。

判定行为移植自参考脚本 findAndDelDir.py：

- 递归 ``os.walk``，文件夹名包含任一关键词即收集，且不再深入该文件夹
  （命中项的子文件夹不会重复出现在结果里）；
- 以上溯到的最近 ``RJ*`` 祖先作为上下文树根，找不到则用父目录。

删除策略沿用项目既有约定：本地磁盘移入系统回收站；网络位置（UNC 路径
或映射网络驱动器）没有回收站，直接永久删除。
"""

from __future__ import annotations

import os
import shutil
import stat
import time
import unicodedata
from dataclasses import dataclass, field
from pathlib import Path
from typing import Callable, Iterable

from .image_duplicate import is_network_path

__all__ = [
    "DEFAULT_KEYWORDS",
    "DeleteOutcome",
    "FolderMatch",
    "MAX_TREE_DEPTH",
    "MAX_TREE_NODES",
    "TreeNode",
    "build_context_tree",
    "delete_folder",
    "find_matching_folders",
    "get_rj_parent",
    "is_network_path",
    "normalize_keyword",
    "parse_keywords",
    "qt_move_to_trash",
    "remove_tree_permanently",
]

DEFAULT_KEYWORDS: tuple[str, ...] = (
    "SEなし",
    "无效果音",
    "効果音なし",
    "射精音なし",
    "音声のみ",
    "NoSE",
    "无SE",
    "ＳＥなし",
    "効果音無し",
    "SE無し",
    "無音效",
)

MAX_TREE_DEPTH = 24
MAX_TREE_NODES = 2000


def parse_keywords(text: str) -> list[str]:
    """每行一个关键词：去空白、去空行、去重且保持书写顺序。"""
    words: list[str] = []
    seen: set[str] = set()
    for raw in text.splitlines():
        word = raw.strip()
        if word and word not in seen:
            seen.add(word)
            words.append(word)
    return words


def normalize_keyword(text: str) -> str:
    """匹配用归一化：全角/半角统一（NFKC）并折叠英文大小写。

    中文与日文假名不受影响；``ＳＥなし`` 与 ``SEなし``、``NoSE`` 与 ``nose``
    归一化后等价。只用于比较，结果表格仍显示原始标签文本。
    """
    return unicodedata.normalize("NFKC", text).casefold()


def get_rj_parent(folder: str | Path) -> Path:
    """返回最近的 RJ 作品目录（含自身）；找不到时返回父目录。"""
    path = Path(folder)
    for parent in [path, *path.parents]:
        if parent.name.upper().startswith("RJ"):
            return parent
    return path.parent


@dataclass(frozen=True)
class FolderMatch:
    path: str
    keyword: str
    context_root: str
    relative: str


def find_matching_folders(
    root: str,
    keywords: Iterable[str],
    progress: Callable[[int], None] | None = None,
    cancelled: Callable[[], bool] | None = None,
) -> list[FolderMatch]:
    """递归查找名称含关键词的文件夹；命中后剪枝。

    关键词与文件夹名都先做 NFKC + casefold 归一化，英文大小写与全角/半角
    不再影响命中；``FolderMatch.keyword`` 仍是原始标签文本。
    """
    words = [
        (word, normalize_keyword(word)) for word in keywords if word
    ]
    matches: list[FolderMatch] = []
    if not words or not root or not os.path.isdir(root):
        return matches

    for dirpath, dirnames, _filenames in os.walk(root):
        if cancelled is not None and cancelled():
            break
        keep: list[str] = []
        for dirname in dirnames:
            full = os.path.join(dirpath, dirname)
            folder_norm = normalize_keyword(dirname)
            hit = next(
                (word for word, norm in words if norm in folder_norm), None
            )
            if hit is None:
                keep.append(dirname)
                continue
            matches.append(
                FolderMatch(
                    path=full,
                    keyword=hit,
                    context_root=str(get_rj_parent(full)),
                    relative=os.path.relpath(full, root),
                )
            )
        dirnames[:] = keep  # 命中项不再深入
        if progress is not None:
            progress(len(matches))

    # 稳定顺序，避免审核进度受文件系统遍历顺序影响
    matches.sort(key=lambda item: item.path.casefold())
    return matches


# ---------------- 上下文目录树 ----------------

@dataclass
class TreeNode:
    name: str
    path: str
    is_dir: bool
    role: str = "normal"  # normal / ancestor / target / child / hint
    children: list["TreeNode"] = field(default_factory=list)
    truncated: bool = False


def build_context_tree(
    root: str,
    target: str,
    max_nodes: int = MAX_TREE_NODES,
) -> TreeNode:
    """构建以 root 为根、高亮 target 的目录树。

    参考脚本会打印整棵 RJ 目录树；这里保留同样的可读性，但限制深度与
    节点总数，避免超大作品目录卡住界面。通往目标以及目标自身的子树
    永远优先保留，被裁剪的分支会显示省略提示。
    """
    root_path = Path(root)
    target_abs = os.path.abspath(target)
    target_norm = os.path.normcase(target_abs)
    target_sep = target_norm + os.sep

    must_keep: set[str] = set()
    ancestor = Path(target_abs)
    while True:
        must_keep.add(os.path.normcase(os.path.abspath(ancestor)))
        if os.path.normcase(os.path.abspath(ancestor)) == os.path.normcase(
            os.path.abspath(root_path)
        ):
            break
        parent = ancestor.parent
        if parent == ancestor:
            break
        ancestor = parent

    def role_of(norm: str) -> str:
        if norm == target_norm:
            return "target"
        if norm.startswith(target_sep):
            return "child"
        if target_norm.startswith(norm + os.sep):
            return "ancestor"
        return "normal"

    budget = [max(1, max_nodes)]
    built = [0]
    hard_limit = max(1, max_nodes) * 4  # 目标子树也必须设上限

    def build_dir(directory: Path, depth: int, role: str) -> TreeNode:
        node = TreeNode(
            directory.name or str(directory),
            str(directory),
            True,
            role,
        )
        if depth >= MAX_TREE_DEPTH:
            node.truncated = True
            return node
        try:
            entries = sorted(
                directory.iterdir(),
                key=lambda item: (not item.is_dir(), item.name.casefold()),
            )
        except OSError:
            node.children.append(
                TreeNode("[无权限访问]", "", False, "hint")
            )
            return node

        omitted = 0
        for index, entry in enumerate(entries):
            if built[0] >= hard_limit:
                omitted += len(entries) - index
                break
            norm = os.path.normcase(os.path.abspath(entry))
            critical = norm in must_keep or norm.startswith(target_sep)
            if budget[0] <= 0 and not critical:
                omitted += 1
                continue
            budget[0] -= 1
            built[0] += 1
            child_role = role_of(norm)
            if entry.is_dir():
                child = build_dir(entry, depth + 1, child_role)
            else:
                child = TreeNode(entry.name, str(entry), False, child_role)
            node.children.append(child)

        if omitted:
            node.children.append(
                TreeNode(f"… 另有 {omitted} 项未显示", "", False, "hint")
            )
            node.truncated = True
        return node

    root_role = role_of(os.path.normcase(os.path.abspath(root_path)))
    return build_dir(root_path, 0, root_role)


# ---------------- 删除 ----------------

@dataclass(frozen=True)
class DeleteOutcome:
    ok: bool
    method: str  # 已移入回收站 / 已永久删除
    reason: str


def _force_remove(func, path, _exc_info) -> None:
    """shutil.rmtree 出错时去掉只读属性再重试（权限不足 / 文件只读）。"""
    try:
        os.chmod(path, stat.S_IWRITE)
        func(path)
    except OSError:
        raise


def remove_tree_permanently(path: str) -> tuple[bool, str]:
    """永久删除整个目录树，返回 (是否成功, 失败原因)。"""
    last_error = ""
    for attempt in range(3):
        try:
            shutil.rmtree(path, onerror=_force_remove)
            return True, ""
        except OSError as exc:
            last_error = str(exc)
            if attempt < 2:
                time.sleep(0.3)
    return False, last_error


def qt_move_to_trash(path: str) -> tuple[bool, str]:
    """本地磁盘目录移入系统回收站；Qt 惰性导入，保持纯逻辑测试可用。"""
    from PySide6.QtCore import QFile

    handle = QFile(path)
    ok = bool(handle.moveToTrash())
    return ok, "" if ok else handle.errorString()


def delete_folder(
    path: str,
    root: str,
    *,
    trash_func: Callable[[str], tuple[bool, str]] = qt_move_to_trash,
) -> DeleteOutcome:
    """删除一个匹配到的文件夹；扫描根目录与越界路径一律拒绝。"""
    target = os.path.abspath(path)
    base = os.path.normpath(os.path.abspath(root))
    target_norm = os.path.normcase(target)
    base_norm = os.path.normcase(base)

    if target_norm == base_norm:
        return DeleteOutcome(False, "", "不能删除扫描根目录")
    if not target_norm.startswith(base_norm.rstrip(os.sep) + os.sep):
        return DeleteOutcome(False, "", "目标不在扫描目录内")
    if not os.path.isdir(target):
        return DeleteOutcome(False, "", "文件夹不存在或已不是目录")

    if is_network_path(target):
        ok, reason = remove_tree_permanently(target)
        return DeleteOutcome(ok, "已永久删除" if ok else "", reason)

    try:
        ok, reason = trash_func(target)
    except Exception as exc:  # noqa: BLE001 - 系统/Qt 异常统一转成结果
        return DeleteOutcome(False, "", str(exc))
    return DeleteOutcome(ok, "已移入回收站" if ok else "", reason)

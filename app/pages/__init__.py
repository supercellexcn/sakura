"""功能页注册表。

新增功能页的步骤：
1. 在 app/pages/ 下新建模块，继承 BasePage 编写页面类；
2. 在下方对应大类的 pages 元组中追加一条 PageSpec 即可，侧边栏会自动生成。
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import Callable

from PySide6.QtWidgets import QWidget

from ..services import AppServices
from .batch_rename import BatchRenamePage
from .classify_by_voice import ClassifyByVoicePage
from .flac_convert import FlacConvertPage
from .folder_compare import FolderComparePage
from .garbled_restore import GarbledRestorePage
from .image_duplicate import ImageDuplicatePage
from .info_completion import InfoCompletionPage
from .integrity_check import IntegrityCheckPage
from .no_sound_folders import NoSoundFoldersPage


@dataclass(frozen=True)
class PageSpec:
    """一个功能页的注册信息。"""

    key: str
    title: str
    subtitle: str
    factory: Callable[[AppServices], QWidget]
    icon: str = ""  # icons.py 中的线性图标名，侧边栏列表项使用


@dataclass(frozen=True)
class CategorySpec:
    """侧边栏中的一个功能大类。"""

    key: str
    title: str
    icon: str  # icons.py 中定义的图标名
    pages: tuple[PageSpec, ...]


CATEGORIES: tuple[CategorySpec, ...] = (
    CategorySpec(
        key="audio",
        title="音声",
        icon="audio",
        pages=(
            PageSpec(
                key="audio.info",
                title="信息补全",
                subtitle="补全编号、全年龄、声优与标题文件夹",
                factory=InfoCompletionPage,
                icon="info",
            ),
            PageSpec(
                key="audio.classify",
                title="按声优归类",
                subtitle="按固定声优优先级把作品移动到声优文件夹",
                factory=ClassifyByVoicePage,
                icon="classify",
            ),
            PageSpec(
                key="audio.garbled",
                title="乱码恢复",
                subtitle="测试并修复解压后的乱码文件名",
                factory=GarbledRestorePage,
                icon="garbled",
            ),
            PageSpec(
                key="audio.integrity",
                title="完整性校验",
                subtitle="用 FFmpeg 检查图片/音频是否损坏，支持 FLAC",
                factory=IntegrityCheckPage,
                icon="integrity",
            ),
            PageSpec(
                key="audio.flac",
                title="转为 FLAC 并校验",
                subtitle="WAV 转 FLAC 并校验，或仅校验目标路径中的 FLAC",
                factory=FlacConvertPage,
                icon="flac",
            ),
            PageSpec(
                key="audio.no_sound",
                title="删除无音效文件",
                subtitle="查找名称含无音效关键词的文件夹，逐个审核或一键删除全部",
                factory=NoSoundFoldersPage,
                icon="trash",
            ),
        ),
    ),
    CategorySpec(
        key="image",
        title="图片",
        icon="image",
        pages=(
            PageSpec(
                key="image.duplicate",
                title="重复图片查找",
                subtitle="在单个或两个文件夹中查找重复图片，支持缓存、工作线程与应用内预览",
                factory=ImageDuplicatePage,
                icon="duplicate",
            ),
        ),
    ),
    CategorySpec(
        key="file",
        title="文件",
        icon="file",
        pages=(
            PageSpec(
                key="file.rename",
                title="批量重命名",
                subtitle="规则链批量重命名：范围筛选、模板命名、冲突处理与撤销",
                factory=BatchRenamePage,
                icon="rename",
            ),
            PageSpec(
                key="file.compare",
                title="文件夹对比",
                subtitle="对比两个目录的子文件夹结构，双向移动或复制对方缺失的文件夹",
                factory=FolderComparePage,
                icon="search",
            ),
        ),
    ),
)

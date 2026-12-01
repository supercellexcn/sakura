"""图片：重复图片查找的应用内预览窗口。

独立顶层窗口（非浏览器）：左侧重复组列表、右侧并排对比与三层判定诊断，
支持切换保留项、勾选后移入系统回收站、导出 CSV / JSON 报告。
"""

from __future__ import annotations

import os
from pathlib import Path

from PySide6.QtCore import QFile, QSize, Qt, QTimer, QUrl, Signal
from PySide6.QtGui import (
    QDesktopServices,
    QGuiApplication,
    QIcon,
    QImageReader,
    QPixmap,
)
from PySide6.QtWidgets import (
    QFileDialog,
    QGridLayout,
    QHBoxLayout,
    QLabel,
    QListWidget,
    QListWidgetItem,
    QScrollArea,
    QSplitter,
    QVBoxLayout,
    QWidget,
)

from ..core.image_duplicate import (
    DuplicateGroup,
    ImageInfo,
    ScanResult,
    Thresholds,
    delete_permanently,
    export_report,
    format_size,
    remove_empty_dirs,
    is_network_path,
    lowest_quality_index,
)
from ..icons import app_icon
from ..message_box import QMessageBox
from ..services import AppServices
from ..widgets import (
    Card,
    CheckBox,
    EmptyState,
    StatusBadge,
    install_rounded_scrollbars,
    primary_button,
    secondary_button,
    status_label,
)
from .image_viewer import ImageViewerDialog

_THUMB_EDGE = 300
_THUMB_CACHE_LIMIT = 60


class _PreviewImageLabel(QLabel):
    """缩略图标签：双击打开大图查看器。"""

    doubleClicked = Signal()

    def mouseDoubleClickEvent(self, event) -> None:
        self.doubleClicked.emit()
        event.accept()


class _ImageCard(Card):
    """单张图片的对比卡：缩略图、元信息与保留 / 删除选择。"""

    zoomRequested = Signal(str)
    folderCleanRequested = Signal(str)
    deleteToggled = Signal(int, bool)

    def __init__(
        self,
        image: ImageInfo,
        index: int,
        is_keep: bool,
        pixmap: QPixmap,
        folder_line: str = "",
        is_delete_choice: bool = False,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent=parent)
        self.image = image
        self.index = index

        top = QVBoxLayout()
        top.setSpacing(6)
        row = QHBoxLayout()
        row.setSpacing(8)
        self.badge = StatusBadge(
            "建议保留" if is_keep else "重复图片",
            "success" if is_keep else "warning",
        )
        # 组内互斥单选：左右两张都可以点，但只能选中一个删除目标
        self.delete_check = CheckBox("删除")
        self.delete_check.setToolTip(
            "选择本组要删除的那一张；本地文件进回收站，网络位置为永久删除。"
        )
        self.delete_check.setChecked(is_delete_choice)
        self.delete_check.clicked.connect(
            lambda checked, i=self.index: self.deleteToggled.emit(i, checked)
        )
        row.addWidget(self.badge)
        row.addStretch(1)
        row.addWidget(self.delete_check)
        top.addLayout(row)

        self.folder_button = secondary_button(
            "删除此文件夹中所有已存在的"
        )
        self.folder_button.setToolTip(
            "删除该图片所属文件夹里所有已在对面文件夹存在的图片；"
            "本地文件进回收站，网络位置为永久删除。"
        )
        # 长文字按钮留足宽度，避免被压缩成省略号
        self.folder_button.setMinimumWidth(
            max(200, self.folder_button.sizeHint().width() + 8)
        )
        self.folder_button.clicked.connect(
            lambda: self.folderCleanRequested.emit(self.image.path)
        )
        top.addWidget(self.folder_button)
        self.body.addLayout(top)

        self.image_label = _PreviewImageLabel()
        self.image_label.setObjectName("previewImage")
        self.image_label.setAlignment(Qt.AlignmentFlag.AlignCenter)
        self.image_label.setMinimumHeight(_THUMB_EDGE)
        self.image_label.setCursor(Qt.CursorShape.PointingHandCursor)
        self.image_label.setToolTip("双击查看大图（可缩放、拖动、全屏）")
        self.image_label.doubleClicked.connect(
            lambda: self.zoomRequested.emit(self.image.path)
        )
        if pixmap.isNull():
            self.image_label.setText("无法预览（文件损坏或格式不受支持）")
        else:
            self.image_label.setPixmap(pixmap)
        self.body.addWidget(self.image_label)

        # 路径必须完整可读：自动换行，不做中间省略
        path_label = QLabel(image.path)
        path_label.setWordWrap(True)
        path_label.setTextInteractionFlags(
            Qt.TextInteractionFlag.TextSelectableByMouse
        )
        path_label.setToolTip(image.path)
        self.body.addWidget(path_label)

        if folder_line:
            stat_label = QLabel(folder_line)
            stat_label.setObjectName("cardHint")
            stat_label.setWordWrap(True)
            stat_label.setToolTip(folder_line)
            self.body.addWidget(stat_label)

        modified = ""
        if image.mtime:
            from datetime import datetime

            modified = datetime.fromtimestamp(image.mtime).strftime(
                "%Y-%m-%d %H:%M"
            )
        meta = QLabel(
            f"分辨率 {image.width} × {image.height}  ·  "
            f"体积 {format_size(image.filesize)}  ·  "
            f"格式 {Path(image.path).suffix.upper().lstrip('.') or '—'}"
            + (f"  ·  修改于 {modified}" if modified else "")
        )
        meta.setObjectName("cardHint")
        meta.setWordWrap(True)
        self.body.addWidget(meta)

        actions = QHBoxLayout()
        actions.setSpacing(8)
        open_button = secondary_button("打开所在文件夹")
        open_button.clicked.connect(self._open_folder)
        zoom_button = secondary_button("查看大图")
        zoom_button.clicked.connect(
            lambda: self.zoomRequested.emit(self.image.path)
        )
        actions.addWidget(open_button)
        actions.addWidget(zoom_button)
        actions.addStretch(1)
        self.body.addLayout(actions)

    def _open_folder(self) -> None:
        QDesktopServices.openUrl(
            QUrl.fromLocalFile(str(Path(self.image.path).parent))
        )



class DuplicatePreviewWindow(QWidget):
    """重复图片对比预览窗口；关闭只是隐藏，页面会复用同一实例。"""

    trashed = Signal(dict)

    def __init__(
        self,
        services: AppServices,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        # 显式声明标题栏与最小化 / 最大化 / 关闭按钮。Qt 6 的 Qt.Window 只是
        # 窗口类型位，不含这些提示位；缺失时窗口在 Windows 上最小化只会留下
        # 一条没有客户区的标题栏残影，而不是正常收进任务栏。
        self.setWindowFlags(
            Qt.WindowType.Window
            | Qt.WindowType.WindowTitleHint
            | Qt.WindowType.WindowSystemMenuHint
            | Qt.WindowType.WindowMinimizeButtonHint
            | Qt.WindowType.WindowMaximizeButtonHint
            | Qt.WindowType.WindowCloseButtonHint
        )
        self.setWindowTitle("重复图片预览 — sakura")
        self.setWindowIcon(app_icon())
        self.resize(1320, 820)
        self.setMinimumSize(1200, 600)
        self._services = services
        self._groups: list[DuplicateGroup] = []
        self._current = 0
        self._thresholds = Thresholds()
        self._scan_result: ScanResult | None = None
        self._removed_paths: set[str] = set()
        # 组索引 -> 用户选择的「删除」图片索引；未设置的组用画质规则默认选
        self._delete_choice: dict[int, int] = {}
        # 列表图标 44px 与卡片 300px 缩略图必须分开缓存
        self._thumbs: dict[tuple[str, int], QPixmap] = {}
        # 列表图标分批解码：令牌变化即丢弃上一轮未完成的加载
        self._icon_token = 0
        self._icon_pending: list[tuple[int, str]] | None = None
        self._icon_cursor = 0
        self._cards: list[_ImageCard] = []
        self._placed = False

        outer = QVBoxLayout(self)
        outer.setContentsMargins(18, 16, 18, 16)
        outer.setSpacing(12)

        header = QHBoxLayout()
        header.setSpacing(8)
        title = QLabel("重复图片预览")
        title.setObjectName("cardTitle")
        self._counter = QLabel("0 组")
        self._counter.setObjectName("cardHint")
        header.addWidget(title)
        header.addWidget(self._counter)
        header.addStretch(1)
        self._prev_button = secondary_button("上一组")
        self._prev_button.clicked.connect(lambda: self.select_group(self._current - 1))
        self._next_button = secondary_button("下一组")
        self._next_button.clicked.connect(lambda: self.select_group(self._current + 1))
        self._export_button = secondary_button("导出结果")
        self._export_button.clicked.connect(self._export)
        self._trash_current = primary_button("清理当前组")
        self._trash_current.clicked.connect(lambda: self._trash(all_groups=False))
        self._trash_low = primary_button("删除画质较低的一组")
        self._trash_low.setToolTip(
            "按文件大小优先、大小相同比分辨率，删除每组中画质较低的那张"
        )
        self._trash_low.clicked.connect(self._trash_low_quality)
        self._trash_all = primary_button("清理全部组")
        self._trash_all.clicked.connect(lambda: self._trash(all_groups=True))
        close_button = secondary_button("关闭")
        close_button.clicked.connect(self.close)
        for button in (
            self._prev_button,
            self._next_button,
            self._export_button,
            self._trash_current,
            self._trash_low,
            self._trash_all,
            close_button,
        ):
            header.addWidget(button)
            # 文字完整显示：空间紧张时也不把按钮压到只剩省略号
            button.setMinimumWidth(max(96, button.sizeHint().width() + 16))
        outer.addLayout(header)

        splitter = QSplitter(Qt.Orientation.Horizontal)
        splitter.setHandleWidth(6)

        left = QWidget()
        left_layout = QVBoxLayout(left)
        left_layout.setContentsMargins(0, 0, 0, 0)
        left_layout.setSpacing(6)
        left_label = QLabel("重复组")
        left_label.setObjectName("fieldLabel")
        self._list = QListWidget()
        self._list.setIconSize(QSize(44, 44))
        self._list.currentRowChanged.connect(self._on_list_row)
        left_layout.addWidget(left_label)
        left_layout.addWidget(self._list, 1)
        splitter.addWidget(left)

        self._scroll = QScrollArea()
        self._scroll.setWidgetResizable(True)
        self._scroll.setFrameShape(QScrollArea.Shape.NoFrame)
        splitter.addWidget(self._scroll)
        splitter.setSizes((230, 900))
        splitter.setStretchFactor(1, 1)
        outer.addWidget(splitter, 1)

        self._footer = status_label("选择左侧的重复组查看对比。")
        outer.addWidget(self._footer)

        self._render_empty()
        install_rounded_scrollbars(self)

    # ---------------- 窗口行为 ----------------
    def showEvent(self, event) -> None:
        super().showEvent(event)
        if self._placed:
            return
        self._placed = True
        parent = self.parentWidget()
        screen = self.screen() or QGuiApplication.primaryScreen()
        if parent is not None:
            center = parent.mapToGlobal(parent.rect().center())
            self.move(center - self.rect().center())
        elif screen is not None:
            # 独立窗口（父窗口为空）时居中显示，避免落到屏幕左上角
            area = screen.availableGeometry()
            self.move(
                area.center().x() - self.width() // 2,
                area.center().y() - self.height() // 2,
            )
        if screen is not None:
            area = screen.availableGeometry()
            pos = self.pos()
            self.move(
                max(area.left(), min(pos.x(), area.right() - self.width())),
                max(area.top(), min(pos.y(), area.bottom() - self.height())),
            )

    # ---------------- 数据 ----------------
    def set_groups(
        self,
        groups: list[DuplicateGroup],
        trashed_paths: set[str] | None = None,
        thresholds: Thresholds | None = None,
        scan_result: ScanResult | None = None,
    ) -> None:
        removed = trashed_paths or set()
        self._thresholds = thresholds or Thresholds()
        self._scan_result = scan_result
        self._removed_paths = set(removed)
        self._delete_choice = {}
        self._groups = []
        for group in groups:
            keep = group.keep_image
            keep_path = keep.path if keep else ""
            images = [
                image for image in group.images if image.path not in removed
            ]
            if len(images) < 2:
                continue
            keep_index = next(
                (
                    index
                    for index, image in enumerate(images)
                    if image.path == keep_path
                ),
                0,
            )
            self._groups.append(
                DuplicateGroup(
                    images=list(images),
                    keep=keep_index,
                    diagnostics=list(group.diagnostics),
                )
            )
        self._current = 0
        self._fill_list()

    def select_group(self, row: int) -> None:
        if not self._groups:
            self._current = 0
            self._render_empty()
            return
        self._current = max(0, min(row, len(self._groups) - 1))
        if self._list.currentRow() != self._current:
            self._list.setCurrentRow(self._current)
        else:
            self._render_group()

    # ---------------- 渲染 ----------------
    def _fill_list(self) -> None:
        # 每次重建列表都换一个令牌，让上一轮的图标加载任务自动失效
        self._icon_token += 1
        self._list.blockSignals(True)
        self._list.clear()
        pending: list[tuple[int, str]] = []
        for row, group in enumerate(self._groups):
            keep = group.keep_image
            name = Path(keep.path).name if keep else "—"
            item = QListWidgetItem(
                f"第 {row + 1} 组  ·  {len(group.images)} 张\n保留：{name}"
            )
            self._list.addItem(item)
            if keep is not None:
                pending.append((row, keep.path))
        if self._groups:
            self._list.setCurrentRow(min(self._current, len(self._groups) - 1))
        self._list.blockSignals(False)
        self._icon_pending = pending
        self._icon_cursor = 0
        # 列表图标分批解码：几十上百组时逐张解码会把窗口打开拖到一两秒
        if pending:
            token = self._icon_token
            QTimer.singleShot(0, lambda: self._load_list_icons(token))
        has_groups = bool(self._groups)
        for button in (
            self._prev_button,
            self._next_button,
            self._export_button,
            self._trash_current,
            self._trash_low,
            self._trash_all,
        ):
            button.setEnabled(has_groups)
        self._counter.setText(f"共 {len(self._groups)} 组")
        if has_groups:
            self._render_group()
        else:
            self._render_empty()

    def _load_list_icons(self, token: int, batch: int = 6) -> None:
        if token != self._icon_token:
            return
        pending = self._icon_pending
        if pending is None:
            return
        done = 0
        while self._icon_cursor < len(pending) and done < batch:
            row, path = pending[self._icon_cursor]
            self._icon_cursor += 1
            done += 1
            pixmap = self._thumbnail(path, 44)
            item = self._list.item(row)
            if item is not None and not pixmap.isNull():
                item.setIcon(QIcon(pixmap))
        if self._icon_cursor < len(pending):
            QTimer.singleShot(0, lambda: self._load_list_icons(token))

    def _on_list_row(self, row: int) -> None:
        if 0 <= row < len(self._groups):
            self._current = row
            self._render_group()

    def _swap_content(self) -> QVBoxLayout:
        old = self._scroll.takeWidget()
        if old is not None:
            old.deleteLater()
        content = QWidget()
        layout = QVBoxLayout(content)
        layout.setContentsMargins(4, 0, 8, 0)
        layout.setSpacing(12)
        self._scroll.setWidget(content)
        return layout

    def _render_empty(self) -> None:
        layout = self._swap_content()
        layout.addWidget(
            EmptyState(
                "暂无可预览的重复组",
                "执行查找后打开预览，或清理完的组已从列表移除。",
            )
        )
        layout.addStretch(1)
        self._footer.setText("暂无可预览的重复组。")

    def _render_group(self) -> None:
        if not (0 <= self._current < len(self._groups)):
            return
        group = self._groups[self._current]
        layout = self._swap_content()

        layout.addWidget(self._build_diagnostic(group))

        grid = QGridLayout()
        grid.setSpacing(12)
        self._cards = []
        default_choice = lowest_quality_index(group.images)
        choice = self._delete_choice.get(self._current, default_choice)
        if not (0 <= choice < len(group.images)):
            choice = default_choice
        for index, image in enumerate(group.images):
            card = _ImageCard(
                image,
                index,
                index == group.keep,
                self._thumbnail(image.path),
                self._folder_line(image),
                is_delete_choice=(index == choice),
            )
            card.folderCleanRequested.connect(self._clean_folder)
            card.zoomRequested.connect(self._open_viewer)
            card.deleteToggled.connect(self._on_delete_choice)
            grid.addWidget(card, index // 2, index % 2)
            self._cards.append(card)
        layout.addLayout(grid)
        layout.addStretch(1)

        self._footer.setText(
            f"第 {self._current + 1}/{len(self._groups)} 组 · "
            f"本组选中 1 张删除，预计释放 "
            f"{format_size(group.images[choice].filesize)}。"
        )

    def _folder_line(self, image: ImageInfo) -> str:
        """每张图片所属文件夹的重复分布，帮助判断该往哪个方向合并。"""
        result = self._scan_result
        if result is None:
            return ""
        stat = result.path_to_stat.get(image.path)
        if stat is None:
            return ""
        other = (
            "另一文件夹" if result.folder_scope == "roots" else "其它目录"
        )
        percent = f"{stat.ratio * 100:.0f}%"
        return (
            f"所在文件夹：{stat.label}  ·  共 {stat.total} 张图片 / "
            f"{stat.duplicated} 张存在于{other}（{percent}）"
        )

    def _open_viewer(self, _focus_path: str) -> None:
        """打开整组对比查看器；保持组内顺序，建议保留项在左上。"""
        if not (0 <= self._current < len(self._groups)):
            return
        group = self._groups[self._current]
        paths = [image.path for image in group.images]
        roles = [
            "建议保留" if index == group.keep else f"重复图片 {index}"
            for index in range(len(paths))
        ]
        fallbacks = [self._thumbnail(path) for path in paths]
        dialog = ImageViewerDialog(paths, roles, fallbacks, self)
        dialog.exec()

    def _build_diagnostic(self, group: DuplicateGroup) -> Card:
        card = Card("三层判定诊断")
        thresholds = self._thresholds
        rows = (
            (
                "第一层 pHash 分桶",
                "同桶（汉明距离 0）",
                "完全相同",
                True,
            ),
            (
                "第二层 精细哈希",
                "dHash / wHash / colorHash",
                "三项全部相同",
                True,
            ),
            (
                "第三层 平均 SSIM",
                f"{group.mean_ssim():.6f}",
                f"≥ {thresholds.ssim_mean:.2f}",
                group.mean_ssim() >= thresholds.ssim_mean,
            ),
            (
                "第三层 局部最小 SSIM",
                f"{group.min_ssim():.6f}",
                f"≥ {thresholds.ssim_min:.2f}",
                group.min_ssim() >= thresholds.ssim_min,
            ),
            (
                "第三层 最大连通差异区域",
                f"{group.max_area()} px",
                f"< {thresholds.local_min_area} px",
                group.max_area() < thresholds.local_min_area,
            ),
            (
                "组内通过的重复对",
                f"{len(group.diagnostics)} 对",
                "—",
                True,
            ),
        )
        table = QGridLayout()
        table.setHorizontalSpacing(12)
        table.setVerticalSpacing(6)
        for row, (name, value, limit, passed) in enumerate(rows):
            name_label = QLabel(name)
            name_label.setObjectName("fieldLabel")
            value_label = QLabel(value)
            limit_label = QLabel(limit)
            limit_label.setObjectName("cardHint")
            badge = StatusBadge(
                "通过" if passed else "未通过",
                "success" if passed else "danger",
            )
            table.addWidget(name_label, row, 0)
            table.addWidget(value_label, row, 1)
            table.addWidget(limit_label, row, 2)
            table.addWidget(badge, row, 3)
        table.setColumnStretch(1, 1)
        card.body.addLayout(table)
        return card

    # ---------------- 缩略图 ----------------
    def _thumbnail(self, path: str, edge: int = _THUMB_EDGE) -> QPixmap:
        key = (path, edge)
        cached = self._thumbs.get(key)
        if cached is not None:
            return cached
        pixmap = QPixmap()
        try:
            reader = QImageReader(path)
            if reader.canRead():
                size = reader.size()
                if size.isValid() and max(size.width(), size.height()) > edge:
                    scale = edge / max(size.width(), size.height())
                    reader.setScaledSize(
                        QSize(
                            max(1, round(size.width() * scale)),
                            max(1, round(size.height() * scale)),
                        )
                    )
                pixmap = QPixmap.fromImage(reader.read())
        except Exception:
            pixmap = QPixmap()
        if len(self._thumbs) >= _THUMB_CACHE_LIMIT:
            self._thumbs.pop(next(iter(self._thumbs)))
        self._thumbs[key] = pixmap
        return pixmap

    # ---------------- 交互 ----------------
    def _default_choice(self, group: DuplicateGroup) -> int:
        return lowest_quality_index(group.images)

    def _on_delete_choice(self, index: int, checked: bool) -> None:
        """组内互斥：只能选中一个删除目标，且不允许一个都不选。"""
        if not checked:
            if 0 <= index < len(self._cards):
                self._cards[index].delete_check.setChecked(True)
            return
        self._delete_choice[self._current] = index
        for position, card in enumerate(self._cards):
            if position != index:
                card.delete_check.setChecked(False)

    def _target_for_group(
        self, index: int, group: DuplicateGroup
    ) -> str | None:
        choice = self._delete_choice.get(index)
        if choice is None:
            choice = self._default_choice(group)
        # 当前组以界面上的实际勾选为准
        if index == self._current and self._cards:
            for position, card in enumerate(self._cards):
                if card.delete_check.isChecked():
                    choice = position
                    break
        if 0 <= choice < len(group.images):
            return group.images[choice].path
        return None

    def _collect_targets(self, all_groups: bool) -> list[str]:
        if all_groups:
            targets: list[str] = []
            for index, group in enumerate(self._groups):
                path = self._target_for_group(index, group)
                if path and path not in targets:
                    targets.append(path)
            return targets
        if not (0 <= self._current < len(self._groups)):
            return []
        path = self._target_for_group(
            self._current, self._groups[self._current]
        )
        return [path] if path else []

    def _trash_low_quality(self) -> None:
        """按画质规则（文件大小优先，相同比分辨率）批量删除。"""
        targets: list[str] = []
        for group in self._groups:
            index = lowest_quality_index(group.images)
            if 0 <= index < len(group.images):
                targets.append(group.images[index].path)
        targets = list(dict.fromkeys(targets))
        if not targets:
            self._footer.setText("没有可清理的低画质图片。")
            return
        self._execute_cleanup(
            targets,
            context="按画质规则（文件大小优先，大小相同比分辨率）",
        )

    def _trash(self, all_groups: bool) -> None:
        targets = self._collect_targets(all_groups)
        if not targets:
            self._footer.setText("没有勾选任何待清理的图片。")
            return
        self._execute_cleanup(targets)

    def _stat_key(self, path: str) -> str | None:
        result = self._scan_result
        if result is None:
            return None
        stat = result.path_to_stat.get(path)
        return stat.path if stat is not None else None

    def _clean_folder(self, image_path: str) -> None:
        """删除该图片所属文件夹里所有已在对面存在的图片。"""
        result = self._scan_result
        if result is None:
            self._footer.setText("缺少扫描统计，无法按文件夹清理。")
            return
        stat = result.path_to_stat.get(image_path)
        if stat is None:
            self._footer.setText("未找到该图片所属文件夹的统计信息。")
            return

        # 只清理「当前仍在对面存在」的：所在组里还有其它文件夹的图片
        active: set[str] = set()
        for group in self._groups:
            keys = {
                key
                for key in (
                    self._stat_key(image.path) for image in group.images
                )
                if key
            }
            if len(keys) > 1:
                active.update(image.path for image in group.images)

        candidates = [
            path
            for path in result.folder_duplicates.get(stat.path, [])
            if path in active and path not in self._removed_paths
        ]
        if not candidates:
            self._footer.setText(
                f"「{stat.label}」中没有仍在对面存在的图片可清理。"
            )
            return
        self._execute_cleanup(
            candidates,
            context=(
                f"文件夹「{stat.label}」中有 {len(candidates)} 张图片"
                "已在对面文件夹存在"
            ),
        )

    def _execute_cleanup(
        self, targets: list[str], context: str = ""
    ) -> None:
        """两种清理入口共用的确认、快照校验、分流删除与日志。"""
        targets = list(dict.fromkeys(targets))
        if not targets:
            return
        network_paths = {
            path for path in targets if is_network_path(path)
        }
        local_count = len(targets) - len(network_paths)

        box = QMessageBox(self)
        box.setIcon(QMessageBox.Icon.Warning)
        prefix = f"{context}。\n" if context else ""
        if network_paths:
            box.setWindowTitle("确认清理（含永久删除）")
            box.setText(
                prefix
                + f"即将清理 {len(targets)} 个图片文件："
                + f"{local_count} 个移入回收站（可恢复），"
                + f"{len(network_paths)} 个位于网络位置，将永久删除且无法恢复。"
            )
            warning = "⚠️ 网络位置没有回收站，这部分文件删除后无法恢复！"
            action = "确认清理"
        else:
            box.setWindowTitle("确认移入回收站")
            box.setText(
                prefix
                + f"即将把 {len(targets)} 个图片文件移入系统回收站（可恢复）。"
            )
            warning = ""
            action = "移入回收站"

        preview = "\n".join(Path(path).name for path in targets[:20])
        if len(targets) > 20:
            preview += f"\n另有 {len(targets) - 20} 个文件未列出"
        box.setInformativeText(
            (warning + "\n\n" if warning else "")
            + f"{preview}\n\n执行前会核对文件大小与修改时间，"
            "有变化的文件会被跳过；完整清单会写入日志。"
        )
        yes = box.addButton(action, QMessageBox.ButtonRole.AcceptRole)
        no = box.addButton("取消", QMessageBox.ButtonRole.RejectRole)
        box.setDefaultButton(no)
        box.exec()
        if box.clickedButton() is not yes:
            return

        infos: dict[str, ImageInfo] = {}
        for group in self._groups:
            for image in group.images:
                infos[image.path] = image

        outcomes: dict[str, bool] = {}
        errors: dict[str, str] = {}
        permanent: set[str] = set()
        for path in targets:
            info = infos.get(path)
            try:
                stat = os.stat(path)
                changed = info is not None and (
                    stat.st_size != info.filesize
                    or abs(stat.st_mtime - info.mtime) > 0.001
                )
                if changed:
                    outcomes[path] = False
                    errors[path] = "预览后文件已被修改，已跳过"
                    continue
                # QPixmap 加载完即释放文件句柄，不会像浏览器那样锁住图片。
                for key in [k for k in self._thumbs if k[0] == path]:
                    self._thumbs.pop(key, None)
                if path in network_paths:
                    # 网络共享没有回收站，直接永久删除
                    ok, reason = delete_permanently(path)
                    outcomes[path] = ok
                    if ok:
                        permanent.add(path)
                    else:
                        errors[path] = reason
                else:
                    handle = QFile(path)
                    ok = handle.moveToTrash()
                    outcomes[path] = ok
                    if not ok:
                        errors[path] = handle.errorString()
            except OSError as exc:
                outcomes[path] = False
                errors[path] = str(exc)

        succeeded = {path for path, ok in outcomes.items() if ok}
        self._removed_paths.update(succeeded)
        self._apply_removed(succeeded)
        # 清理后完全变空的目录（没有文件也没有子目录）一并删除，扫描根目录除外
        empty_dirs = remove_empty_dirs(
            sorted(succeeded),
            self._scan_result.roots if self._scan_result else [],
        )
        self.trashed.emit(outcomes)
        self._log_trash(outcomes, errors, permanent, empty_dirs)

        failed = len(outcomes) - len(succeeded)
        parts = [f"已清理 {len(succeeded)} 个文件"]
        parts.append(
            f"其中 {len(permanent)} 个网络位置文件已永久删除"
            if permanent
            else "均移入回收站（可恢复）"
        )
        if empty_dirs:
            parts.append(f"顺带删除 {len(empty_dirs)} 个已清空的文件夹")
        if failed:
            parts.append(f"失败 {failed} 个（详情见日志）")
        self._footer.setText("，".join(parts) + "。")

    def _apply_removed(self, removed: set[str]) -> None:
        if not removed:
            return
        rebuilt: list[DuplicateGroup] = []
        for group in self._groups:
            keep = group.keep_image
            keep_path = keep.path if keep else ""
            images = [
                image for image in group.images if image.path not in removed
            ]
            if len(images) < 2:
                continue
            keep_index = next(
                (
                    index
                    for index, image in enumerate(images)
                    if image.path == keep_path
                ),
                0,
            )
            rebuilt.append(
                DuplicateGroup(
                    images=images,
                    keep=keep_index,
                    diagnostics=[
                        diag
                        for diag in group.diagnostics
                        if diag.left not in removed and diag.right not in removed
                    ],
                )
            )
        self._groups = rebuilt
        # 组列表已变化，旧的「组索引 -> 选择」映射不再有效
        self._delete_choice.clear()
        self._current = min(self._current, max(0, len(self._groups) - 1))
        self._fill_list()

    def _log_trash(
        self,
        outcomes: dict[str, bool],
        errors: dict[str, str],
        permanent: set[str],
        empty_dirs: list[str] | None = None,
    ) -> None:
        items = []
        for path, ok in outcomes.items():
            if not ok:
                items.append(f"失败：{path}（{errors.get(path, '未知原因')}）")
            elif path in permanent:
                items.append(f"已永久删除（网络位置，不可恢复）：{path}")
            else:
                items.append(f"已移入回收站：{path}")
        for folder in empty_dirs or []:
            items.append(f"已删除空文件夹：{folder}")
        succeeded = sum(1 for ok in outcomes.values() if ok)
        self._services.log_action(
            "重复图片查找",
            f"清理重复图片：成功 {succeeded}（其中永久删除 "
            f"{len(permanent)}），删除空文件夹 {len(empty_dirs or [])}，"
            f"失败 {len(outcomes) - succeeded}",
            items or ["没有选中的文件"],
        )

    def _export(self) -> None:
        if not self._groups:
            self._footer.setText("暂无结果可导出。")
            return
        target, _ = QFileDialog.getSaveFileName(
            self,
            "导出查重结果",
            str(Path.home() / "duplicate_images.csv"),
            "CSV 表格 (*.csv);;JSON 报告 (*.json)",
        )
        if not target:
            return
        if export_report(self._groups, target):
            self._footer.setText(f"结果已导出：{target}")
            self._services.log_action(
                "重复图片查找", f"导出查重结果：{target}"
            )
        else:
            QMessageBox.critical(self, "导出失败", f"无法写入文件：{target}")

"""音声：删除无音效文件夹（逐个审核 + 一键删除所有命中）。"""

from __future__ import annotations

import os
from pathlib import Path
from typing import cast

from PySide6.QtCore import QSettings, QSize, Qt, QThread, QUrl, Signal
from PySide6.QtGui import QBrush, QColor, QDesktopServices, QFont, QKeyEvent
from PySide6.QtWidgets import (
    QFrame,
    QHBoxLayout,
    QHeaderView,
    QLabel,
    QLineEdit,
    QPushButton,
    QTableWidget,
    QTableWidgetItem,
    QTreeWidget,
    QTreeWidgetItem,
    QWidget,
)

from ..core.no_sound_folders import (
    DEFAULT_KEYWORDS,
    DeleteOutcome,
    FolderMatch,
    TreeNode,
    build_context_tree,
    delete_folder,
    find_matching_folders,
    is_network_path,
    normalize_keyword,
    parse_keywords,
    qt_move_to_trash,
)
from ..flow_layout import FlowGroup
from ..message_box import QMessageBox
from ..services import AppServices
from ..widgets import (
    BusyButton,
    CheckBox,
    ElidedLabel,
    PathPicker,
    configure_table,
    field,
    install_rounded_scrollbars,
    secondary_button,
    status_colors,
    status_label,
)
from .base import BasePage, stop_worker

_PREFIX = "no_sound_folders/"
_PENDING = "等待审核"
_PROCESSING = "处理中：删除"
_SKIPPED = "已跳过"
_TAG_HEIGHT = 28  # 标签 / 「+」/ 编辑框统一高度，保证视觉对齐


class _TagLineEdit(QLineEdit):
    """关键词输入框：回车由外部接线提交，Esc 单独发信号用于取消。"""

    escapePressed = Signal()

    def keyPressEvent(self, event: QKeyEvent) -> None:
        if event.key() == Qt.Key.Key_Escape:
            self.escapePressed.emit()
            event.accept()
            return
        super().keyPressEvent(event)


class _KeywordTag(QFrame):
    """一个胶囊关键词标签：文字 + 末尾 × 删除按钮。"""

    removed = Signal(str)

    def __init__(self, text: str, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setObjectName("keywordTag")
        self.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)
        self.setFixedHeight(_TAG_HEIGHT)
        self._text = text

        layout = QHBoxLayout(self)
        layout.setContentsMargins(10, 0, 6, 0)
        layout.setSpacing(6)
        label = QLabel(text)
        label.setObjectName("keywordTagLabel")
        label.setToolTip(text)
        close = QPushButton("×")
        close.setObjectName("keywordTagClose")
        close.setFixedSize(18, 18)
        close.setCursor(Qt.CursorShape.PointingHandCursor)
        close.setToolTip(f"删除标签「{text}」")
        close.clicked.connect(lambda: self.removed.emit(self._text))
        layout.addWidget(label, 0, Qt.AlignmentFlag.AlignVCenter)
        layout.addWidget(close, 0, Qt.AlignmentFlag.AlignVCenter)


class _AddTagButton(QPushButton):
    """「+」标签：FlowLayout 按 sizeHint 排布，需显式锁定等高尺寸。"""

    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__("+", parent)
        self.setFixedSize(30, _TAG_HEIGHT)

    def sizeHint(self) -> QSize:
        return QSize(30, _TAG_HEIGHT)


class _KeywordEditor(QFrame):
    """与关键词标签等高的胶囊编辑框：输入 + × 取消 + ✓ 添加。"""

    committed = Signal()
    cancelled = Signal()

    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setObjectName("keywordEditor")
        self.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)
        self.setFixedHeight(_TAG_HEIGHT)

        layout = QHBoxLayout(self)
        layout.setContentsMargins(10, 0, 4, 0)
        layout.setSpacing(4)
        self.input = _TagLineEdit()
        self.input.setObjectName("keywordEditorInput")
        self.input.setPlaceholderText("输入关键词")
        self.input.setFixedWidth(150)
        self.input.setFrame(False)
        self.input.returnPressed.connect(self.committed.emit)
        self.input.escapePressed.connect(self.cancelled.emit)
        layout.addWidget(self.input, 0, Qt.AlignmentFlag.AlignVCenter)

        self.cancel_button = QPushButton("×")
        self.cancel_button.setObjectName("keywordCancel")
        self.cancel_button.setToolTip("取消")
        self.confirm_button = QPushButton("✓")
        self.confirm_button.setObjectName("keywordConfirm")
        self.confirm_button.setToolTip("添加关键词")
        for button in (self.cancel_button, self.confirm_button):
            button.setFixedSize(18, 18)
            button.setCursor(Qt.CursorShape.PointingHandCursor)
            layout.addWidget(button, 0, Qt.AlignmentFlag.AlignVCenter)
        self.cancel_button.clicked.connect(lambda: self.cancelled.emit())
        self.confirm_button.clicked.connect(lambda: self.committed.emit())


class _ScanWorker(QThread):
    progress = Signal(int)
    done = Signal(object)

    def __init__(self, root: str, keywords: list[str], parent=None) -> None:
        super().__init__(parent)
        self._root = root
        self._keywords = keywords
        self._cancelled = False

    def cancel(self) -> None:
        self._cancelled = True

    def run(self) -> None:
        matches = find_matching_folders(
            self._root,
            self._keywords,
            self.progress.emit,
            lambda: self._cancelled,
        )
        self.done.emit(matches)


class _DeleteWorker(QThread):
    item_done = Signal(str, object)
    done = Signal(int, int)

    def __init__(self, paths: list[str], root: str, parent=None) -> None:
        super().__init__(parent)
        self._paths = paths
        self._root = root
        self._cancelled = False

    def cancel(self) -> None:
        self._cancelled = True

    def run(self) -> None:
        succeeded = 0
        failed = 0
        for path in self._paths:
            if self._cancelled:
                break
            try:
                outcome = delete_folder(
                    path, self._root, trash_func=qt_move_to_trash
                )
            except Exception as exc:  # noqa: BLE001 - 单个失败不中断整批
                outcome = DeleteOutcome(False, "", str(exc))
            self.item_done.emit(path, outcome)
            if outcome.ok:
                succeeded += 1
            else:
                failed += 1
        self.done.emit(succeeded, failed)


class NoSoundFoldersPage(BasePage):
    """扫描「无音效」文件夹，逐个查看上下文后删除，或一键删除所有命中。"""

    def __init__(
        self,
        services: AppServices,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._services = services
        self._worker: QThread | None = None
        self._busy_flag = False
        self._matches: list[FolderMatch] = []
        self._states: dict[str, str] = {}
        self._current = -1
        self._scan_root = ""
        self._loading = True
        self._keywords: list[str] = []
        self._tag_widgets: list[_KeywordTag] = []

        self._build_scan_card()
        # 统计卡紧贴审核卡片上方
        self._metrics = self.add_metric_row(
            [
                ("命中文件夹", "0"),
                ("已删除", "0"),
                ("已跳过", "0"),
                ("等待审核", "0"),
            ]
        )
        self._build_review_card()
        self._build_result_card()
        self._load_settings()
        self._show_current()
        self._update_actions()
        install_rounded_scrollbars(self)

    # ---------------- 界面 ----------------
    def _build_scan_card(self) -> None:
        body = self.add_card("扫描设置")

        self._root = PathPicker("选择音声作品根目录（支持网络共享）", "dir")
        self._root.pathChanged.connect(lambda _text: self._save_settings())
        body.addWidget(field("目标根目录", self._root))

        self._tags_box = FlowGroup()
        self._tags_box.setObjectName("keywordTagsBox")
        self._tags_box.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)
        self._tags_flow = self._tags_box.flow
        self._tags_flow.setContentsMargins(12, 10, 12, 10)
        self._add_tag_button = _AddTagButton(self._tags_box)
        self._add_tag_button.setObjectName("keywordAddTag")
        self._add_tag_button.setToolTip("新增关键词标签")
        self._add_tag_button.setCursor(Qt.CursorShape.PointingHandCursor)
        self._add_tag_button.clicked.connect(self._begin_add_keyword)
        self._keyword_editor = _KeywordEditor(self._tags_box)
        self._keyword_input = self._keyword_editor.input
        self._keyword_editor.committed.connect(self._commit_keyword)
        self._keyword_editor.cancelled.connect(self._cancel_keyword)
        self._set_editor_visible(False)
        self._tags_flow.addWidget(self._add_tag_button)
        self._tags_flow.addWidget(self._keyword_editor)
        body.addWidget(field("关键词标签", self._tags_box))

        actions = QHBoxLayout()
        actions.setSpacing(8)
        self._scan_button = BusyButton("开始扫描")
        self._scan_button.setObjectName("primaryButton")
        self._scan_button.clicked.connect(self._start_scan)
        self._restore_button = secondary_button("恢复默认关键词")
        self._restore_button.clicked.connect(self._restore_defaults)
        self._stop_button = secondary_button("停止当前任务")
        self._stop_button.clicked.connect(self._stop_task)
        actions.addWidget(self._scan_button)
        actions.addWidget(self._restore_button)
        actions.addWidget(self._stop_button)
        actions.addStretch(1)
        body.addLayout(actions)

        self._status = status_label("选择根目录并设置关键词后点击「开始扫描」。")
        body.addWidget(self._status)

    def _build_review_card(self) -> None:
        body = self.add_card("逐个审核")

        self._current_label = ElidedLabel("暂无待审核项")
        body.addWidget(self._current_label)
        self._hit_label = status_label("")
        body.addWidget(self._hit_label)

        self._tree = QTreeWidget()
        self._tree.setHeaderHidden(True)
        self._tree.setMinimumHeight(220)
        self._tree.setObjectName("contextTree")
        body.addWidget(self._tree)

        nav = QHBoxLayout()
        nav.setSpacing(8)
        self._prev_button = secondary_button("上一项")
        self._prev_button.clicked.connect(self._prev)
        self._skip_button = secondary_button("跳过")
        self._skip_button.clicked.connect(self._skip_current)
        self._delete_button = BusyButton("删除此文件夹")
        self._delete_button.setObjectName("primaryButton")
        self._delete_button.clicked.connect(self._delete_current)
        self._next_button = secondary_button("下一项")
        self._next_button.clicked.connect(self._next)
        nav.addWidget(self._prev_button)
        nav.addWidget(self._skip_button)
        nav.addWidget(self._delete_button)
        nav.addWidget(self._next_button)
        nav.addStretch(1)
        body.addLayout(nav)

        bulk = QHBoxLayout()
        bulk.setSpacing(8)
        self._open_button = secondary_button("打开所在文件夹")
        self._open_button.clicked.connect(self._open_parent)
        self._delete_all_button = secondary_button("删除所有命中")
        self._delete_all_button.clicked.connect(self._delete_all)
        self._skip_confirm_box = CheckBox("删除时不再逐个确认（仅本次审核）")
        bulk.addWidget(self._open_button)
        bulk.addWidget(self._delete_all_button)
        bulk.addStretch(1)
        bulk.addWidget(self._skip_confirm_box)
        body.addLayout(bulk)

    def _build_result_card(self) -> None:
        body = self.add_card("全部结果", expand=True)
        self._table = QTableWidget(0, 4)
        self._table.setHorizontalHeaderLabels(
            ["#", "文件夹", "命中关键词", "状态"]
        )
        configure_table(self._table)
        header = self._table.horizontalHeader()
        header.setSectionResizeMode(0, QHeaderView.ResizeMode.ResizeToContents)
        header.setSectionResizeMode(1, QHeaderView.ResizeMode.Stretch)
        header.setSectionResizeMode(2, QHeaderView.ResizeMode.ResizeToContents)
        header.setSectionResizeMode(3, QHeaderView.ResizeMode.ResizeToContents)
        self._table.cellClicked.connect(lambda row, _col: self._set_index(row))
        body.addWidget(self._table)

    # ---------------- 关键词标签 ----------------
    def _set_editor_visible(self, visible: bool) -> None:
        """编辑框与「+」标签互斥显示；输入框显式同步，保证 isHidden() 可靠。"""
        self._keyword_editor.setVisible(visible)
        self._keyword_input.setVisible(visible)
        self._add_tag_button.setVisible(not visible)
        self._tags_flow.invalidate()
        self._tags_box.updateGeometry()

    def _render_tags(self) -> None:
        """按当前关键词列表重建标签，末尾固定 + 与（隐藏的）编辑框。"""
        for widget in self._tag_widgets:
            self._tags_flow.removeWidget(widget)
            widget.setParent(None)
            widget.deleteLater()
        self._tag_widgets.clear()
        self._tags_flow.removeWidget(self._add_tag_button)
        self._tags_flow.removeWidget(self._keyword_editor)
        self._set_editor_visible(False)

        for word in self._keywords:
            tag = _KeywordTag(word, self._tags_box)
            tag.removed.connect(self._remove_keyword)
            self._tags_flow.addWidget(tag)
            self._tag_widgets.append(tag)
        self._tags_flow.addWidget(self._add_tag_button)
        self._tags_flow.addWidget(self._keyword_editor)
        self._tags_flow.invalidate()
        self._tags_box.updateGeometry()

    def _begin_add_keyword(self) -> None:
        if not self._keyword_editor.isHidden():
            self._keyword_input.setFocus()
            return
        self._keyword_input.clear()
        self._set_editor_visible(True)
        self._keyword_input.setFocus()

    def _cancel_keyword(self) -> None:
        if self._keyword_editor.isHidden():
            return
        self._keyword_input.clear()
        self._set_editor_visible(False)

    def _commit_keyword(self) -> None:
        if self._keyword_editor.isHidden():
            return
        word = self._keyword_input.text().strip()
        self._keyword_input.clear()
        self._set_editor_visible(False)
        if not word:
            return
        norm = normalize_keyword(word)
        if any(normalize_keyword(item) == norm for item in self._keywords):
            QMessageBox.information(
                self,
                "关键词已存在",
                f"「{word}」与已有标签等价（不区分大小写 / 全角半角）。",
            )
            return
        self._keywords.append(word)
        self._render_tags()
        self._save_settings()

    def _remove_keyword(self, word: str) -> None:
        if word in self._keywords:
            self._keywords.remove(word)
            self._render_tags()
            self._save_settings()

    def _restore_defaults(self) -> None:
        self._keywords = list(DEFAULT_KEYWORDS)
        self._render_tags()
        self._save_settings()

    # ---------------- 配置 ----------------
    def _load_settings(self) -> None:
        settings = QSettings()
        self._root.set_path(str(settings.value(_PREFIX + "root", "") or ""))
        saved = str(settings.value(_PREFIX + "keywords", "") or "")
        self._keywords = parse_keywords(saved) if saved else list(DEFAULT_KEYWORDS)
        self._render_tags()
        self._loading = False

    def _save_settings(self) -> None:
        if self._loading:
            return
        settings = QSettings()
        settings.setValue(_PREFIX + "root", self._root.path())
        settings.setValue(_PREFIX + "keywords", "\n".join(self._keywords))

    # ---------------- 扫描 ----------------
    def _start_scan(self) -> None:
        root = self._root.path()
        if not root or not os.path.isdir(root):
            QMessageBox.warning(self, "目录无效", "请选择存在的音声作品根目录。")
            return
        words = list(self._keywords)
        if not words:
            QMessageBox.warning(self, "缺少关键词", "请至少添加一个关键词标签。")
            return

        self._save_settings()
        self._scan_root = root  # 审核期间改动输入框也不影响删除校验基准
        self._matches = []
        self._states = {}
        self._current = -1
        self._fill_table()
        self._show_current()
        self._refresh_metrics()

        worker = _ScanWorker(root, words, self)
        worker.progress.connect(self._on_scan_progress)
        worker.done.connect(self._on_scan_done)
        self._worker = worker
        self._busy_flag = True
        self._scan_button.set_busy(True)
        self._status.setText("正在扫描目录，请稍候……")
        self._update_actions()
        worker.start()

    def _on_scan_progress(self, count: int) -> None:
        self._status.setText(f"正在扫描目录…… 已发现 {count} 个文件夹。")

    def _on_scan_done(self, matches: object) -> None:
        self._finish_worker()
        self._scan_root = self._scan_root or self._root.path()
        self._scan_button.set_busy(False)
        self._busy_flag = False
        self._matches = list(matches)  # type: ignore[arg-type]
        self._states = {item.path: _PENDING for item in self._matches}
        self._fill_table()
        self._current = 0 if self._matches else -1
        self._status.setText(
            f"扫描完成：命中 {len(self._matches)} 个文件夹，请逐个审核。"
            if self._matches
            else "扫描完成：没有找到符合条件的文件夹，无需删除。"
        )
        self._services.log_action(
            "删除无音效文件",
            "扫描",
            [
                f"根目录：{self._scan_root}",
                f"关键词：{', '.join(self._keywords)}",
                f"命中 {len(self._matches)} 个文件夹",
            ],
        )
        self._show_current()
        self._refresh_metrics()
        self._update_actions()

    def _fill_table(self) -> None:
        self._table.setRowCount(len(self._matches))
        for index, match in enumerate(self._matches):
            values = [str(index + 1), match.path, match.keyword, _PENDING]
            for column, value in enumerate(values):
                item = QTableWidgetItem(value)
                if column == 0:
                    item.setTextAlignment(Qt.AlignmentFlag.AlignCenter)
                if column == 1:
                    item.setToolTip(match.path)
                if column == 3:
                    item.setToolTip(_PENDING)
                self._table.setItem(index, column, item)

    # ---------------- 审核 ----------------
    def _current_match(self) -> FolderMatch | None:
        if 0 <= self._current < len(self._matches):
            return self._matches[self._current]
        return None

    def _set_index(self, index: int) -> None:
        if not (0 <= index < len(self._matches)):
            return
        self._current = index
        self._table.selectRow(index)
        self._show_current()
        self._update_actions()

    def _prev(self) -> None:
        self._set_index(self._current - 1)

    def _next(self) -> None:
        self._set_index(self._current + 1)

    def _next_pending_index(self, after: int) -> int | None:
        total = len(self._matches)
        for index in list(range(after + 1, total)) + list(range(0, after + 1)):
            if self._states.get(self._matches[index].path) == _PENDING:
                return index
        return None

    def _show_current(self) -> None:
        self._tree.clear()
        match = self._current_match()
        if match is None:
            self._current_label.set_full_text("暂无待审核项")
            self._hit_label.setText("")
            return

        self._current_label.set_full_text(
            f"[{self._current + 1}/{len(self._matches)}] {match.path}"
        )
        self._current_label.setToolTip(match.path)
        self._hit_label.setText(
            f"命中关键词：{match.keyword}　状态："
            f"{self._states.get(match.path, _PENDING)}"
        )

        tree = build_context_tree(match.context_root, match.path)
        root_item = QTreeWidgetItem(self._tree)
        root_item.setText(0, f"{tree.name}（上下文结构预览）")
        root_item.setToolTip(0, tree.path)
        self._decorate(root_item, tree.role)
        root_item.setExpanded(True)
        self._tree.addTopLevelItem(root_item)
        target_item = self._add_tree_children(root_item, tree)
        if target_item is not None:
            self._tree.scrollToItem(target_item)

    def _decorate(self, item: QTreeWidgetItem, role: str) -> None:
        colors = status_colors()
        if role == "target":
            item.setBackground(0, QBrush(QColor(colors["danger"][0])))
            item.setForeground(0, QBrush(QColor(colors["danger"][1])))
            font = QFont(item.font(0))
            font.setBold(True)
            item.setFont(0, font)
        elif role == "child":
            item.setForeground(0, QBrush(QColor(colors["warning"][1])))
        elif role in ("ancestor", "hint"):
            item.setForeground(0, QBrush(QColor(colors["neutral"][1])))

    def _add_tree_children(
        self, parent_item: QTreeWidgetItem, node: TreeNode
    ) -> QTreeWidgetItem | None:
        target_item = None
        for child in node.children:
            item = QTreeWidgetItem(parent_item)
            label = child.name
            if child.role == "target":
                label = f"【待删除目标】 {label}"
            elif child.role == "child":
                label = f"{label}（将随父文件夹一并删除）"
            item.setText(0, label)
            item.setToolTip(0, child.path or label)
            self._decorate(item, child.role)
            item.setExpanded(child.role in ("ancestor", "target"))
            if child.role == "target":
                target_item = item
            if child.children:
                nested = self._add_tree_children(item, child)
                if nested is not None:
                    target_item = nested
        return target_item

    def _set_state(self, index: int, text: str, tooltip: str = "") -> None:
        match = self._matches[index]
        self._states[match.path] = text
        item = self._table.item(index, 3)
        if item is not None:
            item.setText(text)
            item.setToolTip(tooltip or text)

    def _refresh_metrics(self) -> None:
        states = list(self._states.values())
        self._metrics.set_value("命中文件夹", len(self._matches))
        self._metrics.set_value(
            "已删除", sum(1 for state in states if state.startswith("成功"))
        )
        self._metrics.set_value(
            "已跳过", sum(1 for state in states if state == _SKIPPED)
        )
        self._metrics.set_value(
            "等待审核", sum(1 for state in states if state == _PENDING)
        )

    def _skip_current(self) -> None:
        match = self._current_match()
        if match is None or self._states.get(match.path) != _PENDING:
            return
        self._set_state(self._current, _SKIPPED)
        self._services.log_action("删除无音效文件", "跳过", match.path)
        self._refresh_metrics()
        next_index = self._next_pending_index(self._current)
        if next_index is None:
            self._status.setText("审核完毕：没有剩余待审核文件夹。")
            self._show_current()
            self._update_actions()
        else:
            self._set_index(next_index)

    def _open_parent(self) -> None:
        match = self._current_match()
        if match is not None:
            QDesktopServices.openUrl(
                QUrl.fromLocalFile(str(Path(match.path).parent))
            )

    # ---------------- 删除 ----------------
    def _confirm_single_delete(self, path: str) -> str | None:
        """返回 'delete' / 'delete_no_prompt' / None（取消）。"""
        network = is_network_path(path)
        box = QMessageBox(self)
        box.setIcon(QMessageBox.Icon.Warning)
        box.setWindowTitle("确认删除（永久删除）" if network else "确认删除")
        box.setText(path)
        if network:
            box.setInformativeText("网络位置没有回收站，删除后无法恢复。")
        cancel = box.addButton("取消", QMessageBox.ButtonRole.RejectRole)
        delete = box.addButton("删除", QMessageBox.ButtonRole.AcceptRole)
        no_prompt = box.addButton(
            "删除并本次不再确认", QMessageBox.ButtonRole.AcceptRole
        )
        box.setDefaultButton(cancel)
        box.exec()
        clicked = box.clickedButton()
        if clicked is delete:
            return "delete"
        if clicked is no_prompt:
            return "delete_no_prompt"
        return None

    def _confirm_bulk_delete(self, paths: list[str]) -> bool:
        """弹出待删除文件夹的绝对路径清单，供逐条核对。"""
        network = sum(1 for path in paths if is_network_path(path))
        box = QMessageBox(self)
        box.setIcon(QMessageBox.Icon.Warning)
        box.setWindowTitle(f"删除所有命中（{len(paths)}）")
        if network:
            box.setInformativeText(
                f"其中 {network} 个位于网络位置，将永久删除且无法恢复。"
            )
        box.setDetailPaths(paths)
        cancel = box.addButton("取消", QMessageBox.ButtonRole.RejectRole)
        confirm = box.addButton("全部删除", QMessageBox.ButtonRole.AcceptRole)
        box.setDefaultButton(cancel)
        box.exec()
        return box.clickedButton() is confirm

    def _start_delete(self, paths: list[str]) -> None:
        if not paths:
            return
        for path in paths:
            index = next(
                (i for i, m in enumerate(self._matches) if m.path == path), -1
            )
            if index >= 0:
                self._set_state(index, _PROCESSING)

        worker = _DeleteWorker(paths, self._scan_root, self)
        worker.item_done.connect(self._on_delete_item)
        worker.done.connect(self._on_delete_done)
        self._worker = worker
        self._busy_flag = True
        self._delete_button.set_busy(True)
        self._status.setText(f"正在删除 {len(paths)} 个文件夹……")
        self._refresh_metrics()
        self._update_actions()
        worker.start()

    def _delete_current(self) -> None:
        match = self._current_match()
        if match is None or self._states.get(match.path) != _PENDING:
            return

        if not self._skip_confirm_box.isChecked():
            decision = self._confirm_single_delete(match.path)
            if decision is None:
                return
            if decision == "delete_no_prompt":
                self._skip_confirm_box.setChecked(True)
        self._start_delete([match.path])

    def _delete_all(self) -> None:
        # 仅未处理的命中项；已跳过的保留，与确认清单一致
        paths = [
            item.path
            for item in self._matches
            if self._states.get(item.path) == _PENDING
        ]
        if not paths:
            QMessageBox.information(
                self, "没有待审核项", "所有命中的文件夹都已处理完毕。"
            )
            return
        if not self._confirm_bulk_delete(paths):
            return
        self._start_delete(paths)

    def _on_delete_item(self, path: str, outcome: object) -> None:
        result = cast(DeleteOutcome, outcome)
        index = next(
            (i for i, m in enumerate(self._matches) if m.path == path), -1
        )
        if index >= 0:
            if result.ok:
                self._set_state(index, f"成功：{result.method}", path)
            else:
                self._set_state(
                    index, f"删除失败：{result.reason or '未知原因'}", path
                )
            self._refresh_metrics()
        action = (
            f"删除成功（{result.method}）"
            if result.ok
            else f"删除失败（{result.reason or '未知原因'}）"
        )
        self._services.log_action("删除无音效文件", action, path)

    def _on_delete_done(self, succeeded: int, failed: int) -> None:
        self._finish_worker()
        self._delete_button.set_busy(False)
        self._busy_flag = False
        # 中途停止时，未开始删除的项恢复为待审核，避免卡在「处理中」
        for index, match in enumerate(self._matches):
            if self._states.get(match.path) == _PROCESSING:
                self._set_state(index, _PENDING)
        next_index = self._next_pending_index(self._current)
        suffix = (
            "，仍有待审核项，已自动跳转"
            if next_index is not None
            else "，全部审核完毕"
        )
        self._status.setText(
            f"删除完成：成功 {succeeded}，失败 {failed}{suffix}。"
        )
        self._refresh_metrics()
        if next_index is not None:
            self._set_index(next_index)
        else:
            self._show_current()
            self._update_actions()

    # ---------------- 生命周期 ----------------
    def _finish_worker(self) -> None:
        worker = self._worker
        self._worker = None
        if worker is not None and worker.isRunning():
            worker.wait(1000)

    def _stop_task(self) -> None:
        worker = self._worker
        if worker is not None and hasattr(worker, "cancel"):
            worker.cancel()
            self._status.setText("正在停止当前任务……")

    def _update_actions(self) -> None:
        busy = self._busy_flag
        has_items = bool(self._matches)
        match = self._current_match()
        pending_current = (
            match is not None
            and self._states.get(match.path) == _PENDING
        )
        pending_total = sum(
            1 for state in self._states.values() if state == _PENDING
        )

        self._scan_button.setEnabled(not busy)
        self._restore_button.setEnabled(not busy)
        self._stop_button.setEnabled(busy)
        self._prev_button.setEnabled(not busy and self._current > 0)
        self._next_button.setEnabled(
            not busy and has_items and self._current < len(self._matches) - 1
        )
        self._skip_button.setEnabled(not busy and pending_current)
        self._delete_button.setEnabled(not busy and pending_current)
        self._open_button.setEnabled(not busy and match is not None)
        self._delete_all_button.setEnabled(not busy and pending_total > 0)
        self._skip_confirm_box.setEnabled(not busy)

    def is_busy(self) -> bool:
        return self._busy_flag

    def shutdown(self) -> None:
        stop_worker(self._worker)
        self._save_settings()

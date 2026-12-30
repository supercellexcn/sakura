"""Ctrl+K 命令面板：按标题与说明模糊搜索功能页、设置入口。"""

from __future__ import annotations

from PySide6.QtCore import QSize, Qt, Signal
from PySide6.QtGui import QKeyEvent
from PySide6.QtWidgets import (
    QDialog,
    QHBoxLayout,
    QLabel,
    QLineEdit,
    QListWidget,
    QListWidgetItem,
    QVBoxLayout,
    QWidget,
)

from .icons import make_pixmap
from .pages import CATEGORIES
from .theme_manager import ThemeManager
from .widgets import install_rounded_scrollbars


class CommandSearch(QLineEdit):
    """把上下键与 Esc 交给命令面板处理。"""

    navigate = Signal(int)
    escape = Signal()

    def keyPressEvent(self, event: QKeyEvent) -> None:
        key = event.key()
        if key == Qt.Key.Key_Up:
            self.navigate.emit(-1)
            return
        if key == Qt.Key.Key_Down:
            self.navigate.emit(1)
            return
        if key == Qt.Key.Key_Escape:
            self.escape.emit()
            return
        super().keyPressEvent(event)


class CommandPalette(QDialog):
    """非模态搜索面板，选中后通过信号交给主窗口执行。"""

    pageChosen = Signal(str)
    settingsChosen = Signal(str)

    def __init__(
        self, theme_manager: ThemeManager, parent: QWidget | None = None
    ) -> None:
        super().__init__(parent)
        self.setObjectName("commandPalette")
        self.setWindowTitle("搜索功能 · sakura")
        self.setMinimumSize(480, 340)
        self._theme_manager = theme_manager

        self._entries: list[tuple[str, str, str, str, str]] = []
        for category in CATEGORIES:
            for spec in category.pages:
                self._entries.append(
                    (
                        "page",
                        spec.key,
                        spec.title,
                        f"{category.title} · {spec.subtitle}",
                        spec.icon or "file",
                    )
                )
        self._entries.append(
            ("settings", "", "打开设置", "外观、背景、日志与工具路径", "gear")
        )
        self._entries.append(
            ("settings", "ffmpeg", "配置 FFmpeg", "指定 ffmpeg.exe 路径", "tool")
        )

        outer = QVBoxLayout(self)
        outer.setContentsMargins(14, 14, 14, 12)
        outer.setSpacing(10)

        self._search = CommandSearch()
        self._search.setObjectName("commandSearch")
        self._search.setPlaceholderText("搜索功能…")
        self._search.textChanged.connect(self._filter)
        self._search.returnPressed.connect(self._activate_current)
        self._search.navigate.connect(self._navigate)
        self._search.escape.connect(self.hide)
        outer.addWidget(self._search)

        self._list = QListWidget()
        self._list.setObjectName("commandList")
        self._list.itemActivated.connect(self._activate)
        self._list.itemClicked.connect(self._activate)
        outer.addWidget(self._list, 1)

        hint = QLabel("↑↓ 选择 · Enter 打开 · Esc 关闭")
        hint.setObjectName("commandHint")
        outer.addWidget(hint)

        self._filter("")
        install_rounded_scrollbars(self)
        theme_manager.changed.connect(self._filter_current)

    def reset(self) -> None:
        self._search.clear()
        self._filter("")
        self._search.setFocus()

    def _filter_current(self) -> None:
        self._filter(self._search.text())

    def _filter(self, text: str) -> None:
        tokens = [token.casefold() for token in text.split() if token]
        color = self._theme_manager.theme.icon_muted
        self._list.clear()
        for entry in self._entries:
            haystack = f"{entry[2]} {entry[3]}".casefold()
            if not all(token in haystack for token in tokens):
                continue
            item = QListWidgetItem()
            item.setData(Qt.ItemDataRole.UserRole, entry)
            item.setToolTip(entry[3])

            widget = QWidget()
            layout = QHBoxLayout(widget)
            layout.setContentsMargins(8, 6, 8, 6)
            layout.setSpacing(10)
            icon = QLabel()
            icon.setFixedSize(20, 20)
            icon.setPixmap(make_pixmap(entry[4], color, 18))
            layout.addWidget(icon)

            text_box = QVBoxLayout()
            text_box.setSpacing(2)
            title = QLabel(entry[2])
            title.setObjectName("commandTitle")
            subtitle = QLabel(entry[3])
            subtitle.setObjectName("commandSubtitle")
            text_box.addWidget(title)
            text_box.addWidget(subtitle)
            layout.addLayout(text_box, 1)

            hint = widget.sizeHint()
            item.setSizeHint(QSize(max(hint.width(), 320), max(hint.height(), 46)))
            self._list.addItem(item)
            self._list.setItemWidget(item, widget)

        if self._list.count():
            self._list.setCurrentRow(0)

    def _navigate(self, delta: int) -> None:
        count = self._list.count()
        if not count:
            return
        row = self._list.currentRow()
        self._list.setCurrentRow(max(0, min(count - 1, row + delta)))

    def _activate_current(self) -> None:
        item = self._list.currentItem()
        if item is not None:
            self._activate(item)

    def _activate(self, item: QListWidgetItem) -> None:
        entry = item.data(Qt.ItemDataRole.UserRole)
        if not entry:
            return
        self.hide()
        if entry[0] == "page":
            self.pageChosen.emit(entry[1])
        else:
            self.settingsChosen.emit(entry[1])

    def keyPressEvent(self, event: QKeyEvent) -> None:
        if event.key() == Qt.Key.Key_Escape:
            self.hide()
            return
        super().keyPressEvent(event)

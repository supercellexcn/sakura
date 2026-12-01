"""无边框窗口的自绘标题栏：品牌区、命令搜索、窗口控制与拖动。"""

from __future__ import annotations

from PySide6.QtCore import QEvent, QPoint, QSize, Qt, Signal
from PySide6.QtGui import QColor, QMouseEvent, QPainter
from PySide6.QtWidgets import (
    QFrame,
    QHBoxLayout,
    QLabel,
    QToolButton,
    QWidget,
)

from .icons import make_icon, make_pixmap, sakura_logo_pixmap
from .theme_manager import ThemeManager


class TitleSearch(QFrame):
    """标题栏中部的命令面板入口。"""

    clicked = Signal()

    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setObjectName("titleSearch")
        self.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)
        self.setAttribute(Qt.WidgetAttribute.WA_Hover, True)
        self.setCursor(Qt.CursorShape.PointingHandCursor)
        self.setFixedHeight(28)
        self.setMinimumWidth(210)

        layout = QHBoxLayout(self)
        layout.setContentsMargins(10, 0, 10, 0)
        layout.setSpacing(8)
        self._icon = QLabel()
        self._icon.setFixedSize(14, 14)
        self._text = QLabel("搜索功能")
        self._text.setObjectName("titleSearchText")
        self._hint = QLabel("Ctrl K")
        self._hint.setObjectName("titleSearchHint")
        layout.addWidget(self._icon)
        layout.addWidget(self._text, 1)
        layout.addWidget(self._hint)

    def apply_theme(self, theme) -> None:
        self._icon.setPixmap(make_pixmap("search", theme.text_muted, 14))

    def mouseReleaseEvent(self, event: QMouseEvent) -> None:
        if (
            event.button() == Qt.MouseButton.LeftButton
            and self.rect().contains(event.position().toPoint())
        ):
            self.clicked.emit()
        super().mouseReleaseEvent(event)


class TitleBar(QWidget):
    """FramelessWindowHint 下的窗口标题栏。"""

    searchRequested = Signal()
    minimizeRequested = Signal()
    maximizeRequested = Signal()
    closeRequested = Signal()

    def __init__(
        self, theme_manager: ThemeManager, parent: QWidget | None = None
    ) -> None:
        super().__init__(parent)
        self.setObjectName("titleBar")
        self.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)
        self.setFixedHeight(40)
        self._manager = theme_manager
        self._mica = False
        self._maximized = False
        self._close_hover = False
        self._drag_origin: QPoint | None = None
        self._window_origin: QPoint | None = None

        layout = QHBoxLayout(self)
        layout.setContentsMargins(12, 0, 8, 0)
        layout.setSpacing(10)

        self._logo = QLabel()
        self._logo.setFixedSize(22, 22)
        self._logo.setPixmap(sakura_logo_pixmap(22, 2))
        self._brand = QLabel("sakura")
        self._brand.setObjectName("titleBrand")
        self._divider = QLabel("/")
        self._divider.setObjectName("titleCrumb")
        self._crumb = QLabel("")
        self._crumb.setObjectName("titleCrumb")
        for widget in (self._logo, self._brand, self._divider, self._crumb):
            widget.setAttribute(
                Qt.WidgetAttribute.WA_TransparentForMouseEvents, True
            )
        brand_box = QHBoxLayout()
        brand_box.setContentsMargins(0, 0, 0, 0)
        brand_box.setSpacing(5)
        brand_box.addWidget(self._logo)
        brand_box.addWidget(self._brand)
        brand_box.addWidget(self._divider)
        brand_box.addWidget(self._crumb)
        layout.addLayout(brand_box)

        layout.addStretch(1)
        self._search = TitleSearch()
        self._search.clicked.connect(self.searchRequested.emit)
        layout.addWidget(self._search)
        layout.addStretch(1)

        self._minimize = self._make_button("minus", "最小化")
        self._maximize = self._make_button("square", "最大化")
        self._close = self._make_button("close", "关闭", "windowClose")
        self._minimize.clicked.connect(self.minimizeRequested.emit)
        self._maximize.clicked.connect(self.maximizeRequested.emit)
        self._close.clicked.connect(self.closeRequested.emit)
        self._close.installEventFilter(self)
        layout.addWidget(self._minimize)
        layout.addWidget(self._maximize)
        layout.addWidget(self._close)

        self.apply_theme()
        theme_manager.changed.connect(self.apply_theme)

    @staticmethod
    def _make_button(
        icon: str, tooltip: str, name: str = "windowButton"
    ) -> QToolButton:
        button = QToolButton()
        button.setObjectName(name)
        button.setFixedSize(34, 30)
        button.setIconSize(QSize(14, 14))
        button.setCursor(Qt.CursorShape.PointingHandCursor)
        button.setToolTip(tooltip)
        button.setProperty("iconName", icon)
        return button

    def set_mica(self, enabled: bool) -> None:
        # 窗口保持不透明，仅记录 DWM 属性请求结果。
        self._mica = enabled

    def set_page(self, title: str) -> None:
        self._crumb.setText(title)
        self._divider.setVisible(bool(title))

    def set_maximized(self, maximized: bool) -> None:
        if maximized == self._maximized:
            return
        self._maximized = maximized
        self.apply_theme()

    def apply_theme(self) -> None:
        theme = self._manager.theme
        self._search.apply_theme(theme)
        self._minimize.setIcon(make_icon("minus", theme.text_muted, 14))
        self._maximize.setIcon(
            make_icon(
                "restore" if self._maximized else "square",
                theme.text_muted,
                14,
            )
        )
        self._close.setIcon(
            make_icon(
                "close",
                "#FFFFFF" if self._close_hover else theme.text_muted,
                14,
            )
        )
        self.update()

    def eventFilter(self, watched, event) -> bool:
        if watched is self._close:
            if event.type() == QEvent.Type.Enter:
                self._close_hover = True
                self._close.setIcon(make_icon("close", "#FFFFFF", 14))
            elif event.type() == QEvent.Type.Leave:
                self._close_hover = False
                self._close.setIcon(
                    make_icon("close", self._manager.theme.text_muted, 14)
                )
        return super().eventFilter(watched, event)

    def paintEvent(self, event) -> None:
        # 背景由 QSS 的不透明底色负责，避免透明父窗口下重绘残留。
        painter = QPainter(self)
        painter.setPen(QColor(self._manager.theme.divider))
        painter.drawLine(0, self.height() - 1, self.width(), self.height() - 1)
        painter.end()

    # ---------------- 窗口拖动 ----------------
    def mousePressEvent(self, event: QMouseEvent) -> None:
        if (
            event.button() == Qt.MouseButton.LeftButton
            and not self._maximized
            and self.window() is not None
        ):
            self._drag_origin = event.globalPosition().toPoint()
            self._window_origin = self.window().frameGeometry().topLeft()
        super().mousePressEvent(event)

    def mouseMoveEvent(self, event: QMouseEvent) -> None:
        if (
            self._drag_origin is not None
            and self._window_origin is not None
            and event.buttons() & Qt.MouseButton.LeftButton
            and self.window() is not None
        ):
            delta = event.globalPosition().toPoint() - self._drag_origin
            self.window().move(self._window_origin + delta)
            event.accept()
            return
        super().mouseMoveEvent(event)

    def mouseReleaseEvent(self, event: QMouseEvent) -> None:
        self._drag_origin = None
        self._window_origin = None
        super().mouseReleaseEvent(event)

    def mouseDoubleClickEvent(self, event: QMouseEvent) -> None:
        if event.button() == Qt.MouseButton.LeftButton:
            self.maximizeRequested.emit()
            event.accept()
            return
        super().mouseDoubleClickEvent(event)

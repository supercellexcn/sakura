"""统一的应用内弹窗，兼容原生 QMessageBox 的常用 API。

设计上与主界面共用调色板、圆角尺度与按钮样式：无边框圆角卡片、
主题化按钮，替代系统标题栏与 Qt 标准警告图标；语义图标统一放在
标题栏左侧（原「sakura」位置），正文不再为图标留一列。
各调用点只需把 import 来源从 PySide6.QtWidgets 换成本模块，代码无需改动。
"""

from __future__ import annotations

from PySide6.QtCore import QPoint, QRectF, QSize, Qt
from PySide6.QtGui import (
    QGuiApplication,
    QMouseEvent,
    QPainterPath,
    QPalette,
    QRegion,
    QShowEvent,
)
from PySide6.QtWidgets import (
    QDialog,
    QFrame,
    QHBoxLayout,
    QLabel,
    QPlainTextEdit,
    QToolButton,
    QVBoxLayout,
    QWidget,
)

from .icons import make_icon, make_pixmap
from .tokens import SCALE
from .widgets import primary_button, secondary_button, status_colors

_KIND_ICONS = {
    "warning": ("alert", "warning"),
    "info": ("info_circle", "info"),
    "question": ("help_circle", "info"),
    "danger": ("error_circle", "danger"),
    "success": ("check_circle", "success"),
}


def _muted_color() -> str:
    return QGuiApplication.palette().color(
        QPalette.ColorRole.PlaceholderText
    ).name()


class _AppDialog(QDialog):
    """无边框圆角弹窗，内容由主题 QSS 绘制。"""

    def __init__(
        self,
        parent: QWidget | None,
        title: str,
        text: str,
        informative: str,
        kind: str,
        buttons: list[tuple[str, bool]],
        default_index: int | None,
        detail_paths: list[str] | None = None,
    ) -> None:
        super().__init__(parent)
        self.setObjectName("appDialog")
        self.setWindowFlags(
            Qt.WindowType.FramelessWindowHint | Qt.WindowType.Dialog
        )
        self.setModal(True)
        self.setMinimumWidth(640 if detail_paths else 380)
        self.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)
        self._buttons = buttons
        self._clicked_text: str | None = None
        self._drag_origin: QPoint | None = None
        self._window_origin: QPoint | None = None

        outer = QVBoxLayout(self)
        outer.setContentsMargins(0, 0, 0, 0)
        outer.setSpacing(0)

        header = QWidget()
        header.setObjectName("dialogHeader")
        header.setFixedHeight(36)
        header_layout = QHBoxLayout(header)
        header_layout.setContentsMargins(16, 0, 8, 0)
        header_layout.setSpacing(8)
        # 语义图标占据原来「sakura」的标题位置，正文不再为图标留一列
        icon_name, semantic = _KIND_ICONS.get(kind, _KIND_ICONS["info"])
        _, foreground = status_colors()[semantic]
        icon_frame = QFrame(header)
        icon_frame.setObjectName("dialogIcon")
        icon_frame.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)
        icon_frame.setFixedSize(SCALE.radius_pill, SCALE.radius_pill)
        icon_frame.setProperty("kind", kind)
        icon_layout = QVBoxLayout(icon_frame)
        icon_layout.setContentsMargins(0, 0, 0, 0)
        icon_label = QLabel()
        icon_label.setPixmap(make_pixmap(icon_name, foreground, 12))
        icon_label.setAlignment(Qt.AlignmentFlag.AlignCenter)
        icon_layout.addWidget(icon_label)
        close_button = QToolButton()
        close_button.setObjectName("dialogClose")
        close_button.setFixedSize(28, 26)
        close_button.setIconSize(QSize(12, 12))
        close_button.setIcon(make_icon("close", _muted_color(), 12))
        close_button.setCursor(Qt.CursorShape.PointingHandCursor)
        close_button.setToolTip("关闭")
        close_button.clicked.connect(self.reject)
        header_layout.addWidget(icon_frame, 0, Qt.AlignmentFlag.AlignVCenter)
        header_layout.addStretch(1)
        header_layout.addWidget(close_button)
        outer.addWidget(header)

        body = QWidget()
        body.setObjectName("dialogBody")
        body_layout = QVBoxLayout(body)
        body_layout.setContentsMargins(20, 18, 20, 20)
        body_layout.setSpacing(8)

        title_label = QLabel(title)
        title_label.setObjectName("dialogTitle")
        title_label.setWordWrap(True)
        body_layout.addWidget(title_label)
        if text:
            text_label = QLabel(text)
            text_label.setObjectName("dialogText")
            text_label.setWordWrap(True)
            body_layout.addWidget(text_label)
        if informative:
            detail = QLabel(informative)
            detail.setObjectName("dialogDetail")
            detail.setWordWrap(True)
            body_layout.addWidget(detail)
        if detail_paths:
            caption = QLabel("以下为文件列表")
            caption.setObjectName("dialogDetail")
            caption.setWordWrap(True)
            body_layout.addWidget(caption)
            listing = QPlainTextEdit("\n".join(detail_paths))
            listing.setObjectName("dialogPathList")
            listing.setReadOnly(True)
            listing.setLineWrapMode(QPlainTextEdit.LineWrapMode.NoWrap)
            listing.setMinimumHeight(180)
            listing.setMaximumHeight(360)
            body_layout.addWidget(listing, 1)
        outer.addWidget(body)

        footer = QFrame()
        footer.setObjectName("dialogFooter")
        footer.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)
        footer_layout = QHBoxLayout(footer)
        footer_layout.setContentsMargins(16, 12, 16, 14)
        footer_layout.setSpacing(8)
        footer_layout.addStretch(1)
        self._button_widgets = []
        for index, (label, is_primary) in enumerate(buttons):
            button = (
                primary_button(label) if is_primary else secondary_button(label)
            )
            button.clicked.connect(
                lambda _checked=False, i=index: self._choose(i)
            )
            footer_layout.addWidget(button)
            self._button_widgets.append(button)
        outer.addWidget(footer)

        index = (
            default_index
            if default_index is not None
            else len(buttons) - 1
        )
        if 0 <= index < len(self._button_widgets):
            self._button_widgets[index].setDefault(True)
            self._button_widgets[index].setFocus()

    @property
    def clicked_text(self) -> str | None:
        return self._clicked_text

    def _choose(self, index: int) -> None:
        self._clicked_text = self._buttons[index][0]
        self.accept()

    # ---------------- 圆角、居中与拖动 ----------------
    def showEvent(self, event: QShowEvent) -> None:
        super().showEvent(event)
        self._apply_mask()
        parent = self.parentWidget()
        if parent is not None:
            center = parent.mapToGlobal(parent.rect().center())
            self.move(center - self.rect().center())

    def resizeEvent(self, event) -> None:
        super().resizeEvent(event)
        self._apply_mask()

    def _apply_mask(self) -> None:
        radius = SCALE.radius_card
        path = QPainterPath()
        path.addRoundedRect(
            QRectF(0, 0, self.width(), self.height()), radius, radius
        )
        self.setMask(QRegion(path.toFillPolygon().toPolygon()))

    def mousePressEvent(self, event: QMouseEvent) -> None:
        if event.button() == Qt.MouseButton.LeftButton:
            self._drag_origin = event.globalPosition().toPoint()
            self._window_origin = self.frameGeometry().topLeft()
        super().mousePressEvent(event)

    def mouseMoveEvent(self, event: QMouseEvent) -> None:
        if (
            self._drag_origin is not None
            and self._window_origin is not None
            and event.buttons() & Qt.MouseButton.LeftButton
        ):
            delta = event.globalPosition().toPoint() - self._drag_origin
            self.move(self._window_origin + delta)
            event.accept()
            return
        super().mouseMoveEvent(event)

    def mouseReleaseEvent(self, event: QMouseEvent) -> None:
        self._drag_origin = None
        self._window_origin = None
        super().mouseReleaseEvent(event)


def _show(
    parent: QWidget | None,
    title: str,
    text: str,
    kind: str,
    buttons: list[tuple[str, bool]] | None = None,
    default_index: int | None = None,
    informative: str = "",
    detail_paths: list[str] | None = None,
) -> str | None:
    dialog = _AppDialog(
        parent,
        title,
        text,
        informative,
        kind,
        buttons or [("知道了", True)],
        default_index,
        detail_paths,
    )
    dialog.exec()
    return dialog.clicked_text


class _Button:
    def __init__(self, text: str, role: str) -> None:
        self.text = text
        self.role = role


class QMessageBox:
    """兼容性外观：保留调用点原本的 QMessageBox 写法。"""

    class Icon:
        Warning = "warning"
        Question = "question"
        Information = "info"
        Critical = "danger"

    class ButtonRole:
        AcceptRole = "accept"
        RejectRole = "reject"

    class StandardButton:
        Yes = 1
        No = 2
        Ok = 4

    def __init__(self, parent: QWidget | None = None) -> None:
        self._parent = parent
        self._kind = "info"
        self._title = ""
        self._text = ""
        self._informative = ""
        self._buttons: list[_Button] = []
        self._default: _Button | None = None
        self._clicked: _Button | None = None
        self._detail_paths: list[str] = []

    def setIcon(self, icon: str) -> None:
        self._kind = icon if icon in _KIND_ICONS else "info"

    def setWindowTitle(self, title: str) -> None:
        self._title = title

    def setText(self, text: str) -> None:
        self._text = text

    def setInformativeText(self, text: str) -> None:
        self._informative = text

    def setDetailPaths(self, paths: list[str]) -> None:
        """在弹窗内追加只读的绝对路径清单，便于逐条核对与复制。"""
        self._detail_paths = [str(path) for path in paths]

    def addButton(self, text: str, role: str) -> _Button:
        button = _Button(text, role)
        self._buttons.append(button)
        return button

    def setDefaultButton(self, button: _Button) -> None:
        self._default = button

    def exec(self) -> None:
        buttons = [
            (button.text, button.role == self.ButtonRole.AcceptRole)
            for button in self._buttons
        ] or [("知道了", True)]
        default_index = None
        if self._default is not None:
            for index, button in enumerate(self._buttons):
                if button is self._default:
                    default_index = index
                    break
        result = _show(
            self._parent,
            self._title,
            self._text,
            self._kind,
            buttons,
            default_index,
            self._informative,
            self._detail_paths or None,
        )
        self._clicked = next(
            (button for button in self._buttons if button.text == result), None
        )

    def clickedButton(self) -> _Button | None:
        return self._clicked

    @staticmethod
    def warning(
        parent: QWidget | None, title: str, text: str, *args, **kwargs
    ) -> int:
        _show(parent, title, text, "warning")
        return QMessageBox.StandardButton.Ok

    @staticmethod
    def information(
        parent: QWidget | None, title: str, text: str, *args, **kwargs
    ) -> int:
        _show(parent, title, text, "info")
        return QMessageBox.StandardButton.Ok

    @staticmethod
    def critical(
        parent: QWidget | None, title: str, text: str, *args, **kwargs
    ) -> int:
        _show(parent, title, text, "danger")
        return QMessageBox.StandardButton.Ok

    @staticmethod
    def question(
        parent: QWidget | None,
        title: str,
        text: str,
        buttons: int | None = None,
        default: int | None = None,
        *args,
        **kwargs,
    ) -> int:
        default_index = (
            1 if default == QMessageBox.StandardButton.No else 0
        )
        result = _show(
            parent,
            title,
            text,
            "question",
            [("是", True), ("否", False)],
            default_index,
        )
        return (
            QMessageBox.StandardButton.Yes
            if result == "是"
            else QMessageBox.StandardButton.No
        )

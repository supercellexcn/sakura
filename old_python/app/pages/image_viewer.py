"""图片对比查看器：整组图片并排展示，缩放与拖动联动。

用于「重复图片查找」的查看大图。所有子视图共享同一个缩放倍率与平移
偏移：缩放控件作用于全部图片，拖动任意一张，其余图片同步移动。
"""

from __future__ import annotations

from pathlib import Path

from PySide6.QtCore import QPointF, QRectF, QSize, Qt, Signal
from PySide6.QtGui import (
    QGuiApplication,
    QImageReader,
    QKeyEvent,
    QMouseEvent,
    QPainter,
    QPalette,
    QPixmap,
    QWheelEvent,
)
from PySide6.QtWidgets import (
    QDialog,
    QGridLayout,
    QHBoxLayout,
    QLabel,
    QVBoxLayout,
    QWidget,
)

from ..icons import app_icon
from ..widgets import ThemedSlider, secondary_button, status_label

_MIN_FACTOR = 0.5
_MAX_FACTOR = 4.0
_MAX_DECODE_EDGE = 6000


class _ImageView(QWidget):
    """单张图片的自绘视图；变换状态由 ImageViewerDialog 统一广播。"""

    panned = Signal(float, float)
    zoomRequested = Signal(float)
    fitRequested = Signal()

    def __init__(
        self,
        path: str,
        fallback: QPixmap,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        loaded = self._load(path)
        self._pixmap = loaded if not loaded.isNull() else fallback
        self._base_scale = 1.0
        self._factor = 1.0
        self._offset = QPointF(0, 0)
        self._dragging = False
        self._last = QPointF(0, 0)

        self.setMinimumSize(260, 200)
        self.setAutoFillBackground(True)
        self.setCursor(Qt.CursorShape.OpenHandCursor)
        self.setMouseTracking(True)

    @staticmethod
    def _load(path: str) -> QPixmap:
        try:
            reader = QImageReader(path)
            if not reader.canRead():
                return QPixmap()
            reader.setAutoTransform(True)
            size = reader.size()
            longest = max(size.width(), size.height())
            if size.isValid() and longest > _MAX_DECODE_EDGE:
                ratio = _MAX_DECODE_EDGE / longest
                reader.setScaledSize(
                    QSize(
                        max(1, round(size.width() * ratio)),
                        max(1, round(size.height() * ratio)),
                    )
                )
            return QPixmap.fromImage(reader.read())
        except Exception:
            return QPixmap()

    # ---------------- 变换 ----------------
    def set_transform(self, factor: float, offset: QPointF) -> None:
        self._factor = factor
        self._offset = QPointF(offset)
        self.update()

    def _recalculate_base(self) -> None:
        if self._pixmap.isNull():
            return
        self._base_scale = max(
            0.01,
            min(
                20.0,
                min(
                    max(1, self.width() - 16) / self._pixmap.width(),
                    max(1, self.height() - 16) / self._pixmap.height(),
                ),
            ),
        )

    @property
    def scale(self) -> float:
        return self._base_scale * self._factor

    def display_rect(self) -> QRectF:
        width = self._pixmap.width() * self.scale
        height = self._pixmap.height() * self.scale
        center_x = self.width() / 2 + self._offset.x()
        center_y = self.height() / 2 + self._offset.y()
        return QRectF(
            center_x - width / 2,
            center_y - height / 2,
            width,
            height,
        )

    # ---------------- 绘制 ----------------
    def paintEvent(self, event) -> None:
        painter = QPainter(self)
        painter.fillRect(
            self.rect(), self.palette().color(QPalette.ColorRole.Base)
        )
        painter.setPen(self.palette().color(QPalette.ColorRole.Mid))
        painter.drawRect(self.rect().adjusted(0, 0, -1, -1))
        if self._pixmap.isNull():
            painter.setPen(self.palette().color(QPalette.ColorRole.WindowText))
            painter.drawText(
                self.rect(),
                Qt.AlignmentFlag.AlignCenter,
                "无法加载图片",
            )
            painter.end()
            return
        painter.setRenderHint(QPainter.RenderHint.SmoothPixmapTransform, True)
        painter.drawPixmap(
            self.display_rect(),
            self._pixmap,
            QRectF(self._pixmap.rect()),
        )
        painter.end()

    def resizeEvent(self, event) -> None:
        super().resizeEvent(event)
        self._recalculate_base()
        self.update()

    # ---------------- 交互（广播给控制器） ----------------
    def mousePressEvent(self, event: QMouseEvent) -> None:
        if event.button() == Qt.MouseButton.LeftButton:
            self._dragging = True
            self._last = event.position()
            self.setCursor(Qt.CursorShape.ClosedHandCursor)
        super().mousePressEvent(event)

    def mouseMoveEvent(self, event: QMouseEvent) -> None:
        if self._dragging:
            position = event.position()
            self.panned.emit(
                position.x() - self._last.x(),
                position.y() - self._last.y(),
            )
            self._last = position
        super().mouseMoveEvent(event)

    def mouseReleaseEvent(self, event: QMouseEvent) -> None:
        if event.button() == Qt.MouseButton.LeftButton:
            self._dragging = False
            self.setCursor(Qt.CursorShape.OpenHandCursor)
        super().mouseReleaseEvent(event)

    def wheelEvent(self, event: QWheelEvent) -> None:
        delta = event.angleDelta().y()
        if delta:
            self.zoomRequested.emit(1.15 ** (delta / 120.0))
            event.accept()
        else:
            super().wheelEvent(event)

    def mouseDoubleClickEvent(self, event: QMouseEvent) -> None:
        self.fitRequested.emit()
        event.accept()


class ImageViewerDialog(QDialog):
    """整组图片对比窗口：默认占屏幕约 90%，可切换全屏。"""

    def __init__(
        self,
        paths: list[str],
        roles: list[str] | None = None,
        fallbacks: list[QPixmap] | None = None,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        paths = list(paths) or []
        roles = list(roles or ["图片"] * len(paths))
        fallbacks = list(fallbacks or [QPixmap()] * len(paths))
        self.setWindowTitle(f"图片对比 · 共 {len(paths)} 张 — sakura")
        self.setWindowIcon(app_icon())
        self.setMinimumSize(1000, 680)
        self._placed = False
        self._factor = 1.0
        self._offset = QPointF(0, 0)

        screen = QGuiApplication.primaryScreen()
        area = screen.availableGeometry() if screen is not None else None
        if area is not None:
            self.resize(
                max(self.minimumWidth(), int(area.width() * 0.9)),
                max(self.minimumHeight(), int(area.height() * 0.9)),
            )
            self.move(area.center() - self.rect().center())
        else:
            self.resize(1280, 880)

        outer = QVBoxLayout(self)
        outer.setContentsMargins(14, 12, 14, 12)
        outer.setSpacing(8)

        heading = QLabel(
            f"本组共 {len(paths)} 张图片，缩放与拖动同步，便于逐处对比"
        )
        heading.setObjectName("cardTitle")
        outer.addWidget(heading)

        grid = QGridLayout()
        grid.setSpacing(10)
        self._views: list[_ImageView] = []
        for index, path in enumerate(paths):
            cell = QWidget()
            cell_layout = QVBoxLayout(cell)
            cell_layout.setContentsMargins(0, 0, 0, 0)
            cell_layout.setSpacing(4)

            view = _ImageView(
                path,
                fallbacks[index] if index < len(fallbacks) else QPixmap(),
                cell,
            )
            view.panned.connect(self._on_panned)
            view.zoomRequested.connect(self._on_zoom_requested)
            view.fitRequested.connect(self.fit)
            role_label = QLabel(roles[index] if index < len(roles) else "图片")
            role_label.setObjectName("cardHint")
            path_label = QLabel(path)
            path_label.setWordWrap(True)
            path_label.setObjectName("cardHint")
            path_label.setTextInteractionFlags(
                Qt.TextInteractionFlag.TextSelectableByMouse
            )
            path_label.setToolTip(path)

            cell_layout.addWidget(view, 1)
            cell_layout.addWidget(role_label)
            cell_layout.addWidget(path_label)
            grid.addWidget(cell, index // 2, index % 2)
            self._views.append(view)
        outer.addLayout(grid, 1)

        tools = QHBoxLayout()
        tools.setSpacing(8)
        zoom_label = QLabel("缩放")
        zoom_label.setObjectName("fieldLabel")
        self._zoom_value = QLabel("100%")
        self._zoom_value.setMinimumWidth(58)
        self._zoom_value.setAlignment(Qt.AlignmentFlag.AlignCenter)

        self._slider = ThemedSlider()
        self._slider.setOrientation(Qt.Orientation.Horizontal)
        self._slider.setRange(50, 400)
        self._slider.setValue(100)
        self._slider.setFixedWidth(240)
        self._slider.valueChanged.connect(
            lambda value: self.set_factor(value / 100.0)
        )

        smaller = secondary_button("缩小")
        smaller.clicked.connect(lambda: self.set_factor(self._factor / 1.25))
        larger = secondary_button("放大")
        larger.clicked.connect(lambda: self.set_factor(self._factor * 1.25))
        fit_button = secondary_button("适应窗口")
        fit_button.clicked.connect(self.fit)
        self._full_button = secondary_button("全屏")
        self._full_button.clicked.connect(self._toggle_fullscreen)
        close_button = secondary_button("关闭")
        close_button.clicked.connect(self.accept)

        tools.addWidget(zoom_label)
        tools.addWidget(smaller)
        tools.addWidget(self._slider)
        tools.addWidget(larger)
        tools.addWidget(self._zoom_value)
        tools.addStretch(1)
        for button in (fit_button, self._full_button, close_button):
            tools.addWidget(button)
        for button in (
            smaller,
            larger,
            fit_button,
            self._full_button,
            close_button,
        ):
            button.setMinimumWidth(max(72, button.sizeHint().width() + 12))
        outer.addLayout(tools)

        hint = status_label(
            "拖动任意一张，其余图片同步移动 · 滚轮 / 滑杆同步缩放 · "
            "双击回到适应窗口 · F11 全屏 · Esc 退出全屏或关闭"
        )
        outer.addWidget(hint)

    # ---------------- 联动变换 ----------------
    def _apply(self) -> None:
        for view in self._views:
            view.set_transform(self._factor, self._offset)
        percent = max(50, min(400, round(self._factor * 100)))
        self._zoom_value.setText(f"{percent}%")
        self._slider.blockSignals(True)
        self._slider.setValue(percent)
        self._slider.blockSignals(False)

    def set_factor(self, factor: float) -> None:
        factor = max(_MIN_FACTOR, min(_MAX_FACTOR, float(factor)))
        ratio = factor / max(self._factor, 1e-6)
        self._offset = QPointF(
            self._offset.x() * ratio,
            self._offset.y() * ratio,
        )
        self._factor = factor
        self._apply()

    def fit(self) -> None:
        self._factor = 1.0
        self._offset = QPointF(0, 0)
        self._apply()

    def _on_zoom_requested(self, multiplier: float) -> None:
        self.set_factor(self._factor * multiplier)

    def _on_panned(self, dx: float, dy: float) -> None:
        self._offset = QPointF(
            self._offset.x() + dx,
            self._offset.y() + dy,
        )
        self._apply()

    # ---------------- 全屏 ----------------
    def _toggle_fullscreen(self) -> None:
        if self.isFullScreen():
            self.showNormal()
            self._full_button.setText("全屏")
        else:
            self.showFullScreen()
            self._full_button.setText("退出全屏")

    def keyPressEvent(self, event: QKeyEvent) -> None:
        if event.key() == Qt.Key.Key_F11:
            self._toggle_fullscreen()
            event.accept()
            return
        if event.key() == Qt.Key.Key_Escape:
            if self.isFullScreen():
                self._toggle_fullscreen()
            else:
                self.reject()
            event.accept()
            return
        super().keyPressEvent(event)

    def showEvent(self, event) -> None:
        super().showEvent(event)
        if not self._placed:
            self._placed = True
            self.fit()

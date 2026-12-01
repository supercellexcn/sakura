"""带背景图片的窗口根容器。"""

from __future__ import annotations

from PySide6.QtCore import QRect, QRectF, QSize, Qt
from PySide6.QtGui import QColor, QImage, QPainter, QPixmap
from PySide6.QtWidgets import (
    QGraphicsBlurEffect,
    QGraphicsPixmapItem,
    QGraphicsScene,
    QWidget,
)

from .platform import high_contrast_enabled
from .theme_manager import ThemeManager


class AppRoot(QWidget):
    """绘制主题底色或用户选择的背景图片。

    背景图按 cover 方式铺满窗口，先降采样再平滑放大做轻量模糊，
    最后叠加主题遮罩，保证前景文字不被背景纹理干扰。
    """

    def __init__(self, manager: ThemeManager, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setObjectName("appRoot")
        self._manager = manager
        self._source = QPixmap()
        self._source_path = ""
        self._scaled = QPixmap()
        self._scaled_size = QSize()

        self._load_source()
        manager.changed.connect(self._on_manager_changed)
        manager.blurChanged.connect(self._on_blur_changed)

    def _on_manager_changed(self) -> None:
        self._load_source()
        self.update()

    def _on_blur_changed(self) -> None:
        self._scaled = QPixmap()
        self._scaled_size = QSize()
        self.update()

    def _load_source(self) -> None:
        path = self._manager.background_path
        if path == self._source_path:
            return
        self._source_path = path
        self._source = QPixmap(path) if path else QPixmap()
        self._scaled = QPixmap()
        self._scaled_size = QSize()

    def resizeEvent(self, event) -> None:
        super().resizeEvent(event)
        self._scaled = QPixmap()
        self._scaled_size = QSize()

    def paintEvent(self, event) -> None:
        painter = QPainter(self)
        theme = self._manager.theme
        painter.fillRect(self.rect(), QColor(theme.window))

        # 系统高对比度下不绘制背景图，保证文字与控件对比度。
        if high_contrast_enabled() or self._source.isNull():
            return

        self._ensure_scaled()
        if self._scaled.isNull():
            return

        offset_x = max(0, (self._scaled.width() - self.width()) // 2)
        offset_y = max(0, (self._scaled.height() - self.height()) // 2)
        painter.drawPixmap(
            0, 0, self._scaled, offset_x, offset_y, self.width(), self.height()
        )

        overlay = QColor(theme.overlay)
        overlay.setAlpha(theme.overlay_alpha)
        painter.fillRect(self.rect(), overlay)

    def _ensure_scaled(self) -> None:
        """按 cover 裁剪后做真实模糊，结果按窗口尺寸缓存。"""
        size = self.size()
        if size.isEmpty() or self._source.isNull():
            return
        if not self._scaled.isNull() and self._scaled_size == size:
            return

        # 先裁成窗口比例，避免只缩小一维、另一维仍保留高分辨率。
        sharp = self._cover_crop(size)

        # 逐级减半后再落到窗口尺寸：一次性大幅缩小会跳过像素，产生线状锯齿。
        while (
            sharp.width() > size.width() * 2
            or sharp.height() > size.height() * 2
        ):
            sharp = sharp.scaled(
                max(1, sharp.width() // 2),
                max(1, sharp.height() // 2),
                Qt.AspectRatioMode.IgnoreAspectRatio,
                Qt.TransformationMode.SmoothTransformation,
            )

        sharp = sharp.scaled(
            size,
            Qt.AspectRatioMode.IgnoreAspectRatio,
            Qt.TransformationMode.SmoothTransformation,
        )
        radius = self._manager.blur_radius
        if radius <= 0:
            self._scaled = sharp
        else:
            self._scaled = self._blur(
                sharp, QColor(self._manager.theme.window), radius
            )
        self._scaled_size = QSize(size)

    def _blur(self, sharp: QPixmap, base: QColor, radius: int) -> QPixmap:
        """用 QGraphicsBlurEffect 做全分辨率模糊。

        先给图像四周补上边缘像素再模糊，最后裁掉边距：
        这样模糊在窗口边缘也有有效像素，不会发暗或变透明。
        """
        margin = radius * 2 + 16
        width, height = sharp.width(), sharp.height()
        full = QSize(width + margin * 2, height + margin * 2)

        padded = QImage(full, QImage.Format.Format_ARGB32_Premultiplied)
        padded.fill(Qt.GlobalColor.transparent)
        painter = QPainter(padded)
        painter.setRenderHint(QPainter.RenderHint.SmoothPixmapTransform, True)
        painter.drawPixmap(margin, margin, sharp)

        # 四边与四角用最外侧的 1px 拉伸补齐，避免模糊衰减到透明。
        painter.drawPixmap(
            QRect(margin, 0, width, margin), sharp, QRect(0, 0, width, 1)
        )
        painter.drawPixmap(
            QRect(margin, margin + height, width, margin),
            sharp,
            QRect(0, height - 1, width, 1),
        )
        painter.drawPixmap(
            QRect(0, margin, margin, height), sharp, QRect(0, 0, 1, height)
        )
        painter.drawPixmap(
            QRect(margin + width, margin, margin, height),
            sharp,
            QRect(width - 1, 0, 1, height),
        )
        painter.drawPixmap(
            QRect(0, 0, margin, margin), sharp, QRect(0, 0, 1, 1)
        )
        painter.drawPixmap(
            QRect(margin + width, 0, margin, margin),
            sharp,
            QRect(width - 1, 0, 1, 1),
        )
        painter.drawPixmap(
            QRect(0, margin + height, margin, margin),
            sharp,
            QRect(0, height - 1, 1, 1),
        )
        painter.drawPixmap(
            QRect(margin + width, margin + height, margin, margin),
            sharp,
            QRect(width - 1, height - 1, 1, 1),
        )
        painter.end()

        # 用主题底色打底：模糊在边缘的 alpha 衰减会与 AppRoot 的底色自然衔接。
        canvas = QImage(full, QImage.Format.Format_ARGB32_Premultiplied)
        canvas.fill(base)

        scene = QGraphicsScene()
        scene.setSceneRect(QRectF(0, 0, full.width(), full.height()))
        item = QGraphicsPixmapItem(QPixmap.fromImage(padded))
        effect = QGraphicsBlurEffect()
        effect.setBlurRadius(radius)
        effect.setBlurHints(QGraphicsBlurEffect.BlurHint.QualityHint)
        item.setGraphicsEffect(effect)
        scene.addItem(item)

        painter = QPainter(canvas)
        rect = QRectF(0, 0, full.width(), full.height())
        scene.render(painter, rect, rect)
        painter.end()
        scene.clear()

        return QPixmap.fromImage(canvas.copy(margin, margin, width, height))

    def _cover_crop(self, size: QSize) -> QPixmap:
        """按窗口比例居中裁掉多余部分，返回铺满窗口所需的源图区域。"""
        source = self._source
        target_ratio = size.width() / size.height()
        source_ratio = source.width() / source.height()

        if source_ratio > target_ratio:
            width = max(1, round(source.height() * target_ratio))
            left = max(0, (source.width() - width) // 2)
            return source.copy(left, 0, width, source.height())

        height = max(1, round(source.width() / target_ratio))
        top = max(0, (source.height() - height) // 2)
        return source.copy(0, top, source.width(), height)

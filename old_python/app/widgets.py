"""可复用的通用控件。"""

from __future__ import annotations

from PySide6.QtCore import (
    QPoint,
    QPointF,
    QPropertyAnimation,
    QRectF,
    QTimer,
    Qt,
    Signal,
)
from PySide6.QtGui import (
    QBrush,
    QColor,
    QFontMetrics,
    QGuiApplication,
    QPainter,
    QPainterPath,
    QPalette,
    QPen,
    QPolygonF,
    QRegion,
)
from PySide6.QtWidgets import (
    QAbstractButton,
    QAbstractItemView,
    QAbstractScrollArea,
    QApplication,
    QButtonGroup,
    QCheckBox,
    QComboBox,
    QFileDialog,
    QFrame,
    QGraphicsOpacityEffect,
    QHBoxLayout,
    QLabel,
    QLineEdit,
    QPushButton,
    QScrollBar,
    QSizePolicy,
    QSlider,
    QSpinBox,
    QStyle,
    QStyledItemDelegate,
    QStyleOptionButton,
    QTableView,
    QVBoxLayout,
    QWidget,
)

from .tokens import SCALE


class Card(QFrame):
    """统一风格的内容卡片。

    卡片内容通过 ``card.body``（QVBoxLayout）添加。
    """

    def __init__(
        self,
        title: str = "",
        description: str = "",
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self.setObjectName("card")
        self.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)

        outer = QVBoxLayout(self)
        outer.setContentsMargins(20, 16, 20, 18)
        outer.setSpacing(12)

        if title:
            title_label = QLabel(title)
            title_label.setObjectName("cardTitle")
            outer.addWidget(title_label)

        if description:
            hint = QLabel(description)
            hint.setObjectName("cardHint")
            hint.setWordWrap(True)
            outer.addWidget(hint)

        self.body = QVBoxLayout()
        self.body.setContentsMargins(0, 0, 0, 0)
        self.body.setSpacing(10)
        outer.addLayout(self.body, 1)


class BusyButton(QPushButton):
    """耗时操作的按钮：忙碌时置灰、清空文字并绘制旋转指示器。

    新增长时间异步操作时优先复用这个控件。
    """

    def __init__(self, text: str = "", parent: QWidget | None = None) -> None:
        super().__init__(text, parent)
        self._normal_text = text
        self._busy = False
        self._angle = 0
        self.setCursor(Qt.CursorShape.PointingHandCursor)

        self._timer = QTimer(self)
        self._timer.setInterval(55)
        self._timer.timeout.connect(self._advance)

    @property
    def is_busy(self) -> bool:
        return self._busy

    def set_busy(self, busy: bool) -> None:
        if busy == self._busy:
            return
        self._busy = busy

        if busy:
            # 保留按钮宽度，避免文字清空后布局跳动
            self.setMinimumWidth(max(self.minimumWidth(), self.sizeHint().width()))
            super().setText("")
            self.setEnabled(False)
            self.setAccessibleName(f"{self._normal_text}，处理中")
            self._angle = 0
            self._timer.start()
        else:
            self._timer.stop()
            super().setText(self._normal_text)
            self.setEnabled(True)
            self.setAccessibleName(self._normal_text)

        self.update()

    def _advance(self) -> None:
        self._angle = (self._angle + 30) % 360
        self.update()

    def paintEvent(self, event) -> None:
        super().paintEvent(event)
        if not self._busy:
            return

        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)

        side = max(8.0, min(self.width(), self.height()) - 14.0)
        rect = QRectF(
            (self.width() - side) / 2,
            (self.height() - side) / 2,
            side,
            side,
        )
        pen = QPen(self.palette().color(QPalette.ColorRole.Highlight))
        pen.setWidthF(2.0)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        painter.setPen(pen)
        painter.setBrush(Qt.BrushStyle.NoBrush)
        painter.drawArc(rect, self._angle * 16, 270 * 16)
        painter.end()


class SpinBox(QSpinBox):
    """与 QLineEdit 视觉对齐的数字输入框。

    Qt 样式表不会作用于 QSpinBox 内部的 QLineEdit：CSS 的 padding 对
    内部文本完全无效（实测四种写法都保持默认 2px 边距）。因此左内边距
    必须在代码里设置，SCALE.space_3 减去内部编辑框自带的 2px 后才是
    与 QLineEdit 等效的文字起点。高度也以 QLineEdit 为基准，避免
    QStackedWidget 在数字 / 字母模式之间切换时出现 3px 跳动。
    """

    TEXT_INSET = SCALE.space_3 - 2

    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.lineEdit().setTextMargins(self.TEXT_INSET, 0, 0, 0)
        self.setFixedHeight(QLineEdit().sizeHint().height())

    def wheelEvent(self, event) -> None:
        # 与下拉框 / 滑杆一致：滚轮交给外层滚动区域，避免悬停时误改数值
        event.ignore()


class CheckBox(QCheckBox):
    """带勾选标记的复选框。

    全局 QSS 负责指示器的底与边框，这里在样式绘制之后补画对勾。
    禁用态不再叠加斜线：未选中是空心淡框，已选中是中性灰实心块，
    「不可用」由底、边框与文字整体降饱和表达，避免选中标记和禁用
    符号挤在同一个方框里互相干扰。
    """

    def paintEvent(self, event) -> None:
        super().paintEvent(event)

        option = QStyleOptionButton()
        self.initStyleOption(option)
        if not (option.state & QStyle.StateFlag.State_On):
            return
        rect = self.style().subElementRect(
            QStyle.SubElement.SE_CheckBoxIndicator, option, self
        )
        if rect.isEmpty():
            return

        palette = self.palette()
        enabled = bool(option.state & QStyle.StateFlag.State_Enabled)
        # 可用态对勾使用强调底的高对比文字色；禁用态底色是中性灰，
        # 因此显式取 Active 组的正文色（Disabled 组会被调淡），
        # 保证勾在深 / 浅主题下都清晰可辨。
        color = (
            palette.color(QPalette.ColorRole.HighlightedText)
            if enabled
            else palette.color(
                QPalette.ColorGroup.Active, QPalette.ColorRole.WindowText
            )
        )

        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        painter.setBrush(Qt.BrushStyle.NoBrush)
        box = QRectF(rect).adjusted(2.6, 2.6, -2.6, -2.6)
        pen = QPen(color)
        pen.setWidthF(2.0)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        pen.setJoinStyle(Qt.PenJoinStyle.RoundJoin)
        painter.setPen(pen)
        painter.drawPolyline(
            QPolygonF(
                [
                    QPointF(
                        box.left() + box.width() * 0.14,
                        box.top() + box.height() * 0.52,
                    ),
                    QPointF(
                        box.left() + box.width() * 0.42,
                        box.top() + box.height() * 0.78,
                    ),
                    QPointF(
                        box.left() + box.width() * 0.88,
                        box.top() + box.height() * 0.24,
                    ),
                ]
            )
        )
        painter.end()


class ElidedLabel(QLabel):
    """单行文本标签，超宽时省略中间部分，避免长路径撑宽布局。

    完整文本仍可通过 tooltip 查看。
    """

    def __init__(self, text: str = "", parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self._full_text = ""
        self.setWordWrap(False)
        self.setSizePolicy(
            QSizePolicy.Policy.Ignored, QSizePolicy.Policy.Preferred
        )
        self.setTextInteractionFlags(
            Qt.TextInteractionFlag.TextSelectableByMouse
        )
        self.set_full_text(text)

    def set_full_text(self, text: str) -> None:
        self._full_text = text or ""
        self.setToolTip(self._full_text)
        self._update_elided_text()

    def full_text(self) -> str:
        return self._full_text

    def resizeEvent(self, event) -> None:
        super().resizeEvent(event)
        self._update_elided_text()

    def showEvent(self, event) -> None:
        super().showEvent(event)
        self._update_elided_text()

    def _update_elided_text(self) -> None:
        width = max(0, self.contentsRect().width())
        elided = self.fontMetrics().elidedText(
            self._full_text,
            Qt.TextElideMode.ElideMiddle,
            width,
        )
        super().setText(elided)


class ThemedComboBox(QComboBox):
    """自绘下拉箭头，避免深色主题下原生箭头不可见。

    全项目下拉框统一约定：
    - 不响应鼠标滚轮（滚轮交给外层滚动区域）；
    - 弹层固定出现在控件下方，位置不随当前选项变化。
    """

    # 与 QSS 中弹层的 border-radius 共用同一尺度常量。
    POPUP_RADIUS = SCALE.radius_control

    def wheelEvent(self, event) -> None:
        # 忽略滚轮，事件继续冒泡，让外层 QScrollArea 正常滚动。
        event.ignore()

    def showPopup(self) -> None:
        view = self.view()
        container = view.parentWidget()
        if container is not None and container is not self:
            # 必须在弹层首次显示前设置：否则圆角外仍会露出窗口的白色直角底。
            container.setAttribute(
                Qt.WidgetAttribute.WA_TranslucentBackground, True
            )
            container.setAttribute(
                Qt.WidgetAttribute.WA_NoSystemBackground, True
            )
            container.setAutoFillBackground(False)

        anchor = self.mapToGlobal(QPoint(0, self.height()))
        screen = self.screen() or QGuiApplication.primaryScreen()
        row_height = max(view.sizeHintForRow(0) if self.count() else 0, 1)
        frame = view.frameWidth() * 2

        # 预留控件下方空间，避免弹层被挤出屏幕后翻到上方。
        if screen is not None and self.count() > 0:
            available = screen.availableGeometry().bottom() - anchor.y() - 4
            needed = row_height * self.count() + frame + 4
            view.setMaximumHeight(max(row_height + frame, min(needed, available)))

        super().showPopup()

        popup = view.window()
        if popup is not self and popup.isVisible():
            self._shape_popup(popup, view)
            # Qt 默认会让当前选项对齐控件，这里统一挪到控件正下方。
            popup.move(anchor)

    @staticmethod
    def _shape_popup(popup: QWidget, view: QWidget) -> None:
        """去掉弹层上下各 6px 的空白条和窗口默认的白色直角底框。

        QComboBox 的弹层是独立的 QFrame：布局里自带上下两个 6px 间隔，
        窗口本身还会绘制不透明底色，圆角列表下方因此露出白色直角边。
        这里移除间隔，并让列表填满弹层、窗口背景透明。
        """
        layout = popup.layout()
        if layout is not None:
            for index in reversed(range(layout.count())):
                item = layout.itemAt(index)
                if item is not None and item.spacerItem() is not None:
                    layout.takeAt(index)

        popup.setAutoFillBackground(False)

        target = view.maximumHeight()
        if target <= 0 or target >= 16777215:
            target = popup.height()
        popup.resize(popup.width(), target)
        view.setGeometry(0, 0, popup.width(), target)

        # 再用窗口遮罩裁掉圆角之外的部分，四角不会露出窗口的直角底色。
        path = QPainterPath()
        path.addRoundedRect(
            QRectF(0, 0, popup.width(), target),
            ThemedComboBox.POPUP_RADIUS,
            ThemedComboBox.POPUP_RADIUS,
        )
        popup.setMask(QRegion(path.toFillPolygon().toPolygon()))
        popup.update()

    def paintEvent(self, event) -> None:
        super().paintEvent(event)

        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)

        color = self.palette().color(QPalette.ColorRole.WindowText)
        color.setAlpha(155)
        pen = QPen(color)
        pen.setWidthF(1.5)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        painter.setPen(pen)

        center_x = self.width() - 17
        center_y = self.height() / 2
        painter.drawLine(
            QPointF(center_x - 4, center_y - 2),
            QPointF(center_x, center_y + 2),
        )
        painter.drawLine(
            QPointF(center_x, center_y + 2),
            QPointF(center_x + 4, center_y - 2),
        )


class ThemedSlider(QSlider):
    """设置类滑杆：不响应鼠标滚轮。

    滚轮事件交给外层滚动区域处理，悬停在滑杆上时页面仍可正常滚动。
    """

    def wheelEvent(self, event) -> None:
        event.ignore()


class PathPicker(QWidget):
    """输入框 + “浏览…”按钮，用于选择文件或目录。"""

    pathChanged = Signal(str)

    def __init__(
        self,
        placeholder: str = "",
        mode: str = "file",
        file_filter: str = "所有文件 (*.*)",
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._mode = mode
        self._filter = file_filter

        layout = QHBoxLayout(self)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(8)

        self.edit = QLineEdit()
        self.edit.setPlaceholderText(placeholder)
        self.edit.setClearButtonEnabled(True)
        self.edit.textChanged.connect(self.pathChanged)
        self.edit.textChanged.connect(lambda text: self.edit.setToolTip(text))

        self.button = QPushButton("浏览…")
        self.button.setObjectName("secondaryButton")
        self.button.setCursor(Qt.CursorShape.PointingHandCursor)
        self.button.clicked.connect(self._browse)

        layout.addWidget(self.edit, 1)
        layout.addWidget(self.button)

    def path(self) -> str:
        return self.edit.text().strip()

    def set_path(self, value: str) -> None:
        self.edit.setText(value)
        self.edit.setCursorPosition(0)
        self.edit.setToolTip(value)

    def _browse(self) -> None:
        if self._mode == "dir":
            selected = QFileDialog.getExistingDirectory(self, "选择文件夹")
        else:
            selected, _ = QFileDialog.getOpenFileName(self, "选择文件", "", self._filter)
        if selected:
            self.set_path(selected)


def primary_button(text: str) -> QPushButton:
    button = QPushButton(text)
    button.setObjectName("primaryButton")
    button.setCursor(Qt.CursorShape.PointingHandCursor)
    return button


def secondary_button(text: str) -> QPushButton:
    button = QPushButton(text)
    button.setObjectName("secondaryButton")
    button.setCursor(Qt.CursorShape.PointingHandCursor)
    return button


def field(label_text: str, widget: QWidget) -> QWidget:
    """“小标题 + 控件”的纵向字段容器。"""
    container = QWidget()
    layout = QVBoxLayout(container)
    layout.setContentsMargins(0, 0, 0, 0)
    layout.setSpacing(6)

    label = QLabel(label_text)
    label.setObjectName("fieldLabel")
    layout.addWidget(label)
    layout.addWidget(widget)
    return container


def status_label(text: str = "等待开始") -> QLabel:
    label = QLabel(text)
    label.setObjectName("statusLabel")
    label.setWordWrap(True)
    return label


def configure_table(table: QTableView) -> None:
    """结果表格的统一约定：只读、整行选择、长文本从中间省略。

    中间省略会保留开头与结尾，文件名扩展名始终可见；
    需要查看完整内容时由单元格 tooltip 提供。
    表头含「状态」的列由 StatusDelegate 自动绘制语义色徽章，页面无需改动。
    """
    table.setEditTriggers(QAbstractItemView.EditTrigger.NoEditTriggers)
    table.setSelectionBehavior(
        QAbstractItemView.SelectionBehavior.SelectRows
    )
    table.setAlternatingRowColors(True)
    table.setShowGrid(False)
    table.setWordWrap(False)
    table.verticalHeader().setVisible(False)
    table.setTextElideMode(Qt.TextElideMode.ElideMiddle)
    table.setSizePolicy(
        QSizePolicy.Policy.Expanding, QSizePolicy.Policy.Expanding
    )
    table.setItemDelegate(StatusDelegate(table))


# ==================== 阶段 2 组件 ====================

_STATUS_KINDS = ("success", "info", "warning", "danger", "neutral")
_STATUS_WORDS = (
    (("已完成", "通过", "成功", "正常", "完成"), "success"),
    (("失败", "错误", "冲突", "损坏", "无法", "无效"), "danger"),
    (("进行中", "加载", "修改中", "处理中", "校验中", "转码", "复制", "运行中"), "info"),
    (("等待", "待校验", "跳过", "预览", "暂停"), "warning"),
)


def status_kind(text: str) -> str | None:
    """把状态文本映射到语义色；不匹配时保持普通绘制。"""
    for words, kind in _STATUS_WORDS:
        if any(word in text for word in words):
            return kind
    return None


def _status_colors() -> dict[str, tuple[str, str]]:
    """按当前调色板明暗返回 (背景, 文字) 语义色。"""
    base = QGuiApplication.palette().color(QPalette.ColorRole.Window)
    if base.lightness() < 128:
        return {
            "success": ("#1E3A32", "#7FDDB8"),
            "info": ("#1E3048", "#9CC6F5"),
            "warning": ("#3B2E17", "#F3C777"),
            "danger": ("#3D2226", "#F4A6A6"),
            "neutral": ("#2A2E38", "#B7BDCC"),
        }
    return {
        "success": ("#DFF3EB", "#0F6E56"),
        "info": ("#E4EFFB", "#185FA5"),
        "warning": ("#FAEDD6", "#854F0B"),
        "danger": ("#FBE3E3", "#A32D2D"),
        "neutral": ("#EEF0F6", "#5B6272"),
    }


def status_colors() -> dict[str, tuple[str, str]]:
    """当前明暗模式下的语义色 (背景, 文字)，供徽章与弹窗共用。"""
    return _status_colors()


class StatusDelegate(QStyledItemDelegate):
    """状态列绘制圆角徽章；文本过长时退化为彩色省略文字。"""

    def paint(self, painter: QPainter, option, index) -> None:
        # 结果表格只读展示：清除当前项焦点态，避免 Qt 绘制 WinUI 风格焦点矩形。
        option.state &= ~QStyle.StateFlag.State_HasFocus

        model = index.model()
        header = ""
        if model is not None:
            header = str(
                model.headerData(index.column(), Qt.Orientation.Horizontal) or ""
            )
        text = str(index.data(Qt.ItemDataRole.DisplayRole) or "").strip()
        kind = status_kind(text) if "状态" in header else None
        if kind is None:
            super().paint(painter, option, index)
            return

        painter.save()
        if option.state & QStyle.StateFlag.State_Selected:
            painter.fillRect(
                option.rect,
                option.palette.color(QPalette.ColorRole.Highlight),
            )

        background, foreground = _status_colors()[kind]
        metrics = QFontMetrics(option.font)
        badge_width = metrics.horizontalAdvance(text) + 16
        available = option.rect.width() - 12
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)

        if badge_width <= available:
            box = QRectF(
                option.rect.left() + 6,
                option.rect.center().y() - 10,
                badge_width,
                20,
            )
            painter.setPen(Qt.PenStyle.NoPen)
            painter.setBrush(QColor(background))
            painter.drawRoundedRect(box, 10, 10)
            painter.setPen(QColor(foreground))
            painter.drawText(box, Qt.AlignmentFlag.AlignCenter, text)
        else:
            painter.setPen(QColor(foreground))
            painter.drawText(
                QRectF(option.rect).adjusted(8, 0, -6, 0),
                Qt.AlignmentFlag.AlignVCenter | Qt.AlignmentFlag.AlignLeft,
                metrics.elidedText(text, Qt.TextElideMode.ElideRight, available),
            )
        painter.restore()


class StatusBadge(QLabel):
    """语义状态徽章，自绘胶囊背景。

    Qt 的 QSS 无法给 QLabel 的 background 应用 border-radius（实测加
    border / WA_StyledBackground 都仍是直角），因此这里与表格的
    StatusDelegate 保持同一套画法：调色板语义色 + 圆角矩形 + 居中文字。
    """

    def __init__(self, text: str = "", kind: str = "neutral", parent=None):
        super().__init__(text, parent)
        self.setObjectName("statusBadge")
        self.setAlignment(Qt.AlignmentFlag.AlignCenter)
        self._kind = "neutral"
        self.set_status(text, kind)

    def set_status(self, text: str, kind: str = "neutral") -> None:
        self.setText(text)
        self._kind = kind if kind in _STATUS_KINDS else "neutral"
        self.setProperty("status", self._kind)
        self.style().unpolish(self)
        self.style().polish(self)
        self.update()

    def paintEvent(self, event) -> None:
        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        background, foreground = _status_colors()[self._kind]
        rect = QRectF(self.rect()).adjusted(0.5, 0.5, -0.5, -0.5)
        radius = min(rect.height() / 2, SCALE.radius_pill)
        painter.setPen(Qt.PenStyle.NoPen)
        painter.setBrush(QColor(background))
        painter.drawRoundedRect(rect, radius, radius)
        painter.setPen(QColor(foreground))
        metrics = QFontMetrics(self.font())
        available = max(1, int(rect.width() - 12))
        painter.drawText(
            rect,
            Qt.AlignmentFlag.AlignCenter,
            metrics.elidedText(
                self.text(), Qt.TextElideMode.ElideRight, available
            ),
        )
        painter.end()


class PageHeader(QWidget):
    """功能页身份区：标题、说明、状态徽章与可选操作按钮。"""

    def __init__(self, title: str = "", subtitle: str = "", parent=None):
        super().__init__(parent)
        self.setObjectName("pageHeader")
        layout = QHBoxLayout(self)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(12)

        text_box = QVBoxLayout()
        text_box.setSpacing(4)
        self._title = QLabel(title)
        self._title.setObjectName("pageTitle")
        self._subtitle = QLabel(subtitle)
        self._subtitle.setObjectName("pageSubtitle")
        self._subtitle.setWordWrap(True)
        text_box.addWidget(self._title)
        text_box.addWidget(self._subtitle)
        layout.addLayout(text_box, 1)

        self._actions = QHBoxLayout()
        self._actions.setSpacing(8)
        layout.addLayout(self._actions, 0)

        self._badge = StatusBadge("", "neutral")
        self._badge.setVisible(False)
        self._actions.addWidget(
            self._badge, 0, Qt.AlignmentFlag.AlignVCenter
        )
        self.setVisible(bool(title))

    def set_title(self, title: str) -> None:
        self._title.setText(title)
        self.setVisible(bool(title))

    def set_subtitle(self, subtitle: str) -> None:
        self._subtitle.setText(subtitle)
        self._subtitle.setVisible(bool(subtitle))

    def set_status(self, text: str, kind: str = "neutral") -> None:
        self._badge.set_status(text, kind)
        self._badge.setVisible(bool(text))

    def add_action(self, widget: QWidget) -> None:
        self._actions.addWidget(widget, 0, Qt.AlignmentFlag.AlignVCenter)


class MetricCard(QFrame):
    """单个统计卡：上方标签、下方数值。"""

    def __init__(self, label: str = "", value="0", parent=None):
        super().__init__(parent)
        self.setObjectName("metricCard")
        self.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)
        layout = QVBoxLayout(self)
        layout.setContentsMargins(14, 10, 14, 10)
        layout.setSpacing(2)
        self._label = QLabel(label)
        self._label.setObjectName("metricLabel")
        self._value = QLabel(str(value))
        self._value.setObjectName("metricValue")
        layout.addWidget(self._label)
        layout.addWidget(self._value)

    def set_value(self, value) -> None:
        self._value.setText(str(value))


class MetricRow(QWidget):
    """一行统计卡，页面可通过 set_value(label, value) 更新。"""

    def __init__(self, metrics=(), parent=None):
        super().__init__(parent)
        self._layout = QHBoxLayout(self)
        self._layout.setContentsMargins(0, 0, 0, 0)
        self._layout.setSpacing(10)
        self._cards: dict[str, MetricCard] = {}
        for label, value in metrics:
            card = MetricCard(label, value)
            self._layout.addWidget(card, 1)
            self._cards[label] = card

    def set_value(self, label: str, value) -> None:
        card = self._cards.get(label)
        if card is not None:
            card.set_value(value)


class Stepper(QWidget):
    """横向阶段指示器，颜色取自当前调色板，无需额外 QSS。"""

    def __init__(self, steps=(), parent=None):
        super().__init__(parent)
        self.setObjectName("stepper")
        self.setMinimumHeight(36)
        self.setSizePolicy(
            QSizePolicy.Policy.Expanding, QSizePolicy.Policy.Fixed
        )
        self._steps = list(steps)
        self._current = 0

    def set_current(self, index: int) -> None:
        self._current = max(0, min(len(self._steps) - 1, int(index)))
        self.update()

    def paintEvent(self, event) -> None:
        super().paintEvent(event)
        if not self._steps:
            return

        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        palette = self.palette()
        accent = palette.color(QPalette.ColorRole.Highlight)
        muted = palette.color(QPalette.ColorRole.PlaceholderText)
        text_color = palette.color(QPalette.ColorRole.WindowText)
        painter.setFont(self.font())

        count = len(self._steps)
        segment = self.width() / count
        centers = [segment * (i + 0.5) for i in range(count)]
        dot_y = 8.0
        radius = 4.0

        for i in range(count - 1):
            color = accent if i < self._current else muted
            painter.setPen(QPen(color, 1.2))
            painter.drawLine(
                QPointF(centers[i] + radius + 3, dot_y),
                QPointF(centers[i + 1] - radius - 3, dot_y),
            )

        for i, label in enumerate(self._steps):
            done = i < self._current
            active = i == self._current
            color = accent if (done or active) else muted
            painter.setPen(Qt.PenStyle.NoPen)
            painter.setBrush(QBrush(color))
            size = radius + (1.5 if active else 0.0)
            painter.drawEllipse(QPointF(centers[i], dot_y), size, size)
            painter.setPen(accent if active else (text_color if done else muted))
            painter.drawText(
                QRectF(centers[i] - segment / 2, dot_y + 10, segment, 20),
                Qt.AlignmentFlag.AlignHCenter | Qt.AlignmentFlag.AlignTop,
                label,
            )
        painter.end()


class Toast(QFrame):
    """附着在父窗口右下角的轻量通知，带淡入淡出。"""

    def __init__(self, parent=None):
        super().__init__(parent)
        self.setObjectName("toast")
        self.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)
        layout = QHBoxLayout(self)
        layout.setContentsMargins(12, 8, 12, 8)
        layout.setSpacing(8)
        self._dot = QLabel()
        self._dot.setFixedSize(8, 8)
        layout.addWidget(self._dot)
        self._label = QLabel()
        self._label.setObjectName("toastText")
        layout.addWidget(self._label)

        self._effect = QGraphicsOpacityEffect(self)
        self._effect.setOpacity(1.0)
        self.setGraphicsEffect(self._effect)
        self._animation = QPropertyAnimation(self._effect, b"opacity", self)
        self._animation.setDuration(SCALE.motion_ms)
        self._timer = QTimer(self)
        self._timer.setSingleShot(True)
        self._timer.timeout.connect(self._fade_out)
        self.hide()

    @classmethod
    def notify(
        cls,
        parent: QWidget,
        text: str,
        kind: str = "success",
        duration: int = 2600,
    ) -> "Toast":
        existing = parent.findChildren(cls)
        toast = existing[0] if existing else cls(parent)
        toast._label.setText(text)
        color = _status_colors()[
            kind if kind in _STATUS_KINDS else "neutral"
        ][1]
        toast._dot.setStyleSheet(
            f"background: {color}; border-radius: 4px;"
        )
        toast.adjustSize()
        toast._place()
        toast.show()
        toast.raise_()
        toast._animation.stop()
        toast._effect.setOpacity(0.0)
        toast._animation.setStartValue(0.0)
        toast._animation.setEndValue(1.0)
        toast._animation.start()
        toast._timer.start(duration)
        return toast

    def _place(self) -> None:
        parent = self.parentWidget()
        if parent is None:
            return
        margin = 16
        self.move(
            max(0, parent.width() - self.width() - margin),
            max(0, parent.height() - self.height() - margin),
        )

    def _fade_out(self) -> None:
        self._animation.stop()
        self._animation.setStartValue(1.0)
        self._animation.setEndValue(0.0)
        self._animation.start()
        QTimer.singleShot(SCALE.motion_ms, self.hide)


class Switch(QAbstractButton):
    """设置项使用的开关按钮，颜色取自当前调色板。"""

    def __init__(self, checked: bool = False, parent=None):
        super().__init__(parent)
        self.setObjectName("switch")
        self.setCheckable(True)
        self.setChecked(checked)
        self.setFixedSize(36, 20)
        self.setCursor(Qt.CursorShape.PointingHandCursor)

    def paintEvent(self, event) -> None:
        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        palette = self.palette()
        track = palette.color(
            QPalette.ColorRole.Highlight
            if self.isChecked()
            else QPalette.ColorRole.Mid
        )
        painter.setPen(Qt.PenStyle.NoPen)
        painter.setBrush(QBrush(track))
        painter.drawRoundedRect(
            QRectF(0, 0, self.width(), self.height()), 10, 10
        )
        knob_x = self.width() - 18 if self.isChecked() else 2
        painter.setBrush(QBrush(QColor("#FFFFFF")))
        painter.drawEllipse(QRectF(knob_x, 2, 16, 16))
        painter.end()


class SegmentedControl(QWidget):
    """分段选择器，供主题切换等短选项使用。"""

    currentChanged = Signal(int)

    def __init__(self, labels=(), parent=None):
        super().__init__(parent)
        self.setObjectName("segmentBar")
        self.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)
        layout = QHBoxLayout(self)
        layout.setContentsMargins(3, 3, 3, 3)
        layout.setSpacing(2)
        self._group = QButtonGroup(self)
        self._group.setExclusive(True)
        self._buttons: list[QPushButton] = []
        for index, label in enumerate(labels):
            button = QPushButton(str(label))
            button.setObjectName("segmentButton")
            button.setCheckable(True)
            button.setProperty("selected", False)
            button.setCursor(Qt.CursorShape.PointingHandCursor)
            button.clicked.connect(
                lambda _checked=False, i=index: self.set_current(i, True)
            )
            self._group.addButton(button)
            layout.addWidget(button, 1)
            self._buttons.append(button)
        if self._buttons:
            self.set_current(0)

    def set_current(self, index: int, notify: bool = False) -> None:
        if not 0 <= index < len(self._buttons):
            return
        for i, button in enumerate(self._buttons):
            button.setChecked(i == index)
            button.setProperty("selected", i == index)
            button.style().unpolish(button)
            button.style().polish(button)
        if notify:
            self.currentChanged.emit(index)

    def current_index(self) -> int:
        for i, button in enumerate(self._buttons):
            if button.isChecked():
                return i
        return -1


class EmptyState(QFrame):
    """表格/列表无数据时的占位提示。"""

    def __init__(self, text: str = "暂无数据", hint: str = "", parent=None):
        super().__init__(parent)
        self.setObjectName("emptyState")
        self.setMinimumHeight(140)
        layout = QVBoxLayout(self)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(6)
        layout.addStretch(1)
        self._text = QLabel(text)
        self._text.setObjectName("emptyStateText")
        self._text.setAlignment(Qt.AlignmentFlag.AlignCenter)
        layout.addWidget(self._text, 0, Qt.AlignmentFlag.AlignHCenter)
        if hint:
            self._hint = QLabel(hint)
            self._hint.setObjectName("cardHint")
            layout.addWidget(self._hint, 0, Qt.AlignmentFlag.AlignHCenter)
        layout.addStretch(1)


def ghost_button(text: str) -> QPushButton:
    button = QPushButton(text)
    button.setObjectName("ghostButton")
    button.setCursor(Qt.CursorShape.PointingHandCursor)
    return button


class RoundedScrollBar(QScrollBar):
    """自绘圆角滚动条。

    Qt 6.12 + Fusion 会忽略 QSS 中 QScrollBar::handle 的 border-radius，
    因此滑块与轨道改由 paintEvent 绘制，颜色随当前调色板明暗切换。
    """

    def paintEvent(self, event) -> None:
        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        vertical = self.orientation() == Qt.Orientation.Vertical
        length = self.height() if vertical else self.width()
        thickness = self.width() if vertical else self.height()
        if length <= 0 or thickness <= 0:
            painter.end()
            return

        # 文字色由 build_palette 明确设置，用它判断明暗比窗口色可靠。
        dark = (
            self.palette().color(QPalette.ColorRole.WindowText).lightness()
            > 128
        )
        color = QColor("#5B6375") if dark else QColor("#BFC6D5")
        if self.underMouse():
            color = color.lighter(120) if dark else color.darker(115)

        minimum, maximum = self.minimum(), self.maximum()
        page = max(1, self.pageStep())
        span = max(1, maximum - minimum + page)
        handle_length = max(30, round(length * page / span))
        travel = max(1, length - handle_length)
        ratio = (self.value() - minimum) / max(1, maximum - minimum)
        offset = round(ratio * travel)
        inset = 1.0
        side = thickness - inset * 2
        if vertical:
            box = QRectF(inset, offset, side, min(handle_length, length))
        else:
            box = QRectF(offset, inset, min(handle_length, length), side)

        # 矩形 + 两端椭圆组成胶囊，避免依赖 drawRoundedRect 在滚动条上的实现差异。
        cap = min(box.width(), box.height()) / 2
        painter.setPen(Qt.PenStyle.NoPen)
        painter.setBrush(QBrush(color))
        if vertical:
            painter.drawEllipse(
                QRectF(box.left(), box.top(), box.width(), cap * 2)
            )
            painter.drawEllipse(
                QRectF(
                    box.left(),
                    box.bottom() - cap * 2,
                    box.width(),
                    cap * 2,
                )
            )
            painter.drawRect(
                QRectF(
                    box.left(),
                    box.top() + cap,
                    box.width(),
                    box.height() - cap * 2,
                )
            )
        else:
            painter.drawEllipse(
                QRectF(box.left(), box.top(), cap * 2, box.height())
            )
            painter.drawEllipse(
                QRectF(
                    box.right() - cap * 2,
                    box.top(),
                    cap * 2,
                    box.height(),
                )
            )
            painter.drawRect(
                QRectF(
                    box.left() + cap,
                    box.top(),
                    box.width() - cap * 2,
                    box.height(),
                )
            )
        painter.end()


def install_rounded_scrollbars(root: QWidget) -> None:
    """给 root 及其所有滚动区域换上圆角滚动条；重复调用是安全的。"""
    areas = [root] + root.findChildren(QAbstractScrollArea)
    for area in areas:
        if not isinstance(area, QAbstractScrollArea):
            continue
        for vertical in (True, False):
            orientation = (
                Qt.Orientation.Vertical if vertical else Qt.Orientation.Horizontal
            )
            current = (
                area.verticalScrollBar()
                if vertical
                else area.horizontalScrollBar()
            )
            if isinstance(current, RoundedScrollBar):
                continue
            replacement = RoundedScrollBar(orientation, area)
            if vertical:
                area.setVerticalScrollBar(replacement)
            else:
                area.setHorizontalScrollBar(replacement)

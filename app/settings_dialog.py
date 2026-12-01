"""设置窗口：主题、背景、透明度、日志与 FFmpeg 配置。"""

from __future__ import annotations

from .message_box import QMessageBox

from pathlib import Path

from PySide6.QtCore import QPointF, QRectF, QTimer, Qt, QUrl
from PySide6.QtGui import (
    QColor,
    QDesktopServices,
    QFont,
    QPainter,
    QPainterPath,
    QPen,
    QPixmap,
)
from PySide6.QtWidgets import (
    QAbstractButton,
    QButtonGroup,
    QDialog,
    QFileDialog,
    QFrame,
    QHBoxLayout,
    QLabel,
    QPushButton,
    QScrollArea,
    QStackedWidget,
    QVBoxLayout,
    QWidget,
)

from .icons import app_icon, make_icon, sakura_logo_pixmap
from .platform import high_contrast_enabled
from .services import AppServices
from .theme import THEME_BY_KEY, Theme
from .theme_manager import ThemeManager
from .widgets import (
    CheckBox,
    ElidedLabel,
    PathPicker,
    Switch,
    ThemedSlider,
    install_rounded_scrollbars,
    primary_button,
    secondary_button,
)

SECTIONS = (
    ("外观", "palette"),
    ("背景", "image"),
    ("透明度", "opacity"),
    ("日志", "file"),
    ("FFmpeg", "tool"),
    ("退出确认", "power"),
)

ACCENT_PRESETS = (
    ("默认", ""),
    ("樱红", "#B8326A"),
    ("靛蓝", "#4F6FE0"),
    ("青绿", "#0F6E56"),
    ("琥珀", "#BA7517"),
    ("紫罗兰", "#7F77DD"),
)


class ThemeCard(QAbstractButton):
    """用迷你界面预览一个主题，点击即可切换。"""

    def __init__(self, theme: Theme, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self._theme = theme
        self.setCheckable(True)
        self.setFixedSize(112, 94)
        self.setCursor(Qt.CursorShape.PointingHandCursor)
        self.setFocusPolicy(Qt.FocusPolicy.StrongFocus)
        self.setToolTip(theme.description)
        self.setAccessibleName(theme.name)

    def set_theme(self, theme: Theme) -> None:
        """强调色变化后刷新预览，不必重建卡片。"""
        self._theme = theme
        self.update()

    def enterEvent(self, event) -> None:
        self.update()
        super().enterEvent(event)

    def leaveEvent(self, event) -> None:
        self.update()
        super().leaveEvent(event)

    def paintEvent(self, event) -> None:
        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        theme = self._theme

        outer = QRectF(self.rect()).adjusted(1.5, 1.5, -1.5, -1.5)
        border = QColor(theme.card_border)
        if self.isChecked():
            border = QColor(theme.accent)
        elif self.underMouse():
            border = QColor(theme.accent_hover)

        painter.setPen(QPen(border, 2.0 if self.isChecked() else 1.0))
        painter.setBrush(QColor(theme.window))
        painter.drawRoundedRect(outer, 12, 12)

        preview = QRectF(
            outer.left() + 9,
            outer.top() + 9,
            outer.width() - 18,
            outer.height() - 38,
        )
        painter.setPen(QPen(QColor(theme.card_border), 1))
        painter.setBrush(QColor(theme.card))
        painter.drawRoundedRect(preview, 7, 7)

        clip = QPainterPath()
        clip.addRoundedRect(preview, 7, 7)
        painter.save()
        painter.setClipPath(clip)
        painter.setPen(Qt.PenStyle.NoPen)

        strip = QRectF(
            preview.left(),
            preview.top(),
            preview.width() * 0.32,
            preview.height(),
        )
        painter.setBrush(QColor(theme.sidebar))
        painter.drawRect(strip)

        painter.setBrush(QColor(theme.accent))
        painter.drawRoundedRect(
            QRectF(strip.left() + 5, strip.top() + 9, strip.width() - 10, 5),
            2.5,
            2.5,
        )
        painter.setBrush(QColor(theme.icon_muted))
        painter.drawRoundedRect(
            QRectF(strip.left() + 5, strip.top() + 19, strip.width() - 14, 4),
            2.0,
            2.0,
        )
        painter.drawRoundedRect(
            QRectF(strip.left() + 5, strip.top() + 27, strip.width() - 18, 4),
            2.0,
            2.0,
        )

        content_left = strip.right() + 7
        painter.setBrush(QColor(theme.hover))
        painter.drawRoundedRect(
            QRectF(content_left, preview.top() + 8, preview.width() * 0.26, 8),
            3,
            3,
        )
        painter.setBrush(QColor(theme.card_border))
        painter.drawRoundedRect(
            QRectF(content_left, preview.top() + 24, preview.width() * 0.48, 4),
            2,
            2,
        )
        painter.drawRoundedRect(
            QRectF(content_left, preview.top() + 33, preview.width() * 0.36, 4),
            2,
            2,
        )
        painter.setBrush(QColor(theme.accent_soft))
        painter.setPen(QPen(QColor(theme.accent), 1))
        painter.drawRoundedRect(
            QRectF(content_left, preview.bottom() - 20, preview.width() * 0.28, 10),
            5,
            5,
        )
        painter.restore()

        font = QFont("Microsoft YaHei UI")
        font.setPixelSize(13)
        font.setWeight(
            QFont.Weight.DemiBold if self.isChecked() else QFont.Weight.Medium
        )
        painter.setFont(font)
        painter.setPen(QColor(theme.text))
        painter.drawText(
            QRectF(outer.left() + 12, preview.bottom() + 6, outer.width() - 30, 20),
            Qt.AlignmentFlag.AlignLeft | Qt.AlignmentFlag.AlignVCenter,
            theme.name,
        )

        if self.isChecked():
            painter.setPen(Qt.PenStyle.NoPen)
            painter.setBrush(QColor(theme.accent))
            painter.drawEllipse(QPointF(outer.right() - 15, preview.bottom() + 16), 4, 4)


class SettingsDialog(QDialog):
    """非模态设置窗口，修改立即生效。"""

    def __init__(
        self,
        manager: ThemeManager,
        services: AppServices,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._manager = manager
        self._services = services
        self.setObjectName("settingsDialog")
        self.setWindowTitle("设置 · sakura")
        self.setWindowIcon(app_icon())
        self.setModal(False)
        self.setMinimumSize(560, 480)
        self._positioned = False

        self._blur_timer = QTimer(self)
        self._blur_timer.setSingleShot(True)
        self._blur_timer.setInterval(180)
        self._blur_timer.timeout.connect(self._commit_blur)

        self._cards: dict[str, ThemeCard] = {}
        self._accent_dots: list[tuple[str, QPushButton]] = []
        self._nav_items: list[tuple[QPushButton, str]] = []
        self._page_scrolls: list[QScrollArea] = []
        self._section_index: dict[str, int] = {
            "appearance": 0,
            "background": 1,
            "opacity": 2,
            "logging": 3,
            "ffmpeg": 4,
            "exit": 5,
        }
        self._build()
        self.resize(680, 640)
        manager.changed.connect(self._on_manager_changed)
        manager.opacityChanged.connect(self._sync_opacity)
        manager.blurChanged.connect(self._sync_blur)
        install_rounded_scrollbars(self)
        self._sync()

    # ---------------- 构建 ----------------
    def _build(self) -> None:
        outer = QVBoxLayout(self)
        outer.setContentsMargins(20, 18, 20, 16)
        outer.setSpacing(12)
        outer.addLayout(self._build_head())

        body = QHBoxLayout()
        body.setSpacing(14)

        self._nav = QFrame()
        self._nav.setObjectName("settingsNav")
        self._nav.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)
        self._nav.setFixedWidth(150)
        nav_layout = QVBoxLayout(self._nav)
        nav_layout.setContentsMargins(8, 8, 8, 8)
        nav_layout.setSpacing(4)
        self._nav_group = QButtonGroup(self)
        self._nav_group.setExclusive(True)
        for index, (title, icon_name) in enumerate(SECTIONS):
            button = QPushButton(title)
            button.setObjectName("settingsNavItem")
            button.setCheckable(True)
            button.setCursor(Qt.CursorShape.PointingHandCursor)
            button.setIcon(
                make_icon(icon_name, self._manager.theme.icon_muted, 16)
            )
            button.clicked.connect(
                lambda _checked=False, i=index: self._switch_section(i)
            )
            self._nav_group.addButton(button)
            nav_layout.addWidget(button)
            self._nav_items.append((button, icon_name))
        nav_layout.addStretch(1)
        body.addWidget(self._nav)

        self._stack = QStackedWidget()
        self._stack.setObjectName("settingsStack")
        self._make_page(self._build_appearance_page())
        self._make_page(
            self._build_simple_page(
                "背景图片",
                "选择一张图片铺满主界面；留白面板会透出背景。",
                self._build_background_card(),
            )
        )
        self._make_page(
            self._build_simple_page(
                "透明度",
                "调整功能卡片与输入框、表格、按钮的不透明度；设置背景图片后效果最明显。",
                self._build_opacity_card(),
            )
        )
        self._make_page(
            self._build_simple_page(
                "日志",
                "记录每次功能操作及涉及的文件，按天写入日志文件。",
                self._build_logging_card(),
            )
        )
        self._make_page(
            self._build_simple_page(
                "FFmpeg",
                "部分音声功能依赖 FFmpeg。留空时自动从系统 PATH 查找。",
                self._build_ffmpeg_card(),
            )
        )
        self._make_page(
            self._build_simple_page("退出确认", "", self._build_exit_card())
        )
        body.addWidget(self._stack, 1)
        outer.addLayout(body, 1)

        footer = QHBoxLayout()
        footer.addStretch(1)
        done = primary_button("完成")
        done.clicked.connect(self.close)
        footer.addWidget(done)
        outer.addLayout(footer)
        self._switch_section(0)

    def _make_page(self, content: QWidget) -> QScrollArea:
        scroll = QScrollArea()
        scroll.setObjectName("settingsScroll")
        scroll.setWidgetResizable(True)
        scroll.setFrameShape(QFrame.Shape.NoFrame)
        scroll.setHorizontalScrollBarPolicy(
            Qt.ScrollBarPolicy.ScrollBarAlwaysOff
        )
        scroll.viewport().setAutoFillBackground(False)
        scroll.setWidget(content)
        self._stack.addWidget(scroll)
        self._page_scrolls.append(scroll)
        return scroll

    def _build_simple_page(
        self, title: str, hint: str, card: QWidget
    ) -> QWidget:
        page = QWidget()
        page.setObjectName("settingsBody")
        layout = QVBoxLayout(page)
        layout.setContentsMargins(4, 2, 8, 2)
        layout.setSpacing(12)
        layout.addWidget(self._section_title(title))
        if hint:
            layout.addWidget(self._section_hint(hint))
        layout.addWidget(card)
        layout.addStretch(1)
        return page

    def _build_appearance_page(self) -> QWidget:
        page = QWidget()
        page.setObjectName("settingsBody")
        layout = QVBoxLayout(page)
        layout.setContentsMargins(4, 2, 8, 2)
        layout.setSpacing(12)

        layout.addWidget(self._section_title("外观主题"))
        layout.addWidget(
            self._section_hint("选择后立即生效，并会在下次启动时保持。")
        )
        cards_row = QHBoxLayout()
        cards_row.setSpacing(10)
        self._card_group = QButtonGroup(self)
        self._card_group.setExclusive(True)
        for theme in self._manager.themes:
            card = ThemeCard(theme)
            card.clicked.connect(
                lambda _checked=False, key=theme.key: self._manager.set_theme(key)
            )
            self._card_group.addButton(card)
            self._cards[theme.key] = card
            cards_row.addWidget(card)
        cards_row.addStretch(1)
        layout.addLayout(cards_row)
        layout.addWidget(self._build_accent_card())
        layout.addWidget(self._build_platform_card())
        layout.addStretch(1)
        return page

    def _build_accent_card(self) -> QFrame:
        card = QFrame()
        card.setObjectName("settingsCard")
        layout = QVBoxLayout(card)
        layout.setContentsMargins(16, 14, 16, 14)
        layout.setSpacing(10)
        layout.addWidget(self._section_title("强调色"))
        layout.addWidget(
            self._section_hint("更换界面强调色；选择「默认」恢复主题原色。")
        )
        row = QHBoxLayout()
        row.setSpacing(10)
        for label, color in ACCENT_PRESETS:
            dot = QPushButton()
            dot.setObjectName("accentDot")
            dot.setFixedSize(24, 24)
            dot.setCursor(Qt.CursorShape.PointingHandCursor)
            dot.setToolTip(label)
            dot.clicked.connect(
                lambda _checked=False, value=color: self._manager.set_accent(value)
            )
            row.addWidget(dot)
            self._accent_dots.append((color, dot))
        row.addStretch(1)
        layout.addLayout(row)
        return card

    def _switch_section(self, index: int) -> None:
        if not 0 <= index < self._stack.count():
            return
        self._stack.setCurrentIndex(index)
        for i, (button, _icon) in enumerate(self._nav_items):
            button.setChecked(i == index)

    def _sync_accent(self) -> None:
        current = self._manager.accent
        theme = self._manager.theme
        default = THEME_BY_KEY.get(theme.key, theme).accent
        for color, dot in self._accent_dots:
            selected = color == current
            border = (
                f"2px solid {theme.text}"
                if selected
                else "1px solid rgba(128,128,128,45)"
            )
            background = color or default
            dot.setStyleSheet(
                f"background: {background}; border-radius: 12px; border: {border};"
            )

    def _build_platform_card(self) -> QFrame:
        card = QFrame()
        card.setObjectName("settingsCard")
        layout = QVBoxLayout(card)
        layout.setContentsMargins(16, 14, 16, 14)
        layout.setSpacing(10)
        layout.addWidget(self._section_title("系统融合"))
        layout.addWidget(
            self._section_hint(
                "无边框标题栏与 Windows 11 原生圆角在重启后生效；窗口保持不透明以确保稳定。"
            )
        )
        self._follow_switch = Switch(self._manager.follow_system)
        self._effects_switch = Switch(self._manager.platform_effects)
        self._follow_switch.toggled.connect(self._manager.set_follow_system)
        self._effects_switch.toggled.connect(self._manager.set_platform_effects)
        for caption_text, switch in (
            ("跟随系统深浅色", self._follow_switch),
            ("平台效果（无边框标题栏 / Mica）", self._effects_switch),
        ):
            row = QHBoxLayout()
            row.setSpacing(10)
            caption = QLabel(caption_text)
            caption.setObjectName("fieldLabel")
            row.addWidget(caption)
            row.addStretch(1)
            row.addWidget(switch)
            layout.addLayout(row)
        self._platform_status = QLabel("")
        self._platform_status.setObjectName("sectionHint")
        layout.addWidget(self._platform_status)
        return card

    def _sync_platform(self) -> None:
        for switch, value in (
            (self._follow_switch, self._manager.follow_system),
            (self._effects_switch, self._manager.platform_effects),
        ):
            switch.blockSignals(True)
            switch.setChecked(value)
            switch.blockSignals(False)
        mica = (
            "已请求（窗口保持不透明）"
            if self._manager.mica_active
            else "当前环境不支持，已回退"
        )
        contrast = "开启" if high_contrast_enabled() else "关闭"
        self._platform_status.setText(
            f"Mica：{mica} · 系统高对比度：{contrast}"
        )

    def _refresh_nav_icons(self) -> None:
        color = self._manager.theme.icon_muted
        for button, icon_name in self._nav_items:
            button.setIcon(make_icon(icon_name, color, 16))

    @staticmethod
    def _section_title(text: str) -> QLabel:
        label = QLabel(text)
        label.setObjectName("sectionTitle")
        return label

    @staticmethod
    def _section_hint(text: str) -> QLabel:
        label = QLabel(text)
        label.setObjectName("sectionHint")
        label.setWordWrap(True)
        return label

    def _build_head(self) -> QHBoxLayout:
        head = QHBoxLayout()
        head.setSpacing(14)

        logo = QLabel()
        logo.setFixedSize(44, 44)
        logo.setPixmap(sakura_logo_pixmap(44, 2))

        text_box = QVBoxLayout()
        text_box.setSpacing(3)
        title = QLabel("设置")
        title.setObjectName("settingsTitle")
        subtitle = QLabel("调整外观、日志与工具路径。")
        subtitle.setObjectName("settingsSubtitle")
        text_box.addWidget(title)
        text_box.addWidget(subtitle)

        head.addWidget(logo)
        head.addLayout(text_box, 1)
        return head

    def _build_background_card(self) -> QFrame:
        card = QFrame()
        card.setObjectName("settingsCard")

        layout = QVBoxLayout(card)
        layout.setContentsMargins(16, 16, 16, 14)
        layout.setSpacing(12)

        row = QHBoxLayout()
        row.setSpacing(16)

        self._preview = QLabel("无背景")
        self._preview.setObjectName("backgroundPreview")
        self._preview.setFixedSize(132, 80)
        self._preview.setAlignment(Qt.AlignmentFlag.AlignCenter)

        info = QVBoxLayout()
        info.setSpacing(6)

        self._path_label = ElidedLabel("未设置背景图片")
        self._path_label.setObjectName("backgroundPath")

        hint = QLabel("支持 PNG / JPG / WEBP / BMP")
        hint.setObjectName("sectionHint")

        buttons = QHBoxLayout()
        buttons.setSpacing(8)
        choose = secondary_button("选择图片…")
        choose.clicked.connect(self._choose_background)
        self._clear_button = secondary_button("清除背景")
        self._clear_button.clicked.connect(self._manager.clear_background)
        buttons.addWidget(choose)
        buttons.addWidget(self._clear_button)
        buttons.addStretch(1)

        info.addWidget(self._path_label)
        info.addWidget(hint)
        info.addStretch(1)
        info.addLayout(buttons)

        row.addWidget(self._preview)
        row.addLayout(info, 1)
        layout.addLayout(row)

        self._blur_slider = ThemedSlider(Qt.Orientation.Horizontal)
        self._blur_slider.setMinimumHeight(24)
        self._blur_slider.setRange(
            ThemeManager.MIN_BLUR_RADIUS, ThemeManager.MAX_BLUR_RADIUS
        )
        self._blur_slider.setValue(self._manager.blur_radius)
        self._blur_slider.valueChanged.connect(self._on_blur_changed)
        self._blur_slider.sliderReleased.connect(self._commit_blur)

        self._blur_value = QLabel(f"{self._manager.blur_radius} px")
        self._blur_value.setObjectName("valueLabel")
        self._blur_value.setMinimumWidth(44)
        self._blur_value.setAlignment(
            Qt.AlignmentFlag.AlignRight | Qt.AlignmentFlag.AlignVCenter
        )
        layout.addLayout(
            self._slider_row("模糊", self._blur_slider, self._blur_value)
        )
        return card

    def _build_opacity_card(self) -> QFrame:
        card = QFrame()
        card.setObjectName("settingsCard")

        layout = QVBoxLayout(card)
        layout.setContentsMargins(16, 14, 16, 14)
        layout.setSpacing(10)

        self._opacity_slider = ThemedSlider(Qt.Orientation.Horizontal)
        self._opacity_slider.setMinimumHeight(24)
        self._opacity_slider.setRange(ThemeManager.MIN_OPACITY, 100)
        self._opacity_slider.setValue(self._manager.content_opacity)
        self._opacity_slider.valueChanged.connect(self._on_opacity_changed)
        self._opacity_slider.sliderReleased.connect(self._commit_opacity)
        self._opacity_value = self._value_label(self._manager.content_opacity)

        self._control_slider = ThemedSlider(Qt.Orientation.Horizontal)
        self._control_slider.setMinimumHeight(24)
        self._control_slider.setRange(ThemeManager.MIN_OPACITY, 100)
        self._control_slider.setValue(self._manager.control_opacity)
        self._control_slider.valueChanged.connect(self._on_control_changed)
        self._control_slider.sliderReleased.connect(self._commit_control)
        self._control_value = self._value_label(self._manager.control_opacity)

        self._control_link = CheckBox("跟随面板")
        self._control_link.setChecked(self._manager.control_linked)
        self._control_link.toggled.connect(self._on_control_link_toggled)

        layout.addLayout(
            self._slider_row("面板", self._opacity_slider, self._opacity_value)
        )
        layout.addLayout(
            self._slider_row("控件", self._control_slider, self._control_value)
        )
        layout.addWidget(self._control_link)
        self._control_slider.setEnabled(not self._manager.control_linked)
        return card

    @staticmethod
    def _value_label(value: int) -> QLabel:
        label = QLabel(f"{value}%")
        label.setObjectName("valueLabel")
        label.setMinimumWidth(44)
        label.setAlignment(
            Qt.AlignmentFlag.AlignRight | Qt.AlignmentFlag.AlignVCenter
        )
        return label

    @staticmethod
    def _slider_row(caption: str, slider, value_label: QLabel) -> QHBoxLayout:
        row = QHBoxLayout()
        row.setSpacing(12)
        label = QLabel(caption)
        label.setObjectName("fieldLabel")
        label.setFixedWidth(36)
        row.addWidget(label)
        row.addWidget(slider, 1)
        row.addWidget(value_label)
        return row

    def _build_logging_card(self) -> QFrame:
        card = QFrame()
        card.setObjectName("settingsCard")

        layout = QVBoxLayout(card)
        layout.setContentsMargins(16, 14, 16, 14)
        layout.setSpacing(8)

        self._log_picker = PathPicker("日志目录", "dir")
        self._log_picker.set_path(self._services.log_directory)
        self._log_picker.edit.setPlaceholderText(
            f"默认：{self._services.default_log_directory}"
        )
        self._log_picker.pathChanged.connect(self._services.set_log_directory)
        layout.addWidget(self._log_picker)

        hint = self._section_hint(
            "日志文件命名：sakura_YYYY-MM-DD.log。留空时使用默认目录。"
        )
        layout.addWidget(hint)

        row = QHBoxLayout()
        open_button = secondary_button("打开日志目录")
        open_button.clicked.connect(self._open_log_directory)
        row.addWidget(open_button)
        row.addStretch(1)
        layout.addLayout(row)
        return card

    def _build_ffmpeg_card(self) -> QFrame:
        card = QFrame()
        card.setObjectName("settingsCard")
        self._ffmpeg_card = card

        layout = QVBoxLayout(card)
        layout.setContentsMargins(16, 14, 16, 14)
        layout.setSpacing(8)

        self._ffmpeg_picker = PathPicker(
            "留空则自动从系统 PATH 查找",
            "file",
            "FFmpeg (ffmpeg.exe);;可执行文件 (*.exe);;所有文件 (*.*)",
        )
        self._ffmpeg_picker.set_path(self._services.ffmpeg_path)
        layout.addWidget(self._ffmpeg_picker)

        row = QHBoxLayout()
        self._ffmpeg_status = ElidedLabel(self._services.ffmpeg_status_text())
        self._ffmpeg_status.setObjectName("sectionHint")
        reset_button = secondary_button("恢复自动")
        reset_button.clicked.connect(self._reset_ffmpeg)
        row.addWidget(self._ffmpeg_status, 1)
        row.addWidget(reset_button)
        layout.addLayout(row)

        self._ffmpeg_picker.pathChanged.connect(self._on_ffmpeg_changed)

        layout.addWidget(
            self._section_hint(
                "可填写 ffmpeg.exe 的完整路径，或包含 ffmpeg.exe 的目录。"
            )
        )
        return card

    def _build_exit_card(self) -> QFrame:
        card = QFrame()
        card.setObjectName("settingsCard")

        layout = QVBoxLayout(card)
        layout.setContentsMargins(16, 14, 16, 14)
        layout.setSpacing(8)

        self._confirm_exit = CheckBox("关闭程序前二次确认")
        self._confirm_exit.setChecked(self._services.confirm_exit)
        self._confirm_exit.toggled.connect(self._services.set_confirm_exit)
        layout.addWidget(self._confirm_exit)
        return card

    # ---------------- 交互 ----------------
    def _on_opacity_changed(self, value: int) -> None:
        self._opacity_value.setText(f"{value}%")
        if self._manager.control_linked:
            linked = self._manager.linked_control_opacity(value)
            self._control_slider.blockSignals(True)
            self._control_slider.setValue(linked)
            self._control_slider.blockSignals(False)
            self._control_value.setText(f"{linked}%")
        # 拖动过程中只更新数字，松开鼠标左键后由 _commit_opacity 应用一次。
        if not self._opacity_slider.isSliderDown():
            self._manager.set_content_opacity(value)

    def _commit_opacity(self) -> None:
        self._manager.set_content_opacity(self._opacity_slider.value())

    def _on_control_changed(self, value: int) -> None:
        self._control_value.setText(f"{value}%")
        if not self._control_slider.isSliderDown():
            self._manager.set_control_opacity(value)

    def _commit_control(self) -> None:
        self._manager.set_control_opacity(self._control_slider.value())

    def _on_control_link_toggled(self, checked: bool) -> None:
        self._manager.set_control_linked(checked)
        self._sync_opacity()

    def _on_blur_changed(self, value: int) -> None:
        self._blur_value.setText(f"{value} px")
        # 模糊重算较耗时：拖动时只更新数字，停顿或松开后再应用。
        self._blur_timer.start()

    def _commit_blur(self) -> None:
        self._blur_timer.stop()
        self._manager.set_blur_radius(self._blur_slider.value())

    def _sync_blur(self) -> None:
        value = self._manager.blur_radius
        self._blur_slider.blockSignals(True)
        self._blur_slider.setValue(value)
        self._blur_slider.blockSignals(False)
        self._blur_value.setText(f"{value} px")
        self._blur_slider.setEnabled(self._manager.has_background)

    def _on_ffmpeg_changed(self, path: str) -> None:
        self._services.set_ffmpeg_path(path)
        self._ffmpeg_status.set_full_text(self._services.ffmpeg_status_text())

    def _reset_ffmpeg(self) -> None:
        self._ffmpeg_picker.set_path("")
        self._services.set_ffmpeg_path("")
        self._ffmpeg_status.set_full_text(self._services.ffmpeg_status_text())

    def _open_log_directory(self) -> None:
        path = Path(self._services.log_directory)
        try:
            path.mkdir(parents=True, exist_ok=True)
        except OSError as exc:
            QMessageBox.warning(self, "无法创建日志目录", str(exc))
            return
        QDesktopServices.openUrl(QUrl.fromLocalFile(str(path)))

    def reset_scroll(self) -> None:
        self._switch_section(0)
        for scroll in self._page_scrolls:
            scroll.verticalScrollBar().setValue(0)
            scroll.horizontalScrollBar().setValue(0)

    def focus_section(self, section: str) -> None:
        index = self._section_index.get(section)
        if index is None:
            return
        self._switch_section(index)
        if section == "ffmpeg":
            QTimer.singleShot(0, self._focus_ffmpeg)

    def _focus_ffmpeg(self) -> None:
        scroll = self._page_scrolls[self._section_index["ffmpeg"]]
        scroll.ensureWidgetVisible(self._ffmpeg_card, 0, 20)
        self._ffmpeg_picker.edit.setFocus()
        self._ffmpeg_picker.edit.selectAll()

    def showEvent(self, event) -> None:
        super().showEvent(event)
        if self._positioned:
            return
        self._positioned = True
        screen = self.screen()
        if screen is None:
            return
        available = screen.availableGeometry()
        width = min(self.width(), available.width() - 40)
        height = min(self.height(), available.height() - 40)
        self.resize(max(460, width), max(440, height))
        frame = self.frameGeometry()
        frame.moveCenter(available.center())
        self.move(frame.topLeft())

    def _choose_background(self) -> None:
        path, _ = QFileDialog.getOpenFileName(
            self,
            "选择背景图片",
            "",
            "图片文件 (*.png *.jpg *.jpeg *.webp *.bmp);;所有文件 (*.*)",
        )
        if not path:
            return
        if not self._manager.set_background(path):
            QMessageBox.warning(
                self, "无法使用图片", "所选文件不是有效的图片，请重新选择。"
            )

    def _on_manager_changed(self) -> None:
        self._sync()

    def _sync(self) -> None:
        for theme in self._manager.themes:
            card = self._cards.get(theme.key)
            if card is not None:
                card.set_theme(theme)
                card.setChecked(theme.key == self._manager.theme.key)

        self._refresh_nav_icons()
        self._sync_accent()
        self._sync_platform()
        self._sync_opacity()
        self._sync_blur()
        self._refresh_background()

    def _sync_opacity(self) -> None:
        self._set_slider(self._opacity_slider, self._manager.content_opacity)
        self._set_slider(self._control_slider, self._manager.control_opacity)
        self._opacity_value.setText(f"{self._manager.content_opacity}%")
        self._control_value.setText(f"{self._manager.control_opacity}%")

        self._control_link.blockSignals(True)
        self._control_link.setChecked(self._manager.control_linked)
        self._control_link.blockSignals(False)
        self._control_slider.setEnabled(not self._manager.control_linked)

    @staticmethod
    def _set_slider(slider, value: int) -> None:
        slider.blockSignals(True)
        slider.setValue(value)
        slider.blockSignals(False)

    def _refresh_background(self) -> None:
        path = self._manager.background_path
        self._clear_button.setEnabled(bool(path))

        if not path:
            self._preview.clear()
            self._preview.setText("无背景")
            self._path_label.set_full_text("未设置背景图片")
            return

        pixmap = QPixmap(path)
        if pixmap.isNull():
            self._preview.clear()
            self._preview.setText("无法预览")
            self._path_label.set_full_text(path)
            return

        self._preview.clear()
        self._preview.setPixmap(
            pixmap.scaled(
                self._preview.size(),
                Qt.AspectRatioMode.KeepAspectRatio,
                Qt.TransformationMode.SmoothTransformation,
            )
        )
        self._path_label.set_full_text(path)

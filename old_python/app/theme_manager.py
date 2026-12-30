"""主题与背景设置的读写中枢。"""

from __future__ import annotations

import os

from PySide6.QtCore import QObject, QSettings, Signal
from PySide6.QtGui import QColor, QImage
from PySide6.QtWidgets import QApplication

from .theme import (
    DEFAULT_THEME,
    THEMES,
    THEME_BY_KEY,
    Theme,
    build_palette,
    build_stylesheet,
)
from .platform import high_contrast_enabled, system_prefers_dark
from .tokens import derive_theme


class ThemeManager(QObject):
    """统一管理主题、背景图与内容面板透明度，并通过 QSettings 持久化。"""

    changed = Signal()
    opacityChanged = Signal()
    blurChanged = Signal()
    DEFAULT_CONTENT_OPACITY = 80
    DEFAULT_CONTROL_OPACITY = 90
    CONTROL_OPACITY_STEP = 10
    MIN_OPACITY = 50
    DEFAULT_BLUR_RADIUS = 24
    MIN_BLUR_RADIUS = 0
    MAX_BLUR_RADIUS = 60

    def __init__(self, app: QApplication, parent: QObject | None = None) -> None:
        super().__init__(parent)
        self._app = app
        self._settings = QSettings()

        self._mica_active = False
        self._follow_system = self._read_bool(
            self._settings, "appearance/follow_system", False
        )
        self._platform_effects = self._read_bool(
            self._settings, "appearance/platform_effects", True
        )
        self._accent = self._load_accent()
        saved_key = self._settings.value("appearance/theme", DEFAULT_THEME.key)
        if self._follow_system:
            dark = system_prefers_dark()
            if dark is not None:
                saved_key = "night" if dark else "day"
        self._theme = self._resolve_theme(str(saved_key))

        saved_bg = str(self._settings.value("appearance/background", "") or "")
        self._background = saved_bg if self._is_valid_image(saved_bg) else ""

        try:
            blur = int(
                self._settings.value(
                    "appearance/blur_radius", self.DEFAULT_BLUR_RADIUS
                )
            )
        except (TypeError, ValueError):
            blur = self.DEFAULT_BLUR_RADIUS
        self._blur_radius = max(
            self.MIN_BLUR_RADIUS, min(self.MAX_BLUR_RADIUS, blur)
        )

        try:
            opacity = int(
                self._settings.value(
                    "appearance/content_opacity", self.DEFAULT_CONTENT_OPACITY
                )
            )
        except (TypeError, ValueError):
            opacity = self.DEFAULT_CONTENT_OPACITY
        self._content_opacity = max(self.MIN_OPACITY, min(100, opacity))

        try:
            control = int(
                self._settings.value(
                    "appearance/control_opacity", self.DEFAULT_CONTROL_OPACITY
                )
            )
        except (TypeError, ValueError):
            control = self.DEFAULT_CONTROL_OPACITY
        self._control_opacity = max(self.MIN_OPACITY, min(100, control))

        saved_link = self._settings.value("appearance/control_linked", True)
        if isinstance(saved_link, str):
            self._control_linked = saved_link.strip().lower() in (
                "1",
                "true",
                "yes",
                "on",
            )
        else:
            self._control_linked = bool(saved_link)
        if self._control_linked:
            self._control_opacity = self.linked_control_opacity()

        self.apply()

    # ---------------- 主题派生 ----------------
    @staticmethod
    def _read_bool(settings: QSettings, key: str, default: bool) -> bool:
        value = settings.value(key, default)
        if isinstance(value, str):
            return value.strip().lower() in ("1", "true", "yes", "on")
        return bool(value)

    def _load_accent(self) -> str:
        value = str(self._settings.value("appearance/accent", "") or "").strip()
        return value if value and QColor(value).isValid() else ""

    def _resolve_theme(self, key: str) -> Theme:
        base = THEME_BY_KEY.get(str(key), DEFAULT_THEME)
        return derive_theme(base.key, self._accent) if self._accent else base

    # ---------------- 只读属性 ----------------
    @property
    def theme(self) -> Theme:
        return self._theme

    @property
    def accent(self) -> str:
        return self._accent

    @property
    def themes(self) -> tuple[Theme, ...]:
        """供设置窗口预览：自定义强调色时展示派生后的三套主题。"""
        if self._accent:
            return tuple(derive_theme(theme.key, self._accent) for theme in THEMES)
        return THEMES

    @property
    def background_path(self) -> str:
        return self._background

    @property
    def has_background(self) -> bool:
        return bool(self._background)

    @property
    def blur_radius(self) -> int:
        return self._blur_radius

    @property
    def content_opacity(self) -> int:
        return self._content_opacity

    @property
    def control_opacity(self) -> int:
        return self._control_opacity

    @property
    def control_linked(self) -> bool:
        return self._control_linked

    def linked_control_opacity(self, content_opacity: int | None = None) -> int:
        """联动时的控件透明度：面板透明度 + 10，最高 100。"""
        base = self._content_opacity if content_opacity is None else content_opacity
        return max(
            self.MIN_OPACITY,
            min(100, int(base) + self.CONTROL_OPACITY_STEP),
        )

    # ---------------- 系统融合 ----------------
    @property
    def follow_system(self) -> bool:
        return self._follow_system

    @property
    def platform_effects(self) -> bool:
        return self._platform_effects

    @property
    def mica_active(self) -> bool:
        return self._mica_active

    def set_mica_active(self, active: bool) -> None:
        self._mica_active = bool(active)

    def set_follow_system(self, enabled: bool) -> None:
        value = bool(enabled)
        if value == self._follow_system:
            return
        self._follow_system = value
        self._settings.setValue("appearance/follow_system", value)
        if value:
            self.apply_system_theme()

    def set_platform_effects(self, enabled: bool) -> None:
        """结构性开关：无边框窗口与 Mica 在下次启动时生效。"""
        value = bool(enabled)
        if value == self._platform_effects:
            return
        self._platform_effects = value
        self._settings.setValue("appearance/platform_effects", value)

    def apply_system_theme(self) -> bool:
        """按系统深浅色刷新主题；无变化或不可判断时返回 False。"""
        if not self._follow_system:
            return False
        dark = system_prefers_dark()
        if dark is None:
            return False
        key = "night" if dark else "day"
        if key == self._theme.key:
            return False
        self._theme = self._resolve_theme(key)
        self.apply()
        return True

    # ---------------- 应用与修改 ----------------
    def apply(self) -> None:
        self._app.setPalette(build_palette(self._theme))
        self._app.setStyleSheet(self._stylesheet())
        self.changed.emit()

    def _stylesheet(self) -> str:
        # 高对比度模式下强制不透明，避免半透明面板削弱系统高对比色。
        if high_contrast_enabled():
            return build_stylesheet(self._theme, False, 100, 100)
        return build_stylesheet(
            self._theme,
            self.has_background,
            self._content_opacity,
            self._control_opacity,
        )

    def set_theme(self, key: str) -> None:
        theme = THEME_BY_KEY.get(key)
        if theme is None:
            return
        # 手动选主题即退出「跟随系统」，避免被下一次轮询覆盖。
        if self._follow_system:
            self._follow_system = False
            self._settings.setValue("appearance/follow_system", False)
        if theme.key == self._theme.key:
            return
        self._theme = self._resolve_theme(theme.key)
        self._settings.setValue("appearance/theme", theme.key)
        self.apply()

    def set_accent(self, color: str) -> None:
        """设置自定义强调色；传空字符串恢复主题默认色。"""
        value = (color or "").strip()
        if value and not QColor(value).isValid():
            return
        if value == self._accent:
            return
        self._accent = value
        self._settings.setValue("appearance/accent", value)
        self._theme = self._resolve_theme(self._theme.key)
        self.apply()

    def set_background(self, path: str) -> bool:
        if not self._is_valid_image(path):
            return False
        self._background = path
        self._settings.setValue("appearance/background", path)
        self.apply()
        return True

    def clear_background(self) -> None:
        if not self._background:
            return
        self._background = ""
        self._settings.setValue("appearance/background", "")
        self.apply()

    def set_blur_radius(self, value: int) -> None:
        value = max(
            self.MIN_BLUR_RADIUS, min(self.MAX_BLUR_RADIUS, int(value))
        )
        if value == self._blur_radius:
            return
        self._blur_radius = value
        self._settings.setValue("appearance/blur_radius", value)
        self.blurChanged.emit()

    def set_content_opacity(self, value: int) -> None:
        value = max(self.MIN_OPACITY, min(100, int(value)))
        if value == self._content_opacity:
            return
        self._content_opacity = value
        self._settings.setValue("appearance/content_opacity", value)
        if self._control_linked:
            self._control_opacity = self.linked_control_opacity()

        # 只在有背景图时更新样式；调用方保证拖动结束才提交。
        self._apply_opacity_stylesheet()

    def set_control_opacity(self, value: int) -> None:
        value = max(self.MIN_OPACITY, min(100, int(value)))
        if self._control_linked or value == self._control_opacity:
            return
        self._control_opacity = value
        self._settings.setValue("appearance/control_opacity", value)
        self._apply_opacity_stylesheet()

    def set_control_linked(self, linked: bool) -> None:
        linked = bool(linked)
        if linked == self._control_linked:
            return
        self._control_linked = linked
        self._settings.setValue("appearance/control_linked", linked)
        if linked:
            self._control_opacity = self.linked_control_opacity()
        else:
            # 取消联动后沿用当前值，并允许单独调节。
            self._settings.setValue(
                "appearance/control_opacity", self._control_opacity
            )
        self._apply_opacity_stylesheet()

    def _apply_opacity_stylesheet(self) -> None:
        if self.has_background:
            self._app.setStyleSheet(self._stylesheet())
        self.opacityChanged.emit()

    @staticmethod
    def _is_valid_image(path: str) -> bool:
        if not path or not os.path.isfile(path):
            return False
        return not QImage(path).isNull()

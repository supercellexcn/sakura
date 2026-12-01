"""可折叠侧边栏：图标列表导航 + 最近使用 + 命令搜索入口。"""

from __future__ import annotations

from PySide6.QtCore import (
    QEasingCurve,
    QSize,
    Qt,
    QVariantAnimation,
    Signal,
)
from PySide6.QtGui import QMouseEvent
from PySide6.QtWidgets import (
    QButtonGroup,
    QFrame,
    QHBoxLayout,
    QLabel,
    QPushButton,
    QScrollArea,
    QSizePolicy,
    QToolButton,
    QVBoxLayout,
    QWidget,
)

from .icons import make_icon, make_pixmap, sakura_logo_pixmap
from .pages import CATEGORIES, CategorySpec
from .theme import THEMES
from .theme_manager import ThemeManager
from .widgets import SegmentedControl, install_rounded_scrollbars

EXPANDED_WIDTH = 232
COLLAPSED_WIDTH = 64


class NavItem(QPushButton):
    """带线性图标的导航项；折叠时只保留图标。"""

    def __init__(
        self,
        text: str,
        icon_name: str,
        key: str = "",
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(text, parent)
        self.setObjectName("navItem")
        self.setCheckable(True)
        self.setCursor(Qt.CursorShape.PointingHandCursor)
        self.setMinimumHeight(34)
        self.setIconSize(QSize(16, 16))
        self._text = text
        self._icon_name = icon_name
        self._compact = False
        self.page_key = key

    def set_content(self, text: str, icon_name: str) -> None:
        self._text = text
        self._icon_name = icon_name
        if not self._compact:
            self.setText(text)
        self.setToolTip(text if self._compact else "")

    def apply_theme(self, theme, active: bool = False) -> None:
        color = theme.accent_text if active else theme.icon_muted
        self.setIcon(make_icon(self._icon_name, color, 16))

    def set_compact(self, compact: bool) -> None:
        if compact == self._compact:
            return
        self._compact = compact
        self.setText("" if compact else self._text)
        self.setToolTip(self._text if compact else "")
        self.setProperty("compact", "true" if compact else "false")
        self.style().unpolish(self)
        self.style().polish(self)


class SearchEntry(QFrame):
    """点击后打开命令面板的搜索入口。"""

    clicked = Signal()

    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setObjectName("navSearch")
        self.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)
        self.setAttribute(Qt.WidgetAttribute.WA_Hover, True)
        self.setCursor(Qt.CursorShape.PointingHandCursor)
        self.setFixedHeight(34)

        layout = QHBoxLayout(self)
        layout.setContentsMargins(10, 0, 10, 0)
        layout.setSpacing(8)
        self._icon = QLabel()
        self._icon.setFixedSize(16, 16)
        self._text = QLabel("搜索功能")
        self._text.setObjectName("navSearchText")
        self._hint = QLabel("Ctrl K")
        self._hint.setObjectName("navSearchHint")
        layout.addWidget(self._icon)
        layout.addWidget(self._text, 1)
        layout.addWidget(self._hint)

    def apply_theme(self, theme) -> None:
        self._icon.setPixmap(make_pixmap("search", theme.text_muted, 16))

    def set_compact(self, compact: bool) -> None:
        self._text.setVisible(not compact)
        self._hint.setVisible(not compact)
        self.setToolTip("搜索功能 (Ctrl K)" if compact else "")

    def mouseReleaseEvent(self, event: QMouseEvent) -> None:
        if (
            event.button() == Qt.MouseButton.LeftButton
            and self.rect().contains(event.position().toPoint())
        ):
            self.clicked.emit()
        super().mouseReleaseEvent(event)


class CategoryHeader(QWidget):
    """大类标题。展开时点击可折叠该分组，收起时点击展开侧栏。"""

    clicked = Signal(str)

    def __init__(
        self,
        category: CategorySpec,
        theme_manager: ThemeManager,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self.setObjectName("categoryHeader")
        self.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)
        self.setAttribute(Qt.WidgetAttribute.WA_Hover, True)
        self.setCursor(Qt.CursorShape.PointingHandCursor)
        self.setFixedHeight(32)

        self._category = category
        self._theme_manager = theme_manager
        self._compact = False
        self._expanded = True

        layout = QHBoxLayout(self)
        layout.setContentsMargins(8, 0, 8, 0)
        layout.setSpacing(10)
        self._icon = QLabel()
        self._icon.setFixedSize(18, 18)
        self._title = QLabel(category.title)
        self._title.setObjectName("categoryTitle")
        self._chevron = QLabel()
        self._chevron.setFixedSize(12, 12)
        layout.addWidget(self._icon)
        layout.addWidget(self._title)
        layout.addStretch(1)
        layout.addWidget(self._chevron)

        self.apply_theme(False)

    def apply_theme(self, active: bool) -> None:
        theme = self._theme_manager.theme
        color = theme.accent if active else theme.icon_muted
        self._icon.setPixmap(make_pixmap(self._category.icon, color, 18))
        self._refresh_chevron()

    def set_expanded(self, expanded: bool) -> None:
        self._expanded = expanded
        self._refresh_chevron()

    def _refresh_chevron(self) -> None:
        if self._compact:
            self._chevron.clear()
            return
        name = "chevron_down" if self._expanded else "chevron_right"
        color = self._theme_manager.theme.icon_muted
        self._chevron.setPixmap(make_pixmap(name, color, 12))

    def set_compact(self, compact: bool) -> None:
        if compact == self._compact:
            return
        self._compact = compact
        self._title.setVisible(not compact)
        self.setFixedHeight(40 if compact else 32)
        if compact:
            self._layout_margins(10)
            self.setToolTip(self._category.title)
            self._chevron.clear()
        else:
            self._layout_margins(8)
            self.setToolTip("")
            self._refresh_chevron()

    def _layout_margins(self, value: int) -> None:
        layout = self.layout()
        if layout is not None:
            layout.setContentsMargins(value, 0, value, 0)

    def mouseReleaseEvent(self, event: QMouseEvent) -> None:
        if (
            event.button() == Qt.MouseButton.LeftButton
            and self.rect().contains(event.position().toPoint())
        ):
            self.clicked.emit(self._category.key)
        super().mouseReleaseEvent(event)


class Sidebar(QWidget):
    """左侧导航栏：图标列表 + 分组折叠 + 最近使用 + 主题快捷切换。"""

    pageSelected = Signal(str)
    settingsRequested = Signal()
    collapsedChanged = Signal(bool)
    searchRequested = Signal()

    def __init__(
        self,
        theme_manager: ThemeManager,
        categories: tuple[CategorySpec, ...] = CATEGORIES,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self.setObjectName("sidebar")
        self.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)
        self.setFixedWidth(EXPANDED_WIDTH)
        self.setSizePolicy(QSizePolicy.Policy.Fixed, QSizePolicy.Policy.Expanding)

        self._theme_manager = theme_manager
        self._categories = categories
        self._collapsed = False
        self._active_page: str | None = None
        self._specs = {
            page.key: page for category in categories for page in category.pages
        }
        self._collapsed_groups: set[str] = set()

        self._headers: dict[str, CategoryHeader] = {}
        self._group_widgets: dict[str, QWidget] = {}
        self._items: list[NavItem] = []
        self._toggles: list[QToolButton] = []

        self._group = QButtonGroup(self)
        self._group.setExclusive(True)

        self._animation = QVariantAnimation(self)
        self._animation.setDuration(180)
        self._animation.setEasingCurve(QEasingCurve.Type.OutCubic)
        self._animation.valueChanged.connect(self._apply_animation_width)

        self._build()
        self._refresh_icons()

        theme_manager.changed.connect(self._refresh_icons)

    # ---------------- 构建 ----------------
    def _build(self) -> None:
        root = QVBoxLayout(self)
        root.setContentsMargins(12, 14, 12, 12)
        root.setSpacing(8)

        self._expanded_head = self._build_expanded_head()
        self._collapsed_head = self._build_collapsed_head()
        self._collapsed_head.setVisible(False)
        root.addWidget(self._expanded_head)
        root.addWidget(self._collapsed_head)

        self._search = SearchEntry()
        self._search.clicked.connect(self.searchRequested.emit)
        root.addWidget(self._search)

        self._scroll = QScrollArea()
        self._scroll.setObjectName("sidebarScroll")
        self._scroll.setWidgetResizable(True)
        self._scroll.setFrameShape(QFrame.Shape.NoFrame)
        self._scroll.setHorizontalScrollBarPolicy(Qt.ScrollBarPolicy.ScrollBarAlwaysOff)
        self._scroll.setSizePolicy(
            QSizePolicy.Policy.Ignored, QSizePolicy.Policy.Expanding
        )
        self._scroll.viewport().setAutoFillBackground(False)

        nav = QWidget()
        nav.setObjectName("sidebarNav")
        nav_layout = QVBoxLayout(nav)
        nav_layout.setContentsMargins(0, 4, 0, 0)
        nav_layout.setSpacing(2)

        for index, category in enumerate(self._categories):
            header = CategoryHeader(category, self._theme_manager)
            header.clicked.connect(self._on_category_clicked)
            nav_layout.addWidget(header)
            self._headers[category.key] = header

            group = QWidget()
            group_layout = QVBoxLayout(group)
            group_layout.setContentsMargins(0, 0, 0, 4)
            group_layout.setSpacing(2)
            for page in category.pages:
                item = NavItem(page.title, page.icon or "file", page.key)
                item.clicked.connect(
                    lambda _checked=False, key=page.key: self._on_item_clicked(key)
                )
                self._group.addButton(item)
                group_layout.addWidget(item)
                self._items.append(item)
            nav_layout.addWidget(group)
            self._group_widgets[category.key] = group

            if index < len(self._categories) - 1:
                nav_layout.addSpacing(4)
                divider = QFrame()
                divider.setObjectName("sidebarDivider")
                divider.setFixedHeight(1)
                nav_layout.addWidget(divider)
                nav_layout.addSpacing(6)

        nav_layout.addStretch(1)
        self._scroll.setWidget(nav)
        root.addWidget(self._scroll, 1)

        self._theme_switch = SegmentedControl([theme.name for theme in THEMES])
        self._theme_switch.currentChanged.connect(self._on_theme_selected)
        root.addWidget(self._theme_switch)

        self._settings_item = NavItem("设置", "gear")
        self._settings_item.setCheckable(False)
        self._settings_item.clicked.connect(self.settingsRequested.emit)
        root.addWidget(self._settings_item)
        self._items.append(self._settings_item)
        install_rounded_scrollbars(self)

    def _build_expanded_head(self) -> QWidget:
        widget = QWidget()
        layout = QHBoxLayout(widget)
        layout.setContentsMargins(2, 0, 0, 4)
        layout.setSpacing(10)

        logo = QLabel()
        logo.setFixedSize(30, 30)
        logo.setPixmap(sakura_logo_pixmap(30, 2))
        title = QLabel("sakura")
        title.setObjectName("appTitle")

        layout.addWidget(logo)
        layout.addWidget(title)
        layout.addStretch(1)
        layout.addWidget(self._make_toggle())
        return widget

    def _build_collapsed_head(self) -> QWidget:
        widget = QWidget()
        layout = QHBoxLayout(widget)
        layout.setContentsMargins(0, 0, 0, 4)
        layout.setSpacing(0)
        layout.addStretch(1)
        layout.addWidget(self._make_toggle())
        layout.addStretch(1)
        return widget

    def _make_toggle(self) -> QToolButton:
        button = QToolButton()
        button.setObjectName("iconButton")
        button.setIconSize(QSize(18, 18))
        button.setFixedSize(32, 32)
        button.setCursor(Qt.CursorShape.PointingHandCursor)
        button.setToolTip("收起侧边栏 (Ctrl+B)")
        button.clicked.connect(self.toggle_collapsed)
        self._toggles.append(button)
        return button

    # ---------------- 图标与主题 ----------------
    def _refresh_icons(self) -> None:
        theme = self._theme_manager.theme
        active_spec = self._specs.get(self._active_page or "")
        active_category = ""
        for category in self._categories:
            if active_spec in category.pages:
                active_category = category.key
                break

        for key, header in self._headers.items():
            header.apply_theme(key == active_category)
        for item in self._items:
            item.apply_theme(theme, item.isChecked())
        self._search.apply_theme(theme)

        menu_icon = make_icon("menu", theme.text_muted, 18)
        for button in self._toggles:
            button.setIcon(menu_icon)

        keys = [theme.key for theme in THEMES]
        if self._theme_manager.theme.key in keys:
            self._theme_switch.set_current(keys.index(self._theme_manager.theme.key))

    def _on_theme_selected(self, index: int) -> None:
        if 0 <= index < len(THEMES):
            self._theme_manager.set_theme(THEMES[index].key)

    # ---------------- 导航 ----------------
    def _on_item_clicked(self, key: str) -> None:
        if not key:
            return
        self._active_page = key
        self._refresh_icons()
        self.pageSelected.emit(key)

    def _on_category_clicked(self, category_key: str) -> None:
        if self._collapsed:
            self.set_collapsed(False)
            return
        if category_key in self._collapsed_groups:
            self._collapsed_groups.discard(category_key)
        else:
            self._collapsed_groups.add(category_key)
        self._apply_group_visibility()

    def _apply_group_visibility(self) -> None:
        for key, group in self._group_widgets.items():
            visible = not self._collapsed and key not in self._collapsed_groups
            group.setVisible(visible)
            self._headers[key].set_expanded(visible)

    def set_active_page(self, key: str) -> None:
        """由主窗口同步选中状态，不会再次发出 pageSelected。"""
        self._active_page = key
        for item in self._items:
            if item is self._settings_item:
                continue
            if item.page_key == key and not item.isChecked():
                item.setChecked(True)
        self._refresh_icons()

    def clear_active_page(self) -> None:
        self._active_page = None
        self._group.setExclusive(False)
        for item in self._items:
            item.setChecked(False)
        self._group.setExclusive(True)
        self._refresh_icons()

    # ---------------- 折叠 ----------------
    def toggle_collapsed(self) -> None:
        self.set_collapsed(not self._collapsed)

    @property
    def is_collapsed(self) -> bool:
        return self._collapsed

    def set_collapsed(self, collapsed: bool) -> None:
        if collapsed == self._collapsed:
            return
        self._collapsed = collapsed

        self._expanded_head.setVisible(not collapsed)
        self._collapsed_head.setVisible(collapsed)
        self._search.set_compact(collapsed)
        for item in self._items:
            item.set_compact(collapsed)
        for header in self._headers.values():
            header.set_compact(collapsed)
        self._apply_group_visibility()
        self._theme_switch.setVisible(not collapsed)

        tooltip = "展开侧边栏 (Ctrl+B)" if collapsed else "收起侧边栏 (Ctrl+B)"
        for button in self._toggles:
            button.setToolTip(tooltip)

        target = COLLAPSED_WIDTH if collapsed else EXPANDED_WIDTH
        self._animation.stop()
        self._animation.setStartValue(self.width())
        self._animation.setEndValue(target)
        self._animation.start()

        self.collapsedChanged.emit(collapsed)

    def _apply_animation_width(self, value: int) -> None:
        self.setFixedWidth(int(value))

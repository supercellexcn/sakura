"""主窗口：可折叠侧边栏 + 浏览器式标签工作区。"""

from __future__ import annotations

from .message_box import QMessageBox

from PySide6.QtCore import QSize, Qt, QTimer
from PySide6.QtGui import (
    QCloseEvent,
    QGuiApplication,
    QKeySequence,
    QMouseEvent,
    QShortcut,
    QShowEvent,
)
from PySide6.QtWidgets import (
    QHBoxLayout,
    QMainWindow,
    QSizeGrip,
    QStackedWidget,
    QTabBar,
    QToolButton,
    QVBoxLayout,
    QWidget,
)

from .background import AppRoot
from .command_palette import CommandPalette
from .icons import app_icon, make_icon
from .pages import CATEGORIES, PageSpec
from .platform import (
    enable_mica,
    enable_rounded_corners,
    set_immersive_dark,
)
from .services import AppServices
from .settings_dialog import SettingsDialog
from .sidebar import Sidebar
from .theme_manager import ThemeManager
from .title_bar import TitleBar
from .widgets import install_rounded_scrollbars


class _EdgeResizer(QWidget):
    """无边框窗口的边缘缩放手柄（左 / 右 / 下）。"""

    def __init__(self, edge: str, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self._edge = edge
        self._origin = None
        self._start_geometry = None
        cursors = {
            "left": Qt.CursorShape.SizeHorCursor,
            "right": Qt.CursorShape.SizeHorCursor,
            "bottom": Qt.CursorShape.SizeVerCursor,
        }
        self.setCursor(cursors.get(edge, Qt.CursorShape.ArrowCursor))

    def mousePressEvent(self, event: QMouseEvent) -> None:
        window = self.window()
        if event.button() == Qt.MouseButton.LeftButton and window is not None:
            self._origin = event.globalPosition().toPoint()
            self._start_geometry = window.geometry()
            event.accept()
            return
        super().mousePressEvent(event)

    def mouseMoveEvent(self, event: QMouseEvent) -> None:
        window = self.window()
        if (
            self._origin is None
            or self._start_geometry is None
            or window is None
            or not (event.buttons() & Qt.MouseButton.LeftButton)
        ):
            super().mouseMoveEvent(event)
            return
        delta = event.globalPosition().toPoint() - self._origin
        rect = self._start_geometry
        minimum = window.minimumSize()
        x, y = rect.x(), rect.y()
        width, height = rect.width(), rect.height()
        if self._edge == "left":
            width = max(minimum.width(), width - delta.x())
            x = rect.right() - width + 1
        elif self._edge == "right":
            width = max(minimum.width(), width + delta.x())
        elif self._edge == "bottom":
            height = max(minimum.height(), height + delta.y())
        window.setGeometry(x, y, width, height)
        event.accept()

    def mouseReleaseEvent(self, event: QMouseEvent) -> None:
        self._origin = None
        self._start_geometry = None
        super().mouseReleaseEvent(event)


class AppShell(QWidget):
    """承载自绘标题栏与原有根容器；提供三边缩放与右下角手柄。"""

    EDGE = 5

    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setObjectName("appShell")
        self._layout = QVBoxLayout(self)
        self._layout.setContentsMargins(0, 0, 0, 0)
        self._layout.setSpacing(0)
        self._edges = [
            _EdgeResizer(name, self) for name in ("left", "right", "bottom")
        ]
        self._grip = QSizeGrip(self)
        self._grip.setObjectName("windowGrip")
        self._grip.setFixedSize(18, 18)

    def add_widget(self, widget: QWidget, stretch: int = 0) -> None:
        self._layout.addWidget(widget, stretch)

    def resizeEvent(self, event) -> None:
        super().resizeEvent(event)
        edge = self.EDGE
        for handle in self._edges:
            if handle._edge == "left":
                handle.setGeometry(0, 0, edge, self.height())
            elif handle._edge == "right":
                handle.setGeometry(self.width() - edge, 0, edge, self.height())
            else:
                handle.setGeometry(
                    0, self.height() - edge, self.width(), edge
                )
            handle.raise_()
        self._grip.setGeometry(self.width() - 18, self.height() - 18, 18, 18)
        self._grip.raise_()


class MainWindow(QMainWindow):
    def __init__(
        self,
        theme_manager: ThemeManager,
        services: AppServices,
    ) -> None:
        super().__init__()
        self.theme_manager = theme_manager
        self.services = services
        self.setWindowTitle("sakura")
        self.setWindowIcon(app_icon())
        self._platform_effects = theme_manager.platform_effects
        self._mica = False
        self._title_bar: TitleBar | None = None
        self._theme_signature = (theme_manager.theme.key, theme_manager.accent)
        if self._platform_effects:
            self.setWindowFlag(Qt.WindowType.FramelessWindowHint, True)
        self.resize(1220, 780)
        self.setMinimumSize(960, 620)

        self._centered = False
        self._settings_dialog: SettingsDialog | None = None
        self._palette: CommandPalette | None = None

        self._specs: dict[str, PageSpec] = {
            page.key: page for category in CATEGORIES for page in category.pages
        }
        self._pages: dict[str, QWidget] = {}

        root = AppRoot(theme_manager)
        root_layout = QHBoxLayout(root)
        root_layout.setContentsMargins(0, 0, 0, 0)
        root_layout.setSpacing(0)

        self.sidebar = Sidebar(theme_manager)
        root_layout.addWidget(self.sidebar)

        content = QWidget()
        content.setObjectName("contentArea")
        content_layout = QVBoxLayout(content)
        content_layout.setContentsMargins(0, 0, 0, 0)
        content_layout.setSpacing(0)
        self._tab_row = self._build_tab_row()
        content_layout.addWidget(self._tab_row)

        self.stack = QStackedWidget()
        self._empty_page = self._build_empty_page()
        self.stack.addWidget(self._empty_page)
        content_layout.addWidget(self.stack, 1)
        root_layout.addWidget(content, 1)

        if self._platform_effects:
            shell = AppShell()
            self._title_bar = TitleBar(theme_manager)
            shell.add_widget(self._title_bar)
            shell.add_widget(root, 1)
            self.setCentralWidget(shell)
            self._title_bar.searchRequested.connect(self.open_palette)
            self._title_bar.minimizeRequested.connect(self.showMinimized)
            self._title_bar.maximizeRequested.connect(self._toggle_maximized)
            self._title_bar.closeRequested.connect(self.close)
            self._apply_platform_backdrop()
        else:
            self.setCentralWidget(root)

        self.sidebar.pageSelected.connect(self.show_page)
        self.sidebar.settingsRequested.connect(self.open_settings)
        self.sidebar.searchRequested.connect(self.open_palette)
        self.services.openSettingsRequested.connect(self.open_settings)
        self._tabs.currentChanged.connect(self._on_tab_changed)
        self.theme_manager.changed.connect(self._refresh_tab_icons)
        self.theme_manager.changed.connect(self._on_theme_changed)

        self._system_watch = QTimer(self)
        self._system_watch.setInterval(4000)
        self._system_watch.timeout.connect(self._poll_system_theme)
        self._system_watch.start()

        self._toggle_shortcut = QShortcut(QKeySequence("Ctrl+B"), self)
        self._toggle_shortcut.activated.connect(self.sidebar.toggle_collapsed)
        self._settings_shortcut = QShortcut(QKeySequence("Ctrl+,"), self)
        self._settings_shortcut.activated.connect(self.open_settings)
        self._palette_shortcut = QShortcut(QKeySequence("Ctrl+K"), self)
        self._palette_shortcut.activated.connect(self.open_palette)

        self.show_page(CATEGORIES[0].pages[0].key)
        install_rounded_scrollbars(self)

    # ---------------- 平台融合 ----------------
    def _apply_platform_backdrop(self) -> None:
        """请求 DWM 圆角与 Mica 属性；窗口保持不透明，避免半透明合成残影。"""
        if QGuiApplication.platformName() in ("offscreen", "minimal"):
            return
        try:
            hwnd = int(self.winId())
            self._mica = enable_mica(hwnd)
            enable_rounded_corners(hwnd)
        except Exception:
            self._mica = False
        self.theme_manager.set_mica_active(self._mica)

    def _apply_immersive_dark(self) -> None:
        if not self._platform_effects:
            return
        try:
            set_immersive_dark(
                int(self.winId()),
                self.theme_manager.theme.mode == "dark",
            )
        except Exception:
            pass

    def _on_theme_changed(self) -> None:
        signature = (self.theme_manager.theme.key, self.theme_manager.accent)
        if signature != self._theme_signature:
            self._theme_signature = signature
            self._play_theme_transition()
        self._apply_immersive_dark()

    def _play_theme_transition(self) -> None:
        """窗口级透明度动画会与半透明面板叠加产生重影，改为即时切换。"""
        return

    def _poll_system_theme(self) -> None:
        if (
            self.theme_manager.follow_system
            and self.theme_manager.apply_system_theme()
        ):
            self._play_theme_transition()

    def _toggle_maximized(self) -> None:
        if self.isMaximized():
            self.showNormal()
        else:
            self.showMaximized()
        if self._title_bar is not None:
            self._title_bar.set_maximized(self.isMaximized())

    # ---------------- 界面构建 ----------------
    def _build_tab_row(self) -> QWidget:
        row = QWidget()
        row.setObjectName("tabBarRow")
        row.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)

        layout = QHBoxLayout(row)
        layout.setContentsMargins(16, 6, 16, 0)
        layout.setSpacing(0)

        self._tabs = QTabBar()
        self._tabs.setObjectName("workspaceTabs")
        self._tabs.setDocumentMode(True)
        self._tabs.setTabsClosable(False)
        self._tabs.setMovable(True)
        self._tabs.setExpanding(False)
        self._tabs.setUsesScrollButtons(True)
        self._tabs.setElideMode(Qt.TextElideMode.ElideNone)
        self._tabs.setDrawBase(False)

        layout.addWidget(self._tabs, 1)
        return row

    def _build_empty_page(self) -> QWidget:
        """没有打开任何功能时使用的空白页，只透出背景。"""
        page = QWidget()
        page.setObjectName("emptyWorkspace")
        return page

    # ---------------- 标签页 ----------------
    def _find_tab(self, key: str) -> int:
        for index in range(self._tabs.count()):
            if self._tabs.tabData(index) == key:
                return index
        return -1

    def _create_page(self, key: str) -> QWidget:
        page = self._pages.get(key)
        if page is None:
            page = self._specs[key].factory(self.services)
            if hasattr(page, "apply_spec"):
                page.apply_spec(self._specs[key])
            # 页面的结果表格由子类在基类构造之后创建，此处补装圆角滚动条。
            install_rounded_scrollbars(page)
            self._pages[key] = page
            self.stack.addWidget(page)
        return page

    def _activate_page(self, key: str) -> None:
        spec = self._specs.get(key)
        if spec is None:
            return

        page = self._create_page(key)
        if self.stack.currentWidget() is not page:
            self.stack.setCurrentWidget(page)
        # 半透明背景图下切换页面时强制整链重绘，避免旧帧残留。
        self.stack.update()
        page.update()
        self.update()

        self._tab_row.setVisible(True)
        self.setWindowTitle(f"sakura · {spec.title}")
        if self._title_bar is not None:
            self._title_bar.set_page(spec.title)
        self.sidebar.set_active_page(key)

    def show_page(self, key: str) -> None:
        """打开功能：没有标签页就新建，已打开则激活。"""
        spec = self._specs.get(key)
        if spec is None:
            return

        index = self._find_tab(key)
        if index < 0:
            self._tabs.blockSignals(True)
            index = self._tabs.addTab(spec.title)
            self._tabs.setTabData(index, key)
            self._tabs.setTabToolTip(index, spec.subtitle)
            self._install_tab_close(index, key)
            self._tabs.setCurrentIndex(index)
            self._tabs.blockSignals(False)
        elif self._tabs.currentIndex() != index:
            self._tabs.setCurrentIndex(index)

        self._activate_page(key)

    def _install_tab_close(self, index: int, key: str) -> None:
        button = QToolButton(self._tabs)
        button.setObjectName("tabClose")
        button.setFixedSize(16, 16)
        button.setIconSize(QSize(10, 10))
        button.setIcon(make_icon("close", self.theme_manager.theme.text_muted, 10))
        button.setCursor(Qt.CursorShape.PointingHandCursor)
        button.setToolTip("关闭标签")
        button.clicked.connect(
            lambda _checked=False, page_key=key: self._close_tab_by_key(page_key)
        )
        self._tabs.setTabButton(index, QTabBar.ButtonPosition.RightSide, button)

    def _refresh_tab_icons(self) -> None:
        icon = make_icon("close", self.theme_manager.theme.text_muted, 10)
        for index in range(self._tabs.count()):
            button = self._tabs.tabButton(index, QTabBar.ButtonPosition.RightSide)
            if button is not None:
                button.setIcon(icon)

    def _close_tab_by_key(self, key: str) -> None:
        index = self._find_tab(key)
        if index >= 0:
            self._close_tab(index)

    def _on_tab_changed(self, index: int) -> None:
        if index < 0:
            self._show_empty()
            return
        key = self._tabs.tabData(index)
        if key:
            self._activate_page(str(key))

    def _close_tab(self, index: int) -> None:
        if index < 0:
            return

        key = str(self._tabs.tabData(index) or "")
        page = self._pages.get(key)
        if page is not None and page.is_busy():
            spec = self._specs.get(key)
            title = spec.title if spec is not None else key
            QMessageBox.information(
                self,
                "无法关闭",
                f"「{title}」正在运行功能，无法关闭。",
            )
            return

        self._tabs.removeTab(index)

        if self._tabs.count() == 0:
            self._show_empty()
            return

        current = self._tabs.currentIndex()
        key = self._tabs.tabData(current)
        if key:
            self._activate_page(str(key))
        else:
            self._show_empty()

    def _show_empty(self) -> None:
        self._tab_row.setVisible(False)
        self.stack.setCurrentWidget(self._empty_page)
        self.setWindowTitle("sakura")
        if self._title_bar is not None:
            self._title_bar.set_page("")
        self.sidebar.clear_active_page()

    # ---------------- 命令面板 ----------------
    def open_palette(self) -> None:
        if self._palette is None:
            self._palette = CommandPalette(self.theme_manager, self)
            self._palette.pageChosen.connect(self.show_page)
            self._palette.settingsChosen.connect(self.open_settings)
        self._palette.reset()
        self._palette.show()
        self._palette.raise_()
        self._palette.activateWindow()
        center = self.frameGeometry().center()
        self._palette.move(center - self._palette.rect().center())

    # ---------------- 设置 ----------------
    def open_settings(self, section: str = "") -> None:
        if self._settings_dialog is None:
            self._settings_dialog = SettingsDialog(
                self.theme_manager, self.services, self
            )
        self._settings_dialog.show()
        self._settings_dialog.raise_()
        self._settings_dialog.activateWindow()
        if section:
            self._settings_dialog.focus_section(section)
        else:
            self._settings_dialog.reset_scroll()

    # ---------------- 退出 ----------------
    def _has_running_work(self) -> bool:
        return any(page.is_busy() for page in self._pages.values())

    def _confirm_exit(self, busy: bool) -> bool:
        box = QMessageBox(self)
        box.setIcon(
            QMessageBox.Icon.Warning if busy else QMessageBox.Icon.Question
        )
        box.setWindowTitle("退出确认")
        box.setText(
            "当前存在进行中的工作，确定退出？" if busy else "是否退出？"
        )
        yes = box.addButton("是", QMessageBox.ButtonRole.AcceptRole)
        no = box.addButton("否", QMessageBox.ButtonRole.RejectRole)
        box.setDefaultButton(no)
        box.exec()
        return box.clickedButton() is yes

    def closeEvent(self, event: QCloseEvent) -> None:
        busy = self._has_running_work()
        if self.services.confirm_exit and not self._confirm_exit(busy):
            event.ignore()
            return

        # 关闭所有页面的后台任务与独立窗口；预览类窗口不绑定主窗口所有权，
        # 必须显式关闭，否则主窗口关闭后应用不会退出。
        for page in self._pages.values():
            page.shutdown()

        super().closeEvent(event)

    # ---------------- 窗口位置 ----------------
    def showEvent(self, event: QShowEvent) -> None:
        super().showEvent(event)
        self._apply_immersive_dark()
        if self._centered:
            return
        self._centered = True
        screen = self.screen()
        if screen is None:
            return
        available = screen.availableGeometry()
        frame = self.frameGeometry()
        frame.moveCenter(available.center())
        self.move(frame.topLeft())

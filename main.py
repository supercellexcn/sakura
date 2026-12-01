"""sakura —— PySide6 桌面工具应用。

运行：
    pip install -r requirements.txt
    python main.py

说明：Windows 任务管理器中的“可执行文件名”由启动的 Python 解释器决定，
应用名/窗口标题/任务栏标识已设置为 sakura；若需要 sakura.exe，
可用 PyInstaller 打包并指定 --name sakura。
"""

from __future__ import annotations

import ctypes
import sys

from PySide6.QtWidgets import QApplication

from app.icons import app_icon
from app.main_window import MainWindow
from app.services import AppServices
from app.theme_manager import ThemeManager


def _set_windows_identity() -> None:
    """让 Windows 任务栏把本应用识别为 sakura。"""
    if sys.platform != "win32":
        return
    try:
        ctypes.windll.shell32.SetCurrentProcessExplicitAppUserModelID(
            "sakura.desktop"
        )
    except Exception:
        pass


def main() -> int:
    _set_windows_identity()

    app = QApplication(sys.argv)
    app.setApplicationName("sakura")
    app.setApplicationDisplayName("sakura")
    app.setOrganizationName("sakura")
    app.setDesktopFileName("sakura")
    app.setWindowIcon(app_icon())
    app.setStyle("Fusion")

    theme_manager = ThemeManager(app)
    services = AppServices()
    window = MainWindow(theme_manager, services)
    window.show()
    return app.exec()


if __name__ == "__main__":
    raise SystemExit(main())

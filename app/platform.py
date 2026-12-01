"""平台能力封装：系统深浅色、Windows 11 Mica、沉浸式深色、高对比度。

所有函数在非 Windows 平台、无有效窗口句柄或原生 API 不可用时返回安全默认值，
调用方不需要做平台判断；失败一律静默回退到纯 Qt 实现。
"""

from __future__ import annotations

import sys

IS_WINDOWS = sys.platform == "win32"


def system_prefers_dark() -> bool | None:
    """系统是否使用深色应用主题；无法判断时返回 None。"""
    if IS_WINDOWS:
        try:
            import winreg

            key = winreg.OpenKey(
                winreg.HKEY_CURRENT_USER,
                r"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            )
            try:
                value, _ = winreg.QueryValueEx(key, "AppsUseLightTheme")
            finally:
                winreg.CloseKey(key)
            return not bool(value)
        except Exception:
            pass

    try:
        from PySide6.QtCore import Qt
        from PySide6.QtGui import QGuiApplication

        hints = QGuiApplication.styleHints()
        scheme = hints.colorScheme()
        if scheme == Qt.ColorScheme.Dark:
            return True
        if scheme == Qt.ColorScheme.Light:
            return False
    except Exception:
        pass
    return None


def high_contrast_enabled() -> bool:
    """系统高对比度模式；启用时应关闭半透明面板与背景图。"""
    if not IS_WINDOWS:
        return False
    try:
        import ctypes
        from ctypes import wintypes

        class HighContrast(ctypes.Structure):
            _fields_ = [
                ("cbSize", wintypes.UINT),
                ("dwFlags", wintypes.DWORD),
                ("lpszDefaultScheme", wintypes.LPWSTR),
            ]

        info = HighContrast()
        info.cbSize = ctypes.sizeof(HighContrast)
        ok = ctypes.windll.user32.SystemParametersInfoW(
            0x0042, ctypes.sizeof(info), ctypes.byref(info), 0
        )
        return bool(ok and info.dwFlags & 0x0001)
    except Exception:
        return False


def enable_rounded_corners(hwnd: int) -> bool:
    """Windows 11 原生窗口圆角；旧版本静默失败并保持直角。

    由 DWM 裁剪窗口，不需要把 QWidget 设为透明，因此不会引入重绘残影。
    """
    if not IS_WINDOWS or not hwnd:
        return False
    try:
        import ctypes

        preference = ctypes.c_int(2)  # DWMWCP_ROUND
        result = ctypes.windll.dwmapi.DwmSetWindowAttribute(
            ctypes.c_void_p(hwnd),
            ctypes.c_int(33),  # DWMWA_WINDOW_CORNER_PREFERENCE
            ctypes.byref(preference),
            ctypes.sizeof(preference),
        )
        return result == 0
    except Exception:
        return False


def enable_mica(hwnd: int) -> bool:
    """为窗口启用 Windows 11 Mica 背景；不支持时返回 False。"""
    if not IS_WINDOWS or not hwnd:
        return False
    try:
        import ctypes

        backdrop = ctypes.c_int(2)  # DWMSBT_MAINWINDOW (Mica)
        result = ctypes.windll.dwmapi.DwmSetWindowAttribute(
            ctypes.c_void_p(hwnd),
            ctypes.c_int(38),  # DWMWA_SYSTEMBACKDROP_TYPE
            ctypes.byref(backdrop),
            ctypes.sizeof(backdrop),
        )
        return result == 0
    except Exception:
        return False


def set_immersive_dark(hwnd: int, dark: bool) -> bool:
    """让系统级窗口装饰（含文件对话框）跟随应用深浅色。"""
    if not IS_WINDOWS or not hwnd:
        return False
    try:
        import ctypes

        value = ctypes.c_int(1 if dark else 0)
        result = ctypes.windll.dwmapi.DwmSetWindowAttribute(
            ctypes.c_void_p(hwnd),
            ctypes.c_int(20),  # DWMWA_USE_IMMERSIVE_DARK_MODE
            ctypes.byref(value),
            ctypes.sizeof(value),
        )
        return result == 0
    except Exception:
        return False

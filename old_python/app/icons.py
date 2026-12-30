"""内置图标：SVG 线性图标 + 透明樱花应用图标。

功能线性图标由代码生成；应用 Logo / 窗口图标统一来自
app/resources/sakura.png（打包时随程序一起分发）。
"""

from __future__ import annotations

import sys
from pathlib import Path

from PySide6.QtCore import QByteArray, Qt
from PySide6.QtGui import QIcon, QImage, QPainter, QPixmap
from PySide6.QtSvg import QSvgRenderer

_SVG = (
    '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" '
    'stroke="{color}" stroke-width="{stroke}" stroke-linecap="round" '
    'stroke-linejoin="round">{body}</svg>'
)

_BODIES = {
    "audio": (
        '<path d="M9 18V6.2L19 4v11.8"/>'
        '<circle cx="6.2" cy="18" r="2.8"/>'
        '<circle cx="16.2" cy="15.8" r="2.8"/>'
    ),
    "image": (
        '<rect x="3" y="4.5" width="18" height="15" rx="3"/>'
        '<circle cx="8.4" cy="9.6" r="1.6"/>'
        '<path d="M3.4 16.6 8 12l2.8 2.8L15 10.6l5.6 5.6"/>'
    ),
    "file": (
        '<path d="M3 7.5A2.5 2.5 0 0 1 5.5 5h3.7l2 2.2h7.3A2.5 2.5 0 0 1 21 9.7v7.8'
        'a2.5 2.5 0 0 1-2.5 2.5h-13A2.5 2.5 0 0 1 3 17.5Z"/>'
    ),
    "menu": '<path d="M4 7h16M4 12h16M4 17h16"/>',
    "close": '<path d="M6.5 6.5l11 11M17.5 6.5l-11 11"/>',
    "gear": (
        '<circle cx="12" cy="12" r="3"/>'
        '<path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 0 1 0 2.83'
        ' 2 2 0 0 1-2.83 0l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1'
        ' 1.51V21a2 2 0 0 1-2 2 2 2 0 0 1-2-2v-.09A1.65 1.65 0 0 0 9 19.4'
        'a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 0 1-2.83 0 2 2 0 0 1 0-2.83'
        'l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3'
        'a2 2 0 0 1-2-2 2 2 0 0 1 2-2h.09A1.65 1.65 0 0 0 4.6 9'
        'a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 0 1 0-2.83 2 2 0 0 1 2.83 0'
        'l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3'
        'a2 2 0 0 1 2-2 2 2 0 0 1 2 2v.09a1.65 1.65 0 0 0 1 1.51'
        ' 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 0 1 2.83 0 2 2 0 0 1 0 2.83'
        'l-.06.06a1.65 1.65 0 0 0-.33 1.82V9a1.65 1.65 0 0 0 1.51 1H21'
        'a2 2 0 0 1 2 2 2 2 0 0 1-2 2h-.09a1.65 1.65 0 0 0-1.51 1z"/>'
    ),
    "info": (
        '<rect x="4" y="3.5" width="13" height="17" rx="2"/>'
        '<path d="M7.5 8h6M7.5 11.5h6M7.5 15h3"/>'
        '<circle cx="17.5" cy="17.5" r="4"/>'
        '<path d="M17.5 15.5v4M15.5 17.5h4"/>'
    ),
    "classify": (
        '<path d="M3.5 7.5h6l2 2h9v9.5a2 2 0 0 1-2 2h-15a2 2 0 0 1-2-2v-9.5'
        'a2 2 0 0 1 2-2Z"/>'
        '<path d="M9 14h6M12 11v6"/>'
    ),
    "garbled": (
        '<path d="M4 7h9M4 12h6M4 17h8"/>'
        '<path d="M19 5v13M16 15l3 3 3-3"/>'
    ),
    "integrity": (
        '<path d="M12 3 5 6v5.5c0 4.4 3 8.1 7 9.5 4-1.4 7-5.1 7-9.5V6Z"/>'
        '<path d="m9 12 2.2 2.2L15.5 10"/>'
    ),
    "flac": (
        '<path d="M4 10v4M8 6v12M12 8v8M16 5v14"/>'
        '<path d="M19 9.5v5M21.5 11v2"/>'
    ),
    "duplicate": (
        '<rect x="3" y="3" width="13" height="13" rx="2"/>'
        '<path d="M8 21h11a2 2 0 0 0 2-2V8"/>'
    ),
    "trash": (
        '<path d="M4 7h16M9 7V5h6v2M6 7l1 13h10l1-13"/>'
        '<path d="M10 11v6M14 11v6"/>'
    ),
    "rename": (
        '<path d="M4 4h9l2 2h5a1.5 1.5 0 0 1 1.5 1.5v11A1.5 1.5 0 0 1 20 20'
        'H4a1.5 1.5 0 0 1-1.5-1.5v-13A1.5 1.5 0 0 1 4 4Z"/>'
        '<path d="m8 13 5.5-5.5 2 2L10 15H8Z"/>'
    ),
    "search": (
        '<circle cx="10.5" cy="10.5" r="6.5"/>'
        '<path d="m15.5 15.5 4.5 4.5"/>'
    ),
    "chevron_down": '<path d="m6 9 6 6 6-6"/>',
    "chevron_right": '<path d="m9 6 6 6-6 6"/>',
    "minus": '<path d="M5 12h14"/>',
    "square": '<rect x="5" y="5" width="14" height="14" rx="2"/>',
    "restore": (
        '<rect x="8" y="4" width="12" height="12" rx="2"/>'
        '<path d="M16 8v11a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V9a1 1 0 0 1 1-1"/>'
    ),
    "history": (
        '<path d="M3.5 12a8.5 8.5 0 1 0 2.6-6.1L3.5 8.5"/>'
        '<path d="M3.5 4.5v4h4"/>'
        '<path d="M12 7.5V12l3 2"/>'
    ),
    "palette": (
        '<path d="M12 3a9 9 0 0 0 0 18h1.5a2 2 0 0 0 0-4H12a2 2 0 0 1 0-4h6'
        'a3 3 0 0 0 3-3 7 7 0 0 0-9-7Z"/>'
        '<circle cx="7.5" cy="11" r="1"/>'
        '<circle cx="10" cy="7.5" r="1"/>'
        '<circle cx="15" cy="7.5" r="1"/>'
    ),
    "opacity": (
        '<rect x="3.5" y="3.5" width="17" height="17" rx="3"/>'
        '<path d="M3.5 12h17M12 3.5v17" stroke-dasharray="2 2"/>'
    ),
    "tool": (
        '<path d="M14 6.5a4 4 0 0 0-5.2 5.2L3.5 17 7 20.5l5.3-5.3A4 4 0 0 0'
        ' 17.5 10l-3 3-2.5-2.5Z"/>'
    ),
    "power": (
        '<path d="M12 3v9"/>'
        '<path d="M6.6 6.6a8 8 0 1 0 10.8 0"/>'
    ),
    "alert": (
        '<path d="M12 3.5 2.8 19.2a1.6 1.6 0 0 0 1.4 2.3h15.6'
        'a1.6 1.6 0 0 0 1.4-2.3Z"/>'
        '<path d="M12 9.5v5M12 17.6h.01"/>'
    ),
    "info_circle": (
        '<circle cx="12" cy="12" r="9"/>'
        '<path d="M12 11v5M12 8h.01"/>'
    ),
    "help_circle": (
        '<circle cx="12" cy="12" r="9"/>'
        '<path d="M9.6 9.2a2.5 2.5 0 1 1 3.4 2.3c-.7.3-1 .9-1 1.7v.3'
        'M12 17h.01"/>'
    ),
    "error_circle": (
        '<circle cx="12" cy="12" r="9"/>'
        '<path d="m9 9 6 6M15 9l-6 6"/>'
    ),
    "check_circle": (
        '<circle cx="12" cy="12" r="9"/>'
        '<path d="m8 12 2.6 2.6L16 9.5"/>'
    ),
}


def make_pixmap(
    name: str,
    color: str = "#9AA0B4",
    size: int = 20,
    stroke: float = 1.7,
) -> QPixmap:
    """绘制指定尺寸的线性图标（2x 像素密度，高分屏更清晰）。"""
    if name not in _BODIES:
        raise KeyError(f"未知图标：{name}")

    svg = _SVG.format(color=color, stroke=stroke, body=_BODIES[name])
    renderer = QSvgRenderer(QByteArray(svg.encode("utf-8")))

    scale = 2
    pixmap = QPixmap(size * scale, size * scale)
    pixmap.fill(Qt.GlobalColor.transparent)
    painter = QPainter(pixmap)
    painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
    renderer.render(painter)
    painter.end()
    pixmap.setDevicePixelRatio(scale)
    return pixmap


def make_icon(
    name: str,
    color: str = "#9AA0B4",
    size: int = 20,
    stroke: float = 1.7,
) -> QIcon:
    return QIcon(make_pixmap(name, color, size, stroke))


_ICON_SIZES = (16, 24, 32, 48, 64, 128, 256)
_SOURCE_IMAGE: QImage | None = None


def _icon_path() -> Path:
    """打包后从 PyInstaller 的 _MEIPASS 读取，源码运行时从包内读取。"""
    bundle = getattr(sys, "_MEIPASS", None)
    if bundle:
        candidate = Path(bundle) / "app" / "resources" / "sakura.png"
        if candidate.is_file():
            return candidate
    return Path(__file__).resolve().parent / "resources" / "sakura.png"


def _source_image() -> QImage:
    global _SOURCE_IMAGE
    if _SOURCE_IMAGE is None:
        path = _icon_path()
        image = QImage(str(path))
        if image.isNull():
            raise FileNotFoundError(f"应用图标资源缺失：{path}")
        _SOURCE_IMAGE = image.convertToFormat(
            QImage.Format.Format_ARGB32_Premultiplied
        )
    return _SOURCE_IMAGE


def sakura_logo_pixmap(size: int = 64, scale: int = 2) -> QPixmap:
    """按目标尺寸缩放透明樱花图标；scale 用于高分屏 2x 绘制。"""
    pixels = max(1, size * scale)
    scaled = _source_image().scaled(
        pixels,
        pixels,
        Qt.AspectRatioMode.KeepAspectRatio,
        Qt.TransformationMode.SmoothTransformation,
    )
    pixmap = QPixmap.fromImage(scaled)
    pixmap.setDevicePixelRatio(scale)
    return pixmap


def app_icon(size: int = 256) -> QIcon:
    """多尺寸 QIcon，供标题栏 / 任务栏按系统需求取用。"""
    icon = QIcon()
    for frame in _ICON_SIZES:
        if frame > size:
            break
        icon.addPixmap(sakura_logo_pixmap(frame, 1))
    return icon

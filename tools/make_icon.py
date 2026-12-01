"""生成多尺寸 sakura.ico，供 PyInstaller 设置 Windows exe 图标。

图标源为 app/resources/sakura.png（透明 PNG），只依赖项目已经在用的
PySide6，不需要 Pillow。
"""

from __future__ import annotations

import os
import struct
import sys
from pathlib import Path

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

PROJECT_ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(PROJECT_ROOT))

from PySide6.QtCore import QBuffer, QIODevice, Qt  # noqa: E402
from PySide6.QtGui import QGuiApplication, QImage, QPixmap  # noqa: E402

SOURCE = PROJECT_ROOT / "app" / "resources" / "sakura.png"
SIZES = (16, 24, 32, 48, 64, 128, 256)


def png_bytes(source: QImage, size: int) -> bytes:
    scaled = source.scaled(
        size,
        size,
        Qt.AspectRatioMode.KeepAspectRatio,
        Qt.TransformationMode.SmoothTransformation,
    )
    pixmap = QPixmap.fromImage(scaled)
    buffer = QBuffer()
    buffer.open(QIODevice.OpenModeFlag.WriteOnly)
    if not pixmap.save(buffer, "PNG"):
        raise RuntimeError(f"无法生成 {size}px PNG 图标")
    return bytes(buffer.data())


def build_ico(output: Path) -> None:
    image = QImage(str(SOURCE))
    if image.isNull():
        raise FileNotFoundError(f"图标源缺失或无法读取：{SOURCE}")
    frames = [(size, png_bytes(image, size)) for size in SIZES]

    # ICO 文件头：reserved=0, type=1(icon), image count
    header = struct.pack("<HHH", 0, 1, len(frames))

    # 目录项 + PNG 数据；PNG 帧在现代 Windows 上可直接使用
    entries = bytearray()
    payload = bytearray()
    offset = 6 + 16 * len(frames)

    for size, data in frames:
        width = 0 if size >= 256 else size
        height = 0 if size >= 256 else size
        entries.extend(
            struct.pack(
                "<BBBBHHII",
                width,
                height,
                0,       # color count
                0,       # reserved
                1,       # color planes
                32,      # bits per pixel
                len(data),
                offset,
            )
        )
        payload.extend(data)
        offset += len(data)

    output.write_bytes(header + bytes(entries) + bytes(payload))


def main() -> int:
    _app = QGuiApplication(sys.argv[:1])
    output = Path(sys.argv[1]) if len(sys.argv) > 1 else PROJECT_ROOT / "sakura.ico"
    build_ico(output)
    print(f"已生成 icon：{output}（源图 {SOURCE.name}）")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

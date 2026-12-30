"""「完整性校验」与「转为 FLAC 并校验」的复制后校验断言自测。

默认只跑核心算法（不依赖 Qt）：

    py -3.12 tools/test_media_pipeline.py

追加 ``--ui`` 会在离屏模式下追加界面断言（不截图、不打开窗口）：

    py -3.12 tools/test_media_pipeline.py --ui
"""

from __future__ import annotations

import os
import sys
import tempfile
import wave
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

# 可在代码内直接改这些路径；命令行可用 --ffmpeg / --work 覆盖
FFMPEG = r"D:\ffmpeg\bin\ffmpeg.exe"
WORK_DIR = ""

from app.core.flac_convert import copy_and_verify  # noqa: E402
from app.core.media_check import (  # noqa: E402
    AUDIO_EXTENSIONS,
    IMAGE_EXTENSIONS,
    SUPPORTED_EXTENSIONS,
    collect_supported_files,
    is_supported,
)


def write_wav(path: Path, seconds: float = 0.05) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    rate = 8000
    frames = int(rate * seconds)
    with wave.open(str(path), "wb") as handle:
        handle.setnchannels(1)
        handle.setsampwidth(2)
        handle.setframerate(rate)
        handle.writeframes(b"\x00\x00" * frames)


def resolve_ffmpeg() -> str:
    if Path(FFMPEG).is_file():
        return FFMPEG
    for candidate in (r"C:\ffmpeg\bin\ffmpeg.exe", "ffmpeg"):
        if candidate == "ffmpeg" or Path(candidate).is_file():
            return candidate
    return FFMPEG


def core_checks(work: Path) -> int:
    checks = 0
    assert IMAGE_EXTENSIONS == {".jpg", ".jpeg", ".png"}
    assert AUDIO_EXTENSIONS == {".wav", ".mp3", ".flac"}
    assert SUPPORTED_EXTENSIONS == IMAGE_EXTENSIONS | AUDIO_EXTENSIONS
    checks += 1

    assert is_supported("a.jpg")
    assert is_supported("a.PNG")
    assert is_supported("a.flac")
    assert not is_supported("a.txt")
    assert not is_supported("a.webp")
    assert not is_supported("a.jpg", images=False, audio=True)
    assert is_supported("a.jpg", images=True, audio=False)
    assert not is_supported("a.mp3", images=True, audio=False)
    assert is_supported("a.mp3", images=False, audio=True)
    checks += 1

    scope = work / "scope"
    for name in ("a.jpg", "b.png", "c.mp3", "d.wav", "e.txt"):
        (scope / "sub").mkdir(parents=True, exist_ok=True)
        (scope / "sub" / name).write_bytes(b"x")
    all_files = [p.name for p in collect_supported_files(scope)]
    assert all_files == ["a.jpg", "b.png", "c.mp3", "d.wav"], all_files
    images_only = [p.name for p in collect_supported_files(scope, images=True, audio=False)]
    assert images_only == ["a.jpg", "b.png"], images_only
    audio_only = [p.name for p in collect_supported_files(scope, images=False, audio=True)]
    assert audio_only == ["c.mp3", "d.wav"], audio_only
    none_files = collect_supported_files(scope, images=False, audio=False)
    assert none_files == []
    checks += 1

    ffmpeg = resolve_ffmpeg()
    src = work / "copy-src"
    dst = work / "copy-dst"
    write_wav(src / "valid.jpg")
    (src / "broken.jpg").write_bytes(b"not an image at all")
    (src / "note.txt").write_text("hello", encoding="utf-8")
    (src / "sound.mp3").write_bytes((src / "valid.jpg").read_bytes())

    ok, detail, verified = copy_and_verify(ffmpeg, src / "note.txt", dst / "note.txt")
    assert ok and verified is False and (dst / "note.txt").read_text(encoding="utf-8") == "hello"
    checks += 1

    calls: list[str] = []
    ok, detail, verified = copy_and_verify(
        ffmpeg, src / "valid.jpg", dst / "valid.jpg", on_verify=lambda: calls.append("verify")
    )
    assert ok and detail == "" and verified is True and calls == ["verify"], (ok, detail, verified)
    checks += 1

    ok, detail, verified = copy_and_verify(ffmpeg, src / "sound.mp3", dst / "sound.mp3")
    assert ok and verified is True, (ok, detail, verified)
    checks += 1

    ok, detail, verified = copy_and_verify(ffmpeg, src / "broken.jpg", dst / "broken.jpg")
    assert ok is False and verified is True
    assert detail.startswith("复制后校验失败："), detail
    assert (dst / "broken.jpg").exists()
    checks += 1

    return checks


def ui_checks(work: Path) -> int:
    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
    from PySide6.QtCore import QCoreApplication
    from PySide6.QtWidgets import QApplication

    QCoreApplication.setOrganizationName("sakura_selftest")
    QCoreApplication.setApplicationName("sakura_selftest")
    QApplication.instance() or QApplication([])

    from app.pages.integrity_check import IntegrityCheckPage
    from app.services import AppServices

    checks = 0
    services = AppServices()
    services.set_log_directory(str(work / "logs"))

    page = IntegrityCheckPage(services)
    assert page._images_check.isChecked()
    assert page._audio_check.isChecked()
    assert page._images_check.text() == "图片"
    assert page._audio_check.text() == "音频"
    checks += 1

    ui_dir = work / "ui-files"
    ui_dir.mkdir(parents=True, exist_ok=True)
    wav = ui_dir / "a.wav"
    jpg = ui_dir / "b.jpg"
    txt = ui_dir / "c.txt"
    write_wav(wav)
    jpg.write_bytes(wav.read_bytes())
    txt.write_text("x", encoding="utf-8")

    page._add_files([str(wav), str(jpg), str(txt)])
    assert [p.name for p in page._files] == ["a.wav", "b.jpg"], page._files
    assert "跳过 1 个不支持的文件" in page._status.text()
    checks += 1

    page._clear()
    page._audio_check.setChecked(False)
    page._add_files([str(wav), str(jpg)])
    assert [p.name for p in page._files] == ["b.jpg"], page._files
    assert "跳过 1 个不支持的文件" in page._status.text()
    checks += 1

    page._clear()
    page._images_check.setChecked(False)
    assert "请至少勾选图片或音频" in page._status.text()
    page._add_files([str(wav), str(jpg)])
    assert page._files == []
    assert "跳过 2 个不支持的文件" in page._status.text()
    checks += 1

    page._clear()
    page._images_check.setChecked(True)
    page._audio_check.setChecked(True)
    page._add_files([str(wav), str(jpg)])
    assert len(page._files) == 2
    page._set_running(True)
    assert not page._images_check.isEnabled() and not page._audio_check.isEnabled()
    page._set_running(False)
    assert page._images_check.isEnabled() and page._audio_check.isEnabled()
    checks += 1

    return checks


def main() -> int:
    global FFMPEG, WORK_DIR
    args = sys.argv[1:]
    if "--ffmpeg" in args:
        FFMPEG = args[args.index("--ffmpeg") + 1]
    if "--work" in args:
        WORK_DIR = args[args.index("--work") + 1]

    if WORK_DIR:
        work = Path(WORK_DIR)
        work.mkdir(parents=True, exist_ok=True)
        temp = None
    else:
        temp = tempfile.TemporaryDirectory(prefix="sakura-media-test-")
        work = Path(temp.name)

    try:
        core_count = core_checks(work)
        ui_count = ui_checks(work) if "--ui" in args else 0
    finally:
        if temp is not None:
            temp.cleanup()

    print(
        f"PASS: 核心断言 {core_count} 组"
        + (f"，离屏界面断言 {ui_count} 组" if ui_count else "（未启用 --ui）")
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

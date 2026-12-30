"""「删除无音效文件」纯断言自测。

默认只跑核心算法（不依赖 Qt）：

    py -3.12 tools/test_no_sound_folders.py

追加 ``--ui`` 会在离屏模式下追加界面断言（不截图、不打开窗口）：

    py -3.12 tools/test_no_sound_folders.py --ui
"""

from __future__ import annotations

import os
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from app.core import no_sound_folders as core
from app.core.no_sound_folders import (
    DEFAULT_KEYWORDS,
    DeleteOutcome,
    build_context_tree,
    delete_folder,
    find_matching_folders,
    get_rj_parent,
    normalize_keyword,
    parse_keywords,
)


def build_fixture(root: Path) -> dict[str, Path]:
    """构造一棵覆盖剪枝、大小写、全半角、RJ 上下文与无 RJ 场景的目录树。"""
    paths = {
        "se": root / "RJ123456" / "A作品" / "SEなし",
        "only": root / "RJ123456" / "A作品" / "音声のみ",
        "nested": root / "RJ123456" / "A作品" / "正常" / "nested" / "无SE",
        "nose": root / "RJ123456" / "B作品" / "NoSE",
        # 大小写 / 全半角变体放在另一个父目录，避免 Windows 路径同名冲突
        "lower": root / "RJ123456" / "C作品" / "nose",
        "fullwidth": root / "RJ123456" / "C作品" / "ＮｏＳＥ",
        "standalone": root / "独立目录" / "無音效",
    }
    for path in paths.values():
        path.mkdir(parents=True, exist_ok=True)
    # 命中项内部的文件夹不应再次进入结果（剪枝）
    (paths["se"] / "NoSE_inside").mkdir()
    (paths["se"] / "track.mp3").write_text("x", encoding="utf-8")
    (paths["nose"] / "a.txt").write_text("x", encoding="utf-8")
    (root / "README.txt").write_text("x", encoding="utf-8")
    return paths


def iter_nodes(node):
    yield node
    for child in node.children:
        yield from iter_nodes(child)


def core_checks() -> int:
    checked = 0

    words = parse_keywords(" SEなし \n\nSEなし\nNoSE \n 无SE ")
    assert words == ["SEなし", "NoSE", "无SE"], words
    assert parse_keywords("") == []
    checked += 1

    # NFKC + casefold：全角/半角、英文大小写归一
    assert normalize_keyword("ＳＥなし") == normalize_keyword("SEなし") == "seなし"
    assert normalize_keyword("NoSE") == normalize_keyword("nose") == "nose"
    assert normalize_keyword("ＮｏＳＥ") == "nose"
    assert normalize_keyword("無音效") == "無音效"
    checked += 1

    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp) / "Onsei"
        paths = build_fixture(root)

        matches = find_matching_folders(str(root), DEFAULT_KEYWORDS)
        matched = {Path(item.path) for item in matches}
        expected = {
            paths["se"],
            paths["only"],
            paths["nested"],
            paths["nose"],
            paths["lower"],
            paths["fullwidth"],
            paths["standalone"],
        }
        assert matched == expected, (matched, expected)
        assert len(matches) == 7
        assert paths["se"] / "NoSE_inside" not in matched  # 命中后剪枝
        checked += 1

        by_path = {Path(item.path): item for item in matches}
        assert by_path[paths["se"]].keyword == "SEなし"
        assert by_path[paths["nose"]].keyword == "NoSE"
        # 归一化命中的项仍显示原始标签文本
        assert by_path[paths["lower"]].keyword == "NoSE"
        assert by_path[paths["fullwidth"]].keyword == "NoSE"
        assert Path(by_path[paths["se"]].context_root) == root / "RJ123456"
        # 路径上没有 RJ 目录时回退到父目录
        assert Path(by_path[paths["standalone"]].context_root) == root / "独立目录"
        assert by_path[paths["se"]].relative == os.path.join(
            "RJ123456", "A作品", "SEなし"
        )
        checked += 1

        assert get_rj_parent(root / "RJ9" / "a" / "b").name == "RJ9"
        assert get_rj_parent(paths["standalone"]).name == "独立目录"
        assert find_matching_folders(str(root), []) == []
        assert find_matching_folders(str(root / "不存在"), DEFAULT_KEYWORDS) == []
        checked += 1

        rj_root = str(root / "RJ123456")
        tree = build_context_tree(rj_root, str(paths["se"]))
        nodes = list(iter_nodes(tree))
        assert tree.name == "RJ123456" and tree.role == "ancestor"
        assert any(node.role == "target" for node in nodes)
        assert any(
            node.name == "NoSE_inside" and node.role == "child" for node in nodes
        )
        assert any(
            node.name == "track.mp3" and node.role == "child" for node in nodes
        )
        assert any(
            node.name == "NoSE" and node.role == "normal" for node in nodes
        )
        checked += 1

        # 预算耗尽时，通往目标的链与目标子树仍保留，并给出省略提示
        small = build_context_tree(rj_root, str(paths["se"]), max_nodes=2)
        small_nodes = list(iter_nodes(small))
        assert any(node.role == "target" for node in small_nodes)
        assert any("未显示" in node.name for node in small_nodes)
        assert small.truncated or any(node.truncated for node in small_nodes)
        checked += 1

        calls: list[str] = []

        def fake_trash(path: str) -> tuple[bool, str]:
            calls.append(path)
            return True, ""

        # 根目录保护 / 目录不存在 / 越界
        out = delete_folder(str(root), str(root), trash_func=fake_trash)
        assert not out.ok and out.reason == "不能删除扫描根目录"
        out = delete_folder(str(root / "nope"), str(root), trash_func=fake_trash)
        assert not out.ok and "不存在" in out.reason
        with tempfile.TemporaryDirectory() as other:
            outside = Path(other) / "outside"
            outside.mkdir()
            out = delete_folder(str(outside), str(root), trash_func=fake_trash)
            assert not out.ok and "不在扫描目录内" in out.reason
        assert calls == []
        checked += 1

        # 本地路径：交给回收站函数，磁盘内容不变
        out = delete_folder(str(paths["se"]), str(root), trash_func=fake_trash)
        assert out.ok and out.method == "已移入回收站", out
        assert calls == [os.path.abspath(str(paths["se"]))]
        assert paths["se"].is_dir()
        checked += 1

        # 回收站失败时保留失败原因
        def failed_trash(_path: str) -> tuple[bool, str]:
            return False, "拒绝访问"

        out = delete_folder(str(paths["only"]), str(root), trash_func=failed_trash)
        assert not out.ok and out.reason == "拒绝访问"
        checked += 1

        # 网络位置：永久删除整棵目录树，且不调用回收站
        original = core.is_network_path
        core.is_network_path = lambda _path: True
        try:
            calls.clear()
            out = delete_folder(
                str(paths["nose"]), str(root), trash_func=fake_trash
            )
            assert out.ok and out.method == "已永久删除", out
            assert not paths["nose"].exists()
            assert calls == []
        finally:
            core.is_network_path = original
        checked += 1

    return checked


def ui_checks() -> int:
    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

    from PySide6.QtCore import QCoreApplication, QSettings
    from PySide6.QtWidgets import (
        QApplication,
        QFrame,
        QLabel,
        QPlainTextEdit,
        QPushButton,
        QWidget,
    )

    # 隔离测试用 QSettings，避免写到用户真实配置；每次运行都从默认标签开始
    QCoreApplication.setOrganizationName("sakura_selftest")
    QCoreApplication.setApplicationName("sakura_selftest")
    QSettings().remove("no_sound_folders/keywords")
    QSettings().remove("no_sound_folders/root")
    app = QApplication.instance() or QApplication([])

    from app.message_box import QMessageBox, _AppDialog
    from app.pages import CATEGORIES
    from app.pages.no_sound_folders import (
        _PENDING,
        _SKIPPED,
        _TAG_HEIGHT,
        NoSoundFoldersPage,
    )
    from app.services import AppServices

    checked = 0
    assert any(
        spec.key == "audio.no_sound"
        for category in CATEGORIES
        for spec in category.pages
    )
    assert any(
        spec.title == "删除无音效文件"
        for category in CATEGORIES
        for spec in category.pages
    )
    checked += 1

    # 统一弹窗：语义图标在标题栏原 sakura 位置，正文无图标列；清单标题极简
    from app.tokens import SCALE

    dialog = _AppDialog(
        None, "标题", "正文", "说明", "warning",
        [("取消", False)], 0, ["C:\\a\\b", "\\\\nas\\share\\c"],
    )
    listing = dialog.findChild(QPlainTextEdit, "dialogPathList")
    assert listing is not None and listing.isReadOnly()
    assert listing.toPlainText() == "C:\\a\\b\n\\\\nas\\share\\c"
    header = dialog.findChild(QWidget, "dialogHeader")
    body = dialog.findChild(QWidget, "dialogBody")
    icon = dialog.findChild(QFrame, "dialogIcon")
    assert header is not None and body is not None and icon is not None
    assert icon.parent() is header
    assert body.findChild(QFrame, "dialogIcon") is None
    assert dialog.findChild(QLabel, "dialogBrand") is None
    assert icon.minimumWidth() == icon.maximumWidth() == SCALE.radius_pill
    labels = [label.text() for label in dialog.findChildren(QLabel)]
    assert "以下为文件列表" in labels
    assert not any("待删除文件夹（共" in label for label in labels)
    dialog.deleteLater()
    # 五种语义色弹窗都遵循标题栏图标标准
    for kind in ("warning", "info", "question", "danger", "success"):
        probe = _AppDialog(
            None, "标题", "正文", "", kind, [("知道了", True)], 0
        )
        probe_icon = probe.findChild(QFrame, "dialogIcon")
        assert probe_icon is not None
        assert probe_icon.property("kind") == kind
        assert probe_icon.parent() is probe.findChild(QWidget, "dialogHeader")
        probe.deleteLater()

    # 徽标必须圆角：Qt 在 border-radius >= 边长一半时不裁剪背景、会退回直角方块
    import re

    from app.theme import build_stylesheet
    from app.tokens import derive_theme

    sheet = build_stylesheet(derive_theme("night"))
    rule = re.search(r"QFrame#dialogIcon\s*\{[^}]*\}", sheet)
    assert rule is not None
    radius = int(
        re.search(r"border-radius:\s*(\d+)px", rule.group(0)).group(1)
    )
    assert 0 < radius < SCALE.radius_pill / 2, radius
    checked += 1

    # 渲染断言：四角被裁掉后应露出弹窗底色，而不是语义色
    probe = _AppDialog(None, "标题", "", "", "warning", [("知道了", True)], 0)
    probe.setStyleSheet(sheet)
    probe.show()
    app.processEvents()
    badge = probe.findChild(QFrame, "dialogIcon")
    image = probe.grab().toImage()
    origin = badge.mapTo(probe, badge.rect().topLeft())
    corner = image.pixelColor(origin.x(), origin.y())
    center = image.pixelColor(
        origin.x() + badge.width() // 2,
        origin.y() + badge.height() // 2,
    )
    assert corner != center, "徽标四角应为圆角（露出底色）"
    probe.close()
    checked += 1

    box = QMessageBox(None)
    box.setDetailPaths(["D:\\x", "D:\\y"])
    assert box._detail_paths == ["D:\\x", "D:\\y"]
    checked += 1

    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp) / "Onsei"
        build_fixture(root)

        services = AppServices()
        services.set_log_directory(str(Path(tmp) / "logs"))
        page = NoSoundFoldersPage(services)
        page._root.set_path(str(root))
        matches = find_matching_folders(str(root), DEFAULT_KEYWORDS)
        page._on_scan_done(matches)

        assert page._table.rowCount() == len(matches) == 7
        assert len(page._states) == 7
        assert all(state == _PENDING for state in page._states.values())
        assert page._tree.topLevelItemCount() == 1
        assert not page.is_busy()
        assert page._delete_button.isEnabled()
        assert page._delete_all_button.isEnabled()
        assert page._delete_all_button.text() == "删除所有命中"
        assert page._table.item(0, 1).toolTip() == page._matches[0].path
        checked += 1

        # 统计卡位于审核卡片正上方
        body = page._body
        assert body.indexOf(page._metrics) < body.indexOf(
            page._tree.parent()
        ), "统计卡应在审核框上方"
        checked += 1

        # 关键词标签：默认 11 个 + 末尾 + 号，标签内带 × 删除按钮
        assert page._keywords == list(DEFAULT_KEYWORDS)
        assert len(page._tag_widgets) == len(DEFAULT_KEYWORDS)
        assert page._add_tag_button.text() == "+"
        assert page._tags_flow.count() == len(DEFAULT_KEYWORDS) + 2
        close_buttons = page._tag_widgets[0].findChildren(QPushButton)
        assert len(close_buttons) == 1 and close_buttons[0].text() == "×"
        checked += 1

        # 点 × 删除标签、点 + 后回车新增标签，均自动保存
        victim = page._keywords[0]
        close_buttons[0].click()
        assert victim not in page._keywords
        assert len(page._tag_widgets) == len(DEFAULT_KEYWORDS) - 1
        page._begin_add_keyword()
        assert not page._keyword_input.isHidden()
        page._keyword_input.setText("MyKeyword")
        page._keyword_input.returnPressed.emit()
        assert "MyKeyword" in page._keywords
        assert len(page._tag_widgets) == len(DEFAULT_KEYWORDS)
        assert "MyKeyword" in str(
            QSettings().value("no_sound_folders/keywords", "")
        )
        checked += 1

        # 编辑框与标签等高、按钮为 × 取消 / ✓ 添加
        editor = page._keyword_editor
        tag = page._tag_widgets[0]
        assert editor.minimumHeight() == editor.maximumHeight() == _TAG_HEIGHT
        assert tag.minimumHeight() == tag.maximumHeight() == _TAG_HEIGHT
        assert page._add_tag_button.minimumHeight() == _TAG_HEIGHT
        # FlowLayout 按 sizeHint 排布，三者实际行高必须一致
        assert editor.sizeHint().height() == tag.sizeHint().height()
        assert page._add_tag_button.sizeHint().height() == _TAG_HEIGHT
        assert editor.cancel_button.text() == "×"
        assert editor.confirm_button.text() == "✓"
        assert editor.input is page._keyword_input
        checked += 1

        # ✓ 与回车都添加；× 与 Esc 都取消并恢复 + 标签
        page._begin_add_keyword()
        assert not page._keyword_input.isHidden()
        assert page._add_tag_button.isHidden()
        page._keyword_input.setText("ByCheck")
        editor.confirm_button.click()
        assert "ByCheck" in page._keywords
        assert page._keyword_input.isHidden()
        assert not page._add_tag_button.isHidden()
        checked += 1

        page._begin_add_keyword()
        page._keyword_input.setText("ByCancel")
        editor.cancel_button.click()
        assert "ByCancel" not in page._keywords
        assert page._keyword_input.isHidden()
        assert not page._add_tag_button.isHidden()
        checked += 1

        page._begin_add_keyword()
        page._keyword_input.setText("ByEsc")
        page._keyword_input.escapePressed.emit()
        assert "ByEsc" not in page._keywords
        assert page._keyword_input.isHidden()
        checked += 1

        page._begin_add_keyword()
        page._keyword_input.setText("ByEnter")
        page._keyword_input.returnPressed.emit()
        assert "ByEnter" in page._keywords
        checked += 1

        def tree_items(parent):
            for index in range(parent.childCount()):
                child = parent.child(index)
                yield child
                yield from tree_items(child)

        root_item = page._tree.topLevelItem(0)
        labels = [item.text(0) for item in tree_items(root_item)]
        assert any("【待删除目标】" in label for label in labels), labels
        assert any("将随父文件夹一并删除" in label for label in labels), labels
        checked += 1

        # 未勾选「不再确认」时，取消确认不应启动删除
        started: list[list[str]] = []
        confirmed: list[str] = []
        page._start_delete = lambda paths: started.append(paths)
        page._confirm_single_delete = (
            lambda path: confirmed.append(path) or None
        )
        page._skip_confirm_box.setChecked(False)
        page._delete_current()
        assert not started and len(confirmed) == 1
        checked += 1

        # 勾选后不弹窗，直接启动单个删除
        page._skip_confirm_box.setChecked(True)
        confirmed.clear()
        page._delete_current()
        assert len(started) == 1 and len(started[0]) == 1
        assert not confirmed
        checked += 1

        # 「删除所有命中」始终弹出确认清单，且清单是全部待处理项的绝对路径
        bulk_calls: list[list[str]] = []
        page._confirm_bulk_delete = (
            lambda paths: bulk_calls.append(paths) or False
        )
        page._delete_all()
        assert len(bulk_calls) == 1
        assert len(bulk_calls[0]) == len(matches)
        assert all(os.path.isabs(path) for path in bulk_calls[0])
        assert set(bulk_calls[0]) == {item.path for item in matches}
        assert len(started) == 1  # 取消时不启动删除
        page._confirm_bulk_delete = lambda paths: True
        page._delete_all()
        assert len(started) == 2 and len(started[1]) == len(matches)
        checked += 1

        # 确认框文案：删除所有命中（N）+ 以下为文件列表，无冗余说明
        import app.pages.no_sound_folders as nsf

        captured: dict[str, object] = {}

        class _FakeBox:
            class Icon:
                Warning = "warning"

            class ButtonRole:
                AcceptRole = "accept"
                RejectRole = "reject"

            def __init__(self, parent):
                pass

            def setIcon(self, icon):
                pass

            def setWindowTitle(self, title):
                captured["title"] = title

            def setText(self, text):
                captured["text"] = text

            def setInformativeText(self, text):
                captured["informative"] = text

            def setDetailPaths(self, paths):
                captured["paths"] = paths

            def addButton(self, text, role):
                return object()

            def setDefaultButton(self, button):
                pass

            def exec(self):
                pass

            def clickedButton(self):
                return None

        original_box = nsf.QMessageBox
        nsf.QMessageBox = _FakeBox
        try:
            sample = [item.path for item in matches[:2]]
            assert not nsf.NoSoundFoldersPage._confirm_bulk_delete(page, sample)
            assert captured["title"] == "删除所有命中（2）"
            assert "text" not in captured
            assert "informative" not in captured
            assert captured["paths"] == sample
            captured.clear()
            assert (
                nsf.NoSoundFoldersPage._confirm_single_delete(page, sample[0])
                is None
            )
            assert captured["title"] == "确认删除"
            assert captured["text"] == sample[0]
            assert "informative" not in captured
        finally:
            nsf.QMessageBox = original_box
        checked += 1

        # 状态写入：跳过、删除成功、删除失败
        first = page._matches[0].path
        page._skip_current()
        assert page._states[first] == _SKIPPED
        assert page._current == 1
        assert page._table.item(0, 3).text() == _SKIPPED
        checked += 1

        second = page._matches[1].path
        third = page._matches[2].path
        page._on_delete_item(second, DeleteOutcome(True, "已移入回收站", ""))
        page._on_delete_item(third, DeleteOutcome(False, "", "文件被占用"))
        assert page._states[second] == "成功：已移入回收站"
        assert page._states[third] == "删除失败：文件被占用"
        assert page._table.item(1, 3).text() == "成功：已移入回收站"
        page._on_delete_done(1, 1)
        assert not page.is_busy()
        assert page._status.text().startswith("删除完成：成功 1，失败 1")
        checked += 1

        page.shutdown()
        app.processEvents()

    return checked


def main() -> int:
    core_count = core_checks()
    ui_count = ui_checks() if "--ui" in sys.argv else 0
    print(
        f"PASS: 核心断言 {core_count} 组"
        + (f"，离屏界面断言 {ui_count} 组" if ui_count else "（未启用 --ui）")
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

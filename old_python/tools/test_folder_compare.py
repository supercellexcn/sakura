"""「文件夹对比」纯断言自测。

默认只跑核心算法（不依赖 Qt）：

    py -3.12 tools/test_folder_compare.py

追加 ``--ui`` 会在离屏模式下追加界面断言（不截图、不打开窗口）：

    py -3.12 tools/test_folder_compare.py --ui
"""

from __future__ import annotations

import os
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from app.core.folder_compare import (  # noqa: E402
    MODE_COPY,
    MODE_MOVE,
    Comparison,
    Difference,
    compare_roots,
    fold_nested,
    scan_relative_dirs,
    transfer_folder,
    validate_roots,
)


def reference_missing(source: str, target: str) -> tuple[set[str], set[str]]:
    """参考脚本 findNotExists.py 的 find_missing_dirs，用于判定对照。"""
    def collect(root: str) -> set[str]:
        dirs: set[str] = set()
        for dirpath, _dirs, _files in os.walk(root):
            rel = os.path.relpath(dirpath, root)
            if rel != ".":
                dirs.add(rel)
        return dirs

    a = collect(source)
    b = collect(target)
    return a - b, b - a


def build_fixture(root: Path) -> tuple[Path, Path]:
    """A / B 各有独有目录、嵌套独有目录与同名共有目录。"""
    a = root / "A"
    b = root / "B"
    for path in (
        a / "RJ1" / "common",
        a / "RJ1" / "subA" / "deep",
        a / "onlyA",
        b / "RJ1" / "common",
        b / "RJ1" / "subB",
        b / "onlyB",
    ):
        path.mkdir(parents=True, exist_ok=True)
    # 文件不参与判定，只用于验证搬运时整棵目录一起走
    (a / "RJ1" / "common" / "a.flac").write_text("a", encoding="utf-8")
    (a / "RJ1" / "subA" / "deep" / "track.flac").write_text(
        "deep", encoding="utf-8"
    )
    (a / "onlyA" / "readme.txt").write_text("onlyA", encoding="utf-8")
    (b / "RJ1" / "common" / "b.flac").write_text("b", encoding="utf-8")
    (b / "onlyB" / "readme.txt").write_text("onlyB", encoding="utf-8")
    return a, b


def core_checks() -> int:
    checked = 0

    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)
        a, b = build_fixture(root)
        str_a, str_b = str(a), str(b)

        # 与参考脚本的扫描 / 差集判定逐项对照
        ref_a, ref_b = reference_missing(str_a, str_b)
        result = compare_roots(str_a, str_b)
        got_a = {item.relative for item in result.only_in("a")}
        got_b = {item.relative for item in result.only_in("b")}
        assert got_a == ref_a, (got_a, ref_a)
        assert got_b == ref_b, (got_b, ref_b)
        assert got_a == {
            os.path.join("RJ1", "subA"),
            os.path.join("RJ1", "subA", "deep"),
            "onlyA",
        }
        assert got_b == {os.path.join("RJ1", "subB"), "onlyB"}
        checked += 1

        # 根目录自身与文件都不进入结果
        assert "." not in {item.relative for item in result.differences}
        assert all(
            not item.relative.endswith(".flac")
            and not item.relative.endswith(".txt")
            for item in result.differences
        )
        assert scan_relative_dirs(str(root / "不存在")) == []
        checked += 1

        # 嵌套折叠：只搬最上层的差异目录
        assert fold_nested(got_a) == [
            "onlyA",
            os.path.join("RJ1", "subA"),
        ]
        folded = {
            item.relative
            for item in result.differences
            if item.folded
        }
        assert folded == {os.path.join("RJ1", "subA", "deep")}
        assert len(result.executable()) == 4
        checked += 1

        # 目标保持相对路径，方向与源 / 目标根对应
        by_relative = {
            (item.side, item.relative): item for item in result.differences
        }
        deep_a = by_relative[("a", os.path.join("RJ1", "subA"))]
        assert deep_a.source == str(a / "RJ1" / "subA")
        assert deep_a.target == str(b / "RJ1" / "subA")
        sub_b = by_relative[("b", os.path.join("RJ1", "subB"))]
        assert sub_b.source == str(b / "RJ1" / "subB")
        assert sub_b.target == str(a / "RJ1" / "subB")
        assert isinstance(deep_a, Difference) and isinstance(result, Comparison)
        # 确认框清单里的源 / 目标一律是绝对路径
        assert all(
            os.path.isabs(item.source) and os.path.isabs(item.target)
            for item in result.differences
        )
        checked += 1

        # Windows 大小写差异不产生假差异（os.walk 返回的大小写可能不同）
        (a / "RJ1" / "Upper").mkdir()
        (b / "RJ1" / "upper").mkdir()
        normalized = compare_roots(str_a, str_b)
        assert not any(
            item.relative.endswith(("Upper", "upper"))
            for item in normalized.differences
        )
        checked += 1

        # 根目录校验
        assert validate_roots("", str_b) is not None
        assert validate_roots(str_a, str(root / "不存在")) is not None
        assert validate_roots(str_a, str_a) is not None
        assert validate_roots(str_a, str(a / "RJ1")) is not None
        assert validate_roots(str_a, str_b) is None
        checked += 1

        # 非法相对路径 / 未知方式
        bad = transfer_folder(str_a, str_b, os.pardir + "/evil", MODE_MOVE)
        assert not bad.ok and bad.status == "失败：非法相对路径"
        assert bad.reason == "相对路径越界"
        bad = transfer_folder(str_a, str_b, str(a / "onlyA"), MODE_COPY)
        assert not bad.ok and bad.status == "失败：非法相对路径"
        bad = transfer_folder(str_a, str_b, "onlyA", "unknown")
        assert not bad.ok and "未知" in bad.status
        checked += 1

        # 复制：源保留、目标按相对路径落位、整棵目录一起复制
        copied = transfer_folder(str_a, str_b, "onlyA", MODE_COPY)
        assert copied.ok and copied.status == "已完成：已复制", copied
        assert (a / "onlyA" / "readme.txt").is_file()
        assert (b / "onlyA" / "readme.txt").read_text(encoding="utf-8") == "onlyA"
        again = transfer_folder(str_a, str_b, "onlyA", MODE_COPY)
        assert again.ok and again.status == "已跳过：目标已存在"
        checked += 1

        # 移动：源消失，重复执行不会误把目标当成源
        moved = transfer_folder(str_b, str_a, "onlyB", MODE_MOVE)
        assert moved.ok and moved.status == "已完成：已移动", moved
        assert not (b / "onlyB").exists()
        assert (a / "onlyB" / "readme.txt").is_file()
        again = transfer_folder(str_b, str_a, "onlyB", MODE_MOVE)
        assert not again.ok and "源文件夹已不存在" in again.status
        checked += 1

        # 嵌套相对路径：上级缺失时自动创建，内容完整
        nested = transfer_folder(
            str_a, str_b, os.path.join("RJ1", "subA"), MODE_COPY
        )
        assert nested.ok and nested.status == "已完成：已复制", nested
        assert (
            b / "RJ1" / "subA" / "deep" / "track.flac"
        ).read_text(encoding="utf-8") == "deep"
        checked += 1

        # 取消的扫描返回空结果，不写磁盘
        cancelled = compare_roots(str_a, str_b, cancelled=lambda: True)
        assert cancelled.differences == ()
        checked += 1

    return checked


def ui_checks() -> int:
    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

    from PySide6.QtCore import QCoreApplication, QSettings, Qt
    from PySide6.QtWidgets import (
        QApplication,
        QTableWidget,
    )

    QCoreApplication.setOrganizationName("sakura_selftest")
    QCoreApplication.setApplicationName("sakura_selftest")
    QSettings().remove("folder_compare/mode")
    QSettings().remove("folder_compare/root_a")
    QSettings().remove("folder_compare/root_b")
    app = QApplication.instance() or QApplication([])

    from app.pages import CATEGORIES  # noqa: F401
    from app.pages.folder_compare import (
        _NESTED,
        _PENDING,
        FolderComparePage,
    )
    from app.services import AppServices
    from app.theme import build_stylesheet
    from app.tokens import derive_theme
    from app.widgets import BusyButton, PathPicker, SegmentedControl

    checked = 0
    specs = [
        (category.key, spec)
        for category in CATEGORIES
        for spec in category.pages
    ]
    assert any(key == "file" and spec.key == "file.compare" for key, spec in specs)
    assert any(
        spec.title == "文件夹对比" and spec.factory is FolderComparePage
        for _key, spec in specs
    )
    checked += 1

    page = FolderComparePage(AppServices())
    assert len(page.findChildren(PathPicker)) == 2
    assert len(page.findChildren(SegmentedControl)) == 1
    assert len(page.findChildren(BusyButton)) == 2
    table = page.findChild(QTableWidget)
    assert table is not None
    assert table.columnCount() == 5
    assert not page.is_busy()
    checked += 1

    # 表格、输入框、分段控件都走全局 QSS 圆角规则
    sheet = build_stylesheet(derive_theme("night"))
    assert "QTableWidget {" in sheet
    table_rule = sheet.split("QTableWidget {", 1)[1].split("}", 1)[0]
    assert "border-radius" in table_rule
    checked += 1

    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)
        a, b = build_fixture(root)
        page._comparison = compare_roots(str(a), str(b))
        page._fill_table()
        assert table.rowCount() == len(page._comparison.differences)

        statuses = [
            table.item(row, 4).text() for row in range(table.rowCount())
        ]
        assert _NESTED in statuses and _PENDING in statuses

        # 表格只读，勾选由页面接管：点首列切换，点其它列不变
        first = next(
            row
            for row, diff in enumerate(page._comparison.differences)
            if not diff.folded
        )
        head = table.item(first, 0)
        assert head.checkState() == Qt.CheckState.Checked
        page._toggle_check(first, 1)
        assert head.checkState() == Qt.CheckState.Checked
        page._toggle_check(first, 0)
        assert head.checkState() == Qt.CheckState.Unchecked
        page._set_check_all(True)
        assert head.checkState() == Qt.CheckState.Checked

        assert page._collect_items("a") == [
            (row, diff)
            for row, diff in enumerate(page._comparison.differences)
            if diff.side == "a" and not diff.folded
        ]
        assert len(page._collect_items(None)) == 4
        page._set_check_all(False)
        assert page._collect_items(None) == []
        page._set_check_all(True)
        assert len(page._collect_items(None)) == 4
        page._refresh_metrics()
        checked += 1

        # 端到端：搬运线程真的执行复制、逐项回传结果并生成日志行
        from app.pages.folder_compare import _TransferWorker

        items = [
            (row, diff)
            for row, diff in enumerate(page._comparison.differences)
            if not diff.folded
        ]
        worker = _TransferWorker(str(a), str(b), MODE_COPY, items)
        seen: list[tuple[int, object]] = []
        summaries: list[tuple[int, int, int, list]] = []
        worker.item_done.connect(
            lambda row, outcome: seen.append((row, outcome))
        )
        worker.done.connect(
            lambda done_count, skipped, failed, lines: summaries.append(
                (done_count, skipped, failed, lines)
            )
        )
        worker.start()
        assert worker.wait(10000)
        app.processEvents()
        assert len(summaries) == 1
        done_count, skipped, failed, lines = summaries[0]
        assert (done_count, skipped, failed) == (len(items), 0, 0)
        assert len(seen) == len(items)
        assert all(getattr(outcome, "ok", False) for _row, outcome in seen)
        assert (b / "onlyA" / "readme.txt").is_file()
        assert (a / "onlyB" / "readme.txt").is_file()
        assert (
            b / "RJ1" / "subA" / "deep" / "track.flac"
        ).is_file()
        assert any("->" in line for line in lines)
        worker.deleteLater()
        app.processEvents()
        checked += 1

    page.shutdown()
    page.deleteLater()
    app.processEvents()
    return checked


def main() -> int:
    checked = core_checks()
    print(f"核心断言通过：{checked} 组")
    if "--ui" in sys.argv:
        checked += ui_checks()
        print(f"含界面断言共通过：{checked} 组")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

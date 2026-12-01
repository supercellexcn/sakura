"""重复图片查找的纯断言自测（不启动界面、不截图）。

运行：py -3.12 tools/test_image_duplicate.py
"""

from __future__ import annotations

import csv
import json
import shutil
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import numpy as np
from PIL import Image, ImageDraw

from app.core.image_duplicate import (
    HashCache,
    ImageInfo,
    ScanConfig,
    Thresholds,
    build_candidate_pairs,
    build_groups,
    build_report_rows,
    compute_hash,
    hash_distance,
    lowest_quality_index,
    delete_permanently,
    export_report,
    is_network_path,
    format_size,
    is_truly_duplicate,
    parse_extensions,
    remove_empty_dirs,
    run_scan,
)

_VALID_HASH = {
    "phash": "a" * 16,
    "dhash": "b" * 16,
    "whash": "c" * 16,
    "colorhash": "d" * 11,
    "width": 256,
    "height": 256,
    "filesize": 1234,
}


def _make_image(
    path: Path, seed: int, size=(256, 256), padding: int = 0
) -> Image.Image:
    rng = np.random.default_rng(seed)
    array = rng.integers(0, 256, (size[1], size[0], 3), dtype=np.uint8)
    image = Image.fromarray(array)
    draw = ImageDraw.Draw(image)
    draw.rectangle([20, 20, 120, 120], fill=(210, 30, 30))
    draw.ellipse([130, 130, 230, 230], outline=(20, 220, 20), width=8)
    if padding:
        # 同一张像素、更大的文件，用于验证「文件大小优先」的画质规则
        from PIL import PngImagePlugin

        info = PngImagePlugin.PngInfo()
        info.add_text("pad", "x" * padding)
        image.save(path, pnginfo=info)
    else:
        image.save(path)
    return image


def _test_helpers(root: Path) -> None:
    assert parse_extensions("jpg, png;.WEBP") == {
        ".jpg", ".png", ".webp"
    }
    assert parse_extensions("") == parse_extensions(
        ".jpg .jpeg .png .bmp .webp .tiff"
    )
    assert format_size(0) == "0 B"
    assert format_size(2048) == "2.0 KB"

    cache_path = root / "cache_test.json"
    cache = HashCache(str(cache_path), limit=2)
    cache.put("a", dict(_VALID_HASH))
    cache.put("b", dict(_VALID_HASH))
    cache.put("c", dict(_VALID_HASH))
    assert cache.save()
    reloaded = HashCache(str(cache_path), limit=2)
    reloaded.load()
    assert len(reloaded) == 2, len(reloaded)
    assert reloaded.get("b") is not None and reloaded.get("c") is not None
    assert reloaded.get("a") is None

    legacy = root / "legacy.json"
    legacy.write_text(
        json.dumps({"old_key": _VALID_HASH}), encoding="utf-8"
    )
    old = HashCache(str(legacy))
    old.load()
    assert old.get("old_key") == _VALID_HASH
    assert cache.clear()
    print("[OK] 工具函数 / 缓存原子写入 / LRU / 旧格式兼容")


def _test_network_helpers(root: Path) -> None:
    assert is_network_path(r"\\192.168.5.4\app\covers\a.jpg")
    assert is_network_path("//192.168.5.4/app/covers/a.jpg")
    assert is_network_path(r"\\?\UNC\192.168.5.4\app\covers\a.jpg")
    assert not is_network_path(r"C:\Windows\notepad.exe")

    target = root / "permanent_delete.txt"
    target.write_text("x", encoding="utf-8")
    ok, reason = delete_permanently(str(target))
    assert ok and not target.exists(), reason
    ok_again, _ = delete_permanently(str(target))
    assert not ok_again
    print("[OK] 网络位置识别（UNC / 扩展 UNC / 本地盘）/ 永久删除")


def _test_empty_dir_cleanup(root: Path) -> None:
    base = root / "empty_dirs"
    base.mkdir()
    # 清空后应被删除：叶子目录 + 随之变空的父目录
    deep = base / "album" / "day1"
    deep.mkdir(parents=True)
    leaf = deep / "a.jpg"
    leaf.write_text("x", encoding="utf-8")
    # 不能删除：目录里还有别的文件
    keep_dir = base / "album" / "day2"
    keep_dir.mkdir()
    (keep_dir / "b.jpg").write_text("x", encoding="utf-8")
    (keep_dir / "readme.txt").write_text("x", encoding="utf-8")
    # 不能删除：扫描根目录本身（即使变空）
    root_only = root / "root_only"
    root_only.mkdir()
    only = root_only / "c.jpg"
    only.write_text("x", encoding="utf-8")

    leaf.unlink()
    removed = remove_empty_dirs([str(leaf)], [str(base)])
    assert str(deep) in [str(Path(p)) for p in removed], removed
    assert not deep.exists()

    # day2 里还有别的文件，不能删
    target = keep_dir / "b.jpg"
    target.unlink()
    removed = remove_empty_dirs([str(target)], [str(base)])
    assert removed == [] and keep_dir.is_dir(), removed

    # 扫描根目录本身保留
    only.unlink()
    removed = remove_empty_dirs([str(only)], [str(root_only)])
    assert removed == [] and root_only.is_dir(), removed

    # 空目录会一直向上回溯，但停在扫描根目录
    nested = base / "album2" / "sub" / "sub2"
    nested.mkdir(parents=True)
    f = nested / "d.jpg"
    f.write_text("x", encoding="utf-8")
    f.unlink()
    removed = [str(Path(p)) for p in remove_empty_dirs([str(f)], [str(base)])]
    assert removed == [str(nested), str(nested.parent), str(nested.parent.parent)], removed
    assert (base / "album2").exists() is False and base.is_dir()
    # 没有根目录作边界时什么都不删
    assert remove_empty_dirs([str(f)], []) == []
    print("[OK] 清理后空文件夹删除（有其它文件 / 根目录不动）")


def _test_quality_rule() -> None:
    infos = {
        "small_high": ImageInfo("small_high", 1000, 1000, 100),
        "big_low": ImageInfo("big_low", 100, 100, 999),
        "same_mid": ImageInfo("same_mid", 500, 500, 999),
    }
    groups = build_groups(
        [
            ("small_high", "big_low", {}),
            ("big_low", "same_mid", {}),
        ],
        infos,
    )
    assert len(groups) == 1
    images = groups[0].images
    assert images[0].path == "same_mid"  # 同体积时分辨率高的在前
    assert images[-1].path == "small_high"
    assert groups[0].keep == 0
    assert lowest_quality_index(images) == len(images) - 1
    assert lowest_quality_index([]) == -1
    print("[OK] 画质规则：文件大小优先，相同比分辨率")


def _test_hash_tolerance() -> None:
    import random

    random.seed(7)
    base = int("fc17a5c8918b94ce", 16)
    hashes = []
    for _ in range(60):
        value = base
        for _ in range(random.randint(0, 4)):
            value ^= 1 << random.randrange(64)
        hashes.append(f"{value:016x}")
    for _ in range(10):
        hashes.append(f"{random.getrandbits(64):016x}")
    metas = {
        f"p{i}": {
            "phash": value,
            "dhash": "0" * 16,
            "whash": "0" * 16,
            "colorhash": "00000000000",
        }
        for i, value in enumerate(hashes)
    }
    # 分段索引的结果必须与暴力两两比较完全一致（不漏对、不多对）
    for tolerance in (1, 2, 3):
        expected = {
            tuple(sorted((f"p{i}", f"p{j}")))
            for i in range(len(hashes))
            for j in range(i + 1, len(hashes))
            if hash_distance(hashes[i], hashes[j]) <= tolerance
        }
        pairs, _, _ = build_candidate_pairs(metas, tolerance, 0)
        assert {tuple(sorted(pair)) for pair in pairs} == expected

    # 真实 0005.jpg 的哈希：容差 0 淘汰、容差 2 通过
    pair = {
        "a": {
            "phash": "fc17a5c8918b94ce",
            "dhash": "2323331131332312",
            "whash": "0" * 16,
            "colorhash": "0" * 11,
        },
        "b": {
            "phash": "fc37a4c8918b94ce",
            "dhash": "2323331133332316",
            "whash": "0" * 16,
            "colorhash": "0" * 11,
        },
    }
    assert hash_distance(pair["a"]["phash"], pair["b"]["phash"]) == 2
    assert hash_distance(pair["a"]["dhash"], pair["b"]["dhash"]) == 2
    assert build_candidate_pairs(pair, 0, 0)[0] == []
    assert build_candidate_pairs(pair, 1, 1)[0] == []
    assert len(build_candidate_pairs(pair, 2, 2)[0]) == 1

    # 真实 0043 / 0078：pHash、dHash 均为 0，差异落在 colorHash / wHash
    color_pair = {
        "a": {
            "phash": "d2eae195342bc31b",
            "dhash": "d4d999b5f4e8603c",
            "whash": "fffffd140e3c0000",
            "colorhash": "07c00000000",
        },
        "b": {
            "phash": "d2eae195342bc31b",
            "dhash": "d4d999b5f4e8603c",
            "whash": "fffffd140e3c0000",
            "colorhash": "07c00008000",
        },
    }
    w_pair = {
        "a": {
            "phash": "cd3962ca36b4e159",
            "dhash": "8df29270f0c2c2e4",
            "whash": "c0181e3e7efc7870",
            "colorhash": "1ae00000000",
        },
        "b": {
            "phash": "cd3962ca36b4e159",
            "dhash": "8df29270f0c2c2e4",
            "whash": "c0181e3e7ef8f870",
            "colorhash": "1ae00000000",
        },
    }
    assert build_candidate_pairs(color_pair, 2, 0)[0] == []
    assert len(build_candidate_pairs(color_pair, 2, 1)[0]) == 1
    assert build_candidate_pairs(w_pair, 2, 1)[0] == []
    assert len(build_candidate_pairs(w_pair, 2, 2)[0]) == 1
    print("[OK] 哈希容差：分段索引不漏对 / 0 退回精确分桶 / 覆盖 wHash·colorHash")


def _test_core(root: Path):
    pics = root / "pics"
    pics.mkdir()
    base = _make_image(pics / "base.png", 11)
    shutil.copyfile(pics / "base.png", pics / "copy.png")
    base.save(pics / "resaved.png")
    _make_image(pics / "other.png", 99)

    edited = base.copy()
    ImageDraw.Draw(edited).rectangle(
        [40, 40, 140, 140], fill=(255, 255, 255)
    )
    edited.save(pics / "edited.png")

    meta_a, _ = compute_hash(str(pics / "base.png"))
    meta_b, _ = compute_hash(str(pics / "copy.png"))
    meta_c, _ = compute_hash(str(pics / "other.png"))
    assert meta_a is not None and meta_b is not None and meta_c is not None
    assert meta_a == meta_b
    assert meta_a["phash"] != meta_c["phash"]

    ok, info = is_truly_duplicate(
        str(pics / "base.png"), str(pics / "copy.png"), Thresholds()
    )
    assert ok and info["mean_pass"] and info["min_pass"] and info["area_pass"]
    ok_bad, bad_info = is_truly_duplicate(
        str(pics / "base.png"), str(pics / "edited.png"), Thresholds()
    )
    assert not ok_bad
    assert not bad_info["area_pass"] and bad_info["max_area"] >= 80
    print("[OK] 哈希一致性 / SSIM 判重 / 局部大差异被排除")

    return pics, base


def _group_paths(result) -> list[set[str]]:
    return [
        {image.path for image in group.images} for group in result.groups
    ]


def _test_scan(root: Path, pics: Path, base: Image.Image) -> None:
    config = ScanConfig(
        folder_a=str(pics),
        workers=2,
        cache_path=str(root / "scan_cache.json"),
    )
    first = run_scan(config)
    assert first.error == "", first.error
    assert first.total_files == 5, first.total_files
    assert len(first.groups) == 1, len(first.groups)
    expected = {
        str(pics / "base.png"),
        str(pics / "copy.png"),
        str(pics / "resaved.png"),
    }
    assert _group_paths(first) == [expected], _group_paths(first)
    assert first.cache_hits == 0 and first.computed == 5
    # 单文件夹模式：按一级子目录统计，每张图片都能查到所属分组
    assert first.folder_scope == "subdirs"
    assert first.folder_stats and first.folder_stats[0].total == 5
    assert first.path_to_stat[str(pics / "base.png")] is not None
    # 三层漏斗：同桶候选对 >= 精筛候选对 >= 确认重复对 >= 重复组
    assert first.candidate_pairs >= 3
    assert (
        first.candidate_pairs
        >= first.filtered_pairs
        >= first.confirmed_pairs
        >= len(first.groups)
        >= 1
    ), (
        first.candidate_pairs,
        first.filtered_pairs,
        first.confirmed_pairs,
    )
    assert first.groups[0].keep == 0
    assert len(first.groups[0].duplicates()) == 2

    second = run_scan(config)
    assert second.error == ""
    assert second.cache_hits == 5 and second.computed == 0
    assert _group_paths(second) == _group_paths(first)
    print("[OK] 单文件夹查重 / 重复组 / 二次运行缓存全命中")

    one = run_scan(
        ScanConfig(
            folder_a=str(pics),
            workers=1,
            cache_path=str(root / "one.json"),
        )
    )
    four = run_scan(
        ScanConfig(
            folder_a=str(pics),
            workers=4,
            cache_path=str(root / "four.json"),
        )
    )
    assert _group_paths(one) == _group_paths(four) == [expected]
    print("[OK] 工作线程 1 / 4 结果一致")

    folder_b = root / "folder_b"
    folder_b.mkdir()
    base.save(folder_b / "base_in_b.png")
    paired = run_scan(
        ScanConfig(
            folder_a=str(pics),
            folder_b=str(folder_b),
            workers=3,
            cache_path=str(root / "paired.json"),
        )
    )
    assert paired.total_files == 6, paired.total_files
    assert len(paired.groups) == 1
    assert len(paired.groups[0].images) == 4, _group_paths(paired)
    # 两文件夹模式：包含关系结论可判断谁更像子集
    assert paired.folder_scope == "roots" and len(paired.folder_stats) == 2
    stat_a = next(
        s for s in paired.folder_stats if s.label.startswith("主")
    )
    stat_b = next(
        s for s in paired.folder_stats if s.label.startswith("对比")
    )
    assert stat_a.total == 5 and stat_a.duplicated == 3
    assert stat_b.total == 1 and stat_b.duplicated == 1
    assert "更像子集" in paired.folder_summary
    assert paired.path_to_stat[str(pics / "base.png")] is stat_a
    assert paired.path_to_stat[str(folder_b / "base_in_b.png")] is stat_b
    assert len(paired.folder_duplicates) == 2
    assert set(paired.folder_duplicates[stat_a.path]) == {
        str(pics / "base.png"),
        str(pics / "copy.png"),
        str(pics / "resaved.png"),
    }
    assert paired.folder_duplicates[stat_b.path] == [
        str(folder_b / "base_in_b.png")
    ]
    print("[OK] 文件夹包含关系统计与跨组重复清单")

    overlapped = run_scan(
        ScanConfig(
            folder_a=str(pics),
            folder_b=str(pics),
            workers=3,
            cache_path=str(root / "overlap.json"),
        )
    )
    assert overlapped.total_files == 5, overlapped.total_files
    print("[OK] 双文件夹查重 / 重复路径去重")

    non_recursive = run_scan(
        ScanConfig(
            folder_a=str(root),
            recursive=False,
            workers=2,
            cache_path=str(root / "flat.json"),
        )
    )
    assert non_recursive.total_files == 0
    print("[OK] 不递归时只扫描当前目录")

    cancel_cache = root / "cancel.json"
    counter = {"checks": 0}

    def is_cancelled() -> bool:
        counter["checks"] += 1
        return counter["checks"] >= 3

    stopped = run_scan(
        ScanConfig(
            folder_a=str(pics),
            workers=1,
            cache_path=str(cancel_cache),
        ),
        is_cancelled=is_cancelled,
    )
    assert stopped.cancelled and not stopped.groups
    partial = HashCache(str(cancel_cache))
    partial.load()
    assert len(partial) >= 1, len(partial)
    print("[OK] 中途停止 / 已算哈希仍写入缓存")

    csv_path = root / "report.csv"
    json_path = root / "report.json"
    assert export_report(first.groups, str(csv_path))
    assert export_report(first.groups, str(json_path))
    with csv_path.open("r", encoding="utf-8-sig", newline="") as handle:
        rows = list(csv.DictReader(handle))
    payload = json.loads(json_path.read_text(encoding="utf-8"))
    assert len(rows) == len(build_report_rows(first.groups)) == 3
    assert payload["groups"] == 1 and len(payload["items"]) == 3
    assert sum(1 for row in rows if row["role"] == "保留") == 1
    print("[OK] CSV / JSON 报告导出")


def _ui_checks() -> int:
    """离屏界面断言：文字、完整路径、缩略图尺寸与查看器交互。"""
    import os
    import warnings

    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
    warnings.filterwarnings("ignore", category=DeprecationWarning)

    from PySide6.QtCore import (
        QEvent,
        QEventLoop,
        QPointF,
        QSettings,
        Qt,
        QTimer,
    )
    from PySide6.QtGui import QMouseEvent, QPixmap
    from PySide6.QtWidgets import QApplication, QLabel

    with tempfile.TemporaryDirectory(prefix="sakura_dup_ui_") as temp:
        root = Path(temp)
        QSettings.setDefaultFormat(QSettings.Format.IniFormat)
        QSettings.setPath(
            QSettings.Format.IniFormat,
            QSettings.Scope.UserScope,
            str(root / "settings"),
        )
        app = QApplication([])
        app.setApplicationName("sakura_test")
        app.setOrganizationName("sakura_test")

        base_dir = root / "很长的目录名称用来验证路径完整显示"
        dir_a = base_dir / "A_主目录"
        dir_b = base_dir / "B_对比目录"
        dir_c = base_dir / "C_另一组"
        dir_d = base_dir / "D_另一组对比"
        for directory in (dir_a, dir_b, dir_c, dir_d):
            directory.mkdir(parents=True)
        # 每组两张像素相同、文件大小不同：验证「文件大小优先」的画质规则
        image_a = _make_image(
            dir_a / "图片名称也很长_a.png", 21, padding=6000
        )
        image_a.save(dir_b / "图片名称也很长_b.png")
        image_c = _make_image(
            dir_c / "另一组图片_c.png", 33, padding=6000
        )
        image_c.save(dir_d / "另一组图片_d.png")

        from app.pages.image_duplicate import ImageDuplicatePage
        from app.pages.image_viewer import ImageViewerDialog
        from app.services import AppServices

        services = AppServices()
        ui_logs: list = []
        services.log_action = lambda *args, **kwargs: ui_logs.append(args)
        page = ImageDuplicatePage(services)
        page._cache_path = str(root / "cache.json")
        page._dir_a.set_path(str(base_dir))
        page._start()

        loop = QEventLoop()
        page._worker.finished.connect(loop.quit)
        QTimer.singleShot(30000, loop.quit)
        loop.exec()
        app.processEvents()
        assert not page._result.error, page._result.error
        assert len(page._groups) == 2
        assert page._result.folder_scope == "subdirs"
        assert len(page._result.folder_duplicates) == 4

        # 完成提示写清三层漏斗
        completion = page._status.text()
        assert "第一层同桶" in completion
        assert "第二层精筛" in completion
        assert "第三层确认" in completion
        # 进度数字精确、无省略号
        page._on_stage("计算哈希", 639, 1654)
        assert page._status.text() == "计算哈希：639/1654"
        assert "…" not in page._status.text()
        assert page._export_button.text() == "导出结果"
        print("[UI OK] 三层漏斗提示 / 进度数字精确 / 按钮文字无省略号")

        page._open_preview(0)
        # 预览构建是延迟到下一轮事件循环的（按钮先转圈）
        assert page._preview_button.is_busy
        assert page._preview_button.text() == ""
        app.processEvents()
        assert not page._preview_button.is_busy
        assert page._preview_button.text() == "预览报告"
        window = page._preview
        assert window is not None
        assert window.isWindow() and window.parentWidget() is None
        # 独立顶层窗口必须有原生最小化 / 最大化 / 关闭按钮，否则最小化会
        # 退化成没有客户区的标题栏残影
        flags = window.windowFlags()
        for flag in (
            Qt.WindowType.WindowMinimizeButtonHint,
            Qt.WindowType.WindowMaximizeButtonHint,
            Qt.WindowType.WindowCloseButtonHint,
            Qt.WindowType.WindowTitleHint,
        ):
            assert flags & flag, flag
        assert window._export_button.text() == "导出结果"
        assert window._trash_current.text() == "清理当前组"
        assert window._trash_low.text() == "删除画质较低的一组"
        assert window._trash_all.text() == "清理全部组"
        for button in (
            window._export_button,
            window._trash_current,
            window._trash_low,
            window._trash_all,
        ):
            assert button.minimumWidth() >= button.sizeHint().width()
        # 卡片路径必须换行完整显示，而不是中间省略
        for card in window._cards:
            labels = [
                label
                for label in card.findChildren(QLabel)
                if label.text() == card.image.path
            ]
            assert labels and labels[0].wordWrap()
        # 列表 44px 图标不得污染卡片缩略图
        for card in window._cards:
            pixmap = card.image_label.pixmap()
            assert not pixmap.isNull() and pixmap.width() >= 200, (
                pixmap.width()
            )
        print("[UI OK] 按钮完整显示 / 路径不省略 / 缩略图尺寸正确")

        # 状态标签必须是圆角（四角不填充背景色）
        badge = window._cards[0].badge
        badge_image = badge.grab().toImage()
        bw, bh = badge_image.width(), badge_image.height()
        badge_bg = badge_image.pixelColor(bw // 2, 3)
        assert all(
            badge_image.pixelColor(x, y).name() != badge_bg.name()
            or badge_image.pixelColor(x, y).alpha() != badge_bg.alpha()
            for x, y in ((1, 1), (bw - 2, 1), (1, bh - 2), (bw - 2, bh - 2))
        )
        print("[UI OK] 建议保留 / 重复图片标签为圆角")

        # 顶部说明已移除；卡片保留按钮换成按文件夹清理按钮
        assert not hasattr(window, "_folder_summary")
        assert all(
            hasattr(card, "folder_button")
            and not hasattr(card, "keep_button")
            for card in window._cards
        )
        assert any(
            "张图片 /" in label.text() and "张存在于" in label.text()
            for card in window._cards
            for label in card.findChildren(QLabel)
        )
        print("[UI OK] 顶部说明移除 / 按钮替换 / 卡片统计保留")

        # 整组对比查看器：所有图片 + 缩放 / 拖动联动
        group_paths = [card.image.path for card in window._cards]
        viewer = ImageViewerDialog(
            group_paths,
            [
                "建议保留" if i == 0 else f"重复图片 {i}"
                for i in range(len(group_paths))
            ],
            [QPixmap()] * len(group_paths),
            window,
        )
        viewer.show()
        app.processEvents()
        assert len(viewer._views) == len(group_paths) >= 2
        assert all(not view._pixmap.isNull() for view in viewer._views)
        assert all(
            view.display_rect().width() <= view.width() + 1
            for view in viewer._views
        )
        assert any(
            label.text() == group_paths[0] and label.wordWrap()
            for label in viewer.findChildren(QLabel)
        )
        viewer.set_factor(2.0)
        assert viewer._zoom_value.text() == "200%"
        assert all(abs(view._factor - 2.0) < 1e-6 for view in viewer._views)

        first_view = viewer._views[0]
        events = (
            QMouseEvent(
                QEvent.Type.MouseButtonPress,
                QPointF(100, 100),
                Qt.MouseButton.LeftButton,
                Qt.MouseButton.LeftButton,
                Qt.KeyboardModifier.NoModifier,
            ),
            QMouseEvent(
                QEvent.Type.MouseMove,
                QPointF(150, 130),
                Qt.MouseButton.NoButton,
                Qt.MouseButton.LeftButton,
                Qt.KeyboardModifier.NoModifier,
            ),
            QMouseEvent(
                QEvent.Type.MouseButtonRelease,
                QPointF(150, 130),
                Qt.MouseButton.LeftButton,
                Qt.MouseButton.NoButton,
                Qt.KeyboardModifier.NoModifier,
            ),
        )
        for event in events:
            app.sendEvent(first_view, event)
        assert all(
            abs(view._offset.x() - 50) < 1e-6
            and abs(view._offset.y() - 30) < 1e-6
            for view in viewer._views
        )
        viewer.fit()
        assert viewer._factor == 1.0 and viewer._offset.x() == 0
        viewer.close()
        print("[UI OK] 整组多图对比 / 缩放与拖动联动 / 完整路径")

        # 预览窗口的「查看大图」入口必须传整组路径，而不是单张
        import app.pages.image_duplicate_preview as preview_module

        captured: dict = {}

        class FakeViewer:
            def __init__(self, paths, roles, fallbacks, parent):
                captured["paths"] = list(paths)
                captured["roles"] = list(roles)

            def exec(self):
                return 0

        original_viewer = preview_module.ImageViewerDialog
        preview_module.ImageViewerDialog = FakeViewer
        window._open_viewer(group_paths[0])
        preview_module.ImageViewerDialog = original_viewer
        assert captured["paths"] == group_paths
        assert captured["roles"][0] == "建议保留"
        print("[UI OK] 查看大图入口传入整组图片")

        class FakeBox:
            last = None
            Icon = type("I", (), {"Warning": "warning"})
            ButtonRole = type(
                "B", (), {"AcceptRole": "accept", "RejectRole": "reject"}
            )

            def __init__(self, parent=None):
                FakeBox.last = self
                self.title = self.text = self.info = ""
                self._clicked = None

            def setIcon(self, value):
                pass

            def setWindowTitle(self, value):
                self.title = value

            def setText(self, value):
                self.text = value

            def setInformativeText(self, value):
                self.info = value

            def addButton(self, label, role):
                button = object()
                if role == "accept":
                    self._yes = button
                else:
                    self._no = button
                return button

            def setDefaultButton(self, button):
                pass

            def exec(self):
                self._clicked = self._yes

            def clickedButton(self):
                return self._clicked

        preview_module.QMessageBox = FakeBox

        # 互斥「删除」单选：默认选画质较低（文件较小）那张
        cards = window._cards
        assert all(
            card.delete_check.text() == "删除"
            and card.delete_check.isEnabled()
            for card in cards
        )
        assert sum(1 for card in cards if card.delete_check.isChecked()) == 1
        default_checked = next(
            card for card in cards if card.delete_check.isChecked()
        )
        assert Path(default_checked.image.path).name.endswith(
            ("_b.png", "_d.png")
        )
        other = next(
            card for card in cards if not card.delete_check.isChecked()
        )
        other.delete_check.click()
        app.processEvents()
        assert other.delete_check.isChecked()
        assert sum(1 for card in cards if card.delete_check.isChecked()) == 1
        assert window._collect_targets(False) == [other.image.path]
        assert len(window._collect_targets(True)) == 2
        print("[UI OK] 互斥删除单选 / 默认选画质较低 / 每组各删 1 张")

        # 「删除画质较低的一组」按文件大小优先选目标（不真删）
        captured_cleanup: dict = {}
        original_cleanup = window._execute_cleanup

        def fake_cleanup(targets, context=""):
            captured_cleanup["targets"] = list(targets)
            captured_cleanup["context"] = context

        window._execute_cleanup = fake_cleanup
        window._trash_low.click()
        window._execute_cleanup = original_cleanup
        assert len(captured_cleanup["targets"]) == 2
        assert all(
            Path(path).name.endswith(("_b.png", "_d.png"))
            for path in captured_cleanup["targets"]
        )
        assert "文件大小优先" in captured_cleanup["context"]
        print("[UI OK] 删除画质较低的一组：按文件大小优先选目标")

        # 按文件夹批量清理：删本文件夹已在对面存在的图片，保留对面
        group_index = next(
            (
                index
                for index, group in enumerate(window._groups)
                if any(str(dir_a) in image.path for image in group.images)
            ),
            None,
        )
        assert group_index is not None
        window.select_group(group_index)
        card_a = next(
            card
            for card in window._cards
            if str(dir_a) in card.image.path
        )
        assert card_a.folder_button.text() == "删除此文件夹中所有已存在的"
        card_a.folder_button.click()
        app.processEvents()
        assert not (dir_a / "图片名称也很长_a.png").exists()
        assert (dir_b / "图片名称也很长_b.png").exists()
        assert (dir_c / "另一组图片_c.png").exists()
        assert (dir_d / "另一组图片_d.png").exists()
        assert len(window._groups) == 1
        assert page._table.rowCount() == 1  # 删除后不成立的组已剔除
        assert any("已移入回收站" in str(entry) for entry in ui_logs)
        assert "文件夹" in FakeBox.last.text
        assert "已在对面文件夹存在" in FakeBox.last.text
        # 清理后完全变空的文件夹一起删除，扫描根目录保留
        assert not dir_a.exists(), "空文件夹未被删除"
        assert base_dir.is_dir()
        assert "顺带删除 1 个已清空的文件夹" in window._footer.text()
        assert any("已删除空文件夹" in str(entry) for entry in ui_logs)
        print("[UI OK] 按文件夹批量清理 / 保留对面 / 失效组剔除 / 空文件夹删除")

        # 网络位置：显著警告 + 直接永久删除 + 日志区分
        preview_module.is_network_path = lambda path: True
        network_targets = window._collect_targets(False)
        assert network_targets
        window._trash(False)
        app.processEvents()
        assert "永久删除" in FakeBox.last.title
        assert "无法恢复" in FakeBox.last.text
        assert "⚠️" in FakeBox.last.info
        assert all(not Path(p).exists() for p in network_targets)
        assert any("已永久删除" in str(entry) for entry in ui_logs)
        assert page._table.rowCount() == 0
        assert len(window._groups) == 0
        print("[UI OK] 网络位置永久删除 / 结果表同步清空")

        # 高级判定阈值输入框不响应滚轮
        from PySide6.QtCore import QPoint
        from PySide6.QtGui import QWheelEvent

        before = page._thr_mean.value()
        wheel = QWheelEvent(
            QPointF(5, 5),
            QPointF(5, 5),
            QPoint(0, 0),
            QPoint(0, 120),
            Qt.MouseButton.NoButton,
            Qt.KeyboardModifier.NoModifier,
            Qt.ScrollPhase.NoScrollPhase,
            False,
        )
        app.sendEvent(page._thr_mean, wheel)
        assert page._thr_mean.value() == before
        print("[UI OK] 高级阈值输入框不响应鼠标滚轮")

        assert page._thr_phash.value() == 2
        assert page._thr_dhash.value() == 2
        page._thr_phash.setValue(0)
        page._thr_dhash.setValue(0)
        config = page._build_config()
        assert config.thresholds.phash_tolerance == 0
        assert config.thresholds.fine_tolerance == 0
        page._on_restore_defaults()
        assert page._thr_phash.value() == 2
        assert page._thr_dhash.value() == 2
        print("[UI OK] 哈希容差输入框 / 配置透传 / 恢复默认")

        page.shutdown()
    print("UI ALL PASS")
    return 0


def main() -> int:
    with tempfile.TemporaryDirectory(prefix="sakura_dup_test_") as temp:
        root = Path(temp)
        _test_helpers(root)
        _test_network_helpers(root)
        _test_empty_dir_cleanup(root)
        _test_quality_rule()
        _test_hash_tolerance()
        pics, base = _test_core(root)
        _test_scan(root, pics, base)
    print("ALL PASS")
    return 0


if __name__ == "__main__":
    if "--ui" in sys.argv:
        raise SystemExit(_ui_checks())
    raise SystemExit(main())

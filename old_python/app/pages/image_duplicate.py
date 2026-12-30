"""图片：重复图片查找。

支持单个文件夹内查重（第二个文件夹留空）或跨两个文件夹比对；
哈希缓存、可配置并发工作线程、三层判定阈值，以及应用内独立预览窗口。
"""

from __future__ import annotations

import os
from pathlib import Path

from PySide6.QtCore import (
    QSettings,
    QStandardPaths,
    Qt,
    QThread,
    QTimer,
    QUrl,
    Signal,
)
from PySide6.QtGui import QDesktopServices
from PySide6.QtWidgets import (
    QApplication,
    QFileDialog,
    QGridLayout,
    QHBoxLayout,
    QHeaderView,
    QLabel,
    QLineEdit,
    QMenu,
    QProgressBar,
    QTableWidget,
    QTableWidgetItem,
    QVBoxLayout,
    QWidget,
)

from ..core.image_duplicate import (
    CACHE_FILENAME,
    DEFAULT_EXTENSIONS_TEXT,
    DuplicateGroup,
    HashCache,
    ScanConfig,
    ScanResult,
    Thresholds,
    export_report,
    parse_extensions,
    run_scan,
)
from ..message_box import QMessageBox
from ..services import AppServices
from ..widgets import (
    BusyButton,
    CheckBox,
    ElidedLabel,
    PathPicker,
    SpinBox,
    configure_table,
    field,
    secondary_button,
    status_label,
)
from .base import BasePage, stop_worker
from .image_duplicate_preview import DuplicatePreviewWindow

_PREFIX = "image.duplicate/"


def _default_cache_path() -> str:
    base = QStandardPaths.writableLocation(
        QStandardPaths.StandardLocation.AppLocalDataLocation
    )
    root = Path(base) if base else Path.home() / "sakura"
    return str(root / "cache" / CACHE_FILENAME)


class _ScanWorker(QThread):
    """后台扫描线程：把核心流水线的回调转成 Qt 信号。"""

    stage = Signal(str, int, int)
    scanned = Signal(object)

    def __init__(self, config: ScanConfig, parent: QWidget | None = None):
        super().__init__(parent)
        self._config = config
        self._cancelled = False

    def cancel(self) -> None:
        self._cancelled = True

    def run(self) -> None:
        result = run_scan(
            self._config,
            on_stage=lambda name, done, total: self.stage.emit(
                name, done, total
            ),
            is_cancelled=lambda: self._cancelled,
        )
        self.scanned.emit(result)


class ImageDuplicatePage(BasePage):
    def __init__(
        self,
        services: AppServices,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._services = services
        self._settings = QSettings()
        self._worker: _ScanWorker | None = None
        self._result: ScanResult | None = None
        self._groups: list = []
        self._group_status: list[str] = []
        self._trashed: set[str] = set()
        self._preview: DuplicatePreviewWindow | None = None
        self._cache_path = _default_cache_path()
        self._stop_requested = False

        self._build_scope_card()
        self._build_settings_card()
        self._metrics = self.add_metric_row(
            (
                ("图片数", "0"),
                ("缓存命中", "0"),
                ("同桶候选对", "0"),
                ("精筛候选对", "0"),
                ("重复组", "0"),
            )
        )
        self._build_progress()
        self._build_result_card()
        self._load_settings()
        self._refresh_cache_info()
        self._set_running(False)

    # ---------------- 界面 ----------------
    def _build_scope_card(self) -> None:
        body = self.add_card(
            "扫描范围",
            "主文件夹必填；第二个文件夹留空时只在主文件夹内查重。"
        )

        self._dir_a = PathPicker("选择要查重的文件夹（必填）", "dir")
        body.addWidget(field("主文件夹", self._dir_a))

        self._dir_b = PathPicker("可选：对比文件夹，留空即单文件夹查重", "dir")
        body.addWidget(field("对比文件夹（可选）", self._dir_b))

        options = QHBoxLayout()
        options.setSpacing(12)
        self._recursive = CheckBox("包含子文件夹")
        self._recursive.setChecked(True)
        options.addWidget(self._recursive)

        extension_box = QVBoxLayout()
        extension_box.setSpacing(4)
        ext_label = QLabel("图片扩展名（空格或逗号分隔）")
        ext_label.setObjectName("fieldLabel")
        self._extensions = QLineEdit(DEFAULT_EXTENSIONS_TEXT)
        self._extensions.setToolTip(
            "留空时使用默认集合；多写或少写都会影响扫描范围。"
        )
        extension_box.addWidget(ext_label)
        extension_box.addWidget(self._extensions)
        options.addLayout(extension_box, 1)
        body.addLayout(options)

    def _build_settings_card(self) -> None:
        body = self.add_card("性能与判定")

        first = QHBoxLayout()
        first.setSpacing(10)
        self._workers = SpinBox()
        self._workers.setRange(1, 32)
        self._workers.setValue(min(8, max(1, os.cpu_count() or 4)))
        self._workers.setToolTip(
            "同时计算哈希 / 校验候选对的工作线程数，改动会自动保存。"
        )
        self._use_cache = CheckBox("使用哈希缓存")
        self._use_cache.setChecked(True)
        self._clear_cache = secondary_button("清空缓存")
        self._clear_cache.clicked.connect(self._on_clear_cache)
        first.addWidget(field("工作线程数", self._workers))
        first.addWidget(self._use_cache)
        first.addWidget(self._clear_cache)
        first.addStretch(1)
        body.addLayout(first)

        self._cache_info = ElidedLabel()
        self._cache_info.set_full_text(self._cache_path)
        body.addWidget(self._cache_info)

        self._advanced_button = secondary_button("高级判定阈值  ▸")
        self._advanced_button.setCheckable(True)
        self._advanced_button.toggled.connect(self._on_advanced_toggled)
        body.addWidget(self._advanced_button)

        self._advanced = QWidget()
        grid = QGridLayout(self._advanced)
        grid.setContentsMargins(0, 0, 0, 0)
        grid.setHorizontalSpacing(12)
        grid.setVerticalSpacing(8)

        self._thr_mean = SpinBox()
        self._thr_mean.setRange(50, 100)
        self._thr_mean.setValue(99)
        self._thr_mean.setSuffix(" %")
        self._thr_min = SpinBox()
        self._thr_min.setRange(0, 100)
        self._thr_min.setValue(85)
        self._thr_min.setSuffix(" %")
        self._thr_area = SpinBox()
        self._thr_area.setRange(0, 100_000)
        self._thr_area.setValue(80)
        self._thr_area.setSuffix(" px")
        self._thr_pixel = SpinBox()
        self._thr_pixel.setRange(0, 255)
        self._thr_pixel.setValue(10)
        self._thr_phash = SpinBox()
        self._thr_phash.setRange(0, 7)
        self._thr_phash.setValue(2)
        self._thr_phash.setSuffix(" 位")
        self._thr_dhash = SpinBox()
        self._thr_dhash.setRange(0, 7)
        self._thr_dhash.setValue(2)
        self._thr_dhash.setSuffix(" 位")
        self._restore_defaults = secondary_button("恢复默认")
        self._restore_defaults.clicked.connect(self._on_restore_defaults)

        entries = (
            ("平均 SSIM ≥", self._thr_mean, 0, 0),
            ("局部最小 SSIM ≥", self._thr_min, 0, 2),
            ("最大差异区域 <", self._thr_area, 1, 0),
            ("像素灰度差 >", self._thr_pixel, 1, 2),
            ("pHash 容差 ≤", self._thr_phash, 2, 0),
            ("精细哈希容差 ≤", self._thr_dhash, 2, 2),
        )
        for label_text, widget, row, column in entries:
            label = QLabel(label_text)
            label.setObjectName("fieldLabel")
            grid.addWidget(label, row, column)
            grid.addWidget(widget, row, column + 1)
        grid.addWidget(self._restore_defaults, 3, 0, 1, 4)
        tolerance_hint = QLabel(
            "容差 0 = 哈希必须完全相等（与参考脚本一致）；精细哈希容差同时"
            "作用于 dHash / wHash / colorHash，调大可找出 JPEG 重存等轻微"
            "差异，最终仍由第三层 SSIM 严格把关。"
        )
        tolerance_hint.setObjectName("cardHint")
        tolerance_hint.setWordWrap(True)
        grid.addWidget(tolerance_hint, 4, 0, 1, 4)
        self._advanced.setVisible(False)
        body.addWidget(self._advanced)

        actions = QHBoxLayout()
        actions.setSpacing(8)
        self._start_button = BusyButton("开始查找")
        self._start_button.setObjectName("primaryButton")
        self._start_button.clicked.connect(self._start)
        self._stop_button = secondary_button("停止")
        self._stop_button.setEnabled(False)
        self._stop_button.clicked.connect(self._stop)
        self._preview_button = BusyButton("预览报告")
        self._preview_button.setObjectName("secondaryButton")
        self._preview_button.setEnabled(False)
        self._preview_button.clicked.connect(lambda: self._open_preview(0))
        self._export_button = secondary_button("导出结果")
        self._export_button.setEnabled(False)
        self._export_button.clicked.connect(self._export)
        for button in (
            self._start_button,
            self._stop_button,
            self._preview_button,
            self._export_button,
        ):
            actions.addWidget(button)
        actions.addStretch(1)
        body.addLayout(actions)

    def _build_progress(self) -> None:
        box = QWidget()
        layout = QVBoxLayout(box)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(6)
        self._progress = QProgressBar()
        self._progress.setRange(0, 1)
        self._progress.setValue(0)
        self._progress.setTextVisible(False)
        self._status = status_label(
            "选择主文件夹后点击「开始查找」；结果可导出或在应用内预览。"
        )
        layout.addWidget(self._progress)
        layout.addWidget(self._status)
        self.add_widget(box)

    def _build_result_card(self) -> None:
        body = self.add_card("重复图片", expand=True)
        self._table = QTableWidget(0, 6)
        self._table.setHorizontalHeaderLabels(
            [
                "组",
                "建议保留",
                "重复图片",
                "平均 SSIM",
                "局部最小 SSIM",
                "状态",
            ]
        )
        configure_table(self._table)
        header = self._table.horizontalHeader()
        header.setSectionResizeMode(0, QHeaderView.ResizeMode.ResizeToContents)
        header.setSectionResizeMode(1, QHeaderView.ResizeMode.Stretch)
        header.setSectionResizeMode(2, QHeaderView.ResizeMode.Stretch)
        header.setSectionResizeMode(3, QHeaderView.ResizeMode.ResizeToContents)
        header.setSectionResizeMode(4, QHeaderView.ResizeMode.ResizeToContents)
        header.setSectionResizeMode(5, QHeaderView.ResizeMode.ResizeToContents)
        self._table.setMinimumHeight(240)
        self._table.doubleClicked.connect(
            lambda index: self._open_preview(index.row())
        )
        self._table.setContextMenuPolicy(
            Qt.ContextMenuPolicy.CustomContextMenu
        )
        self._table.customContextMenuRequested.connect(self._on_table_menu)
        body.addWidget(self._table)

    # ---------------- 设置持久化 ----------------
    def _load_settings(self) -> None:
        settings = self._settings
        self._dir_a.set_path(str(settings.value(_PREFIX + "dir_a", "") or ""))
        self._dir_b.set_path(str(settings.value(_PREFIX + "dir_b", "") or ""))
        self._recursive.setChecked(
            bool(settings.value(_PREFIX + "recursive", True, type=bool))
        )
        self._extensions.setText(
            str(
                settings.value(
                    _PREFIX + "extensions", DEFAULT_EXTENSIONS_TEXT
                )
                or DEFAULT_EXTENSIONS_TEXT
            )
        )
        self._workers.setValue(
            int(settings.value(_PREFIX + "workers", self._workers.value(), type=int))
        )
        self._use_cache.setChecked(
            bool(settings.value(_PREFIX + "use_cache", True, type=bool))
        )
        self._thr_mean.setValue(
            int(settings.value(_PREFIX + "thr_mean", 99, type=int))
        )
        self._thr_min.setValue(
            int(settings.value(_PREFIX + "thr_min", 85, type=int))
        )
        self._thr_area.setValue(
            int(settings.value(_PREFIX + "thr_area", 80, type=int))
        )
        self._thr_pixel.setValue(
            int(settings.value(_PREFIX + "thr_pixel", 10, type=int))
        )
        self._thr_phash.setValue(
            int(settings.value(_PREFIX + "thr_phash", 2, type=int))
        )
        self._thr_dhash.setValue(
            int(settings.value(_PREFIX + "thr_dhash", 2, type=int))
        )

    def _save_settings(self) -> None:
        settings = self._settings
        settings.setValue(_PREFIX + "dir_a", self._dir_a.path())
        settings.setValue(_PREFIX + "dir_b", self._dir_b.path())
        settings.setValue(_PREFIX + "recursive", self._recursive.isChecked())
        settings.setValue(_PREFIX + "extensions", self._extensions.text())
        settings.setValue(_PREFIX + "workers", self._workers.value())
        settings.setValue(_PREFIX + "use_cache", self._use_cache.isChecked())
        settings.setValue(_PREFIX + "thr_mean", self._thr_mean.value())
        settings.setValue(_PREFIX + "thr_min", self._thr_min.value())
        settings.setValue(_PREFIX + "thr_area", self._thr_area.value())
        settings.setValue(_PREFIX + "thr_pixel", self._thr_pixel.value())
        settings.setValue(_PREFIX + "thr_phash", self._thr_phash.value())
        settings.setValue(_PREFIX + "thr_dhash", self._thr_dhash.value())

    def _build_config(self) -> ScanConfig:
        return ScanConfig(
            folder_a=self._dir_a.path(),
            folder_b=self._dir_b.path(),
            recursive=self._recursive.isChecked(),
            extensions=parse_extensions(self._extensions.text()),
            workers=self._workers.value(),
            use_cache=self._use_cache.isChecked(),
            cache_path=self._cache_path,
            thresholds=Thresholds(
                ssim_mean=self._thr_mean.value() / 100.0,
                ssim_min=self._thr_min.value() / 100.0,
                local_pixel=self._thr_pixel.value(),
                local_min_area=self._thr_area.value(),
                phash_tolerance=self._thr_phash.value(),
                fine_tolerance=self._thr_dhash.value(),
            ),
        )

    # ---------------- 任务状态 ----------------
    def is_busy(self) -> bool:
        return self._worker is not None and self._worker.isRunning()

    def shutdown(self) -> None:
        stop_worker(self._worker, 15000)
        if self._preview is not None:
            self._preview.close()
            self._preview = None

    # ---------------- 交互 ----------------
    def _on_advanced_toggled(self, checked: bool) -> None:
        self._advanced.setVisible(checked)
        self._advanced_button.setText(
            "高级判定阈值  ▾" if checked else "高级判定阈值  ▸"
        )

    def _on_restore_defaults(self) -> None:
        self._thr_mean.setValue(99)
        self._thr_min.setValue(85)
        self._thr_area.setValue(80)
        self._thr_pixel.setValue(10)
        self._thr_phash.setValue(2)
        self._thr_dhash.setValue(2)
        self._status.setText("已恢复默认判定阈值。")

    def _refresh_cache_info(self) -> None:
        cache = HashCache(self._cache_path)
        cache.load()
        self._cache_info.set_full_text(
            f"缓存：{len(cache)} 条 · {self._cache_path}"
        )

    def _on_clear_cache(self) -> None:
        box = QMessageBox(self)
        box.setIcon(QMessageBox.Icon.Question)
        box.setWindowTitle("清空哈希缓存")
        box.setText("确定要清空本机保存的哈希缓存吗？")
        box.setInformativeText(
            "只会删除缓存文件，不会改动任何图片；下次查找会重新计算全部哈希。"
        )
        yes = box.addButton("清空", QMessageBox.ButtonRole.AcceptRole)
        no = box.addButton("取消", QMessageBox.ButtonRole.RejectRole)
        box.setDefaultButton(no)
        box.exec()
        if box.clickedButton() is not yes:
            return
        ok = HashCache(self._cache_path).clear()
        self._refresh_cache_info()
        self._status.setText(
            "缓存已清空。" if ok else "缓存清空失败，请检查文件是否被占用。"
        )
        self._services.log_action(
            "重复图片查找", "清空哈希缓存" if ok else "清空哈希缓存失败"
        )

    def _set_running(self, running: bool) -> None:
        if running:
            self._start_button.set_busy(True)
        else:
            self._start_button.set_busy(False)
        self._stop_button.setEnabled(running)
        self._preview_button.setEnabled(not running and bool(self._groups))
        self._export_button.setEnabled(not running and bool(self._groups))
        for widget in (
            self._dir_a,
            self._dir_b,
            self._recursive,
            self._extensions,
            self._workers,
            self._use_cache,
            self._clear_cache,
            self._advanced_button,
            self._advanced,
            self._thr_mean,
            self._thr_min,
            self._thr_area,
            self._thr_pixel,
            self._thr_phash,
            self._thr_dhash,
            self._restore_defaults,
            self._table,
        ):
            widget.setEnabled(not running)

    def _start(self) -> None:
        if not self._dir_a.path():
            self._status.setText("请先选择主文件夹。")
            return
        config = self._build_config()
        if config.folder_b and not Path(config.folder_b).is_dir():
            self._status.setText("对比文件夹不存在，请重新选择或留空。")
            return
        if not Path(config.folder_a).is_dir():
            self._status.setText("主文件夹不存在，请重新选择。")
            return

        self._save_settings()
        self._stop_requested = False
        self._groups = []
        self._group_status = []
        self._trashed = set()
        self._table.setRowCount(0)
        self._metrics.set_value("图片数", "0")
        self._metrics.set_value("缓存命中", "0")
        self._metrics.set_value("同桶候选对", "0")
        self._metrics.set_value("精筛候选对", "0")
        self._metrics.set_value("重复组", "0")
        self._progress.setRange(0, 0)
        self._progress.setValue(0)
        self._status.setText("正在扫描文件")
        self._set_running(True)
        if self._preview is not None:
            self._preview.close()
            self._preview = None

        worker = _ScanWorker(config, self)
        worker.stage.connect(self._on_stage)
        worker.scanned.connect(self._on_scanned)
        worker.finished.connect(self._on_worker_finished)
        self._worker = worker
        worker.start()

    def _stop(self) -> None:
        if self._worker is None:
            return
        self._stop_requested = True
        self._worker.cancel()
        self._stop_button.setEnabled(False)
        self._status.setText("正在停止（当前批次完成后停止）")

    def _on_stage(self, name: str, done: int, total: int) -> None:
        # 进度数字必须精确完整，不追加省略号、不交给 QLabel 省略
        if total > 0:
            self._progress.setRange(0, total)
            self._progress.setValue(done)
            self._status.setText(f"{name}：{done}/{total}")
        else:
            self._progress.setRange(0, 0)
            self._status.setText(name)

    def _on_scanned(self, result: ScanResult) -> None:
        self._result = result
        self._groups = result.groups
        self._group_status = ["等待确认" for _ in result.groups]
        self._metrics.set_value("图片数", str(result.total_files))
        self._metrics.set_value("缓存命中", str(result.cache_hits))
        self._metrics.set_value("同桶候选对", str(result.candidate_pairs))
        self._metrics.set_value("精筛候选对", str(result.filtered_pairs))
        self._metrics.set_value("重复组", str(len(result.groups)))
        self._fill_table()
        self._refresh_cache_info()

        if result.error:
            self._status.setText(result.error)
            QMessageBox.critical(self, "查找失败", result.error)
        elif result.cancelled:
            self._status.setText(
                f"已停止：已扫描 {result.total_files} 张图片，耗时 "
                f"{result.elapsed:.1f} 秒。"
            )
        else:
            warning_text = (
                f"，警告 {result.warning_total} 条" if result.warning_total else ""
            )
            self._status.setText(
                f"完成：{result.total_files} 张图片，缓存命中 "
                f"{result.cache_hits} 张，重算 {result.computed} 张；"
                f"三层判定：第一层同桶 {result.candidate_pairs} 对 → "
                f"第二层精筛 {result.filtered_pairs} 对 → "
                f"第三层确认 {result.confirmed_pairs} 对 → "
                f"{len(result.groups)} 组重复{warning_text}，"
                f"耗时 {result.elapsed:.1f} 秒。"
            )
        self._log_scan(result)

    def _on_worker_finished(self) -> None:
        worker = self._worker
        self._worker = None
        if worker is not None:
            worker.deleteLater()
        self._set_running(False)
        if not self._stop_requested and not self._groups:
            self._progress.setRange(0, 1)
            self._progress.setValue(0)
        else:
            self._progress.setRange(0, 1)
            self._progress.setValue(1)

    # ---------------- 结果 ----------------
    def _fill_table(self) -> None:
        self._table.setRowCount(0)
        for row, group in enumerate(self._groups):
            self._table.insertRow(row)
            keep = group.keep_image
            keep_path = keep.path if keep else ""
            duplicates = group.duplicates()
            names = "、".join(Path(image.path).name for image in duplicates)
            values = (
                str(row + 1),
                keep_path,
                f"{len(duplicates)} 张 · {names}",
                f"{group.mean_ssim():.6f}",
                f"{group.min_ssim():.6f}",
                self._group_status[row]
                if row < len(self._group_status)
                else "等待确认",
            )
            for column, value in enumerate(values):
                item = QTableWidgetItem(value)
                if column in (1, 2):
                    item.setToolTip(value)
                self._table.setItem(row, column, item)

    def _on_table_menu(self, position) -> None:
        index = self._table.indexAt(position)
        if not index.isValid():
            return
        row = index.row()
        menu = QMenu(self)
        preview = menu.addAction("预览这一组")
        open_folder = menu.addAction("打开保留项所在文件夹")
        copy_path = menu.addAction("复制保留项路径")
        chosen = menu.exec(self._table.viewport().mapToGlobal(position))
        if chosen is preview:
            self._open_preview(row)
            return
        if row >= len(self._groups):
            return
        keep = self._groups[row].keep_image
        if keep is None:
            return
        if chosen is open_folder:
            QDesktopServices.openUrl(
                QUrl.fromLocalFile(str(Path(keep.path).parent))
            )
        elif chosen is copy_path:
            QApplication.clipboard().setText(keep.path)

    def _log_scan(self, result: ScanResult) -> None:
        if result.error:
            items = [result.error]
        elif not result.groups:
            items = ["未发现重复图片。"]
        else:
            items = []
            for index, group in enumerate(result.groups, 1):
                keep = group.keep_image
                duplicates = " | ".join(
                    image.path for image in group.duplicates()
                )
                items.append(
                    f"第 {index} 组 | 保留：{keep.path if keep else '—'}"
                    f" | 重复：{duplicates}"
                )
        self._services.log_action(
            "重复图片查找",
            (
                f"扫描完成：图片 {result.total_files}，缓存命中 "
                f"{result.cache_hits}，重复组 {len(result.groups)}"
                f"{'（已停止）' if result.cancelled else ''}"
            ),
            items,
        )

    def _export(self) -> None:
        if not self._groups:
            self._status.setText("暂无结果可导出，请先执行查找。")
            return
        target, _ = QFileDialog.getSaveFileName(
            self,
            "导出查重结果",
            str(Path.home() / "duplicate_images.csv"),
            "CSV 表格 (*.csv);;JSON 报告 (*.json)",
        )
        if not target:
            return
        if export_report(self._groups, target):
            self._status.setText(f"结果已导出：{target}")
            self._services.log_action(
                "重复图片查找", f"导出查重结果：{target}"
            )
        else:
            QMessageBox.critical(self, "导出失败", f"无法写入文件：{target}")

    # ---------------- 预览 ----------------
    def _open_preview(self, row: int) -> None:
        if not self._groups:
            self._status.setText("暂无重复图片可预览。")
            return
        if self._preview_button.is_busy:
            return
        row = max(0, min(row, len(self._groups) - 1))
        # 结果多时构建预览要解码大量缩略图：先让按钮转圈，再在下一轮事件循环
        # 里执行构建，避免点击后界面像卡住。
        self._preview_button.set_busy(True)
        QTimer.singleShot(0, lambda: self._build_preview(row))

    def _build_preview(self, row: int) -> None:
        try:
            if self._preview is None:
                # 独立的顶层窗口（不绑定主窗口所有权）：主窗口是无边框自绘
                # 标题栏，被它拥有的窗口最小化会退化成没有客户区的标题栏残影。
                self._preview = DuplicatePreviewWindow(self._services, None)
                self._preview.trashed.connect(self._on_trashed)
                self._preview.destroyed.connect(self._on_preview_destroyed)
            self._preview.set_groups(
                self._groups,
                self._trashed,
                self._build_config().thresholds,
                self._result,
            )
            self._preview.select_group(row)
            if self._preview.isMinimized():
                self._preview.showNormal()
            self._preview.show()
            self._preview.raise_()
            self._preview.activateWindow()
        finally:
            self._preview_button.set_busy(False)
            self._preview_button.setEnabled(
                bool(self._groups) and not self.is_busy()
            )

    def _on_preview_destroyed(self) -> None:
        self._preview = None

    def _on_trashed(self, outcomes: dict) -> None:
        results = dict(outcomes)
        success = {str(path) for path, ok in results.items() if ok}
        self._trashed.update(success)
        deleted = sum(1 for ok in results.values() if ok)

        if success:
            # 删除后不足 2 张的组不再成立，结果表与预览列表一起剔除
            rebuilt: list[DuplicateGroup] = []
            for group in self._groups:
                images = [
                    image
                    for image in group.images
                    if image.path not in self._trashed
                ]
                if len(images) < 2:
                    continue
                keep = group.keep_image
                keep_path = keep.path if keep else ""
                keep_index = next(
                    (
                        index
                        for index, image in enumerate(images)
                        if image.path == keep_path
                    ),
                    0,
                )
                rebuilt.append(
                    DuplicateGroup(
                        images=images,
                        keep=keep_index,
                        diagnostics=[
                            diag
                            for diag in group.diagnostics
                            if diag.left not in self._trashed
                            and diag.right not in self._trashed
                        ],
                    )
                )
            self._groups = rebuilt
            self._group_status = ["等待确认" for _ in rebuilt]
            if self._result is not None:
                self._result.groups = rebuilt
            self._metrics.set_value("重复组", str(len(rebuilt)))
        else:
            for row in range(len(self._group_status)):
                self._group_status[row] = "清理失败"
        self._fill_table()
        self._status.setText(
            f"已清理 {deleted} 个文件（本地项进回收站，"
            f"网络位置为永久删除），失败 "
            f"{len(results) - deleted} 个。"
        )

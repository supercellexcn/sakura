"""音声：把 WAV 转为 FLAC 并用 FFmpeg 校验。"""

from __future__ import annotations

from ..message_box import QMessageBox

from pathlib import Path

from PySide6.QtCore import QElapsedTimer, Qt, QThread, QTimer, Signal
from PySide6.QtWidgets import (
    QHBoxLayout,
    QHeaderView,
    QProgressBar,
    QTableWidget,
    QTableWidgetItem,
    QWidget,
)

from ..core.flac_convert import (
    ItemResult,
    collect_convert_items,
    collect_flac_files,
    convert_to_flac,
    copy_and_verify,
    format_size,
    verify_flac,
)
from ..core.media_check import is_supported
from ..services import AppServices
from ..widgets import (
    BusyButton,
    CheckBox,
    ElidedLabel,
    PathPicker,
    configure_table,
    field,
    secondary_button,
    status_label,
)
from .base import BasePage, stop_worker

def _size_or_none(path: Path) -> int | None:
    try:
        return path.stat().st_size
    except OSError:
        return None


class _FlacWorker(QThread):
    scanned = Signal(int)
    activity = Signal(str, str)  # 阶段（转码/校验/复制）, 当前文件
    progress = Signal(int, int)
    done = Signal(object)  # list[ItemResult]

    def __init__(
        self,
        ffmpeg: str,
        source_root: Path | None,
        target_root: Path,
        verify_only: bool,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._ffmpeg = ffmpeg
        self._source_root = source_root
        self._target_root = target_root
        self._verify_only = verify_only
        self._cancelled = False

    def cancel(self) -> None:
        self._cancelled = True

    def run(self) -> None:
        results: list[ItemResult] = []

        if self._verify_only:
            paths = collect_flac_files(self._target_root)
            total = len(paths)
            self.scanned.emit(total)

            for index, path in enumerate(paths):
                if self._cancelled:
                    break
                self.activity.emit("校验", str(path))
                ok, detail = verify_flac(self._ffmpeg, path)
                size = _size_or_none(path)
                results.append(
                    ItemResult(
                        None,
                        path,
                        size,
                        size if ok else None,
                        ok,
                        detail,
                    )
                )
                self.progress.emit(index + 1, total)

            self.done.emit(results)
            return

        items = collect_convert_items(self._source_root, self._target_root)
        total = len(items)
        self.scanned.emit(total)

        for index, item in enumerate(items):
            if self._cancelled:
                break

            original_size = _size_or_none(item.source)
            if item.source.suffix.lower() == ".wav":
                self.activity.emit("转码", str(item.source))
                ok, detail = convert_to_flac(
                    self._ffmpeg, item.source, item.target
                )
                if ok:
                    self.activity.emit("校验", str(item.target))
                    ok, detail = verify_flac(self._ffmpeg, item.target)
                    if not ok:
                        detail = (
                            f"转码后校验失败：{detail}"
                            if detail
                            else "转码后校验失败。"
                        )
            else:
                self.activity.emit("复制", str(item.source))
                ok, detail, _verified = copy_and_verify(
                    self._ffmpeg,
                    item.source,
                    item.target,
                    on_verify=lambda: self.activity.emit(
                        "校验", str(item.target)
                    ),
                )

            result_size = _size_or_none(item.target) if ok else None
            results.append(
                ItemResult(
                    item.source,
                    item.target,
                    original_size,
                    result_size,
                    ok,
                    detail,
                )
            )
            self.progress.emit(index + 1, total)

        self.done.emit(results)


class FlacConvertPage(BasePage):
    def __init__(
        self,
        services: AppServices,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._services = services
        self._worker: _FlacWorker | None = None
        self._verify_mode = False
        self._stop_requested = False
        self._scanning = False
        self._total = 0
        self._processed = 0
        self._stage = ""
        self._elapsed = QElapsedTimer()

        self._tick = QTimer(self)
        self._tick.setInterval(200)
        self._tick.timeout.connect(self._refresh_status)

        body = self.add_card()

        self._source = PathPicker("选择包含 WAV 的源目录", "dir")
        body.addWidget(field("源路径", self._source))

        self._target = PathPicker("选择目标目录", "dir")
        body.addWidget(field("目标路径", self._target))

        self._verify_only = CheckBox("仅校验")
        self._verify_only.toggled.connect(self._on_verify_only_toggled)
        body.addWidget(self._verify_only)

        actions = QHBoxLayout()
        actions.setSpacing(8)
        self._start_button = BusyButton("开始处理")
        self._start_button.setObjectName("primaryButton")
        self._start_button.clicked.connect(self._start)
        self._stop_button = secondary_button("停止")
        self._stop_button.setEnabled(False)
        self._stop_button.clicked.connect(self._stop)
        actions.addWidget(self._start_button)
        actions.addWidget(self._stop_button)
        actions.addStretch(1)
        body.addLayout(actions)

        self._status = status_label("请选择源路径与目标路径；名单内的图片 / 音频复制后会校验。")
        body.addWidget(self._status)

        self._progress = QProgressBar()
        self._progress.setRange(0, 1)
        self._progress.setValue(0)
        self._progress.setTextVisible(False)
        body.addWidget(self._progress)

        self._current = ElidedLabel()
        self._current.setObjectName("statusLabel")
        body.addWidget(self._current)

        self._result_body = self.add_card("处理结果", expand=True)

        self._table = QTableWidget(0, 4)
        self._table.setHorizontalHeaderLabels(self._headers())
        configure_table(self._table)
        header = self._table.horizontalHeader()
        header.setSectionResizeMode(0, QHeaderView.ResizeMode.Stretch)
        header.setSectionResizeMode(1, QHeaderView.ResizeMode.Stretch)
        header.setSectionResizeMode(
            2, QHeaderView.ResizeMode.ResizeToContents
        )
        header.setSectionResizeMode(
            3, QHeaderView.ResizeMode.ResizeToContents
        )
        self._table.setMinimumHeight(260)
        self._result_body.addWidget(self._table)

    # ---------------- 任务状态 ----------------
    def is_busy(self) -> bool:
        return self._worker is not None and self._worker.isRunning()

    def shutdown(self) -> None:
        stop_worker(self._worker)

    # ---------------- 界面状态 ----------------
    @staticmethod
    def _headers(
        original: int | None = None,
        result: int | None = None,
    ) -> list[str]:
        return [
            "源文件",
            "目标文件",
            f"原始大小({format_size(original)})"
            if original is not None
            else "原始大小",
            f"处理后大小({format_size(result)})"
            if result is not None
            else "处理后大小",
        ]

    @staticmethod
    def _format_elapsed(milliseconds: int) -> str:
        seconds = max(0, milliseconds // 1000)
        return (
            f"{seconds // 3600:02d}:"
            f"{seconds % 3600 // 60:02d}:"
            f"{seconds % 60:02d}"
        )

    def _on_verify_only_toggled(self, checked: bool) -> None:
        self._source.setEnabled(not checked and self._worker is None)

    def _set_running(self, running: bool) -> None:
        self._start_button.set_busy(running)
        self._stop_button.setEnabled(running)
        self._target.setEnabled(not running)
        self._verify_only.setEnabled(not running)
        self._source.setEnabled(
            not running and not self._verify_only.isChecked()
        )

    def _refresh_status(self) -> None:
        elapsed = self._format_elapsed(self._elapsed.elapsed())
        if self._scanning:
            self._status.setText(f"正在扫描 · 已耗时 {elapsed}")
            return
        pending = max(self._total - self._processed, 0)
        stage = f"{self._stage}中 · " if self._stage else ""
        self._status.setText(
            f"{stage}已处理 {self._processed} · 待处理 {pending} · "
            f"已耗时 {elapsed}"
        )

    def _on_activity(self, stage: str, path: str) -> None:
        self._stage = stage
        if stage in ("转码", "复制"):
            text = f"{stage} {path} 到目标目录"
        else:
            text = f"{stage} {path}"
        self._current.set_full_text(text)
        self._refresh_status()

    # ---------------- 开始 / 停止 ----------------
    def _start(self) -> None:
        verify_only = self._verify_only.isChecked()

        target_text = self._target.path()
        if not target_text:
            QMessageBox.warning(self, "目录无效", "请选择目标路径。")
            return

        source: Path | None = None
        target = Path(target_text).resolve()

        if verify_only:
            if not target.is_dir():
                QMessageBox.warning(
                    self, "目录无效", "目标路径不存在或不是文件夹。"
                )
                return
        else:
            source_text = self._source.path()
            if not source_text or not Path(source_text).is_dir():
                QMessageBox.warning(
                    self, "目录无效", "请选择一个存在的源路径。"
                )
                return

            source = Path(source_text).resolve()
            if target == source:
                QMessageBox.warning(
                    self, "路径冲突", "源路径与目标路径不能相同。"
                )
                return
            if _is_within(target, source) or _is_within(source, target):
                QMessageBox.warning(
                    self,
                    "路径冲突",
                    "源路径与目标路径不能互相包含，请选择两个独立的目录。",
                )
                return
            if target.exists() and not target.is_dir():
                QMessageBox.warning(
                    self, "目录无效", "目标路径已存在且不是文件夹。"
                )
                return

        ffmpeg = self._services.resolved_ffmpeg()
        if not ffmpeg:
            self._services.ensure_ffmpeg(self)
            return

        self._verify_mode = verify_only
        self._stop_requested = False
        self._scanning = True
        self._total = 0
        self._processed = 0
        self._stage = ""
        self._current.set_full_text("")

        self._table.clearContents()
        self._table.setRowCount(0)
        self._table.setHorizontalHeaderLabels(self._headers())
        self._progress.setRange(0, 1)
        self._progress.setValue(0)

        self._elapsed.start()
        self._tick.start()
        self._refresh_status()
        self._set_running(True)

        worker = _FlacWorker(ffmpeg, source, target, verify_only, self)
        worker.scanned.connect(self._on_scanned)
        worker.activity.connect(self._on_activity)
        worker.progress.connect(self._on_progress)
        worker.done.connect(self._on_done)
        worker.finished.connect(self._on_worker_finished)
        self._worker = worker
        worker.start()

    def _stop(self) -> None:
        if self._worker is not None:
            self._stop_requested = True
            self._worker.cancel()
            self._stop_button.setEnabled(False)

    # ---------------- 线程回调 ----------------
    def _on_scanned(self, total: int) -> None:
        self._scanning = False
        self._total = total
        self._progress.setRange(0, max(1, total))
        self._progress.setValue(0)
        self._refresh_status()

    def _on_progress(self, current: int, total: int) -> None:
        self._processed = current
        self._total = total
        self._progress.setRange(0, max(1, total))
        self._progress.setValue(current)
        self._refresh_status()

    def _on_done(self, results: list[ItemResult]) -> None:
        self._tick.stop()
        self._stage = ""
        self._current.set_full_text("")
        elapsed = self._format_elapsed(self._elapsed.elapsed())
        self._progress.setValue(self._progress.maximum())

        if not results and self._total == 0 and not self._stop_requested:
            self._status.setText(
                "没有找到需要处理的文件。"
                if not self._verify_mode
                else "目标路径中没有找到 FLAC 文件。"
            )
            return

        passed = sum(1 for item in results if item.ok)
        failed = len(results) - passed
        prefix = "已停止" if self._stop_requested else (
            "校验完成" if self._verify_mode else "处理完成"
        )
        verb = "通过" if self._verify_mode else "成功"
        self._status.setText(
            f"{prefix}：{verb} {passed}，失败 {failed} · "
            f"已耗时 {elapsed}"
        )

        self._populate(results)

        lines = []
        for item in results:
            if item.source is None:
                line = f"校验：{item.target}"
            elif item.source.suffix.lower() == ".wav":
                line = f"转码：{item.source} -> {item.target}"
            elif is_supported(item.source):
                line = f"复制并校验：{item.source} -> {item.target}"
            else:
                line = f"复制：{item.source} -> {item.target}"

            if item.ok:
                if item.result_size is not None:
                    line += f"（{format_size(item.result_size)}）"
            else:
                detail = (
                    " ".join(item.detail.split()) if item.detail else ""
                )
                line += "（失败"
                line += f"：{detail}" if detail else ""
                line += "）"
            lines.append(line)

        self._services.log_action(
            "转为 FLAC 并校验",
            self._status.text(),
            lines or ["没有处理任何文件"],
        )

    def _on_worker_finished(self) -> None:
        worker = self._worker
        self._worker = None
        if worker is not None:
            worker.deleteLater()
        self._set_running(False)

    # ---------------- 结果 ----------------
    def _populate(self, results: list[ItemResult]) -> None:
        self._table.setUpdatesEnabled(False)
        try:
            self._table.setRowCount(len(results))
            original_total = 0
            result_total = 0
            has_original = False
            has_result = False

            for row, item in enumerate(results):
                source_text = str(item.source) if item.source else "—"
                source_item = QTableWidgetItem(source_text)
                source_item.setToolTip(source_text)
                self._table.setItem(row, 0, source_item)

                target_text = str(item.target)
                if not item.ok:
                    target_text += "（失败）"
                target_item = QTableWidgetItem(target_text)
                tooltip = str(item.target)
                if item.detail:
                    tooltip += f"\n{item.detail}"
                target_item.setToolTip(tooltip)
                self._table.setItem(row, 1, target_item)

                original_item = QTableWidgetItem(self._size_text(item.original_size))
                result_item = QTableWidgetItem(self._size_text(item.result_size))
                for cell in (original_item, result_item):
                    cell.setTextAlignment(
                        Qt.AlignmentFlag.AlignRight
                        | Qt.AlignmentFlag.AlignVCenter
                    )
                self._table.setItem(row, 2, original_item)
                self._table.setItem(row, 3, result_item)

                if item.original_size is not None:
                    original_total += item.original_size
                    has_original = True
                if item.result_size is not None:
                    result_total += item.result_size
                    has_result = True
        finally:
            self._table.setUpdatesEnabled(True)

        self._table.setHorizontalHeaderLabels(
            self._headers(
                original_total if has_original else None,
                result_total if has_result else None,
            )
        )

    @staticmethod
    def _size_text(size: int | None) -> str:
        return format_size(size) if size is not None else "—"


def _is_within(path: Path, parent: Path) -> bool:
    try:
        path.relative_to(parent)
    except ValueError:
        return False
    return path != parent

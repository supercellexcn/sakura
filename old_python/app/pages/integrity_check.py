"""音声：使用 FFmpeg 校验图片/音频文件的完整性。"""

from __future__ import annotations

import os
from pathlib import Path

from PySide6.QtCore import QThread, Qt, Signal
from PySide6.QtWidgets import (
    QApplication,
    QFileDialog,
    QHBoxLayout,
    QHeaderView,
    QProgressBar,
    QTableWidget,
    QTableWidgetItem,
    QWidget,
)

from ..core.media_check import (
    SUPPORTED_EXTENSIONS,
    check_file,
    collect_supported_files,
    is_supported,
)
from ..services import AppServices
from ..widgets import (
    BusyButton,
    CheckBox,
    configure_table,
    secondary_button,
    status_label,
)
from .base import BasePage, stop_worker

_SUPPORTED_FILTER = " ".join(
    f"*{extension}" for extension in sorted(SUPPORTED_EXTENSIONS)
)


class _CheckWorker(QThread):
    checked = Signal(int, bool, str)
    progress = Signal(int, int)
    done = Signal(int, int, int)

    def __init__(
        self,
        ffmpeg: str,
        files: list[Path],
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._ffmpeg = ffmpeg
        self._files = files
        self._cancelled = False

    def cancel(self) -> None:
        self._cancelled = True

    def run(self) -> None:
        total = len(self._files)
        passed = 0
        failed = 0

        for index, path in enumerate(self._files):
            if self._cancelled:
                break

            ok, detail = check_file(self._ffmpeg, path)
            if ok:
                passed += 1
            else:
                failed += 1

            self.checked.emit(index, ok, detail)
            self.progress.emit(index + 1, total)

        self.done.emit(total, passed, failed)


class IntegrityCheckPage(BasePage):
    def __init__(
        self,
        services: AppServices,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._services = services
        self._worker: _CheckWorker | None = None
        self._files: list[Path] = []
        self._stopped = False

        body = self.add_card()

        choices = QHBoxLayout()
        choices.setSpacing(8)
        self._pick_files_button = secondary_button("选择文件…")
        self._pick_files_button.clicked.connect(self._pick_files)
        self._pick_folder_button = secondary_button("选择文件夹…")
        self._pick_folder_button.clicked.connect(self._pick_folder)
        self._clear_button = secondary_button("清空列表")
        self._clear_button.clicked.connect(self._clear)
        self._images_check = CheckBox("图片")
        self._images_check.setChecked(True)
        self._images_check.toggled.connect(self._on_scope_toggled)
        self._audio_check = CheckBox("音频")
        self._audio_check.setChecked(True)
        self._audio_check.toggled.connect(self._on_scope_toggled)
        choices.addWidget(self._pick_files_button)
        choices.addWidget(self._pick_folder_button)
        choices.addWidget(self._clear_button)
        choices.addSpacing(16)
        choices.addWidget(self._images_check)
        choices.addWidget(self._audio_check)
        choices.addStretch(1)
        body.addLayout(choices)

        self._count_label = status_label("尚未选择文件。")
        body.addWidget(self._count_label)

        actions = QHBoxLayout()
        actions.setSpacing(8)
        self._start_button = BusyButton("开始校验")
        self._start_button.setObjectName("primaryButton")
        self._start_button.setEnabled(False)
        self._start_button.clicked.connect(self._start)
        self._stop_button = secondary_button("停止")
        self._stop_button.setEnabled(False)
        self._stop_button.clicked.connect(self._stop)
        actions.addWidget(self._start_button)
        actions.addWidget(self._stop_button)
        actions.addStretch(1)
        body.addLayout(actions)

        self._progress = QProgressBar()
        self._progress.setRange(0, 1)
        self._progress.setValue(0)
        self._progress.setTextVisible(False)
        body.addWidget(self._progress)

        self._status = status_label("选择文件后点击「开始校验」。")
        body.addWidget(self._status)

        result_body = self.add_card("校验结果", expand=True)

        self._table = QTableWidget(0, 3)
        self._table.setHorizontalHeaderLabels(["文件", "结果", "详情"])
        configure_table(self._table)
        self._table.horizontalHeader().setSectionResizeMode(
            0, QHeaderView.ResizeMode.Stretch
        )
        self._table.horizontalHeader().setSectionResizeMode(
            1, QHeaderView.ResizeMode.ResizeToContents
        )
        self._table.horizontalHeader().setSectionResizeMode(
            2, QHeaderView.ResizeMode.Stretch
        )
        self._table.setMinimumHeight(260)
        result_body.addWidget(self._table)

    # ---------------- 任务状态 ----------------
    def is_busy(self) -> bool:
        return self._worker is not None and self._worker.isRunning()

    def shutdown(self) -> None:
        stop_worker(self._worker)

    # ---------------- 选择文件 ----------------
    def _scope(self) -> tuple[bool, bool]:
        return self._images_check.isChecked(), self._audio_check.isChecked()

    def _on_scope_toggled(self, _checked: bool) -> None:
        images, audio = self._scope()
        if not images and not audio:
            self._status.setText("请至少勾选图片或音频。")

    def _add_files(self, paths: list[str]) -> None:
        images, audio = self._scope()
        skipped = 0
        added = 0
        existing = {
            os.path.normcase(os.path.abspath(str(path)))
            for path in self._files
        }

        for raw in paths:
            path = Path(raw)
            if not is_supported(path, images=images, audio=audio):
                skipped += 1
                continue

            key = os.path.normcase(os.path.abspath(str(path)))
            if key in existing:
                continue

            existing.add(key)
            self._files.append(path)
            row = self._table.rowCount()
            self._table.insertRow(row)

            path_item = QTableWidgetItem(str(path))
            path_item.setToolTip(str(path))
            self._table.setItem(row, 0, path_item)

            status_item = QTableWidgetItem("待校验")
            self._table.setItem(row, 1, status_item)
            self._table.setItem(row, 2, QTableWidgetItem(""))
            added += 1

        self._table.scrollToBottom()
        self._update_count()

        if skipped:
            self._status.setText(
                f"已跳过 {skipped} 个不支持的文件。"
            )
        elif added:
            self._status.setText("文件已加入列表，点击「开始校验」。")

    def _pick_files(self) -> None:
        paths, _ = QFileDialog.getOpenFileNames(
            self,
            "选择要校验的文件",
            "",
            f"支持的文件 ({_SUPPORTED_FILTER});;所有文件 (*.*)",
        )
        if paths:
            self._add_files(paths)

    def _pick_folder(self) -> None:
        images, audio = self._scope()
        if not images and not audio:
            self._status.setText("请至少勾选图片或音频。")
            return
        directory = QFileDialog.getExistingDirectory(
            self, "选择要校验的文件夹"
        )
        if not directory:
            return

        QApplication.setOverrideCursor(Qt.CursorShape.WaitCursor)
        try:
            files = collect_supported_files(
                directory, images=images, audio=audio
            )
        finally:
            QApplication.restoreOverrideCursor()

        if not files:
            self._status.setText("该文件夹中没有找到支持的图片或音频文件。")
            return
        self._add_files([str(path) for path in files])

    def _clear(self) -> None:
        self._files.clear()
        self._table.setRowCount(0)
        self._progress.setRange(0, 1)
        self._progress.setValue(0)
        self._status.setText("已清空，选择文件后点击「开始校验」。")
        self._update_count()

    def _update_count(self) -> None:
        total = len(self._files)
        if total:
            self._count_label.setText(f"已选择 {total} 个文件。")
            self._start_button.setEnabled(True)
        else:
            self._count_label.setText("尚未选择文件。")
            self._start_button.setEnabled(False)

    # ---------------- 校验 ----------------
    def _set_running(self, running: bool) -> None:
        if running:
            self._start_button.set_busy(True)
        else:
            self._start_button.set_busy(False)
            self._start_button.setEnabled(bool(self._files))
        self._stop_button.setEnabled(running)
        self._pick_files_button.setEnabled(not running)
        self._pick_folder_button.setEnabled(not running)
        self._clear_button.setEnabled(not running)
        self._images_check.setEnabled(not running)
        self._audio_check.setEnabled(not running)
        self._table.setEnabled(not running)

    def _start(self) -> None:
        if not self._files:
            self._status.setText("请先选择要校验的文件。")
            return

        ffmpeg = self._services.resolved_ffmpeg()
        if not ffmpeg:
            self._services.ensure_ffmpeg(self)
            return

        for row in range(self._table.rowCount()):
            self._table.item(row, 1).setText("等待校验")
            self._table.item(row, 2).setText("")
            self._table.item(row, 2).setToolTip("")

        self._stopped = False
        self._progress.setRange(0, max(1, len(self._files)))
        self._progress.setValue(0)
        self._status.setText("正在校验…")
        self._set_running(True)

        worker = _CheckWorker(ffmpeg, list(self._files), self)
        worker.checked.connect(self._on_checked)
        worker.progress.connect(self._on_progress)
        worker.done.connect(self._on_done)
        worker.finished.connect(self._on_worker_finished)
        self._worker = worker
        worker.start()

    def _stop(self) -> None:
        if self._worker is not None:
            self._stopped = True
            self._worker.cancel()
            self._stop_button.setEnabled(False)
            self._status.setText("正在停止（当前文件完成后停止）…")

    def _on_checked(self, index: int, ok: bool, detail: str) -> None:
        if not (0 <= index < self._table.rowCount()):
            return
        status = "通过" if ok else "失败"
        self._table.item(index, 1).setText(status)
        detail_item = self._table.item(index, 2)
        detail_item.setText(detail)
        detail_item.setToolTip(detail)
        self._table.scrollToItem(self._table.item(index, 0))

    def _on_progress(self, current: int, total: int) -> None:
        self._progress.setRange(0, max(1, total))
        self._progress.setValue(current)
        self._status.setText(f"正在校验 {current}/{total}…")

    def _on_done(self, total: int, passed: int, failed: int) -> None:
        self._progress.setValue(self._progress.maximum())
        if self._stopped:
            self._status.setText(
                f"已停止：通过 {passed}，失败 {failed}。"
            )
        else:
            self._status.setText(
                f"校验完成：通过 {passed}，失败 {failed}。"
            )
        self._stop_button.setEnabled(False)
        self._log_results(total, passed, failed)

    def _on_worker_finished(self) -> None:
        worker = self._worker
        self._worker = None
        if worker is not None:
            worker.deleteLater()
        self._set_running(False)

    def _log_results(self, total: int, passed: int, failed: int) -> None:
        items: list[str] = []
        for row, path in enumerate(self._files):
            if row >= self._table.rowCount():
                break
            status = self._table.item(row, 1).text()
            if status not in ("通过", "失败"):
                continue
            detail = self._table.item(row, 2).text().strip()
            line = f"{status}：{path}"
            if detail:
                line += f"（{detail}）"
            items.append(line)

        if not items:
            return

        suffix = "（已停止）" if self._stopped else ""
        self._services.log_action(
            "完整性校验",
            f"校验完成：通过 {passed}，失败 {failed}，共 {total}{suffix}",
            items,
        )

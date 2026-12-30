"""音声：按声优归类（按固定优先级移动作品文件夹）。"""

from __future__ import annotations

from ..message_box import QMessageBox

import shutil
from pathlib import Path

from PySide6.QtCore import Qt, QThread, Signal
from PySide6.QtWidgets import (
    QHBoxLayout,
    QHeaderView,
    QLabel,
    QProgressBar,
    QTableWidget,
    QTableWidgetItem,
    QWidget,
)

from ..core.audio_classify import (
    CV_PRIORITY,
    classify_folder_name,
    unique_target_path,
)
from ..services import AppServices
from ..widgets import (
    BusyButton,
    PathPicker,
    configure_table,
    field,
    secondary_button,
    status_label,
)
from .base import BasePage, stop_worker


def _is_within(path: Path, parent: Path) -> bool:
    try:
        path.relative_to(parent)
    except ValueError:
        return False
    return path != parent


class _ClassifyWorker(QThread):
    progress = Signal(int, int)
    done = Signal(int, int, object, object)  # success, failed, counts, log lines

    def __init__(
        self,
        source_root: Path,
        target_root: Path,
        items: list[tuple[Path, str]],
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._source_root = source_root
        self._target_root = target_root
        self._items = items
        self._cancelled = False

    def cancel(self) -> None:
        self._cancelled = True

    def run(self) -> None:
        total = len(self._items)
        success = 0
        failed = 0
        counts: dict[str, int] = {}
        log_lines: list[str] = []

        for index, (source, folder_name) in enumerate(self._items):
            if self._cancelled:
                break

            try:
                self._target_root.mkdir(parents=True, exist_ok=True)
                cv_dir = self._target_root / folder_name
                cv_dir.mkdir(parents=True, exist_ok=True)
                target = unique_target_path(cv_dir, source.name)
                shutil.move(str(source), str(target))
            except OSError as exc:
                failed += 1
                log_lines.append(f"失败：{source}：{exc}")
            else:
                counts[folder_name] = counts.get(folder_name, 0) + 1
                log_lines.append(f"{source} -> {target}")
                success += 1

            self.progress.emit(index + 1, total)

        self.done.emit(success, failed, counts, log_lines)


class ClassifyByVoicePage(BasePage):
    def __init__(
        self,
        services: AppServices,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._services = services
        self._worker: _ClassifyWorker | None = None
        self._counts: dict[str, int] = {}
        self._run_target: Path | None = None
        self._stop_requested = False

        body = self.add_card()

        self._source = PathPicker("选择待归类的源目录", "dir")
        body.addWidget(field("源路径", self._source))

        self._target = PathPicker("选择归类结果目录", "dir")
        body.addWidget(field("目标路径", self._target))

        priority = QLabel(" › ".join(CV_PRIORITY))
        priority.setObjectName("cardHint")
        priority.setWordWrap(True)
        priority.setTextInteractionFlags(
            Qt.TextInteractionFlag.TextSelectableByMouse
        )
        body.addWidget(field("声优优先级（固定，不可修改）", priority))

        actions = QHBoxLayout()
        self._start_button = BusyButton("开始归类")
        self._start_button.setObjectName("primaryButton")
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

        self._status = status_label("请选择源路径与目标路径。")
        body.addWidget(self._status)

        result_body = self.add_card("归类结果", expand=True)
        self._counts_table = QTableWidget(0, 2)
        self._counts_table.setHorizontalHeaderLabels(["声优文件夹", "收入作品数"])
        configure_table(self._counts_table)
        counts_header = self._counts_table.horizontalHeader()
        counts_header.setSectionResizeMode(0, QHeaderView.ResizeMode.Stretch)
        counts_header.setSectionResizeMode(1, QHeaderView.ResizeMode.Interactive)
        self._counts_table.setColumnWidth(1, 140)
        self._counts_table.setMinimumHeight(200)
        result_body.addWidget(self._counts_table)

    # ---------------- 任务状态 ----------------
    def is_busy(self) -> bool:
        return self._worker is not None and self._worker.isRunning()

    def shutdown(self) -> None:
        stop_worker(self._worker)

    # ---------------- 运行状态 ----------------
    def _set_running(self, running: bool) -> None:
        self._start_button.set_busy(running)
        self._stop_button.setEnabled(running)
        self._source.setEnabled(not running)
        self._target.setEnabled(not running)

    def _start(self) -> None:
        source_text = self._source.path()
        if not source_text or not Path(source_text).is_dir():
            QMessageBox.warning(self, "目录无效", "请选择一个存在的源路径。")
            return

        target_text = self._target.path()
        if not target_text:
            QMessageBox.warning(self, "目录无效", "请选择目标路径。")
            return

        source = Path(source_text).resolve()
        target = Path(target_text).resolve()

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

        try:
            folders = sorted(
                (path for path in source.iterdir() if path.is_dir()),
                key=lambda path: path.name.casefold(),
            )
        except OSError as exc:
            QMessageBox.warning(self, "读取失败", f"无法读取源目录：{exc}")
            return

        items = [
            (folder, classify_folder_name(folder.name)) for folder in folders
        ]
        self._counts = {}
        self._counts_table.setRowCount(0)

        unknown = sum(1 for _, name in items if name == "未知")
        summary = f"共读取 {len(items)} 个文件夹，其中归入「未知」{unknown} 个。"
        if not items:
            self._progress.setRange(0, 1)
            self._progress.setValue(0)
            self._status.setText(summary + " 没有需要归类的文件夹。")
            return

        reply = QMessageBox.question(
            self,
            "确认归类",
            f"将把 {len(items)} 个文件夹移动到：\n{target}\n\n是否继续？",
            QMessageBox.StandardButton.Yes | QMessageBox.StandardButton.No,
            QMessageBox.StandardButton.No,
        )
        if reply != QMessageBox.StandardButton.Yes:
            self._status.setText(summary + " 已取消，未移动任何文件夹。")
            return

        self._run_target = target
        self._stop_requested = False
        self._progress.setRange(0, len(items))
        self._progress.setValue(0)
        self._status.setText(summary + " 正在归类…")
        self._set_running(True)

        worker = _ClassifyWorker(source, target, items, parent=self)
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
            self._status.setText("正在停止（当前文件夹处理完后停止）…")

    # ---------------- 线程回调 ----------------
    def _on_progress(self, current: int, total: int) -> None:
        self._progress.setRange(0, max(1, total))
        self._progress.setValue(current)
        self._status.setText(f"正在处理 {current}/{total}…")

    def _on_done(
        self,
        success: int,
        failed: int,
        counts: dict,
        log_lines: list,
    ) -> None:
        self._counts = dict(counts)
        self._progress.setValue(self._progress.maximum())

        if log_lines:
            self._services.log_action(
                "按声优归类", "移动文件夹", log_lines
            )

        self._render_counts()
        prefix = "已停止" if self._stop_requested else "处理完成"
        self._status.setText(
            f"{prefix}：成功 {success}，失败 {failed}；"
            f"共归入 {len(self._counts)} 个声优文件夹。"
        )
        self._stop_button.setEnabled(False)

    def _on_worker_finished(self) -> None:
        worker = self._worker
        self._worker = None
        if worker is not None:
            worker.deleteLater()
        self._set_running(False)

    # ---------------- 结果 ----------------
    def _render_counts(self) -> None:
        self._counts_table.setRowCount(0)
        ordered = sorted(self._counts.items(), key=lambda item: (-item[1], item[0]))

        for row, (folder, count) in enumerate(ordered):
            self._counts_table.insertRow(row)
            folder_item = QTableWidgetItem(folder)
            folder_item.setToolTip(
                str(self._run_target / folder) if self._run_target else folder
            )
            self._counts_table.setItem(row, 0, folder_item)

            count_item = QTableWidgetItem(str(count))
            count_item.setTextAlignment(
                Qt.AlignmentFlag.AlignRight | Qt.AlignmentFlag.AlignVCenter
            )
            self._counts_table.setItem(row, 1, count_item)

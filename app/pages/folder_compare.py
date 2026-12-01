"""文件：文件夹对比（双向差集展示 + 移动 / 复制搬运）。"""

from __future__ import annotations

from PySide6.QtCore import QSettings, Qt, QThread, Signal
from PySide6.QtWidgets import (
    QHeaderView,
    QHBoxLayout,
    QLabel,
    QProgressBar,
    QTableWidget,
    QTableWidgetItem,
    QWidget,
)

from ..core.folder_compare import (
    MODE_COPY,
    MODE_MOVE,
    Comparison,
    Difference,
    TransferOutcome,
    compare_roots,
    transfer_folder,
    validate_roots,
)
from ..message_box import QMessageBox
from ..services import AppServices
from ..widgets import (
    BusyButton,
    PathPicker,
    SegmentedControl,
    configure_table,
    field,
    install_rounded_scrollbars,
    secondary_button,
    status_label,
)
from .base import BasePage, stop_worker

_PREFIX = "folder_compare/"
_PENDING = "等待处理"
_NESTED = "随上级一并搬运"
_RUNNING = "处理中：搬运"


class _ScanWorker(QThread):
    progress = Signal(int)
    done = Signal(object)

    def __init__(
        self,
        root_a: str,
        root_b: str,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._root_a = root_a
        self._root_b = root_b
        self._cancelled = False

    def cancel(self) -> None:
        self._cancelled = True

    def run(self) -> None:
        result = compare_roots(
            self._root_a,
            self._root_b,
            self.progress.emit,
            lambda: self._cancelled,
        )
        self.done.emit(result)


class _TransferWorker(QThread):
    progress = Signal(int, int)
    item_done = Signal(int, object)
    done = Signal(int, int, int, list)  # 成功 / 跳过 / 失败 / 日志行

    def __init__(
        self,
        root_a: str,
        root_b: str,
        mode: str,
        items: list[tuple[int, Difference]],
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._root_a = root_a
        self._root_b = root_b
        self._mode = mode
        self._items = items
        self._cancelled = False

    def cancel(self) -> None:
        self._cancelled = True

    def run(self) -> None:
        completed = 0
        skipped = 0
        failed = 0
        log_lines: list[str] = []
        total = len(self._items)

        for index, (row, diff) in enumerate(self._items):
            if self._cancelled:
                break
            source_root = self._root_a if diff.side == "a" else self._root_b
            target_root = self._root_b if diff.side == "a" else self._root_a
            outcome = transfer_folder(
                source_root, target_root, diff.relative, self._mode
            )
            self.item_done.emit(row, outcome)

            if outcome.status.startswith("已完成"):
                completed += 1
                log_lines.append(
                    f"{outcome.source} -> {outcome.target}（{outcome.status}）"
                )
            elif outcome.status.startswith("已跳过"):
                skipped += 1
                log_lines.append(
                    f"已跳过：{outcome.source}：{outcome.reason}"
                )
            else:
                failed += 1
                log_lines.append(
                    f"失败：{outcome.source} -> {outcome.target}：{outcome.reason}"
                )
            self.progress.emit(index + 1, total)

        self.done.emit(completed, skipped, failed, log_lines)


class FolderComparePage(BasePage):
    """对比两个目录的子文件夹结构，并把双方缺失的文件夹搬到对方目录下。"""

    def __init__(
        self,
        services: AppServices,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._services = services
        self._worker: QThread | None = None
        self._busy_flag = False
        self._stop_requested = False
        self._comparison = Comparison("", "")
        self._pending_items: list[tuple[int, Difference]] = []

        self._build_scan_card()
        self._metrics = self.add_metric_row(
            [
                ("A 独有", "0"),
                ("B 独有", "0"),
                ("已完成", "0"),
                ("已跳过", "0"),
                ("失败", "0"),
            ]
        )
        self._build_result_card()
        self._load_settings()
        self._refresh_metrics()
        self._update_actions()
        install_rounded_scrollbars(self)

    # ---------------- 界面 ----------------
    def _build_scan_card(self) -> None:
        body = self.add_card("对比范围")

        self._root_a = PathPicker("选择文件夹 A（支持网络共享）", "dir")
        self._root_a.pathChanged.connect(lambda _text: self._save_settings())
        body.addWidget(field("文件夹 A", self._root_a))

        self._root_b = PathPicker("选择文件夹 B（支持网络共享）", "dir")
        self._root_b.pathChanged.connect(lambda _text: self._save_settings())
        body.addWidget(field("文件夹 B", self._root_b))

        self._mode = SegmentedControl(["移动", "复制"])
        self._mode.setFixedWidth(200)
        self._mode.currentChanged.connect(lambda _index: self._save_settings())
        body.addWidget(field("搬运方式", self._mode))

        actions = QHBoxLayout()
        actions.setSpacing(8)
        self._scan_button = BusyButton("开始对比")
        self._scan_button.setObjectName("primaryButton")
        self._scan_button.clicked.connect(self._start_scan)
        self._stop_button = secondary_button("停止当前任务")
        self._stop_button.clicked.connect(self._stop_task)
        actions.addWidget(self._scan_button)
        actions.addWidget(self._stop_button)
        actions.addStretch(1)
        body.addLayout(actions)

        self._progress = QProgressBar()
        self._progress.setRange(0, 1)
        self._progress.setValue(0)
        self._progress.setTextVisible(False)
        body.addWidget(self._progress)

        self._status = status_label("选择两个文件夹后点击「开始对比」。")
        body.addWidget(self._status)

    def _build_result_card(self) -> None:
        body = self.add_card("对比结果", expand=True)

        self._table = QTableWidget(0, 5)
        self._table.setHorizontalHeaderLabels(
            ["方向", "相对路径", "源文件夹", "目标文件夹", "状态"]
        )
        configure_table(self._table)
        header = self._table.horizontalHeader()
        header.setSectionResizeMode(0, QHeaderView.ResizeMode.ResizeToContents)
        for column in (1, 2, 3):
            header.setSectionResizeMode(column, QHeaderView.ResizeMode.Stretch)
        header.setSectionResizeMode(4, QHeaderView.ResizeMode.ResizeToContents)
        self._table.setMinimumHeight(260)
        self._table.cellClicked.connect(self._toggle_check)
        body.addWidget(self._table)

        hint = QLabel("勾选要搬运的文件夹；嵌套子目录随上级一并搬运。")
        hint.setObjectName("cardHint")
        hint.setWordWrap(True)
        body.addWidget(hint)

        selection = QHBoxLayout()
        selection.setSpacing(8)
        self._select_all_button = secondary_button("全选")
        self._select_all_button.clicked.connect(lambda: self._set_check_all(True))
        self._select_none_button = secondary_button("全不选")
        self._select_none_button.clicked.connect(
            lambda: self._set_check_all(False)
        )
        selection.addWidget(self._select_all_button)
        selection.addWidget(self._select_none_button)
        selection.addStretch(1)
        body.addLayout(selection)

        actions = QHBoxLayout()
        actions.setSpacing(8)
        self._side_a_button = secondary_button("搬运 A 独有 → B")
        self._side_a_button.clicked.connect(lambda: self._start_transfer("a"))
        self._side_b_button = secondary_button("搬运 B 独有 → A")
        self._side_b_button.clicked.connect(lambda: self._start_transfer("b"))
        self._transfer_button = BusyButton("搬运已选项目")
        self._transfer_button.setObjectName("primaryButton")
        self._transfer_button.clicked.connect(lambda: self._start_transfer(None))
        actions.addWidget(self._side_a_button)
        actions.addWidget(self._side_b_button)
        actions.addStretch(1)
        actions.addWidget(self._transfer_button)
        body.addLayout(actions)

    # ---------------- 配置 ----------------
    def _load_settings(self) -> None:
        settings = QSettings()
        self._root_a.set_path(str(settings.value(_PREFIX + "root_a", "") or ""))
        self._root_b.set_path(str(settings.value(_PREFIX + "root_b", "") or ""))
        saved = str(settings.value(_PREFIX + "mode", MODE_MOVE) or MODE_MOVE)
        self._mode.set_current(0 if saved == MODE_MOVE else 1)

    def _save_settings(self) -> None:
        settings = QSettings()
        settings.setValue(_PREFIX + "root_a", self._root_a.path())
        settings.setValue(_PREFIX + "root_b", self._root_b.path())
        settings.setValue(_PREFIX + "mode", self._mode_value())

    def _mode_value(self) -> str:
        return MODE_COPY if self._mode.current_index() == 1 else MODE_MOVE

    # ---------------- 任务状态 ----------------
    def is_busy(self) -> bool:
        return self._worker is not None and self._worker.isRunning()

    def shutdown(self) -> None:
        stop_worker(self._worker)

    def _set_running(self, running: bool, scanning: bool = False) -> None:
        self._busy_flag = running
        self._scan_button.setEnabled(not running)
        self._scan_button.set_busy(running and scanning)
        self._transfer_button.setEnabled(not running)
        self._transfer_button.set_busy(running and not scanning)
        self._stop_button.setEnabled(running)
        self._root_a.setEnabled(not running)
        self._root_b.setEnabled(not running)
        self._mode.setEnabled(not running)
        self._update_actions()

    def _update_actions(self) -> None:
        busy = self._busy_flag
        has_rows = bool(self._comparison.differences)
        for button in (
            self._select_all_button,
            self._select_none_button,
            self._side_a_button,
            self._side_b_button,
        ):
            button.setEnabled(not busy and has_rows)
        self._stop_button.setEnabled(busy)

    def _stop_task(self) -> None:
        if self._worker is not None:
            self._stop_requested = True
            self._worker.cancel()
            self._stop_button.setEnabled(False)
            self._status.setText("正在停止（当前项目处理完后停止）…")

    # ---------------- 扫描 ----------------
    def _start_scan(self) -> None:
        root_a = self._root_a.path()
        root_b = self._root_b.path()
        error = validate_roots(root_a, root_b)
        if error:
            QMessageBox.warning(self, "目录无效", error)
            return

        self._save_settings()
        self._comparison = Comparison("", "")
        self._pending_items = []
        self._fill_table()
        self._refresh_metrics()

        worker = _ScanWorker(root_a, root_b, self)
        worker.progress.connect(self._on_scan_progress)
        worker.done.connect(self._on_scan_done)
        worker.finished.connect(self._on_worker_finished)
        self._worker = worker
        self._stop_requested = False
        self._progress.setRange(0, 0)
        self._status.setText("正在扫描两个文件夹的目录结构……")
        self._set_running(True, scanning=True)
        worker.start()

    def _on_scan_progress(self, count: int) -> None:
        self._status.setText(f"正在扫描目录…… 已读取 {count} 个文件夹。")

    def _on_scan_done(self, result: object) -> None:
        comparison = result if isinstance(result, Comparison) else Comparison("", "")
        self._comparison = comparison
        self._fill_table()
        self._refresh_metrics()
        self._progress.setRange(0, 1)
        self._progress.setValue(1)

        count_a = len(comparison.only_in("a"))
        count_b = len(comparison.only_in("b"))
        prefix = "已停止" if self._stop_requested else "对比完成"
        self._status.setText(
            f"{prefix}：A 独有 {count_a} 个文件夹，B 独有 {count_b} 个文件夹；"
            f"可用项 {len(comparison.executable())} 个。"
        )
        self._services.log_action(
            "文件夹对比",
            "扫描",
            [
                f"A：{comparison.root_a}",
                f"B：{comparison.root_b}",
                f"A 独有 {count_a} 个 / B 独有 {count_b} 个",
            ],
        )

    # ---------------- 结果表格 ----------------
    def _fill_table(self) -> None:
        rows = self._comparison.differences
        self._table.setRowCount(len(rows))
        for row, diff in enumerate(rows):
            direction = "A 独有 → B" if diff.side == "a" else "B 独有 → A"
            status = _NESTED if diff.folded else _PENDING
            values = [direction, diff.relative, diff.source, diff.target, status]
            for column, value in enumerate(values):
                item = QTableWidgetItem(value)
                item.setToolTip(value)
                if column == 0:
                    if diff.folded:
                        item.setFlags(
                            item.flags() & ~Qt.ItemFlag.ItemIsUserCheckable
                        )
                    else:
                        item.setFlags(
                            item.flags() | Qt.ItemFlag.ItemIsUserCheckable
                        )
                        item.setCheckState(Qt.CheckState.Checked)
                self._table.setItem(row, column, item)

    def _toggle_check(self, row: int, column: int) -> None:
        if column != 0 or self._busy_flag:
            return
        if not 0 <= row < len(self._comparison.differences):
            return
        if self._comparison.differences[row].folded:
            return
        item = self._table.item(row, 0)
        if item is None:
            return
        checked = item.checkState() == Qt.CheckState.Checked
        item.setCheckState(
            Qt.CheckState.Unchecked if checked else Qt.CheckState.Checked
        )

    def _set_check_all(self, checked: bool) -> None:
        state = (
            Qt.CheckState.Checked if checked else Qt.CheckState.Unchecked
        )
        for row, diff in enumerate(self._comparison.differences):
            if diff.folded:
                continue
            item = self._table.item(row, 0)
            if item is not None:
                item.setCheckState(state)

    def _collect_items(
        self, side: str | None
    ) -> list[tuple[int, Difference]]:
        items: list[tuple[int, Difference]] = []
        for row, diff in enumerate(self._comparison.differences):
            if diff.folded or (side is not None and diff.side != side):
                continue
            if side is None:
                head = self._table.item(row, 0)
                if head is None or head.checkState() != Qt.CheckState.Checked:
                    continue
            status_item = self._table.item(row, 4)
            status = status_item.text() if status_item is not None else ""
            if status.startswith("已完成"):
                continue
            items.append((row, diff))
        return items

    def _refresh_metrics(self) -> None:
        rows = self._comparison.differences
        self._metrics.set_value("A 独有", len(self._comparison.only_in("a")))
        self._metrics.set_value("B 独有", len(self._comparison.only_in("b")))

        completed = skipped = failed = 0
        for row in range(min(self._table.rowCount(), len(rows))):
            item = self._table.item(row, 4)
            status = item.text() if item is not None else ""
            if status.startswith("已完成"):
                completed += 1
            elif status.startswith("已跳过"):
                skipped += 1
            elif status.startswith("失败"):
                failed += 1
        self._metrics.set_value("已完成", completed)
        self._metrics.set_value("已跳过", skipped)
        self._metrics.set_value("失败", failed)

    # ---------------- 搬运 ----------------
    def _start_transfer(self, side: str | None) -> None:
        if self._busy_flag:
            return
        if not self._comparison.differences:
            QMessageBox.information(self, "暂无结果", "请先开始对比。")
            return
        error = validate_roots(
            self._comparison.root_a, self._comparison.root_b
        )
        if error:
            QMessageBox.warning(self, "目录无效", error)
            return

        items = self._collect_items(side)
        if not items:
            QMessageBox.information(
                self, "没有可搬运的项目", "所选范围没有等待处理的项目。"
            )
            return

        mode = self._mode_value()
        label = "移动" if mode == MODE_MOVE else "复制"
        box = QMessageBox(self)
        box.setIcon(QMessageBox.Icon.Question)
        box.setWindowTitle(f"确认{label}（{len(items)} 项）")
        box.setText(
            f"将把 {len(items)} 个文件夹{label}到对方目录下的相同相对位置。"
        )
        if mode == MODE_MOVE:
            box.setInformativeText(
                "移动后源文件夹不再保留；双向同时执行时两边会互换各自独有的文件夹。"
            )
        else:
            box.setInformativeText("复制后源文件夹保持不动，两端都会拥有这些文件夹。")
        box.setDetailPaths([diff.source for _row, diff in items])
        cancel = box.addButton("取消", QMessageBox.ButtonRole.RejectRole)
        confirm = box.addButton(
            f"确认{label}", QMessageBox.ButtonRole.AcceptRole
        )
        box.setDefaultButton(cancel)
        box.exec()
        if box.clickedButton() is not confirm:
            self._status.setText(f"已取消，未{label}任何文件夹。")
            return

        self._pending_items = items
        for row, _diff in items:
            status_item = self._table.item(row, 4)
            if status_item is not None:
                status_item.setText(_RUNNING)
                status_item.setToolTip(_RUNNING)

        worker = _TransferWorker(
            self._comparison.root_a,
            self._comparison.root_b,
            mode,
            items,
            self,
        )
        worker.progress.connect(self._on_transfer_progress)
        worker.item_done.connect(self._on_item_done)
        worker.done.connect(self._on_transfer_done)
        worker.finished.connect(self._on_worker_finished)
        self._worker = worker
        self._stop_requested = False
        self._progress.setRange(0, len(items))
        self._progress.setValue(0)
        self._status.setText(f"正在{label} 0/{len(items)}……")
        self._set_running(True, scanning=False)
        worker.start()

    def _on_transfer_progress(self, current: int, total: int) -> None:
        self._progress.setRange(0, max(1, total))
        self._progress.setValue(current)
        label = "移动" if self._mode_value() == MODE_MOVE else "复制"
        relative = ""
        if 0 < current <= len(self._pending_items):
            relative = self._pending_items[current - 1][1].relative
        self._status.setText(
            f"正在{label} {current}/{total}：{relative}"
        )

    def _on_item_done(self, row: int, outcome: object) -> None:
        if not isinstance(outcome, TransferOutcome):
            return
        item = self._table.item(row, 4)
        if item is not None:
            item.setText(outcome.status)
            item.setToolTip(outcome.status or outcome.reason)
        self._refresh_metrics()

    def _on_transfer_done(
        self,
        completed: int,
        skipped: int,
        failed: int,
        log_lines: list,
    ) -> None:
        label = "移动" if self._mode_value() == MODE_MOVE else "复制"
        lines = [f"方式：{label}"] + [str(line) for line in log_lines]
        lines.append(
            f"合计：完成 {completed}，跳过 {skipped}，失败 {failed}"
        )
        self._services.log_action("文件夹对比", f"{label}文件夹", lines)
        self._progress.setValue(self._progress.maximum())
        prefix = "已停止" if self._stop_requested else f"{label}完成"
        self._status.setText(
            f"{prefix}：完成 {completed}，跳过 {skipped}，失败 {failed}。"
        )

    def _on_worker_finished(self) -> None:
        worker = self._worker
        self._worker = None
        if worker is not None:
            worker.deleteLater()
        self._set_running(False)

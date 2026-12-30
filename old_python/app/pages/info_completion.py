"""音声：信息补全（RJ / 语言版本 / 声优 / 全年龄 / 标题文件夹）。"""

from __future__ import annotations

import os
import time
from pathlib import Path

from PySide6.QtCore import QThread, Signal
from PySide6.QtWidgets import (
    QHBoxLayout,
    QHeaderView,
    QLineEdit,
    QProgressBar,
    QTableWidget,
    QTableWidgetItem,
    QWidget,
)

from ..core.audio_info import (
    AudioInfoError,
    build_folder_name,
    extract_rj_code,
    fetch_work_info,
    should_mark_all_ages,
)
from ..core.naming import (
    resolve_file_target,
    split_file_suffix,
    to_valid_filename,
    validate_separator,
)
from ..core.proxy import MODE_CUSTOM, MODE_LABELS, ProxyConfig
from ..core.work_folder import organize_title_folder, resolve_target
from ..message_box import QMessageBox
from ..services import AppServices
from ..widgets import (
    BusyButton,
    CheckBox,
    PathPicker,
    SpinBox,
    ThemedComboBox,
    configure_table,
    field,
    secondary_button,
    status_label,
)
from .base import BasePage, stop_worker

_TEST_RJ = "RJ01755831"


class _InfoWorker(QThread):
    update = Signal(int, str, str, str)  # row, target, title, status
    progress = Signal(int, int)
    done = Signal(int, int)

    def __init__(
        self,
        folders: list[Path],
        mark_all_ages: bool,
        voice_separator: str,
        all_ages_separator: str,
        proxy: ProxyConfig,
        services: AppServices,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._entries = folders
        self._mark_all_ages = mark_all_ages
        self._voice_separator = voice_separator
        self._all_ages_separator = all_ages_separator
        self._proxy = proxy
        self._services = services
        self._cancelled = False

    def cancel(self) -> None:
        self._cancelled = True

    # ---------------- 主流程 ----------------
    def run(self) -> None:
        total = len(self._entries)
        success = 0
        failed = 0

        for index, entry in enumerate(self._entries):
            if self._cancelled:
                break
            self.update.emit(index, "—", "—", "加载网页中")
            if self._process(index, entry):
                success += 1
            else:
                failed += 1

            if index < total - 1 and not self._cancelled:
                time.sleep(2.0 + (index % 3) * 0.7)
            self.progress.emit(index + 1, total)

        self.done.emit(success, failed)

    def _process(self, index: int, entry: Path) -> bool:
        rj_code = extract_rj_code(entry.name) or ""

        try:
            info = fetch_work_info(rj_code, self._proxy)
        except AudioInfoError as exc:
            self._fail(index, entry, str(exc))
            return False

        if not info.voice_actors:
            self._fail(index, entry, "页面中未找到声优")
            return False

        jp_code = info.jp_code or rj_code
        target_name = build_folder_name(
            jp_code,
            info.cn_code,
            info.voice_actors,
            should_mark_all_ages(self._mark_all_ages, info),
            self._voice_separator,
            self._all_ages_separator,
        )
        if not target_name:
            self._fail(index, entry, "无法生成合法名称")
            return False

        title_name = to_valid_filename(info.title)
        shown_title = title_name or "—"

        if entry.is_file():
            return self._process_file(index, entry, target_name, shown_title)

        folder = entry
        current = folder
        duplicated = False
        if target_name != folder.name:
            target_path, duplicated = resolve_target(folder.parent, target_name)
            display_name = target_path.name
            self.update.emit(index, display_name, shown_title, "修改中")
            try:
                folder.rename(target_path)
            except OSError as exc:
                self.update.emit(index, display_name, shown_title, f"失败：{exc}")
                self._services.log_action(
                    "信息补全", "处理失败", [f"{folder}：{exc}"]
                )
                return False
            current = target_path
            target_name = display_name
            self._services.log_action(
                "信息补全",
                "重命名文件夹",
                [
                    f"{folder} -> {target_path}"
                    + ("（已存在同名作品，追加标记）" if duplicated else "")
                ],
            )

        suffix = "（已存在同名作品）" if duplicated else ""

        if not title_name:
            self.update.emit(
                index, target_name, "—", f"已完成：页面未提供标题{suffix}"
            )
            return True

        result = organize_title_folder(current, info.title)
        if not result.ok:
            self.update.emit(
                index, target_name, shown_title, f"失败：{result.detail}"
            )
            self._services.log_action(
                "信息补全",
                "整理标题文件夹失败",
                [f"{current}：{result.detail}"],
            )
            return False

        self._services.log_action(
            "信息补全",
            "整理标题文件夹",
            [f"{current} -> {current / result.target}：{result.detail}"],
        )
        self.update.emit(index, target_name, shown_title, f"已完成{suffix}")
        return True

    def _process_file(
        self, index: int, entry: Path, target_name: str, shown_title: str
    ) -> bool:
        """压缩包等文件：只重命名外层，保留扩展名 / 分卷标识，不整理内部。"""
        original_suffix = split_file_suffix(entry.name)[1]
        desired = entry.parent / f"{target_name}{original_suffix}"
        same_name = desired.name == entry.name
        case_only = (
            not same_name
            and os.path.normcase(str(desired)) == os.path.normcase(str(entry))
        )

        duplicated = False
        changed = False
        current = entry
        if not same_name:
            if case_only:
                target_path = desired
            else:
                target_path, duplicated = resolve_file_target(
                    entry.parent, target_name, original_suffix
                )
            display_name = target_path.name
            self.update.emit(index, display_name, shown_title, "修改中")
            try:
                os.rename(entry, target_path)
            except OSError as exc:
                self.update.emit(
                    index, display_name, shown_title, f"失败：{exc}"
                )
                self._services.log_action(
                    "信息补全", "处理失败", [f"{entry}：{exc}"]
                )
                return False
            current = target_path
            changed = True
            self._services.log_action(
                "信息补全",
                "重命名文件",
                [
                    f"{entry} -> {target_path}"
                    + ("（已存在同名作品，追加标记）" if duplicated else "")
                ],
            )

        if not changed:
            self._services.log_action(
                "信息补全", "文件无需改名", [str(entry)]
            )

        suffix = "（已存在同名作品）" if duplicated else ""
        self.update.emit(
            index, current.name, shown_title, f"已完成{suffix}"
        )
        return True

    def _fail(self, index: int, entry: Path, reason: str) -> None:
        self.update.emit(index, "—", "—", f"失败：{reason}")
        self._services.log_action(
            "信息补全", "处理失败", [f"{entry}：{reason}"]
        )


class _ProxyTestWorker(QThread):
    tested = Signal(bool, str)

    def __init__(self, proxy: ProxyConfig, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self._proxy = proxy

    def run(self) -> None:
        started = time.monotonic()
        try:
            info = fetch_work_info(_TEST_RJ, self._proxy, timeout=15, retries=1)
        except AudioInfoError as exc:
            self.tested.emit(False, str(exc))
            return
        except Exception as exc:  # 兜住未预期的网络异常
            self.tested.emit(False, str(exc))
            return

        elapsed = time.monotonic() - started
        title = info.title or "（无标题）"
        self.tested.emit(True, f"连接正常，耗时 {elapsed:.1f} 秒：{title}")


class InfoCompletionPage(BasePage):
    def __init__(
        self,
        services: AppServices,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._services = services
        self._worker: _InfoWorker | None = None
        self._test_worker: _ProxyTestWorker | None = None
        self._skipped_no_rj = 0
        self._stop_requested = False

        body = self.add_card()

        self._root = PathPicker("选择作品根目录", "dir")
        body.addWidget(field("扫描根目录", self._root))

        separators = QHBoxLayout()
        separators.setSpacing(12)
        self._voice_separator = QLineEdit("-")
        self._voice_separator.setMaxLength(4)
        self._voice_separator.setFixedWidth(120)
        self._all_ages_separator = QLineEdit("+")
        self._all_ages_separator.setMaxLength(4)
        self._all_ages_separator.setFixedWidth(120)
        separators.addWidget(field("声优分隔符", self._voice_separator))
        separators.addWidget(field("全年龄分隔符", self._all_ages_separator))
        separators.addStretch(1)
        body.addLayout(separators)

        self._mark_all_ages = CheckBox(
            "按作品标记全年龄（仅 DLsite 标注「全年齢」时添加）"
        )
        body.addWidget(self._mark_all_ages)

        actions = QHBoxLayout()
        self._start_button = BusyButton("开始补全")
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

        self._status = status_label("请选择作品根目录（文件夹或压缩包）。")
        body.addWidget(self._status)

        self._build_proxy_card()

        result_body = self.add_card("处理过程", expand=True)

        self._table = QTableWidget(0, 4)
        self._table.setHorizontalHeaderLabels(
            ["源条目", "标题", "修改后", "状态"]
        )
        configure_table(self._table)
        header = self._table.horizontalHeader()
        header.setSectionResizeMode(0, QHeaderView.ResizeMode.Stretch)
        header.setSectionResizeMode(1, QHeaderView.ResizeMode.Stretch)
        header.setSectionResizeMode(2, QHeaderView.ResizeMode.Stretch)
        header.setSectionResizeMode(3, QHeaderView.ResizeMode.Interactive)
        self._table.setColumnWidth(3, 260)
        self._table.setMinimumHeight(260)
        result_body.addWidget(self._table)

    # ---------------- 网络代理 ----------------
    def _build_proxy_card(self) -> None:
        config = self._services.proxy_config
        body = self.add_card(
            "网络",
            "访问 DLsite 使用的代理；选「跟随系统」或「直连」时无需填地址。",
        )

        first = QHBoxLayout()
        first.setSpacing(12)
        self._proxy_mode = ThemedComboBox()
        for key, label in MODE_LABELS.items():
            self._proxy_mode.addItem(label, key)
        index = self._proxy_mode.findData(config.mode)
        self._proxy_mode.setCurrentIndex(max(0, index))

        self._proxy_scheme = ThemedComboBox()
        self._proxy_scheme.addItem("HTTP", "http")
        self._proxy_scheme.addItem("SOCKS5", "socks5")
        self._proxy_scheme.setCurrentIndex(0 if config.scheme == "http" else 1)

        self._proxy_host = QLineEdit(config.host)
        self._proxy_host.setPlaceholderText("192.168.5.43")
        self._proxy_host.setFixedWidth(180)

        self._proxy_port = SpinBox()
        self._proxy_port.setRange(1, 65535)
        self._proxy_port.setValue(config.port or 8899)
        self._proxy_port.setFixedWidth(100)

        first.addWidget(field("代理模式", self._proxy_mode))
        first.addWidget(field("类型", self._proxy_scheme))
        first.addWidget(field("地址", self._proxy_host))
        first.addWidget(field("端口", self._proxy_port))
        first.addStretch(1)
        body.addLayout(first)

        second = QHBoxLayout()
        second.setSpacing(12)
        self._proxy_user = QLineEdit(config.username)
        self._proxy_user.setPlaceholderText("可留空")
        self._proxy_user.setFixedWidth(160)
        self._proxy_password = QLineEdit(config.password)
        self._proxy_password.setPlaceholderText("可留空")
        self._proxy_password.setEchoMode(QLineEdit.EchoMode.Password)
        self._proxy_password.setFixedWidth(160)
        self._proxy_test = BusyButton("测试连接")
        self._proxy_test.setObjectName("secondaryButton")
        self._proxy_test.clicked.connect(self._test_proxy)

        button_holder = field("连通性", self._proxy_test)

        self._proxy_hint = status_label("")

        second.addWidget(field("用户名", self._proxy_user))
        second.addWidget(field("密码", self._proxy_password))
        second.addWidget(button_holder)
        second.addWidget(self._proxy_hint, 1)
        body.addLayout(second)

        self._proxy_mode.currentIndexChanged.connect(self._on_proxy_changed)
        self._proxy_scheme.currentIndexChanged.connect(self._on_proxy_changed)
        for line in (self._proxy_host, self._proxy_user, self._proxy_password):
            line.editingFinished.connect(self._on_proxy_changed)
        self._proxy_port.valueChanged.connect(self._on_proxy_changed)

        self._apply_proxy_enabled()

    def _current_proxy(self) -> ProxyConfig:
        return ProxyConfig(
            mode=str(self._proxy_mode.currentData() or MODE_CUSTOM),
            scheme=str(self._proxy_scheme.currentData() or "http"),
            host=self._proxy_host.text().strip(),
            port=self._proxy_port.value(),
            username=self._proxy_user.text().strip(),
            password=self._proxy_password.text(),
        )

    def _apply_proxy_enabled(self) -> None:
        custom = self._current_proxy().mode == MODE_CUSTOM
        for widget in (
            self._proxy_scheme,
            self._proxy_host,
            self._proxy_port,
            self._proxy_user,
            self._proxy_password,
        ):
            widget.setEnabled(custom and not self.is_busy())
        self._proxy_test.setEnabled(self._test_worker is None)

    def _on_proxy_changed(self) -> None:
        self._services.set_proxy(self._current_proxy())
        self._apply_proxy_enabled()

    def _test_proxy(self) -> None:
        if self._test_worker is not None and self._test_worker.isRunning():
            return
        config = self._current_proxy()
        error = config.validate()
        if error:
            QMessageBox.warning(self, "代理设置不完整", error)
            return

        self._services.set_proxy(config)
        self._proxy_test.set_busy(True)
        self._proxy_hint.setText(f"正在通过 {config.describe()} 访问 DLsite…")
        worker = _ProxyTestWorker(config, self)
        worker.tested.connect(self._on_proxy_tested)
        worker.finished.connect(worker.deleteLater)
        self._test_worker = worker
        worker.start()

    def _on_proxy_tested(self, ok: bool, message: str) -> None:
        self._proxy_test.set_busy(False)
        self._test_worker = None
        self._proxy_hint.setText(("✓ " if ok else "✗ ") + message)
        self._services.log_action(
            "信息补全",
            "测试代理连接",
            [f"{self._current_proxy().describe()}：{message}"],
        )

    # ---------------- 任务状态 ----------------
    def is_busy(self) -> bool:
        return self._worker is not None and self._worker.isRunning()

    def shutdown(self) -> None:
        stop_worker(self._worker)
        stop_worker(self._test_worker)

    def _set_running(self, running: bool) -> None:
        self._start_button.set_busy(running)
        self._stop_button.setEnabled(running)
        self._root.setEnabled(not running)
        self._voice_separator.setEnabled(not running)
        self._all_ages_separator.setEnabled(not running)
        self._mark_all_ages.setEnabled(not running)
        self._proxy_mode.setEnabled(not running)
        self._apply_proxy_enabled()

    def _start(self) -> None:
        root_text = self._root.path()
        if not root_text or not Path(root_text).is_dir():
            QMessageBox.warning(self, "目录无效", "请选择一个存在的作品根目录。")
            return

        voice_sep = self._voice_separator.text()
        all_sep = self._all_ages_separator.text()
        for label, value in (
            ("声优分隔符", voice_sep),
            ("全年龄分隔符", all_sep),
        ):
            error = validate_separator(value)
            if error:
                QMessageBox.warning(self, "输入不合法", f"{label}：{error}")
                return

        proxy = self._current_proxy()
        proxy_error = proxy.validate()
        if proxy_error:
            QMessageBox.warning(self, "代理设置不完整", proxy_error)
            return
        self._services.set_proxy(proxy)

        root = Path(root_text)
        try:
            entries = sorted(
                (
                    path
                    for path in root.iterdir()
                    if path.is_dir() or path.is_file()
                ),
                key=lambda path: path.name.casefold(),
            )
        except OSError as exc:
            QMessageBox.warning(self, "读取失败", f"无法读取目录：{exc}")
            return

        folder_count = sum(1 for path in entries if path.is_dir())
        file_count = len(entries) - folder_count

        candidates: list[Path] = []
        self._skipped_no_rj = 0
        for entry in entries:
            if extract_rj_code(entry.name):
                candidates.append(entry)
            else:
                self._skipped_no_rj += 1

        self._table.setRowCount(0)
        for entry in candidates:
            row = self._table.rowCount()
            self._table.insertRow(row)
            source_item = QTableWidgetItem(entry.name)
            source_item.setToolTip(str(entry))
            self._table.setItem(row, 0, source_item)
            self._table.setItem(row, 1, QTableWidgetItem("—"))
            self._table.setItem(row, 2, QTableWidgetItem("—"))
            self._table.setItem(row, 3, QTableWidgetItem("等待处理"))

        scan_summary = (
            f"共读取 {folder_count} 个文件夹、{file_count} 个文件："
            f"待处理 {len(candidates)}，无 RJ {self._skipped_no_rj}。"
        )

        if not candidates:
            self._progress.setRange(0, 1)
            self._progress.setValue(0)
            self._status.setText(scan_summary + " 没有需要处理的条目。")
            return

        self._stop_requested = False
        self._progress.setRange(0, len(candidates))
        self._progress.setValue(0)
        self._status.setText(
            scan_summary + f" 使用{proxy.describe()}，正在处理…"
        )
        self._set_running(True)

        worker = _InfoWorker(
            candidates,
            mark_all_ages=self._mark_all_ages.isChecked(),
            voice_separator=voice_sep,
            all_ages_separator=all_sep,
            proxy=proxy,
            services=self._services,
            parent=self,
        )
        worker.update.connect(self._on_update)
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
            self._status.setText("正在停止（当前条目完成后停止）…")

    def _on_update(self, index: int, target: str, title: str, status: str) -> None:
        if not (0 <= index < self._table.rowCount()):
            return

        for column, value in ((1, title), (2, target), (3, status)):
            item = self._table.item(index, column)
            if item is None:
                continue
            if column == 3 or value != "—":
                item.setText(value)
                item.setToolTip(value)

        if status == "加载网页中":
            self._table.scrollToItem(self._table.item(index, 0))

    def _on_progress(self, current: int, total: int) -> None:
        self._progress.setRange(0, max(1, total))
        self._progress.setValue(current)
        self._status.setText(f"正在处理 {current}/{total}…")

    def _on_done(self, success: int, failed: int) -> None:
        self._progress.setValue(self._progress.maximum())
        prefix = "已停止" if self._stop_requested else "处理完成"
        self._status.setText(
            f"{prefix}：成功 {success}，失败 {failed}；"
            f"无 RJ 跳过 {self._skipped_no_rj}。"
        )
        self._stop_button.setEnabled(False)

    def _on_worker_finished(self) -> None:
        worker = self._worker
        self._worker = None
        if worker is not None:
            worker.deleteLater()
        self._set_running(False)

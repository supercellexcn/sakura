"""音声：乱码文件名恢复（先测试，后运行）。"""

from __future__ import annotations

from ..message_box import QMessageBox

from pathlib import Path

from PySide6.QtCore import Qt
from PySide6.QtWidgets import (
    QApplication,
    QHBoxLayout,
    QPlainTextEdit,
    QSizePolicy,
    QWidget,
)

from ..core.garbled_restore import apply_renames, collect_renames
from ..services import AppServices
from ..widgets import PathPicker, field, primary_button, secondary_button, status_label
from .base import BasePage


class GarbledRestorePage(BasePage):
    def __init__(
        self,
        services: AppServices,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._services = services
        self._tested_root: Path | None = None
        self._valid_count = 0

        body = self.add_card(
            "",
            "此操作不可逆，请先点「测试」确认结果，并提前备份。",
        )

        self._root = PathPicker("选择需要修复的文件夹", "dir")
        body.addWidget(field("目标文件夹", self._root))

        actions = QHBoxLayout()
        self._test_button = secondary_button("测试")
        self._test_button.clicked.connect(self._test)
        self._run_button = primary_button("运行")
        self._run_button.setEnabled(False)
        self._run_button.clicked.connect(self._run)
        actions.addWidget(self._test_button)
        actions.addWidget(self._run_button)
        actions.addStretch(1)
        body.addLayout(actions)

        self._status = status_label("请选择文件夹，并先执行测试。")
        body.addWidget(self._status)

        result_body = self.add_card("结果", expand=True)
        self._result = QPlainTextEdit()
        self._result.setReadOnly(True)
        self._result.setPlaceholderText("测试结果会显示在这里……")
        self._result.setSizePolicy(
            QSizePolicy.Policy.Expanding,
            QSizePolicy.Policy.Expanding,
        )
        self._result.setMinimumHeight(260)
        result_body.addWidget(self._result)

        self._root.pathChanged.connect(self._on_path_changed)

    def _on_path_changed(self, _path: str) -> None:
        self._tested_root = None
        self._valid_count = 0
        self._run_button.setEnabled(False)
        self._result.clear()
        self._status.setText("文件夹已变更，请先测试。")

    def _valid_root(self) -> Path | None:
        text = self._root.path()
        if not text:
            QMessageBox.warning(self, "缺少目录", "请先选择需要修复的文件夹。")
            return None
        root = Path(text)
        if not root.is_dir():
            QMessageBox.warning(self, "目录无效", "所选文件夹不存在。")
            return None
        return root

    def _test(self) -> None:
        root = self._valid_root()
        if root is None:
            return

        QApplication.setOverrideCursor(Qt.CursorShape.WaitCursor)
        try:
            items = collect_renames(root)
        finally:
            QApplication.restoreOverrideCursor()

        valid_items = [item for item in items if item.valid]
        lines = [
            f"测试结果（未修改）：发现 {len(items)} 个候选，"
            f"其中 {len(valid_items)} 个可执行。",
            "",
        ]

        if not items:
            lines.append("没有发现需要恢复的名称。")
        else:
            for item in items:
                relative = item.path.relative_to(root).as_posix()
                suffix = "" if item.valid else f"    （{item.reason}）"
                lines.append(
                    f"[{item.kind}] {relative}  ->  {item.new_name}{suffix}"
                )

        self._result.setPlainText("\n".join(lines))
        self._tested_root = root
        self._valid_count = len(valid_items)
        self._run_button.setEnabled(bool(valid_items))

        if valid_items:
            self._status.setText(
                f"测试完成：{len(valid_items)} 项可恢复；确认后会实际修改。"
            )
        else:
            self._status.setText("测试完成：没有可执行的修改，运行按钮保持禁用。")

    def _run(self) -> None:
        root = self._valid_root()
        if root is None:
            return
        if self._tested_root != root or self._valid_count <= 0:
            QMessageBox.warning(self, "尚未测试", "请先对当前文件夹执行测试。")
            self._run_button.setEnabled(False)
            return

        QApplication.setOverrideCursor(Qt.CursorShape.WaitCursor)
        try:
            items = apply_renames(root)
        finally:
            QApplication.restoreOverrideCursor()

        success = sum(1 for item in items if item.status == "成功")
        skipped = len(items) - success

        lines = [
            f"运行结果：成功 {success}，跳过/失败 {skipped}。",
            "",
        ]
        if not items:
            lines.append("没有执行任何修改。")
        else:
            for item in items:
                relative = item.path.relative_to(root).as_posix()
                lines.append(
                    f"[{item.kind}] {relative}  ->  {item.new_name}"
                    f"    （{item.status}）"
                )

        self._result.setPlainText("\n".join(lines))
        self._status.setText(
            f"处理完成：成功 {success}，跳过/失败 {skipped}。"
        )

        if items:
            self._services.log_action(
                "乱码恢复",
                "重命名",
                [
                    f"{item.path} -> {item.path.with_name(item.new_name)}"
                    f"（{item.status}）"
                    for item in items
                ],
            )

        self._tested_root = None
        self._valid_count = 0
        self._run_button.setEnabled(False)

"""文件：批量重命名。

三段式工作流：范围与排序 -> 可增删排序的规则链 -> 实时预览与安全执行。
"""

from __future__ import annotations

import json
from datetime import datetime
from pathlib import Path

from PySide6.QtCore import QPointF, Qt, QSettings, QThread, QTimer, Signal
from PySide6.QtGui import QPainter, QPalette, QPen
from PySide6.QtWidgets import (
    QAbstractItemView,
    QFileDialog,
    QGridLayout,
    QHBoxLayout,
    QHeaderView,
    QLabel,
    QLineEdit,
    QProgressBar,
    QPushButton,
    QTableWidget,
    QTableWidgetItem,
    QVBoxLayout,
    QWidget,
)

from ..core.batch_rename import (
    BUILTIN_PRESETS,
    CONFLICT_CHOICES,
    RULE_SPECS,
    SORT_CHOICES,
    STATUS_DONE,
    STATUS_OK,
    STATUS_SKIP,
    ApplyResult,
    FieldSpec,
    Rule,
    RuleError,
    RenameItem,
    RenameOptions,
    apply_plan,
    build_plan,
    default_params,
    export_manifest,
    load_manifest,
    resolve_plan,
    rule_spec,
    rules_from_json,
    rules_to_json,
    undo_rename,
    verify_snapshot,
)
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
    primary_button,
    secondary_button,
    status_label,
)
from .base import BasePage, stop_worker

_PRESET_KEY = "batch_rename/presets"
_LAST_RULES_KEY = "batch_rename/last_rules"
_MAX_PREVIEW_ROWS = 3000


def _clear_layout(layout) -> None:
    while layout.count():
        child = layout.takeAt(0)
        widget = child.widget()
        if widget is not None:
            widget.setParent(None)
            widget.deleteLater()


def _check_field(box: QWidget) -> QWidget:
    """给自带文字的复选框补上与 field() 一致的「标签 + 控件」结构，保证网格对齐。"""
    container = QWidget()
    layout = QVBoxLayout(container)
    layout.setContentsMargins(0, 0, 0, 0)
    layout.setSpacing(6)
    placeholder = QLabel(" ")
    placeholder.setObjectName("fieldLabel")
    layout.addWidget(placeholder)
    layout.addWidget(box)
    return container


class _IconButton(QPushButton):
    """规则行的方形小按钮。

    全局 QSS 给 #secondaryButton 设了左右各 16px 的 padding，固定宽度的小按钮
    内容区会被挤成 0，导致文字 / setIcon 都看不见。这里在 QSS 背景之上自绘图标，
    颜色取自当前调色板，深浅主题与悬停态都清晰。
    """

    def __init__(self, glyph: str, tooltip: str, parent: QWidget | None = None) -> None:
        super().__init__("", parent)
        self._glyph = glyph
        self.setObjectName("secondaryButton")
        self.setFixedSize(30, 30)
        self.setToolTip(tooltip)
        self.setAccessibleName(tooltip)
        self.setCursor(Qt.CursorShape.PointingHandCursor)

    def paintEvent(self, event) -> None:
        super().paintEvent(event)
        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        role = (
            QPalette.ColorRole.Highlight
            if self.underMouse()
            else QPalette.ColorRole.WindowText
        )
        pen = QPen(self.palette().color(role))
        pen.setWidthF(1.8)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        pen.setJoinStyle(Qt.PenJoinStyle.RoundJoin)
        painter.setPen(pen)

        cx, cy = self.width() / 2, self.height() / 2
        radius = 5.0
        if self._glyph == "close":
            painter.drawLine(
                QPointF(cx - radius, cy - radius), QPointF(cx + radius, cy + radius)
            )
            painter.drawLine(
                QPointF(cx + radius, cy - radius), QPointF(cx - radius, cy + radius)
            )
        else:
            upward = self._glyph == "up"
            tip = cy - radius if upward else cy + radius
            base = cy + radius if upward else cy - radius
            wing = cy - radius + 4 if upward else cy + radius - 4
            painter.drawLine(QPointF(cx, base), QPointF(cx, tip))
            painter.drawLine(QPointF(cx - radius + 1, wing), QPointF(cx, tip))
            painter.drawLine(QPointF(cx + radius - 1, wing), QPointF(cx, tip))
        painter.end()


def _align(layout, *widgets) -> None:
    """同一行内的控件统一垂直居中，避免有无标签的控件高低错位。"""
    for widget in widgets:
        layout.setAlignment(widget, Qt.AlignmentFlag.AlignVCenter)


# ---------------- 规则行 ----------------

class _RuleRow(QWidget):
    changed = Signal()
    removeRequested = Signal(object)
    moveRequested = Signal(object, int)

    def __init__(self, rule: Rule | None = None, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setObjectName("ruleRow")
        self._loading = False
        self._editors: dict[str, QWidget] = {}

        outer = QVBoxLayout(self)
        outer.setContentsMargins(12, 10, 12, 10)
        outer.setSpacing(8)

        top = QHBoxLayout()
        top.setSpacing(8)
        self._enable = CheckBox("启用")
        self._enable.setChecked(True)
        self._enable.toggled.connect(self._emit_changed)
        self._kind = ThemedComboBox()
        for spec in RULE_SPECS:
            self._kind.addItem(spec.label, spec.kind)
        self._kind.setMinimumWidth(120)
        self._kind.currentIndexChanged.connect(self._on_kind_changed)
        top.addWidget(self._enable)
        top.addWidget(self._kind)
        top.addStretch(1)

        self._up = _IconButton("up", "上移这条规则")
        self._down = _IconButton("down", "下移这条规则")
        self._remove = _IconButton("close", "删除这条规则")
        self._up.clicked.connect(lambda: self.moveRequested.emit(self, -1))
        self._down.clicked.connect(lambda: self.moveRequested.emit(self, 1))
        self._remove.clicked.connect(lambda: self.removeRequested.emit(self))
        top.addWidget(self._up)
        top.addWidget(self._down)
        top.addWidget(self._remove)
        _align(top, self._enable, self._kind, self._up, self._down, self._remove)
        outer.addLayout(top)

        self._fields = QGridLayout()
        self._fields.setContentsMargins(0, 0, 0, 0)
        self._fields.setHorizontalSpacing(10)
        self._fields.setVerticalSpacing(8)
        outer.addLayout(self._fields)

        self._hint = QLabel()
        self._hint.setObjectName("cardHint")
        self._hint.setWordWrap(True)
        outer.addWidget(self._hint)

        self.set_rule(rule or Rule("replace", True, default_params("replace")))

    # ---------------- 参数控件 ----------------
    def _emit_changed(self, *_args) -> None:
        if not self._loading:
            self.changed.emit()

    def _make_editor(self, spec: FieldSpec) -> QWidget:
        if spec.type == "combo":
            combo = ThemedComboBox()
            for label, value in spec.options:
                combo.addItem(label, value)
            combo.currentIndexChanged.connect(self._emit_changed)
            return combo
        if spec.type == "spin":
            spin = SpinBox()
            spin.setRange(spec.minimum, spec.maximum)
            spin.valueChanged.connect(self._emit_changed)
            return spin
        if spec.type == "check":
            box = CheckBox(spec.label)
            box.toggled.connect(self._emit_changed)
            return box
        edit = QLineEdit()
        edit.setPlaceholderText(spec.placeholder)
        edit.setToolTip(spec.tooltip)
        edit.textChanged.connect(self._emit_changed)
        return edit

    def _rebuild_fields(self, kind: str, values: dict | None = None) -> None:
        _clear_layout(self._fields)
        self._editors.clear()
        spec = rule_spec(kind)
        for index, item in enumerate(spec.fields):
            editor = self._make_editor(item)
            self._editors[item.key] = editor
            if values is not None and item.key in values and values[item.key] is not None:
                self._write(editor, item, values[item.key])
            container = (
                _check_field(editor) if item.type == "check"
                else field(item.label, editor)
            )
            self._fields.addWidget(
                container, index // 3, index % 3, Qt.AlignmentFlag.AlignBottom
            )
        self._hint.setText(spec.description)

    def _write(self, editor: QWidget, spec: FieldSpec, value) -> None:
        if spec.type == "combo":
            for index in range(editor.count()):
                if editor.itemData(index) == value:
                    editor.setCurrentIndex(index)
                    return
            if editor.count():
                editor.setCurrentIndex(0)
        elif spec.type == "spin":
            try:
                editor.setValue(int(value))
            except (TypeError, ValueError):
                editor.setValue(spec.default if isinstance(spec.default, int) else 0)
        elif spec.type == "check":
            editor.setChecked(bool(value))
        else:
            editor.setText("" if value is None else str(value))

    def _read(self, editor: QWidget, spec: FieldSpec):
        if spec.type == "combo":
            return editor.currentData()
        if spec.type == "spin":
            return editor.value()
        if spec.type == "check":
            return editor.isChecked()
        return editor.text()

    def _on_kind_changed(self, *_args) -> None:
        if self._loading:
            return
        self._rebuild_fields(str(self._kind.currentData()))
        self._emit_changed()

    def set_rule(self, rule: Rule) -> None:
        self._loading = True
        try:
            for index in range(self._kind.count()):
                if self._kind.itemData(index) == rule.kind:
                    self._kind.setCurrentIndex(index)
                    break
            self._enable.setChecked(rule.enabled)
            params = default_params(rule.kind)
            params.update(rule.params or {})
            self._rebuild_fields(rule.kind, params)
        finally:
            self._loading = False

    def to_rule(self) -> Rule:
        kind = str(self._kind.currentData())
        params = {}
        for spec in rule_spec(kind).fields:
            editor = self._editors.get(spec.key)
            params[spec.key] = self._read(editor, spec) if editor is not None else spec.default
        return Rule(kind, self._enable.isChecked(), params)


# ---------------- 规则链 ----------------

class _RuleChain(QWidget):
    changed = Signal()

    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self._rows: list[_RuleRow] = []

        outer = QVBoxLayout(self)
        outer.setContentsMargins(0, 0, 0, 0)
        outer.setSpacing(10)

        presets = QHBoxLayout()
        presets.setSpacing(8)
        self.preset_combo = ThemedComboBox()
        self.preset_combo.setMinimumWidth(170)
        self.load_button = secondary_button("载入")
        self.delete_button = secondary_button("删除")
        preset_label = QLabel("预设")
        preset_label.setObjectName("fieldLabel")
        presets.addWidget(preset_label)
        presets.addWidget(self.preset_combo)
        presets.addWidget(self.load_button)
        presets.addWidget(self.delete_button)
        presets.addStretch(1)
        _align(presets, preset_label, self.preset_combo, self.load_button, self.delete_button)
        outer.addLayout(presets)

        actions = QHBoxLayout()
        actions.setSpacing(8)
        self.name_edit = QLineEdit()
        self.name_edit.setPlaceholderText("输入名称可保存当前规则链为预设")
        self.save_button = secondary_button("保存为预设")
        self.add_button = primary_button("+ 添加规则")
        actions.addWidget(self.name_edit, 1)
        actions.addWidget(self.save_button)
        actions.addWidget(self.add_button)
        _align(actions, self.name_edit, self.save_button, self.add_button)
        outer.addLayout(actions)

        self._rows_layout = QVBoxLayout()
        self._rows_layout.setContentsMargins(0, 0, 0, 0)
        self._rows_layout.setSpacing(8)
        outer.addLayout(self._rows_layout)

        self.add_button.clicked.connect(lambda: self.add_rule())

    def add_rule(self, rule: Rule | None = None) -> _RuleRow:
        row = _RuleRow(rule)
        row.changed.connect(self.changed.emit)
        row.removeRequested.connect(self.remove_row)
        row.moveRequested.connect(self.move_row)
        self._rows.append(row)
        self._rows_layout.addWidget(row)
        self.changed.emit()
        return row

    def remove_row(self, row: _RuleRow) -> None:
        if row not in self._rows:
            return
        self._rows.remove(row)
        self._rows_layout.removeWidget(row)
        row.setParent(None)
        row.deleteLater()
        self.changed.emit()

    def move_row(self, row: _RuleRow, delta: int) -> None:
        if row not in self._rows:
            return
        index = self._rows.index(row)
        target = max(0, min(len(self._rows) - 1, index + delta))
        if target == index:
            return
        self._rows.pop(index)
        self._rows.insert(target, row)
        self._rows_layout.removeWidget(row)
        self._rows_layout.insertWidget(target, row)
        self.changed.emit()

    def rules(self) -> list[Rule]:
        return [row.to_rule() for row in self._rows]

    def set_rules(self, rules: list[Rule]) -> None:
        for row in list(self._rows):
            self._rows_layout.removeWidget(row)
            row.setParent(None)
            row.deleteLater()
        self._rows.clear()
        for rule in rules:
            row = _RuleRow(rule)
            row.changed.connect(self.changed.emit)
            row.removeRequested.connect(self.remove_row)
            row.moveRequested.connect(self.move_row)
            self._rows.append(row)
            self._rows_layout.addWidget(row)
        self.changed.emit()


# ---------------- 后台任务 ----------------

class _RenameWorker(QThread):
    progressed = Signal(int, int, str)
    completed = Signal(object)

    def __init__(
        self,
        mode: str,
        items: list[RenameItem],
        options: RenameOptions | None = None,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._mode = mode
        self._items = items
        self._options = options or RenameOptions()
        self._cancelled = False

    def cancel(self) -> None:
        self._cancelled = True

    def _is_cancelled(self) -> bool:
        return self._cancelled

    def _progress(self, current: int, total: int, name: str) -> None:
        self.progressed.emit(current, total, name)

    def run(self) -> None:
        if self._mode == "apply":
            result = apply_plan(
                self._items, self._options,
                progress=self._progress, cancelled=self._is_cancelled,
            )
        else:
            result = undo_rename(
                self._items,
                progress=self._progress, cancelled=self._is_cancelled,
            )
        self.completed.emit(result)


# ---------------- 页面 ----------------

class BatchRenamePage(BasePage):
    def __init__(
        self,
        services: AppServices,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._services = services
        self._settings = QSettings()
        self._worker: _RenameWorker | None = None
        self._worker_mode = ""
        self._plan: list[RenameItem] = []
        self._locked: dict[str, str] = {}
        self._deselected: set[str] = set()
        self._last_applied: list[RenameItem] = []
        self._last_manifest: Path | None = None
        self._loading_table = False
        self._custom_presets: dict[str, str] = self._load_preset_store()

        self._build_scope_card()
        chain_body = self.add_card(
            "规则链", "从上到下依次作用于文件名主体；可增删、排序、单独启停，并保存为预设。"
        )
        self._chain = _RuleChain()
        chain_body.addWidget(self._chain)
        self._build_result_card()
        self._wire_signals()
        self._refresh_preset_items()
        self._restore_rules()
        QTimer.singleShot(0, self._refresh_preview)

    # ---------------- 界面构建 ----------------
    def _build_scope_card(self) -> None:
        body = self.add_card()
        self._folder = PathPicker("选择需要重命名的文件夹", "dir")
        body.addWidget(field("目标文件夹", self._folder))

        row = QHBoxLayout()
        row.setSpacing(10)
        self._sort_by = ThemedComboBox()
        for label, value in SORT_CHOICES:
            self._sort_by.addItem(label, value)
        self._descending = CheckBox("降序")
        self._recursive = CheckBox("包含子文件夹")
        self._include_dirs = CheckBox("一并重命名子文件夹")
        sort_label = QLabel("排序依据")
        sort_label.setObjectName("fieldLabel")
        row.addWidget(sort_label)
        row.addWidget(self._sort_by, 1)
        row.addWidget(self._descending)
        row.addWidget(self._recursive)
        row.addWidget(self._include_dirs)
        row.addStretch(1)
        _align(row, sort_label, self._sort_by, self._descending,
               self._recursive, self._include_dirs)
        body.addLayout(row)

        self._advanced_toggle = CheckBox("显示筛选与编号参数")
        self._advanced_toggle.setChecked(False)
        body.addWidget(self._advanced_toggle)

        self._advanced = QWidget()
        advanced = QGridLayout(self._advanced)
        advanced.setContentsMargins(0, 0, 0, 0)
        advanced.setHorizontalSpacing(10)
        advanced.setVerticalSpacing(8)

        self._include_ext = QLineEdit()
        self._include_ext.setPlaceholderText("留空表示不限，例如 .mp3,.wav")
        self._exclude_ext = QLineEdit()
        self._exclude_ext.setPlaceholderText("例如 .tmp,.log")
        self._name_regex = QLineEdit()
        self._name_regex.setPlaceholderText("仅处理匹配的文件名，留空表示全部")

        self._num_start = SpinBox()
        self._num_start.setRange(0, 999999)
        self._num_start.setValue(1)
        self._num_step = SpinBox()
        self._num_step.setRange(1, 99999)
        self._num_step.setValue(1)
        self._num_width = SpinBox()
        self._num_width.setRange(0, 12)
        self._num_width.setToolTip("模板 {num} 的补零位数，0 = 按文件数量自动决定")
        self._num_style = ThemedComboBox()
        self._num_style.addItem("数字", "number")
        self._num_style.addItem("字母", "letter")
        self._num_style.addItem("罗马数字", "roman")
        self._group_numbering = CheckBox("按父目录分组编号")
        self._group_numbering.setToolTip("模板 {num} / {group} 与编号规则共用")

        self._list_file = PathPicker("选择列表 / CSV 文件（可选）", "file", "文本文件 (*.txt *.csv);;所有文件 (*.*)")
        self._list_delim = ThemedComboBox()
        for label, value in (("每行一个名称", "line"), ("CSV 逗号", "csv"), ("制表符", "tab"), ("分号", "semicolon")):
            self._list_delim.addItem(label, value)
        self._list_header = CheckBox("首行为表头")

        bottom = Qt.AlignmentFlag.AlignBottom
        advanced.addWidget(field("只包含扩展名", self._include_ext), 0, 0, bottom)
        advanced.addWidget(field("排除扩展名", self._exclude_ext), 0, 1, bottom)
        advanced.addWidget(field("文件名正则筛选", self._name_regex), 0, 2, bottom)
        advanced.addWidget(field("编号起点", self._num_start), 1, 0, bottom)
        advanced.addWidget(field("编号步长", self._num_step), 1, 1, bottom)
        advanced.addWidget(field("编号补零位数", self._num_width), 1, 2, bottom)
        advanced.addWidget(field("模板 {num} 样式", self._num_style), 2, 0, bottom)
        advanced.addWidget(_check_field(self._group_numbering), 2, 1, bottom)
        advanced.addWidget(field("列表映射文件", self._list_file), 3, 0, 1, 2, bottom)
        advanced.addWidget(field("列表分隔方式", self._list_delim), 3, 2, bottom)
        advanced.addWidget(_check_field(self._list_header), 4, 0, bottom)
        self._advanced.setVisible(False)
        body.addWidget(self._advanced)

        self._scan_label = status_label("选择文件夹后会自动生成预览。")
        body.addWidget(self._scan_label)

    def _build_result_card(self) -> None:
        body = self.add_card("预览与执行", expand=True)

        tools = QHBoxLayout()
        tools.setSpacing(8)
        self._conflict = ThemedComboBox()
        for label, value in CONFLICT_CHOICES:
            self._conflict.addItem(label, value)
        self._refresh_button = secondary_button("刷新预览")
        self._select_all = secondary_button("全选")
        self._invert = secondary_button("反选")
        self._fix_conflicts = secondary_button("一键解决冲突")
        self._clear_manual = secondary_button("清除手改")
        conflict_label = QLabel("冲突策略")
        conflict_label.setObjectName("fieldLabel")
        tools.addWidget(conflict_label)
        tools.addWidget(self._conflict, 1)
        tools.addWidget(self._refresh_button)
        tools.addWidget(self._select_all)
        tools.addWidget(self._invert)
        tools.addWidget(self._fix_conflicts)
        tools.addWidget(self._clear_manual)
        tools.addStretch(1)
        _align(tools, conflict_label, self._conflict, self._refresh_button,
               self._select_all, self._invert, self._fix_conflicts, self._clear_manual)
        body.addLayout(tools)

        extra = QHBoxLayout()
        extra.setSpacing(8)
        self._export_button = secondary_button("导出撤销清单")
        self._import_undo_button = secondary_button("导入清单撤销…")
        self._undo_button = secondary_button("撤销本次重命名")
        self._undo_button.setEnabled(False)
        extra.addWidget(self._export_button)
        extra.addWidget(self._import_undo_button)
        extra.addWidget(self._undo_button)
        extra.addStretch(1)
        _align(extra, self._export_button, self._import_undo_button, self._undo_button)
        body.addLayout(extra)

        self._table = QTableWidget(0, 5)
        self._table.setHorizontalHeaderLabels(["", "原文件名", "新文件名", "状态", "说明"])
        configure_table(self._table)
        # 仅「新文件名」列允许双击就地编辑；勾选列由点击手动切换
        self._table.setEditTriggers(
            QAbstractItemView.EditTrigger.DoubleClicked
            | QAbstractItemView.EditTrigger.SelectedClicked
        )
        header = self._table.horizontalHeader()
        header.setSectionResizeMode(0, QHeaderView.ResizeMode.Fixed)
        self._table.setColumnWidth(0, 38)
        header.setSectionResizeMode(1, QHeaderView.ResizeMode.Stretch)
        header.setSectionResizeMode(2, QHeaderView.ResizeMode.Stretch)
        header.setSectionResizeMode(3, QHeaderView.ResizeMode.ResizeToContents)
        header.setSectionResizeMode(4, QHeaderView.ResizeMode.Interactive)
        self._table.setColumnWidth(4, 200)
        self._table.setMinimumHeight(240)
        body.addWidget(self._table)

        # 全局 QSS 把 QProgressBar 高度锁成 8px，条内文字会被裁切；
        # 进度文字改由紧邻上方的标签完整显示。
        self._progress_label = status_label("进度：等待操作")
        body.addWidget(self._progress_label)
        self._progress = QProgressBar()
        self._progress.setRange(0, 1)
        self._progress.setValue(0)
        self._progress.setTextVisible(False)
        body.addWidget(self._progress)

        self._summary = status_label("设置范围与规则后自动生成预览。")
        body.addWidget(self._summary)

        actions = QHBoxLayout()
        actions.setSpacing(8)
        self._run_button = BusyButton("执行重命名")
        self._run_button.setObjectName("primaryButton")
        self._run_button.setEnabled(False)
        self._stop_button = secondary_button("停止")
        self._stop_button.setEnabled(False)
        actions.addWidget(self._run_button)
        actions.addWidget(self._stop_button)
        actions.addStretch(1)
        _align(actions, self._run_button, self._stop_button)
        body.addLayout(actions)

        self._status = status_label("")
        body.addWidget(self._status)

    # ---------------- 信号 ----------------
    def _wire_signals(self) -> None:
        self._preview_timer = QTimer(self)
        self._preview_timer.setSingleShot(True)
        self._preview_timer.setInterval(180)
        self._preview_timer.timeout.connect(self._refresh_preview)

        watched = (
            (self._folder, "pathChanged"),
            (self._sort_by, "currentIndexChanged"),
            (self._descending, "toggled"),
            (self._recursive, "toggled"),
            (self._include_dirs, "toggled"),
            (self._include_ext, "textChanged"),
            (self._exclude_ext, "textChanged"),
            (self._name_regex, "textChanged"),
            (self._num_start, "valueChanged"),
            (self._num_step, "valueChanged"),
            (self._num_width, "valueChanged"),
            (self._num_style, "currentIndexChanged"),
            (self._group_numbering, "toggled"),
            (self._list_file, "pathChanged"),
            (self._list_delim, "currentIndexChanged"),
            (self._list_header, "toggled"),
            (self._conflict, "currentIndexChanged"),
            (self._chain, "changed"),
        )
        for widget, signal_name in watched:
            getattr(widget, signal_name).connect(self._schedule_preview)

        self._advanced_toggle.toggled.connect(self._advanced.setVisible)
        self._refresh_button.clicked.connect(self._refresh_preview)
        self._select_all.clicked.connect(lambda: self._set_selection(True))
        self._invert.clicked.connect(self._invert_selection)
        self._fix_conflicts.clicked.connect(self._auto_fix_conflicts)
        self._clear_manual.clicked.connect(self._clear_manual_edits)
        self._export_button.clicked.connect(self._export_undo_manifest)
        self._import_undo_button.clicked.connect(self._import_undo_manifest)
        self._undo_button.clicked.connect(self._undo_last)
        self._run_button.clicked.connect(self._start_apply)
        self._stop_button.clicked.connect(self._stop_worker)

        self._table.cellClicked.connect(self._on_cell_clicked)
        self._table.itemChanged.connect(self._on_item_changed)

        self._chain.load_button.clicked.connect(self._load_preset)
        self._chain.save_button.clicked.connect(self._save_preset)
        self._chain.delete_button.clicked.connect(self._delete_preset)

    def _schedule_preview(self, *_args) -> None:
        if self.is_busy():
            return
        self._preview_timer.start()

    # ---------------- 任务状态 ----------------
    def is_busy(self) -> bool:
        return self._worker is not None and self._worker.isRunning()

    def shutdown(self) -> None:
        stop_worker(self._worker)

    # ---------------- 预设 ----------------
    def _load_preset_store(self) -> dict[str, str]:
        try:
            raw = json.loads(str(self._settings.value(_PRESET_KEY, "{}") or "{}"))
            return {str(k): str(v) for k, v in raw.items()} if isinstance(raw, dict) else {}
        except (TypeError, ValueError):
            return {}

    def _refresh_preset_items(self) -> None:
        combo = self._chain.preset_combo
        combo.clear()
        for name in BUILTIN_PRESETS:
            combo.addItem(name, ("builtin", name))
        for name in self._custom_presets:
            combo.addItem(f"{name}（自定义）", ("custom", name))

    def _restore_rules(self) -> None:
        saved = str(self._settings.value(_LAST_RULES_KEY, "") or "")
        rules = rules_from_json(saved) if saved else []
        if not rules:
            rules = [Rule(r.kind, r.enabled, dict(r.params))
                     for r in BUILTIN_PRESETS["统一编号 + 保留原名"]]
        self._chain.set_rules(rules)

    def _persist_rules(self) -> None:
        self._settings.setValue(_LAST_RULES_KEY, rules_to_json(self._chain.rules()))

    def _preset_target(self):
        return self._chain.preset_combo.currentData()

    def _load_preset(self) -> None:
        target = self._preset_target()
        if not target:
            return
        scope, name = target
        if scope == "builtin":
            rules = [Rule(r.kind, r.enabled, dict(r.params)) for r in BUILTIN_PRESETS.get(name, [])]
        else:
            rules = rules_from_json(self._custom_presets.get(name, "[]"))
        if not rules:
            QMessageBox.warning(self, "预设为空", "该预设没有可用的规则。")
            return
        self._chain.set_rules(rules)
        self._status.setText(f"已载入预设：{name}")

    def _save_preset(self) -> None:
        name = self._chain.name_edit.text().strip()
        if not name:
            QMessageBox.warning(self, "缺少名称", "请先在输入框中填写预设名称。")
            return
        if name in BUILTIN_PRESETS:
            QMessageBox.warning(self, "名称冲突", "该名称是内置预设，请换一个名称。")
            return
        self._custom_presets[name] = rules_to_json(self._chain.rules())
        self._settings.setValue(_PRESET_KEY, json.dumps(self._custom_presets, ensure_ascii=False))
        self._refresh_preset_items()
        for index in range(self._chain.preset_combo.count()):
            if self._chain.preset_combo.itemData(index) == ("custom", name):
                self._chain.preset_combo.setCurrentIndex(index)
                break
        self._chain.name_edit.clear()
        self._status.setText(f"已保存预设：{name}")

    def _delete_preset(self) -> None:
        target = self._preset_target()
        if not target or target[0] != "custom":
            QMessageBox.information(self, "无法删除", "内置预设不能删除，请选择自定义预设。")
            return
        name = target[1]
        answer = QMessageBox.question(
            self, "删除预设", f"确定删除预设「{name}」？",
            QMessageBox.StandardButton.Yes | QMessageBox.StandardButton.No,
            QMessageBox.StandardButton.No,
        )
        if answer != QMessageBox.StandardButton.Yes:
            return
        self._custom_presets.pop(name, None)
        self._settings.setValue(_PRESET_KEY, json.dumps(self._custom_presets, ensure_ascii=False))
        self._refresh_preset_items()
        self._status.setText(f"已删除预设：{name}")

    # ---------------- 选项与预览 ----------------
    def _options(self) -> RenameOptions:
        return RenameOptions(
            recursive=self._recursive.isChecked(),
            include_dirs=self._include_dirs.isChecked(),
            include_ext=self._include_ext.text(),
            exclude_ext=self._exclude_ext.text(),
            name_regex=self._name_regex.text(),
            sort_by=str(self._sort_by.currentData()),
            descending=self._descending.isChecked(),
            conflict_policy=str(self._conflict.currentData()),
            number_start=self._num_start.value(),
            number_step=self._num_step.value(),
            number_width=self._num_width.value(),
            number_style=str(self._num_style.currentData()),
            group_numbering=self._group_numbering.isChecked(),
            list_file=self._list_file.path(),
            list_delimiter=str(self._list_delim.currentData()),
            list_header=self._list_header.isChecked(),
        )

    def _valid_folder(self) -> Path | None:
        text = self._folder.path()
        if not text:
            return None
        folder = Path(text)
        return folder if folder.is_dir() else None

    def _refresh_preview(self) -> None:
        if self.is_busy():
            return
        self._persist_rules()
        folder = self._valid_folder()
        if folder is None:
            self._plan = []
            self._fill_table([])
            self._scan_label.setText("尚未选择有效的目标文件夹。")
            self._summary.setText("选择文件夹并设置规则后自动生成预览。")
            self._run_button.setEnabled(False)
            self._progress.setRange(0, 1)
            self._progress.setValue(0)
            self._progress_label.setText("进度：等待操作")
            return

        options = self._options()
        try:
            plan = build_plan(folder, self._chain.rules(), options)
        except (RuleError, OSError) as exc:
            self._plan = []
            self._fill_table([])
            self._scan_label.setText(f"规则无法计算：{exc}")
            self._summary.setText("请修正规则参数或筛选条件后重试。")
            self._run_button.setEnabled(False)
            return

        for item in plan:
            key = str(item.source)
            if key in self._locked:
                item.target_name = self._locked[key]
                item.locked = True
            if key in self._deselected:
                item.selected = False
        self._plan = resolve_plan(plan, options)
        self._fill_table(self._plan)
        self._update_summary()

    def _fill_table(self, plan: list[RenameItem]) -> None:
        self._loading_table = True
        try:
            self._table.setRowCount(0)
            shown = plan[:_MAX_PREVIEW_ROWS]
            self._table.setRowCount(len(shown))
            for row, item in enumerate(shown):
                check = QTableWidgetItem()
                check.setFlags(
                    Qt.ItemFlag.ItemIsEnabled
                    | Qt.ItemFlag.ItemIsSelectable
                    | Qt.ItemFlag.ItemIsUserCheckable
                )
                check.setCheckState(
                    Qt.CheckState.Checked if item.selected else Qt.CheckState.Unchecked
                )
                original = QTableWidgetItem(item.original_name)
                original.setToolTip(str(item.source))
                target = QTableWidgetItem(item.target_name)
                target.setToolTip("双击可手工修改新文件名")
                target.setFlags(target.flags() | Qt.ItemFlag.ItemIsEditable)
                status = QTableWidgetItem(item.status)
                status.setToolTip(item.status)
                note = QTableWidgetItem(
                    ("手工指定 · " if item.locked else "") + item.reason
                )
                note.setToolTip(note.text())
                self._table.setItem(row, 0, check)
                self._table.setItem(row, 1, original)
                self._table.setItem(row, 2, target)
                self._table.setItem(row, 3, status)
                self._table.setItem(row, 4, note)
            self._table.scrollToTop()
        finally:
            self._loading_table = False

    def _update_summary(self) -> None:
        plan = self._plan
        active = [item for item in plan if item.active]
        problems = [item for item in plan if item.is_error]
        unchanged = [item for item in plan if item.status in ("无变化", STATUS_SKIP)]
        self._scan_label.setText(
            f"已扫描 {len(plan)} 个条目"
            + (f"，表格仅显示前 {_MAX_PREVIEW_ROWS} 行" if len(plan) > _MAX_PREVIEW_ROWS else "")
        )
        self._summary.setText(
            f"将重命名 {len(active)} · 冲突/无效 {len(problems)} · "
            f"无变化或跳过 {len(unchanged)} · 共 {len(plan)}"
        )
        label = f"执行重命名（{len(active)}）" if active else "执行重命名"
        self._run_button.setText(label)
        self._run_button._normal_text = label
        self._run_button.setEnabled(bool(active))

    # ---------------- 表格交互 ----------------
    def _on_cell_clicked(self, row: int, column: int) -> None:
        if column != 0 or not (0 <= row < len(self._plan)):
            return
        item = self._plan[row]
        item.selected = not item.selected
        key = str(item.source)
        if item.selected:
            self._deselected.discard(key)
            if item.is_error:
                item.status = STATUS_OK
        else:
            self._deselected.add(key)
        self._loading_table = True
        try:
            cell = self._table.item(row, 0)
            if cell is not None:
                cell.setCheckState(
                    Qt.CheckState.Checked if item.selected else Qt.CheckState.Unchecked
                )
        finally:
            self._loading_table = False
        self._revalidate_table()

    def _on_item_changed(self, cell: QTableWidgetItem) -> None:
        if self._loading_table or cell.column() != 2:
            return
        row = cell.row()
        if not (0 <= row < len(self._plan)):
            return
        item = self._plan[row]
        item.target_name = cell.text()
        item.locked = True
        self._locked[str(item.source)] = cell.text()
        # 编辑回调里不能重建表格，延迟到事件循环下一轮
        QTimer.singleShot(0, self._revalidate_table)

    def _revalidate_table(self) -> None:
        resolve_plan(self._plan, self._options())
        self._fill_table(self._plan)
        self._update_summary()

    def _set_selection(self, value: bool) -> None:
        for item in self._plan:
            item.selected = value
            if value:
                self._deselected.discard(str(item.source))
                if item.is_error:
                    item.status = STATUS_OK
            else:
                self._deselected.add(str(item.source))
        self._revalidate_table()

    def _invert_selection(self) -> None:
        for item in self._plan:
            item.selected = not item.selected
            key = str(item.source)
            if item.selected:
                self._deselected.discard(key)
                if item.is_error:
                    item.status = STATUS_OK
            else:
                self._deselected.add(key)
        self._revalidate_table()

    def _auto_fix_conflicts(self) -> None:
        for index in range(self._conflict.count()):
            if self._conflict.itemData(index) == "suffix":
                self._conflict.setCurrentIndex(index)
                break
        for item in self._plan:
            if item.is_error:
                item.selected = True
                item.status = STATUS_OK
                self._deselected.discard(str(item.source))
        self._refresh_preview()
        self._status.setText("冲突策略已切换为「自动追加序号」并重新计算预览。")

    def _clear_manual_edits(self) -> None:
        self._locked.clear()
        self._deselected.clear()
        self._refresh_preview()
        self._status.setText("已清除手工改名与勾选状态。")

    # ---------------- 执行 ----------------
    def _start_apply(self) -> None:
        folder = self._valid_folder()
        if folder is None or not self._plan or self.is_busy():
            return
        options = self._options()
        problems = verify_snapshot(self._plan)
        if problems:
            QMessageBox.warning(
                self, "文件已变化",
                "预览之后文件发生了变化，请重新预览后再执行：\n"
                + "\n".join(problems[:8]),
            )
            self._refresh_preview()
            return

        active = [item for item in self._plan if item.active]
        if not active:
            self._status.setText("没有需要重命名的文件。")
            return
        conflicts = [item for item in self._plan if item.is_error]
        message = f"将实际重命名 {len(active)} 个文件"
        if conflicts:
            message += f"，另有 {len(conflicts)} 个冲突 / 无效项会被跳过"
        if options.conflict_policy == "overwrite":
            overwrites = [item for item in active if "覆盖" in item.reason]
            if overwrites:
                message += f"。\n警告：其中 {len(overwrites)} 个将覆盖磁盘上已存在的同名文件，此操作不可自动恢复"
        answer = QMessageBox.question(
            self, "确认重命名", message + "。是否继续？",
            QMessageBox.StandardButton.Yes | QMessageBox.StandardButton.No,
            QMessageBox.StandardButton.No,
        )
        if answer != QMessageBox.StandardButton.Yes:
            return

        self._begin_worker("apply", list(self._plan), options)

    def _begin_worker(
        self, mode: str, items: list[RenameItem], options: RenameOptions | None = None
    ) -> None:
        self._preview_timer.stop()
        self._worker_mode = mode
        self._worker = _RenameWorker(mode, items, options)
        self._worker.progressed.connect(self._on_progress)
        self._worker.completed.connect(self._on_completed)
        self._progress.setRange(0, max(1, len(items)))
        self._progress.setValue(0)
        self._run_button.set_busy(mode == "apply")
        self._stop_button.setEnabled(True)
        self._refresh_button.setEnabled(False)
        self._undo_button.setEnabled(False)
        self._run_button.setEnabled(False)
        self._progress_label.setText("进度：准备中…")
        self._status.setText("正在处理…")
        self._worker.start()

    def _stop_worker(self) -> None:
        if self._worker is not None:
            self._worker.cancel()
            self._progress_label.setText("进度：正在停止…")
            self._status.setText("正在停止，已处理的文件会尽量回滚…")

    def _on_progress(self, current: int, total: int, name: str) -> None:
        self._progress.setRange(0, max(1, total))
        self._progress.setValue(current)
        self._progress_label.setText(f"进度：{current} / {total} · 当前文件：{name}")
        self._status.setText(f"正在处理 {current} / {total} 个文件")

    def _on_completed(self, result: ApplyResult) -> None:
        self._run_button.set_busy(False)
        self._stop_button.setEnabled(False)
        self._refresh_button.setEnabled(True)
        self._progress.setValue(self._progress.maximum())
        if result.errors:
            self._progress_label.setText("进度：失败，已回滚已处理的文件")
        elif result.cancelled:
            self._progress_label.setText("进度：已取消，已回滚已处理的文件")
        else:
            self._progress_label.setText(
                f"进度：完成 {len(result.applied)} / {self._progress.maximum()}"
            )
        mode = self._worker_mode
        self._worker = None

        if result.errors:
            details = "\n".join(result.errors[:8])
            self._services.log_action(
                "批量重命名", "撤销失败" if mode == "undo" else "重命名失败", result.errors
            )
            QMessageBox.warning(
                self,
                "撤销失败" if mode == "undo" else "重命名失败",
                "操作过程中出现错误，已尽量回滚：\n" + details,
            )
            self._status.setText("操作失败，请检查文件状态后重试。")
            self._refresh_preview()
            return

        if result.cancelled:
            self._services.log_action("批量重命名", "操作已取消", ["用户中止，已回滚已处理文件"])
            self._status.setText("已取消，文件已回滚到操作前状态。")
            self._refresh_preview()
            return

        if mode == "undo":
            self._services.log_action(
                "批量重命名", "撤销重命名",
                [f"{item.target_name} -> {item.original_name}" for item in result.applied],
            )
            self._last_applied = []
            self._undo_button.setEnabled(False)
            self._status.setText(f"已撤销 {len(result.applied)} 个文件的重命名。")
            self._refresh_preview()
            return

        self._last_applied = list(result.applied)
        self._services.log_action(
            "批量重命名", "重命名文件",
            [f"{item.source} -> {item.source.with_name(item.target_name)}"
             for item in result.applied],
        )
        done = {str(item.source) for item in result.applied}
        for item in self._plan:
            if str(item.source) in done:
                item.status = STATUS_DONE
                item.reason = "已重命名"
        self._fill_table(self._plan)
        self._undo_button.setEnabled(True)
        self._run_button.setEnabled(False)

        folder = self._valid_folder()
        manifest_text = ""
        if folder is not None and result.applied:
            try:
                path = (
                    Path(self._services.log_directory)
                    / f"batch_rename_undo_{datetime.now():%Y%m%d_%H%M%S}.json"
                )
                export_manifest(
                    path, result.applied, folder, self._chain.rules(), self._options()
                )
                self._last_manifest = path
                manifest_text = f" 撤销清单：{path}"
            except OSError:
                self._last_manifest = None
        self._status.setText(
            f"完成：已重命名 {len(result.applied)} 个文件。{manifest_text}"
        )

    def _undo_last(self) -> None:
        if not self._last_applied or self.is_busy():
            return
        answer = QMessageBox.question(
            self, "撤销重命名",
            f"将把本次重命名的 {len(self._last_applied)} 个文件还原为原文件名，是否继续？",
            QMessageBox.StandardButton.Yes | QMessageBox.StandardButton.No,
            QMessageBox.StandardButton.No,
        )
        if answer != QMessageBox.StandardButton.Yes:
            return
        self._begin_worker("undo", list(self._last_applied))

    # ---------------- 撤销清单 ----------------
    def _export_undo_manifest(self) -> None:
        if not self._last_applied:
            QMessageBox.information(
                self, "暂无记录", "请先执行一次重命名，再导出撤销清单。"
            )
            return
        folder = self._valid_folder()
        if folder is None:
            return
        selected, _ = QFileDialog.getSaveFileName(
            self, "导出撤销清单", "batch_rename_undo.json", "JSON 文件 (*.json)"
        )
        if not selected:
            return
        try:
            export_manifest(
                Path(selected), self._last_applied, folder,
                self._chain.rules(), self._options(),
            )
        except OSError as exc:
            QMessageBox.warning(self, "导出失败", str(exc))
            return
        self._status.setText(f"已导出撤销清单：{selected}")

    def _import_undo_manifest(self) -> None:
        if self.is_busy():
            return
        selected, _ = QFileDialog.getOpenFileName(
            self, "选择撤销清单", "", "JSON 文件 (*.json)"
        )
        if not selected:
            return
        try:
            items = load_manifest(Path(selected))
        except (OSError, ValueError, TypeError) as exc:
            QMessageBox.warning(self, "清单无效", f"无法读取撤销清单：{exc}")
            return
        if not items:
            QMessageBox.information(self, "清单为空", "该清单中没有可撤销的记录。")
            return
        missing = [item.target_name for item in items
                   if not item.source.with_name(item.target_name).exists()]
        if missing:
            QMessageBox.warning(
                self, "无法撤销",
                "以下目标文件已不存在，清单无法完整执行：\n" + "\n".join(missing[:8]),
            )
            return
        answer = QMessageBox.question(
            self, "按清单撤销",
            f"将按清单还原 {len(items)} 个文件的原文件名，是否继续？",
            QMessageBox.StandardButton.Yes | QMessageBox.StandardButton.No,
            QMessageBox.StandardButton.No,
        )
        if answer != QMessageBox.StandardButton.Yes:
            return
        self._begin_worker("undo", items)

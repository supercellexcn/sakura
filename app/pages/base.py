"""功能页基类。"""

from __future__ import annotations

from PySide6.QtCore import Qt, QThread
from PySide6.QtWidgets import (
    QFrame,
    QScrollArea,
    QSizePolicy,
    QVBoxLayout,
    QWidget,
)

from ..widgets import Card, MetricRow, PageHeader, install_rounded_scrollbars


def stop_worker(worker: QThread | None, timeout_ms: int = 5000) -> None:
    """请求线程停止并等待；超时后强制终止。

    退出程序前必须调用，避免 QThread 在仍在运行时被销毁导致进程崩溃。
    """
    if worker is None:
        return
    if hasattr(worker, "cancel"):
        worker.cancel()
    if not worker.isRunning():
        return
    if worker.wait(timeout_ms):
        return
    worker.terminate()
    worker.wait(2000)


class BasePage(QWidget):
    """所有功能页的基类。

    页面自带滚动容器，子类通过 ``add_card()`` / ``add_widget()`` 从上往下
    堆叠内容即可。新增功能时继承本类，并在 pages/__init__.py 中注册。
    """

    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)

        scroll = QScrollArea(self)
        scroll.setObjectName("pageScroll")
        scroll.setWidgetResizable(True)
        scroll.setFrameShape(QFrame.Shape.NoFrame)
        scroll.setHorizontalScrollBarPolicy(Qt.ScrollBarPolicy.ScrollBarAlwaysOff)

        container = QWidget()
        container.setObjectName("pageContainer")
        self._body = QVBoxLayout(container)
        self._body.setContentsMargins(28, 24, 28, 28)
        self._body.setSpacing(14)
        self._header = PageHeader()
        # 页面身份已由标签页与标题栏面包屑承载，顶部不再重复显示名称与描述。
        self._header.setVisible(False)
        self._body.addWidget(self._header)
        self._body.addStretch(1)  # 内容较少时保持顶部对齐

        scroll.setWidget(container)

        outer = QVBoxLayout(self)
        outer.setContentsMargins(0, 0, 0, 0)
        outer.addWidget(scroll)
        install_rounded_scrollbars(self)

    # ---------------- 页面身份 ----------------
    def apply_spec(self, spec: object) -> None:
        """由 MainWindow 注入 PageSpec，页面自身不必重复写标题。

        用鸭子类型读取 title / subtitle，避免与 pages 包形成循环导入。
        """
        # 保留扩展点：需要页面级标题时取消隐藏并调用 set_title / set_subtitle。
        return

    def set_status(self, text: str, kind: str = "neutral") -> None:
        """更新页面右上角的状态徽章。"""
        self._header.set_status(text, kind)

    def add_action(self, widget: QWidget) -> None:
        """把主操作按钮放到页面标题右侧。"""
        self._header.add_action(widget)

    def add_metric_row(self, metrics=()) -> MetricRow:
        """在页面顶部插入一行统计卡，返回控件供后续更新。"""
        row = MetricRow(metrics)
        self.add_widget(row)
        return row

    # ---------------- 任务状态 ----------------
    def is_busy(self) -> bool:
        """是否有正在进行的后台任务；带工作线程的页面覆盖本方法。"""
        return False

    def shutdown(self) -> None:
        """应用退出前调用；带工作线程的页面覆盖本方法。"""
        return

    # ---------------- 布局辅助 ----------------
    def add_widget(self, widget: QWidget, stretch: int = 0) -> None:
        self._body.insertWidget(self._body.count() - 1, widget, stretch)

    def add_layout(self, layout) -> None:
        self._body.insertLayout(self._body.count() - 1, layout)

    def add_card(
        self,
        title: str = "",
        description: str = "",
        *,
        expand: bool = False,
    ) -> QVBoxLayout:
        """添加一张卡片，并返回卡片内部的布局，用于继续放置控件。

        ``expand=True`` 时卡片会吃掉窗口变高后的剩余空间，
        适合包含结果表格、随窗口变高显示更多记录的卡片。
        """
        card = Card(title, description)
        self.add_widget(card, 1 if expand else 0)

        if expand:
            card.setSizePolicy(
                QSizePolicy.Policy.Preferred,
                QSizePolicy.Policy.Expanding,
            )
            # 底部弹簧不再吸收剩余高度，让卡片随窗口一起变高
            self._body.setStretch(self._body.count() - 1, 0)

        return card.body

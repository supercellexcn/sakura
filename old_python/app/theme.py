"""调色板与样式表生成。

颜色由 app/tokens.py 的派生引擎生成，尺度常量由 SCALE 注入 QSS 模板；
切换主题时重新生成全局样式表，因此新增主题只需在 tokens.py 追加一条
ThemeSpec。所有现有 objectName 规则均保留，页面与控件代码无需改动。
"""

from __future__ import annotations

from dataclasses import fields
from string import Template

from PySide6.QtGui import QColor, QPalette

from .tokens import (
    DEFAULT_THEME,
    THEMES,
    THEME_BY_KEY,
    Theme,
    mix,
    rgba,
    scale_values,
)

__all__ = [
    "Theme",
    "THEMES",
    "THEME_BY_KEY",
    "DEFAULT_THEME",
    "build_palette",
    "build_stylesheet",
]


def build_palette(theme: Theme) -> QPalette:
    """深/浅色原生控件（下拉框、滚动条、文件对话框）使用的调色板。"""
    palette = QPalette()
    palette.setColor(QPalette.ColorRole.Window, QColor(theme.window))
    palette.setColor(QPalette.ColorRole.WindowText, QColor(theme.text))
    palette.setColor(QPalette.ColorRole.Base, QColor(theme.input_bg))
    palette.setColor(QPalette.ColorRole.AlternateBase, QColor(theme.hover))
    palette.setColor(QPalette.ColorRole.Text, QColor(theme.text))
    palette.setColor(QPalette.ColorRole.Button, QColor(theme.card))
    palette.setColor(QPalette.ColorRole.ButtonText, QColor(theme.text))
    palette.setColor(QPalette.ColorRole.Highlight, QColor(theme.accent))
    palette.setColor(QPalette.ColorRole.HighlightedText, QColor(theme.on_accent))
    palette.setColor(QPalette.ColorRole.ToolTipBase, QColor(theme.card))
    palette.setColor(QPalette.ColorRole.ToolTipText, QColor(theme.text))
    palette.setColor(QPalette.ColorRole.PlaceholderText, QColor(theme.text_muted))
    palette.setColor(QPalette.ColorRole.Link, QColor(theme.accent))
    for role in (
        QPalette.ColorRole.WindowText,
        QPalette.ColorRole.Text,
        QPalette.ColorRole.ButtonText,
    ):
        palette.setColor(
            QPalette.ColorGroup.Disabled, role, QColor(theme.text_muted)
        )
    return palette


_STYLE = """
/* ================= 基础 ================= */
QWidget {
    font-family: "Microsoft YaHei UI", "Segoe UI", "PingFang SC", sans-serif;
    font-size: ${font_body}px;
    color: ${text};
}
QMainWindow { background: ${window}; }
QWidget#appRoot { background: transparent; }
QWidget#contentArea { background: transparent; }
QWidget#tabBarRow {
    background: ${header_bg};
    border-bottom: 1px solid ${divider};
}
QStackedWidget { background: transparent; }
QDialog#settingsDialog { background: ${window}; }
QWidget#settingsBody { background: transparent; }
QMessageBox { background: ${window}; }
QMessageBox QLabel { color: ${text}; }

QToolTip {
    background: ${card};
    color: ${text};
    border: 1px solid ${card_border};
    border-radius: ${radius_control}px;
    padding: ${space_2}px ${space_3}px;
    font-size: ${font_caption}px;
}

/* ================= 滚动条 ================= */
QScrollArea { background: transparent; border: none; }
QScrollArea > QWidget > QWidget { background: transparent; }
/* 滑块与轨道由 RoundedScrollBar 自绘，QSS 只负责尺寸与隐藏箭头。 */
QScrollBar:vertical { background: transparent; width: 10px; margin: 0px; }
QScrollBar:horizontal { background: transparent; height: 10px; margin: 0px; }
QScrollBar::add-line:vertical, QScrollBar::sub-line:vertical {
    height: 0px;
    background: transparent;
}
QScrollBar::add-line:horizontal, QScrollBar::sub-line:horizontal {
    width: 0px;
    background: transparent;
}
QScrollBar::add-page:vertical, QScrollBar::sub-page:vertical,
QScrollBar::add-page:horizontal, QScrollBar::sub-page:horizontal {
    background: transparent;
}

/* ================= 侧边栏 ================= */
QWidget#sidebar {
    background: ${sidebar_bg};
    border-right: 1px solid ${divider};
}
QWidget#sidebarNav, QScrollArea#sidebarScroll {
    background: transparent;
    border: none;
}
QLabel#appTitle {
    font-size: ${font_title}px;
    font-weight: 500;
    color: ${text};
}
QToolButton#iconButton {
    background: transparent;
    border: none;
    border-radius: ${radius_control}px;
}
QToolButton#iconButton:hover { background: ${hover_bg}; }
QToolButton#iconButton:pressed { background: ${accent_soft}; }

QWidget#categoryHeader {
    background: transparent;
    border-radius: ${radius_control}px;
}
QLabel#categoryTitle {
    color: ${text_soft};
    font-size: ${font_caption}px;
    font-weight: 500;
}

QPushButton#navPill {
    background: transparent;
    border: none;
    border-radius: ${radius_control}px;
    padding: ${space_2}px ${space_3}px;
    text-align: left;
    color: ${text_soft};
    font-size: ${font_caption}px;
}
QPushButton#navPill:hover {
    background: ${hover_bg};
    color: ${text};
}
QPushButton#navPill:checked {
    background: ${accent_soft};
    color: ${accent_text};
    font-weight: 500;
}

QToolButton#roundButton {
    background: ${card_bg};
    border: 1px solid ${card_border};
    border-radius: ${radius_round}px;
}
QToolButton#roundButton:hover {
    background: ${hover_bg};
    border-color: ${accent};
}
QFrame#sidebarDivider {
    background: ${divider};
    border: none;
}

/* ================= 标签页 ================= */
QTabBar { background: transparent; }
QTabBar::tab {
    background: transparent;
    border: none;
    border-radius: ${radius_control}px;
    padding: ${space_2}px ${space_5}px ${space_2}px ${space_3}px;
    margin: ${space_1}px 2px ${space_1}px 0px;
    color: ${text_muted};
    font-size: ${font_caption}px;
}
QTabBar::tab:hover {
    background: ${hover_bg};
    color: ${text};
}
QTabBar::tab:selected {
    background: ${accent_soft};
    color: ${accent_text};
    font-weight: 500;
}
QTabBar QToolButton {
    background: transparent;
    border: none;
    border-radius: ${space_1}px;
}
QTabBar QToolButton:hover { background: ${hover_bg}; }
QTabBar QToolButton#tabClose {
    background: transparent;
    border: none;
    border-radius: ${space_1}px;
}
QTabBar QToolButton#tabClose:hover { background: ${close_hover_bg}; }

/* ================= 卡片与排版 ================= */
QFrame#card {
    background: ${card_bg};
    border: 1px solid ${card_border};
    border-radius: ${radius_card}px;
}
QFrame#card[emphasis="true"] { border-color: ${accent}; }
QLabel#cardTitle {
    font-size: ${font_title}px;
    font-weight: 500;
    color: ${text};
}
QLabel#cardHint {
    color: ${text_muted};
    font-size: ${font_caption}px;
}
QLabel#fieldLabel {
    color: ${text_soft};
    font-size: ${font_caption}px;
}
QLabel#statusLabel {
    color: ${text_muted};
    font-size: ${font_caption}px;
}
QLabel#valueLabel {
    color: ${text_soft};
    font-size: ${font_caption}px;
    min-width: 42px;
}

/* ================= 阶段 2 组件预留 ================= */
QLabel#pageTitle {
    font-size: ${font_display}px;
    font-weight: 500;
    color: ${text};
}
QLabel#pageSubtitle {
    color: ${text_muted};
    font-size: ${font_body}px;
}
QLabel#statusBadge {
    border-radius: ${radius_pill}px;
    padding: 2px ${space_2}px;
    font-size: ${font_caption}px;
    font-weight: 500;
}
QLabel#statusBadge[status="success"] { background: transparent; color: ${success_fg}; }
QLabel#statusBadge[status="info"] { background: transparent; color: ${info_fg}; }
QLabel#statusBadge[status="warning"] { background: transparent; color: ${warning_fg}; }
QLabel#statusBadge[status="danger"] { background: transparent; color: ${danger_fg}; }
QLabel#statusBadge[status="neutral"] { background: transparent; color: ${text_soft}; }
QFrame#metricCard {
    background: ${card_bg};
    border: 1px solid ${card_border};
    border-radius: ${radius_card}px;
}
QLabel#metricLabel { color: ${text_muted}; font-size: ${font_caption}px; }
QLabel#metricValue { font-size: 22px; font-weight: 500; color: ${text}; }
QFrame#toast {
    background: ${card};
    border: 1px solid ${card_border};
    border-radius: ${radius_control}px;
}
QLabel#toastText { color: ${text}; font-size: ${font_caption}px; }
QFrame#emptyState { background: transparent; border: none; }
QLabel#emptyStateText { color: ${text_muted}; font-size: ${font_body}px; }
QPushButton#ghostButton {
    background: transparent;
    border: none;
    border-radius: ${radius_control}px;
    color: ${text_soft};
    padding: ${space_2}px ${space_3}px;
    font-size: ${font_body}px;
}
QPushButton#ghostButton:hover { background: ${hover_bg}; color: ${text}; }
QPushButton#ghostButton:pressed { background: ${accent_soft}; }
QFrame#segmentBar {
    background: ${input_bg};
    border: 1px solid ${input_border};
    border-radius: ${radius_control}px;
}
QPushButton#segmentButton {
    background: transparent;
    border: none;
    border-radius: ${space_2}px;
    color: ${text_muted};
    padding: ${space_1}px ${space_3}px;
    font-size: ${font_caption}px;
}
QPushButton#segmentButton:hover { background: ${hover_bg}; color: ${text}; }
QPushButton#segmentButton[selected="true"] {
    background: ${accent_soft};
    color: ${accent_text};
    font-weight: 500;
}

/* ================= 表单控件 ================= */
QLineEdit, QComboBox, QSpinBox {
    background: ${input_bg};
    border: 1px solid ${input_border};
    border-radius: ${radius_control}px;
    padding: ${space_2}px ${space_3}px;
    color: ${text};
    font-size: ${font_body}px;
    selection-background-color: ${accent};
    selection-color: ${on_accent};
}
QLineEdit:focus, QComboBox:focus, QSpinBox:focus {
    border: 1px solid ${accent};
    background: ${input_focus_bg};
}
QLineEdit:disabled, QComboBox:disabled, QSpinBox:disabled {
    color: ${text_muted};
    border-color: ${divider};
}
QSpinBox::up-button, QSpinBox::down-button {
    width: 0px;
    height: 0px;
    border: none;
    background: transparent;
}
QSpinBox::up-arrow, QSpinBox::down-arrow {
    image: none;
    width: 0px;
    height: 0px;
}
QComboBox QAbstractItemView {
    background: ${card};
    border: 1px solid ${card_border};
    border-radius: ${radius_control}px;
    padding: ${space_1}px;
    outline: none;
    selection-background-color: ${accent_soft};
    selection-color: ${accent_text};
}
QComboBox QAbstractItemView::item {
    padding: ${space_1}px ${space_3}px;
    min-height: 22px;
}
QComboBox::drop-down { border: none; width: 26px; }
QComboBox::down-arrow { image: none; }
QPlainTextEdit, QTextEdit {
    background: ${input_bg};
    border: 1px solid ${input_border};
    border-radius: ${radius_control}px;
    padding: ${space_2}px;
    color: ${text};
    selection-background-color: ${accent};
    selection-color: ${on_accent};
}
QPlainTextEdit:focus, QTextEdit:focus {
    border: 1px solid ${accent};
    background: ${input_focus_bg};
}
QSlider { min-height: ${space_5}px; }
QSlider::groove:horizontal {
    height: 5px;
    background: ${input_border};
    border-radius: 2px;
}
QSlider::sub-page:horizontal {
    background: ${accent};
    border-radius: 2px;
}
QSlider::handle:horizontal {
    background: ${card};
    border: 2px solid ${accent};
    width: 14px;
    height: 14px;
    margin: -7px 0;
    border-radius: 7px;
}
QSlider::sub-page:horizontal:disabled { background: ${input_border}; }
QSlider::handle:horizontal:disabled {
    background: ${divider};
    border: 2px solid ${input_border};
}
QCheckBox {
    spacing: ${space_2}px;
    color: ${text_soft};
    font-size: ${font_body}px;
}
QCheckBox:disabled { color: ${text_muted}; }
QCheckBox::indicator {
    width: 15px;
    height: 15px;
    border: 1px solid ${input_border};
    border-radius: 5px;
    background: ${input_bg};
}
QCheckBox::indicator:hover { border-color: ${accent}; }
QCheckBox::indicator:disabled {
    background: transparent;
    border-color: ${divider};
}
QCheckBox::indicator:checked {
    background: ${accent};
    border-color: ${accent};
}
QCheckBox::indicator:checked:disabled {
    background: ${check_disabled_bg};
    border-color: ${check_disabled_bg};
}

/* ================= 表格与进度 ================= */
QTableWidget {
    background: ${input_bg};
    alternate-background-color: ${alt_bg};
    border: 1px solid ${input_border};
    border-radius: ${radius_card}px;
    padding: 4px;
    gridline-color: ${divider};
    color: ${text};
    selection-background-color: ${accent_soft};
    selection-color: ${text};
}
QTreeWidget, QTreeView {
    background: ${input_bg};
    border: 1px solid ${input_border};
    border-radius: ${radius_card}px;
    padding: 6px;
    color: ${text};
    selection-background-color: ${accent_soft};
    selection-color: ${text};
}
QTreeWidget::viewport, QTreeView::viewport {
    background: transparent;
    border-radius: ${radius_control}px;
}
QTreeWidget::item, QTreeView::item {
    padding: 2px 4px;
    border-radius: ${space_1}px;
}
QTableWidget::item { padding: ${space_2}px ${space_3}px; }
QTableWidget::item:focus { outline: none; }
QHeaderView { background: transparent; }
QHeaderView::section {
    background: ${table_head_bg};
    color: ${text_muted};
    border: none;
    border-bottom: 1px solid ${divider};
    padding: ${space_2}px ${space_3}px;
    font-weight: 500;
}
QTableCornerButton::section {
    background: ${table_head_bg};
    border: none;
}
/* 关键词标签（胶囊）与绝对路径清单，同样保持圆角 */
QFrame#keywordTagsBox {
    background: ${input_bg};
    border: 1px solid ${input_border};
    border-radius: ${radius_card}px;
}
QFrame#keywordTag {
    background: ${accent_soft};
    border: 1px solid ${input_border};
    border-radius: ${radius_pill}px;
}
QLabel#keywordTagLabel {
    color: ${accent_text};
    background: transparent;
}
QPushButton#keywordTagClose {
    background: transparent;
    border: none;
    border-radius: ${radius_pill}px;
    color: ${accent_text};
    padding: 0;
}
QPushButton#keywordTagClose:hover { background: ${alt_bg}; }
QPushButton#keywordAddTag {
    background: ${input_bg};
    border: 1px dashed ${accent};
    border-radius: ${radius_pill}px;
    color: ${accent_text};
    padding: 0;
}
QPushButton#keywordAddTag:hover { background: ${alt_bg}; }
QFrame#keywordEditor {
    background: ${accent_soft};
    border: 1px solid ${accent};
    border-radius: ${radius_pill}px;
}
QLineEdit#keywordEditorInput {
    background: transparent;
    border: none;
    padding: 0 2px;
    color: ${text};
    font-size: ${font_body}px;
}
QPushButton#keywordCancel, QPushButton#keywordConfirm {
    background: transparent;
    border: none;
    border-radius: ${radius_pill}px;
    padding: 0;
    font-size: ${font_body}px;
}
QPushButton#keywordCancel { color: ${text_muted}; }
QPushButton#keywordConfirm { color: ${accent_text}; }
QPushButton#keywordCancel:hover, QPushButton#keywordConfirm:hover {
    background: ${alt_bg};
}
QPlainTextEdit#dialogPathList {
    background: ${input_bg};
    border: 1px solid ${input_border};
    border-radius: ${radius_card}px;
    padding: ${space_2}px;
    color: ${text};
}
QProgressBar {
    background: ${input_border};
    border: none;
    border-radius: ${space_1}px;
    min-height: ${space_2}px;
    max-height: ${space_2}px;
}
QProgressBar::chunk {
    background: ${accent};
    border-radius: ${space_1}px;
}

/* ================= 按钮 ================= */
QPushButton#primaryButton {
    background: ${accent};
    border: none;
    border-radius: ${radius_control}px;
    color: ${on_accent};
    padding: ${control_padding_y}px ${control_padding_x}px;
    font-weight: 500;
    font-size: ${font_body}px;
}
QPushButton#primaryButton:hover { background: ${accent_hover}; }
QPushButton#primaryButton:pressed { background: ${accent_pressed}; }
QPushButton#primaryButton:disabled {
    background: ${input_border};
    color: ${text_muted};
}
QPushButton#secondaryButton {
    background: ${chip_bg};
    border: 1px solid ${input_border};
    border-radius: ${radius_control}px;
    color: ${text_soft};
    padding: ${control_padding_y}px ${space_4}px;
    font-size: ${font_body}px;
}
QPushButton#secondaryButton:hover {
    background: ${control_hover_bg};
    border-color: ${accent_hover};
    color: ${text};
}
QPushButton#secondaryButton:pressed { background: ${accent_soft}; }
QPushButton#secondaryButton:disabled {
    color: ${text_muted};
    border-color: ${divider};
}

/* ================= 设置窗口 ================= */
QLabel#settingsTitle {
    font-size: ${font_display}px;
    font-weight: 500;
    color: ${text};
}
QLabel#settingsSubtitle {
    color: ${text_muted};
    font-size: ${font_caption}px;
}
QLabel#sectionTitle {
    font-size: ${font_title}px;
    font-weight: 500;
    color: ${text};
}
QLabel#sectionHint {
    color: ${text_muted};
    font-size: ${font_caption}px;
}
QFrame#settingsCard {
    background: ${card};
    border: 1px solid ${card_border};
    border-radius: ${radius_card}px;
}
QLabel#backgroundPreview {
    background: ${input_bg};
    border: 1px solid ${input_border};
    border-radius: ${radius_control}px;
    color: ${text_muted};
    font-size: ${font_caption}px;
}
QLabel#backgroundPath {
    color: ${text_soft};
    font-size: ${font_caption}px;
}

/* ================= 阶段 3 导航与面板 ================= */
QPushButton#navItem {
    background: transparent;
    border: none;
    border-radius: ${radius_control}px;
    padding: ${space_2}px ${space_3}px;
    text-align: left;
    color: ${text_soft};
    font-size: ${font_body}px;
}
QPushButton#navItem:hover { background: ${hover_bg}; color: ${text}; }
QPushButton#navItem:checked {
    background: ${accent_soft};
    color: ${accent_text};
    font-weight: 500;
}
QPushButton#navItem[compact="true"] {
    padding: ${space_2}px 0px;
    text-align: center;
}
QFrame#navSearch {
    background: ${input_bg};
    border: 1px solid ${input_border};
    border-radius: ${radius_control}px;
}
QFrame#navSearch:hover { border-color: ${accent}; }
QLabel#navSearchText { color: ${text_muted}; font-size: ${font_caption}px; }
QLabel#navSearchHint { color: ${text_muted}; font-size: ${font_caption}px; }

QDialog#commandPalette { background: ${window}; }
QLineEdit#commandSearch {
    background: ${input_bg};
    border: 1px solid ${input_border};
    border-radius: ${radius_control}px;
    padding: ${space_3}px;
    font-size: ${font_body}px;
}
QListWidget#commandList {
    background: transparent;
    border: none;
    outline: none;
}
QListWidget#commandList::item {
    border-radius: ${radius_control}px;
    padding: ${space_1}px;
    margin: 1px 0px;
}
QListWidget#commandList::item:selected { background: ${accent_soft}; }
QLabel#commandTitle { color: ${text}; font-size: ${font_body}px; font-weight: 500; }
QLabel#commandSubtitle { color: ${text_muted}; font-size: ${font_caption}px; }
QLabel#commandHint { color: ${text_muted}; font-size: ${font_caption}px; }

QFrame#settingsNav {
    background: ${input_bg};
    border: 1px solid ${card_border};
    border-radius: ${radius_card}px;
}
QPushButton#settingsNavItem {
    background: transparent;
    border: none;
    border-radius: ${radius_control}px;
    padding: ${space_2}px ${space_3}px;
    text-align: left;
    color: ${text_soft};
    font-size: ${font_body}px;
}
QPushButton#settingsNavItem:hover { background: ${hover_bg}; color: ${text}; }
QPushButton#settingsNavItem:checked {
    background: ${accent_soft};
    color: ${accent_text};
    font-weight: 500;
}
QPushButton#accentDot { border: none; }
QStackedWidget#settingsStack { background: transparent; }

/* ================= 阶段 4 无边框标题栏 ================= */
QWidget#appShell { background: ${window}; }
QWidget#titleBar { background: ${window}; }
QLabel#titleBrand {
    font-size: ${font_body}px;
    font-weight: 500;
    color: ${text};
}
QLabel#titleCrumb { color: ${text_muted}; font-size: ${font_caption}px; }
QFrame#titleSearch {
    background: ${input_bg};
    border: 1px solid ${input_border};
    border-radius: ${radius_control}px;
}
QFrame#titleSearch:hover { border-color: ${accent}; }
QLabel#titleSearchText { color: ${text_muted}; font-size: ${font_caption}px; }
QLabel#titleSearchHint { color: ${text_muted}; font-size: ${font_caption}px; }
QToolButton#windowButton, QToolButton#windowClose {
    background: transparent;
    border: none;
    border-radius: ${space_2}px;
}
QToolButton#windowButton:hover { background: ${hover_bg}; }
QToolButton#windowClose:hover { background: #C42B1C; }
QSizeGrip#windowGrip { background: transparent; }

/* ================= 应用内弹窗 ================= */
QDialog#appDialog {
    background: ${card};
    border: 1px solid ${card_border};
    border-radius: ${radius_card}px;
}
QWidget#dialogHeader { background: transparent; }
QToolButton#dialogClose {
    background: transparent;
    border: none;
    border-radius: ${space_2}px;
}
QToolButton#dialogClose:hover { background: ${hover_bg}; }
QWidget#dialogBody { background: transparent; }
/* 徽标边长取 radius_pill，圆角半径必须小于边长一半：
   Qt 在 border-radius >= 边长一半时不裁剪背景，会退回直角方块 */
QFrame#dialogIcon { border: none; border-radius: ${radius_control}px; }
QFrame#dialogIcon[kind="warning"] { background: ${warning_bg}; }
QFrame#dialogIcon[kind="info"] { background: ${info_bg}; }
QFrame#dialogIcon[kind="question"] { background: ${info_bg}; }
QFrame#dialogIcon[kind="danger"] { background: ${danger_bg}; }
QFrame#dialogIcon[kind="success"] { background: ${success_bg}; }
QLabel#dialogTitle {
    font-size: ${font_title}px;
    font-weight: 500;
    color: ${text};
}
QLabel#dialogText { color: ${text_soft}; font-size: ${font_body}px; }
QLabel#dialogDetail { color: ${text_muted}; font-size: ${font_caption}px; }
QFrame#dialogFooter {
    background: transparent;
    border-top: 1px solid ${divider};
}

"""


def build_stylesheet(
    theme: Theme,
    has_background: bool = False,
    content_opacity: int = 95,
    control_opacity: int = 100,
) -> str:
    """生成当前主题的完整 QSS。有背景图时让面板半透明，露出背景。

    content_opacity 控制功能卡片的不透明度（50–100），
    control_opacity 控制输入框、表格与次要按钮的不透明度（50–100）。
    """
    if has_background:
        opacity = max(60, min(100, int(content_opacity)))
        control = max(60, min(100, int(control_opacity)))
        sidebar_bg = rgba(theme.sidebar, 212)
        card_bg = rgba(theme.card, round(255 * opacity / 100))
        input_bg = rgba(theme.input_bg, round(255 * control / 100))
        hover_bg = rgba(theme.hover, 225)
        chip_bg = rgba(theme.chip_bg, round(255 * control / 100))
        alt_bg = rgba(theme.hover, round(255 * control / 100))
        table_head_bg = rgba(theme.card, round(255 * control / 100))
        control_hover_bg = rgba(
            theme.hover, min(255, round(255 * control / 100) + 25)
        )
        header_bg = rgba(theme.window, 205)
    else:
        sidebar_bg = theme.sidebar
        card_bg = theme.card
        input_bg = theme.input_bg
        hover_bg = theme.hover
        chip_bg = theme.chip_bg
        alt_bg = theme.hover
        table_head_bg = theme.card
        control_hover_bg = theme.hover
        header_bg = "transparent"

    values = {
        field.name: getattr(theme, field.name)
        for field in fields(theme)
        if isinstance(getattr(theme, field.name), str)
    }
    values.update(
        sidebar_bg=sidebar_bg,
        card_bg=card_bg,
        input_bg=input_bg,
        hover_bg=hover_bg,
        chip_bg=chip_bg,
        alt_bg=alt_bg,
        table_head_bg=table_head_bg,
        control_hover_bg=control_hover_bg,
        header_bg=header_bg,
        close_hover_bg=rgba(theme.accent, 55),
        input_focus_bg=mix(theme.input_bg, theme.accent, 0.05),
        # 禁用且已选中的复选框底色：相对卡片有可见轮廓，但保持中性、
        # 不与可用态的强调色混淆；勾始终使用正文色以保证对比度。
        check_disabled_bg=mix(theme.text_muted, theme.card, 0.35),
    )
    values.update(scale_values())
    return Template(_STYLE).substitute(values)

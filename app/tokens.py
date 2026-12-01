"""设计令牌与主题派生引擎。

主题不再手写 25 个颜色：每套主题只声明 6 个基色，其余颜色由
``derive_theme()`` 按明度与混合规则生成。``Theme`` 的字段名保持兼容，
因此 settings_dialog / sidebar / background 等模块无需任何修改。

尺度常量（圆角、字阶、间距、动效）由 ``SCALE`` 统一提供，
``build_stylesheet()`` 会把它们注入 QSS 模板，避免样式表里散落魔法数字。
"""

from __future__ import annotations

from dataclasses import dataclass, fields, replace

from PySide6.QtGui import QColor

_WHITE = "#FFFFFF"
_INK = "#101218"


@dataclass(frozen=True)
class Scale:
    """界面尺度。所有数值以 px 为单位，QSS 模板中以 ${name}px 引用。"""

    radius_card: int = 14
    radius_control: int = 9
    radius_pill: int = 20
    radius_round: int = 17  # 34px 圆形齿轮按钮，与 sidebar.py 的尺寸对应
    font_display: int = 18
    font_title: int = 15
    font_body: int = 13
    font_caption: int = 12
    space_1: int = 4
    space_2: int = 8
    space_3: int = 12
    space_4: int = 16
    space_5: int = 24
    control_padding_y: int = 9
    control_padding_x: int = 18
    motion_ms: int = 180


SCALE = Scale()


def _channels(color: str) -> tuple[int, int, int]:
    value = QColor(color)
    if not value.isValid():
        raise ValueError(f"非法颜色：{color}")
    return value.red(), value.green(), value.blue()


def mix(a: str, b: str, t: float) -> str:
    """按 RGB 线性混合，t=0 返回 a，t=1 返回 b。"""
    ratio = max(0.0, min(1.0, t))
    left, right = _channels(a), _channels(b)
    return "#%02X%02X%02X" % tuple(
        round(x + (y - x) * ratio) for x, y in zip(left, right)
    )


def lighten(color: str, t: float) -> str:
    return mix(color, _WHITE, t)


def darken(color: str, t: float) -> str:
    return mix(color, _INK, t)


def rgba(color: str, alpha: int) -> str:
    red, green, blue = _channels(color)
    return f"rgba({red}, {green}, {blue}, {alpha})"


def _luminance(color: str) -> float:
    def channel(value: int) -> float:
        v = value / 255.0
        return v / 12.92 if v <= 0.04045 else ((v + 0.055) / 1.055) ** 2.4

    red, green, blue = _channels(color)
    return 0.2126 * channel(red) + 0.7152 * channel(green) + 0.0722 * channel(blue)


def contrast_ratio(a: str, b: str) -> float:
    """WCAG 对比度，用于保证辅助文字在任意派生主题下都可读。"""
    la, lb = _luminance(a), _luminance(b)
    return (max(la, lb) + 0.05) / (min(la, lb) + 0.05)


def readable_muted(
    text: str, base: str, target: float = 4.5, start: float = 0.44
) -> str:
    """从最淡的混合比例开始，逐步加深直到达到目标对比度。

    这样辅助文字始终保留最大可能的视觉层级，同时满足 WCAG AA。
    """
    ratio = start
    while ratio > 0.08:
        candidate = mix(text, base, ratio)
        if contrast_ratio(candidate, base) >= target:
            return candidate
        ratio -= 0.02
    return mix(text, base, 0.08)


def button_colors(accent: str, target: float = 4.6) -> tuple[str, str]:
    """返回 (实际按钮底色, 其上文字色)，保证主按钮达到 AA 对比度。

    自定义强调色可能落在「白字和深字都不够」的中间亮度区间，
    此时对底色做最小幅度压暗，用户几乎察觉不到色相变化。
    """
    white = contrast_ratio(accent, "#FFFFFF")
    ink = contrast_ratio(accent, _INK)
    if max(white, ink) >= target:
        return accent, ("#FFFFFF" if white >= ink else _INK)
    candidate = accent
    for _ in range(24):
        candidate = darken(candidate, 0.04)
        if contrast_ratio(candidate, "#FFFFFF") >= target:
            return candidate, "#FFFFFF"
    return darken(accent, 0.6), "#FFFFFF"


def readable_accent_text(
    accent: str, background: str, dark: bool, target: float = 4.6
) -> str:
    """强调色文字在 accent_soft 背景上按对比度自动收敛。"""
    for step in range(26):
        ratio = step * 0.04
        candidate = lighten(accent, ratio) if dark else darken(accent, ratio)
        if contrast_ratio(candidate, background) >= target:
            return candidate
    return "#FFFFFF" if dark else _INK


@dataclass(frozen=True)
class Theme:
    """完整调色板。字段是派生结果，外部模块仍按字段名直接读取。"""

    key: str
    name: str
    description: str
    mode: str

    window: str
    sidebar: str
    card: str
    card_border: str

    text: str
    text_muted: str
    text_soft: str
    icon_muted: str

    accent: str
    accent_hover: str
    accent_pressed: str
    on_accent: str
    accent_soft: str
    accent_text: str

    hover: str
    input_bg: str
    input_border: str
    divider: str
    chip_bg: str
    chip_border: str

    scrollbar: str
    scrollbar_hover: str

    overlay: str
    overlay_alpha: int

    success_bg: str
    success_fg: str
    info_bg: str
    info_fg: str
    warning_bg: str
    warning_fg: str
    danger_bg: str
    danger_fg: str


@dataclass(frozen=True)
class ThemeSpec:
    """一套主题的基色输入，其余颜色全部派生。"""

    key: str
    name: str
    description: str
    mode: str  # "dark" | "light"
    window: str
    sidebar: str
    card: str
    border: str
    text: str
    accent: str
    overlay_alpha: int


_THEME_SPECS: tuple[ThemeSpec, ...] = (
    ThemeSpec(
        key="night",
        name="夜",
        description="深色低亮，适合夜间使用",
        mode="dark",
        window="#14161C",
        sidebar="#191C24",
        card="#1C1F28",
        border="#2B3040",
        text="#E9EBF3",
        accent="#F0729F",
        overlay_alpha=118,
    ),
    ThemeSpec(
        key="day",
        name="昼",
        description="明亮清爽的浅色主题",
        mode="light",
        window="#F6F7FB",
        sidebar="#FFFFFF",
        card="#FFFFFF",
        border="#E7EAF2",
        text="#1B2130",
        accent="#B8326A",
        overlay_alpha=140,
    ),
    ThemeSpec(
        key="sakura",
        name="樱花",
        description="柔和粉色，落樱与晨光的颜色",
        mode="light",
        window="#FFF6F9",
        sidebar="#FFF0F5",
        card="#FFFCFD",
        border="#F0D9E3",
        text="#4C2B36",
        accent="#C0456F",
        overlay_alpha=132,
    ),
)

_SPEC_BY_KEY: dict[str, ThemeSpec] = {spec.key: spec for spec in _THEME_SPECS}

_SEMANTIC_FG: dict[str, dict[str, str]] = {
    "dark": {
        "success": "#5DCAA5",
        "info": "#85B7EB",
        "warning": "#EF9F27",
        "danger": "#F09595",
    },
    "light": {
        "success": "#0F6E56",
        "info": "#185FA5",
        "warning": "#854F0B",
        "danger": "#A32D2D",
    },
}


def _derive(spec: ThemeSpec) -> Theme:
    dark = spec.mode == "dark"
    base, card, border = spec.window, spec.card, spec.border
    text = spec.text
    accent, on_accent = button_colors(spec.accent)

    text_muted = readable_muted(text, base)
    text_soft = mix(text, base, 0.24)
    icon_muted = readable_muted(text, base, target=3.0, start=0.38)

    input_bg = mix(card, base, 0.35)
    input_border = mix(border, base, 0.10)
    divider = mix(border, base, 0.38)
    hover = mix(card, accent, 0.07 if dark else 0.05)
    chip_border = mix(border, base, 0.12)
    scrollbar = mix(text, base, 0.80)
    scrollbar_hover = mix(text, base, 0.68)

    # hover / pressed 始终朝「提高文字对比度」的方向调整。
    if on_accent == "#FFFFFF":
        accent_hover = darken(accent, 0.08)
        accent_pressed = darken(accent, 0.16)
    else:
        accent_hover = lighten(accent, 0.08)
        accent_pressed = darken(accent, 0.03)
    accent_soft = mix(accent, base, 0.86 if dark else 0.88)
    accent_text = readable_accent_text(accent, accent_soft, dark)

    overlay = darken(base, 0.35) if dark else lighten(base, 0.45)

    semantic = _SEMANTIC_FG[spec.mode]
    state_bg = {
        name: mix(fg, base, 0.86 if dark else 0.88)
        for name, fg in semantic.items()
    }

    return Theme(
        key=spec.key,
        name=spec.name,
        description=spec.description,
        mode=spec.mode,
        window=base,
        sidebar=spec.sidebar,
        card=card,
        card_border=border,
        text=text,
        text_muted=text_muted,
        text_soft=text_soft,
        icon_muted=icon_muted,
        accent=accent,
        accent_hover=accent_hover,
        accent_pressed=accent_pressed,
        on_accent=on_accent,
        accent_soft=accent_soft,
        accent_text=accent_text,
        hover=hover,
        input_bg=input_bg,
        input_border=input_border,
        divider=divider,
        chip_bg=card,
        chip_border=chip_border,
        scrollbar=scrollbar,
        scrollbar_hover=scrollbar_hover,
        overlay=overlay,
        overlay_alpha=spec.overlay_alpha,
        success_bg=state_bg["success"],
        success_fg=semantic["success"],
        info_bg=state_bg["info"],
        info_fg=semantic["info"],
        warning_bg=state_bg["warning"],
        warning_fg=semantic["warning"],
        danger_bg=state_bg["danger"],
        danger_fg=semantic["danger"],
    )


THEMES: tuple[Theme, ...] = tuple(_derive(spec) for spec in _THEME_SPECS)
THEME_BY_KEY: dict[str, Theme] = {theme.key: theme for theme in THEMES}
DEFAULT_THEME = THEMES[0]


def derive_theme(key: str, accent: str | None = None) -> Theme:
    """按主题 key 重新派生；传入 accent 可生成自定义强调色版本。

    阶段 3 的「强调色自定义」直接复用此函数，不需要再维护一份色板。
    """
    spec = _SPEC_BY_KEY.get(key)
    if spec is None:
        raise KeyError(f"未知主题：{key}")
    if accent:
        _channels(accent)  # 提前校验，避免非法颜色进入调色板
        spec = replace(spec, accent=accent)
    return _derive(spec)


def scale_values() -> dict[str, str]:
    """供 QSS 模板注入的尺度变量。"""
    return {field.name: str(getattr(SCALE, field.name)) for field in fields(SCALE)}

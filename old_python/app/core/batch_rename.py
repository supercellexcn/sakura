"""批量重命名：规则链、范围筛选、冲突处理与安全执行。

设计要点：
- 规则链（Rule）按顺序作用于「文件名主体」，扩展名单独维护；
- 预览与执行共用同一份 RenameItem 快照，执行前校验文件指纹；
- 保留两步临时名重命名，避免 A->B、B->A 之类的相互覆盖；
- 所有可撤销操作都能导出 JSON 清单，支持跨会话回滚。
"""

from __future__ import annotations

import csv
import hashlib
import json
import os
import re
import unicodedata
import uuid
from collections import defaultdict
from dataclasses import dataclass, field
from datetime import datetime
from pathlib import Path
from typing import Callable, Iterable

from .naming import INVALID_CHARS, validate_filename

STATUS_OK = "可重命名"
STATUS_SAME = "无变化"
STATUS_SKIP = "跳过"
STATUS_DONE = "已完成"

SORT_CHOICES: tuple[tuple[str, str], ...] = (
    ("文件名称", "name"),
    ("名称（自然排序）", "natural"),
    ("修改时间", "mtime"),
    ("创建时间", "ctime"),
    ("文件大小", "size"),
    ("扩展名", "ext"),
)

CONFLICT_CHOICES: tuple[tuple[str, str], ...] = (
    ("跳过冲突项", "skip"),
    ("自动追加序号", "suffix"),
    ("覆盖已存在文件（危险）", "overwrite"),
)

SCOPE_CHOICES: tuple[tuple[str, str], ...] = (
    ("文件名主体", "stem"),
    ("扩展名", "ext"),
    ("完整文件名", "full"),
)

POSITION_CHOICES: tuple[tuple[str, str], ...] = (
    ("开头", "head"),
    ("结尾", "tail"),
    ("指定位置", "at"),
)

STYLE_CHOICES: tuple[tuple[str, str], ...] = (
    ("数字", "number"),
    ("字母", "letter"),
    ("罗马数字", "roman"),
)

CASE_CHOICES: tuple[tuple[str, str], ...] = (
    ("小写", "lower"),
    ("大写", "upper"),
)

_MAX_NAME_LENGTH = 240
_TEMP_PREFIX = ".__sakura_tmp_"
_HASH_SIZE_LIMIT = 64 * 1024 * 1024


class RuleError(ValueError):
    """规则参数或表达式不合法，页面应提示用户而不是崩掉。"""


# ---------------- 规则描述（页面据此生成参数控件） ----------------

@dataclass(frozen=True)
class FieldSpec:
    key: str
    label: str
    type: str = "text"          # text | combo | spin | check
    default: object = ""
    options: tuple[tuple[str, str], ...] = ()
    minimum: int = 0
    maximum: int = 9999
    placeholder: str = ""
    tooltip: str = ""


@dataclass(frozen=True)
class RuleSpec:
    kind: str
    label: str
    description: str
    fields: tuple[FieldSpec, ...] = ()


def _text(key, label, default="", placeholder="", tooltip=""):
    return FieldSpec(key, label, "text", default, (), 0, 9999, placeholder, tooltip)


def _combo(key, label, options, default):
    return FieldSpec(key, label, "combo", default, options)


def _spin(key, label, default=0, minimum=0, maximum=9999, tooltip=""):
    return FieldSpec(key, label, "spin", default, (), minimum, maximum, "", tooltip)


def _check(key, label, default=False, tooltip=""):
    return FieldSpec(key, label, "check", default, (), 0, 1, "", tooltip)


_NUMBER_FIELDS = (
    _combo("position", "序号位置", POSITION_CHOICES, "head"),
    _spin("at", "插入位置", 0, 0, 9999),
    _spin("start", "起始序号", 1, 0, 999999),
    _spin("step", "步长", 1, 1, 99999),
    _spin("width", "补零位数", 0, 0, 12, "0 = 按文件数量自动决定位数"),
    _combo("style", "序号样式", STYLE_CHOICES, "number"),
    _combo("case", "字母大小写", CASE_CHOICES, "lower"),
    _text("connector", "连接符", "_", "例如 _ 或 -，可留空"),
    _check("group", "按父目录重新编号", False, "递归处理时每个子文件夹从起始序号重新开始"),
)

RULE_SPECS: tuple[RuleSpec, ...] = (
    RuleSpec(
        "replace", "替换", "把查找到的文本换成新文本，支持正则与捕获组",
        (
            _text("find", "查找内容", "", "必填，支持正则"),
            _text("replace", "替换为", "", "可留空表示删除；正则模式支持 \\1 等捕获组"),
            _check("regex", "正则表达式", False),
            _check("case_sensitive", "区分大小写", False),
            _combo("scope", "作用范围", SCOPE_CHOICES, "stem"),
            _check("all_matches", "替换全部匹配", True),
        ),
    ),
    RuleSpec(
        "insert", "新增", "在主体开头 / 结尾 / 指定位置插入内容，支持占位符",
        (
            _text("text", "插入内容", "", "支持 {name} {num} {date} 等占位符"),
            _combo("position", "插入位置", POSITION_CHOICES, "head"),
            _spin("at", "字符位置", 0, 0, 9999),
            _text("connector", "连接符", "_", "可留空"),
        ),
    ),
    RuleSpec(
        "delete", "删除", "按字符数、位置、正则或字符集删除主体中的内容",
        (
            _combo("mode", "删除方式", (
                ("前 N 个字符", "first"),
                ("后 N 个字符", "last"),
                ("指定范围", "range"),
                ("正则匹配", "regex"),
                ("指定字符集", "chars"),
            ), "first"),
            _spin("count", "字符数", 1, 0, 9999),
            _spin("start", "起始位置", 0, 0, 9999),
            _spin("length", "删除长度", 1, 0, 9999),
            _text("pattern", "正则 / 字符集", "", "regex 填表达式，chars 填要删除的字符"),
            _check("case_sensitive", "区分大小写", False),
        ),
    ),
    RuleSpec("number", "编号", "按排序结果分配序号，可分组重置", _NUMBER_FIELDS),
    RuleSpec(
        "case", "大小写", "转换主体或扩展名的大小写",
        (
            _combo("mode", "转换方式", (
                ("主体全部大写", "upper"),
                ("主体全部小写", "lower"),
                ("主体词首大写", "title"),
                ("主体句首大写", "sentence"),
                ("扩展名小写", "ext_lower"),
                ("扩展名大写", "ext_upper"),
            ), "lower"),
        ),
    ),
    RuleSpec(
        "extension", "扩展名", "设置、转换或移除扩展名",
        (
            _combo("mode", "操作", (
                ("设为指定值", "set"),
                ("转小写", "lower"),
                ("转大写", "upper"),
                ("移除", "remove"),
            ), "lower"),
            _text("value", "新扩展名", "", "例如 .flac，留空表示不设置"),
        ),
    ),
    RuleSpec(
        "template", "模板", "用占位符拼出完整文件名，最灵活的命名方式",
        (
            _text(
                "template", "命名模板", "{name}{ext}",
                "{name} {current} {ext} {num} {index} {group} {letter} {roman} "
                "{parent} {folder:1} {date:%Y%m%d} {mtime:%Y} {size} "
                "{size:MB} {line} {hash:md5:8} {uuid}",
                "含 {ext} 时渲染结果即完整文件名；否则自动保留当前扩展名",
            ),
        ),
    ),
    RuleSpec(
        "clean", "清理", "去除首尾空白、合并空格、替换非法字符、全角转半角",
        (
            _check("trim", "去除首尾空白", True),
            _check("collapse", "合并连续空格", True),
            _check("illegal", "非法字符替换为 _", True),
            _check("fullwidth", "全角转半角", False),
            _text("strip_chars", "额外去除首尾字符", " -_.", "可留空"),
        ),
    ),
    RuleSpec(
        "hash", "哈希", "用文件名或内容的哈希值命名",
        (
            _combo("algo", "算法", (("MD5", "md5"), ("SHA-1", "sha1"), ("SHA-256", "sha256")), "md5"),
            _spin("length", "截取长度", 12, 1, 64),
            _combo("source", "哈希来源", (("文件名", "name"), ("文件内容", "content")), "name"),
            _check("keep_name", "保留原名并追加", True),
        ),
    ),
    RuleSpec(
        "list", "列表映射", "按顺序从外部列表 / CSV 取新名字（列表文件在上方范围区选择）",
        (
            _spin("column", "取第几列", 1, 1, 99),
            _combo("fallback", "列表不足时", (("跳过该文件", "skip"), ("保留原名", "keep")), "skip"),
        ),
    ),
)

_SPEC_BY_KIND = {spec.kind: spec for spec in RULE_SPECS}


def rule_spec(kind: str) -> RuleSpec:
    return _SPEC_BY_KIND.get(kind, RULE_SPECS[0])


def default_params(kind: str) -> dict:
    spec = rule_spec(kind)
    return {item.key: item.default for item in spec.fields}


@dataclass
class Rule:
    kind: str
    enabled: bool = True
    params: dict = field(default_factory=dict)

    def get(self, key: str, fallback=None):
        value = self.params.get(key, default_params(self.kind).get(key))
        return fallback if value is None else value


@dataclass
class RenameOptions:
    recursive: bool = False
    include_dirs: bool = False
    include_ext: str = ""
    exclude_ext: str = ""
    name_regex: str = ""
    sort_by: str = "name"
    descending: bool = False
    conflict_policy: str = "skip"
    # 供模板 {num} / {letter} / {roman} 使用的全局编号参数
    number_start: int = 1
    number_step: int = 1
    number_width: int = 0
    number_style: str = "number"
    number_case: str = "lower"
    group_numbering: bool = False
    # 列表映射
    list_file: str = ""
    list_delimiter: str = "line"     # line | csv | tab | semicolon
    list_header: bool = False


@dataclass
class RenameItem:
    source: Path
    original_name: str
    target_name: str
    status: str = STATUS_OK
    reason: str = ""
    selected: bool = True
    locked: bool = False             # 手工改过新名，规则刷新时保留
    is_dir: bool = False
    index: int = 0
    group_index: int = 0
    signature: tuple[int, int] = (0, 0)   # (size, mtime_ns) 用于执行前校验快照

    @property
    def is_error(self) -> bool:
        return self.status.startswith(("无效", "冲突", "失败"))

    @property
    def active(self) -> bool:
        return self.selected and self.status == STATUS_OK and self.target_name != self.original_name


@dataclass
class ApplyResult:
    applied: list[RenameItem] = field(default_factory=list)
    errors: list[str] = field(default_factory=list)
    cancelled: bool = False

    @property
    def ok(self) -> bool:
        return not self.errors and not self.cancelled


@dataclass
class NameContext:
    source: Path
    root: Path
    original_stem: str
    original_ext: str
    stem: str
    ext: str
    index: int
    group_index: int
    total: int
    group_total: int
    stat: os.stat_result | None
    relative_parts: tuple[str, ...]
    list_values: list[list[str]]
    number_value: int
    group_number_value: int
    auto_width: int
    group_auto_width: int
    number_label: str
    group_number_label: str
    letter_label: str
    roman_label: str
    override_full: str | None = None


# ---------------- 预设与序列化 ----------------

def _rule(kind: str, **params) -> Rule:
    merged = default_params(kind)
    merged.update(params)
    return Rule(kind, True, merged)


BUILTIN_PRESETS: dict[str, list[Rule]] = {
    "统一编号 + 保留原名": [
        _rule("clean"),
        _rule("number", position="head", connector="_", width=0, start=1),
    ],
    "清空重编号": [
        _rule("template", template="{num:3}{ext}"),
    ],
    "音声规范化": [
        _rule("clean", fullwidth=True),
        _rule("replace", find=r"\s+", replace="_", regex=True),
        _rule("extension", mode="lower"),
    ],
    "扩展名小写": [_rule("extension", mode="lower")],
    "日期前缀": [
        _rule("insert", text="{date:%Y%m%d}", position="head", connector="_"),
    ],
}


def rules_to_json(rules: Iterable[Rule]) -> str:
    return json.dumps(
        [{"kind": r.kind, "enabled": r.enabled, "params": r.params} for r in rules],
        ensure_ascii=False,
    )


def rules_from_json(text: str) -> list[Rule]:
    raw = json.loads(text or "[]")
    result: list[Rule] = []
    if not isinstance(raw, list):
        return result
    for entry in raw:
        if not isinstance(entry, dict):
            continue
        kind = str(entry.get("kind", ""))
        if kind not in _SPEC_BY_KIND:
            continue
        params = default_params(kind)
        supplied = entry.get("params")
        if isinstance(supplied, dict):
            params.update({key: value for key, value in supplied.items() if key in params})
        result.append(Rule(kind, bool(entry.get("enabled", True)), params))
    return result


# ---------------- 辅助函数 ----------------

def _letters(number: int) -> str:
    """1 -> A, 26 -> Z, 27 -> AA。"""
    if number < 1:
        return ""
    result = ""
    while number > 0:
        number, remainder = divmod(number - 1, 26)
        result = chr(65 + remainder) + result
    return result


def _roman(number: int) -> str:
    if not 1 <= number <= 3999:
        return str(number)
    table = (
        (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"),
        (100, "C"), (90, "XC"), (50, "L"), (40, "XL"),
        (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I"),
    )
    result = ""
    for value, symbol in table:
        while number >= value:
            result += symbol
            number -= value
    return result


def _format_label(value: int, width: int, style: str, case: str) -> str:
    if style == "letter":
        label = _letters(value)
    elif style == "roman":
        label = _roman(value)
    else:
        label = f"{value:0{width}d}" if width > 0 else str(value)
    return label.lower() if case == "lower" and style != "number" else label


def _auto_width(start: int, step: int, count: int) -> int:
    return max(1, len(str(start + max(0, count - 1) * step)))


def _natural_key(text: str):
    return tuple(
        (1, int(part)) if part.isdigit() else (0, part.casefold())
        for part in re.split(r"(\d+)", text)
    )


def _stat_of(path: Path) -> os.stat_result | None:
    try:
        return path.stat()
    except OSError:
        return None


def _signature(stat: os.stat_result | None) -> tuple[int, int]:
    if stat is None:
        return (0, 0)
    return (int(stat.st_size), int(stat.st_mtime_ns))


def _split_name(name: str, is_dir: bool) -> tuple[str, str]:
    if is_dir:
        return name, ""
    stem, ext = os.path.splitext(name)
    return stem, ext


def _ext_set(values: str) -> set[str]:
    result: set[str] = set()
    for raw in re.split(r"[,;\s]+", values.strip()):
        token = raw.strip().casefold()
        if not token:
            continue
        result.add(token if token.startswith(".") else f".{token}")
    return result


def _compile(pattern: str, case_sensitive: bool) -> re.Pattern:
    try:
        return re.compile(pattern, 0 if case_sensitive else re.IGNORECASE)
    except re.error as exc:
        raise RuleError(f"正则表达式无效：{exc}") from exc


def _safe_strftime(value: datetime, fmt: str) -> str:
    try:
        return value.strftime(fmt or "%Y%m%d")
    except (ValueError, OSError):
        return ""


def _hash_of(ctx: NameContext, algo: str, source: str, length: int) -> str:
    try:
        digest = hashlib.new(algo)
    except ValueError as exc:
        raise RuleError(f"不支持的哈希算法：{algo}") from exc
    data = (ctx.original_stem + ctx.original_ext).encode("utf-8", "replace")
    if source == "content" and ctx.stat is not None and ctx.stat.st_size <= _HASH_SIZE_LIMIT:
        try:
            data = ctx.source.read_bytes()
        except OSError:
            pass
    digest.update(data)
    return digest.hexdigest()[:max(1, min(64, int(length)))]


_TOKEN_RE = re.compile(r"\{([a-zA-Z_]+)(?::([^{}]*))?\}")


def render_template(template: str, ctx: NameContext, options: RenameOptions) -> str:
    """展开 {name} / {num:3} / {date:%Y%m%d} / {folder:1} 等占位符。"""

    def resolve(match: re.Match) -> str:
        key = match.group(1).lower()
        arg = match.group(2) or ""
        if key == "name":
            return ctx.original_stem
        if key in ("current", "stem"):
            return ctx.stem
        if key == "ext":
            return ctx.ext
        if key == "extname":
            return ctx.ext.lstrip(".")
        if key in ("num", "index"):
            width = int(arg) if arg.isdigit() else (options.number_width or ctx.auto_width)
            return _format_label(ctx.number_value, width, "number", options.number_case)
        if key == "group":
            width = int(arg) if arg.isdigit() else (options.number_width or ctx.group_auto_width)
            return _format_label(ctx.group_number_value, width, "number", options.number_case)
        if key == "letter":
            return _format_label(ctx.number_value, 0, "letter", options.number_case)
        if key == "roman":
            return _format_label(ctx.number_value, 0, "roman", options.number_case)
        if key == "parent":
            return ctx.source.parent.name
        if key == "folder":
            depth = int(arg) if arg.isdigit() else 1
            parts = ctx.relative_parts
            return parts[depth - 1] if 1 <= depth <= len(parts) else ""
        if key == "date":
            return _safe_strftime(datetime.now(), arg)
        if key in ("mtime", "ctime"):
            timestamp = getattr(ctx.stat, f"st_{key}", None) if ctx.stat else None
            if timestamp is None:
                return ""
            return _safe_strftime(datetime.fromtimestamp(timestamp), arg)
        if key == "size":
            size = ctx.stat.st_size if ctx.stat else 0
            unit = arg.upper()
            if unit == "KB":
                return f"{size / 1024:.0f}"
            if unit == "MB":
                return f"{size / 1024 / 1024:.1f}"
            return str(size)
        if key == "line":
            values = [row[0] if row else "" for row in ctx.list_values]
            position = ctx.index - 1
            return values[position] if 0 <= position < len(values) else ""
        if key == "hash":
            bits = arg.split(":")
            return _hash_of(ctx, bits[0] if bits else "md5", "name", int(bits[1]) if len(bits) > 1 and bits[1].isdigit() else 12)
        if key == "uuid":
            return uuid.uuid4().hex[:8]
        return match.group(0)

    return _TOKEN_RE.sub(resolve, template)


def _list_rows(options: RenameOptions) -> list[list[str]]:
    path_text = options.list_file.strip()
    if not path_text:
        return []
    path = Path(path_text)
    if not path.is_file():
        raise RuleError("列表映射文件不存在，请在「范围与排序」中重新选择。")
    try:
        raw = path.read_text(encoding="utf-8-sig")
    except UnicodeDecodeError:
        raw = path.read_text(encoding="gbk", errors="replace")
    except OSError as exc:
        raise RuleError(f"无法读取列表文件：{exc}") from exc

    if options.list_delimiter == "line":
        rows = [[line.strip()] for line in raw.splitlines() if line.strip()]
    else:
        delimiter = {"csv": ",", "tab": "\t", "semicolon": ";"}.get(
            options.list_delimiter, ","
        )
        rows = [list(row) for row in csv.reader(raw.splitlines(), delimiter=delimiter)]
    if options.list_header and rows:
        rows = rows[1:]
    return rows


# ---------------- 规则执行 ----------------

def _apply_insert(stem: str, text: str, position: str, at: int, connector: str) -> str:
    piece = f"{text}{connector}" if position == "head" else (
        f"{connector}{text}" if position == "tail" else text
    )
    if position == "head":
        return piece + stem
    if position == "tail":
        return stem + piece
    offset = max(0, min(len(stem), int(at)))
    return stem[:offset] + piece + stem[offset:]


def apply_rule(ctx: NameContext, rule: Rule, options: RenameOptions) -> None:
    """就地修改 ctx.stem / ctx.ext / ctx.override_full。"""
    kind = rule.kind
    p = rule.params

    if kind == "replace":
        find = str(p.get("find", ""))
        if not find:
            return
        replacement = str(p.get("replace", ""))
        scope = str(p.get("scope", "stem"))
        count = 0 if bool(p.get("all_matches", True)) else 1
        sensitive = bool(p.get("case_sensitive", False))
        if bool(p.get("regex", False)):
            pattern = _compile(find, sensitive)
            def render(value: str) -> str:
                try:
                    return pattern.sub(replacement, value, count=count)
                except re.error as exc:
                    raise RuleError(f"替换文本中的捕获组引用无效：{exc}") from exc
        else:
            pattern = _compile(re.escape(find), sensitive)
            def render(value: str) -> str:
                return pattern.sub(lambda _m: replacement, value, count=count)

        if scope == "stem":
            ctx.stem = render(ctx.stem)
        elif scope == "ext":
            ctx.ext = render(ctx.ext)
        else:
            full = render(ctx.stem + ctx.ext)
            ctx.stem, ctx.ext = _split_name(full, False)

    elif kind == "insert":
        text = render_template(str(p.get("text", "")), ctx, options)
        ctx.stem = _apply_insert(
            ctx.stem, text, str(p.get("position", "head")),
            int(p.get("at", 0) or 0), str(p.get("connector", "")),
        )

    elif kind == "delete":
        mode = str(p.get("mode", "first"))
        stem = ctx.stem
        if mode == "first":
            stem = stem[max(0, int(p.get("count", 1) or 0)):]
        elif mode == "last":
            count = max(0, int(p.get("count", 1) or 0))
            stem = stem[:-count] if count else stem
        elif mode == "range":
            start = max(0, int(p.get("start", 0) or 0))
            length = max(0, int(p.get("length", 1) or 0))
            stem = stem[:start] + stem[start + length:]
        elif mode == "regex":
            pattern = str(p.get("pattern", ""))
            if pattern:
                stem = _compile(pattern, bool(p.get("case_sensitive", False))).sub("", stem)
        elif mode == "chars":
            chars = set(str(p.get("pattern", "")))
            stem = "".join(char for char in stem if char not in chars)
        ctx.stem = stem

    elif kind == "number":
        grouped = bool(p.get("group", False)) or options.group_numbering
        start = int(p.get("start", options.number_start) or 0)
        step = max(1, int(p.get("step", options.number_step) or 1))
        ordinal = ctx.group_index if grouped else ctx.index
        count = ctx.group_total if grouped else ctx.total
        value = start + (ordinal - 1) * step
        width = int(p.get("width", 0) or 0)
        if width <= 0:
            width = _auto_width(start, step, count)
        label = _format_label(value, width, str(p.get("style", "number")), str(p.get("case", "lower")))
        ctx.stem = _apply_insert(
            ctx.stem, label, str(p.get("position", "head")),
            int(p.get("at", 0) or 0), str(p.get("connector", "")),
        )

    elif kind == "case":
        mode = str(p.get("mode", "lower"))
        if mode == "upper":
            ctx.stem = ctx.stem.upper()
        elif mode == "lower":
            ctx.stem = ctx.stem.lower()
        elif mode == "title":
            ctx.stem = ctx.stem.title()
        elif mode == "sentence":
            ctx.stem = ctx.stem[:1].upper() + ctx.stem[1:].lower()
        elif mode == "ext_lower":
            ctx.ext = ctx.ext.lower()
        elif mode == "ext_upper":
            ctx.ext = ctx.ext.upper()

    elif kind == "extension":
        mode = str(p.get("mode", "lower"))
        if mode == "set":
            value = str(p.get("value", "")).strip()
            if value and not value.startswith("."):
                value = f".{value}"
            ctx.ext = value
        elif mode == "lower":
            ctx.ext = ctx.ext.lower()
        elif mode == "upper":
            ctx.ext = ctx.ext.upper()
        elif mode == "remove":
            ctx.ext = ""

    elif kind == "template":
        template = str(p.get("template", "{name}{ext}"))
        rendered = render_template(template, ctx, options)
        if "{ext}" in template or "{extname" in template:
            ctx.override_full = rendered
        else:
            ctx.stem, ctx.ext = _split_name(rendered, False)

    elif kind == "clean":
        stem = ctx.stem
        if bool(p.get("fullwidth", False)):
            stem = unicodedata.normalize("NFKC", stem)
        if bool(p.get("illegal", True)):
            stem = "".join("_" if char in INVALID_CHARS or ord(char) < 32 else char for char in stem)
        if bool(p.get("collapse", True)):
            stem = re.sub(r"\s+", " ", stem)
        if bool(p.get("trim", True)):
            stem = stem.strip()
        extra = str(p.get("strip_chars", ""))
        if extra:
            stem = stem.strip(extra)
        ctx.stem = stem

    elif kind == "hash":
        label = _hash_of(
            ctx, str(p.get("algo", "md5")), str(p.get("source", "name")),
            int(p.get("length", 12) or 12),
        )
        ctx.stem = f"{ctx.stem}_{label}" if bool(p.get("keep_name", True)) else label

    elif kind == "list":
        column = max(1, int(p.get("column", 1) or 1)) - 1
        position = ctx.index - 1
        if 0 <= position < len(ctx.list_values):
            row = ctx.list_values[position]
            value = row[column].strip() if 0 <= column < len(row) else ""
            if value:
                ctx.stem = value
        elif str(p.get("fallback", "skip")) == "skip":
            ctx.stem = ""      # 由 build_plan 标记为跳过


def apply_rules(ctx: NameContext, rules: Iterable[Rule], options: RenameOptions) -> str:
    for rule in rules:
        if rule.enabled:
            apply_rule(ctx, rule, options)
    return ctx.override_full or (ctx.stem + ctx.ext)


# ---------------- 扫描、排序、生成计划 ----------------

def _collect(folder: Path, options: RenameOptions) -> list[Path]:
    paths = folder.rglob("*") if options.recursive else folder.iterdir()
    include = _ext_set(options.include_ext)
    exclude = _ext_set(options.exclude_ext)
    matcher = None
    if options.name_regex.strip():
        matcher = _compile(options.name_regex.strip(), False)

    result: list[Path] = []
    for path in paths:
        if path.name.startswith(_TEMP_PREFIX) or path.name.startswith(".__sakura_rollback_"):
            continue
        is_dir = path.is_dir()
        if is_dir and not options.include_dirs:
            continue
        suffix = "" if is_dir else path.suffix.casefold()
        if include and suffix not in include:
            continue
        if exclude and suffix in exclude:
            continue
        if matcher and not matcher.search(path.name):
            continue
        result.append(path)
    return result


def _sorted(paths: list[Path], options: RenameOptions) -> list[Path]:
    sort_by = options.sort_by
    stats = {path: _stat_of(path) for path in paths} if sort_by in ("mtime", "ctime", "size") else {}

    def key(path: Path):
        name = path.name
        if sort_by == "natural":
            return (path.parent.as_posix().casefold(), _natural_key(name))
        if sort_by == "mtime":
            stat = stats.get(path)
            return (getattr(stat, "st_mtime", 0), name.casefold())
        if sort_by == "ctime":
            stat = stats.get(path)
            return (getattr(stat, "st_ctime", 0), name.casefold())
        if sort_by == "size":
            stat = stats.get(path)
            return (getattr(stat, "st_size", 0), name.casefold())
        if sort_by == "ext":
            return (("" if path.is_dir() else path.suffix.casefold()), name.casefold())
        return (path.parent.as_posix().casefold(), name.casefold())

    return sorted(paths, key=key, reverse=options.descending)


def build_plan(
    folder: Path,
    rules: list[Rule],
    options: RenameOptions | None = None,
) -> list[RenameItem]:
    """扫描目录 → 规则链计算新名 → 冲突处理。同一份结果供预览与执行使用。"""
    options = options or RenameOptions()
    if not folder.is_dir():
        raise RuleError("所选文件夹不存在。")

    enabled = [rule for rule in rules if rule.enabled]
    uses_list = any(rule.kind == "list" for rule in enabled)
    rows = _list_rows(options) if uses_list else []
    values = [list(row) for row in rows] if uses_list else []

    paths = _sorted(_collect(folder, options), options)
    total = len(paths)
    group_totals: dict[Path, int] = defaultdict(int)
    for path in paths:
        group_totals[path.parent] += 1
    group_seen: dict[Path, int] = defaultdict(int)

    auto_width = _auto_width(options.number_start, options.number_step, total)
    items: list[RenameItem] = []
    for position, path in enumerate(paths, start=1):
        is_dir = path.is_dir()
        stem, ext = _split_name(path.name, is_dir)
        stat = _stat_of(path)
        parent = path.parent
        group_seen[parent] += 1
        group_index = group_seen[parent]
        group_total = group_totals[parent]

        number_value = options.number_start + (position - 1) * options.number_step
        group_number_value = options.number_start + (group_index - 1) * options.number_step
        width = options.number_width or auto_width
        group_width = options.number_width or _auto_width(options.number_start, options.number_step, group_total)
        try:
            relative_parts = path.relative_to(folder).parts[:-1]
        except ValueError:
            relative_parts = ()

        ctx = NameContext(
            source=path,
            root=folder,
            original_stem=stem,
            original_ext=ext,
            stem=stem,
            ext=ext,
            index=position,
            group_index=group_index,
            total=total,
            group_total=group_total,
            stat=stat,
            relative_parts=relative_parts,
            list_values=values,
            number_value=number_value,
            group_number_value=group_number_value,
            auto_width=auto_width,
            group_auto_width=group_width,
            number_label=_format_label(number_value, width, "number", options.number_case),
            group_number_label=_format_label(group_number_value, group_width, "number", options.number_case),
            letter_label=_format_label(number_value, 0, "letter", options.number_case),
            roman_label=_format_label(number_value, 0, "roman", options.number_case),
        )
        target_name = apply_rules(ctx, enabled, options)

        item = RenameItem(
            source=path,
            original_name=path.name,
            target_name=target_name,
            is_dir=is_dir,
            index=position,
            group_index=group_index,
            signature=_signature(stat),
        )
        if uses_list and not target_name.strip():
            item.status = STATUS_SKIP
            item.reason = "列表行不足，已跳过"
            item.selected = False
        items.append(item)

    return resolve_plan(items, options)


def _revalidate(item: RenameItem) -> None:
    name = item.target_name
    if not name.strip():
        item.status, item.reason = "无效：名称为空", "规则生成了空文件名"
        return
    if len(name) > _MAX_NAME_LENGTH:
        item.status, item.reason = "无效：名称过长", f"超过 {_MAX_NAME_LENGTH} 个字符"
        return
    error = validate_filename(name)
    if error:
        item.status, item.reason = f"无效：{error}", error
        return
    if name == item.original_name:
        item.status, item.reason = STATUS_SAME, ""
        return
    item.status, item.reason = STATUS_OK, ""


def _unique_suffix(stem: str, ext: str, reserved: set[str]) -> str:
    for number in range(1, 1000):
        candidate = f"{stem} ({number}){ext}"
        if candidate.casefold() not in reserved:
            return candidate
    return f"{stem} ({uuid.uuid4().hex[:6]}){ext}"


def resolve_plan(items: list[RenameItem], options: RenameOptions) -> list[RenameItem]:
    """合法性校验 + 冲突检测 + 冲突策略处理；可对手工改名后的计划重复调用。

    被跳过的项不会让出原名，因此采用迭代：每轮剔除冲突项后重新计算
    「磁盘上真正被占用」的名字，直到没有新变化，避免链式误判。
    """
    occupied: dict[Path, set[str]] = defaultdict(set)
    for parent in {item.source.parent for item in items}:
        try:
            occupied[parent] = {entry.name.casefold() for entry in parent.iterdir()}
        except OSError:
            occupied[parent] = set()

    mutable = [
        item for item in items
        if item.status not in (STATUS_SKIP, STATUS_DONE)
    ]
    policy = options.conflict_policy

    for _round in range(4):
        # 保留「因冲突被自动跳过」的状态提示，其余项恢复到待评估状态
        for item in mutable:
            if not item.selected and item.is_error:
                continue
            item.status, item.reason = STATUS_OK, ""
        for item in mutable:
            if not item.selected and item.is_error:
                continue
            _revalidate(item)
            if item.locked and item.status == STATUS_OK:
                item.reason = "手工指定"

        candidates = [
            item for item in mutable
            if item.selected and item.status == STATUS_OK
            and item.target_name != item.original_name
        ]

        released: dict[Path, set[str]] = defaultdict(set)
        originals: dict[Path, set[str]] = defaultdict(set)
        for item in candidates:
            released[item.source.parent].add(item.original_name.casefold())
            originals[item.source.parent].add(item.original_name.casefold())
        taken = {
            parent: set(names) - released[parent]
            for parent, names in occupied.items()
        }
        assigned: dict[Path, set[str]] = defaultdict(set)
        changed = False

        for item in candidates:
            parent = item.source.parent
            key = item.target_name.casefold()
            own_key = item.original_name.casefold()
            disk_busy = key in taken[parent] and key != own_key
            plan_busy = key in assigned[parent]

            if not (disk_busy or plan_busy):
                assigned[parent].add(key)
                continue

            if policy == "suffix":
                reserved = set(taken[parent]) | set(assigned[parent]) | originals[parent]
                stem, ext = _split_name(item.target_name, item.is_dir)
                item.target_name = _unique_suffix(stem, ext, reserved)
                _revalidate(item)
                if item.status == STATUS_OK:
                    item.reason = "已自动追加序号消解冲突"
                    assigned[parent].add(item.target_name.casefold())
                changed = True
            elif policy == "overwrite" and disk_busy and not plan_busy:
                item.reason = "将覆盖磁盘上已存在的同名文件"
                assigned[parent].add(key)
            else:
                item.status = "冲突：目标已存在" if disk_busy else "冲突：目标重名"
                item.reason = "调整规则、就地改名或更改冲突策略后重试"
                item.selected = False
                changed = True

        if not changed:
            break

    return items


def verify_snapshot(items: list[RenameItem]) -> list[str]:
    """执行前确认文件仍与预览时一致，避免 TOCTOU。"""
    problems: list[str] = []
    for item in items:
        if item.status != STATUS_OK or not item.selected:
            continue
        if not item.source.exists():
            problems.append(f"{item.original_name}：源文件已不存在")
            continue
        if _signature(_stat_of(item.source)) != item.signature:
            problems.append(f"{item.original_name}：文件在预览后发生变化")
    return problems


# ---------------- 执行、撤销与清单 ----------------

def _temp_path(parent: Path) -> Path:
    return parent / f"{_TEMP_PREFIX}{uuid.uuid4().hex}"


def _restore(pairs: list[tuple[Path, Path]]) -> list[str]:
    """把 (当前位置, 原始位置) 依次还原，返回失败说明。"""
    errors: list[str] = []
    for current, original in reversed(pairs):
        if not current.exists():
            continue
        try:
            current.rename(original)
        except OSError as exc:
            errors.append(f"{current.name} -> {original.name} 还原失败：{exc}")
    return errors


def apply_plan(
    items: list[RenameItem],
    options: RenameOptions | None = None,
    progress: Callable[[int, int, str], None] | None = None,
    cancelled: Callable[[], bool] | None = None,
) -> ApplyResult:
    """两步重命名：先全部改成临时名，再改成目标名；失败或取消时整体回滚。"""
    options = options or RenameOptions()
    changes = [item for item in items if item.status == STATUS_OK and item.selected
               and item.target_name != item.original_name]
    result = ApplyResult()
    if not changes:
        return result

    total = len(changes)
    temporary: list[tuple[RenameItem, Path]] = []
    errors: list[str] = []
    interrupted = False

    for index, item in enumerate(changes, start=1):
        if cancelled and cancelled():
            interrupted = True
            break
        temp = _temp_path(item.source.parent)
        try:
            item.source.rename(temp)
            temporary.append((item, temp))
        except OSError as exc:
            errors.append(f"{item.original_name} -> 临时名失败：{exc}")
            break
        if progress:
            progress(index, total, item.original_name)

    if errors or interrupted:
        errors.extend(_restore([(temp, item.source) for item, temp in temporary]))
        result.errors, result.cancelled = errors, interrupted and not errors
        return result

    processed: list[tuple[Path, Path]] = []   # (目标位置, 临时位置)
    for item, temp in temporary:
        if cancelled and cancelled():
            interrupted = True
            break
        target = item.source.with_name(item.target_name)
        try:
            if options.conflict_policy == "overwrite" and target.exists():
                os.replace(temp, target)
            else:
                temp.rename(target)
            processed.append((target, temp))
            result.applied.append(item)
        except OSError as exc:
            errors.append(f"{item.original_name} -> {item.target_name} 失败：{exc}")
            break

    if errors or interrupted:
        # 先把已落地的目标名退回临时名，再统一还原到原名
        for target, temp in reversed(processed):
            if target.exists():
                try:
                    target.rename(temp)
                except OSError:
                    pass
        errors.extend(_restore([(temp, item.source) for item, temp in temporary]))
        result.applied.clear()
        result.errors, result.cancelled = errors, interrupted and not errors
        return result

    return result


def _same_path(left: Path, right: Path) -> bool:
    return os.path.normcase(os.path.abspath(str(left))) == os.path.normcase(
        os.path.abspath(str(right))
    )


def undo_rename(
    applied: list[RenameItem],
    progress: Callable[[int, int, str], None] | None = None,
    cancelled: Callable[[], bool] | None = None,
) -> ApplyResult:
    """把一批已执行的重命名还原（同样用临时名避免循环覆盖）。"""
    result = ApplyResult()
    entries = [item for item in applied if item.target_name != item.original_name]
    if not entries:
        return result

    targets = [item.source.with_name(item.target_name) for item in entries]
    for item, target in zip(entries, targets):
        if not target.exists():
            result.errors.append(f"{item.target_name}：目标文件已不存在，无法撤销")
        elif item.source.exists() and not _same_path(item.source, target):
            result.errors.append(f"{item.original_name}：原名已被占用，无法撤销")
    if result.errors:
        return result

    total = len(entries)
    staged: list[tuple[Path, Path, Path]] = []   # (临时位置, 目标位置, 原始位置)
    for index, (item, target) in enumerate(zip(entries, targets), start=1):
        if cancelled and cancelled():
            result.cancelled = True
            break
        temp = _temp_path(target.parent)
        try:
            target.rename(temp)
            staged.append((temp, target, item.source))
        except OSError as exc:
            result.errors.append(f"{item.target_name} -> 临时名失败：{exc}")
            break
        if progress:
            progress(index, total, item.target_name)

    done: list[tuple[Path, Path, Path]] = []     # (原始位置, 临时位置, 目标位置)
    for temp, target, source in staged:
        if cancelled and cancelled():
            result.cancelled = True
            break
        try:
            temp.rename(source)
            done.append((source, temp, target))
        except OSError as exc:
            result.errors.append(f"{target.name} -> {source.name} 还原失败：{exc}")
            break

    if result.errors or result.cancelled:
        for source, temp, _target in reversed(done):
            try:
                source.rename(temp)
            except OSError as exc:
                result.errors.append(f"{source.name} 回滚失败：{exc}")
        for temp, target, _source in reversed(staged):
            if temp.exists():
                try:
                    temp.rename(target)
                except OSError as exc:
                    result.errors.append(f"{temp.name} 回滚失败：{exc}")
        return result

    result.applied = list(entries)
    return result


def export_manifest(
    path: Path,
    applied: list[RenameItem],
    folder: Path,
    rules: list[Rule],
    options: RenameOptions,
) -> None:
    payload = {
        "created_at": datetime.now().isoformat(timespec="seconds"),
        "folder": str(folder),
        "rules": rules_to_json(rules),
        "options": {
            "recursive": options.recursive,
            "sort_by": options.sort_by,
            "conflict_policy": options.conflict_policy,
        },
        "entries": [
            {
                "from": str(item.source),
                "to": str(item.source.with_name(item.target_name)),
                "original_name": item.original_name,
                "target_name": item.target_name,
            }
            for item in applied
        ],
    }
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding="utf-8")


def load_manifest(path: Path) -> list[RenameItem]:
    data = json.loads(path.read_text(encoding="utf-8"))
    entries = data.get("entries", []) if isinstance(data, dict) else []
    result: list[RenameItem] = []
    for entry in entries:
        if not isinstance(entry, dict):
            continue
        target = Path(str(entry.get("to", "")))
        source = Path(str(entry.get("from", "")))
        if not target or str(target) == "." or str(source) == ".":
            continue
        result.append(RenameItem(
            source=source,
            original_name=str(entry.get("original_name", source.name)),
            target_name=str(entry.get("target_name", target.name)),
            status=STATUS_DONE,
        ))
    return result


def undo_manifest(
    items: list[RenameItem],
    progress: Callable[[int, int, str], None] | None = None,
    cancelled: Callable[[], bool] | None = None,
) -> ApplyResult:
    return undo_rename(items, progress=progress, cancelled=cancelled)


# ---------------- 兼容旧接口 ----------------

def compute_plan(
    folder: Path,
    *,
    replace_from: str = "",
    replace_to: str = "",
    ascending: bool = False,
    seq_type: str = "number",
    position: str = "head",
    start: int = 1,
    width: int = 0,
    letter_case: str = "upper",
    connector: str = "",
    sort_by: str = "name",
) -> list[RenameItem]:
    """旧版两段式规则的薄封装，避免其他模块引用失效。"""
    rules: list[Rule] = []
    if replace_from:
        rules.append(_rule("replace", find=replace_from, replace=replace_to))
    if ascending:
        rules.append(_rule(
            "number", position=position, start=start, width=width,
            style="letter" if seq_type == "letter" else "number",
            case=letter_case, connector=connector,
        ))
    return build_plan(folder, rules, RenameOptions(sort_by=sort_by))

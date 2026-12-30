"""从 DLsite 作品页获取标题、声优、年龄指定与语言版本编号。"""

from __future__ import annotations

import random
import re
import time
from dataclasses import dataclass, field
from html.parser import HTMLParser

from .naming import sanitize_component
from .proxy import MODE_SYSTEM, ProxyConfig

# 作品编号：RJ / RE 同人，VJ / BJ 商业；旧作品有 6 位编号。
RJ_PATTERN = re.compile(r"(?:RJ|RE|VJ|BJ)\d{6,8}", re.IGNORECASE)

_PAGE_URL = "https://www.dlsite.com/{section}/work/=/product_id/{rj}.html"
_API_URL = "https://www.dlsite.com/maniax/api/=/product.json?workno={rj}"
_SECTIONS = ("maniax", "home")
_HEADERS = {
    "User-Agent": (
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) "
        "AppleWebKit/537.36 (KHTML, like Gecko) "
        "Chrome/151.0.0.0 Safari/537.36"
    ),
    "Accept": (
        "text/html,application/xhtml+xml,application/xml;q=0.9,"
        "image/avif,image/webp,*/*;q=0.8"
    ),
    "Accept-Language": "ja-JP,ja;q=0.9,en-US;q=0.8,en;q=0.7",
    "Referer": "https://www.dlsite.com/",
}

# 声优行可能使用的字段名（页面按语言变化）
_VOICE_KEYS = ("声優", "声优", "聲優", "CV", "キャスト", "出演")
_AGE_KEYS = ("年齢指定", "年龄指定", "年齡指定")
_JUNK_NAMES = re.compile(
    r"お支払い|クーポン|ランキング|キャンペーン|メルマガ|特集|すべて見る|もっと見る"
)


class AudioInfoError(Exception):
    """网络请求或页面解析失败。"""


@dataclass(frozen=True)
class WorkInfo:
    voice_actors: list[str] = field(default_factory=list)
    all_ages: bool = False
    title: str = ""
    jp_code: str = ""
    cn_code: str = ""
    age_known: bool = False


class _ProductPageParser(HTMLParser):
    """解析作品页：`h1#work_name`、规格表 `dt` / `dd`、语言版本列表。

    2025 年起的页面把规格表从 `<tr><th>/<td>` 换成了
    `<div class="c-productInfo__item"><dt class="c-productInfo__key">…</dt>
    <dd class="c-productInfo__value">…</dd>`，这里同时兼容两种结构。
    """

    def __init__(self) -> None:
        super().__init__(convert_charrefs=True)
        self.headline = ""
        self.doc_title = ""
        self.fields: dict[str, tuple[str, list[str]]] = {}
        self.editions: list[tuple[str, str]] = []

        self._in_headline = False
        self._headline_parts: list[str] = []
        self._in_doc_title = False
        self._doc_title_parts: list[str] = []

        self._key: str | None = None
        self._key_parts: list[str] = []
        self._in_value = False
        self._value_parts: list[str] = []
        self._value_links: list[str] = []

        self._link_parts: list[str] | None = None
        self._edition_href = ""
        self._edition_label_parts: list[str] = []
        self._in_edition = False
        self._in_edition_label = False

    # ---------------- HTMLParser ----------------
    def handle_starttag(self, tag: str, attrs) -> None:
        tag = tag.lower()
        attributes = {key: (value or "") for key, value in attrs}
        classes = attributes.get("class", "")

        if tag == "h1" and attributes.get("id") == "work_name":
            self._in_headline = True
            self._headline_parts = []
            return
        if tag == "title":
            self._in_doc_title = True
            self._doc_title_parts = []
            return

        if tag == "dt" and "c-productInfo__key" in classes:
            self._key = None
            self._key_parts = []
        elif tag == "th":
            self._key = None
            self._key_parts = []
        elif tag == "dd" and "c-productInfo__value" in classes:
            self._begin_value()
        elif tag == "td" and self._key:
            self._begin_value()

        if tag == "a":
            if "c-workEdition__item" in classes:
                self._in_edition = True
                self._edition_href = attributes.get("href", "")
                self._edition_label_parts = []
            if self._in_value:
                self._link_parts = []
        elif tag == "span" and "c-workEdition__itemLabel" in classes:
            self._in_edition_label = True

    def handle_data(self, data: str) -> None:
        if self._in_headline:
            self._headline_parts.append(data)
        if self._in_doc_title:
            self._doc_title_parts.append(data)
        if self._key_parts is not None and not self._in_value:
            self._key_parts.append(data)
        if self._in_value:
            self._value_parts.append(data)
        if self._link_parts is not None:
            self._link_parts.append(data)
        if self._in_edition_label:
            self._edition_label_parts.append(data)

    def handle_endtag(self, tag: str) -> None:
        tag = tag.lower()
        if tag == "h1" and self._in_headline:
            self._in_headline = False
            self.headline = _clean("".join(self._headline_parts))
            return
        if tag == "title" and self._in_doc_title:
            self._in_doc_title = False
            self.doc_title = _clean("".join(self._doc_title_parts))
            return

        if tag in ("dt", "th"):
            self._key = _clean("".join(self._key_parts))
            self._key_parts = []
        elif tag in ("dd", "td") and self._in_value:
            self._in_value = False
            key = self._key or ""
            if key and key not in self.fields:
                self.fields[key] = (
                    _clean("".join(self._value_parts)),
                    list(self._value_links),
                )
            self._value_parts = []
            self._value_links = []
            self._link_parts = None
        elif tag == "a":
            if self._link_parts is not None:
                name = _clean("".join(self._link_parts))
                if name and name not in self._value_links:
                    self._value_links.append(name)
                self._link_parts = None
            if self._in_edition:
                self._finish_edition()
        elif tag == "span" and self._in_edition_label:
            self._in_edition_label = False

    # ---------------- 内部 ----------------
    def _begin_value(self) -> None:
        self._in_value = True
        self._value_parts = []
        self._value_links = []

    def _finish_edition(self) -> None:
        self._in_edition = False
        self._in_edition_label = False
        label = _clean("".join(self._edition_label_parts))
        match = RJ_PATTERN.search(self._edition_href)
        if label and match:
            self.editions.append((label, match.group(0).upper()))


def _clean(text: str) -> str:
    return " ".join(text.split())


def extract_rj_code(folder_name: str) -> str | None:
    match = RJ_PATTERN.search(folder_name)
    return match.group(0).upper() if match else None


def should_mark_all_ages(enabled: bool, info: WorkInfo) -> bool:
    """总开关开启、且该作品被判定为全年齢时才添加标记。"""
    return enabled and info.all_ages


def _voice_actors(fields: dict[str, tuple[str, list[str]]]) -> list[str]:
    for key, (text, links) in fields.items():
        if not any(word in key for word in _VOICE_KEYS):
            continue
        candidates = links or [part for part in re.split(r"[/、・,]", text)]
        names: list[str] = []
        for candidate in candidates:
            name = candidate.strip()
            if len(name) < 2 or _JUNK_NAMES.search(name) or name in names:
                continue
            names.append(name)
        if names:
            return names
    return []


def _all_ages(fields: dict[str, tuple[str, list[str]]]) -> tuple[bool, bool]:
    """返回（是否全年齢，页面上是否存在年龄字段）。"""
    for key, (text, _links) in fields.items():
        if not any(word in key for word in _AGE_KEYS):
            continue
        return "全年齢" in text or "all ages" in text.lower(), True
    return False, False


def _edition_codes(editions: list[tuple[str, str]]) -> tuple[str, str]:
    """返回（日文编号，中文编号）；中文优先简体，没有简体再用繁体。"""
    jp_code = ""
    simplified = ""
    traditional = ""
    for label, rj_code in editions:
        if not jp_code and any(word in label for word in ("日本語", "日语", "日語")):
            jp_code = rj_code
        elif not simplified and any(word in label for word in ("簡体", "简体", "简中")):
            simplified = rj_code
        elif not traditional and any(word in label for word in ("繁体", "繁體", "繁中")):
            traditional = rj_code
    return jp_code, simplified or traditional


def _title_from_document(doc_title: str) -> str:
    title = doc_title.split(" | ")[0].strip()
    if title.endswith("]") and " [" in title:
        title = title[: title.rfind(" [")].strip()
    return title


def parse_work_info(html: str) -> WorkInfo:
    """从同一个 DLsite 页面解析标题、声优、年龄指定与语言版本。"""
    parser = _ProductPageParser()
    try:
        parser.feed(html)
        parser.close()
    except Exception as exc:  # HTMLParser 极少抛错，兜住异常避免线程崩掉
        raise AudioInfoError(f"解析 DLsite 页面失败：{exc}") from exc

    jp_code, cn_code = _edition_codes(parser.editions)
    all_ages, age_known = _all_ages(parser.fields)
    return WorkInfo(
        voice_actors=_voice_actors(parser.fields),
        all_ages=all_ages,
        title=parser.headline or _title_from_document(parser.doc_title),
        jp_code=jp_code,
        cn_code=cn_code,
        age_known=age_known,
    )


def _status_error(status: int) -> str | None:
    if status == 200:
        return None
    if status == 403:
        return "HTTP 403：站点拒绝了请求，可能需要更换代理节点"
    if status == 404:
        return "HTTP 404：作品不存在或已下架"
    if status == 407:
        return "HTTP 407：代理需要认证"
    if status == 429:
        return "HTTP 429：请求过于频繁"
    if 500 <= status < 600:
        return f"HTTP {status}：站点或代理网关异常"
    return f"HTTP {status}"


def _network_error(exc: Exception) -> str:
    try:
        import requests
    except Exception:  # pragma: no cover
        return str(exc)

    if isinstance(exc, requests.exceptions.ProxyError):
        return f"代理连接失败：{exc}"
    if isinstance(exc, requests.exceptions.SSLError):
        return f"TLS 握手失败：{exc}"
    if isinstance(exc, requests.exceptions.Timeout):
        return "请求超时"
    if isinstance(exc, requests.exceptions.ConnectionError):
        return f"网络连接失败：{exc}"
    return str(exc)


def _session(proxy: ProxyConfig | None):
    import requests

    session = requests.Session()
    session.headers.update(_HEADERS)
    session.cookies.set("adultchecked", "1", domain=".dlsite.com")
    if proxy is not None:
        session.trust_env = proxy.mode == MODE_SYSTEM
        proxies = proxy.proxied()
        if proxies is not None:
            session.proxies.update(proxies)
    return session


def _api_work(session, rj_code: str, timeout: int = 15) -> dict:
    """产品 JSON 接口；失败时返回空字典，不影响主流程。"""
    try:
        response = session.get(_API_URL.format(rj=rj_code), timeout=timeout)
        if response.status_code != 200:
            return {}
        payload = response.json()
    except Exception:
        return {}
    if isinstance(payload, list) and payload:
        first = payload[0]
        return first if isinstance(first, dict) else {}
    return {}


def codes_from_api_editions(editions) -> tuple[str, str]:
    """从 `product.json` 的 `language_editions` 取（日文编号，中文编号）。

    中文优先 CHI_HANS，没有简体再用 CHI_HANT；与参考脚本 VoiceLinks 的
    `language_editions` 用法一致。
    """
    if isinstance(editions, dict):
        editions = list(editions.values())
    if not isinstance(editions, list):
        editions = []

    jp_code = ""
    simplified = ""
    traditional = ""
    for edition in editions:
        if not isinstance(edition, dict):
            continue
        workno = str(edition.get("workno") or "")
        lang = str(edition.get("lang") or "")
        label = str(edition.get("label") or "")
        if not workno:
            continue
        if not jp_code and (lang == "JPN" or "日本語" in label):
            jp_code = workno
        elif not simplified and lang == "CHI_HANS":
            simplified = workno
        elif not traditional and lang == "CHI_HANT":
            traditional = workno
    return jp_code, simplified or traditional


def _api_general(payload: dict) -> bool:
    """接口里的年龄分类：1 / general 表示全年齢。"""
    if payload.get("age_category_string") == "general":
        return True
    return payload.get("age_category") == 1


def fetch_work_info(
    rj_code: str,
    proxy: ProxyConfig | None = None,
    timeout: int = 20,
    retries: int = 3,
) -> WorkInfo:
    """访问 DLsite 获取作品信息。

    标题与语言版本优先取 `product.json`（参考脚本 VoiceLinks 的做法），
    声优与年龄以作品页规格表为准；网络失败或重试耗尽会抛出 AudioInfoError。
    """
    rj_code = rj_code.strip().upper()
    if not RJ_PATTERN.fullmatch(rj_code):
        raise AudioInfoError(f"作品编号不合法：{rj_code or '空'}")

    last_error = "未知错误"
    session = _session(proxy)

    payload = _api_work(session, rj_code)
    api_jp, api_cn = codes_from_api_editions(payload.get("language_editions", []))

    # 与脚本「显示对应语言的翻译标题」一致：优先简中标题，其次繁中
    cn_title = ""
    if api_cn and api_cn.upper() != rj_code:
        cn_title = str(_api_work(session, api_cn).get("work_name") or "").strip()

    for attempt in range(1, retries + 1):
        try:
            found_any = False
            for section in _SECTIONS:
                url = _PAGE_URL.format(section=section, rj=rj_code)
                response = session.get(url, timeout=timeout)
                status = response.status_code
                if status == 404:
                    last_error = _status_error(status) or "HTTP 404"
                    continue
                found_any = True
                error = _status_error(status)
                if error:
                    raise AudioInfoError(error)
                if "charset" not in response.headers.get("Content-Type", "").lower():
                    response.encoding = "utf-8"
                info = parse_work_info(response.text)
                return WorkInfo(
                    voice_actors=info.voice_actors,
                    all_ages=(
                        info.all_ages if info.age_known else _api_general(payload)
                    ),
                    title=(
                        cn_title
                        or info.title
                        or str(payload.get("work_name") or "").strip()
                    ),
                    jp_code=api_jp or info.jp_code or rj_code,
                    cn_code=api_cn or info.cn_code,
                    age_known=True,
                )
            if not found_any:
                raise AudioInfoError(last_error)
        except AudioInfoError as exc:
            last_error = str(exc)
            # 认证 / 权限 / 编号不存在这类错误重试没有意义
            if any(code in last_error for code in ("407", "403", "404")):
                break
        except Exception as exc:  # 网络异常
            last_error = _network_error(exc)

        if attempt < retries:
            time.sleep(random.uniform(2.0, 4.0))

    raise AudioInfoError(f"无法获取 DLsite 页面：{last_error}")


def fetch_voice_actors(
    rj_code: str,
    proxy: ProxyConfig | None = None,
    timeout: int = 20,
    retries: int = 3,
) -> list[str]:
    """兼容旧调用：只返回声优列表。"""
    return fetch_work_info(rj_code, proxy, timeout, retries).voice_actors


def build_folder_name(
    jp_code: str,
    cn_code: str,
    voice_actors: list[str],
    all_ages: bool,
    voice_separator: str,
    all_ages_separator: str,
) -> str | None:
    """生成 `RJ日文[+中文+RJ中文][+全年龄]-声优A-声优B` 形式的文件夹名。"""
    cleaned = []
    for actor in voice_actors:
        name = sanitize_component(actor)
        if name and name not in cleaned:
            cleaned.append(name)

    if not cleaned:
        return None

    name = jp_code
    if cn_code and cn_code.upper() != jp_code.upper():
        name += f"+中文+{cn_code}"
    if all_ages:
        name += f"{all_ages_separator}全年龄"
    name += voice_separator + voice_separator.join(cleaned)
    name = sanitize_component(name)
    return name or None

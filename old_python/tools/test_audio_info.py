"""「信息补全」纯断言自测：页面解析、命名、标题文件夹整理、代理配置。

    py -3.12 tools/test_audio_info.py
    py -3.12 tools/test_audio_info.py --ui      # 追加离屏界面断言
    py -3.12 tools/test_audio_info.py --live    # 追加一次真实 DLsite 请求
"""

from __future__ import annotations

import os
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from app.core.audio_info import (  # noqa: E402
    build_folder_name,
    codes_from_api_editions,
    extract_rj_code,
    parse_work_info,
    should_mark_all_ages,
)
from app.core.naming import (  # noqa: E402
    resolve_file_target,
    split_file_suffix,
    to_valid_filename,
)
from app.core.proxy import (  # noqa: E402
    MODE_CUSTOM,
    MODE_DIRECT,
    MODE_SYSTEM,
    ProxyConfig,
)
from app.core.work_folder import organize_title_folder, resolve_target  # noqa: E402

TITLE = "【碧蓝航线ASMR】治愈指挥官小分队！弗兰德尔的虔诚一日"

PAGE = f"""
<html><head><title>{TITLE} [青春×フェティシズム] | DLsite</title></head><body>
<div class="c-workEdition">
  <a href="/home/work/=/product_id/RJ01753547.html" class="c-workEdition__item c-workEdition__item--language">
    <span class="c-workEdition__itemLabel">日本語</span></a>
  <a href="/home/work/=/product_id/RJ01755783.html" class="c-workEdition__item c-workEdition__item--language">
    <span class="c-workEdition__itemLabel">英語</span></a>
  <a href="/home/work/=/product_id/RJ01755831.html" class="c-workEdition__item c-workEdition__item--active c-workEdition__item--language">
    <span class="c-workEdition__itemLabel">簡体中文</span></a>
  <a href="/home/work/=/product_id/RJ01755863.html" class="c-workEdition__item c-workEdition__item--language">
    <span class="c-workEdition__itemLabel">繁体中文</span></a>
</div>
<div class="c-productInfo">
  <div class="c-productInfo__item"><dt class="c-productInfo__key">声優</dt>
    <dd class="c-productInfo__value"><span><a href="/fsr/">守屋亨香</a></span></dd></div>
  <div class="c-productInfo__item"><dt class="c-productInfo__key">年齢指定</dt>
    <dd class="c-productInfo__value"><span class="label_all label_M">全年齢</span></dd></div>
  <div class="c-productInfo__item"><dt class="c-productInfo__key">ジャンル</dt>
    <dd class="c-productInfo__value"><a href="/g">ASMR</a></dd></div>
</div>
<h1 id="work_name" class="headline__title"> {TITLE} </h1>
</body></html>
"""

LEGACY_PAGE = """
<table>
  <tr><th>声優</th><td><a href="/a">みる</a> / <a href="/b">あやの</a></td></tr>
  <tr><th>年齢指定</th><td>全年齢</td></tr>
</table>
"""

PLAIN_TEXT_PAGE = """
<div class="c-productInfo__item"><dt class="c-productInfo__key">聲優</dt>
  <dd class="c-productInfo__value">みる / あやの</dd></div>
"""

R18_PAGE = """
<div class="c-productInfo__item"><dt class="c-productInfo__key">年齢指定</dt>
  <dd class="c-productInfo__value"><span class="label_r18">R18</span></dd></div>
"""

TRAD_ONLY_PAGE = """
<a href="/home/work/=/product_id/RJ01753547.html" class="c-workEdition__item">
  <span class="c-workEdition__itemLabel">日本語</span></a>
<a href="/home/work/=/product_id/RJ01755863.html" class="c-workEdition__item">
  <span class="c-workEdition__itemLabel">繁体中文</span></a>
"""


def core_checks() -> int:
    checked = 0

    # ---- 真实结构（2025 版页面）----
    info = parse_work_info(PAGE)
    assert info.title == TITLE, info.title
    assert info.voice_actors == ["守屋亨香"], info.voice_actors
    assert info.all_ages is True and info.age_known is True
    assert info.jp_code == "RJ01753547", info.jp_code
    assert info.cn_code == "RJ01755831", info.cn_code  # 简体优先
    checked += 5

    # ---- 旧结构 <tr><th><td> 仍然兼容 ----
    legacy = parse_work_info(LEGACY_PAGE)
    assert legacy.voice_actors == ["みる", "あやの"], legacy.voice_actors
    assert legacy.all_ages is True
    checked += 2

    # ---- 声优不是链接时按文本切分；繁体字段名 ----
    plain = parse_work_info(PLAIN_TEXT_PAGE)
    assert plain.voice_actors == ["みる", "あやの"], plain.voice_actors
    checked += 1

    # ---- 非全年齢 ----
    r18 = parse_work_info(R18_PAGE)
    assert r18.all_ages is False and r18.age_known is True
    checked += 1

    # ---- 没有简体时退回繁体 ----
    trad = parse_work_info(TRAD_ONLY_PAGE)
    assert trad.cn_code == "RJ01755863", trad.cn_code
    assert trad.jp_code == "RJ01753547"
    checked += 2

    # ---- 缺 h1 时用 <title> 兜底 ----
    fallback = parse_work_info(f"<html><title>{TITLE} [某某] | DLsite</title></html>")
    assert fallback.title == TITLE, fallback.title
    checked += 1

    # ---- 编号提取 ----
    assert extract_rj_code("RJ01234567 催眠音声") == "RJ01234567"
    assert extract_rj_code("rj012345 旧作") == "RJ012345"
    assert extract_rj_code("VJ01000086") == "VJ01000086"
    assert extract_rj_code("没有编号") is None
    checked += 4

    # ---- 接口 language_editions（参考 VoiceLinks） ----
    editions = [
        {"workno": "RJ01753547", "lang": "JPN", "label": "日本語"},
        {"workno": "RJ01755783", "lang": "ENG", "label": "英語"},
        {"workno": "RJ01755831", "lang": "CHI_HANS", "label": "簡体中文"},
        {"workno": "RJ01755863", "lang": "CHI_HANT", "label": "繁体中文"},
    ]
    assert codes_from_api_editions(editions) == ("RJ01753547", "RJ01755831")
    assert codes_from_api_editions(editions[:2] + editions[3:]) == (
        "RJ01753547",
        "RJ01755863",
    )
    assert codes_from_api_editions([]) == ("", "")
    assert codes_from_api_editions(
        {"a": editions[0], "b": editions[2]}
    ) == ("RJ01753547", "RJ01755831")
    checked += 4

    # ---- 外层命名 ----
    assert (
        build_folder_name("RJ01753547", "", ["守屋亨香"], False, "-", "+")
        == "RJ01753547-守屋亨香"
    )
    assert (
        build_folder_name("RJ01753547", "RJ01755831", ["守屋亨香"], True, "-", "+")
        == "RJ01753547+中文+RJ01755831+全年龄-守屋亨香"
    )
    assert (
        build_folder_name("RJ01753547", "RJ01753547", ["みる", "みる"], False, "-", "+")
        == "RJ01753547-みる"
    )
    assert build_folder_name("RJ01753547", "", [], True, "-", "+") is None
    checked += 4

    # ---- 全年龄开关 ----
    assert should_mark_all_ages(True, info) is True
    assert should_mark_all_ages(False, info) is False
    checked += 2

    # ---- 有效文件名 ----
    assert to_valid_filename('a/b\\c:d*e?f"g<h>i|j') == "a／b＼c：d＊e？f＂g＜h＞i｜j"
    assert to_valid_filename("  前后空格.  ") == "前后空格"
    assert to_valid_filename("CON") == "_CON"
    assert to_valid_filename("x" * 200) == "x" * 120
    assert to_valid_filename("a\x00b\tc") == "a b c"
    assert to_valid_filename("...") == ""
    checked += 6

    # ---- 文件后缀 / 压缩分卷保留 ----
    assert split_file_suffix("RJ01753547.rar") == ("RJ01753547", ".rar")
    assert split_file_suffix("RJ01753547.PART1.RAR") == (
        "RJ01753547",
        ".PART1.RAR",
    )
    assert split_file_suffix("RJ01753547.r00") == ("RJ01753547", ".r00")
    assert split_file_suffix("RJ01753547.7z.001") == (
        "RJ01753547",
        ".7z.001",
    )
    assert split_file_suffix("RJ01753547") == ("RJ01753547", "")
    assert split_file_suffix(".hidden") == (".hidden", "")
    checked += 6

    # ---- 标题文件夹整理 ----
    checked += _folder_checks()

    # ---- 文件目标名与重名保护 ----
    checked += _file_checks()

    # ---- 代理 ----
    checked += _proxy_checks()
    return checked


def _folder_checks() -> int:
    checked = 0
    title = "作品 标题:1"

    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)

        # 只有一个子文件夹 → 改名
        case = root / "single"
        (case / "旧名字").mkdir(parents=True)
        (case / "旧名字" / "a.wav").write_bytes(b"1")
        result = organize_title_folder(case, title)
        assert result.ok and result.status == "done", result
        assert (case / "作品 标题：1" / "a.wav").is_file()
        checked += 1

        # 已经是目标名 → 保持
        result = organize_title_folder(case, title)
        assert result.status == "kept", result
        checked += 1

        # 只有大小写不同 → 改名而不是报冲突
        case = root / "case"
        (case / "abc").mkdir(parents=True)
        result = organize_title_folder(case, "ABC")
        assert result.status == "done", result
        assert [p.name for p in case.iterdir()] == ["ABC"]
        checked += 1

        # 多个文件夹 → 收进标题文件夹
        case = root / "multi"
        (case / "v1").mkdir(parents=True)
        (case / "v2").mkdir()
        (case / "v1" / "a.wav").write_bytes(b"1")
        (case / "v2" / "b.wav").write_bytes(b"2")
        result = organize_title_folder(case, title)
        assert result.status == "done", result
        target = case / "作品 标题：1"
        assert (target / "v1" / "a.wav").is_file()
        assert (target / "v2" / "b.wav").is_file()
        assert sorted(p.name for p in case.iterdir()) == [target.name]
        checked += 1

        # 混有文件 → 一起收进去
        case = root / "mixed"
        case.mkdir()
        (case / "track.wav").write_bytes(b"1")
        (case / "cover.jpg").write_bytes(b"2")
        (case / "sub").mkdir()
        result = organize_title_folder(case, title)
        assert result.status == "done", result
        target = case / "作品 标题：1"
        assert (target / "track.wav").is_file()
        assert (target / "cover.jpg").is_file()
        assert (target / "sub").is_dir()
        checked += 1

        # 多个条目里已经有一个同名文件夹 → 一并收进去，不报冲突
        case = root / "existing"
        case.mkdir()
        (case / "作品 标题：1").mkdir()
        (case / "other.wav").write_bytes(b"1")
        result = organize_title_folder(case, title)
        assert result.status == "done", result
        assert (case / "作品 标题：1" / "作品 标题：1").is_dir()
        assert (case / "作品 标题：1" / "other.wav").is_file()
        checked += 1

        # 空目录 → 建同名空文件夹
        case = root / "empty"
        case.mkdir()
        result = organize_title_folder(case, title)
        assert result.status == "done", result
        assert (case / "作品 标题：1").is_dir()
        checked += 1

        # 标题清洗后为空 → 不改动
        case = root / "invalid"
        (case / "keep").mkdir(parents=True)
        result = organize_title_folder(case, "...")
        assert result.status == "failed", result
        assert (case / "keep").is_dir()
        checked += 1

        # 目录不存在
        result = organize_title_folder(root / "missing", title)
        assert result.status == "failed", result
        checked += 1

        # 外层重名 → 追加「+已存在同名作品」，再撞加序号
        parent = root / "dup"
        parent.mkdir()
        base = "RJ01753547+中文+RJ01755831+全年龄-守屋亨香"
        target, duplicated = resolve_target(parent, base)
        assert target.name == base and duplicated is False
        (parent / base).mkdir()
        target, duplicated = resolve_target(parent, base)
        assert duplicated is True and target.name == base + "+已存在同名作品", target
        target.mkdir()
        target, duplicated = resolve_target(parent, base)
        assert target.name == base + "+已存在同名作品(1)", target
        checked += 3

    return checked


def _file_checks() -> int:
    checked = 0
    base = "RJ01753547+中文+RJ01755831+全年龄-守屋亨香"

    with tempfile.TemporaryDirectory() as tmp:
        parent = Path(tmp)
        target, duplicated = resolve_file_target(parent, base, ".rar")
        assert target.name == base + ".rar" and duplicated is False
        target.write_bytes(b"1")

        target, duplicated = resolve_file_target(parent, base, ".rar")
        assert duplicated is True
        assert target.name == base + "+已存在同名作品.rar", target.name
        target.write_bytes(b"2")

        target, duplicated = resolve_file_target(parent, base, ".rar")
        assert duplicated is True
        assert target.name == base + "+已存在同名作品(1).rar", target.name

        # 分卷后缀不同，不互相冲突
        target, duplicated = resolve_file_target(parent, base, ".part1.rar")
        assert duplicated is False and target.name == base + ".part1.rar"
        checked += 4

    return checked


def _proxy_checks() -> int:
    checked = 0

    assert ProxyConfig().validate() == "代理地址不能为空"
    assert ProxyConfig(mode=MODE_CUSTOM, host="1.2.3.4", port=0).validate()
    assert ProxyConfig(mode=MODE_CUSTOM, host="1.2.3.4", port=70000).validate()
    assert ProxyConfig(mode=MODE_CUSTOM, host="1.2.3.4", port=8899).validate() is None
    assert ProxyConfig(mode=MODE_SYSTEM).validate() is None
    assert ProxyConfig(mode=MODE_DIRECT).validate() is None
    checked += 6

    custom = ProxyConfig(mode=MODE_CUSTOM, host="192.168.5.43", port=8899)
    assert custom.proxied() == {
        "http": "http://192.168.5.43:8899",
        "https": "http://192.168.5.43:8899",
    }
    assert custom.proxy_url() == "http://192.168.5.43:8899"
    assert ProxyConfig(mode=MODE_SYSTEM).proxied() is None
    assert ProxyConfig(mode=MODE_DIRECT).proxied() == {}
    checked += 4

    auth = ProxyConfig(
        mode=MODE_CUSTOM,
        scheme="socks5",
        host="127.0.0.1",
        port=1080,
        username="u@ser",
        password="p:ss",
    )
    assert auth.proxy_url() == "socks5://u%40ser:p%3Ass@127.0.0.1:1080"
    assert "SOCKS5" in auth.describe()
    assert "直连" in ProxyConfig(mode=MODE_DIRECT).describe()
    checked += 3
    return checked


def ui_checks() -> int:
    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

    from PySide6.QtCore import QCoreApplication, QSettings
    from PySide6.QtWidgets import QApplication

    QCoreApplication.setOrganizationName("sakura_selftest")
    QCoreApplication.setApplicationName("sakura_selftest")
    settings = QSettings()
    for key in (
        "network/proxy_mode",
        "network/proxy_scheme",
        "network/proxy_host",
        "network/proxy_port",
        "network/proxy_username",
        "network/proxy_password",
    ):
        settings.remove(key)
    app = QApplication.instance() or QApplication([])

    from app.pages.info_completion import InfoCompletionPage
    from app.services import AppServices

    services = AppServices()
    page = InfoCompletionPage(services)

    assert page._table.columnCount() == 4
    headers = [
        page._table.horizontalHeaderItem(i).text() for i in range(4)
    ]
    assert headers == ["源条目", "标题", "修改后", "状态"], headers
    checked = 2

    # 默认代理来自 services（首次运行是 192.168.5.43:8899）
    proxy = page._current_proxy()
    assert proxy.mode == MODE_CUSTOM, proxy
    assert proxy.host == "192.168.5.43", proxy.host
    assert proxy.port == 8899, proxy.port
    checked += 3

    # 切到「直连」后地址类控件禁用，测试按钮仍可用
    page._proxy_mode.setCurrentIndex(page._proxy_mode.findData(MODE_DIRECT))
    app.processEvents()
    assert page._proxy_host.isEnabled() is False
    assert page._proxy_test.isEnabled() is True
    assert services.proxy_config.mode == MODE_DIRECT
    checked += 3

    page._proxy_mode.setCurrentIndex(page._proxy_mode.findData(MODE_CUSTOM))
    app.processEvents()
    assert page._proxy_host.isEnabled() is True
    checked += 1

    page.deleteLater()
    app.processEvents()
    return checked


def live_check() -> int:
    from app.core.audio_info import fetch_work_info

    proxy = ProxyConfig(mode=MODE_CUSTOM, host="192.168.5.43", port=8899)
    info = fetch_work_info("RJ01753547", proxy)  # 日文版页面
    assert info.title, "标题为空"
    assert info.voice_actors, "声优为空"
    assert info.jp_code == "RJ01753547", info.jp_code
    assert info.cn_code == "RJ01755831", info.cn_code
    # 与 VoiceLinks「显示翻译标题」一致：日文版页面也取简中标题
    assert "碧蓝航线" in info.title, info.title
    print(
        f"  线上样本：title={info.title}\n"
        f"            声优={'-'.join(info.voice_actors)} "
        f"全年龄={info.all_ages} 日文={info.jp_code} 中文={info.cn_code}"
    )
    return 5


def main() -> int:
    checked = core_checks()
    print(f"核心断言通过：{checked} 组")
    if "--ui" in sys.argv:
        checked += ui_checks()
        print(f"含界面断言共通过：{checked} 组")
    if "--live" in sys.argv:
        checked += live_check()
        print(f"含线上请求共通过：{checked} 组")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

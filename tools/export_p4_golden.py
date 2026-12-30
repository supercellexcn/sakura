"""导出 P4（DLsite 解析 / 作品文件夹 / 信息补全命名）黄金样本。

脚本顶部常量可直接改路径，也可用命令行参数覆盖：
    py -3.12 export_p4_golden.py [--output FILE]
"""

from __future__ import annotations

import argparse
import json
import shutil
import sys
import tempfile
from pathlib import Path

REFERENCE_ROOT = r"D:\python-app\old_python"
GOLDEN_DIR = Path(r"D:\python-app\tests\golden")
OUTPUT = GOLDEN_DIR / "p4_golden.json"

sys.path.insert(0, REFERENCE_ROOT)

from app.core import audio_info as ai  # noqa: E402
from app.core import naming as naming  # noqa: E402
from app.core import work_folder as wf  # noqa: E402


HTML_MODERN = """<!DOCTYPE html>
<html lang="ja"><head>
<title>作品タイトル [RJ12345678] | DLsite</title>
<meta charset="utf-8">
<script>var x = "<dt>fake</dt>";</script>
</head><body>
<h1 id="work_name" class="c-productInfo__title">  夏の  終わり &amp; はじまり  </h1>
<div class="c-productInfo__item"><dt class="c-productInfo__key">声優</dt><dd class="c-productInfo__value">
  <a href="/maniax/fsr/=/voice_actor/1">山田 花子</a>
  <a href="/maniax/fsr/=/voice_actor/2">佐藤 太郎</a>
  <a href="/maniax/fsr/=/voice_actor/2">佐藤 太郎</a>
  <a href="/maniax/fsr/=/voice_actor/3">お支払い</a>
</dd></div>
<div class="c-productInfo__item"><dt class="c-productInfo__key">年齢指定</dt><dd class="c-productInfo__value">全年齢</dd></div>
<div class="c-productInfo__item"><dt class="c-productInfo__key">作品形式</dt><dd class="c-productInfo__value">音声作品</dd></div>
<div class="c-workEdition">
  <a class="c-workEdition__item" href="/maniax/work/=/product_id/RJ12345678.html"><span class="c-workEdition__itemLabel">日本語</span></a>
  <a class="c-workEdition__item" href="/home/work/=/product_id/RJ12345679.html"><span class="c-workEdition__itemLabel">簡体中文版</span></a>
  <a class="c-workEdition__item" href="/home/work/=/product_id/RJ12345680.html"><span class="c-workEdition__itemLabel">繁體中文版</span></a>
</div>
</body></html>
"""

HTML_LEGACY = """<html><head><title>旧式ページ [RJ000123] | DLsite</title></head><body>
<h1 id="work_name">旧式 タイトル</h1>
<table>
<tr><th>CV</th><td>声優Ａ / 声優Ｂ、声優Ｃ・声優Ｄ,声優Ｅ</td></tr>
<tr><th>年齢指定</th><td>R 18</td></tr>
<tr><td>no key cell</td></tr>
</table>
<a class="c-workEdition__item" href="/maniax/work/=/product_id/re111111.html"><span class="c-workEdition__itemLabel">繁体中文版</span></a>
<a class="c-workEdition__item" href="/maniax/work/=/product_id/RE222222.html"><span class="c-workEdition__itemLabel">日語</span></a>
</body></html>
"""

HTML_TITLE_FALLBACK = """<html><head><title>タイトル無し作品 [RJ999999] | DLsite 同人</title></head><body>
<div class="c-productInfo__item"><dt class="c-productInfo__key">声优</dt><dd class="c-productInfo__value">リン</dd></div>
<div class="c-productInfo__item"><dt class="c-productInfo__key">年龄指定</dt><dd class="c-productInfo__value">All Ages</dd></div>
</body></html>
"""

HTML_NO_AGE = """<html><body>
<h1 id="work_name">無名</h1>
<div class="c-productInfo__item"><dt class="c-productInfo__key">出演</dt><dd class="c-productInfo__value">   </dd></div>
</body></html>
"""

HTML_EDITION_LABELS = """<html><body>
<h1 id="work_name">版違い</h1>
<div class="c-productInfo__item"><dt class="c-productInfo__key">声優</dt><dd class="c-productInfo__value">声優X</dd></div>
<a class="c-workEdition__item" href="/a/product_id/RJ111111.html"><span class="c-workEdition__itemLabel">简中版</span></a>
<a class="c-workEdition__item" href="/a/product_id/RJ222222.html"><span class="c-workEdition__itemLabel">繁體中文版</span></a>
<a class="c-workEdition__item" href="/a/product_id/RJ333333.html"><span class="c-workEdition__itemLabel">日本語版</span></a>
</body></html>
"""

HTML_ENTITIES = """<html><head><title>エンティティ &amp; 試験 [RJ777777] | DLsite</title></head><body>
<h1 id="work_name">A &lt;B&gt; &#x3042; &#12354; &nbsp; C</h1>
<div class="c-productInfo__item"><dt class="c-productInfo__key">キャスト</dt><dd class="c-productInfo__value">
  <a href="/v/1">名前 &amp; 堂</a>
  <a href="/v/2">A</a>
  <a href="/v/3">キャンペーン</a>
</dd></div>
<div class="c-productInfo__item"><dt class="c-productInfo__key">年齢指定</dt><dd class="c-productInfo__value"><span>全年齢</span></dd></div>
</body></html>
"""

HTML_FIXTURES = {
    "modern": HTML_MODERN,
    "legacy": HTML_LEGACY,
    "title_fallback": HTML_TITLE_FALLBACK,
    "no_age": HTML_NO_AGE,
    "edition_labels": HTML_EDITION_LABELS,
    "entities": HTML_ENTITIES,
}


def export_parse() -> dict:
    cases = []
    for name, html in HTML_FIXTURES.items():
        info = ai.parse_work_info(html)
        cases.append({
            "name": name,
            "voice_actors": info.voice_actors,
            "all_ages": info.all_ages,
            "title": info.title,
            "jp_code": info.jp_code,
            "cn_code": info.cn_code,
            "age_known": info.age_known,
        })
    return {"html": HTML_FIXTURES, "expected": cases}


def export_codes() -> dict:
    edition_inputs = [
        [],
        {"a": {"workno": "RJ000001", "lang": "JPN", "label": "日本語版"}, "b": {"workno": "RJ000002", "lang": "CHI_HANT", "label": "繁體中文版"}},
        [{"workno": "RJ000003", "lang": "CHI_HANS", "label": "简体中文版"}, {"workno": "RJ000004", "lang": "CHI_HANT", "label": "繁體中文版"}],
        [{"workno": "RJ000005", "lang": "OTHER", "label": "繁體中文版"}, {"workno": "", "lang": "JPN", "label": "日本語版"}, {"workno": "RJ000006", "lang": "X", "label": "日本語"}],
        "not-a-list",
        [None, 5, {"workno": None, "lang": "JPN", "label": "日本語版"}],
    ]
    edition_cases = [
        {"input": item, "expected": list(ai.codes_from_api_editions(item))}
        for item in edition_inputs
    ]
    extract_inputs = [
        "RJ123456", "folder_rj1234567_v2", "RE12345678", "VJ123456",
        "BJ12345", "RJ123456789", "nothing", "rJ000001_test",
    ]
    ext_cases = [[text, ai.extract_rj_code(text)] for text in extract_inputs]
    status_cases = [[s, ai._status_error(s)] for s in (200, 403, 404, 407, 429, 500, 502, 418)]
    return {
        "editions": edition_cases,
        "extract": ext_cases,
        "status": status_cases,
    }


def export_build_names() -> list:
    cases = [
        ["RJ000001", "", ["山田花子"], False, "-", "+"],
        ["RJ000001", "RJ000001", ["山田花子"], True, "-", "+"],
        ["RJ000001", "RJ000002", ["山田花子", "佐藤太郎"], True, "-", "+"],
        ["RJ000001", "RJ000002", ["A/B", "A:B", "A/B"], False, " - ", "_"],
        ["RJ000001", "", [], True, "-", "+"],
        ["RJ000001", "", ["...", "??"], False, "-", "+"],
        ["RJ000001", "", ["声優A"], False, "・", "+"],
        ["RE12345678", "RJ99999999", ["CV1", "CV2"], True, "_", "（"],
    ]
    result = []
    for jp, cn, voices, all_ages, vsep, asep in cases:
        actual = ai.build_folder_name(jp, cn, voices, all_ages, vsep, asep)
        result.append({
            "jp": jp, "cn": cn, "voices": voices, "all_ages": all_ages,
            "voice_sep": vsep, "all_ages_sep": asep, "expected": actual,
        })
    return result


def tree_snapshot(root: Path) -> list:
    entries = []
    for path in sorted(root.rglob("*")):
        rel = str(path.relative_to(root)).replace("\\", "/")
        entries.append(rel + ("/" if path.is_dir() else ""))
    return entries


def export_work_folder() -> list:
    scenarios = [
        ("single_dir_rename", {"old/": None}, "New Title"),
        ("already_titled", {"Title/": None}, "Title"),
        ("single_file_same_name", {"Title": "x"}, "Title"),
        ("gather_mixed", {"d1/": None, "a.txt": "a", "b.txt": "b"}, "My Title"),
        ("gather_empty", {}, "Empty Title"),
        ("target_exists", {"old/": None, "Title/": None}, "Title"),
        ("title_exists_as_file", {"old/": None, "Title": "f"}, "Title"),
        ("case_only_rename", {"title/": None}, "Title"),
        ("invalid_chars", {"x/": None}, "A/B:C?*D"),
        ("temp_collision", {".__sakura_tmp__/": None, "x.txt": "x"}, "Gather"),
        ("empty_title", {"x/": None}, "   "),
        ("long_title", {"x/": None}, "長" * 130),
        ("title_dots", {"x/": None}, "  .Title.  "),
    ]
    results = []
    base = Path(tempfile.mkdtemp(prefix="sakura-p4-wf-"))
    try:
        for name, entries, title in scenarios:
            work = base / name
            work.mkdir(parents=True, exist_ok=True)
            for rel, content in entries.items():
                if rel.endswith("/"):
                    (work / rel.rstrip("/")).mkdir(parents=True, exist_ok=True)
                else:
                    (work / rel).write_text(content or "", encoding="utf-8")
            result = wf.organize_title_folder(work, title)
            results.append({
                "name": name,
                "entries": entries,
                "title": title,
                "status": result.status,
                "target": result.target,
                "detail": result.detail,
                "ok": result.ok,
                "tree": tree_snapshot(work),
            })
    finally:
        shutil.rmtree(base, ignore_errors=True)

    # resolve_target 重名递增
    rt = Path(tempfile.mkdtemp(prefix="sakura-p4-rt-"))
    try:
        samples = []
        for existing in ([], ["Name"], ["Name", "Name+已存在同名作品"], ["Name", "Name+已存在同名作品", "Name+已存在同名作品(1)"]):
            for item in existing:
                p = rt / item
                if item.endswith("/"):
                    p.mkdir(parents=True, exist_ok=True)
                else:
                    p.write_text("x", encoding="utf-8")
            target, duplicated = wf.resolve_target(rt, "Name")
            samples.append({
                "existing": existing,
                "target": target.name,
                "duplicated": duplicated,
            })
            for item in existing:
                p = rt / item
                if p.is_dir():
                    shutil.rmtree(p)
                elif p.exists():
                    p.unlink()
    finally:
        shutil.rmtree(rt, ignore_errors=True)
    return {"scenarios": results, "resolve_target": samples}


def export_naming() -> dict:
    suffix_cases = []
    for name in ("RJ01234567.zip", "archive.part1.rar", "archive.part12.7z", "x.r00", "x.r001", "a.7z.001", "noext", ".hidden", "a.b.c"):
        stem, suffix = naming.split_file_suffix(name)
        suffix_cases.append([name, stem, suffix])
    valid_cases = []
    for title in ("通常のタイトル", "A/B:C?*D", "  前後 空白. ", "CON", "a" * 150, "タブ\tと改行\n"):
        valid_cases.append([title, naming.to_valid_filename(title)])
    return {"split": suffix_cases, "valid": valid_cases}


def export() -> dict:
    return {
        "generator": "tools/export_p4_golden.py",
        "parse": export_parse(),
        "codes": export_codes(),
        "build_names": export_build_names(),
        "work_folder": export_work_folder(),
        "naming": export_naming(),
        "constants": {
            "test_rj": "RJ01755831",
            "api_url": ai._API_URL,
            "page_url": ai._PAGE_URL,
            "sections": list(ai._SECTIONS),
            "headers": ai._HEADERS,
        },
    }


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", default=str(OUTPUT))
    args = parser.parse_args()
    payload = export()
    output = Path(args.output)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(payload, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"parse={len(payload['parse']['expected'])} work_folder={len(payload['work_folder']['scenarios'])} -> {output}")


if __name__ == "__main__":
    main()

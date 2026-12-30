"""导出 P2 文件类功能的 Python 期望结果（乱码恢复 / 声优归类 / 文件夹对比 / 无音效 / 批量重命名）。

用法：py -3.12 export_p2_golden.py [--output FILE]
"""

from __future__ import annotations

import argparse
import json
import os
import shutil
import sys
import tempfile
from pathlib import Path

REFERENCE_ROOT = r"D:\python-app\old_python"
OUTPUT = Path(r"D:\python-app\tests\golden\p2_golden.json")
sys.path.insert(0, REFERENCE_ROOT)

from app.core import audio_classify as ac  # noqa: E402
from app.core import batch_rename as br  # noqa: E402
from app.core import flac_convert as fc  # noqa: E402
from app.core import folder_compare as fcmp  # noqa: E402
from app.core import garbled_restore as gr  # noqa: E402
from app.core import no_sound_folders as nsf  # noqa: E402


def rel(root: Path, path: Path | str) -> str:
    return os.path.relpath(str(path), str(root))


def export_garbled(work: Path) -> dict:
    func_cases = []
    candidates = [
        "テスト", "あいうえお", "日本語", "中国語", "音声作品", "テスト.txt",
        "乱码文件", "ファイル名", "中文", "ｶﾀｶﾅ", "テスト_01", "【テスト】",
    ]
    for target in candidates:
        try:
            garbled = target.encode("shift_jis").decode("gbk")
        except (UnicodeEncodeError, UnicodeDecodeError):
            continue
        func_cases.append({"input": garbled, "expected": gr.fix_encoding(garbled)})
    for plain in ["正常文件名", "abc.txt", "中文测试", "mixed_文件"]:
        func_cases.append({"input": plain, "expected": gr.fix_encoding(plain)})

    # 文件系统场景：构造一个真正可反转的乱码文件名
    root = work / "garbled"
    root.mkdir(parents=True)
    valid_targets = [c["input"] for c in func_cases if c["expected"]]
    names_created = []
    for i, garbled in enumerate(valid_targets[:6]):
        sub = root / f"dir{i}"
        sub.mkdir()
        (sub / garbled).write_text("x", encoding="utf-8")
        names_created.append(garbled)
    expected_collect = []
    for item in gr.collect_renames(root):
        expected_collect.append({
            "rel": rel(root, item.path), "kind": item.kind, "new_name": item.new_name,
            "valid": item.valid, "reason": item.reason,
        })
    # 执行后再导出最终磁盘上的相对路径
    applied = gr.apply_renames(root)
    expected_apply = [{"rel": rel(root, item.path), "status": item.status} for item in applied]
    final_tree = sorted(rel(root, p) for p in root.rglob("*"))
    return {"func_cases": func_cases, "collect": expected_collect, "apply": expected_apply, "final_tree": final_tree}


def export_classify() -> dict:
    names = [
        "RJ123456-柚木つばめ", "RJ123456-秋野かえで-柚木つばめ", "RJ1-未知声优-別の人",
        "RJ1-秋野かえで-秋野かえで", "RJ1", "RJ1-", "RJ1- - ", "RJ1- 浅木式 ", "RJ1-声优A-声优B-声优C",
    ]
    return {"cases": [{"name": n, "expected": ac.classify_folder_name(n)} for n in names]}


def export_folder_compare(work: Path) -> dict:
    a = work / "cmp_a"
    b = work / "cmp_b"
    for d in ["common/child", "only_a/x/y", "only_a/z", "only_b", "CaseDir/inside"]:
        (a / d).mkdir(parents=True, exist_ok=True)
    for d in ["common/other", "only_b/q", "casedir/inside"]:
        (b / d).mkdir(parents=True, exist_ok=True)
    (a / "only_a" / "f.txt").write_text("a", encoding="utf-8")
    (b / "only_b" / "q" / "g.txt").write_text("b", encoding="utf-8")
    cmp = fcmp.compare_roots(str(a), str(b))
    diffs = [{"side": d.side, "relative": d.relative, "source_rel": rel(a if d.side == "a" else b, d.source),
              "target_rel": rel(b if d.side == "a" else a, d.target), "folded": d.folded} for d in cmp.differences]
    validate_cases = [
        {"a": str(a), "b": str(b), "expected": fcmp.validate_roots(str(a), str(b))},
        {"a": str(a), "b": str(a), "expected": fcmp.validate_roots(str(a), str(a))},
        {"a": str(a), "b": str(a / "only_a"), "expected": fcmp.validate_roots(str(a), str(a / "only_a"))},
        {"a": "", "b": str(b), "expected": fcmp.validate_roots("", str(b))},
    ]
    return {"differences": diffs, "validate": validate_cases, "fold_nested": fcmp.fold_nested(["x", "x/y", "x/y/z", "z", "a/b"])}


def export_no_sound(work: Path) -> dict:
    root = work / "nosound"
    dirs = [
        "RJ001/作品A/SEなし",
        "RJ001/作品A/SEなし/嵌套命中/無音效",   # 命中后应剪枝
        "RJ001/作品B/普通文件夹/NoSE",
        "RJ001/作品B/普通文件夹/sub/効果音なし",
        "RJ001/作品C/ＮｏＳＥ",                 # 全角
        "RJ002/nose_lower",                    # 英文大小写，命中 NoSE 归一化
        "RJ002/作品D/其他",
        "RJ003/無音效",
    ]
    for d in dirs:
        (root / d).mkdir(parents=True, exist_ok=True)
    keywords = list(nsf.DEFAULT_KEYWORDS)
    matches = nsf.find_matching_folders(str(root), keywords)
    m_out = [{"rel": rel(root, m.path), "keyword": m.keyword, "context_rel": rel(root, m.context_root)} for m in matches]
    tree = nsf.build_context_tree(str(root / "RJ001"), str(root / "RJ001/作品A/SEなし"), max_nodes=2000)
    def tree_out(node):
        return {"name": node.name, "role": node.role, "is_dir": node.is_dir, "truncated": node.truncated,
                "path_rel": rel(root / "RJ001", node.path) if node.path else "",
                "children": [tree_out(c) for c in node.children]}
    norm_cases = [{"input": t, "expected": nsf.normalize_keyword(t)} for t in ["NoSE", "nose", "ＮｏＳＥ", "SeＮａし", "Straße"]]
    return {"matches": m_out, "tree": tree_out(tree), "normalize": norm_cases, "parse": nsf.parse_keywords(" A \n\nB\nA\nC "), "default_keywords": keywords}


def export_batch(work: Path) -> dict:
    fixed_ts = 1_700_000_000
    plans = []

    def make_tree(name, files, dirs=()):
        root = work / "batch" / name
        for d in dirs:
            (root / d).mkdir(parents=True, exist_ok=True)
        for f in files:
            p = root / f
            p.parent.mkdir(parents=True, exist_ok=True)
            p.write_text(f, encoding="utf-8")
            os.utime(p, (fixed_ts, fixed_ts))
        for d in sorted(root.rglob("*"), reverse=True):
            if d.is_dir():
                os.utime(d, (fixed_ts, fixed_ts))
        return root

    def add(name, root, rules, options=None):
        options = options or br.RenameOptions()
        items = br.build_plan(root, rules, options)
        plans.append({
            "name": name,
            "options": {k: getattr(options, k) for k in options.__dataclass_fields__},
            "rules": json.loads(br.rules_to_json(rules)),
            "items": [
                {"source_rel": rel(root, it.source), "original": it.original_name, "target": it.target_name,
                 "status": it.status, "reason": it.reason, "selected": it.selected, "index": it.index,
                 "group_index": it.group_index, "is_dir": it.is_dir}
                for it in items
            ],
        })

    root = make_tree("basic", ["a.txt", "b.TXT", "中文 文件-01.jpg", "中文 文件-02.jpg", "sub/c.txt", "sub/d.txt"], dirs=("empty_dir",))
    presets = br.BUILTIN_PRESETS
    add("preset_unify_number", root, presets["统一编号 + 保留原名"])
    add("preset_clear_number", root, presets["清空重编号"])
    add("preset_audio_norm", root, presets["音声规范化"], br.RenameOptions(recursive=True, include_dirs=True))
    add("preset_ext_lower", root, presets["扩展名小写"])
    regex_root = make_tree("regex", ["12-34.txt", "a-b.txt", "123-456-789.log", "中文 文件-01.jpg"])
    add("replace_regex_groups", regex_root, [br._rule("replace", find=r"(\d+)-(\d+)", replace=r"\2_\1", regex=True, scope="stem")])
    add("replace_regex_all", regex_root, [br._rule("replace", find=r"(\d{3})", replace=r"[\1]", regex=True, scope="stem", all_matches=False)])
    add("replace_literal_case", root, [br._rule("replace", find="txt", replace="md", scope="full")])
    add("insert_positions", root, [br._rule("insert", text="{num:2}", position="tail", connector="-"), br._rule("delete", mode="first", count=1)])
    add("delete_modes", root, [br._rule("delete", mode="range", start=1, length=2), br._rule("delete", mode="chars", pattern="aeiou")])
    add("clean_fullwidth", root, [br._rule("clean", fullwidth=True, trim=False, collapse=False, illegal=False, strip_chars=" ")], br.RenameOptions(recursive=True))
    add("number_group_reset", root, [br._rule("number", position="tail", connector="_", width=0, group=True, start=1, step=2)], br.RenameOptions(recursive=True, group_numbering=True, sort_by="natural"))
    add("template_rich", root, [br._rule("template", template="{folder:1}-{parent}-{index:2}-{letter}-{roman}-{size}-{mtime:%Y}-{name}{ext}")], br.RenameOptions(recursive=True))
    add("case_modes", root, [br._rule("case", mode="title")], br.RenameOptions(recursive=True))
    add("hash_name", root, [br._rule("hash", algo="md5", length=8, source="name", keep_name=True)])
    add("extension_set", root, [br._rule("extension", mode="set", value="flac")])
    add("conflict_skip", root, [br._rule("replace", find="a", replace="b")])
    add("conflict_suffix", root, [br._rule("replace", find="a", replace="b")], br.RenameOptions(conflict_policy="suffix"))
    add("conflict_overwrite", root, [br._rule("replace", find="a", replace="b")], br.RenameOptions(conflict_policy="overwrite"))

    root2 = make_tree("listing", ["01.txt", "02.txt", "03.txt", "04.txt"])
    list_file = work / "batch" / "names.csv"
    list_file.write_text("名称,备注\n甲,a\n乙,b\n丙,c\n", encoding="utf-8")
    opts = br.RenameOptions(list_file=str(list_file), list_delimiter="csv", list_header=True)
    add("list_mapping", root2, [br._rule("list", column=1, fallback="skip")], opts)
    opts_keep = br.RenameOptions(list_file=str(list_file), list_delimiter="csv", list_header=True)
    add("list_mapping_keep", root2, [br._rule("list", column=1, fallback="keep")], opts_keep)

    root3 = make_tree("sorting", ["file10.txt", "file2.txt", "File1.TXT", "b.jpg", "a.png"])
    for name, sort_by, desc in [("sort_name", "name", False), ("sort_natural", "natural", False), ("sort_ext", "ext", False), ("sort_size_desc", "size", True)]:
        add(name, root3, [br._rule("number", position="head", connector="_")], br.RenameOptions(sort_by=sort_by, descending=desc))
    return {"plans": plans}


def export_flac() -> dict:
    return {
        "format_size": [{"value": v, "expected": fc.format_size(v)} for v in [0, 1, 1023, 1024, 1536, 1048576, 5_000_000_000]],
        "wav_parse": True,
    }


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", default=str(OUTPUT))
    args = parser.parse_args()
    work = Path(tempfile.mkdtemp(prefix="sakura-p2-"))
    try:
        payload = {
            "garbled": export_garbled(work),
            "classify": export_classify(),
            "folder_compare": export_folder_compare(work),
            "no_sound": export_no_sound(work),
            "batch": export_batch(work),
            "flac": export_flac(),
        }
    finally:
        shutil.rmtree(work, ignore_errors=True)
    out = Path(args.output)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(payload, ensure_ascii=False, indent=1), encoding="utf-8")
    print("p2 golden ->", out, "| garbled cases:", len(payload["garbled"]["func_cases"]),
          "| batch plans:", len(payload["batch"]["plans"]),
          "| nosound matches:", len(payload["no_sound"]["matches"]))


if __name__ == "__main__":
    main()

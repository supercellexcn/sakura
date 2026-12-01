"""音声：按声优优先级把作品文件夹归类到目标目录。

规则与 ``01-onseiSeiri.py`` 保持一致：

- 文件夹名按「-」切分，第一段是 RJ 编号等作品信息，其余段是声优；
- 多个声优按 ``CV_PRIORITY`` 排序，取优先级最高的一位作为分类文件夹；
- 作品有多个声优时，分类文件夹名追加「+合作」；
- 名称里没有声优（没有分隔符或分隔符后为空）时归入「未知」；
- 目标文件夹重名时依次追加「+同名」「+同名(1)」……
"""

from __future__ import annotations

from pathlib import Path

# 声优优先级（固定，界面不可修改）
CV_PRIORITY: tuple[str, ...] = (
    "柚木つばめ",
    "秋野かえで",
    "逢坂成美",
    "浅木式",
    "みもりあいの",
    "大山チロル",
    "小花衣こっこ",
    "分倍河原シホ",
    "高梨はなみ",
    "涼花みなせ",
    "御崎ひより",
    "兎月りりむ",
    "御子柴泉",
    "涼貴涼",
    "餅梨あむ",
    "陽向葵ゅか",
    "浪実みお",
    "天知遥",
    "御苑生メイ",
    "山田じぇみ子",
    "乙倉ゅい",
    "丹下桜",
)

VOICE_SEPARATOR = "-"
UNKNOWN_FOLDER = "未知"
COOPERATION_SUFFIX = "+合作"
DUPLICATE_SUFFIX = "+同名"


def priority_rank(voice_actor: str) -> int:
    """声优在优先级表中的位置；不在表中时排在最后。"""
    try:
        return CV_PRIORITY.index(voice_actor)
    except ValueError:
        return len(CV_PRIORITY)


def classify_folder_name(folder_name: str) -> str:
    """根据作品文件夹名得到分类用的声优文件夹名。"""
    parts = [part.strip() for part in folder_name.split(VOICE_SEPARATOR)]
    if len(parts) < 2:
        return UNKNOWN_FOLDER

    voice_actors = [part for part in parts[1:] if part]
    if not voice_actors:
        return UNKNOWN_FOLDER

    # 稳定排序：优先级相同的声优保持名称中出现的先后顺序。
    sorted_actors = sorted(voice_actors, key=priority_rank)
    folder = sorted_actors[0]
    if len(sorted_actors) > 1:
        folder += COOPERATION_SUFFIX
    return folder


def unique_target_path(parent: Path, name: str) -> Path:
    """在 ``parent`` 下为 ``name`` 找一个不冲突的路径。"""
    candidate = parent / name
    if not candidate.exists():
        return candidate

    candidate = parent / f"{name}{DUPLICATE_SUFFIX}"
    index = 1
    while candidate.exists():
        candidate = parent / f"{name}{DUPLICATE_SUFFIX}({index})"
        index += 1
    return candidate

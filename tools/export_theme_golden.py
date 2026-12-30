"""导出旧版主题派生结果，用于核对 C# ThemeCatalog 的逐字段一致性。

脚本内可直接改路径常量，也可用命令行参数覆盖输出路径。
"""

from __future__ import annotations

import argparse
import dataclasses
import json
import sys
from pathlib import Path

REFERENCE_ROOT = r"D:\python-app\old_python"
OUTPUT = Path(r"D:\python-app\tests\golden\theme_golden.json")

ACCENTS = ["", "#B8326A", "#4F6FE0", "#7A8C3D", "#F0F0F0"]
THEME_KEYS = ["night", "day", "sakura"]


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", default=str(OUTPUT))
    args = parser.parse_args()

    sys.path.insert(0, REFERENCE_ROOT)
    from app.tokens import SCALE, derive_theme

    payload = {
        "scale": dataclasses.asdict(SCALE),
        "themes": [
            {
                "key": key,
                "accent": accent,
                "palette": dataclasses.asdict(derive_theme(key, accent or None)),
            }
            for key in THEME_KEYS
            for accent in ACCENTS
        ],
    }
    output = Path(args.output)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(payload, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"themes: {len(payload['themes'])} -> {output}")


if __name__ == "__main__":
    main()

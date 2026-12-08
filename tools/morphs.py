"""Build tools/data/morphs.json from probed TLPolymorph, TLPolymorphGroup, and TLPolymorphStat tables."""
from __future__ import annotations

import argparse
import hashlib
from pathlib import Path
from typing import Any

from table_utils import iter_fmodel_rows, resolve_repo_root, resolve_table_dirs, write_json_table

STARTER_MORPHS = [
    (2, "Morph_Starter_Swim", "Starter Swim Morph", "Swim", 650.0),
    (1000002, "Morph_Starter_Dash", "Starter Dash Morph", "Dash", 900.0),
    (1000202, "Morph_Starter_Glide", "Starter Glide Morph", "Glide", 850.0),
    (1000402, "Morph_Starter_Shapeshift", "Starter Shapeshift Morph", "Shapeshift", 650.0),
]


def key_to_morph_id(key: str, props: dict[str, Any]) -> int:
    for field in ("UID", "uid", "PolymorphId", "polymorph_id", "Id"):
        val = props.get(field)
        if isinstance(val, int) and val > 0:
            return val
    if key.isdigit():
        return int(key)
    try:
        return (int(key, 16) & 0x7FFFFFFF) or 1
    except ValueError:
        return (int.from_bytes(hashlib.sha256(key.encode("utf-8")).digest()[:4], "little") & 0x7FFFFFFF) or 1


def build_morphs(repo_root: Path) -> int:
    out_dir = repo_root / "tools" / "data"
    morphs_by_id: dict[int, dict[str, Any]] = {}

    for tdir in resolve_table_dirs(repo_root):
        for fname in ("TLPolymorph.json", "TLPolymorphGroup.json", "TLPolymorphStat.json"):
            path = tdir / fname
            if not path.exists():
                continue
            for row_key, props in iter_fmodel_rows(path):
                mid = key_to_morph_id(row_key, props)
                if mid <= 0 or mid in morphs_by_id:
                    continue
                move_speed = props.get("move_speed") or props.get("speed") or 650.0
                morphs_by_id[mid] = {
                    "morph_id": mid,
                    "name_key": row_key,
                    "display_name": row_key,
                    "morph_type": str(props.get("polymorph_type") or props.get("category") or path.stem),
                    "move_speed": float(move_speed) if isinstance(move_speed, (int, float)) else 650.0,
                }

    for mid, name_key, display, mtype, speed in STARTER_MORPHS:
        morphs_by_id[mid] = {
            "morph_id": mid,
            "name_key": name_key,
            "display_name": display,
            "morph_type": mtype,
            "move_speed": speed,
        }

    return write_json_table(out_dir / "morphs.json", "morphs", list(morphs_by_id.values()), sort_key="morph_id")


def main() -> None:
    parser = argparse.ArgumentParser(description="Build tools/data/morphs.json")
    parser.add_argument("--repo-root", type=Path, default=resolve_repo_root())
    args = parser.parse_args()
    count = build_morphs(args.repo_root)
    print(f"[morphs.py] morphs.json={count}")


if __name__ == "__main__":
    main()

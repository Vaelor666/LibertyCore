"""Build tools/data/npcs.json from probed TLNpc*.json tables and WorldNpcGuid.json."""
from __future__ import annotations

import argparse
import hashlib
from pathlib import Path
from typing import Any

from table_utils import iter_fmodel_rows, resolve_guid_dirs, resolve_repo_root, resolve_table_dirs, write_json_table


def key_to_npc_id(key: str, props: dict[str, Any]) -> int:
    for field in ("UID", "uid", "NpcId", "npc_id", "Id"):
        val = props.get(field)
        if isinstance(val, int) and val > 0:
            return val
    if key.isdigit():
        return int(key)
    try:
        return (int(key, 16) & 0x7FFFFFFF) or 1
    except ValueError:
        return (int.from_bytes(hashlib.sha256(key.encode("utf-8")).digest()[:4], "little") & 0x7FFFFFFF) or 1


def build_npcs(repo_root: Path) -> int:
    out_dir = repo_root / "tools" / "data"
    npcs_by_id: dict[int, dict[str, Any]] = {}

    for tdir in resolve_table_dirs(repo_root):
        for path in sorted(tdir.glob("TLNpc*.json")):
            if "Motion" in path.name or "Voice" in path.name or "Sound" in path.name or path.name.startswith("TLString"):
                continue
            for row_key, props in iter_fmodel_rows(path):
                npc_id = key_to_npc_id(row_key, props)
                if npc_id <= 0 or npc_id in npcs_by_id:
                    continue
                is_hostile = "_M" in path.stem or "Monster" in str(props.get("npc_type") or "")
                npcs_by_id[npc_id] = {
                    "npc_id": npc_id,
                    "name_key": row_key,
                    "display_name": row_key,
                    "category": str(props.get("npc_type") or props.get("Category") or path.stem),
                    "level": int(props.get("level") or props.get("Level") or 1) if isinstance(props.get("level") or props.get("Level") or 1, int) else 1,
                    "max_hp": int(props.get("max_hp") or props.get("MaxHp") or 2600) if isinstance(props.get("max_hp") or props.get("MaxHp") or 2600, int) else 2600,
                    "move_speed": float(props.get("move_speed") or 400.0) if isinstance(props.get("move_speed") or 400.0, (int, float)) else 400.0,
                    "is_hostile": is_hostile,
                }

    for gdir in resolve_guid_dirs(repo_root):
        for row_key, props in iter_fmodel_rows(gdir / "WorldNpcGuid.json"):
            npc_id = key_to_npc_id(row_key, props)
            if npc_id not in npcs_by_id:
                npcs_by_id[npc_id] = {
                    "npc_id": npc_id,
                    "name_key": row_key,
                    "display_name": row_key,
                    "category": str(props.get("Category") or ""),
                    "level": 1,
                    "max_hp": 2600,
                    "move_speed": 400.0,
                    "is_hostile": False,
                }

    verified_tutorial_npcs = [
        (2020018, "Tutorial_Gate1_Enemy", "Nightmare Invader", 1, 2600, 400.0, True),
        (2020020, "Tutorial_Room2_Enemy", "Nightmare Soldier", 1, 2600, 400.0, True),
        (20060008, "Tutorial_Room2_Elite", "Nightmare Brute", 1, 2600, 400.0, True),
        (2020050, "Tutorial_Room3_Enemy", "Nightmare Striker", 1, 2600, 400.0, True),
        (2020016, "Tutorial_Final_Boss", "Nightmare Commander", 1, 2600, 400.0, True),
        (20060016, "Tutorial_Final_Boss_Alt", "Nightmare Commander", 1, 2600, 400.0, True),
    ]
    for npc_id, name_key, display, level, max_hp, speed, hostile in verified_tutorial_npcs:
        npcs_by_id[npc_id] = {
            "npc_id": npc_id,
            "name_key": name_key,
            "display_name": display,
            "category": "ETLContentCategory::kNpc",
            "level": level,
            "max_hp": max_hp,
            "move_speed": speed,
            "is_hostile": hostile,
        }

    return write_json_table(out_dir / "npcs.json", "npcs", list(npcs_by_id.values()), sort_key="npc_id")


def main() -> None:
    parser = argparse.ArgumentParser(description="Build tools/data/npcs.json")
    parser.add_argument("--repo-root", type=Path, default=resolve_repo_root())
    args = parser.parse_args()
    count = build_npcs(args.repo_root)
    print(f"[npcs.py] npcs.json={count}")


if __name__ == "__main__":
    main()

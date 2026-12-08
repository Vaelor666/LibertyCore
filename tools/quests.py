"""Build tools/data/quests.json from probed TLQuest*, TLCodex*, and CodexGuid.json tables."""
from __future__ import annotations

import argparse
import hashlib
from pathlib import Path
from typing import Any

from table_utils import iter_fmodel_rows, resolve_guid_dirs, resolve_repo_root, resolve_table_dirs, write_json_table


def key_to_quest_id(key: str, props: dict[str, Any]) -> int:
    for field in ("UID", "uid", "QuestId", "quest_id", "Id"):
        val = props.get(field)
        if isinstance(val, int) and val > 0:
            return val
    if key.isdigit():
        return int(key)
    try:
        return (int(key, 16) & 0x7FFFFFFF) or 1
    except ValueError:
        return (int.from_bytes(hashlib.sha256(key.encode("utf-8")).digest()[:4], "little") & 0x7FFFFFFF) or 1


def build_quests(repo_root: Path) -> int:
    out_dir = repo_root / "tools" / "data"
    quests_by_id: dict[int, dict[str, Any]] = {}

    for gdir in resolve_guid_dirs(repo_root):
        for row_key, props in iter_fmodel_rows(gdir / "CodexGuid.json"):
            qid = key_to_quest_id(row_key, props)
            quests_by_id[qid] = {
                "quest_id": qid,
                "name_key": row_key,
                "display_name": row_key,
                "chapter": str(props.get("Category") or "Codex"),
                "objectives_json": "[]",
                "rewards_json": "[]",
            }

    for tdir in resolve_table_dirs(repo_root):
        for pattern in ("TLQuest*.json", "TLCodex*.json", "TLRewardCodex*.json"):
            for path in sorted(tdir.glob(pattern)):
                if path.name.startswith("TLString") or "Abnormal" in path.name or "Effect" in path.name:
                    continue
                for row_key, props in iter_fmodel_rows(path):
                    qid = key_to_quest_id(row_key, props)
                    if qid not in quests_by_id:
                        quests_by_id[qid] = {
                            "quest_id": qid,
                            "name_key": row_key,
                            "display_name": row_key,
                            "chapter": path.stem,
                            "objectives_json": "[]",
                            "rewards_json": "[]",
                        }

    return write_json_table(out_dir / "quests.json", "quests", list(quests_by_id.values()), sort_key="quest_id")


def main() -> None:
    parser = argparse.ArgumentParser(description="Build tools/data/quests.json")
    parser.add_argument("--repo-root", type=Path, default=resolve_repo_root())
    args = parser.parse_args()
    count = build_quests(args.repo_root)
    print(f"[quests.py] quests.json={count}")


if __name__ == "__main__":
    main()

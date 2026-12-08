"""Build tools/data/loot.json from probed TLItemLotteryUnit, TLItemLottery*Group, TLDropPointReward, and TLRewardNpcFoItem."""
from __future__ import annotations

import argparse
import hashlib
from pathlib import Path
from typing import Any

from table_utils import iter_fmodel_rows, resolve_repo_root, resolve_table_dirs, write_json_table


def key_to_loot_id(key: str, props: dict[str, Any]) -> int:
    for field in ("UID", "uid", "LootId", "loot_id", "Id"):
        val = props.get(field)
        if isinstance(val, int) and val > 0:
            return val
    if key.isdigit():
        return int(key)
    try:
        return (int(key, 16) & 0x7FFFFFFF) or 1
    except ValueError:
        return (int.from_bytes(hashlib.sha256(key.encode("utf-8")).digest()[:4], "little") & 0x7FFFFFFF) or 1


def build_loot(repo_root: Path) -> int:
    out_dir = repo_root / "tools" / "data"
    loot_by_id: dict[int, dict[str, Any]] = {}

    loot_files = (
        "TLItemLotteryUnit.json",
        "TLItemLotteryPrivateGroup.json",
        "TLItemLotteryPublicGroup.json",
        "TLDropPointReward.json",
        "TLRewardNpcFoItem.json",
    )

    for tdir in resolve_table_dirs(repo_root):
        for fname in loot_files:
            path = tdir / fname
            if not path.exists():
                continue
            for row_key, props in iter_fmodel_rows(path):
                lid = key_to_loot_id(f"{path.stem}:{row_key}", props)
                if lid <= 0 or lid in loot_by_id:
                    continue
                min_qty = props.get("min_count") or props.get("min_amount") or 1
                max_qty = props.get("max_count") or props.get("max_amount") or min_qty
                rate = props.get("probability") or props.get("rate") or props.get("weight") or 1.0
                loot_by_id[lid] = {
                    "loot_id": lid,
                    "name_key": row_key,
                    "source_table": path.stem,
                    "item_key": str(props.get("item") or props.get("item_id") or props.get("reward_item") or ""),
                    "min_quantity": int(min_qty) if isinstance(min_qty, int) else 1,
                    "max_quantity": int(max_qty) if isinstance(max_qty, int) else 1,
                    "drop_rate": float(rate) if isinstance(rate, (int, float)) else 1.0,
                }

    return write_json_table(out_dir / "loot.json", "loot", list(loot_by_id.values()), sort_key="loot_id")


def main() -> None:
    parser = argparse.ArgumentParser(description="Build tools/data/loot.json")
    parser.add_argument("--repo-root", type=Path, default=resolve_repo_root())
    args = parser.parse_args()
    count = build_loot(args.repo_root)
    print(f"[loot.py] loot.json={count}")


if __name__ == "__main__":
    main()

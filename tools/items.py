"""Build tools/data/items.json from probed TLItemEquip, TLItemUsable, TLItemLooks, and verified starter gear."""
from __future__ import annotations

import argparse
import hashlib
from pathlib import Path
from typing import Any

from table_utils import iter_fmodel_rows, resolve_repo_root, resolve_table_dirs, write_json_table

STARTER_ITEMS = [
    (20084002, "Item_Starter_Greatsword", "Starter Greatsword", "Weapon", 7, 0, "Greatsword", 1),
    (20024002, "Item_Starter_Longbow", "Starter Longbow", "Weapon", 8, 2, "Longbow", 1),
    (21244002, "Item_Starter_Chest", "Starter Chestplate", "Armor", 11, 4, "", 1),
    (21484002, "Item_Starter_Gloves", "Starter Gauntlets", "Armor", 12, 6, "", 1),
    (21264002, "Item_Starter_Legs", "Starter Greaves", "Armor", 13, 8, "", 1),
    (21304002, "Item_Starter_Boots", "Starter Boots", "Armor", 14, 10, "", 1),
    (30200004, "Item_Recovery_Crystal", "Recovery Crystal", "Consumable", None, None, "", 1),
]


def key_to_item_id(key: str, props: dict[str, Any]) -> int:
    for field in ("UID", "uid", "ItemId", "item_id", "Id", "TemplateId"):
        val = props.get(field)
        if isinstance(val, int) and val > 0:
            return val
    if key.isdigit():
        return int(key)
    try:
        return (int(key, 16) & 0x7FFFFFFF) or 1
    except ValueError:
        return (int.from_bytes(hashlib.sha256(key.encode("utf-8")).digest()[:4], "little") & 0x7FFFFFFF) or 1


def build_items(repo_root: Path) -> int:
    out_dir = repo_root / "tools" / "data"
    items_by_id: dict[int, dict[str, Any]] = {}

    priority_files = ("TLItemEquip.json", "TLItemUsable.json", "TLItemLooks.json", "TLItemLooks_Live.json", "TLVirtualItem.json")
    for tdir in resolve_table_dirs(repo_root):
        seen_names: set[str] = set()
        ordered_paths: list[Path] = []
        for fname in priority_files:
            p = tdir / fname
            if p.exists():
                ordered_paths.append(p)
                seen_names.add(fname)
        for p in sorted(tdir.glob("TLItem*.json")):
            if p.name not in seen_names and not p.name.startswith("TLString") and "Lottery" not in p.name and "MainStat" not in p.name and "RandomStat" not in p.name:
                ordered_paths.append(p)

        for path in ordered_paths:
            default_cat = "Equipment" if "Equip" in path.name else ("Consumable" if "Usable" in path.name else "Misc")
            for row_key, props in iter_fmodel_rows(path):
                item_id = key_to_item_id(row_key, props)
                if item_id <= 0 or item_id in items_by_id:
                    continue
                items_by_id[item_id] = {
                    "item_id": item_id,
                    "name_key": row_key,
                    "display_name": str(props.get("DisplayName") or row_key),
                    "category": str(props.get("item_category") or props.get("Category") or props.get("equip_category") or default_cat),
                    "equip_slot": props.get("EquipSlot") if isinstance(props.get("EquipSlot"), int) else None,
                    "item_slot_index": props.get("ItemSlotIndex") if isinstance(props.get("ItemSlotIndex"), int) else None,
                    "weapon_type": str(props.get("weapon_type") or props.get("WeaponType") or ""),
                    "grade": int(props.get("grade") or props.get("Grade") or props.get("Rarity") or 0) if isinstance(props.get("grade") or props.get("Grade") or props.get("Rarity") or 0, int) else 0,
                }

    for item_id, name_key, display, cat, slot, slot_idx, wtype, grade in STARTER_ITEMS:
        items_by_id[item_id] = {
            "item_id": item_id,
            "name_key": name_key,
            "display_name": display,
            "category": cat,
            "equip_slot": slot,
            "item_slot_index": slot_idx,
            "weapon_type": wtype,
            "grade": grade,
        }

    return write_json_table(out_dir / "items.json", "items", list(items_by_id.values()), sort_key="item_id")


def main() -> None:
    parser = argparse.ArgumentParser(description="Build tools/data/items.json")
    parser.add_argument("--repo-root", type=Path, default=resolve_repo_root())
    args = parser.parse_args()
    count = build_items(args.repo_root)
    print(f"[items.py] items.json={count}")


if __name__ == "__main__":
    main()

"""Build tools/data/shops.json from probed TLShop*, TLCookingShopInfo, TLCraftingShopInfo, and TLProcessingShopInfo tables."""
from __future__ import annotations

import argparse
import hashlib
from pathlib import Path
from typing import Any

from table_utils import iter_fmodel_rows, resolve_repo_root, resolve_table_dirs, write_json_table


def key_to_shop_id(key: str, props: dict[str, Any]) -> int:
    for field in ("UID", "uid", "ShopId", "shop_id", "Id"):
        val = props.get(field)
        if isinstance(val, int) and val > 0:
            return val
    if key.isdigit():
        return int(key)
    try:
        return (int(key, 16) & 0x7FFFFFFF) or 1
    except ValueError:
        return (int.from_bytes(hashlib.sha256(key.encode("utf-8")).digest()[:4], "little") & 0x7FFFFFFF) or 1


def build_shops(repo_root: Path) -> int:
    out_dir = repo_root / "tools" / "data"
    shops_by_id: dict[int, dict[str, Any]] = {}

    shop_files = (
        "TLShop.json",
        "TLShopCatalogFixed.json",
        "TLShopCatalogBm.json",
        "TLCookingShopInfo.json",
        "TLCraftingShopInfo.json",
        "TLProcessingShopInfo.json",
        "TLFurnishingShopInfo.json",
    )

    for tdir in resolve_table_dirs(repo_root):
        for fname in shop_files:
            path = tdir / fname
            if not path.exists():
                continue
            for row_key, props in iter_fmodel_rows(path):
                sid = key_to_shop_id(f"{path.stem}:{row_key}", props)
                if sid <= 0 or sid in shops_by_id:
                    continue
                shops_by_id[sid] = {
                    "shop_id": sid,
                    "name_key": row_key,
                    "source_table": path.stem,
                    "shop_type": str(props.get("shop_type") or props.get("ShopType") or path.stem),
                    "currency_item": str(props.get("currency_type") or props.get("cost_item") or props.get("item") or ""),
                    "price": int(props.get("price") or props.get("cost") or 0) if isinstance(props.get("price") or props.get("cost") or 0, int) else 0,
                }

    return write_json_table(out_dir / "shops.json", "shops", list(shops_by_id.values()), sort_key="shop_id")


def main() -> None:
    parser = argparse.ArgumentParser(description="Build tools/data/shops.json")
    parser.add_argument("--repo-root", type=Path, default=resolve_repo_root())
    args = parser.parse_args()
    count = build_shops(args.repo_root)
    print(f"[shops.py] shops.json={count}")


if __name__ == "__main__":
    main()

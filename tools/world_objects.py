"""Build tools/data/world_objects.json from MapGuid.json and world object tables."""
from __future__ import annotations

import argparse
import hashlib
from pathlib import Path
from typing import Any

from table_utils import iter_fmodel_rows, resolve_repo_root, write_json_table


def hex_to_int(key: str) -> int:
    try:
        return (int(key, 16) & 0x7FFFFFFF) or 1
    except ValueError:
        return (int.from_bytes(hashlib.sha256(key.encode("utf-8")).digest()[:4], "little") & 0x7FFFFFFF) or 1


def build_world_objects(repo_root: Path) -> int:
    guid_path = (
        repo_root / "data" / "client_dump" / "Exports" / "TL" / "Content" / "Game" / "Client" / "GuidTable" / "MapGuid.json"
    )
    out_dir = repo_root / "tools" / "data"

    objects_by_id: dict[int, dict[str, Any]] = {}
    for row_key, props in iter_fmodel_rows(guid_path):
        oid = hex_to_int(row_key)
        objects_by_id[oid] = {
            "object_id": oid,
            "guid_hex": row_key,
            "category": str(props.get("Category") or ""),
            "source_table": "MapGuid",
        }

    return write_json_table(out_dir / "world_objects.json", "world_objects", list(objects_by_id.values()), sort_key="object_id")


def main() -> None:
    parser = argparse.ArgumentParser(description="Build tools/data/world_objects.json")
    parser.add_argument("--repo-root", type=Path, default=resolve_repo_root())
    args = parser.parse_args()
    count = build_world_objects(args.repo_root)
    print(f"[world_objects.py] world_objects.json={count}")


if __name__ == "__main__":
    main()

"""Build tools/data/zones.json from probed TLTerritoryZone, TLTeleportList, and verified safe points."""
from __future__ import annotations

import argparse
import hashlib
from pathlib import Path
from typing import Any

from table_utils import iter_fmodel_rows, resolve_repo_root, resolve_table_dirs, write_json_table

VERIFIED_ZONES = [
    {
        "zone_id": 20202,
        "name_key": "Zone_Tutorial_Island",
        "display_name": "Tutorial Island",
        "zone_type": "Tutorial",
        "pos_x": -856133.625,
        "pos_y": 630478.1875,
        "pos_z": -51117.0117,
        "yaw": 37864,
        "is_safe_point": True,
    },
    {
        "zone_id": 20212,
        "name_key": "Zone_OpenWorld_WhispIsland",
        "display_name": "Open World Safe Place",
        "zone_type": "OpenWorld",
        "pos_x": -881360.25,
        "pos_y": 617221.8125,
        "pos_z": -43119.6172,
        "yaw": 104068,
        "is_safe_point": True,
    },
]


def key_to_zone_id(key: str, props: dict[str, Any]) -> int:
    for field in ("UID", "uid", "ZoneId", "zone_id", "TerritoryId", "Id"):
        val = props.get(field)
        if isinstance(val, int) and val > 0:
            return val
    if key.isdigit():
        return int(key)
    try:
        return (int(key, 16) & 0x7FFFFFFF) or 1
    except ValueError:
        return (int.from_bytes(hashlib.sha256(key.encode("utf-8")).digest()[:4], "little") & 0x7FFFFFFF) or 1


def build_zones(repo_root: Path) -> int:
    out_dir = repo_root / "tools" / "data"
    zones_by_id: dict[int, dict[str, Any]] = {}

    for tdir in resolve_table_dirs(repo_root):
        for fname in ("TLTerritoryZone.json", "TLTeleportList.json"):
            path = tdir / fname
            if not path.exists():
                continue
            for row_key, props in iter_fmodel_rows(path):
                zid = key_to_zone_id(row_key, props)
                if zid <= 0 or zid in zones_by_id:
                    continue
                loc = props.get("location") or props.get("Location") or props.get("pos") or {}
                px = float(loc.get("X", 0.0)) if isinstance(loc, dict) else 0.0
                py = float(loc.get("Y", 0.0)) if isinstance(loc, dict) else 0.0
                pz = float(loc.get("Z", 0.0)) if isinstance(loc, dict) else 0.0
                zones_by_id[zid] = {
                    "zone_id": zid,
                    "name_key": row_key,
                    "display_name": row_key,
                    "zone_type": "Teleport" if "Teleport" in fname else "Territory",
                    "pos_x": px,
                    "pos_y": py,
                    "pos_z": pz,
                    "yaw": 0,
                    "is_safe_point": "Teleport" in fname,
                }

    for z in VERIFIED_ZONES:
        zones_by_id[z["zone_id"]] = z

    return write_json_table(out_dir / "zones.json", "zones", list(zones_by_id.values()), sort_key="zone_id")


def main() -> None:
    parser = argparse.ArgumentParser(description="Build tools/data/zones.json")
    parser.add_argument("--repo-root", type=Path, default=resolve_repo_root())
    args = parser.parse_args()
    count = build_zones(args.repo_root)
    print(f"[zones.py] zones.json={count}")


if __name__ == "__main__":
    main()

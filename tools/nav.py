"""Build tools/data/nav_zone_20212.json merging TerrainProbe/NavProbe floor cells, 20202 tutorial corridor bounds, and ColCylinder*.json."""
from __future__ import annotations

import argparse
import math
from pathlib import Path
from typing import Any

from table_utils import load_json, resolve_repo_root, write_json_table

TUTORIAL_ZONE_ID = 20202
OPEN_WORLD_ZONE_ID = 20212

# Verified 20202 tutorial anchors (Spawn, Room 1/2/3 encounters, and Courtyard Boss grapple landing)
TUTORIAL_VERIFIED_ANCHORS: list[tuple[float, float, float]] = [
    (-856133.625, 630478.1875, -51117.0117),
    (-861240.0625, 652510.9375, -51142.9375),
]


def _parse_zone_cells(data: dict[str, Any], out_zones: dict[str, list[dict[str, float]]]) -> int | None:
    """Merge zone cell lists from either {"zones": {...}} or {"records": [...]} into out_zones."""
    cell_size: int | None = int(data["cell_size_cm"]) if data.get("cell_size_cm") else None

    zones = data.get("zones")
    if isinstance(zones, dict) and zones:
        for zid_str, cells in zones.items():
            if not isinstance(cells, list):
                continue
            bucket = out_zones.setdefault(str(zid_str), [])
            for c in cells:
                if not isinstance(c, dict):
                    continue
                bucket.append({
                    "x": float(c.get("x", c.get("pos_x", 0.0))),
                    "y": float(c.get("y", c.get("pos_y", 0.0))),
                    "z": float(c.get("z", c.get("pos_z", 0.0))),
                })
        return cell_size

    recs = data.get("records")
    if isinstance(recs, list) and recs:
        for r in recs:
            if not isinstance(r, dict):
                continue
            zid = str(r.get("zone_id", r.get("zoneId", TUTORIAL_ZONE_ID)))
            out_zones.setdefault(zid, []).append({
                "x": float(r.get("pos_x", r.get("x", 0.0))),
                "y": float(r.get("pos_y", r.get("y", 0.0))),
                "z": float(r.get("pos_z", r.get("z", 0.0))),
            })
        return cell_size

    return cell_size


def _build_tutorial_20202_corridor_cells(repo_root: Path, step_cm: float = 110.0) -> list[dict[str, float]]:
    """Synthesize walkable cave-corridor floor cells for Zone 20202 from verified spawns, patrol waypoints, and safe points."""
    anchors: list[tuple[float, float, float, float]] = [
        (x, y, z, 360.0) for (x, y, z) in TUTORIAL_VERIFIED_ANCHORS
    ]

    world_npcs = load_json(repo_root / "tools" / "data" / "world_npcs.json")
    if isinstance(world_npcs, dict):
        for sp in world_npcs.get("safe_points") or []:
            if isinstance(sp, dict) and int(sp.get("zone_id", 0)) == TUTORIAL_ZONE_ID:
                anchors.append((
                    float(sp.get("pos_x", 0.0)),
                    float(sp.get("pos_y", 0.0)),
                    float(sp.get("pos_z", -51117.0)),
                    380.0,
                ))

        for rec in world_npcs.get("records") or []:
            if not isinstance(rec, dict) or int(rec.get("zone_id", 0)) != TUTORIAL_ZONE_ID:
                continue
            sx = float(rec.get("pos_x", 0.0))
            sy = float(rec.get("pos_y", 0.0))
            sz = float(rec.get("pos_z", -51117.0))
            # Bosses (2020016 / 20060016 / 2020018) occupy wider arena rooms (~520cm radius)
            npc_id = int(rec.get("npc_id", 0))
            room_radius = 520.0 if npc_id in (2020016, 20060016, 2020018, 2020020) else 340.0
            anchors.append((sx, sy, sz, room_radius))

            for wp in rec.get("patrol_waypoints") or []:
                if isinstance(wp, dict):
                    anchors.append((
                        float(wp.get("pos_x", wp.get("x", sx))),
                        float(wp.get("pos_y", wp.get("y", sy))),
                        float(wp.get("pos_z", wp.get("z", sz))),
                        260.0,
                    ))

    # Deduplicate close anchors
    unique_anchors: list[tuple[float, float, float, float]] = []
    for ax, ay, az, ar in anchors:
        if ax == 0.0 and ay == 0.0:
            continue
        if any(math.hypot(ax - ux, ay - uy) < 90.0 for ux, uy, _, _ in unique_anchors):
            continue
        unique_anchors.append((ax, ay, az, ar))

    if not unique_anchors:
        return []

    quantized: dict[tuple[int, int], dict[str, float]] = {}

    def stamp_disk(cx: float, cy: float, cz: float, radius_cm: float) -> None:
        steps_r = int(math.ceil(radius_cm / step_cm))
        r_sq = radius_cm * radius_cm
        for ix in range(-steps_r, steps_r + 1):
            dx = ix * step_cm
            for iy in range(-steps_r, steps_r + 1):
                dy = iy * step_cm
                if (dx * dx) + (dy * dy) > r_sq:
                    continue
                px = cx + dx
                py = cy + dy
                key = (int(round(px / step_cm)), int(round(py / step_cm)))
                quantized[key] = {
                    "x": round(px, 2),
                    "y": round(py, 2),
                    "z": round(cz, 2),
                }

    # 1. Stamp walkable room pads around every tutorial anchor
    for ax, ay, az, ar in unique_anchors:
        stamp_disk(ax, ay, az, ar)

    # 2. Connect neighboring rooms/waypoints along cave corridors (segments <= 3200cm, |dZ| <= 450cm)
    corridor_half_width = 240.0
    for i in range(len(unique_anchors)):
        ax, ay, az, _ = unique_anchors[i]
        for j in range(i + 1, len(unique_anchors)):
            bx, by, bz, _ = unique_anchors[j]
            dist_2d = math.hypot(bx - ax, by - ay)
            if dist_2d < 100.0 or dist_2d > 3200.0 or abs(bz - az) > 450.0:
                continue
            seg_steps = max(1, int(math.ceil(dist_2d / step_cm)))
            for s in range(1, seg_steps):
                t = s / seg_steps
                sx = ax + ((bx - ax) * t)
                sy = ay + ((by - ay) * t)
                sz = az + ((bz - az) * t)
                stamp_disk(sx, sy, sz, corridor_half_width)

    return list(quantized.values())


def load_floor_zones(repo_root: Path) -> tuple[int, dict[str, list[dict[str, float]]]]:
    merged_zones: dict[str, list[dict[str, float]]] = {}
    cell_size = 150

    probe_candidates = [
        repo_root / "data" / "probe_out" / "terrain" / "zone_20202_heightmap.json",
        repo_root / "data" / "probe_out" / "terrain" / "zone_20212_heightmap.json",
        repo_root / "data" / "probe_out" / "nav" / "nav_probe.json",
        repo_root / "data" / "nav" / "zone_20212_floor.json",
        repo_root / "tools" / "data" / "nav_zone_20212.json",
        repo_root / "tools" / "data" / "nav-zone-20212.json",
    ]
    for path in probe_candidates:
        data = load_json(path)
        if not isinstance(data, dict):
            continue
        parsed_size = _parse_zone_cells(data, merged_zones)
        if parsed_size is not None:
            cell_size = parsed_size

    # Ensure Tutorial Zone 20202 has walkable corridor cells so FloorElevationGrid.HasZone(20202) enforces wall bounds.
    if not merged_zones.get(str(TUTORIAL_ZONE_ID)):
        tutorial_cells = _build_tutorial_20202_corridor_cells(repo_root)
        if tutorial_cells:
            merged_zones[str(TUTORIAL_ZONE_ID)] = tutorial_cells

    return cell_size, merged_zones


def load_collision_shapes(repo_root: Path) -> list[dict[str, Any]]:
    nav_probe = load_json(repo_root / "data" / "probe_out" / "nav" / "nav_probe.json")
    if isinstance(nav_probe, dict) and isinstance(nav_probe.get("collision_shapes"), list):
        return nav_probe["collision_shapes"]

    col_dir = repo_root / "data" / "client_dump" / "Exports" / "TL" / "Content" / "Game" / "Client" / "CollisionShape"
    shapes: list[dict[str, Any]] = []
    if col_dir.exists():
        for path in sorted(col_dir.glob("ColCylinder*.json")):
            data = load_json(path)
            if not isinstance(data, list):
                continue
            xs: list[float] = []
            zs: list[float] = []
            for entry in data:
                if not isinstance(entry, dict):
                    continue
                elems = entry.get("Properties", {}).get("AggGeom", {}).get("ConvexElems", [])
                for elem in elems:
                    for v in elem.get("VertexData", []):
                        if "X" in v and "Z" in v:
                            xs.append(float(v["X"]))
                            zs.append(float(v["Z"]))
            if xs and zs:
                shapes.append({
                    "name": path.stem,
                    "radius_cm": round((max(xs) - min(xs)) * 0.5, 2),
                    "half_height_cm": round((max(zs) - min(zs)) * 0.5, 2),
                    "vertex_count": len(xs),
                })
    return shapes


def build_nav(repo_root: Path) -> int:
    out_dir = repo_root / "tools" / "data"
    cell_size, zones = load_floor_zones(repo_root)
    shapes = load_collision_shapes(repo_root)

    records: list[dict[str, Any]] = []
    cell_id = 1
    for zid_str in sorted(zones.keys(), key=lambda s: int(s) if s.isdigit() else 0):
        zid = int(zid_str) if zid_str.isdigit() else TUTORIAL_ZONE_ID
        for cell in zones[zid_str]:
            records.append({
                "cell_id": cell_id,
                "zone_id": zid,
                "pos_x": round(float(cell.get("x", cell.get("pos_x", 0.0))), 2),
                "pos_y": round(float(cell.get("y", cell.get("pos_y", 0.0))), 2),
                "pos_z": round(float(cell.get("z", cell.get("pos_z", 0.0))), 2),
            })
            cell_id += 1

    return write_json_table(
        out_dir / "nav_zone_20212.json",
        "nav_zone_20212",
        records,
        sort_key="cell_id",
        extra_meta={
            "cell_size_cm": cell_size,
            "zones": zones,
            "collision_shapes": shapes,
        },
    )


def main() -> None:
    parser = argparse.ArgumentParser(description="Build tools/data/nav_zone_20212.json")
    parser.add_argument("--repo-root", type=Path, default=resolve_repo_root())
    args = parser.parse_args()
    count = build_nav(args.repo_root)
    print(f"[nav.py] nav_zone_20212.json={count} floor cells")


if __name__ == "__main__":
    main()
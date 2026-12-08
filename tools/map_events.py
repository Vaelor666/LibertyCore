"""Build tools/data/map_events.json from TLTutorial.json, Content/TutorialCondition/*.json, and CodexGuid.json."""
from __future__ import annotations

import argparse
from pathlib import Path
from typing import Any

from table_utils import iter_fmodel_rows, load_json, normalize_ms, resolve_repo_root, write_json_table


def load_tutorial_condition_blueprints(cond_dir: Path) -> dict[str, list[str]]:
    blueprints: dict[str, list[str]] = {}
    if not cond_dir.exists():
        return blueprints
    for path in sorted(cond_dir.glob("*.json")):
        data = load_json(path)
        hooks: list[str] = []
        if isinstance(data, list):
            for entry in data:
                if isinstance(entry, dict):
                    name = entry.get("Name")
                    etype = entry.get("Type")
                    if isinstance(name, str) and etype in ("Function", "BlueprintGeneratedClass", "SCS_Node"):
                        hooks.append(name)
        blueprints[path.stem] = sorted(set(hooks))
    return blueprints


def build_map_events(repo_root: Path) -> int:
    exports_dir = repo_root / "data" / "client_dump" / "Exports" / "TL" / "Content"
    table_dir = exports_dir / "Game" / "Client" / "Table"
    guid_dir = exports_dir / "Game" / "Client" / "GuidTable"
    cond_dir = exports_dir / "TutorialCondition"
    out_dir = repo_root / "tools" / "data"

    blueprints = load_tutorial_condition_blueprints(cond_dir)

    records: list[dict[str, Any]] = []
    for idx, (row_key, props) in enumerate(sorted(iter_fmodel_rows(table_dir / "TLTutorial.json"), key=lambda x: x[0]), start=1):
        bp_obj = props.get("condition_blueprint") or props.get("ConditionBlueprint") or props.get("TutorialCondition")
        bp_asset = ""
        if isinstance(bp_obj, dict):
            bp_asset = str(bp_obj.get("AssetPathName") or bp_obj.get("ObjectPath") or "")
        elif isinstance(bp_obj, str):
            bp_asset = bp_obj

        bp_name = ""
        if bp_asset:
            stem = bp_asset.rsplit("/", 1)[-1].split(".")[0]
            bp_name = stem[:-2] if stem.endswith("_C") else stem
        if not bp_name and "Tutorial_Master01" in blueprints:
            bp_name = "Tutorial_Master01"

        delay_raw = float(props.get("delay_time") or props.get("DelayTime") or 0.0)
        delay_ms = normalize_ms(delay_raw, 0, min_ms=0, max_ms=60000) if delay_raw > 0 else 0
        widget_key = str(props.get("widget_key") or props.get("WidgetKey") or "")
        active_type = str(props.get("tutorial_active_type") or props.get("TutorialActiveType") or "")
        hook_count = len(blueprints.get(bp_name, []))

        records.append({
            "event_id": idx,
            "row_name": row_key,
            "condition_blueprint_asset": bp_asset,
            "condition_blueprint_name": bp_name,
            "delay_ms": delay_ms,
            "widget_key": widget_key,
            "tutorial_active_type": active_type,
            "condition_event_count": hook_count,
        })

    codex_guids = [k for k, _ in iter_fmodel_rows(guid_dir / "CodexGuid.json")]

    return write_json_table(
        out_dir / "map_events.json",
        "map_events",
        records,
        sort_key="event_id",
        extra_meta={
            "tutorial_condition_blueprints": blueprints,
            "codex_guids": sorted(codex_guids),
        },
    )


def main() -> None:
    parser = argparse.ArgumentParser(description="Build tools/data/map_events.json")
    parser.add_argument("--repo-root", type=Path, default=resolve_repo_root())
    args = parser.parse_args()
    count = build_map_events(args.repo_root)
    print(f"[map_events.py] map_events.json={count}")


if __name__ == "__main__":
    main()

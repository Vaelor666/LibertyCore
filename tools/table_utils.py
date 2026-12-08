"""Shared normalized JSON table writer and FModel DataTable reader utilities."""
from __future__ import annotations

import json
import math
import re
from pathlib import Path
from typing import Any

RETAIL_ATTACK_SPEED_BASE_MS = 1350.0


def resolve_repo_root() -> Path:
    here = Path(__file__).resolve()
    for candidate in (here.parent, here.parent.parent):
        if (candidate / "LibertyCore.sln").exists():
            return candidate
    return here.parent.parent


def resolve_client_root(repo_root: Path) -> Path:
    probed = repo_root / "data" / "probe_out" / "assets" / "TL" / "Content" / "Game" / "Client"
    if probed.exists():
        return probed
    return repo_root / "data" / "client_dump" / "Exports" / "TL" / "Content" / "Game" / "Client"


def resolve_table_dirs(repo_root: Path) -> list[Path]:
    dirs: list[Path] = []
    for base in (
        repo_root / "data" / "probe_out" / "assets" / "TL" / "Content" / "Game" / "Client" / "Table",
        repo_root / "data" / "client_dump" / "Exports" / "TL" / "Content" / "Game" / "Client" / "Table",
    ):
        if base.exists():
            dirs.append(base)
    return dirs


def resolve_guid_dirs(repo_root: Path) -> list[Path]:
    dirs: list[Path] = []
    for base in (
        repo_root / "data" / "probe_out" / "assets" / "TL" / "Content" / "Game" / "Client" / "GuidTable",
        repo_root / "data" / "client_dump" / "Exports" / "TL" / "Content" / "Game" / "Client" / "GuidTable",
    ):
        if base.exists():
            dirs.append(base)
    return dirs


def resolve_skillset_dirs(repo_root: Path) -> list[Path]:
    dirs: list[Path] = []
    for base in (
        repo_root / "data" / "probe_out" / "assets" / "TL" / "Content" / "Game" / "ClientXml" / "SkillSet",
        repo_root / "data" / "client_dump" / "Exports" / "TL" / "Content" / "Game" / "ClientXml" / "SkillSet",
    ):
        if base.exists():
            dirs.append(base)
    return dirs


def load_json(path: Path) -> Any:
    if not path.exists():
        return None
    with path.open("r", encoding="utf-8-sig") as f:
        return json.load(f)


def iter_fmodel_rows(path: Path) -> list[tuple[str, dict[str, Any]]]:
    """Yield (row_key, props_dict) from FModel DataTable / TLJsonDataTable / CompositeDataTable exports."""
    data = load_json(path)
    if data is None:
        return []
    out: list[tuple[str, dict[str, Any]]] = []
    if isinstance(data, list):
        for entry in data:
            if not isinstance(entry, dict):
                continue
            rows = entry.get("Rows")
            if isinstance(rows, dict):
                for key, val in rows.items():
                    if isinstance(val, dict):
                        out.append((str(key), val))
    elif isinstance(data, dict):
        rows = data.get("Rows")
        if isinstance(rows, dict):
            for key, val in rows.items():
                if isinstance(val, dict):
                    out.append((str(key), val))
    return out


def parse_trailing_number(text: Any, default: float = 0.0) -> float:
    if isinstance(text, (int, float)):
        return float(text)
    if not isinstance(text, str):
        return default
    m = re.search(r"([0-9]+(?:\.[0-9]+)?)$", text.strip())
    return float(m.group(1)) if m else default


def normalize_ms(raw_value: float, fallback_ms: int = 0, min_ms: int = 100, max_ms: int = 600000) -> int:
    if raw_value is None or math.isnan(raw_value) or math.isinf(raw_value) or raw_value <= 0.0:
        return fallback_ms
    ms = int(round(raw_value * 1000.0)) if raw_value <= 30.0 else int(round(raw_value))
    if ms <= 0:
        return fallback_ms
    return max(min_ms, min(max_ms, ms))


def compute_skill_timings(skill_delay_sec: float, hit_delay_sec: float) -> tuple[int, int, int, int, int]:
    """Return (cast_time_ms, hit_frame_ms, animation_duration_ms, timer_a_ms, hit_time_ms)."""
    timer_a_ms = int(round(skill_delay_sec * RETAIL_ATTACK_SPEED_BASE_MS)) if 0.05 < skill_delay_sec <= 10.0 else 0
    hit_time_ms = int(round(hit_delay_sec * RETAIL_ATTACK_SPEED_BASE_MS)) if 0.01 < hit_delay_sec <= 10.0 else 0
    anim_ms = timer_a_ms if timer_a_ms > 0 else (normalize_ms(skill_delay_sec, 0, 120, 15000) if skill_delay_sec > 0.05 else 0)
    cast_ms = anim_ms
    if 0.01 < hit_delay_sec <= 5.0:
        hit_frame_ms = max(120, min(900, int(round(hit_delay_sec * 1000.0))))
    elif hit_time_ms > 0:
        hit_frame_ms = max(120, min(900, int(round(hit_time_ms / 1.35))))
    else:
        hit_frame_ms = 0
    return cast_ms, hit_frame_ms, anim_ms, timer_a_ms, hit_time_ms


def write_json_table(
    output_path: Path,
    table_name: str,
    records: list[dict[str, Any]],
    sort_key: str | None = None,
    extra_meta: dict[str, Any] | None = None,
) -> int:
    """Write normalized JSON envelope with deterministic sorting, 2-space indent, UTF-8 no BOM, trailing newline."""
    output_path.parent.mkdir(parents=True, exist_ok=True)
    ordered = sorted(records, key=lambda r: r.get(sort_key, 0)) if sort_key else records
    envelope: dict[str, Any] = {
        "table": table_name,
        "schema_version": 1,
        "count": len(ordered),
    }
    if extra_meta:
        envelope.update(extra_meta)
    envelope["records"] = ordered
    text = json.dumps(envelope, indent=2, ensure_ascii=False) + "\n"
    output_path.write_text(text, encoding="utf-8")
    return len(ordered)

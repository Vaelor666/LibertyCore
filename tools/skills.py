"""Build tools/data/skills.json and tools/data/skill_effects.json from TLSkill.json + TLSkillOptionalDataForPc.json."""
from __future__ import annotations

import argparse
from pathlib import Path
from typing import Any

from table_utils import (
    compute_skill_timings,
    iter_fmodel_rows,
    normalize_ms,
    parse_trailing_number,
    resolve_repo_root,
    write_json_table,
)


def infer_weapon_type(name_key: str) -> str:
    upper = name_key.upper()
    if "_SW2_" in upper or "SWORD2H" in upper:
        return "Greatsword"
    if "_SW_" in upper or "_SNS_" in upper:
        return "Sword"
    if "_DA_" in upper or "DAGGER" in upper:
        return "Dagger"
    if "_BO_" in upper or "_BOW_" in upper:
        return "Longbow"
    if "_CR_" in upper or "CROSSBOW" in upper:
        return "Crossbow"
    if "_ST_" in upper or "STAFF" in upper:
        return "Staff"
    if "_WA_" in upper or "WAND" in upper:
        return "Wand"
    if "_SP_" in upper or "SPEAR" in upper:
        return "Spear"
    return ""


def infer_effect_type(name_key: str) -> str:
    low = name_key.lower()
    if "dash" in low or "charge" in low or "rush" in low or "blink" in low:
        return "dash"
    if "counter" in low or "parry" in low or "block" in low or "guard" in low:
        return "defense"
    if "heal" in low or "recover" in low:
        return "heal"
    if "buff" in low or "aura" in low:
        return "buff"
    return "damage"


def build_skills(repo_root: Path) -> tuple[int, int]:
    table_dir = repo_root / "data" / "client_dump" / "Exports" / "TL" / "Content" / "Game" / "Client" / "Table"
    out_dir = repo_root / "tools" / "data"

    optional_pc: dict[str, tuple[int, int, int]] = {}
    for row_key, props in iter_fmodel_rows(table_dir / "TLSkillOptionalDataForPc.json"):
        cd_raw = parse_trailing_number(props.get("cooldown_time"), 0.0)
        mp_raw = parse_trailing_number(props.get("cost_consumption"), 0.0)
        gcd_raw = parse_trailing_number(props.get("global_cooldown_time"), 0.4)
        cd_ms = normalize_ms(cd_raw, 0, min_ms=100, max_ms=600000) if cd_raw > 0 else 0
        gcd_ms = normalize_ms(gcd_raw, 400, min_ms=200, max_ms=5000) if gcd_raw > 0 else 400
        optional_pc[row_key] = (cd_ms, int(round(mp_raw)), gcd_ms)

    skills_by_id: dict[int, dict[str, Any]] = {}
    effects_by_id: dict[int, dict[str, Any]] = {}

    for row_key, props in iter_fmodel_rows(table_dir / "TLSkill.json"):
        uid = int(props.get("UID") or props.get("uid") or 0)
        if uid <= 0:
            continue

        skill_delay = float(props.get("skill_delay") or 0.0)
        hit_delay = float(props.get("hit_delay") or 0.0)
        cast_ms, hit_frame_ms, anim_ms, timer_a_ms, hit_time_ms = compute_skill_timings(skill_delay, hit_delay)

        range_raw = parse_trailing_number(props.get("valid_range"), 3.5)
        range_cm = int(round(range_raw * 100.0)) if 0 < range_raw <= 50 else int(round(range_raw))
        if range_cm <= 0:
            range_cm = 350

        opt_cd_ms, opt_mp, opt_gcd_ms = optional_pc.get(row_key, (0, 0, 400))
        weapon_type = infer_weapon_type(row_key)
        effect_type = infer_effect_type(row_key)
        dash_distance_cm = max(1050, range_cm) if effect_type == "dash" else 0

        # Ensure basic attacks never inherit bogus cooldowns; keep real PC cooldowns for active skills.
        cooldown_ms = opt_cd_ms if opt_cd_ms > 0 else (cast_ms if "basicattack" in row_key.lower() else 0)

        skills_by_id[uid] = {
            "skill_id": uid,
            "name_key": row_key,
            "display_name": row_key,
            "weapon_type": weapon_type,
            "mana_cost": opt_mp,
            "cooldown_ms": cooldown_ms,
            "global_cooldown_ms": opt_gcd_ms,
            "cast_time_ms": cast_ms,
            "hit_frame_ms": hit_frame_ms,
            "animation_duration_ms": anim_ms,
            "timer_a_ms": timer_a_ms,
            "hit_time_ms": hit_time_ms,
            "skill_delay_sec": round(skill_delay, 4),
            "hit_delay_sec": round(hit_delay, 4),
            "range_cm": range_cm,
        }

        effects_by_id[uid] = {
            "skill_id": uid,
            "effect_type": effect_type,
            "target_type": "single_enemy",
            "mana_cost": opt_mp,
            "stamina_cost": 60 if effect_type == "defense" else 0,
            "min_range_cm": 0,
            "range_cm": range_cm,
            "cooldown_ms": cooldown_ms,
            "global_cooldown_ms": opt_gcd_ms,
            "cast_time_ms": cast_ms,
            "hit_frame_ms": hit_frame_ms,
            "animation_duration_ms": anim_ms,
            "timer_a_ms": timer_a_ms,
            "hit_time_ms": hit_time_ms,
            "skill_delay_sec": round(skill_delay, 4),
            "hit_delay_sec": round(hit_delay, 4),
            "damage_multiplier": 1.5 if effect_type == "damage" else 1.0,
            "dash_distance_cm": dash_distance_cm,
            "stop_offset_cm": 180,
        }

    skill_count = write_json_table(out_dir / "skills.json", "skills", list(skills_by_id.values()), sort_key="skill_id")
    effect_count = write_json_table(out_dir / "skill_effects.json", "skill_effects", list(effects_by_id.values()), sort_key="skill_id")
    return skill_count, effect_count


def main() -> None:
    parser = argparse.ArgumentParser(description="Build tools/data/skills.json and skill_effects.json")
    parser.add_argument("--repo-root", type=Path, default=resolve_repo_root())
    args = parser.parse_args()
    s_count, e_count = build_skills(args.repo_root)
    print(f"[skills.py] skills.json={s_count}, skill_effects.json={e_count}")


if __name__ == "__main__":
    main()

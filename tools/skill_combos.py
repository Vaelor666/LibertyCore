"""Build tools/data/skill_sets.json and tools/data/skillset_combos.json from ClientXml/SkillSet exports."""
from __future__ import annotations

import argparse
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Any

from table_utils import resolve_repo_root, write_json_table


def parse_skillset_xml(xml_path: Path) -> tuple[list[dict[str, Any]], dict[int, dict[str, Any]]]:
    sets: list[dict[str, Any]] = []
    combos: dict[int, dict[str, Any]] = {}
    try:
        raw = xml_path.read_text(encoding="utf-8-sig", errors="ignore").strip()
        if not raw.startswith("<"):
            return sets, combos
        root = ET.fromstring(raw)
    except Exception:
        return sets, combos

    skill_set_guid = int(root.attrib.get("guid") or 0)
    skill_set_id = root.attrib.get("id") or xml_path.stem
    weapon_cat = xml_path.stem.replace("Weapon_", "")
    defense_complex_guid = int(root.attrib.get("defense_complex_guid") or 0)

    for elem in root.iter():
        tag = elem.tag.split("}")[-1].lower()
        if tag != "skill_complex":
            continue
        cguid = int(elem.attrib.get("guid") or 0)
        if cguid <= 0:
            continue
        wire_hash = cguid * 2
        slot_affinity = elem.attrib.get("skill_slot_affinity") or elem.attrib.get("skill_type") or ""
        is_basic = (elem.attrib.get("is_basic_attack", "").lower() == "true") or ("kprimeskill" in slot_affinity.lower())
        unlock_level = int(elem.attrib.get("unlock_level") or 1)

        combo_ids: list[str] = []
        seen_ids: set[str] = set()
        for child in elem.iter():
            ctag = child.tag.split("}")[-1].lower()
            sid = ""
            if ctag == "complex":
                sid = child.attrib.get("default_skill_id") or ""
            elif ctag == "use_skill":
                sid = child.attrib.get("skill_id") or ""
            if sid and sid not in seen_ids:
                seen_ids.add(sid)
                combo_ids.append(sid)

        if not combo_ids:
            sid = elem.attrib.get("id") or ""
            if sid:
                combo_ids.append(sid)

        for idx, sid in enumerate(combo_ids):
            sets.append({
                "id": 0,
                "skill_set_guid": skill_set_guid,
                "skill_set_id": skill_set_id,
                "weapon_type": weapon_cat,
                "defense_complex_guid": defense_complex_guid,
                "complex_guid": cguid,
                "wire_skill_hash": wire_hash,
                "skill_id_key": sid,
                "is_basic_attack": is_basic,
                "combo_index": idx,
                "next_skill_id": combo_ids[idx + 1] if idx + 1 < len(combo_ids) else "",
                "slot_affinity": slot_affinity,
                "unlock_level": unlock_level,
            })

        combos[cguid] = {
            "complex_guid": cguid,
            "wire_skill_hash": wire_hash,
            "defense_complex_guid": defense_complex_guid,
            "weapon_type": weapon_cat,
            "is_basic_attack": is_basic,
            "combo_skill_ids": combo_ids,
        }

    return sets, combos


def build_skill_combos(repo_root: Path) -> tuple[int, int]:
    skill_set_dir = repo_root / "data" / "client_dump" / "Exports" / "TL" / "Content" / "Game" / "ClientXml" / "SkillSet"
    out_dir = repo_root / "tools" / "data"

    all_sets: list[dict[str, Any]] = []
    combos_by_guid: dict[int, dict[str, Any]] = {}

    if skill_set_dir.exists():
        for path in sorted(skill_set_dir.rglob("*")):
            if path.is_file() and path.suffix.lower() in (".json", ".xml"):
                sets, combos = parse_skillset_xml(path)
                all_sets.extend(sets)
                combos_by_guid.update(combos)

    seen: set[tuple[int, int]] = set()
    dedup_sets: list[dict[str, Any]] = []
    for row in sorted(all_sets, key=lambda r: (r["complex_guid"], r["combo_index"])):
        key = (row["complex_guid"], row["combo_index"])
        if key not in seen:
            seen.add(key)
            row["id"] = len(dedup_sets) + 1
            dedup_sets.append(row)

    set_count = write_json_table(out_dir / "skill_sets.json", "skill_sets", dedup_sets, sort_key="id")
    combo_count = write_json_table(
        out_dir / "skillset_combos.json",
        "skillset_combos",
        list(combos_by_guid.values()),
        sort_key="complex_guid",
    )
    return set_count, combo_count


def main() -> None:
    parser = argparse.ArgumentParser(description="Build tools/data/skill_sets.json and skillset_combos.json")
    parser.add_argument("--repo-root", type=Path, default=resolve_repo_root())
    args = parser.parse_args()
    s_count, c_count = build_skill_combos(args.repo_root)
    print(f"[skill_combos.py] skill_sets.json={s_count}, skillset_combos.json={c_count}")


if __name__ == "__main__":
    main()

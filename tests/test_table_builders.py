"""Unit tests validating normalized tools/data/*.json tables built by tools/build_all.py."""
from __future__ import annotations

import json
import re
import unittest
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
TOOLS_DATA = REPO_ROOT / "tools" / "data"
SNAKE_CASE_RE = re.compile(r"^[a-z][a-z0-9_]*$")

EXPECTED_TABLES = {
    "skills.json": ("skills", "skill_id", 17000),
    "skill_effects.json": ("skill_effects", "skill_id", 17000),
    "skill_sets.json": ("skill_sets", "id", 1000),
    "skillset_combos.json": ("skillset_combos", "complex_guid", 900),
    "npcs.json": ("npcs", "npc_id", 400),
    "world_npcs.json": ("world_npcs", "entity_id", 39),
    "world_objects.json": ("world_objects", "object_id", 1000),
    "map_events.json": ("map_events", "event_id", 200),
    "items.json": ("items", "item_id", 4000),
    "quests.json": ("quests", "quest_id", 4000),
    "shops.json": ("shops", "shop_id", 100),
    "loot.json": ("loot", "loot_id", 1000),
    "morphs.json": ("morphs", "morph_id", 50),
    "zones.json": ("zones", "zone_id", 2),
    "nav_zone_20212.json": ("nav_zone_20212", "cell_id", 300),
}


class TestTableBuilders(unittest.TestCase):
    def test_all_expected_tables_exist_and_no_localization_in_tools_data(self) -> None:
        self.assertFalse((TOOLS_DATA / "localization.json").exists(), "localization.json must not be inside tools/data/")
        for filename in EXPECTED_TABLES:
            self.assertTrue((TOOLS_DATA / filename).exists(), f"Missing table: tools/data/{filename}")

    def test_table_envelope_formatting_and_sorting(self) -> None:
        for filename, (expected_table, primary_key, min_count) in EXPECTED_TABLES.items():
            path = TOOLS_DATA / filename
            raw_bytes = path.read_bytes()
            self.assertFalse(raw_bytes.startswith(b"\xef\xbb\xbf"), f"{filename} must be UTF-8 without BOM")
            text = raw_bytes.decode("utf-8")
            self.assertTrue(text.endswith("\n"), f"{filename} must end with a trailing newline")
            self.assertIn('\n  "table": ', text[:200], f"{filename} must use 2-space indentation")

            data = json.loads(text)
            self.assertEqual(data.get("table"), expected_table)
            self.assertEqual(data.get("schema_version"), 1)
            records = data.get("records")
            self.assertIsInstance(records, list)
            self.assertEqual(data.get("count"), len(records))
            self.assertGreaterEqual(len(records), min_count, f"{filename} count below minimum")

            ids = [r[primary_key] for r in records]
            self.assertEqual(ids, sorted(ids), f"{filename} records must be sorted ascending by {primary_key}")

            for sample in records[:25]:
                for key in sample.keys():
                    self.assertRegex(key, SNAKE_CASE_RE, f"{filename} key '{key}' must be snake_case")

    def test_gate1_greatsword_millisecond_timings(self) -> None:
        effects = json.loads((TOOLS_DATA / "skill_effects.json").read_text(encoding="utf-8"))["records"]
        by_id = {r["skill_id"]: r for r in effects}

        # WP_SW2_S_BasicAttack_1 (947954158 = 1895908316 >> 1)
        hit0 = by_id[947954158]
        self.assertGreaterEqual(hit0["timer_a_ms"], 1398)
        self.assertLessEqual(hit0["timer_a_ms"], 1401)
        self.assertGreaterEqual(hit0["hit_time_ms"], 518)
        self.assertLessEqual(hit0["hit_time_ms"], 522)
        self.assertGreater(hit0["hit_frame_ms"], 0)
        self.assertGreater(hit0["cast_time_ms"], 0)

        # Valiant Brawl (956175664 = 1912351328 >> 1)
        valiant = by_id[956175664]
        self.assertGreater(valiant["timer_a_ms"], 600)
        self.assertGreater(valiant["hit_frame_ms"], 100)


if __name__ == "__main__":
    unittest.main()

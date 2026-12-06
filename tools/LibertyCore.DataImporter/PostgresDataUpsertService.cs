using LibertyCore.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace LibertyCore.DataImporter;

/// <summary>
/// Applies EF Core migrations and performs fast chunked PostgreSQL upserts for all 7 client reference tables.
/// </summary>
public sealed class PostgresDataUpsertService(string connectionString)
{
    private const int BatchSize = 500;

    public async Task EnsureMigratedAsync(CancellationToken cancellationToken)
    {
        var optionsBuilder = new DbContextOptionsBuilder<LibertyCoreDbContext>();
        optionsBuilder.UseNpgsql(connectionString);
        await using var db = new LibertyCoreDbContext(optionsBuilder.Options);
        await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var ddl = new NpgsqlCommand(
            """
            CREATE TABLE IF NOT EXISTS skill_effects (
                id bigint NOT NULL,
                skill_id integer NOT NULL,
                effect_type character varying(32) NOT NULL DEFAULT 'damage',
                target_type character varying(32) NOT NULL DEFAULT 'single_enemy',
                damage_multiplier real NOT NULL DEFAULT 1.0,
                dash_distance_cm integer NOT NULL DEFAULT 0,
                stop_offset_cm integer NOT NULL DEFAULT 180,
                mp_cost integer NOT NULL DEFAULT 0,
                stamina_cost integer NOT NULL DEFAULT 0,
                cooldown_ms integer NOT NULL DEFAULT 1000,
                cast_time_ms integer NOT NULL DEFAULT 0,
                global_cooldown_ms integer NOT NULL DEFAULT 400,
                min_range_cm integer NOT NULL DEFAULT 0,
                max_range_cm integer NOT NULL DEFAULT 350,
                raw_properties_json jsonb NOT NULL DEFAULT '{}'::jsonb,
                CONSTRAINT "PK_skill_effects" PRIMARY KEY (id)
            );
            CREATE INDEX IF NOT EXISTS ix_skill_effects_skill_id ON skill_effects (skill_id);
            CREATE INDEX IF NOT EXISTS ix_skill_effects_effect_type ON skill_effects (effect_type);

            CREATE TABLE IF NOT EXISTS skill_sets (
                id bigint NOT NULL,
                skill_set_guid integer NOT NULL,
                skill_set_id character varying(128) NOT NULL,
                weapon_category character varying(64) NOT NULL,
                defense_complex_guid integer NOT NULL DEFAULT 0,
                complex_guid integer NOT NULL,
                wire_skill_hash bigint NOT NULL,
                skill_id_key character varying(128) NOT NULL,
                is_basic_attack boolean NOT NULL DEFAULT FALSE,
                combo_step integer NOT NULL DEFAULT 0,
                next_skill_id character varying(128) NOT NULL DEFAULT '',
                slot_affinity character varying(64) NOT NULL DEFAULT '',
                unlock_level integer NOT NULL DEFAULT 1,
                CONSTRAINT "PK_skill_sets" PRIMARY KEY (id)
            );
            CREATE INDEX IF NOT EXISTS ix_skill_sets_complex_guid ON skill_sets (complex_guid);
            CREATE INDEX IF NOT EXISTS ix_skill_sets_wire_skill_hash ON skill_sets (wire_skill_hash);
            CREATE INDEX IF NOT EXISTS ix_skill_sets_weapon_category ON skill_sets (weapon_category);
            """,
            conn);
        await ddl.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> UpsertLocalizationStringsAsync(
        IReadOnlyList<LocalizationStringEntity> entries,
        CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
        {
            return 0;
        }

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var createTmp = new NpgsqlCommand(
            "CREATE TEMP TABLE _tmp_localization_strings (string_key character varying(192) NOT NULL, en_text text NOT NULL) ON COMMIT DROP;",
            conn,
            tx))
        {
            await createTmp.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var writer = await conn.BeginBinaryImportAsync(
            "COPY _tmp_localization_strings (string_key, en_text) FROM STDIN (FORMAT BINARY)",
            cancellationToken).ConfigureAwait(false))
        {
            foreach (LocalizationStringEntity entry in entries)
            {
                await writer.StartRowAsync(cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(entry.StringKey, NpgsqlDbType.Varchar, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(entry.EnText, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            }

            await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
        }

        int affected;
        await using (var mergeCmd = new NpgsqlCommand(
            """
            INSERT INTO localization_strings (string_key, en_text)
            SELECT string_key, en_text FROM _tmp_localization_strings
            ON CONFLICT (string_key) DO UPDATE SET
                en_text = EXCLUDED.en_text;
            """,
            conn,
            tx))
        {
            affected = await mergeCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return affected;
    }

    public Task<int> UpsertItemsAsync(IReadOnlyList<ItemTemplateEntity> items, CancellationToken cancellationToken) =>
        ExecuteBatchUpsertAsync(
            items,
            """
            INSERT INTO item_templates
                (item_id, name_key, display_name, category, equip_slot, item_slot_index, weapon_type, grade, raw_properties_json)
            VALUES
                (@item_id, @name_key, @display_name, @category, @equip_slot, @item_slot_index, @weapon_type, @grade, @raw_properties_json)
            ON CONFLICT (item_id) DO UPDATE SET
                name_key = EXCLUDED.name_key,
                display_name = EXCLUDED.display_name,
                category = EXCLUDED.category,
                equip_slot = EXCLUDED.equip_slot,
                item_slot_index = EXCLUDED.item_slot_index,
                weapon_type = EXCLUDED.weapon_type,
                grade = EXCLUDED.grade,
                raw_properties_json = EXCLUDED.raw_properties_json;
            """,
            (cmd, item) =>
            {
                cmd.Parameters.AddWithValue("item_id", item.ItemId);
                cmd.Parameters.AddWithValue("name_key", item.NameKey);
                cmd.Parameters.AddWithValue("display_name", item.DisplayName);
                cmd.Parameters.AddWithValue("category", item.Category);
                cmd.Parameters.AddWithValue("equip_slot", (object?)item.EquipSlot ?? DBNull.Value);
                cmd.Parameters.AddWithValue("item_slot_index", (object?)item.ItemSlotIndex ?? DBNull.Value);
                cmd.Parameters.AddWithValue("weapon_type", item.WeaponType);
                cmd.Parameters.AddWithValue("grade", item.Grade);
                cmd.Parameters.Add(new NpgsqlParameter("raw_properties_json", NpgsqlDbType.Jsonb) { Value = item.RawPropertiesJson });
            },
            cancellationToken);

    public Task<int> UpsertSkillsAsync(IReadOnlyList<SkillTemplateEntity> skills, CancellationToken cancellationToken) =>
        ExecuteBatchUpsertAsync(
            skills,
            """
            INSERT INTO skill_templates
                (skill_id, name_key, display_name, weapon_type, skill_group_id, default_variant_id, cooldown_ms, mana_cost, range_cm, raw_properties_json)
            VALUES
                (@skill_id, @name_key, @display_name, @weapon_type, @skill_group_id, @default_variant_id, @cooldown_ms, @mana_cost, @range_cm, @raw_properties_json)
            ON CONFLICT (skill_id) DO UPDATE SET
                name_key = EXCLUDED.name_key,
                display_name = EXCLUDED.display_name,
                weapon_type = EXCLUDED.weapon_type,
                skill_group_id = EXCLUDED.skill_group_id,
                default_variant_id = EXCLUDED.default_variant_id,
                cooldown_ms = EXCLUDED.cooldown_ms,
                mana_cost = EXCLUDED.mana_cost,
                range_cm = EXCLUDED.range_cm,
                raw_properties_json = EXCLUDED.raw_properties_json;
            """,
            (cmd, skill) =>
            {
                cmd.Parameters.AddWithValue("skill_id", skill.SkillId);
                cmd.Parameters.AddWithValue("name_key", skill.NameKey);
                cmd.Parameters.AddWithValue("display_name", skill.DisplayName);
                cmd.Parameters.AddWithValue("weapon_type", skill.WeaponType);
                cmd.Parameters.AddWithValue("skill_group_id", (object?)skill.SkillGroupId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("default_variant_id", skill.DefaultVariantId);
                cmd.Parameters.AddWithValue("cooldown_ms", skill.CooldownMs);
                cmd.Parameters.AddWithValue("mana_cost", skill.ManaCost);
                cmd.Parameters.AddWithValue("range_cm", skill.RangeCm);
                cmd.Parameters.Add(new NpgsqlParameter("raw_properties_json", NpgsqlDbType.Jsonb) { Value = skill.RawPropertiesJson });
            },
            cancellationToken);

    public Task<int> UpsertQuestsAsync(IReadOnlyList<QuestTemplateEntity> quests, CancellationToken cancellationToken) =>
        ExecuteBatchUpsertAsync(
            quests,
            """
            INSERT INTO quest_templates
                (quest_id, name_key, display_name, chapter, objectives_json, rewards_json)
            VALUES
                (@quest_id, @name_key, @display_name, @chapter, @objectives_json, @rewards_json)
            ON CONFLICT (quest_id) DO UPDATE SET
                name_key = EXCLUDED.name_key,
                display_name = EXCLUDED.display_name,
                chapter = EXCLUDED.chapter,
                objectives_json = EXCLUDED.objectives_json,
                rewards_json = EXCLUDED.rewards_json;
            """,
            (cmd, quest) =>
            {
                cmd.Parameters.AddWithValue("quest_id", quest.QuestId);
                cmd.Parameters.AddWithValue("name_key", quest.NameKey);
                cmd.Parameters.AddWithValue("display_name", quest.DisplayName);
                cmd.Parameters.AddWithValue("chapter", quest.Chapter);
                cmd.Parameters.Add(new NpgsqlParameter("objectives_json", NpgsqlDbType.Jsonb) { Value = quest.ObjectivesJson });
                cmd.Parameters.Add(new NpgsqlParameter("rewards_json", NpgsqlDbType.Jsonb) { Value = quest.RewardsJson });
            },
            cancellationToken);

    public Task<int> UpsertNpcTemplatesAsync(IReadOnlyList<NpcTemplateEntity> npcs, CancellationToken cancellationToken) =>
        ExecuteBatchUpsertAsync(
            npcs,
            """
            INSERT INTO npc_templates
                (npc_id, name_key, display_name, level, max_hp, move_speed, is_hostile, raw_properties_json)
            VALUES
                (@npc_id, @name_key, @display_name, @level, @max_hp, @move_speed, @is_hostile, @raw_properties_json)
            ON CONFLICT (npc_id) DO UPDATE SET
                name_key = EXCLUDED.name_key,
                display_name = EXCLUDED.display_name,
                level = EXCLUDED.level,
                max_hp = EXCLUDED.max_hp,
                move_speed = EXCLUDED.move_speed,
                is_hostile = EXCLUDED.is_hostile,
                raw_properties_json = EXCLUDED.raw_properties_json;
            """,
            (cmd, npc) =>
            {
                cmd.Parameters.AddWithValue("npc_id", npc.NpcId);
                cmd.Parameters.AddWithValue("name_key", npc.NameKey);
                cmd.Parameters.AddWithValue("display_name", npc.DisplayName);
                cmd.Parameters.AddWithValue("level", npc.Level);
                cmd.Parameters.AddWithValue("max_hp", npc.MaxHp);
                cmd.Parameters.AddWithValue("move_speed", npc.MoveSpeed);
                cmd.Parameters.AddWithValue("is_hostile", npc.IsHostile);
                cmd.Parameters.Add(new NpgsqlParameter("raw_properties_json", NpgsqlDbType.Jsonb) { Value = npc.RawPropertiesJson });
            },
            cancellationToken);

    public Task<int> UpsertSafePointsAsync(IReadOnlyList<ZoneSafePointEntity> safePoints, CancellationToken cancellationToken) =>
        ExecuteBatchUpsertAsync(
            safePoints,
            """
            INSERT INTO zone_safe_points
                (id, zone_id, name, pos_x, pos_y, pos_z, yaw, is_default_spawn)
            VALUES
                (@id, @zone_id, @name, @pos_x, @pos_y, @pos_z, @yaw, @is_default_spawn)
            ON CONFLICT (id) DO UPDATE SET
                zone_id = EXCLUDED.zone_id,
                name = EXCLUDED.name,
                pos_x = EXCLUDED.pos_x,
                pos_y = EXCLUDED.pos_y,
                pos_z = EXCLUDED.pos_z,
                yaw = EXCLUDED.yaw,
                is_default_spawn = EXCLUDED.is_default_spawn;
            """,
            (cmd, sp) =>
            {
                cmd.Parameters.AddWithValue("id", sp.Id);
                cmd.Parameters.AddWithValue("zone_id", sp.ZoneId);
                cmd.Parameters.AddWithValue("name", sp.Name);
                cmd.Parameters.AddWithValue("pos_x", sp.PosX);
                cmd.Parameters.AddWithValue("pos_y", sp.PosY);
                cmd.Parameters.AddWithValue("pos_z", sp.PosZ);
                cmd.Parameters.AddWithValue("yaw", sp.Yaw);
                cmd.Parameters.AddWithValue("is_default_spawn", sp.IsDefaultSpawn);
            },
            cancellationToken);

    public Task<int> UpsertStaticNpcSpawnsAsync(IReadOnlyList<StaticNpcSpawnEntity> spawns, CancellationToken cancellationToken) =>
        ExecuteBatchUpsertAsync(
            spawns,
            """
            INSERT INTO static_npc_spawns
                (id, zone_id, npc_id, pos_x, pos_y, pos_z, yaw)
            VALUES
                (@id, @zone_id, @npc_id, @pos_x, @pos_y, @pos_z, @yaw)
            ON CONFLICT (id) DO UPDATE SET
                zone_id = EXCLUDED.zone_id,
                npc_id = EXCLUDED.npc_id,
                pos_x = EXCLUDED.pos_x,
                pos_y = EXCLUDED.pos_y,
                pos_z = EXCLUDED.pos_z,
                yaw = EXCLUDED.yaw;
            """,
            (cmd, spawn) =>
            {
                cmd.Parameters.AddWithValue("id", spawn.Id);
                cmd.Parameters.AddWithValue("zone_id", spawn.ZoneId);
                cmd.Parameters.AddWithValue("npc_id", spawn.NpcId);
                cmd.Parameters.AddWithValue("pos_x", spawn.PosX);
                cmd.Parameters.AddWithValue("pos_y", spawn.PosY);
                cmd.Parameters.AddWithValue("pos_z", spawn.PosZ);
                cmd.Parameters.AddWithValue("yaw", spawn.Yaw);
            },
            cancellationToken);

    public Task<int> UpsertSkillEffectsAsync(IReadOnlyList<SkillEffectEntity> effects, CancellationToken cancellationToken) =>
        ExecuteBatchUpsertAsync(
            effects,
            """
            INSERT INTO skill_effects
                (id, skill_id, effect_type, target_type, damage_multiplier, dash_distance_cm, stop_offset_cm, mp_cost, stamina_cost, cooldown_ms, cast_time_ms, global_cooldown_ms, min_range_cm, max_range_cm, raw_properties_json)
            VALUES
                (@id, @skill_id, @effect_type, @target_type, @damage_multiplier, @dash_distance_cm, @stop_offset_cm, @mp_cost, @stamina_cost, @cooldown_ms, @cast_time_ms, @global_cooldown_ms, @min_range_cm, @max_range_cm, @raw_properties_json)
            ON CONFLICT (id) DO UPDATE SET
                skill_id = EXCLUDED.skill_id,
                effect_type = EXCLUDED.effect_type,
                target_type = EXCLUDED.target_type,
                damage_multiplier = EXCLUDED.damage_multiplier,
                dash_distance_cm = EXCLUDED.dash_distance_cm,
                stop_offset_cm = EXCLUDED.stop_offset_cm,
                mp_cost = EXCLUDED.mp_cost,
                stamina_cost = EXCLUDED.stamina_cost,
                cooldown_ms = EXCLUDED.cooldown_ms,
                cast_time_ms = EXCLUDED.cast_time_ms,
                global_cooldown_ms = EXCLUDED.global_cooldown_ms,
                min_range_cm = EXCLUDED.min_range_cm,
                max_range_cm = EXCLUDED.max_range_cm,
                raw_properties_json = EXCLUDED.raw_properties_json;
            """,
            (cmd, ef) =>
            {
                cmd.Parameters.AddWithValue("id", ef.Id);
                cmd.Parameters.AddWithValue("skill_id", ef.SkillId);
                cmd.Parameters.AddWithValue("effect_type", ef.EffectType);
                cmd.Parameters.AddWithValue("target_type", ef.TargetType);
                cmd.Parameters.AddWithValue("damage_multiplier", ef.DamageMultiplier);
                cmd.Parameters.AddWithValue("dash_distance_cm", ef.DashDistanceCm);
                cmd.Parameters.AddWithValue("stop_offset_cm", ef.StopOffsetCm);
                cmd.Parameters.AddWithValue("mp_cost", ef.MpCost);
                cmd.Parameters.AddWithValue("stamina_cost", ef.StaminaCost);
                cmd.Parameters.AddWithValue("cooldown_ms", ef.CooldownMs);
                cmd.Parameters.AddWithValue("cast_time_ms", ef.CastTimeMs);
                cmd.Parameters.AddWithValue("global_cooldown_ms", ef.GlobalCooldownMs);
                cmd.Parameters.AddWithValue("min_range_cm", ef.MinRangeCm);
                cmd.Parameters.AddWithValue("max_range_cm", ef.MaxRangeCm);
                cmd.Parameters.Add(new NpgsqlParameter("raw_properties_json", NpgsqlDbType.Jsonb) { Value = ef.RawPropertiesJson });
            },
            cancellationToken);

    public Task<int> UpsertSkillSetsAsync(IReadOnlyList<SkillSetEntity> sets, CancellationToken cancellationToken) =>
        ExecuteBatchUpsertAsync(
            sets,
            """
            INSERT INTO skill_sets
                (id, skill_set_guid, skill_set_id, weapon_category, defense_complex_guid, complex_guid, wire_skill_hash, skill_id_key, is_basic_attack, combo_step, next_skill_id, slot_affinity, unlock_level)
            VALUES
                (@id, @skill_set_guid, @skill_set_id, @weapon_category, @defense_complex_guid, @complex_guid, @wire_skill_hash, @skill_id_key, @is_basic_attack, @combo_step, @next_skill_id, @slot_affinity, @unlock_level)
            ON CONFLICT (id) DO UPDATE SET
                skill_set_guid = EXCLUDED.skill_set_guid,
                skill_set_id = EXCLUDED.skill_set_id,
                weapon_category = EXCLUDED.weapon_category,
                defense_complex_guid = EXCLUDED.defense_complex_guid,
                complex_guid = EXCLUDED.complex_guid,
                wire_skill_hash = EXCLUDED.wire_skill_hash,
                skill_id_key = EXCLUDED.skill_id_key,
                is_basic_attack = EXCLUDED.is_basic_attack,
                combo_step = EXCLUDED.combo_step,
                next_skill_id = EXCLUDED.next_skill_id,
                slot_affinity = EXCLUDED.slot_affinity,
                unlock_level = EXCLUDED.unlock_level;
            """,
            (cmd, ss) =>
            {
                cmd.Parameters.AddWithValue("id", ss.Id);
                cmd.Parameters.AddWithValue("skill_set_guid", ss.SkillSetGuid);
                cmd.Parameters.AddWithValue("skill_set_id", ss.SkillSetId);
                cmd.Parameters.AddWithValue("weapon_category", ss.WeaponCategory);
                cmd.Parameters.AddWithValue("defense_complex_guid", ss.DefenseComplexGuid);
                cmd.Parameters.AddWithValue("complex_guid", ss.ComplexGuid);
                cmd.Parameters.AddWithValue("wire_skill_hash", ss.WireSkillHash);
                cmd.Parameters.AddWithValue("skill_id_key", ss.SkillIdKey);
                cmd.Parameters.AddWithValue("is_basic_attack", ss.IsBasicAttack);
                cmd.Parameters.AddWithValue("combo_step", ss.ComboStep);
                cmd.Parameters.AddWithValue("next_skill_id", ss.NextSkillId);
                cmd.Parameters.AddWithValue("slot_affinity", ss.SlotAffinity);
                cmd.Parameters.AddWithValue("unlock_level", ss.UnlockLevel);
            },
            cancellationToken);

    public async Task<IReadOnlyDictionary<string, long>> GetTableRowCountsAsync(CancellationToken cancellationToken)
    {
        string[] tables =
        [
            "item_templates",
            "skill_templates",
            "skill_effects",
            "skill_sets",
            "quest_templates",
            "npc_templates",
            "zone_safe_points",
            "static_npc_spawns",
            "localization_strings"
        ];

        var counts = new Dictionary<string, long>(tables.Length, StringComparer.OrdinalIgnoreCase);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);

        foreach (string table in tables)
        {
            await using var cmd = new NpgsqlCommand($"SELECT COUNT(*) FROM {table};", conn);
            object? result = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            counts[table] = result is long count ? count : Convert.ToInt64(result ?? 0L);
        }

        return counts;
    }

    private async Task<int> ExecuteBatchUpsertAsync<TEntity>(
        IReadOnlyList<TEntity> rows,
        string sql,
        Action<NpgsqlBatchCommand, TEntity> bindParameters,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return 0;
        }

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        int affected = 0;
        for (int offset = 0; offset < rows.Count; offset += BatchSize)
        {
            int count = Math.Min(BatchSize, rows.Count - offset);
            await using var batch = new NpgsqlBatch(conn, tx);

            for (int i = 0; i < count; i++)
            {
                var cmd = new NpgsqlBatchCommand(sql);
                bindParameters(cmd, rows[offset + i]);
                batch.BatchCommands.Add(cmd);
            }

            affected += await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return affected;
    }
}

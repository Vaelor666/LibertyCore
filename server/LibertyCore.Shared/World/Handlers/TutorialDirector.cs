using System.Threading.Channels;
using Google.Protobuf;
using LibertyCore.Shared.Packets;
using LibertyCore.Shared.Persistence;
using LibertyCore.Shared.Protocol;
using LibertyCore.World.Networking;
using Microsoft.Extensions.Logging;

namespace LibertyCore.World.Handlers;

/// <summary>
/// Modular state machine for opening tutorial progression (Zone 20202 -> Open World 20212):
/// <c>TLTutorial.json</c> + <c>Content/TutorialCondition/*.json</c> milestones, barrier/fog-wall despawns,
/// Shift Dash Morph capsule/speed sync, and the final tutorial boss HP-threshold (24/2600 ~1%) interruption + closing cutscene.
/// </summary>
public sealed class TutorialDirector(
    ILogger<TutorialDirector> logger,
    IGameDataRepository? gameDataRepository = null)
{
    public const ulong TutorialQuestId = 7015825462339568901UL;
    public const uint BossNpcTemplatePrimary = 2020016u;
    public const uint BossNpcTemplateAlt = 20060016u;

    public WorldObjectRecord? ResolveWorldObject(ulong propEntityId)
    {
        if (gameDataRepository is not null &&
            gameDataRepository.WorldObjects.TryGetValue(propEntityId, out WorldObjectRecord? obj))
        {
            return obj;
        }

        return null;
    }

    public TutorialStepDefinition? ResolveTutorialStep(string stepName)
    {
        if (gameDataRepository?.CachedCatalog?.TutorialSteps is { Count: > 0 } steps &&
            steps.TryGetValue(stepName, out TutorialStepDefinition? def))
        {
            return def;
        }

        return null;
    }

    public ZoneTutorialStepNotify BuildTutorialStepNotify(string stepName)
    {
        TutorialStepDefinition? def = ResolveTutorialStep(stepName);
        if (def is not null && !string.IsNullOrWhiteSpace(def.ConditionBlueprintName))
        {
            logger.LogDebug(
                "TutorialDirector: Emitting tutorial step {Step} linked to {Blueprint} ({Events} BP hooks, Widget={Widget}).",
                def.RowName,
                def.ConditionBlueprintName,
                def.ConditionEventCount,
                def.WidgetKey);
            return new ZoneTutorialStepNotify { StepName = def.RowName };
        }

        return new ZoneTutorialStepNotify { StepName = stepName };
    }

    public static bool IsTutorialBoss(WorldSessionState session, NpcRuntimeState npc) =>
        session.ZoneId == WorldPacketRouter.TutorialZoneId &&
        (npc.NpcTemplateId == BossNpcTemplatePrimary || npc.NpcTemplateId == BossNpcTemplateAlt);

    /// <summary>
    /// Weapon swapping (Y) and secondary weapon (Longbow, slot 1) remain locked during Gate 1 &amp; Room 2
    /// until TutorialDirector unlocks Stage 2 (<c>45_Tutorial_FI_WeaponSwap_00</c>).
    /// </summary>
    public static bool IsWeaponSwapUnlocked(WorldSessionState session) =>
        session.ZoneId != WorldPacketRouter.TutorialZoneId || session.TutorialStage >= 2;

    public static int GetBossHpFloor(NpcRuntimeState npc) => Math.Max(24, npc.MaxHp / 100);

    /// <summary>
    /// Emits the verified 231357.pcapng [2276..2431] boss HP-threshold interruption:
    /// halts combat/aggro across all NPCs, locks input (0x12346F66 0B), fires Cam_Trigger_Codex0_008_A/B,
    /// and starts SNR_FI_CS_20_MeetYan (0x12346F9E).
    /// </summary>
    public void TriggerBossThresholdCutscene(
        WorldSessionState session,
        NpcRuntimeState bossNpc,
        DateTimeOffset now,
        ChannelWriter<RawPacketFrame> outboundWriter)
    {
        session.TutorialStage = 4;
        session.ActiveCutsceneName = "SNR_FI_CS_20_MeetYan";
        session.CurrentTargetEntityId = 0;
        session.PrimaryCombatNpcEntityId = 0;
        session.PendingPlayerHits.Clear();

        foreach (NpcRuntimeState spawned in session.SpawnedNpcs.Values)
        {
            spawned.IsAggroed = false;
            spawned.AiState = NpcAiState.Idle;
            spawned.PendingHitAtUtc = null;
        }

        var cutsceneTimestamp = new GateTimestamp
        {
            Seconds = now.ToUnixTimeSeconds(),
            Nanos = (int)((now.Ticks % TimeSpan.TicksPerSecond) * 100)
        };

        RawPacketFrame[] cutsceneBatch =
        [
            new RawPacketFrame(
                WorldOpcodes.ZoneEntityStopS2C,
                new ZoneEntityStopBroadcast
                {
                    EntityId = bossNpc.EntityId,
                    Sequence = 5,
                    Transform = new WorldTransform
                    {
                        Position = new WorldVector3 { X = bossNpc.X, Y = bossNpc.Y, Z = bossNpc.Z },
                        Heading = bossNpc.Heading
                    }
                }.ToByteArray()),
            new RawPacketFrame(
                WorldOpcodes.ZoneTargetSelectNotifyS2C,
                new ZoneTargetSelectNotify
                {
                    SourceEntityId = session.EntityId,
                    TargetEntityId = 1UL,
                    Mode3 = 2,
                    OwnerEntityId = 1UL
                }.ToByteArray()),
            new RawPacketFrame(
                WorldOpcodes.ZoneInputControlNotifyS2C,
                Array.Empty<byte>()),
            new RawPacketFrame(
                WorldOpcodes.ZoneCameraTriggerNotifyS2C,
                new ZoneCameraTriggerNotify { TriggerName = "Cam_Trigger_Codex0_008_A" }.ToByteArray()),
            new RawPacketFrame(
                WorldOpcodes.ZoneCameraTriggerNotifyS2C,
                new ZoneCameraTriggerNotify { TriggerName = "Cam_Trigger_Codex0_008_B" }.ToByteArray()),
            new RawPacketFrame(
                WorldOpcodes.ZoneCutsceneStartNotifyS2C,
                new ZoneCutsceneStartNotify
                {
                    Body = new ZoneCutsceneStartBody
                    {
                        CutsceneName = "SNR_FI_CS_20_MeetYan",
                        Position = new WorldVector3 { X = -874814.56f, Y = 633016.0f, Z = -51079.0f },
                        Heading = 65538u,
                        ExtraTag = "None",
                        ServerTime = cutsceneTimestamp,
                        Flag6 = 1
                    }
                }.ToByteArray())
        ];

        outboundWriter.TryWrite(new RawPacketFrame(
            WorldOpcodes.Lz4BatchS2C,
            Lz4BlockCodec.EncodeBatchedFrames(cutsceneBatch)));

        logger.LogInformation(
            "TutorialDirector: Boss {Target} (Template={Template}) reached HP floor {Hp}/{MaxHp} -> started SNR_FI_CS_20_MeetYan on session {SessionId}.",
            bossNpc.EntityId,
            bossNpc.NpcTemplateId,
            bossNpc.CurrentHp,
            bossNpc.MaxHp,
            session.SessionId);
    }

    public void AdvanceOnNpcDefeated(
        WorldSessionState session,
        NpcRuntimeState defeatedNpc,
        DateTimeOffset now,
        ChannelWriter<RawPacketFrame> outboundWriter)
    {
        session.DefeatedTutorialNpcTemplates.Add(defeatedNpc.NpcTemplateId);
        var timestamp = new GateTimestamp
        {
            Seconds = now.ToUnixTimeSeconds(),
            Nanos = (int)((now.Ticks % TimeSpan.TicksPerSecond) * 100)
        };

        List<RawPacketFrame> batch = [];

        if (defeatedNpc.NpcTemplateId == 2020018 && session.TutorialStage < 1)
        {
            session.TutorialStage = 1;
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneQuestObjectiveProgressS2C,
                new ZoneQuestStepProgressNotify { ObjectiveId = 7159940654740033663UL, Count = 1, QuestId = TutorialQuestId }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneQuestObjectiveDoneS2C,
                new ZoneQuestStepNotify { ObjectiveId = 7159940654740033663UL, QuestId = TutorialQuestId }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneTutorialStepNotifyS2C,
                BuildTutorialStepNotify("2_Tutorial_FI_Move_00").ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneDialogScriptNotifyS2C,
                new ZoneDialogScriptNotify { ScriptName = "DS_L01N_Codex_001_C01_PastPeople_001" }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZonePropDespawnPrepareS2C,
                new ZonePropDespawnPrepareNotify { PropEntityId = 26250714UL }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZonePropDespawnNotifyS2C,
                new ZonePropDespawnNotify { PropEntityId = 26250714UL, Reason = 1 }.ToByteArray()));

            // Retail 231357.pcapng [354..360] post-kill locomotion & control unlock:
            // emit position unlock, input control #2=1, root-state removals, cooldown snapshot, and weapon stats.
            float px = session.HasPlaintextPosition ? session.X : session.AnchorX;
            float py = session.HasPlaintextPosition ? session.Y : session.AnchorY;
            float pz = session.HasPlaintextPosition ? session.Z : session.AnchorZ;
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZonePlayerUnlockPosNotifyS2C,
                new ZonePlayerUnlockPosNotify
                {
                    EntityId = session.EntityId,
                    Position = new WorldVector3 { X = px, Y = py, Z = pz },
                    Heading = session.Heading
                }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneInputControlNotifyS2C,
                new ZoneInputControlNotify { UnknownField2 = 1 }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneActorStateRemoveNotifyS2C,
                new ZoneActorStateRemoveNotify
                {
                    StateHash = 1891494238u,
                    EntityId = session.EntityId,
                    SlotType = 40u,
                    TargetEntityId = session.EntityId,
                    Sequence = 36,
                    Flag6 = 1
                }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneActorStateRemoveNotifyS2C,
                new ZoneActorStateRemoveNotify
                {
                    StateHash = 1901294888u,
                    EntityId = session.EntityId,
                    SlotType = 38u,
                    TargetEntityId = session.EntityId,
                    Sequence = 34,
                    Flag6 = 1
                }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneFeatureUnlockNotifyS2C,
                EquipmentAndWeaponHandler.BuildFeatureCooldownSnapshot(session, EquipmentAndWeaponHandler.HotbarCooldownFeatureIds, now).ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneWeaponSwapStatsS2C,
                EquipmentAndWeaponHandler.BuildWeaponSwapStatsReply(session, session.ActiveWeaponSlot).ToByteArray()));

            logger.LogInformation("TutorialDirector: Stage 1 unlocked (2_Tutorial_FI_Move_00 + barrier 26250714 cleared + WASD unlock emitted) on session {SessionId}.", session.SessionId);
        }
        else if (defeatedNpc.NpcTemplateId == 2020020 && session.TutorialStage < 2)
        {
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneCodexDialogNotifyS2C,
                new ZoneCodexDialogNotify { CodexId = "CD_Tutorial_DefenceAction_001" }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneInputControlNotifyS2C,
                new ZoneInputControlNotify { UnknownField2 = 1 }.ToByteArray()));
            logger.LogInformation("TutorialDirector: Room 2 (2020020) cleared -> emitted CD_Tutorial_DefenceAction_001 on session {SessionId}.", session.SessionId);
        }
        else if ((defeatedNpc.NpcTemplateId == 20060008 || defeatedNpc.NpcTemplateId == 2020050 ||
                  session.DefeatedTutorialNpcTemplates.Count >= 2) && session.TutorialStage < 2)
        {
            session.TutorialStage = 2;
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneQuestObjectiveProgressS2C,
                new ZoneQuestStepProgressNotify { ObjectiveId = 7159940646120550092UL, Count = 1, QuestId = TutorialQuestId }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneQuestObjectiveDoneS2C,
                new ZoneQuestStepNotify { ObjectiveId = 7159940646120550092UL, QuestId = TutorialQuestId }.ToByteArray()));
            const ulong FogWallPropId = 8247672UL;
            WorldObjectRecord? fogWallObj = ResolveWorldObject(FogWallPropId);
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZonePropStateNotifyS2C,
                new ZonePropStateNotify { PropEntityId = FogWallPropId, StateName = "FOS_OneState_FogWall_kLeave", StateFlag = 4 }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZonePropDespawnPrepareS2C,
                new ZonePropDespawnPrepareNotify { PropEntityId = FogWallPropId }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZonePropDespawnNotifyS2C,
                new ZonePropDespawnNotify { PropEntityId = FogWallPropId, Reason = 1 }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneTutorialStepNotifyS2C,
                BuildTutorialStepNotify("45_Tutorial_FI_WeaponSwap_00").ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneAudioCueNotifyS2C,
                new ZoneAudioCueNotify { CueName = "CS_FI_FD_NightmareBaseLight_Wall" }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneDialogScriptNotifyS2C,
                new ZoneDialogScriptNotify { ScriptName = "DS_L01N_Codex_001_C01_Yan_003" }.ToByteArray()));
            logger.LogInformation(
                "TutorialDirector: Stage 2 unlocked (FogWall {PropId} [{Category}] cleared + 45_Tutorial_FI_WeaponSwap_00) on session {SessionId}.",
                FogWallPropId,
                fogWallObj?.Category ?? "fallback",
                session.SessionId);
        }
        else if ((defeatedNpc.NpcTemplateId == 20060004 || defeatedNpc.NpcTemplateId == 2020046 ||
                  session.DefeatedTutorialNpcTemplates.Count >= 3) && session.TutorialStage < 3)
        {
            session.TutorialStage = 3;
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneQuestObjectiveProgressS2C,
                new ZoneQuestStepProgressNotify { ObjectiveId = 7159940646122900301UL, Count = 1, QuestId = TutorialQuestId }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneQuestObjectiveDoneS2C,
                new ZoneQuestStepNotify { ObjectiveId = 7159940646122900301UL, QuestId = TutorialQuestId }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZonePropStateNotifyS2C,
                new ZonePropStateNotify { PropEntityId = 26492560UL, StateName = "FOS_Toggle_HiveFo_kOn_NonInteraction", StateFlag = 4 }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZonePropDespawnPrepareS2C,
                new ZonePropDespawnPrepareNotify { PropEntityId = 26520776UL }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZonePropDespawnNotifyS2C,
                new ZonePropDespawnNotify { PropEntityId = 26520776UL, Reason = 1 }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneCodexDialogNotifyS2C,
                new ZoneCodexDialogNotify { CodexId = "CD_Tutorial_DashPolymorph_001" }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneGlideMorphEquipAckS2C,
                new ZoneMorphAckNotify { MorphId = 1000402u }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneDashMorphEquipAckS2C,
                new ZoneMorphAckNotify { MorphId = 1000202u }.ToByteArray()));
            logger.LogInformation("TutorialDirector: Stage 3 unlocked (DashPolymorph + Morphs + Wood Barricade prep) on session {SessionId}.", session.SessionId);
        }
        else if ((defeatedNpc.NpcTemplateId == BossNpcTemplatePrimary || defeatedNpc.NpcTemplateId == BossNpcTemplateAlt) && session.TutorialStage < 4)
        {
            session.TutorialStage = 4;
            session.ActiveCutsceneName = "SNR_FI_CS_20_MeetYan";
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneCameraTriggerNotifyS2C,
                new ZoneCameraTriggerNotify { TriggerName = "Cam_Trigger_Codex0_008_B" }.ToByteArray()));
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneCutsceneStartNotifyS2C,
                new ZoneCutsceneStartNotify
                {
                    Body = new ZoneCutsceneStartBody
                    {
                        CutsceneName = "SNR_FI_CS_20_MeetYan",
                        Position = new WorldVector3 { X = -874814.56f, Y = 633016.0f, Z = -51079.0f },
                        Heading = 65538u,
                        ExtraTag = "None",
                        ServerTime = timestamp,
                        Flag6 = 1
                    }
                }.ToByteArray()));
            logger.LogInformation("TutorialDirector: Stage 4 unlocked (SNR_FI_CS_20_MeetYan boss cutscene) on session {SessionId}.", session.SessionId);
        }

        if (batch.Count > 0)
        {
            outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.Lz4BatchS2C, Lz4BlockCodec.EncodeBatchedFrames([.. batch])));
        }
    }
}

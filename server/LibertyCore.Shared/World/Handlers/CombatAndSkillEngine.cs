using System.Threading.Channels;
using Google.Protobuf;
using LibertyCore.Shared.Packets;
using LibertyCore.Shared.Persistence;
using LibertyCore.Shared.Protocol;
using LibertyCore.World.Networking;
using Microsoft.Extensions.Logging;

namespace LibertyCore.World.Handlers;

/// <summary>
/// Modular combat &amp; skill impact engine: resolves delayed hit-frame impacts (0x1234446E / 0x12344A7F),
/// smooth montage lifecycle completion (0x12344A7C / 0x1234443B / 0x1234444A with Flag2=0),
/// and delegates tutorial boss HP-threshold interruption &amp; kill progression to <see cref="TutorialDirector"/>.
/// </summary>
public sealed class CombatAndSkillEngine(
    ILogger<CombatAndSkillEngine> logger,
    TutorialDirector tutorialDirector,
    IGameDataRepository? gameDataRepository = null)
{
    public void StepPendingPlayerHits(
        WorldSessionState session,
        ChannelWriter<RawPacketFrame> outboundWriter,
        DateTimeOffset now)
    {
        for (int i = 0; i < session.PendingPlayerHits.Count; i++)
        {
            PendingPlayerSkillImpact impact = session.PendingPlayerHits[i];
            if (!impact.ExecSyncSent && now >= impact.ExecSyncDueAtUtc)
            {
                impact.ExecSyncSent = true;
                if (session.SpawnedNpcs.TryGetValue(impact.TargetEntityId, out NpcRuntimeState? syncNpc) && syncNpc.CurrentHp > 0)
                {
                    outboundWriter.TryWrite(new RawPacketFrame(
                        WorldOpcodes.ZoneSkillExecSyncNotifyS2C,
                        new ZoneSkillExecSyncNotify
                        {
                            EntityId = session.EntityId,
                            Sequence = impact.CastSequence,
                            SkillHash = impact.SkillHash,
                            Target = new ZoneSkillExecTarget
                            {
                                CasterEntityId = session.EntityId,
                                TargetEntityId = syncNpc.EntityId
                            },
                            TimerMs = Math.Clamp(impact.HitTimeMs + 320, 540, 1200)
                        }.ToByteArray()));
                }
            }

            if (now < impact.DueAtUtc)
            {
                continue;
            }

            session.PendingPlayerHits.RemoveAt(i--);

            if (!session.SpawnedNpcs.TryGetValue(impact.TargetEntityId, out NpcRuntimeState? targetNpc) || targetNpc.CurrentHp <= 0)
            {
                continue;
            }

            if (!targetNpc.IsAggroed)
            {
                targetNpc.IsAggroed = true;
                targetNpc.NextMoveUtc = now;
                targetNpc.NextAttackUtc = now.AddMilliseconds(1400);
                outboundWriter.TryWrite(new RawPacketFrame(
                    WorldOpcodes.ZoneTargetSelectNotifyS2C,
                    new ZoneTargetSelectNotify
                    {
                        SourceEntityId = targetNpc.EntityId,
                        TargetEntityId = session.EntityId,
                        Mode3 = 2,
                        OwnerEntityId = 1,
                        Mode5 = 2
                    }.ToByteArray()));
                outboundWriter.TryWrite(new RawPacketFrame(
                    WorldOpcodes.ZoneTargetRelationNotifyS2C,
                    new ZoneTargetRelationNotify
                    {
                        EntityId = targetNpc.EntityId,
                        Flag2 = 2
                    }.ToByteArray()));
            }

            bool isTutorialBoss = TutorialDirector.IsTutorialBoss(session, targetNpc);
            int bossHpFloor = isTutorialBoss ? TutorialDirector.GetBossHpFloor(targetNpc) : 0;
            int appliedDamage = isTutorialBoss
                ? Math.Min(impact.RawDamage, Math.Max(0, targetNpc.CurrentHp - bossHpFloor))
                : Math.Min(impact.RawDamage, targetNpc.CurrentHp);
            targetNpc.CurrentHp = Math.Max(bossHpFloor, targetNpc.CurrentHp - appliedDamage);
            bool bossThresholdReached = isTutorialBoss && targetNpc.CurrentHp <= bossHpFloor && session.TutorialStage < 4;
            bool killedTarget = !isTutorialBoss && targetNpc.CurrentHp <= 0;

            var hitEffect = new ZoneSkillHitEffectNotify
            {
                EffectId = impact.EffectId,
                TargetEntityId = targetNpc.EntityId,
                AttackerEntityId = session.EntityId,
                CastSequence = impact.CastSequence,
                RawDamage = new ZoneStatIntValue { Value = impact.RawDamage },
                HitCount = 1,
                AppliedDamage = new ZoneStatIntValue { Value = appliedDamage },
                RemainingHp = new ZoneStatIntValue { Value = targetNpc.CurrentHp },
                ReactionFlags = impact.ReactionFlags,
                SkillHash = impact.SkillHash,
                TargetTransform = new WorldTransform
                {
                    Position = new WorldVector3 { X = targetNpc.X, Y = targetNpc.Y, Z = targetNpc.Z },
                    Heading = targetNpc.Heading
                },
                HitTimeMs = impact.HitTimeMs,
                Flag21 = 1
            };
            logger.LogDebug(
                "[SkillTiming] HitFrame Skill=0x{SkillHash:X8} Target={TargetEntityId} HitTimeMs={HitTimeMs} AppliedDamage={AppliedDamage} RemainingHp={RemainingHp}",
                impact.SkillHash,
                targetNpc.EntityId,
                impact.HitTimeMs,
                appliedDamage,
                targetNpc.CurrentHp);
            if (impact.RawDamage >= 300)
            {
                hitEffect.IsCritical = 1;
            }

            List<RawPacketFrame> impactBatch = [];
            if (impact.IsFinalHitOfCast && !impact.ExecSyncSent)
            {
                impact.ExecSyncSent = true;
                impactBatch.Add(new RawPacketFrame(
                    WorldOpcodes.ZoneSkillExecSyncNotifyS2C,
                    new ZoneSkillExecSyncNotify
                    {
                        EntityId = session.EntityId,
                        Sequence = impact.CastSequence,
                        SkillHash = impact.SkillHash,
                        Target = new ZoneSkillExecTarget
                        {
                            CasterEntityId = session.EntityId,
                            TargetEntityId = targetNpc.EntityId
                        },
                        TimerMs = Math.Clamp(impact.HitTimeMs + 320, 540, 1200)
                    }.ToByteArray()));
            }

            impactBatch.Add(new RawPacketFrame(WorldOpcodes.ZoneSkillHitEffectNotifyS2C, hitEffect.ToByteArray()));

            if (impact.IsFinalHitOfCast || killedTarget)
            {
                impactBatch.Add(new RawPacketFrame(
                    WorldOpcodes.ZoneActorStateNotifyS2C,
                    new ZoneActorStateNotify
                    {
                        StateHash = 1896908552u,
                        EntityId = session.EntityId,
                        SlotType = (uint)impact.CastSequence,
                        TargetEntityId = targetNpc.EntityId,
                        StateFlagA = targetNpc.MaxHp,
                        StateFlagB = targetNpc.CurrentHp,
                        LifeMode = 2,
                        Transform = new WorldTransform
                        {
                            Position = new WorldVector3 { X = targetNpc.X, Y = targetNpc.Y, Z = targetNpc.Z },
                            Heading = targetNpc.Heading
                        },
                        Sequence = 26,
                        ParentHash = impact.SkillHash,
                        ActorFlags = 2,
                        AnimTime = impact.HitTimeMs,
                        Flag15 = 1,
                        Flag16 = 1
                    }.ToByteArray()));

                impactBatch.Add(new RawPacketFrame(
                    WorldOpcodes.ZoneSkillCooldownNotifyS2C,
                    new ZoneSkillCooldownNotify
                    {
                        TargetEntityId = session.EntityId,
                        TriggerHash = impact.SkillHash,
                        ActionSlot3 = impact.ActionSlot3,
                        UnknownField5 = 804,
                        UnknownField7 = impact.CastSequence,
                        CasterEntityId = targetNpc.EntityId,
                        UnknownField12 = 2
                    }.ToByteArray()));
            }

            // Flush hit-frame damage, exec sync, and actor reaction atomically in one LZ4 batch with zero extra tick delay.
            outboundWriter.TryWrite(new RawPacketFrame(
                WorldOpcodes.Lz4BatchS2C,
                Lz4BlockCodec.EncodeBatchedFrames([.. impactBatch])));

            if (killedTarget)
            {
                targetNpc.HasDiedOnce = true;
                targetNpc.PendingHitAtUtc = null;
                targetNpc.IsAggroed = false;
                session.SpawnedNpcs.Remove(targetNpc.EntityId);

                bool disableTutorialRespawn = session.ZoneId == WorldPacketRouter.TutorialZoneId ||
                                              session.ZoneId == WorldPacketRouter.OpenWorldZoneId;
                if (!disableTutorialRespawn)
                {
                    targetNpc.RespawnAtUtc = now.AddSeconds(35);
                    session.RespawningNpcs.Add(targetNpc);
                }
                else
                {
                    targetNpc.RespawnAtUtc = null;
                }

                if (session.CurrentTargetEntityId == targetNpc.EntityId)
                {
                    session.CurrentTargetEntityId = 0;
                }

                if (session.PrimaryCombatNpcEntityId == targetNpc.EntityId)
                {
                    float refX = session.HasPlaintextPosition ? session.X : session.AnchorX;
                    float refY = session.HasPlaintextPosition ? session.Y : session.AnchorY;
                    session.PrimaryCombatNpcEntityId = session.SpawnedNpcs.Values
                        .Where(n => n.CurrentHp > 0 && n.IsHostile && !n.HasDiedOnce &&
                                    (((n.X - refX) * (n.X - refX)) + ((n.Y - refY) * (n.Y - refY))) <= 1200.0f * 1200.0f)
                        .OrderBy(n => ((n.X - refX) * (n.X - refX)) + ((n.Y - refY) * (n.Y - refY)))
                        .FirstOrDefault()?.EntityId ?? 0UL;
                }

                outboundWriter.TryWrite(new RawPacketFrame(
                    WorldOpcodes.ZoneNpcDeathStateNotifyS2C,
                    new ZoneNpcDeathStateNotify
                    {
                        EntityId = targetNpc.EntityId,
                        Body = new ZoneNpcDeathStateBody
                        {
                            Sub4 = new ZoneNpcDeathSub4 { Flag1 = 2 },
                            Empty5 = ByteString.Empty
                        }
                    }.ToByteArray()));
                outboundWriter.TryWrite(new RawPacketFrame(
                    WorldOpcodes.ZoneEntityRemoveNotifyS2C,
                    new ZoneEntityRemoveNotify { EntityId = targetNpc.EntityId }.ToByteArray()));
                outboundWriter.TryWrite(new RawPacketFrame(
                    WorldOpcodes.ZoneEntityDespawnNotifyS2C,
                    new ZoneEntityDespawnNotify
                    {
                        EntityId = targetNpc.EntityId,
                        Reason2 = 1,
                        Reason3 = 1
                    }.ToByteArray()));
                outboundWriter.TryWrite(new RawPacketFrame(
                    WorldOpcodes.ZoneNpcKillCreditNotifyS2C,
                    new ZoneNpcKillCreditNotify
                    {
                        TargetEntityId = targetNpc.EntityId,
                        KillerEntityId = session.EntityId,
                        CastSequence = impact.CastSequence,
                        EffectId = impact.EffectId
                    }.ToByteArray()));
                outboundWriter.TryWrite(new RawPacketFrame(
                    WorldOpcodes.ZoneTargetSelectNotifyS2C,
                    new ZoneTargetSelectNotify
                    {
                        SourceEntityId = session.EntityId,
                        TargetEntityId = 1UL,
                        Mode3 = 2,
                        OwnerEntityId = 1UL
                    }.ToByteArray()));

                // Immediately clear active cast montage (1881241310), pending hits, action lock, and input lock
                // matching retail 231357.pcapng [350..351] (0x1234443B + 0x1234444A) so WASD unlocks immediately on kill.
                session.CurrentTargetEntityId = 0;
                session.PendingPlayerHits.Clear();
                EmitCastCompletePackets(session, outboundWriter);

                if (session.ZoneId == WorldPacketRouter.TutorialZoneId)
                {
                    tutorialDirector.AdvanceOnNpcDefeated(session, targetNpc, now, outboundWriter);
                }

                logger.LogInformation(
                    "CombatAndSkillEngine: SkillHit defeated Target={Target} (Template={Template}, Seq={Seq}, Skill=0x{Skill:X8}) on session {SessionId}.",
                    targetNpc.EntityId,
                    targetNpc.NpcTemplateId,
                    impact.CastSequence,
                    impact.SkillHash,
                    session.SessionId);
            }

            if (bossThresholdReached)
            {
                EmitCastCompletePackets(session, outboundWriter);
                tutorialDirector.TriggerBossThresholdCutscene(session, targetNpc, now, outboundWriter);
                break;
            }
        }

        if (session.PendingCastEndAtUtc is { } endAt &&
            now >= endAt &&
            session.PendingPlayerHits.Count == 0)
        {
            EmitCastCompletePackets(session, outboundWriter);
        }
    }

    public static void EmitCastCompletePackets(
        WorldSessionState session,
        ChannelWriter<RawPacketFrame> outboundWriter)
    {
        uint activeAutoBaseId = session.ActiveWeaponSlot == 1
            ? EquipmentAndWeaponHandler.SecondaryAutoBaseId
            : EquipmentAndWeaponHandler.GreatswordAutoBaseId;
        session.PendingCastEndAtUtc = null;
        session.ActionLockUntilUtc = DateTimeOffset.MinValue;
        session.InCombatStance = false;

        if (session.ActiveCastMontageSeq > 0)
        {
            int montageSeq = session.ActiveCastMontageSeq;
            uint montageSlotType = session.ActiveCastMontageSlotType > 0 ? session.ActiveCastMontageSlotType : 44u;
            session.ActiveCastMontageSeq = 0;
            session.ActiveCastMontageSlotType = 0;
            outboundWriter.TryWrite(new RawPacketFrame(
                WorldOpcodes.ZoneActorStateRemoveNotifyS2C,
                new ZoneActorStateRemoveNotify
                {
                    StateHash = 1881241310u,
                    EntityId = session.EntityId,
                    SlotType = montageSlotType,
                    TargetEntityId = session.EntityId,
                    Sequence = montageSeq,
                    Flag6 = 1
                }.ToByteArray()));
        }

        // Verified 231357.pcapng [350..351], [897..898], [1155..1156]:
        // Flag2=0 (omitted) on 0x1234443B and 0x1234444A clears UE4's "Skill pending" state cleanly.
        outboundWriter.TryWrite(new RawPacketFrame(
            WorldOpcodes.ZoneSkillInstanceEndNotifyS2C,
            new ZoneSkillInstanceEndNotify { InstanceHash = activeAutoBaseId, Flag2 = 0 }.ToByteArray()));
        outboundWriter.TryWrite(new RawPacketFrame(
            WorldOpcodes.ZoneSkillCastEndNotifyS2C,
            new ZoneSkillCastEndNotify { EntityId = session.EntityId, Flag2 = 0 }.ToByteArray()));
        outboundWriter.TryWrite(new RawPacketFrame(
            WorldOpcodes.ZoneInputControlNotifyS2C,
            new ZoneInputControlNotify { UnknownField2 = 1 }.ToByteArray()));
    }
}

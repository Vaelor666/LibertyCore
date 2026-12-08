using System.Reflection;
using System.Threading.Channels;
using Google.Protobuf;
using LibertyCore.Shared.Ipc;
using LibertyCore.Shared.Packets;
using LibertyCore.Shared.Protocol;
using LibertyCore.Shared.World;
using LibertyCore.World.Configuration;
using LibertyCore.World.Networking;
using LibertyCore.World.Simulation;
using LibertyCore.World.Spatial;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LibertyCore.World.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    public static async Task<int> Main(string[] args)
    {
        string repoRoot = FindRepoRoot();
        string pcapPath = Path.Combine(repoRoot, "captures", "tcp_10000-11000-11003_live_20261205_231357.pcapng");
        string floorGridPath = Path.Combine(repoRoot, "tools", "data", "nav_zone_20212.json");

        if (args.Length >= 3 && string.Equals(args[0], "--dump-range", StringComparison.OrdinalIgnoreCase))
        {
            int fromSeq = int.Parse(args[1]);
            int toSeq = int.Parse(args[2]);
            IReadOnlyList<CapturedWorldFrame> all = PcapNgWorldStreamReader.ReadPort11000Frames(pcapPath);
            foreach (CapturedWorldFrame f in all.Where(x => x.SequenceIndex >= fromSeq && x.SequenceIndex <= toSeq))
            {
                string hex = f.Payload.Length <= 24 ? Convert.ToHexString(f.Payload) : Convert.ToHexString(f.Payload.AsSpan(0, 24)) + "...";
                Console.WriteLine($"  [{f.SequenceIndex,4}] t={f.TimestampMs,12:F1} {f.Direction,-3} 0x{f.Opcode:X8} ({f.Payload.Length,3}B) {hex}");
            }
            return 0;
        }

        if (args.Contains("--diff-skillset", StringComparer.OrdinalIgnoreCase))
        {
            await DiffRetailSkillSetAsync(pcapPath);
            return 0;
        }

        if (args.Contains("--dump-timing", StringComparer.OrdinalIgnoreCase))
        {
            DumpRetailPcapTiming(pcapPath);
            return 0;
        }

        if (args.Contains("--export-spawns", StringComparer.OrdinalIgnoreCase))
        {
            ExportRetailSpawnsJson(repoRoot, pcapPath);
            return 0;
        }

        Console.WriteLine("======================================================================");
        Console.WriteLine(" LibertyCore.World Automated PCAP Parity Audit & Tutorial Replay Suite");
        Console.WriteLine("======================================================================");

        await RunTestAsync("1. Full 591-Frame PCAP Chronological Replay & Opcode Parity Audit", async () =>
        {
            Assert(File.Exists(pcapPath), $"Live capture missing: {pcapPath}");
            PcapAuditSummary audit = await PcapParityAuditor.RunFullPcapReplayAsync(pcapPath);
            Console.WriteLine($"   Captured: {audit.TotalCapturedFrames} frames ({audit.CapturedC2SCount} C2S / {audit.UniqueC2SOpcodes} unique, {audit.CapturedS2CCount} S2C / {audit.UniqueS2COpcodes} unique)");
            Console.WriteLine($"   Emitted : {audit.EmittedS2CCount} unpacked S2C frames ({audit.UniqueEmittedS2COpcodes} unique opcodes)");
            Console.WriteLine($"   Unhandled C2S opcodes: {audit.UnhandledC2SOpcodes.Count}");
            Console.WriteLine($"   Missing critical S2C milestones: {audit.MissingCriticalS2CMilestones.Count}");

            Assert(audit.CapturedC2SCount == 591, $"Expected 591 C2S frames, got {audit.CapturedC2SCount}");
            Assert(audit.UniqueC2SOpcodes == 56, $"Expected 56 unique C2S opcodes, got {audit.UniqueC2SOpcodes}");
            Assert(audit.UnhandledC2SOpcodes.Count == 0,
                $"Unhandled C2S opcodes: {string.Join(", ", audit.UnhandledC2SOpcodes.Select(x => $"0x{x:X8}"))}");
            Assert(audit.MissingCriticalS2CMilestones.Count == 0,
                $"Missing S2C milestones: {string.Join(", ", audit.MissingCriticalS2CMilestones)}");
        });

        await RunTestAsync("2. Combat Lifecycle, Precision Dash, Q Defense Block & Skill-Pending Clear", async () =>
        {
            (WorldPacketRouter router, WorldSimulationEngine sim, WorldSessionState session, Channel<RawPacketFrame> outbound, _) =
                await CreateEnteredTutorialSessionAsync();

            // Place player near first tutorial mob so melee/ranged skills are in range
            NpcRuntimeState firstMob = session.SpawnedNpcs.Values.First(n => n.NpcTemplateId == 2020018);
            session.X = firstMob.X - 180.0f;
            session.Y = firstMob.Y;
            session.Z = firstMob.Z;
            session.HasPlaintextPosition = true;
            session.CurrentTargetEntityId = firstMob.EntityId;

            // Verify 54B 0x12344473 LMB basic attack costs 0 MP and does NOT block immediate 53B RMB on GlobalCooldown
            int mpBeforeBasic = session.CurrentMp;
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneActionOrSkillCastC2S, new byte[54]), outbound.Writer, CancellationToken.None);
            IReadOnlyList<RawPacketFrame> basicFrames = DrainUnpacked(outbound);
            Assert(basicFrames.Any(f => f.Opcode == WorldOpcodes.ZoneEntityCombatStateNotifyS2C), "54B 0x12344473 must execute 0-MP LMB basic attack");
            Assert(session.CurrentMp == mpBeforeBasic, $"LMB basic attack must cost 0 MP (before={mpBeforeBasic}, after={session.CurrentMp})");

            // Immediate follow-up 6B 0x12344457 (<450ms) must be treated as phase ack (no duplicate cast / no MP deduction)
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneSkillTriggerC2S, new byte[6]), outbound.Writer, CancellationToken.None);
            Assert(DrainUnpacked(outbound).Count == 0, "Paired 6B 0x12344457 (<450ms) must not emit duplicate cast");

            // Enter the 200ms input-buffer tail of the LMB swing, then cast RMB Valiant Brawl (53B) -> must NOT be rejected by GlobalCooldown
            session.ActionLockUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(150);
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneActionOrSkillCastC2S, new byte[53]), outbound.Writer, CancellationToken.None);
            IReadOnlyList<RawPacketFrame> rmbFrames = DrainUnpacked(outbound);
            Assert(rmbFrames.Any(f => f.Opcode == WorldOpcodes.ZoneEntityCombatStateNotifyS2C), "RMB cast must emit 0x12344474");
            ZoneEntityCombatStateNotify castStart = ZoneEntityCombatStateNotify.Parser.ParseFrom(
                rmbFrames.First(f => f.Opcode == WorldOpcodes.ZoneEntityCombatStateNotifyS2C).Payload.Span);
            Assert(castStart.Transform is not null && castStart.PositionOnly is not null,
                "0x12344474 must include non-zero #7 Transform and #8 PositionOnly");
            Assert(castStart.StateHash == 1912351328u, $"Primary RMB must execute Valiant Brawl (1912351328u), got {castStart.StateHash}");
            RawPacketFrame? cdFrame = rmbFrames.FirstOrDefault(f => f.Opcode == WorldOpcodes.ZoneFeatureUnlockNotifyS2C);
            Assert(cdFrame is not null, "Active skill cast must immediately emit 0x12346F72 radial hotbar cooldown");
            ZoneTutorialFeatureUnlockNotify cdNotify = ZoneTutorialFeatureUnlockNotify.Parser.ParseFrom(cdFrame!.Value.Payload.Span);
            Assert(cdNotify.Entries.Any(e => e.FeatureId == 120 && e.DurationMs > 0 && e.RemainingMs > 0),
                "RMB Valiant Brawl must emit 0x12346F72 cooldown for FeatureId=120 with positive DurationMs/RemainingMs");

            // Step simulation past cast duration -> verify SkillCastEnd (Flag2=0) clears "Skill pending"
            InvokeStepPendingPlayerHits(sim, session, outbound.Writer, DateTimeOffset.UtcNow.AddSeconds(3));
            IReadOnlyList<RawPacketFrame> endFrames = DrainUnpacked(outbound);
            RawPacketFrame? castEndFrame = endFrames.LastOrDefault(f => f.Opcode == WorldOpcodes.ZoneSkillCastEndNotifyS2C);
            RawPacketFrame? instEndFrame = endFrames.LastOrDefault(f => f.Opcode == WorldOpcodes.ZoneSkillInstanceEndNotifyS2C);
            Assert(castEndFrame is not null && instEndFrame is not null, "Must emit 0x1234444A + 0x1234443B cast-clear packets");
            Assert(ZoneSkillCastEndNotify.Parser.ParseFrom(castEndFrame!.Value.Payload.Span).Flag2 == 0, "0x1234444A Flag2 must be 0 to clear Skill pending");
            Assert(ZoneSkillInstanceEndNotify.Parser.ParseFrom(instEndFrame!.Value.Payload.Span).Flag2 == 0, "0x1234443B Flag2 must be 0 to clear Skill pending");

            // Verify Gate 1 secondary weapon lock: Y weapon swap & 57B skill casts MUST keep ActiveWeaponSlot=0 (Greatsword) while TutorialStage < 2
            session.TutorialStage = 0;
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneWeaponSwapRequestC2S, ReadOnlyMemory<byte>.Empty), outbound.Writer, CancellationToken.None);
            Assert(session.ActiveWeaponSlot == 0, "Gate 1 (TutorialStage < 2) must keep ActiveWeaponSlot locked to 0 (Greatsword)");
            DrainUnpacked(outbound);

            // Unlock Stage 2 (45_Tutorial_FI_WeaponSwap_00), then swap to Longbow (ActiveWeaponSlot=1) -> verify compact 10-entry 0x12346878, preserved cooldowns, & Q unlocked
            session.TutorialStage = 2;
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneWeaponSwapRequestC2S, ReadOnlyMemory<byte>.Empty), outbound.Writer, CancellationToken.None);
            Assert(session.ActiveWeaponSlot == 1, "WeaponSwap must switch to ActiveWeaponSlot=1 (Longbow) once TutorialStage >= 2");
            IReadOnlyList<RawPacketFrame> swapFrames = DrainUnpacked(outbound);
            ZoneActiveSkillBarNotify swapBar = ZoneActiveSkillBarNotify.Parser.ParseFrom(
                swapFrames.First(f => f.Opcode == WorldOpcodes.ZoneActiveSkillBarNotifyS2C).Payload.Span);
            Assert(swapBar.Entries.Count == 10, $"WeaponSwap 0x12346878 must send compact 10-entry hotbar (got {swapBar.Entries.Count})");
            ZoneActiveSkillEntry? gsDefenseEntry = swapBar.Entries.FirstOrDefault(e => e.SkillId == 1926432504u);
            Assert(gsDefenseEntry is not null && gsDefenseEntry.UnknownField6 == 0,
                "Bound Q defense skill (1926432504u) must have UnknownField6=0 on Longbow so UE4 never shows weapon-mismatch error");
            ZoneTutorialFeatureUnlockNotify swapCd = ZoneTutorialFeatureUnlockNotify.Parser.ParseFrom(
                swapFrames.First(f => f.Opcode == WorldOpcodes.ZoneFeatureUnlockNotifyS2C).Payload.Span);
            Assert(swapCd.Entries.Any(e => e.FeatureId == 120 && e.RemainingMs > 0),
                "WeaponSwap 0x12346F72 must preserve active hotbar cooldowns instead of zeroing them");

            int stamBefore = session.CurrentStamina;
            float preBlockX = session.X;
            float preBlockY = session.Y;
            float preBlockZ = session.Z;
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneActionOrSkillCastC2S, new byte[70]), outbound.Writer, CancellationToken.None);
            IReadOnlyList<RawPacketFrame> blockFrames = DrainUnpacked(outbound);
            Assert(session.ActiveWeaponSlot == 0, "Casting Greatsword Q Iron Point Parry from Longbow must auto-swap ActiveWeaponSlot -> 0");
            Assert(session.CurrentStamina == stamBefore - 60, $"Q block must consume 60 stamina ({stamBefore} -> {session.CurrentStamina})");
            Assert(MathF.Abs(session.X - preBlockX) < 0.01f && MathF.Abs(session.Y - preBlockY) < 0.01f && MathF.Abs(session.Z - preBlockZ) < 0.01f,
                "Stationary Q defense block must NEVER translate player (X, Y, Z) coordinates");
            RawPacketFrame qCastRaw = blockFrames.First(f => f.Opcode == WorldOpcodes.ZoneEntityCombatStateNotifyS2C);
            ZoneEntityCombatStateNotify qCast = ZoneEntityCombatStateNotify.Parser.ParseFrom(qCastRaw.Payload.Span);
            Assert(qCast.StateHash == 1936926228u && qCast.DashMotion is null,
                "Q block must emit 0x12344474 with StateHash=1936926228u and null DashMotion");
            Assert(MathF.Abs(qCast.PositionOnly.Position.X - qCast.Transform.Position.X) < 0.01f &&
                   MathF.Abs(qCast.PositionOnly.Position.Y - qCast.Transform.Position.Y) < 0.01f,
                "Stationary Q block PositionOnly (#8) must equal Transform (#7) with zero offset");
        });

        await RunTestAsync("3. NPC Physics, Floor Z-Clamping & 5-State AI (No Teleports / No Z-Clipping)", async () =>
        {
            Assert(File.Exists(floorGridPath), $"Floor grid missing: {floorGridPath}");
            var grid = FloorElevationGrid.LoadFromDisk(floorGridPath);
            Assert(grid.TotalCellCount > 100, $"Expected >100 floor cells in zone_20212_floor.json, got {grid.TotalCellCount}");

            (_, WorldSimulationEngine sim, WorldSessionState session, Channel<RawPacketFrame> outbound, _) =
                await CreateEnteredTutorialSessionAsync();

            NpcRuntimeState mob = session.SpawnedNpcs.Values.First(n => n.NpcTemplateId == 2020018);
            session.X = mob.X + 600.0f;
            session.Y = mob.Y;
            session.Z = mob.Z;
            session.HasPlaintextPosition = true;
            mob.IsAggroed = true;
            mob.AiState = NpcAiState.Chase;

            float prevX = mob.X;
            float prevY = mob.Y;
            float prevZ = mob.Z;
            DateTimeOffset t = DateTimeOffset.UtcNow;
            for (int step = 0; step < 8; step++)
            {
                t = t.AddMilliseconds(260);
                InvokeStepTutorialNpcAi(sim, session, outbound.Writer, t);
                float moved2D = MathF.Sqrt(((mob.X - prevX) * (mob.X - prevX)) + ((mob.Y - prevY) * (mob.Y - prevY)));
                float movedZ = MathF.Abs(mob.Z - prevZ);
                Assert(moved2D <= 320.0f, $"NPC step {step} teleported {moved2D:F1}cm (>320cm)");
                Assert(movedZ <= 250.0f, $"NPC step {step} Z-snapped {movedZ:F1}cm (>250cm)");
                prevX = mob.X;
                prevY = mob.Y;
                prevZ = mob.Z;
            }

            IReadOnlyList<RawPacketFrame> aiFrames = DrainUnpacked(outbound);
            Assert(aiFrames.Any(f => f.Opcode == WorldOpcodes.ZoneNpcMoveToNotifyS2C), "Chasing NPC must emit 0x12347A53 smooth move packets");

            // Regression check: NPC melee attack cadence must enforce wind-up + post-swing recovery (>= 2200ms), never rapid-firing every tick.
            session.X = mob.X + 150.0f;
            session.Y = mob.Y;
            session.Z = mob.Z;
            mob.AiState = NpcAiState.Attack;
            mob.NextAttackUtc = t;
            int npcAttackCastCount = 0;
            bool sawAtomicHitAndHpBatch = false;
            for (int tick = 0; tick < 16; tick++) // 4.0 seconds total (16 x 250ms)
            {
                t = t.AddMilliseconds(250);
                InvokeStepTutorialNpcAi(sim, session, outbound.Writer, t);
                List<RawPacketFrame> rawTickFrames = [];
                while (outbound.Reader.TryRead(out RawPacketFrame rf))
                {
                    rawTickFrames.Add(rf);
                }

                foreach (RawPacketFrame rf in rawTickFrames)
                {
                    if (rf.Opcode == WorldOpcodes.Lz4BatchS2C)
                    {
                        IReadOnlyList<RawPacketFrame> batchSub = PcapNgWorldStreamReader.UnpackOutboundFrames([rf]);
                        if (batchSub.Any(s => s.Opcode == WorldOpcodes.ZoneSkillHitEffectNotifyS2C) &&
                            batchSub.Any(s => s.Opcode == WorldOpcodes.ZonePlayerStatsUpdateS2C))
                        {
                            sawAtomicHitAndHpBatch = true;
                        }
                    }
                }

                IReadOnlyList<RawPacketFrame> tickFrames = PcapNgWorldStreamReader.UnpackOutboundFrames(rawTickFrames);
                npcAttackCastCount += tickFrames.Count(f => f.Opcode == WorldOpcodes.ZoneEntityCombatStateNotifyS2C);
            }

            Assert(npcAttackCastCount is >= 1 and <= 2,
                $"NPC attack cadence over 4.0s must be 1-2 swings with post-swing recovery (got {npcAttackCastCount})");
            Assert(sawAtomicHitAndHpBatch,
                "NPC hit impact must flush 0x12344A7F damage and 0x12346E77 player HP update atomically in the same LZ4 batch");

            // Regression check: Precision Dash off-map wall clamping via FloorElevationGrid (<= 150cm from walkable node)
            bool dashedOffMap = grid.TryClampDashPath(20202u, -856133.625f, 630478.1875f, -51117.0f, -999999.0f, 999999.0f, 150.0f,
                out float clampedX, out float clampedY, out _);
            Assert(!dashedOffMap || MathF.Sqrt(((clampedX - (-856133.625f)) * (clampedX - (-856133.625f))) + ((clampedY - 630478.1875f) * (clampedY - 630478.1875f))) < 5000.0f,
                "FloorElevationGrid.TryClampDashPath must stop Precision Dash before leaving walkable cave floor nodes");

            // Regression check: Corridor Z-gating (|npc.Z - player.Z| > 250cm must deal 0 phantom damage)
            int hpBeforeZTest = session.CurrentHp;
            session.Z = mob.Z + 400.0f;
            mob.PendingHitAtUtc = t;
            mob.NextAttackUtc = t;
            t = t.AddMilliseconds(250);
            InvokeStepTutorialNpcAi(sim, session, outbound.Writer, t);
            Assert(session.CurrentHp == hpBeforeZTest,
                $"Monster >250cm vertically away must deal 0 phantom damage (HP {hpBeforeZTest} -> {session.CurrentHp})");
        });

        await RunTestAsync("4. Tutorial Props, Grapple Hook & Shift Dash Morph (Low-Profile Capsule)", async () =>
        {
            (WorldPacketRouter router, _, WorldSessionState session, Channel<RawPacketFrame> outbound, _) =
                await CreateEnteredTutorialSessionAsync();

            // Grapple hook (0x12344443 -> 0x12344444)
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneGrappleCastC2S, new byte[4]), outbound.Writer, CancellationToken.None);
            IReadOnlyList<RawPacketFrame> grappleFrames = DrainUnpacked(outbound);
            Assert(grappleFrames.Any(f => f.Opcode == WorldOpcodes.ZoneGrappleCastAckS2C), "Grapple must emit 0x12344444 ack");

            // Shift Dash Morph activate (0x1234444F -> 0x12344440 + 0x12346FD7 + 0x12346F36 morph_id=1000202)
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneMorphActivateC2S, new byte[4]), outbound.Writer, CancellationToken.None);
            IReadOnlyList<RawPacketFrame> morphOn = DrainUnpacked(outbound);
            Assert(session.IsMorphed && session.ActiveMorphId == 1000202u, "Shift must set IsMorphed=true and ActiveMorphId=1000202u");
            Assert(morphOn.Any(f => f.Opcode == WorldOpcodes.ZoneMorphActivateAckS2C), "Must emit 0x12344440");
            Assert(morphOn.Any(f => f.Opcode == WorldOpcodes.ZoneMorphTransformNotifyS2C &&
                                    ZoneMorphTransformNotify.Parser.ParseFrom(f.Payload.Span).MorphId == 1000202u),
                "Must emit 0x12346F36 with MorphId=1000202u");

            // Cancel Dash Morph (0x12344441 -> 0x12346F36 morph_id=2)
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneMorphCancelC2S, new byte[4]), outbound.Writer, CancellationToken.None);
            IReadOnlyList<RawPacketFrame> morphOff = DrainUnpacked(outbound);
            Assert(!session.IsMorphed, "Cancel morph must clear IsMorphed=false");
            Assert(morphOff.Any(f => f.Opcode == WorldOpcodes.ZoneMorphTransformNotifyS2C &&
                                     ZoneMorphTransformNotify.Parser.ParseFrom(f.Payload.Span).MorphId == 2u),
                "Cancel morph must emit 0x12346F36 with MorphId=2u");
        });

        await RunTestAsync("5. Final Boss HP Floor (24/2600 ~1%), SNR_FI_CS_20_MeetYan & 20202->20212 Teleport", async () =>
        {
            (WorldPacketRouter router, WorldSimulationEngine sim, WorldSessionState session, Channel<RawPacketFrame> outbound, InMemoryCharacterRepository charRepo) =
                await CreateEnteredTutorialSessionAsync();

            NpcRuntimeState boss = session.SpawnedNpcs.Values.First(n => n.NpcTemplateId == 2020016);
            boss.CurrentHp = 150;
            boss.MaxHp = 2600;
            boss.IsAggroed = true;
            session.CurrentTargetEntityId = boss.EntityId;
            session.PendingPlayerHits.Add(new PendingPlayerSkillImpact
            {
                ExecSyncDueAtUtc = DateTimeOffset.UtcNow.AddMilliseconds(-20),
                TargetEntityId = boss.EntityId,
                DueAtUtc = DateTimeOffset.UtcNow.AddMilliseconds(-10),
                CastSequence = 200,
                ActionSlot3 = 100,
                SkillHash = 1912351328u,
                EffectId = 1910778464u,
                RawDamage = 999,
                HitTimeMs = 150,
                ReactionFlags = 1,
                CooldownFeatureId = 0,
                IsFinalHitOfCast = true
            });

            InvokeStepPendingPlayerHits(sim, session, outbound.Writer, DateTimeOffset.UtcNow);
            IReadOnlyList<RawPacketFrame> bossFrames = DrainUnpacked(outbound);

            Assert(boss.CurrentHp == 26 || boss.CurrentHp == 24, $"Boss HP must clamp at floor (~1%, got {boss.CurrentHp})");
            Assert(!bossFrames.Any(f => f.Opcode == WorldOpcodes.ZoneNpcDeathStateNotifyS2C), "Tutorial boss must NEVER emit death packet 0x12346F6D");
            Assert(session.ActiveCutsceneName == "SNR_FI_CS_20_MeetYan", $"Expected SNR_FI_CS_20_MeetYan, got '{session.ActiveCutsceneName}'");
            Assert(bossFrames.Any(f => f.Opcode == WorldOpcodes.ZoneCutsceneStartNotifyS2C &&
                                       ZoneCutsceneStartNotify.Parser.ParseFrom(f.Payload.Span).Body?.CutsceneName == "SNR_FI_CS_20_MeetYan"),
                "Boss threshold must emit 0x12346F9E SNR_FI_CS_20_MeetYan");
            Assert(bossFrames.Any(f => f.Opcode == WorldOpcodes.ZoneCameraTriggerNotifyS2C &&
                                       ZoneCameraTriggerNotify.Parser.ParseFrom(f.Payload.Span).TriggerName == "Cam_Trigger_Codex0_008_A"),
                "Boss threshold must emit Cam_Trigger_Codex0_008_A");

            // Client finishes/skips SNR_FI_CS_20_MeetYan (C2S 0x12346F6A) -> persists & teleports to 20212
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneCutsceneFinishC2S, new byte[24]), outbound.Writer, CancellationToken.None);
            IReadOnlyList<RawPacketFrame> tpFrames = DrainUnpacked(outbound);
            Assert(session.ZoneId == 20212u, $"Expected ZoneId=20212 after boss cutscene, got {session.ZoneId}");
            Assert(charRepo.SavedPositions.Any(p => p.ZoneId == 20212 && MathF.Abs(p.X - (-881360.25f)) < 1.0f),
                "Must persist open-world 20212 destination (-881360.25, 617221.8125, -43119.6172) to PostgreSQL");
            RawPacketFrame? mapEnterFrame = tpFrames.LastOrDefault(f => f.Opcode == WorldOpcodes.ZoneMapEnterNotifyS2C);
            Assert(mapEnterFrame is not null, "Must emit 0x12347A7D teleport to 20212");
            ZoneMapEnterNotify mapEnter = ZoneMapEnterNotify.Parser.ParseFrom(mapEnterFrame!.Value.Payload.Span);
            Assert(mapEnter.ZoneId == 20212u && mapEnter.Heading == 109590u,
                $"Expected 0x12347A7D ZoneId=20212 Heading=109590, got ZoneId={mapEnter.ZoneId} Heading={mapEnter.Heading}");
        });

        await RunTestAsync("6. Retail PCAP AttackSpeed Stat Encoding, LMB Combo-Chain & Animation Lock Parity", async () =>
        {
            // 1. Compare emitted 0x12347F79 #47 AttackSpeed/ActionSpeed/MoveSpeed stats directly against retail 231357.pcapng
            IReadOnlyList<CapturedWorldFrame> retailFrames = PcapNgWorldStreamReader.ReadPort11000Frames(pcapPath);
            CapturedWorldFrame retailEnterFrame = retailFrames.First(f => f.Direction == PacketDirection.S2C && f.Opcode == WorldOpcodes.ZonePlayerLoadResponseS2C);
            ZonePlayerLoadResponse retailEnter = ZonePlayerLoadResponse.Parser.ParseFrom(retailEnterFrame.Payload);
            ZoneStatEntry retailAtkSpeed = retailEnter.Stats.Entries.First(e => e.StatId == 10);
            ZoneStatEntry retailWeaponRating = retailEnter.Stats.Entries.First(e => e.StatId == 12);
            ZoneStatEntry retailMoveSpeed = retailEnter.Stats.Entries.First(e => e.StatId == 282);

            var charRepo = new InMemoryCharacterRepository();
            var gameData = new InMemoryGameDataRepository();
            var cmdChannel = new WorldCommandChannel();
            var router = new WorldPacketRouter(NullLogger<WorldPacketRouter>.Instance, charRepo, cmdChannel, gameData);
            var outbound = Channel.CreateUnbounded<RawPacketFrame>();
            var session = new WorldSessionState(Guid.NewGuid(), 11000);
            byte[] enterReq = new ZoneEnterRequest
            {
                SessionLabel = "Vaelor",
                Ticket = new GateWorldTransferTicket { TransferTicket = "test-ticket" }
            }.ToByteArray();
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneEnterRequestC2S, enterReq), outbound.Writer, CancellationToken.None);
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneMapEnterAckC2S, ReadOnlyMemory<byte>.Empty), outbound.Writer, CancellationToken.None);
            IReadOnlyList<RawPacketFrame> enterFrames = DrainUnpacked(outbound);
            RawPacketFrame localEnterFrame = enterFrames.First(f => f.Opcode == WorldOpcodes.ZonePlayerLoadResponseS2C);
            ZonePlayerLoadResponse localEnter = ZonePlayerLoadResponse.Parser.ParseFrom(localEnterFrame.Payload.Span);
            ZoneStatEntry localAtkSpeed = localEnter.Stats.Entries.First(e => e.StatId == 10);
            ZoneStatEntry localWeaponRating = localEnter.Stats.Entries.First(e => e.StatId == 12);
            ZoneStatEntry localMoveSpeed = localEnter.Stats.Entries.First(e => e.StatId == 282);

            Assert(localAtkSpeed.TotalValue == retailAtkSpeed.TotalValue && localAtkSpeed.BonusA == retailAtkSpeed.BonusA,
                $"AttackSpeed StatId=10 mismatch: local=({localAtkSpeed.BonusA}/{localAtkSpeed.TotalValue}), retail=({retailAtkSpeed.BonusA}/{retailAtkSpeed.TotalValue})");
            Assert(localWeaponRating.TotalValue == retailWeaponRating.TotalValue,
                $"AttackSpeed rating StatId=12 mismatch: local={localWeaponRating.TotalValue}, retail={retailWeaponRating.TotalValue}");
            Assert(localMoveSpeed.TotalValue == retailMoveSpeed.TotalValue,
                $"MoveSpeed StatId=282 mismatch: local={localMoveSpeed.TotalValue}, retail={retailMoveSpeed.TotalValue}");

            // 2. Verify sequential Greatsword LMB combo chain (0 -> 1 -> 2 -> 3 -> 0) and strict animation lock
            (WorldPacketRouter combatRouter, WorldSimulationEngine sim, WorldSessionState combatSession, Channel<RawPacketFrame> combatOut, _) =
                await CreateEnteredTutorialSessionAsync();
            NpcRuntimeState mob = combatSession.SpawnedNpcs.Values.First(n => n.NpcTemplateId == 2020018);
            combatSession.X = mob.X - 180.0f;
            combatSession.Y = mob.Y;
            combatSession.Z = mob.Z;
            combatSession.HasPlaintextPosition = true;
            combatSession.CurrentTargetEntityId = mob.EntityId;
            mob.MaxHp = 50000;
            mob.CurrentHp = 50000;

            uint[] expectedCombo = [1895908316u, 1896825994u, 1896694938u, 1897088176u, 1895908316u];
            for (int step = 0; step < expectedCombo.Length; step++)
            {
                await combatRouter.HandleFrameAsync(combatSession, new RawPacketFrame(WorldOpcodes.ZoneActionOrSkillCastC2S, new byte[54]), combatOut.Writer, CancellationToken.None);
                IReadOnlyList<RawPacketFrame> castFrames = DrainUnpacked(combatOut);
                RawPacketFrame? castStartFrame = castFrames.FirstOrDefault(f => f.Opcode == WorldOpcodes.ZoneEntityCombatStateNotifyS2C);
                Assert(castStartFrame is not null, $"LMB combo step {step} must emit 0x12344474");
                ZoneEntityCombatStateNotify castStart = ZoneEntityCombatStateNotify.Parser.ParseFrom(castStartFrame!.Value.Payload.Span);
                Assert(castStart.StateHash == expectedCombo[step], $"Combo step {step}: expected 0x{expectedCombo[step]:X8}, got 0x{castStart.StateHash:X8}");
                Assert(castStart.TimerB == retailAtkSpeed.TotalValue, $"0x12344474 TimerB ({castStart.TimerB}) must match retail StatId=10 ({retailAtkSpeed.TotalValue})");
                Assert(castStart.AliveFlag == 0, "Normal LMB cast must have AliveFlag=0");

                // Rapid spam click immediately during active animation lock must be ignored (no new 0x12344474 and no premature 0x1234444A cancel)
                await combatRouter.HandleFrameAsync(combatSession, new RawPacketFrame(WorldOpcodes.ZoneActionOrSkillCastC2S, new byte[54]), combatOut.Writer, CancellationToken.None);
                await combatRouter.HandleFrameAsync(combatSession, new RawPacketFrame(WorldOpcodes.ZoneActionOrSkillCastC2S, new byte[53]), combatOut.Writer, CancellationToken.None);
                IReadOnlyList<RawPacketFrame> spamFrames = DrainUnpacked(combatOut);
                Assert(spamFrames.Count == 0, $"Spam clicks during active animation lock must emit 0 frames (got {spamFrames.Count})");

                // Advance into the 200ms input-buffer tail at the end of the swing
                combatSession.ActionLockUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(WorldPacketRouter.ActionLockInputBufferMs - 50);
            }

            // 3. Verify idle pause (> ComboResetIdleMs) resets ComboIndex back to 0 (1895908316)
            combatSession.ActionLockUntilUtc = DateTimeOffset.MinValue;
            combatSession.LastAutoAttackUtc = DateTimeOffset.UtcNow.AddMilliseconds(-(WorldPacketRouter.ComboResetIdleMs + 200));
            await combatRouter.HandleFrameAsync(combatSession, new RawPacketFrame(WorldOpcodes.ZoneActionOrSkillCastC2S, new byte[54]), combatOut.Writer, CancellationToken.None);
            IReadOnlyList<RawPacketFrame> resetFrames = DrainUnpacked(combatOut);
            ZoneEntityCombatStateNotify resetCast = ZoneEntityCombatStateNotify.Parser.ParseFrom(
                resetFrames.First(f => f.Opcode == WorldOpcodes.ZoneEntityCombatStateNotifyS2C).Payload.Span);
            Assert(resetCast.StateHash == 1895908316u, $"Idle combo reset must restart at Hit 0 (1895908316u), got {resetCast.StateHash}");

            // 4. Verify skill-end (0x1234444A) only fires once simulation reaches PendingCastEndAtUtc
            InvokeStepPendingPlayerHits(sim, combatSession, combatOut.Writer, DateTimeOffset.UtcNow.AddMilliseconds(300));
            Assert(!DrainUnpacked(combatOut).Any(f => f.Opcode == WorldOpcodes.ZoneSkillCastEndNotifyS2C),
                "0x1234444A skill-end must NOT fire before animation duration completes");
            InvokeStepPendingPlayerHits(sim, combatSession, combatOut.Writer, DateTimeOffset.UtcNow.AddMilliseconds(1200));
            Assert(DrainUnpacked(combatOut).Any(f => f.Opcode == WorldOpcodes.ZoneSkillCastEndNotifyS2C),
                "0x1234444A skill-end must fire once PendingCastEndAtUtc expires");
        });

        await RunTestAsync("7. Tutorial Entry WASD Unlock, No-Snapback Move & 0x12346878 LMB Slot Ordering", async () =>
        {
            var charRepo = new InMemoryCharacterRepository();
            var gameData = new InMemoryGameDataRepository();
            var cmdChannel = new WorldCommandChannel();
            var router = new WorldPacketRouter(NullLogger<WorldPacketRouter>.Instance, charRepo, cmdChannel, gameData);
            var session = new WorldSessionState(Guid.NewGuid(), 11000);
            var outbound = Channel.CreateUnbounded<RawPacketFrame>();

            byte[] enterReq = new ZoneEnterRequest
            {
                SessionLabel = "Vaelor",
                Ticket = new GateWorldTransferTicket { TransferTicket = "test-ticket" }
            }.ToByteArray();
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneEnterRequestC2S, enterReq), outbound.Writer, CancellationToken.None);
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneMapEnterAckC2S, ReadOnlyMemory<byte>.Empty), outbound.Writer, CancellationToken.None);
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneMapLoadedAckC2S, ReadOnlyMemory<byte>.Empty), outbound.Writer, CancellationToken.None);
            DrainUnpacked(outbound);

            // 1. Intro cutscene finish must immediately unlock WASD (2_Tutorial_FI_Move_00 + InputControl #2=1 + PlayerUnlockPos)
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneCutsceneFinishC2S, new byte[24]), outbound.Writer, CancellationToken.None);
            IReadOnlyList<RawPacketFrame> unlockFrames = DrainUnpacked(outbound);
            Assert(unlockFrames.Any(f => f.Opcode == WorldOpcodes.ZonePlayerUnlockPosNotifyS2C),
                "Tutorial entry must emit 0x12347A3B ZonePlayerUnlockPosNotifyS2C");
            Assert(unlockFrames.Any(f => f.Opcode == WorldOpcodes.ZoneInputControlNotifyS2C &&
                                         ZoneInputControlNotify.Parser.ParseFrom(f.Payload.Span).UnknownField2 == 1),
                "Tutorial entry must emit 0x12346F66 ZoneInputControlNotify { UnknownField2 = 1 }");
            Assert(unlockFrames.Any(f => f.Opcode == WorldOpcodes.ZoneTutorialStepNotifyS2C &&
                                         ZoneTutorialStepNotify.Parser.ParseFrom(f.Payload.Span).StepName == "2_Tutorial_FI_Move_00"),
                "Tutorial entry must emit 2_Tutorial_FI_Move_00 so UE4 unlocks WASD immediately");

            // 2. C2S MoveSync must update Vaelor's (X, Y, Z, Heading) cleanly with 0 rubber-band/snap-back echo packets
            float newX = session.X + 240.0f;
            float newY = session.Y + 120.0f;
            float newZ = session.Z;
            uint newHeading = 42000u;
            byte[] moveBytes = new ZoneMoveSyncBroadcast
            {
                EntityId = session.EntityId,
                State = new ZoneMoveState
                {
                    Position = new WorldVector3 { X = newX, Y = newY, Z = newZ },
                    Heading = newHeading
                }
            }.ToByteArray();
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneMoveSyncC2S, moveBytes), outbound.Writer, CancellationToken.None);
            IReadOnlyList<RawPacketFrame> moveReplies = DrainUnpacked(outbound);
            Assert(moveReplies.Count == 0, $"Normal WASD move must not echo snap-back packets (got {moveReplies.Count})");
            Assert(MathF.Abs(session.X - newX) < 0.01f && MathF.Abs(session.Y - newY) < 0.01f && session.Heading == newHeading,
                $"MoveSync must update Vaelor's transform to ({newX}, {newY}, {newZ}, {newHeading})");

            // 3. 0x12346878 SkillSet bar must place primary kPrimeSkill (1897506892u, UnknownField3=1) at LMB index 0
            RawPacketFrame skillBarFrame = unlockFrames.First(f => f.Opcode == WorldOpcodes.ZoneActiveSkillBarNotifyS2C);
            ZoneActiveSkillBarNotify skillBar = ZoneActiveSkillBarNotify.Parser.ParseFrom(skillBarFrame.Payload.Span);
            Assert(skillBar.Entries.Count >= 2, "0x12346878 must contain active hotbar entries");
            Assert(skillBar.Entries[0].SkillId == 1897506892u && skillBar.Entries[0].UnknownField3 == 1,
                $"LMB slot (index 0) must be Greatsword kPrimeSkill 1897506892u (UnknownField3=1), got {skillBar.Entries[0].SkillId} (f3={skillBar.Entries[0].UnknownField3})");
            Assert(skillBar.Entries[1].SkillId == 1897769536u,
                $"Slot index 1 (kButton01) must be 1897769536u, got {skillBar.Entries[1].SkillId}");

            // 4. Clicking LMB (56B/57B 0x12344473) must execute 0-MP Greatsword LMB combo (1895908316 -> 1896825994)
            NpcRuntimeState mob = session.SpawnedNpcs.Values.First(n => n.NpcTemplateId == 2020018);
            session.X = mob.X - 180.0f;
            session.Y = mob.Y;
            session.Z = mob.Z;
            session.CurrentTargetEntityId = mob.EntityId;
            int mpBefore = session.CurrentMp;
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneActionOrSkillCastC2S, new byte[57]), outbound.Writer, CancellationToken.None);
            IReadOnlyList<RawPacketFrame> lmb57Frames = DrainUnpacked(outbound);
            ZoneEntityCombatStateNotify lmb57Cast = ZoneEntityCombatStateNotify.Parser.ParseFrom(
                lmb57Frames.First(f => f.Opcode == WorldOpcodes.ZoneEntityCombatStateNotifyS2C).Payload.Span);
            Assert(lmb57Cast.StateHash == 1895908316u, $"57B LMB click must execute Hit 0 (1895908316u), got {lmb57Cast.StateHash}");
            Assert(session.CurrentMp == mpBefore, "57B LMB basic attack must cost 0 MP");

            // 5. Weapon swap (Y) when Stage >= 2 must flip LMB slot (index 0) to Secondary kPrimeSkill (1895118858u)
            session.TutorialStage = 2;
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneWeaponSwapRequestC2S, ReadOnlyMemory<byte>.Empty), outbound.Writer, CancellationToken.None);
            IReadOnlyList<RawPacketFrame> swapFrames = DrainUnpacked(outbound);
            ZoneActiveSkillBarNotify swapBar = ZoneActiveSkillBarNotify.Parser.ParseFrom(
                swapFrames.First(f => f.Opcode == WorldOpcodes.ZoneActiveSkillBarNotifyS2C).Payload.Span);
            Assert(swapBar.Entries[0].SkillId == 1895118858u && swapBar.Entries[0].UnknownField3 == 1,
                $"After Y swap, LMB slot (index 0) must be Secondary kPrimeSkill 1895118858u, got {swapBar.Entries[0].SkillId}");
        });

        await RunTestAsync("8. Embedded tools/data/*.json FrozenDictionary & Skill-Timing Linkage", async () =>
        {
            var jsonRepo = new LibertyCore.Shared.World.EmbeddedJsonCatalogLoader(
                devDataOverrideDir: null,
                isDevelopment: false,
                infoLogger: msg => Console.WriteLine($"   {msg}"));
            LibertyCore.Shared.Persistence.WorldTemplateCatalog catalog =
                await jsonRepo.LoadWorldCatalogAsync(CancellationToken.None);

            Assert(!catalog.LoadedFromPostgres, "EmbeddedJsonCatalogLoader must load from embedded LibertyCore.Data.*.json (not PostgreSQL)");
            Assert(catalog.LocalizationStringCount == 0, "localization.json must remain on disk (not loaded into World RAM)");
            Assert(catalog.Skills.Count >= 17000, $"Expected >=17000 skills from skills.json, got {catalog.Skills.Count}");
            Assert(catalog.SkillEffects is { Count: >= 17000 }, $"Expected >=17000 skill effects, got {catalog.SkillEffects?.Count ?? 0}");
            Assert(catalog.SkillSets is { Count: >= 1000 }, $"Expected >=1000 SkillSet steps, got {catalog.SkillSets?.Count ?? 0}");
            Assert(catalog.SkillSetCombos is { Count: >= 900 }, $"Expected >=900 SkillSet combos, got {catalog.SkillSetCombos?.Count ?? 0}");
            Assert(catalog.Items.Count >= 4000, $"Expected >=4000 items from items.json, got {catalog.Items.Count}");
            Assert(catalog.Npcs.Count >= 400, $"Expected >=400 NPCs from npcs.json, got {catalog.Npcs.Count}");
            Assert(catalog.Quests.Count >= 4000, $"Expected >=4000 quests from quests.json, got {catalog.Quests.Count}");
            Assert(catalog.Shops is { Count: > 0 }, $"Expected >0 shops from shops.json, got {catalog.Shops?.Count ?? 0}");
            Assert(catalog.Loot is { Count: > 0 }, $"Expected >0 loot entries from loot.json, got {catalog.Loot?.Count ?? 0}");
            Assert(catalog.Morphs is { Count: > 0 } && catalog.Morphs.ContainsKey(1000202), $"Expected morph 1000202 in morphs.json, got {catalog.Morphs?.Count ?? 0}");
            Assert(catalog.Zones is { Count: > 0 } && catalog.Zones.ContainsKey(20202) && catalog.Zones.ContainsKey(20212), $"Expected zones 20202/20212 in zones.json, got {catalog.Zones?.Count ?? 0}");
            Assert(catalog.WorldObjects is { Count: > 0 }, $"Expected >0 world objects from world_objects.json, got {catalog.WorldObjects?.Count ?? 0}");
            var embeddedNavGrid = FloorElevationGrid.LoadFromCatalogOrDisk(jsonRepo);
            Assert(embeddedNavGrid.TotalCellCount > 0, $"Expected >0 floor cells from embedded nav_zone_20212.json, got {embeddedNavGrid.TotalCellCount}");
            Assert(catalog.StaticNpcSpawns.Count >= 39, $"Expected >=39 NPC spawns from world_npcs.json, got {catalog.StaticNpcSpawns.Count}");
            Assert(catalog.SafePoints.Count >= 2, $"Expected >=2 safe points from world_npcs.json, got {catalog.SafePoints.Count}");
            Assert(catalog.TutorialConditionBlueprints is { Count: >= 6 } &&
                   catalog.TutorialConditionBlueprints.ContainsKey("Tutorial_Master01") &&
                   catalog.TutorialConditionBlueprints.ContainsKey("Tutorial_Onboard"),
                $"Expected all 6 TutorialCondition Blueprints loaded, got {catalog.TutorialConditionBlueprints?.Count ?? 0}");
            Assert(catalog.TutorialSteps is { Count: >= 29 } &&
                   catalog.TutorialSteps.TryGetValue("1_Tutorial_FI_Combat_00", out var combatStep) &&
                   combatStep.ConditionBlueprintName == "Tutorial_Master01" &&
                   combatStep.ConditionEventCount > 0 &&
                   catalog.TutorialSteps.TryGetValue("2_Tutorial_FI_Move_00", out var moveStep) &&
                   moveStep.ConditionBlueprintName == "Tutorial_Master01" &&
                   catalog.TutorialSteps.TryGetValue("45_Tutorial_FI_WeaponSwap_00", out var swapStep) &&
                   swapStep.ConditionBlueprintName == "Tutorial_Master01",
                "Expected opening tutorial steps (1_Tutorial_FI_Combat_00, 2_Tutorial_FI_Move_00, 45_Tutorial_FI_WeaponSwap_00) linked to TutorialCondition/Tutorial_Master01");

            // Verify Gate 1 Greatsword combo & active skills resolve with CatalogHit=true and exact ms timings from server_data/*.json
            var testSession = new WorldSessionState(Guid.NewGuid(), 11000) { MaxMp = 450, CurrentMp = 450 };
            ResolvedSkillExecution hit0 = SkillExecutionEngine.Resolve(testSession, jsonRepo, 1895908316u, 1897506892u, 0, 0, 350, 860, 0);
            ResolvedSkillExecution hit1 = SkillExecutionEngine.Resolve(testSession, jsonRepo, 1896825994u, 1897506892u, 0, 0, 350, 990, 0);
            ResolvedSkillExecution hit2 = SkillExecutionEngine.Resolve(testSession, jsonRepo, 1896694938u, 1897506892u, 0, 0, 350, 840, 0);
            ResolvedSkillExecution hit3 = SkillExecutionEngine.Resolve(testSession, jsonRepo, 1897088176u, 1897506892u, 0, 0, 350, 870, 0);
            ResolvedSkillExecution valiant = SkillExecutionEngine.Resolve(testSession, jsonRepo, 1912351328u, 1897769536u, 90, 0, 350, 12000, 0);
            ResolvedSkillExecution dash = SkillExecutionEngine.Resolve(testSession, jsonRepo, 1911937964u, 1898294348u, 110, 0, 1050, 18000, 0);

            Assert(hit0.CatalogHit && hit0.TimerAMs is >= 1398 and <= 1401 && hit0.HitTimeMs is >= 518 and <= 522 && hit0.HitFrameMs > 0,
                $"Hit0 (1895908316) expected CatalogHit=true, TimerAMs~1400, HitTimeMs~520, got Hit={hit0.CatalogHit} TimerA={hit0.TimerAMs} HitTime={hit0.HitTimeMs} HitFrame={hit0.HitFrameMs}");
            Assert(hit1.CatalogHit && hit1.HitTimeMs is >= 438 and <= 441 && hit1.HitFrameMs > 0,
                $"Hit1 (1896825994) expected CatalogHit=true, HitTimeMs~440, got Hit={hit1.CatalogHit} HitTime={hit1.HitTimeMs} HitFrame={hit1.HitFrameMs}");
            Assert(hit2.CatalogHit && hit2.TimerAMs > 0 && hit2.HitFrameMs > 0,
                $"Hit2 (1896694938) expected CatalogHit=true, got Hit={hit2.CatalogHit} TimerA={hit2.TimerAMs} HitFrame={hit2.HitFrameMs}");
            Assert(hit3.CatalogHit && hit3.TimerAMs > 0 && hit3.HitFrameMs > 0,
                $"Hit3 (1897088176) expected CatalogHit=true, got Hit={hit3.CatalogHit} TimerA={hit3.TimerAMs} HitFrame={hit3.HitFrameMs}");
            Assert(valiant.CatalogHit && valiant.TimerAMs > 0,
                $"Valiant Brawl (1912351328) expected CatalogHit=true, got Hit={valiant.CatalogHit} TimerA={valiant.TimerAMs}");
            Assert(dash.CatalogHit && dash.IsDash && dash.DashDistanceCm >= 1050,
                $"Precision Dash (1911937964) expected CatalogHit=true & IsDash, got Hit={dash.CatalogHit} Dash={dash.DashDistanceCm}");

            Console.WriteLine($"   EmbeddedJsonCatalogLoader boot ({jsonRepo.ActiveSourceMode}): {jsonRepo.LastLoadElapsedMs}ms | Skills={catalog.Skills.Count}, Effects={catalog.SkillEffects!.Count}, Sets={catalog.SkillSets!.Count}, Combos={catalog.SkillSetCombos!.Count}, Items={catalog.Items.Count}, Npcs={catalog.Npcs.Count}, Quests={catalog.Quests.Count}, Spawns={catalog.StaticNpcSpawns.Count}");
            Console.WriteLine($"   Gate 1 GS Hit0 (0x{1895908316u:X8}): Source={hit0.TimingSource} CastMs={hit0.CastTimeMs} HitFrameMs={hit0.HitFrameMs} TimerA={hit0.TimerAMs} HitTimeMs={hit0.HitTimeMs}");
            Console.WriteLine($"   Gate 1 GS Hit1 (0x{1896825994u:X8}): Source={hit1.TimingSource} CastMs={hit1.CastTimeMs} HitFrameMs={hit1.HitFrameMs} TimerA={hit1.TimerAMs} HitTimeMs={hit1.HitTimeMs}");
            Console.WriteLine($"   Gate 1 GS Hit2 (0x{1896694938u:X8}): Source={hit2.TimingSource} CastMs={hit2.CastTimeMs} HitFrameMs={hit2.HitFrameMs} TimerA={hit2.TimerAMs} HitTimeMs={hit2.HitTimeMs}");
            Console.WriteLine($"   Gate 1 GS Hit3 (0x{1897088176u:X8}): Source={hit3.TimingSource} CastMs={hit3.CastTimeMs} HitFrameMs={hit3.HitFrameMs} TimerA={hit3.TimerAMs} HitTimeMs={hit3.HitTimeMs}");
            Console.WriteLine($"   Gate 1 Valiant (0x{1912351328u:X8}): Source={valiant.TimingSource} CastMs={valiant.CastTimeMs} HitFrameMs={valiant.HitFrameMs} TimerA={valiant.TimerAMs} HitTimeMs={valiant.HitTimeMs}");
            Console.WriteLine($"   Gate 1 Dash    (0x{1911937964u:X8}): Source={dash.TimingSource} CastMs={dash.CastTimeMs} HitFrameMs={dash.HitFrameMs} TimerA={dash.TimerAMs} HitTimeMs={dash.HitTimeMs}");

            // Verify WorldPacketRouter wired with JsonGameDataRepository spawns DT_NpcSpawns.json & emits TLSkill.json TimerA in 0x12344474
            var charRepo = new InMemoryCharacterRepository();
            var cmdChannel = new WorldCommandChannel();
            var router = new WorldPacketRouter(NullLogger<WorldPacketRouter>.Instance, charRepo, cmdChannel, jsonRepo);
            var session = new WorldSessionState(Guid.NewGuid(), 11000);
            var outbound = Channel.CreateUnbounded<RawPacketFrame>();
            byte[] enterReq = new ZoneEnterRequest
            {
                SessionLabel = "Vaelor",
                Ticket = new GateWorldTransferTicket { TransferTicket = "json-test" }
            }.ToByteArray();
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneEnterRequestC2S, enterReq), outbound.Writer, CancellationToken.None);
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneMapEnterAckC2S, ReadOnlyMemory<byte>.Empty), outbound.Writer, CancellationToken.None);
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneMapLoadedAckC2S, ReadOnlyMemory<byte>.Empty), outbound.Writer, CancellationToken.None);
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneCutsceneFinishC2S, new byte[24]), outbound.Writer, CancellationToken.None);
            DrainUnpacked(outbound);

            Assert(session.SpawnedNpcs.Count >= 20, $"WorldPacketRouter must spawn Zone 20202 NPCs from DT_NpcSpawns.json (got {session.SpawnedNpcs.Count})");
            NpcRuntimeState mob = session.SpawnedNpcs.Values.First(n => n.NpcTemplateId == 2020018);
            session.X = mob.X - 180.0f;
            session.Y = mob.Y;
            session.Z = mob.Z;
            session.HasPlaintextPosition = true;
            session.CurrentTargetEntityId = mob.EntityId;
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneActionOrSkillCastC2S, new byte[54]), outbound.Writer, CancellationToken.None);
            IReadOnlyList<RawPacketFrame> castFrames = DrainUnpacked(outbound);
            ZoneEntityCombatStateNotify castStart = ZoneEntityCombatStateNotify.Parser.ParseFrom(
                castFrames.First(f => f.Opcode == WorldOpcodes.ZoneEntityCombatStateNotifyS2C).Payload.Span);
            Assert(castStart.StateHash == 1895908316u && castStart.TimerA is >= 1398 and <= 1401,
                $"0x12344474 must carry TLSkill.json TimerA (~1400), got Skill={castStart.StateHash} TimerA={castStart.TimerA}");
        });

        await RunTestAsync("9. Retail world_spawns.json FrozenDictionary Load, Patrol Waypoints & 0x12347A53 Move Emission", async () =>
        {
            var jsonRepo = new LibertyCore.Shared.World.EmbeddedJsonCatalogLoader(devDataOverrideDir: null, isDevelopment: false);
            LibertyCore.Shared.Persistence.WorldTemplateCatalog catalog =
                await jsonRepo.LoadWorldCatalogAsync(CancellationToken.None);

            Assert(catalog.NpcSpawnsByEntity is { Count: >= 39 },
                $"Expected >=39 retail spawns in FrozenDictionary from data/server_data/spawns_20212.json, got {catalog.NpcSpawnsByEntity?.Count ?? 0}");
            Assert(catalog.NpcSpawnsByEntity!.TryGetValue(26420702UL, out var gate1Mob) &&
                   gate1Mob.NpcTemplateId == 2020018 &&
                   MathF.Abs(gate1Mob.X - (-856244.625f)) < 1.0f &&
                   gate1Mob.Yaw == 101580u,
                "Gate 1 mob 26420702 (2020018) must match exact retail PCAP (X, Y, Z, Yaw)");
            Assert(catalog.NpcSpawnsByEntity.TryGetValue(20492610UL, out var gate2Mob) &&
                   gate2Mob.NpcTemplateId == 2020020 &&
                   gate2Mob.PatrolWaypoints.Count >= 5 &&
                   gate2Mob.WalkSpeed >= 200f &&
                   gate2Mob.RunSpeed >= 400f,
                "Gate 2 mob 20492610 (2020020) must carry extracted retail patrol waypoints and walk/run speeds");

            // Step NpcAiAndPhysicsEngine while player is far away -> Gate 2 mob patrols waypoints and emits 0x12347A53
            var floorGrid = FloorElevationGrid.LoadFromDisk(floorGridPath);
            var aiEngine = new LibertyCore.World.Handlers.NpcAiAndPhysicsEngine(jsonRepo);
            var session = new WorldSessionState(Guid.NewGuid(), 11000)
            {
                ZoneId = 20202,
                X = -856133.625f,
                Y = 630478.1875f,
                Z = -51117.01f,
                HasPlaintextPosition = true,
                ActiveCutsceneName = string.Empty
            };
            var patrolNpc = new NpcRuntimeState
            {
                EntityId = gate2Mob!.EntityId,
                NpcTemplateId = gate2Mob.NpcTemplateId,
                MaxHp = gate2Mob.MaxHp,
                CurrentHp = gate2Mob.MaxHp,
                Level = gate2Mob.Level,
                IsHostile = true,
                WalkSpeed = gate2Mob.WalkSpeed,
                RunSpeed = gate2Mob.RunSpeed,
                MoveSpeed = gate2Mob.RunSpeed,
                PatrolWaypoints = gate2Mob.PatrolWaypoints,
                PatrolWaypointIndex = 1,
                HomeX = gate2Mob.X,
                HomeY = gate2Mob.Y,
                HomeZ = gate2Mob.Z,
                HomeHeading = gate2Mob.Yaw,
                X = gate2Mob.X,
                Y = gate2Mob.Y,
                Z = gate2Mob.Z,
                Heading = gate2Mob.Yaw
            };
            session.SpawnedNpcs[patrolNpc.EntityId] = patrolNpc;

            var outbound = Channel.CreateUnbounded<RawPacketFrame>();
            float startX = patrolNpc.X;
            float startY = patrolNpc.Y;
            DateTimeOffset simNow = DateTimeOffset.UtcNow;
            int totalMovePackets = 0;
            for (int tick = 0; tick < 20; tick++)
            {
                simNow = simNow.AddMilliseconds(300);
                aiEngine.StepTutorialNpcAi(session, floorGrid, outbound.Writer, simNow);
                IReadOnlyList<RawPacketFrame> emitted = DrainUnpacked(outbound);
                totalMovePackets += emitted.Count(f => f.Opcode == WorldOpcodes.ZoneNpcMoveToNotifyS2C);
            }

            Assert(totalMovePackets > 0, "Idle patrol NPC must emit [S2C] 0x12347A53 ZoneNpcMoveToNotifyS2C packets");
            Assert(MathF.Abs(patrolNpc.X - startX) > 10f || MathF.Abs(patrolNpc.Y - startY) > 10f,
                "Patrol NPC position must advance smoothly along extracted retail waypoints");
        });

        await RunTestAsync("10. Post-First-Boss-Kill Cast Clear, TutorialDirector Unlock & WASD Move Parity", async () =>
        {
            (WorldPacketRouter router, WorldSimulationEngine sim, WorldSessionState session, Channel<RawPacketFrame> outbound, _) =
                await CreateEnteredTutorialSessionAsync();

            NpcRuntimeState gate1Boss = session.SpawnedNpcs.Values.First(n => n.NpcTemplateId == 2020018);
            gate1Boss.CurrentHp = 50;
            session.X = gate1Boss.X - 180.0f;
            session.Y = gate1Boss.Y;
            session.Z = gate1Boss.Z;
            session.HasPlaintextPosition = true;
            session.CurrentTargetEntityId = gate1Boss.EntityId;
            session.ActiveCastMontageSeq = 46;
            session.InCombatStance = true;
            session.PendingCastEndAtUtc = DateTimeOffset.UtcNow.AddSeconds(5);
            session.ActionLockUntilUtc = DateTimeOffset.UtcNow.AddSeconds(5);
            session.PendingPlayerHits.Add(new PendingPlayerSkillImpact
            {
                ExecSyncDueAtUtc = DateTimeOffset.UtcNow.AddMilliseconds(-20),
                DueAtUtc = DateTimeOffset.UtcNow.AddMilliseconds(-10),
                TargetEntityId = gate1Boss.EntityId,
                CastSequence = 172,
                ActionSlot3 = 44,
                SkillHash = 1912482400u,
                EffectId = 1910778464u,
                RawDamage = 250,
                HitTimeMs = 198,
                ReactionFlags = 100,
                CooldownFeatureId = 120,
                IsFinalHitOfCast = true
            });

            InvokeStepPendingPlayerHits(sim, session, outbound.Writer, DateTimeOffset.UtcNow);
            IReadOnlyList<RawPacketFrame> killFrames = DrainUnpacked(outbound);

            Assert(session.TutorialStage >= 1, $"Expected TutorialStage >= 1 after killing 2020018, got {session.TutorialStage}");
            Assert(session.PendingCastEndAtUtc is null && session.ActionLockUntilUtc == DateTimeOffset.MinValue && session.ActiveCastMontageSeq == 0,
                "First boss kill must immediately clear PendingCastEndAtUtc, ActionLockUntilUtc, and ActiveCastMontageSeq");
            Assert(killFrames.Any(f => f.Opcode == WorldOpcodes.ZoneSkillCastEndNotifyS2C),
                "First boss kill must emit 0x1234444A ZoneSkillCastEndNotifyS2C ([351])");
            Assert(killFrames.Any(f => f.Opcode == WorldOpcodes.ZoneSkillInstanceEndNotifyS2C),
                "First boss kill must emit 0x1234443B ZoneSkillInstanceEndNotifyS2C ([350])");
            Assert(killFrames.Any(f => f.Opcode == WorldOpcodes.ZonePlayerUnlockPosNotifyS2C),
                "First boss kill must emit 0x12347A3B ZonePlayerUnlockPosNotifyS2C");
            Assert(killFrames.Any(f => f.Opcode == WorldOpcodes.ZoneInputControlNotifyS2C &&
                                       ZoneInputControlNotify.Parser.ParseFrom(f.Payload.Span).UnknownField2 == 1),
                "First boss kill must emit 0x12346F66 ZoneInputControlNotify { UnknownField2 = 1 }");
            Assert(killFrames.Any(f => f.Opcode == WorldOpcodes.ZoneTutorialStepNotifyS2C &&
                                       ZoneTutorialStepNotify.Parser.ParseFrom(f.Payload.Span).StepName == "2_Tutorial_FI_Move_00"),
                "First boss kill must emit 2_Tutorial_FI_Move_00");
            Assert(killFrames.Any(f => f.Opcode == WorldOpcodes.ZoneWeaponSwapStatsS2C),
                "First boss kill must emit 0x12344437 stats refresh ([356])");

            // Subsequent WASD move packet must update Vaelor's coordinates cleanly with 0 snap-back packets
            float targetX = session.X + 320.0f;
            float targetY = session.Y + 180.0f;
            byte[] moveBytes = new ZoneMoveSyncBroadcast
            {
                EntityId = session.EntityId,
                State = new ZoneMoveState
                {
                    Position = new WorldVector3 { X = targetX, Y = targetY, Z = session.Z },
                    Heading = 51200u
                }
            }.ToByteArray();
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneMoveSyncC2S, moveBytes), outbound.Writer, CancellationToken.None);
            Assert(DrainUnpacked(outbound).Count == 0, "Post-boss-kill WASD move must not emit snap-back echo packets");
            Assert(MathF.Abs(session.X - targetX) < 0.01f && MathF.Abs(session.Y - targetY) < 0.01f,
                "Post-boss-kill WASD move must update Vaelor's coordinates cleanly");
        });

        await RunTestAsync("11. Hex-Exact Retail Parity for Quickslot/Settings/SkillGroup/SkillSet LMB & RMB Slots", async () =>
        {
            IReadOnlyList<CapturedWorldFrame> retail = PcapNgWorldStreamReader.ReadPort11000Frames(pcapPath);

            var charRepo = new InMemoryCharacterRepository();
            var gameData = new InMemoryGameDataRepository();
            var cmdChannel = new WorldCommandChannel();
            var router = new WorldPacketRouter(NullLogger<WorldPacketRouter>.Instance, charRepo, cmdChannel, gameData);
            var session = new WorldSessionState(Guid.NewGuid(), 11000);
            var outbound = Channel.CreateUnbounded<RawPacketFrame>();
            byte[] enterReq = new ZoneEnterRequest
            {
                SessionLabel = "Vaelor",
                Ticket = new GateWorldTransferTicket { TransferTicket = "hex-parity-test" }
            }.ToByteArray();
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneEnterRequestC2S, enterReq), outbound.Writer, CancellationToken.None);
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneMapEnterAckC2S, ReadOnlyMemory<byte>.Empty), outbound.Writer, CancellationToken.None);
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneMapLoadedAckC2S, ReadOnlyMemory<byte>.Empty), outbound.Writer, CancellationToken.None);
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneCutsceneFinishC2S, new byte[24]), outbound.Writer, CancellationToken.None);
            IReadOnlyList<RawPacketFrame> local = DrainUnpacked(outbound);

            // 1. Byte-for-byte exact match against retail 231357.pcapng for QuickslotBarPresets (0x12341E6B),
            // GameplaySettings (0x12346F5E), and ActiveSkillGroup (0x1234687B)
            uint[] exactOps =
            [
                WorldOpcodes.ZoneQuickslotBarPresetsNotifyS2C,
                WorldOpcodes.ZoneGameplaySettingsNotifyS2C,
                WorldOpcodes.ZoneActiveSkillGroupNotifyS2C
            ];
            foreach (uint op in exactOps)
            {
                CapturedWorldFrame rf = retail.First(x => x.Direction == PacketDirection.S2C && x.Opcode == op);
                RawPacketFrame lf = local.First(x => x.Opcode == op);
                Assert(rf.Payload.AsSpan().SequenceEqual(lf.Payload.Span),
                    $"Opcode 0x{op:X8} must match retail 231357.pcapng byte-for-byte (Retail={rf.Payload.Length}B, Local={lf.Payload.Length}B)");
            }

            // 2. Equipment loadout (0x1234683A) must match retail 354B length
            CapturedWorldFrame retailEquip = retail.First(x => x.Direction == PacketDirection.S2C && x.Opcode == WorldOpcodes.ZoneEquipmentLoadoutNotifyS2C);
            RawPacketFrame localEquip = local.First(x => x.Opcode == WorldOpcodes.ZoneEquipmentLoadoutNotifyS2C);
            Assert(retailEquip.Payload.Length == localEquip.Payload.Length,
                $"0x1234683A equipment payload length mismatch: Retail={retailEquip.Payload.Length}B, Local={localEquip.Payload.Length}B");

            // 3. Active SkillSet bar (0x12346878) must place Greatsword LMB kPrimeSkill at index 0 and Valiant Brawl at index 1
            RawPacketFrame localBarFrame = local.Last(x => x.Opcode == WorldOpcodes.ZoneActiveSkillBarNotifyS2C);
            ZoneActiveSkillBarNotify localBar = ZoneActiveSkillBarNotify.Parser.ParseFrom(localBarFrame.Payload.Span);
            Assert(localBar.Entries[0].SkillId == 1897506892u && localBar.Entries[0].EquippedVariantOrFlag == 1895908316u && localBar.Entries[0].UnknownField3 == 1,
                $"0x12346878[0] (LMB) must be 1897506892->1895908316 (f3=1), got {localBar.Entries[0].SkillId}->{localBar.Entries[0].EquippedVariantOrFlag} (f3={localBar.Entries[0].UnknownField3})");
            Assert(localBar.Entries[1].SkillId == 1897769536u && localBar.Entries[1].EquippedVariantOrFlag == 1912351328u,
                $"0x12346878[1] (RMB/kButton01) must be 1897769536->1912351328, got {localBar.Entries[1].SkillId}->{localBar.Entries[1].EquippedVariantOrFlag}");

            // 4. RMB cast while Valiant Brawl is on cooldown must reject cleanly and NEVER fall back to LMB basic attack
            NpcRuntimeState mob = session.SpawnedNpcs.Values.First(n => n.NpcTemplateId == 2020018);
            session.X = mob.X - 180.0f;
            session.Y = mob.Y;
            session.Z = mob.Z;
            session.HasPlaintextPosition = true;
            session.CurrentTargetEntityId = mob.EntityId;
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneActionOrSkillCastC2S, new byte[53]), outbound.Writer, CancellationToken.None);
            DrainUnpacked(outbound);
            session.ActionLockUntilUtc = DateTimeOffset.MinValue;
            await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneActionOrSkillCastC2S, new byte[53]), outbound.Writer, CancellationToken.None);
            IReadOnlyList<RawPacketFrame> cdRmbFrames = DrainUnpacked(outbound);
            Assert(!cdRmbFrames.Any(f => f.Opcode == WorldOpcodes.ZoneEntityCombatStateNotifyS2C),
                "RMB pressed while on cooldown must NOT fall back to LMB basic attack (must emit 0 new 0x12344474)");
        });

        Console.WriteLine("======================================================================");
        Console.WriteLine($" Result: {_passed} passed, {_failed} failed");
        Console.WriteLine("======================================================================");
        return _failed == 0 ? 0 : 1;
    }

    private static async Task<(WorldPacketRouter Router, WorldSimulationEngine Sim, WorldSessionState Session, Channel<RawPacketFrame> Outbound, InMemoryCharacterRepository CharRepo)>
        CreateEnteredTutorialSessionAsync()
    {
        var charRepo = new InMemoryCharacterRepository();
        var gameData = new InMemoryGameDataRepository();
        var cmdChannel = new WorldCommandChannel();
        IOptions<WorldOptions> worldOptions = Options.Create(new WorldOptions());
        var aoiGrid = new AoiGrid(worldOptions);
        var sessions = new WorldSessionRegistry();
        var router = new WorldPacketRouter(NullLogger<WorldPacketRouter>.Instance, charRepo, cmdChannel, gameData);
        var sim = new WorldSimulationEngine(
            NullLogger<WorldSimulationEngine>.Instance,
            worldOptions,
            cmdChannel,
            aoiGrid,
            sessions,
            gameData);
        var session = new WorldSessionState(Guid.NewGuid(), 11000);
        var outbound = Channel.CreateUnbounded<RawPacketFrame>();

        byte[] enterReq = new ZoneEnterRequest
        {
            SessionLabel = "Vaelor",
            Ticket = new GateWorldTransferTicket { TransferTicket = "test-ticket" }
        }.ToByteArray();
        await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneEnterRequestC2S, enterReq), outbound.Writer, CancellationToken.None);
        await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneMapEnterAckC2S, ReadOnlyMemory<byte>.Empty), outbound.Writer, CancellationToken.None);
        await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneMapLoadedAckC2S, ReadOnlyMemory<byte>.Empty), outbound.Writer, CancellationToken.None);
        await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneCutsceneFinishC2S, new byte[24]), outbound.Writer, CancellationToken.None);
        DrainUnpacked(outbound);
        return (router, sim, session, outbound, charRepo);
    }

    private static void InvokeStepPendingPlayerHits(WorldSimulationEngine sim, WorldSessionState session, ChannelWriter<RawPacketFrame> writer, DateTimeOffset now)
    {
        MethodInfo method = typeof(WorldSimulationEngine).GetMethod("StepPendingPlayerHits", BindingFlags.Instance | BindingFlags.NonPublic)!;
        method.Invoke(sim, [session, writer, now]);
    }

    private static void InvokeStepTutorialNpcAi(WorldSimulationEngine sim, WorldSessionState session, ChannelWriter<RawPacketFrame> writer, DateTimeOffset now)
    {
        MethodInfo method = typeof(WorldSimulationEngine).GetMethod("StepTutorialNpcAi", BindingFlags.Instance | BindingFlags.NonPublic)!;
        method.Invoke(sim, [session, writer, now]);
    }

    private static IReadOnlyList<RawPacketFrame> DrainUnpacked(Channel<RawPacketFrame> outbound)
    {
        var list = new List<RawPacketFrame>();
        while (outbound.Reader.TryRead(out RawPacketFrame f))
        {
            list.Add(f);
        }

        return PcapNgWorldStreamReader.UnpackOutboundFrames(list);
    }

    private static async Task RunTestAsync(string name, Func<Task> test)
    {
        try
        {
            await test();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}");
            Console.WriteLine($"       {ex.Message}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void DumpRetailPcapTiming(string pcapPath)
    {
        IReadOnlyList<CapturedWorldFrame> frames = PcapNgWorldStreamReader.ReadPort11000Frames(pcapPath);
        Console.WriteLine($"Total frames: {frames.Count}");

        CapturedWorldFrame? enterFrame = frames.FirstOrDefault(f => f.Direction == PacketDirection.S2C && f.Opcode == WorldOpcodes.ZonePlayerLoadResponseS2C);
        if (enterFrame is not null)
        {
            ZonePlayerLoadResponse enter = ZonePlayerLoadResponse.Parser.ParseFrom(enterFrame.Payload);
            Console.WriteLine($"=== RETAIL 0x12347F79 #47 PlayerStats (Entries={enter.Stats?.Entries.Count ?? 0}) ===");
            if (enter.Stats is not null)
            {
                foreach (ZoneStatEntry e in enter.Stats.Entries)
                {
                    if (e.BaseValue != 0 || e.BonusA != 0 || e.BonusB != 0 || e.TotalValue != 0)
                    {
                        Console.WriteLine($"  StatId={e.StatId,3}: Base={e.BaseValue}, BonusA={e.BonusA}, BonusB={e.BonusB}, Total={e.TotalValue}");
                    }
                }
            }
        }

        Console.WriteLine("=== RETAIL GATE 1 COMBAT TIMELINE (First 80 combat frames) ===");
        HashSet<uint> combatOps =
        [
            WorldOpcodes.ZoneActionOrSkillCastC2S,
            WorldOpcodes.ZoneSkillTriggerC2S,
            WorldOpcodes.ZoneEntityCombatStateNotifyS2C,
            WorldOpcodes.ZoneSkillExecSyncNotifyS2C,
            WorldOpcodes.ZoneSkillHitEffectNotifyS2C,
            WorldOpcodes.ZoneSkillCastEndNotifyS2C,
            WorldOpcodes.ZoneSkillInstanceEndNotifyS2C,
            WorldOpcodes.ZoneActiveSkillBarNotifyS2C,
            WorldOpcodes.ZoneFeatureUnlockNotifyS2C,
            WorldOpcodes.ZoneTutorialStepNotifyS2C
        ];

        double baseTs = frames.FirstOrDefault(f => f.Opcode == WorldOpcodes.ZoneActionOrSkillCastC2S)?.TimestampMs ?? 0.0;
        double prevTs = baseTs;
        int printed = 0;
        foreach (CapturedWorldFrame f in frames)
        {
            if (f.TimestampMs < baseTs - 2000.0)
            {
                continue;
            }

            if (!combatOps.Contains(f.Opcode))
            {
                continue;
            }

            double rel = f.TimestampMs - baseTs;
            double delta = f.TimestampMs - prevTs;
            prevTs = f.TimestampMs;
            string detail = string.Empty;
            if (f.Direction == PacketDirection.S2C)
            {
                try
                {
                    if (f.Opcode == WorldOpcodes.ZoneEntityCombatStateNotifyS2C)
                    {
                        var m = ZoneEntityCombatStateNotify.Parser.ParseFrom(f.Payload);
                        detail = $"Entity={m.EntityId} Seq={m.Sequence} Slot3={m.ActionSlot3} Skill={m.StateHash} (0x{m.StateHash:X8}) TimerA={m.TimerA} TimerB={m.TimerB} Alive={m.AliveFlag}";
                    }
                    else if (f.Opcode == WorldOpcodes.ZoneSkillExecSyncNotifyS2C)
                    {
                        var m = ZoneSkillExecSyncNotify.Parser.ParseFrom(f.Payload);
                        detail = $"Entity={m.EntityId} Seq={m.Sequence} Skill={m.SkillHash} TimerMs={m.TimerMs}";
                    }
                    else if (f.Opcode == WorldOpcodes.ZoneSkillHitEffectNotifyS2C)
                    {
                        var m = ZoneSkillHitEffectNotify.Parser.ParseFrom(f.Payload);
                        detail = $"Attacker={m.AttackerEntityId} Target={m.TargetEntityId} Seq={m.CastSequence} Skill={m.SkillHash} Effect={m.EffectId} Dmg={m.AppliedDamage?.Value} HitTimeMs={m.HitTimeMs} React={m.ReactionFlags}";
                    }
                    else if (f.Opcode == WorldOpcodes.ZoneSkillCastEndNotifyS2C)
                    {
                        var m = ZoneSkillCastEndNotify.Parser.ParseFrom(f.Payload);
                        detail = $"Entity={m.EntityId} Flag2={m.Flag2}";
                    }
                    else if (f.Opcode == WorldOpcodes.ZoneSkillInstanceEndNotifyS2C)
                    {
                        var m = ZoneSkillInstanceEndNotify.Parser.ParseFrom(f.Payload);
                        detail = $"InstanceHash={m.InstanceHash} Flag2={m.Flag2}";
                    }
                    else if (f.Opcode == WorldOpcodes.ZoneActiveSkillBarNotifyS2C)
                    {
                        var m = ZoneActiveSkillBarNotify.Parser.ParseFrom(f.Payload);
                        var auto = m.Entries.FirstOrDefault(e => e.UnknownField3 == 1);
                        detail = $"Entries={m.Entries.Count} Auto={(auto is null ? "none" : $"{auto.SkillId}->{auto.EquippedVariantOrFlag}")}";
                    }
                    else if (f.Opcode == WorldOpcodes.ZoneTutorialStepNotifyS2C)
                    {
                        var m = ZoneTutorialStepNotify.Parser.ParseFrom(f.Payload);
                        detail = $"Step={m.StepName}";
                    }
                }
                catch (Exception ex)
                {
                    detail = $"parse-err:{ex.Message}";
                }
            }

            Console.WriteLine($"  [{f.SequenceIndex,4}] t={rel,8:F1}ms (d={delta,6:F1}ms) {f.Direction,-3} 0x{f.Opcode:X8} ({f.Payload.Length,3}B) {detail}");
            if (++printed >= 140)
            {
                break;
            }
        }
    }

    private static async Task DiffRetailSkillSetAsync(string pcapPath)
    {
        IReadOnlyList<CapturedWorldFrame> retail = PcapNgWorldStreamReader.ReadPort11000Frames(pcapPath);

        var charRepo = new InMemoryCharacterRepository();
        var gameData = new InMemoryGameDataRepository();
        var cmdChannel = new WorldCommandChannel();
        var router = new WorldPacketRouter(NullLogger<WorldPacketRouter>.Instance, charRepo, cmdChannel, gameData);
        var session = new WorldSessionState(Guid.NewGuid(), 11000);
        var outbound = Channel.CreateUnbounded<RawPacketFrame>();
        byte[] enterReq = new ZoneEnterRequest
        {
            SessionLabel = "Vaelor",
            Ticket = new GateWorldTransferTicket { TransferTicket = "diff-ticket" }
        }.ToByteArray();
        await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneEnterRequestC2S, enterReq), outbound.Writer, CancellationToken.None);
        await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneMapEnterAckC2S, ReadOnlyMemory<byte>.Empty), outbound.Writer, CancellationToken.None);
        await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneMapLoadedAckC2S, ReadOnlyMemory<byte>.Empty), outbound.Writer, CancellationToken.None);
        await router.HandleFrameAsync(session, new RawPacketFrame(WorldOpcodes.ZoneCutsceneFinishC2S, new byte[24]), outbound.Writer, CancellationToken.None);
        IReadOnlyList<RawPacketFrame> local = DrainUnpacked(outbound);

        Console.WriteLine("=== RETAIL 0x12346878 (ZoneActiveSkillBarNotify) [first 3 occurrences] ===");
        foreach (CapturedWorldFrame f in retail.Where(x => x.Direction == PacketDirection.S2C && x.Opcode == WorldOpcodes.ZoneActiveSkillBarNotifyS2C).Take(3))
        {
            var m = ZoneActiveSkillBarNotify.Parser.ParseFrom(f.Payload);
            Console.WriteLine($"  [{f.SequenceIndex}] ({f.Payload.Length}B) Preset={m.PresetId} Entries={m.Entries.Count}:");
            for (int i = 0; i < Math.Min(15, m.Entries.Count); i++)
            {
                var e = m.Entries[i];
                Console.WriteLine($"    [{i,2}] SkillId={e.SkillId} (0x{e.SkillId:X8}) Var={e.EquippedVariantOrFlag} (0x{e.EquippedVariantOrFlag:X8}) f3={e.UnknownField3} f6={e.UnknownField6}");
            }
        }

        Console.WriteLine("=== LOCAL 0x12346878 (ZoneActiveSkillBarNotify) [all occurrences] ===");
        int lidx = 0;
        foreach (RawPacketFrame f in local.Where(x => x.Opcode == WorldOpcodes.ZoneActiveSkillBarNotifyS2C))
        {
            var m = ZoneActiveSkillBarNotify.Parser.ParseFrom(f.Payload.Span);
            Console.WriteLine($"  [local #{lidx++}] ({f.Payload.Length}B) Preset={m.PresetId} Entries={m.Entries.Count}:");
            for (int i = 0; i < Math.Min(15, m.Entries.Count); i++)
            {
                var e = m.Entries[i];
                Console.WriteLine($"    [{i,2}] SkillId={e.SkillId} (0x{e.SkillId:X8}) Var={e.EquippedVariantOrFlag} (0x{e.EquippedVariantOrFlag:X8}) f3={e.UnknownField3} f6={e.UnknownField6}");
            }
        }

        uint[] compareOps =
        [
            WorldOpcodes.ZoneQuickslotBarPresetsNotifyS2C,
            WorldOpcodes.ZoneEquipmentLoadoutNotifyS2C,
            WorldOpcodes.ZoneGameplaySettingsNotifyS2C,
            WorldOpcodes.ZoneActiveSkillGroupNotifyS2C
        ];
        foreach (uint op in compareOps)
        {
            CapturedWorldFrame? rf = retail.FirstOrDefault(x => x.Direction == PacketDirection.S2C && x.Opcode == op);
            RawPacketFrame? lf = local.FirstOrDefault(x => x.Opcode == op);
            bool exact = rf is not null && lf is not null && rf.Payload.AsSpan().SequenceEqual(lf.Value.Payload.Span);
            Console.WriteLine($"  Opcode 0x{op:X8}: Retail={rf?.Payload.Length ?? -1}B, Local={lf?.Payload.Length ?? -1}B, ExactByteMatch={exact}");
            if (!exact && rf is not null && lf is not null)
            {
                Console.WriteLine($"    Retail hex: {Convert.ToHexString(rf.Payload.AsSpan(0, Math.Min(64, rf.Payload.Length)))}");
                Console.WriteLine($"    Local  hex: {Convert.ToHexString(lf.Value.Payload.Span[..Math.Min(64, lf.Value.Payload.Length)])}");
            }
        }
    }

    private static void ExportRetailSpawnsJson(string repoRoot, string pcapPath)
    {
        IReadOnlyList<CapturedWorldFrame> frames = PcapNgWorldStreamReader.ReadPort11000Frames(pcapPath);
        uint currentZoneId = 20202u;

        var spawnsByEntity = new Dictionary<ulong, (uint ZoneId, int TemplateId, float X, float Y, float Z, uint Yaw, int MaxHp, int Level)>();
        var waypointsByEntity = new Dictionary<ulong, List<(float X, float Y, float Z, uint Yaw, double TsMs)>>();

        foreach (CapturedWorldFrame f in frames)
        {
            if (f.Direction != PacketDirection.S2C)
            {
                continue;
            }

            if (f.Opcode == WorldOpcodes.ZoneMapEnterNotifyS2C)
            {
                try
                {
                    var map = ZoneMapEnterNotify.Parser.ParseFrom(f.Payload);
                    if (map.ZoneId > 0)
                    {
                        currentZoneId = map.ZoneId;
                    }
                }
                catch { }
            }
            else if (f.Opcode == WorldOpcodes.ZoneNpcSpawnNotifyS2C)
            {
                try
                {
                    var spawn = ZoneNpcSpawnNotify.Parser.ParseFrom(f.Payload);
                    if (spawn.EntityId == 0 || spawn.Transform?.Position is null)
                    {
                        continue;
                    }

                    WorldVector3 p = spawn.Transform.Position;
                    spawnsByEntity[spawn.EntityId] = (
                        currentZoneId,
                        spawn.NpcTemplateId,
                        p.X,
                        p.Y,
                        p.Z,
                        spawn.Transform.Heading,
                        spawn.CurrentHp > 0 ? spawn.CurrentHp : 2600,
                        spawn.Level > 0 ? spawn.Level : 1);
                }
                catch { }
            }
            else if (f.Opcode == WorldOpcodes.ZoneNpcMoveToNotifyS2C)
            {
                try
                {
                    var mv = ZoneNpcMoveToNotify.Parser.ParseFrom(f.Payload);
                    if (mv.EntityId != 0 && mv.Transform?.Position is { } p)
                    {
                        AddWaypoint(waypointsByEntity, mv.EntityId, p.X, p.Y, p.Z, mv.Transform.Heading, f.TimestampMs);
                    }
                }
                catch { }
            }
            else if (f.Opcode == WorldOpcodes.ZoneMoveSyncS2C)
            {
                try
                {
                    var mv = ZoneMoveSyncBroadcast.Parser.ParseFrom(f.Payload);
                    if (mv.EntityId != 0 && mv.State?.Position is { } p)
                    {
                        AddWaypoint(waypointsByEntity, mv.EntityId, p.X, p.Y, p.Z, mv.State.Heading, f.TimestampMs);
                    }
                }
                catch { }
            }
            else if (f.Opcode == WorldOpcodes.ZoneEntityStopS2C)
            {
                try
                {
                    var st = ZoneEntityStopBroadcast.Parser.ParseFrom(f.Payload);
                    if (st.EntityId != 0 && st.Transform?.Position is { } p)
                    {
                        AddWaypoint(waypointsByEntity, st.EntityId, p.X, p.Y, p.Z, st.Transform.Heading, f.TimestampMs);
                    }
                }
                catch { }
            }
        }

        // Cross-check with data/raw/DT_NpcSpawns.json to include any spawns behind later gates not seen in PCAP
        var dtSpawns = new LibertyCore.Shared.Persistence.JsonGameDataRepository(Path.Combine(repoRoot, "data"))
            .LoadWorldCatalogAsync(CancellationToken.None)
            .GetAwaiter()
            .GetResult()
            .StaticNpcSpawns;

        foreach (var dt in dtSpawns)
        {
            ulong entityId = (ulong)dt.Id;
            if (!spawnsByEntity.ContainsKey(entityId))
            {
                spawnsByEntity[entityId] = ((uint)dt.ZoneId, dt.NpcId, dt.PosX, dt.PosY, dt.PosZ, unchecked((uint)Math.Max(0, dt.Yaw)), 2600, 1);
            }
        }

        HashSet<int> hostileTemplates = [2020018, 2020020, 20060008, 2020050, 2020016, 20060016, 2020022, 2020023];

        var entries = new List<object>();
        Console.WriteLine($"Extracted {spawnsByEntity.Count} unique NPC spawns from retail PCAP + DT_NpcSpawns.json:");
        foreach (var kv in spawnsByEntity.OrderBy(k => k.Value.ZoneId).ThenBy(k => k.Value.TemplateId).ThenBy(k => k.Key))
        {
            ulong eid = kv.Key;
            var s = kv.Value;
            bool isHostile = hostileTemplates.Contains(s.TemplateId);
            List<object> wpList = [];
            float estimatedRunSpeed = 400.0f;
            if (waypointsByEntity.TryGetValue(eid, out var rawWps) && rawWps.Count > 0)
            {
                // Deduplicate waypoints spaced >= 80cm apart and estimate retail move speed from consecutive timestamps
                float lastX = s.X, lastY = s.Y, lastZ = s.Z;
                double lastTs = rawWps[0].TsMs;
                wpList.Add(new { x = MathF.Round(s.X, 2), y = MathF.Round(s.Y, 2), z = MathF.Round(s.Z, 2) });
                var speeds = new List<float>();
                foreach (var w in rawWps)
                {
                    float dx = w.X - lastX;
                    float dy = w.Y - lastY;
                    float dist = MathF.Sqrt((dx * dx) + (dy * dy));
                    double dtSec = (w.TsMs - lastTs) / 1000.0;
                    if (dist >= 80.0f && dist <= 1800.0f)
                    {
                        if (dtSec is >= 0.08 and <= 4.0)
                        {
                            float spd = (float)(dist / dtSec);
                            if (spd is >= 120.0f and <= 750.0f)
                            {
                                speeds.Add(spd);
                            }
                        }

                        wpList.Add(new { x = MathF.Round(w.X, 2), y = MathF.Round(w.Y, 2), z = MathF.Round(w.Z, 2) });
                        lastX = w.X;
                        lastY = w.Y;
                        lastZ = w.Z;
                        lastTs = w.TsMs;
                    }
                }

                if (speeds.Count > 0)
                {
                    speeds.Sort();
                    estimatedRunSpeed = MathF.Round(speeds[speeds.Count / 2], 1);
                }
            }

            float walkSpeed = MathF.Round(Math.Clamp(estimatedRunSpeed * 0.55f, 160.0f, 260.0f), 1);
            entries.Add(new
            {
                entityId = eid,
                npcTemplateId = s.TemplateId,
                zoneId = s.ZoneId,
                x = s.X,
                y = s.Y,
                z = s.Z,
                yaw = s.Yaw,
                maxHp = s.MaxHp,
                level = s.Level,
                isHostile,
                walkSpeed,
                runSpeed = estimatedRunSpeed,
                patrolWaypoints = wpList
            });

            Console.WriteLine($"  Zone={s.ZoneId} Entity={eid,10} Tpl={s.TemplateId,8} Hostile={isHostile,-5} HP={s.MaxHp,4} Pos=({s.X,10:F2}, {s.Y,9:F2}, {s.Z,9:F2}) Yaw={s.Yaw,6} WPs={wpList.Count} Walk={walkSpeed:F0} Run={estimatedRunSpeed:F0}");
        }

        string outDir = Path.Combine(repoRoot, "data", "server_data");
        Directory.CreateDirectory(outDir);
        string outPath = Path.Combine(outDir, "spawns_20212.json");
        var payload = new
        {
            source = "captures/tcp_10000-11000-11003_live_20261205_231357.pcapng + data/raw/DT_NpcSpawns.json",
            generatedAtUtc = DateTimeOffset.UtcNow,
            totalSpawns = entries.Count,
            spawns = entries
        };
        File.WriteAllText(outPath, System.Text.Json.JsonSerializer.Serialize(payload, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Wrote {outPath} ({entries.Count} spawns).");
    }

    private static void AddWaypoint(
        Dictionary<ulong, List<(float X, float Y, float Z, uint Yaw, double TsMs)>> map,
        ulong entityId,
        float x,
        float y,
        float z,
        uint yaw,
        double tsMs)
    {
        if (!map.TryGetValue(entityId, out var list))
        {
            list = [];
            map[entityId] = list;
        }

        list.Add((x, y, z, yaw, tsMs));
    }

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "LibertyCore.sln")))
            {
                return dir;
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        return Directory.GetCurrentDirectory();
    }
}

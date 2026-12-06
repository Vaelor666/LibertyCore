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
        string floorGridPath = Path.Combine(repoRoot, "data", "nav", "zone_20212_floor.json");

        if (args.Contains("--dump-timing", StringComparer.OrdinalIgnoreCase))
        {
            DumpRetailPcapTiming(pcapPath);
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

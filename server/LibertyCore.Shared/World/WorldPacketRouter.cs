using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Security.Cryptography;
using System.Threading.Channels;
using Google.Protobuf;
using LibertyCore.Shared.Ipc;
using LibertyCore.Shared.Packets;
using LibertyCore.Shared.Persistence;
using LibertyCore.Shared.Protocol;
using LibertyCore.Shared.World;
using LibertyCore.World.Handlers;
using LibertyCore.World.Simulation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LibertyCore.World.Networking;

/// <summary>
/// Handles framed World TCP packets on ports 11000 (Unified Tutorial/Open-World) and 11003.
/// All S2C packets match captures/tcp_10000-11000-11003_live_20261205_231357.pcapng (plaintext proto3 + 0x12343987 LZ4 blocks).
/// </summary>
public sealed class WorldPacketRouter(
    ILogger<WorldPacketRouter> logger,
    ICharacterRepository characterRepository,
    WorldCommandChannel worldCommandChannel,
    IGameDataRepository? gameDataRepository = null,
    EquipmentAndWeaponHandler? equipmentHandler = null,
    TutorialDirector? tutorialDirector = null)
{
    private readonly EquipmentAndWeaponHandler _equipmentHandler =
        equipmentHandler ?? new EquipmentAndWeaponHandler(NullLogger<EquipmentAndWeaponHandler>.Instance, gameDataRepository);
    private readonly TutorialDirector _tutorialDirector =
        tutorialDirector ?? new TutorialDirector(NullLogger<TutorialDirector>.Instance, gameDataRepository);
    private readonly FloorElevationGrid _floorGrid = FloorElevationGrid.LoadFromCatalogOrDisk(gameDataRepository);
    public const uint TutorialZoneId = 20202;
    public const uint OpenWorldZoneId = 20212;

    private static readonly (float X, float Y, float Z) TutorialSpawn = (-856133.625f, 630478.1875f, -51117.01171875f);
    private static readonly (float X, float Y, float Z) OpenWorldSpawn = (-881360.25f, 617221.8125f, -43119.6171875f);

    public async ValueTask<bool> HandleFrameAsync(
        WorldSessionState session,
        RawPacketFrame frame,
        ChannelWriter<RawPacketFrame> outboundWriter,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        switch (frame.Opcode)
        {
            case WorldOpcodes.ZoneEnterRequestC2S:
                return await HandleZoneEnterAsync(session, frame.Payload, outboundWriter, cancellationToken).ConfigureAwait(false);

            case WorldOpcodes.ZoneSyncPingC2S:
                return HandleSyncPing(session, outboundWriter);

            case WorldOpcodes.ZoneFileTimePongC2S:
                logger.LogDebug(
                    "World [C2S] FileTimePong (0x{Opcode:X8}, {Len}B) on session {SessionId}.",
                    frame.Opcode,
                    frame.Payload.Length,
                    session.SessionId);
                return true;

            case WorldOpcodes.ZoneLeaveRequestC2S:
                // TODO: Unverified wire field — no S2C response observed in live 231357.pcapng; keep session cleanly logging leave notice until 0x12347F75 arrives.
                logger.LogInformation(
                    "World [C2S] LeaveRequest (0x{Opcode:X8}, {Len}B) on session {SessionId} (Zone={Zone}, Char={Char}).",
                    frame.Opcode,
                    frame.Payload.Length,
                    session.SessionId,
                    session.ZoneId,
                    session.CharacterName);
                return true;

            case WorldOpcodes.ZoneDisconnectNotifyC2S:
                logger.LogInformation(
                    "World [C2S] DisconnectNotify (0x{Opcode:X8}, {Len}B) closing session {SessionId}.",
                    frame.Opcode,
                    frame.Payload.Length,
                    session.SessionId);
                return false;

            case WorldOpcodes.ZoneMapEnterAckC2S:
                return await HandleMapEnterAckAsync(session, outboundWriter, cancellationToken).ConfigureAwait(false);

            case WorldOpcodes.ZoneMapLoadedAckC2S:
                return await HandleMapLoadedAckAsync(session, outboundWriter, cancellationToken).ConfigureAwait(false);

            case WorldOpcodes.ZoneReadyQuery10C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAck10S2C, ReadOnlyMemory<byte>.Empty));
                return true;

            case WorldOpcodes.ZoneReadyQuery11C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAck11S2C, ReadOnlyMemory<byte>.Empty));
                return true;

            case WorldOpcodes.ZoneReadyQuery13C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAck13S2C, ReadOnlyMemory<byte>.Empty));
                return true;

            case WorldOpcodes.ZoneReadyQuery1C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAck1S2C, new ZoneReadyInt5Reply { Value = 30 }.ToByteArray()));
                return true;

            case WorldOpcodes.ZoneReadyQuery2C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAck2S2C, new byte[] { 0x0A, 0x00 }));
                return true;

            case WorldOpcodes.ZoneReadyQuery3C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneEquipmentPresetTimersS2C, BuildEquipmentPresetTimers(session).ToByteArray()));
                return true;

            case WorldOpcodes.ZoneReadyQuery4C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAck4S2C, BuildScheduleTimers().ToByteArray()));
                return true;

            case WorldOpcodes.ZoneReadyQuery5C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAck5S2C, ReadOnlyMemory<byte>.Empty));
                return true;

            case WorldOpcodes.ZoneReadyQuery6C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAck6S2C, ReadOnlyMemory<byte>.Empty));
                return true;

            case WorldOpcodes.ZoneReadyQuery7C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAck7S2C, ReadOnlyMemory<byte>.Empty));
                return true;

            case WorldOpcodes.ZoneReadyQuery8C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAck8S2C, ReadOnlyMemory<byte>.Empty));
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadySubAck20S2C, ReadOnlyMemory<byte>.Empty));
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneStatusFlagNotifyS2C, new ZoneStatusFlagNotify { Value = ByteString.CopyFrom(0x00) }.ToByteArray()));
                return true;

            case WorldOpcodes.ZoneReadyQuery9C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAck9S2C, new ZoneReadyInt1Reply { Value = 2 }.ToByteArray()));
                return true;

            case WorldOpcodes.ZoneWeaponSwapRequestC2S:
                return HandleWeaponSwap(session, outboundWriter, frame.Opcode);

            case WorldOpcodes.ZoneClientStateNotifyC2S:
                // TODO: Unverified wire field — C2S 0x12347D81 (3-4B encrypted) fires when pressing Y (WeaponSwap) in local builds (124341/131835 logs); 0x12344436 remains the live 231357 swap opcode.
                if (session.CutsceneCompleted)
                {
                    return HandleWeaponSwap(session, outboundWriter, frame.Opcode);
                }

                logger.LogDebug(
                    "World [C2S] Pre-unlock state notify 0x{Opcode:X8} ({Len}B) on session {SessionId}.",
                    frame.Opcode,
                    frame.Payload.Length,
                    session.SessionId);
                return true;

            case WorldOpcodes.ZoneReadyQuery14C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAck14S2C, new byte[] { 0x12, 0x02, 0xA2, 0x01 }));
                return true;

            case WorldOpcodes.ZoneReadyQuery15C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAck15S2C, new ZoneGuildStubReply { Id1 = 100311u, Id2 = 50343939u }.ToByteArray()));
                return true;

            case WorldOpcodes.ZoneReadyQuery16C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAck16S2C, ReadOnlyMemory<byte>.Empty));
                return true;

            case WorldOpcodes.ZoneReadyQuery17C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAck17S2C, ReadOnlyMemory<byte>.Empty));
                return true;

            case WorldOpcodes.ZoneReadyQuery18C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAck18S2C, new byte[] { 0x22, 0x00 }));
                return true;

            case WorldOpcodes.ZoneReadyQuery19C2S:
                outboundWriter.TryWrite(new RawPacketFrame(
                    WorldOpcodes.ZoneReadyAck19S2C,
                    new ZoneAccountModeReply
                    {
                        WorldLabelNum = 992,
                        CharacterId = session.CharacterId,
                        Nested = new ZoneSlotTabEntry { TabId = 18 }
                    }.ToByteArray()));
                return true;

            case WorldOpcodes.ZoneReadyQuery20C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAck20S2C, ReadOnlyMemory<byte>.Empty));
                return true;

            case WorldOpcodes.ZoneCutsceneFinishC2S:
                return await HandleCutsceneFinishAsync(session, outboundWriter, cancellationToken).ConfigureAwait(false);

            case WorldOpcodes.ZoneTargetSelectC2S:
                return HandleTargetSelect(session, frame.Payload, outboundWriter);

            case WorldOpcodes.ZoneActionOrSkillCastC2S:
                return HandleSkillCast(session, frame.Payload, outboundWriter);

            case WorldOpcodes.ZoneSkillTriggerC2S:
                return HandleSkillTrigger(session, frame.Payload, outboundWriter);

            case WorldOpcodes.ZoneCombatStateToggleC2S:
                return HandleCombatStateToggle(session, outboundWriter);

            case WorldOpcodes.ZoneClientPresetC2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneClientPresetS2C, new ZoneLeaderboardReply { PageSize = 20, MaxCount = 1000 }.ToByteArray()));
                return true;

            case WorldOpcodes.ZoneClientPreset2C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneClientPreset2S2C, new ZoneLeaderboardReply { PageSize = 20, MaxCount = 1000 }.ToByteArray()));
                return true;

            case WorldOpcodes.ZoneClientPreset3C2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneClientPreset3S2C, new ZoneLeaderboardReply { PageSize = 20, MaxCount = 1000 }.ToByteArray()));
                return true;

            case WorldOpcodes.ZoneClientActionExtraC2S:
                // 15B encrypted action packet (observed on RMB/weapon action in local captures); dispatch RMB skill post-cutscene.
                if (session.CutsceneCompleted && (DateTimeOffset.UtcNow - session.LastSkillCastUtc) >= TimeSpan.FromMilliseconds(250))
                {
                    return HandleSkillCast(session, frame.Payload, outboundWriter, forceRmbSkill: true);
                }

                return true;

            case WorldOpcodes.ZoneClientSetupBlobC2S:
            case WorldOpcodes.ZoneClientReady1C2S:
            case WorldOpcodes.ZoneClientReady2C2S:
            case WorldOpcodes.ZoneClientReady3C2S:
            case WorldOpcodes.ZoneClientRuntimeSyncC2S:
            case WorldOpcodes.ZoneSecurityTelemetryC2S:
            case WorldOpcodes.ZoneClientMapMarkerC2S:
            case WorldOpcodes.ZoneTutorialPromptOpenC2S:
                logger.LogDebug(
                    "World [C2S] Post-spawn/tutorial notify 0x{Opcode:X8} ({Len}B) on session {SessionId}.",
                    frame.Opcode,
                    frame.Payload.Length,
                    session.SessionId);
                return true;

            case WorldOpcodes.ZoneTutorialPromptCloseC2S:
                return HandleTutorialPromptClose(session, outboundWriter);

            case WorldOpcodes.ZoneCutsceneSyncC2S:
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneCutsceneSyncAckS2C, ReadOnlyMemory<byte>.Empty));
                return true;

            case WorldOpcodes.ZoneDashMorphEquipC2S:
                session.ActiveMorphId = 1000202u;
                outboundWriter.TryWrite(new RawPacketFrame(
                    WorldOpcodes.ZoneDashMorphEquipAckS2C,
                    new ZoneMorphAckNotify { MorphId = 1000202u }.ToByteArray()));
                return true;

            case WorldOpcodes.ZoneGlideMorphEquipC2S:
                outboundWriter.TryWrite(new RawPacketFrame(
                    WorldOpcodes.ZoneGlideMorphEquipAckS2C,
                    new ZoneMorphAckNotify { MorphId = 1000402u }.ToByteArray()));
                return true;

            case WorldOpcodes.ZoneMorphActivateC2S:
                return HandleMorphActivate(session, outboundWriter);

            case WorldOpcodes.ZoneMorphCancelC2S:
                return HandleMorphCancel(session, outboundWriter);

            case WorldOpcodes.ZoneGrappleCastC2S:
                return HandleGrappleCast(session, outboundWriter);

            case WorldOpcodes.ZoneEntityWarpRequestC2S:
                return HandleEntityWarpRequest(session, outboundWriter);

            case WorldOpcodes.ZonePropInteract1C2S:
                outboundWriter.TryWrite(new RawPacketFrame(
                    WorldOpcodes.ZonePropInteract1S2C,
                    new ZonePropInteractReply
                    {
                        PropEntityId = 26279418UL,
                        Detail5 = new ZonePropInteractDetail { ItemOrActionId = 9000004u, Param2 = 1751954361u, Empty3 = ByteString.Empty }
                    }.ToByteArray()));
                return true;

            case WorldOpcodes.ZonePropInteract2C2S:
                outboundWriter.TryWrite(new RawPacketFrame(
                    WorldOpcodes.ZonePropInteract2S2C,
                    new ZonePropInteractReply
                    {
                        PropEntityId = 26279418UL,
                        StatusCode = 414,
                        Detail6 = new ZonePropInteractDetail { ItemOrActionId = 9000004u, Param2 = 1751954361u, Empty3 = ByteString.Empty }
                    }.ToByteArray()));
                return true;

            case WorldOpcodes.ZonePropInteract3C2S:
                return HandlePropInteractComplete(session, outboundWriter);

            case WorldOpcodes.ZoneNameCheckRequestC2S:
                return await HandleZoneNameCheckAsync(session, frame.Payload, outboundWriter, cancellationToken).ConfigureAwait(false);

            case WorldOpcodes.ZoneNameConfirmRequestC2S:
                return await HandleZoneNameConfirmAsync(session, frame.Payload, outboundWriter, cancellationToken).ConfigureAwait(false);

            case WorldOpcodes.ZoneMoveSyncC2S:
                return HandleMoveSync(session, frame.Payload, outboundWriter);

            case WorldOpcodes.ZoneEntityStopC2S:
                return HandleEntityStop(session, frame.Payload, outboundWriter);

            case WorldOpcodes.ZoneSplineMoveC2S:
                return HandleSplineMove(session, frame.Payload, outboundWriter);

            case 0x12347A4Fu:
            case 0x12347A4Cu:
                // TODO: Unverified wire field — 0B client movement/action state notifies observed in local logs; acknowledge cleanly without spamming warnings.
                logger.LogDebug(
                    "World [C2S] Client action state notify 0x{Opcode:X8} ({Len}B) on session {SessionId}.",
                    frame.Opcode,
                    frame.Payload.Length,
                    session.SessionId);
                return true;

            default:
                string hexDump = frame.Payload.IsEmpty
                    ? "<empty>"
                    : Convert.ToHexString(frame.Payload.Span);
                logger.LogWarning(
                    "Unknown World packet on port {Port} session {SessionId}: Opcode=0x{Opcode:X8}, Length={Length}, Hex={HexDump}",
                    session.ListenPort,
                    session.SessionId,
                    frame.Opcode,
                    frame.Payload.Length,
                    hexDump);
                worldCommandChannel.Writer.TryWrite(
                    new InboundPacketCommand(session.SessionId, new UnknownPacket(frame.Opcode, frame.Payload)));
                return true;
        }
    }

    public async ValueTask TriggerMapTransitionAsync(
        WorldSessionState session,
        uint targetZoneId,
        ChannelWriter<RawPacketFrame> outboundWriter,
        CancellationToken cancellationToken)
    {
        uint previousZone = session.ZoneId;
        ZoneTemplateRecord? zoneRecord = gameDataRepository is not null &&
            gameDataRepository.Zones.TryGetValue((int)targetZoneId, out ZoneTemplateRecord? zr) &&
            (zr.PosX != 0f || zr.PosY != 0f || zr.PosZ != 0f)
            ? zr
            : null;
        ZoneSafePointEntity? safePoint = gameDataRepository is not null
            ? await gameDataRepository.GetDefaultSafePointAsync((int)targetZoneId, cancellationToken).ConfigureAwait(false)
            : null;
        (float destX, float destY, float destZ) = zoneRecord is not null
            ? (zoneRecord.PosX, zoneRecord.PosY, zoneRecord.PosZ)
            : safePoint is not null
                ? (safePoint.PosX, safePoint.PosY, safePoint.PosZ)
                : (targetZoneId == TutorialZoneId ? TutorialSpawn : OpenWorldSpawn);

        var preload = new ZoneMapPreloadNotify
        {
            ZoneId = targetZoneId,
            UnknownField4 = 17.0f,
            UnknownField5 = 1,
            UnknownField6 = 7650000
        };

        uint destHeading = zoneRecord is { Yaw: > 0 }
            ? (uint)zoneRecord.Yaw
            : safePoint is { Yaw: > 0 }
                ? (uint)safePoint.Yaw
                : (targetZoneId == OpenWorldZoneId ? 109590u : session.Heading);

        var mapEnter = new ZoneMapEnterNotify
        {
            ZoneId = targetZoneId,
            Position = new WorldVector3 { X = destX, Y = destY, Z = destZ },
            InstanceGuid = 0x2826000000000000UL | session.ZoneId,
            PreviousZoneId = previousZone,
            ExitPosition = new WorldVector3 { X = session.X, Y = session.Y, Z = session.Z },
            UnknownField8 = 1,
            UnknownField9 = 7650000,
            Heading = destHeading
        };

        session.ZoneId = targetZoneId;
        session.X = destX;
        session.Y = destY;
        session.Z = destZ;
        session.Heading = destHeading;
        session.AnchorX = destX;
        session.AnchorY = destY;
        session.AnchorZ = destZ;
        session.HasPlaintextPosition = true;
        session.MapEnterAcked = false;
        session.SetupEmitted = false;
        session.PendingMapLoadedAck = false;
        session.PostSpawnUnlocked = false;
        session.CutsceneCompleted = false;
        session.CurrentTargetEntityId = 0;
        session.PrimaryCombatNpcEntityId = 0;
        session.SpawnedNpcs.Clear();

        await characterRepository
            .UpdateCharacterPositionAsync(session.CharacterId, (int)targetZoneId, destX, destY, destZ, cancellationToken)
            .ConfigureAwait(false);

        RawPacketFrame[] batch =
        [
            new RawPacketFrame(WorldOpcodes.ZoneMapPreloadNotifyS2C, preload.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneMapEnterNotifyS2C, mapEnter.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZonePlayerAppearanceNotifyS2C, BuildAppearanceNotify(session).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneCurrentZoneNotifyS2C, new ZoneCurrentZoneNotify { ZoneId = targetZoneId }.ToByteArray())
        ];

        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.Lz4BatchS2C, Lz4BlockCodec.EncodeBatchedFrames(batch)));

        logger.LogInformation(
            "World emitted map transition {PrevZone} -> {TargetZone} at ({X}, {Y}, {Z}) on session {SessionId}.",
            previousZone,
            targetZoneId,
            destX,
            destY,
            destZ,
            session.SessionId);
    }

    private async ValueTask<bool> HandleZoneEnterAsync(
        WorldSessionState session,
        ReadOnlyMemory<byte> payload,
        ChannelWriter<RawPacketFrame> outboundWriter,
        CancellationToken cancellationToken)
    {
        ZoneEnterRequest request;
        try
        {
            request = ZoneEnterRequest.Parser.ParseFrom(payload.Span);
        }
        catch (InvalidProtocolBufferException ex)
        {
            logger.LogWarning(
                "Malformed ZoneEnterRequest (0x{Opcode:X8}) on session {SessionId}: {Error}",
                WorldOpcodes.ZoneEnterRequestC2S,
                session.SessionId,
                ex.Message);
            return false;
        }

        string transferTicket = request.Ticket?.TransferTicket ?? string.Empty;
        CharacterEntity? character = null;
        string resolvedVia = "DefaultSession";
        if (!string.IsNullOrWhiteSpace(transferTicket))
        {
            character = await characterRepository.GetByTransferTicketAsync(transferTicket, cancellationToken).ConfigureAwait(false);
            if (character is not null)
            {
                resolvedVia = "TransferTicket";
            }
        }

        if (character is null)
        {
            character = await characterRepository.GetMostRecentAsync(null, cancellationToken).ConfigureAwait(false);
            if (character is not null)
            {
                resolvedVia = "MostRecentFallback";
            }
        }

        logger.LogDebug(
            "World [C2S] ZoneEnterRequest resolved Character={Name} (CharId={CharId}, Zone={ZoneId}, Source={Source}, Ticket={Ticket}) on session {SessionId}.",
            character?.Name ?? session.CharacterName,
            character?.CharacterId ?? (long)session.CharacterId,
            character?.ZoneId ?? (int)session.ZoneId,
            resolvedVia,
            string.IsNullOrWhiteSpace(transferTicket) ? "<none>" : transferTicket,
            session.SessionId);
        if (character is not null)
        {
            session.CharacterId = (ulong)character.CharacterId;
            session.CharacterName = character.Name;
            session.WorldId = character.WorldId;
            session.WorldCode = character.WorldCode;
            session.BodyType = character.BodyType;
            session.AppearanceBlob = character.AppearanceBlob.Length > 0 ? character.AppearanceBlob : new byte[200];
            session.ZoneId = (uint)(character.ZoneId > 0 ? character.ZoneId : (int)TutorialZoneId);
            session.X = character.PosX;
            session.Y = character.PosY;
            session.Z = character.PosZ;
            session.Heading = character.Yaw > 0 ? (uint)character.Yaw : 37864u;
            session.MaxHp = character.MaxHp > 0 ? character.MaxHp : 5562;
            session.CurrentHp = character.CurrentHp > 0 ? Math.Min(character.CurrentHp, session.MaxHp) : session.MaxHp;
            session.MaxMp = character.Level <= 1 ? 450 : (character.MaxMp > 0 ? character.MaxMp : 3000);
            session.CurrentMp = character.CurrentMp > 0 ? Math.Min(character.CurrentMp, session.MaxMp) : session.MaxMp;
            session.Equipment = character.EquipmentItems.ToArray();
            session.Inventory = character.InventoryItems.ToArray();
            session.Skills = character.Skills.ToArray();
        }

        session.MoveSpeed = gameDataRepository is not null
            ? await gameDataRepository.GetDefaultMoveSpeedAsync(cancellationToken).ConfigureAwait(false)
            : 600.0f;
        await EnsureSessionStarterCollectionsAsync(session, cancellationToken).ConfigureAwait(false);

        // Send [S2C] 0x12347F6F plaintext server key exchange (0x80000000 + 128B key blob, Base64-encoded to 176B).
        byte[] keyEnvelope = new byte[132];
        BinaryPrimitives.WriteUInt32LittleEndian(keyEnvelope, 128u);
        RandomNumberGenerator.Fill(keyEnvelope.AsSpan(4));
        keyEnvelope[4] &= 0x7F; // Ensure big-endian 1024-bit integer stays strictly below standard MSB-set primes.
        byte[] base64Blob = System.Text.Encoding.ASCII.GetBytes(Convert.ToBase64String(keyEnvelope));

        var keyExchange = new ZoneEnterKeyExchange
        {
            ServerKeyBlob = ByteString.CopyFrom(base64Blob)
        };
        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneEnterKeyExchangeS2C, keyExchange.ToByteArray()));
        session.KeyExchangeCompleted = true;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var timestamp = new GateTimestamp
        {
            Seconds = now.ToUnixTimeSeconds(),
            Nanos = (int)((now.Ticks % TimeSpan.TicksPerSecond) * 100)
        };

        var entityIndex = new ZoneEntityIndexNotify
        {
            EntityId = session.EntityId,
            EntityIndex = 182
        };

        var actorState = new ZoneActorStateNotify
        {
            StateHash = 1803970572u,
            EntityId = session.EntityId,
            SlotType = 2u,
            TargetEntityId = session.EntityId,
            StateFlagA = 1,
            StateFlagB = 1,
            LifeMode = 2,
            Transform = new WorldTransform
            {
                Position = new WorldVector3 { X = session.X, Y = session.Y, Z = session.Z },
                Heading = session.Heading
            },
            Sequence = 2,
            ActorFlags = 2
        };

        uint[] skillIds = session.Skills.Select(s => unchecked((uint)s.SkillId)).ToArray();
        var playerLoad = new ZonePlayerLoadResponse
        {
            EntityId = session.EntityId,
            CharacterName = session.CharacterName,
            CharacterId = session.CharacterId,
            SpawnPos = new WorldVector3 { X = session.X, Y = session.Y, Z = session.Z },
            WorldId = session.WorldId,
            WorldCode = session.WorldCode,
            BodyType = session.BodyType,
            AccountGuid = (ulong)(character?.CharacterGuid ?? 2892950275074428375L),
            UnknownField11 = 2,
            UnknownField18 = 1,
            UnknownField20 = 2,
            UnknownField31 = 1,
            UnknownField36 = 260,
            UnknownField40 = 40,
            PackedSkillIds = ByteString.CopyFrom(EncodePackedVarints(skillIds)),
            Stats = BuildPlayerStats(session),
            ActorState = new ZoneActorStateInline
            {
                StateHash = 1803970572u,
                EntityId = session.EntityId,
                SlotType = 2u,
                LifeMode = 2
            },
            EntityIndex = 182,
            UnknownField69 = 6,
            CurrentZoneId = session.ZoneId == TutorialZoneId ? 1000402 : (int)session.ZoneId,
            ServerLabel = "992",
            ServerTime = timestamp,
            UnknownField120 = 1080,
            UnknownField127 = 1,
            UnknownField128 = 100010,
            UnknownField130 = 1,
            UnknownField134 = 18,
            TutorialFlags137 = new ZoneBytePayloadWrapper { Data = ByteString.CopyFrom(BuildBitfield(128, (11, 0x08))) },
            TutorialFlags138 = new ZoneBytePayloadWrapper { Data = ByteString.CopyFrom(BuildBitfield(256, (1, 0x02))) },
            UnknownField149 = 120,
            UnknownField155 = 1,
            TutorialFlags156 = new ZoneBytePayloadWrapper { Data = ByteString.CopyFrom(new byte[64]) },
            TutorialFlags167 = ByteString.CopyFrom(BuildBitfield(128, (0, 0x06), (3, 0x40))),
            TutorialFlags168 = ByteString.CopyFrom(BuildBitfield(128, (0, 0x06), (3, 0x04))),
            SkillVariants = BuildSkillVariantTable(),
            UnlockedPresets181 = BuildUnlockedPresetsInfo()
        };

        foreach (uint sid in skillIds)
        {
            playerLoad.SkillRefs.Add(new ZoneSkillIdEntry { SkillId = sid });
        }

        foreach (CharacterEquipmentEntity eq in session.Equipment)
        {
            int itemSlot = StarterLoadoutSeed.StarterEquipment
                .FirstOrDefault(x => x.EquipSlot == eq.EquipSlot).ItemSlotIndex;
            playerLoad.GearItems.Add(new ZoneInventoryItem
            {
                ItemTemplateId = eq.ItemTemplateId,
                ItemGuid = (ulong)eq.ItemGuid,
                ContainerType = 2,
                SlotIndex = itemSlot,
                Quantity = 1,
                UnknownField26 = 2
            });
        }

        foreach (CharacterInventoryEntity inv in session.Inventory)
        {
            playerLoad.BagItems.Add(new ZoneInventoryItem
            {
                ItemTemplateId = inv.ItemTemplateId,
                ItemGuid = (ulong)inv.ItemGuid,
                ContainerType = 1,
                SlotIndex = inv.BagSlot,
                Quantity = inv.Quantity
            });
        }

        for (int tab = 1; tab <= 5; tab++)
        {
            playerLoad.SlotTabs144.Add(new ZoneSlotTabEntry { TabId = tab });
        }

        playerLoad.Limits147.Add(new ZoneLimitEntry { Value = 260 });
        playerLoad.Limits147.Add(new ZoneLimitEntry { Id = 1, Value = 600 });
        playerLoad.Limits147.Add(new ZoneLimitEntry { Id = 2, Value = 2000 });
        playerLoad.Limits147.Add(new ZoneLimitEntry { Id = 3, Value = 300 });
        playerLoad.Limits147.Add(new ZoneLimitEntry { Id = 4, Value = 240 });

        playerLoad.RegionFlags154.Add(new ZoneRegionFlagEntry { RegionId = 1000402u, Flag = 1 });
        playerLoad.RegionFlags154.Add(new ZoneRegionFlagEntry { Flag = 4 });
        playerLoad.RegionFlags154.Add(new ZoneRegionFlagEntry { Flag = 5 });

        var morphUnlocks = new ZoneMorphUnlockListNotify
        {
            Entries =
            {
                new ZoneMorphUnlockEntry { MorphOrAreaId = 1000202u },
                new ZoneMorphUnlockEntry { MorphOrAreaId = 2u },
                new ZoneMorphUnlockEntry { MorphOrAreaId = 1000402u },
                new ZoneMorphUnlockEntry { MorphOrAreaId = 1000002u }
            }
        };

        var timeString = new ZoneServerTimeStringNotify
        {
            ServerTimeText = now.ToString("yyyy-MM-dd HH:mm:ss")
        };

        var mapEnter = new ZoneMapEnterNotify
        {
            ZoneId = session.ZoneId,
            Position = new WorldVector3 { X = session.X, Y = session.Y, Z = session.Z },
            InstanceGuid = 0x2826000000000000UL | session.ZoneId,
            PreviousZoneId = session.ZoneId,
            UnknownField8 = 1,
            UnknownField9 = 7650000,
            Heading = session.Heading
        };

        RawPacketFrame[] spawnBatch =
        [
            new RawPacketFrame(WorldOpcodes.ZoneQuickslotBarPresetsNotifyS2C, BuildQuickslotBarPresets().ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActiveQuickslotPresetNotifyS2C, new ZoneActiveQuickslotPresetNotify { PresetId = 1 }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneEntityIndexNotifyS2C, entityIndex.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActorStateNotifyS2C, actorState.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneInputControlNotifyS2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZonePlayerLoadResponseS2C, playerLoad.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneMorphUnlockListNotifyS2C, morphUnlocks.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneServerTimeStringNotifyS2C, timeString.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneTickMarkerNotifyS2C, new ZoneTickMarkerNotify { TickId = 261, ServerTime = timestamp }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneGameplaySettingsNotifyS2C, BuildGameplaySettings().ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneEquipmentLoadoutNotifyS2C, BuildEquipmentLoadout(session).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActiveSkillGroupNotifyS2C, new ZoneActiveSkillGroupNotify { PackedSkillGroupIds = ByteString.CopyFrom(EncodePackedVarints(StarterLoadoutSeed.ActiveSkillGroupIds)) }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneSkillListNotifyS2C, BuildSkillList(session).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneSkillSummaryListNotifyS2C, BuildSkillSummaryList(session).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneMovementParamsNotifyS2C, BuildMovementParams().ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneReadySubAck1S2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneReadySubAck2S2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneReadySubAck3S2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneReadySubAck4S2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneReadySubAck5S2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneReadySubAck6S2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneReadySubAck7S2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneReadySubAck8S2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneReadySubAck9S2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneReadySubAck10S2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneReadySubAck11S2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneReadySubAck12S2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneReadySubAck13S2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneWorldTimeScheduleNotifyS2C, BuildWorldTimeSchedule(now.ToUnixTimeSeconds()).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneMapEnterNotifyS2C, mapEnter.ToByteArray())
        ];

        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.Lz4BatchS2C, Lz4BlockCodec.EncodeBatchedFrames(spawnBatch)));

        // Defer setupBatch (0x12346F78 Appearance, 0x12346E77 Vitals, 0x12346F66 Unlock) until [C2S] 0x12347A7E
        // arrives after UE4 finishes loading the zone map, matching live 231357.pcapng.
        session.MapEnterAcked = false;
        session.SetupEmitted = false;
        session.PendingMapLoadedAck = false;
        session.PostSpawnUnlocked = false;
        session.CutsceneCompleted = false;
        session.CurrentTargetEntityId = 0;
        session.PrimaryCombatNpcEntityId = 0;
        session.SpawnedNpcs.Clear();

        logger.LogInformation(
            "World [C2S] ZoneEnterRequest (0x{ReqOp:X8}, Ticket={Ticket}, Label={Label}) -> [S2C] KeyExchange + LZ4 Spawn (CharId={CharId}, Name={Name}, HP={Hp}/{MaxHp}, MP={Mp}/{MaxMp}, Gear={GearCount}, Skills={SkillCount}, Zone={Zone}, Pos=({X}, {Y}, {Z})) on session {SessionId}.",
            WorldOpcodes.ZoneEnterRequestC2S,
            transferTicket,
            request.SessionLabel,
            session.CharacterId,
            session.CharacterName,
            session.CurrentHp,
            session.MaxHp,
            session.CurrentMp,
            session.MaxMp,
            session.Equipment.Count,
            session.Skills.Count,
            session.ZoneId,
            session.X,
            session.Y,
            session.Z,
            session.SessionId);
        return true;
    }

    private bool HandleSyncPing(WorldSessionState session, ChannelWriter<RawPacketFrame> outboundWriter)
    {
        ulong tickUs = 168260000000000UL + (ulong)(session.ConnectedTimer.Elapsed.TotalMilliseconds * 1000.0);
        var reply = new ZoneServerSyncPing { ServerTickUs = tickUs };
        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneSyncPingS2C, reply.ToByteArray()));
        return true;
    }

    private async ValueTask<bool> HandleMapEnterAckAsync(
        WorldSessionState session,
        ChannelWriter<RawPacketFrame> outboundWriter,
        CancellationToken cancellationToken)
    {
        session.MapEnterAcked = true;
        if (!session.SetupEmitted)
        {
            await EmitPostMapLoadSetupAsync(session, outboundWriter, cancellationToken).ConfigureAwait(false);
        }

        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAckS2C, ReadOnlyMemory<byte>.Empty));

        if (session.PendingMapLoadedAck && !session.PostSpawnUnlocked)
        {
            await EmitPostSpawnUnlockAsync(session, outboundWriter, cancellationToken).ConfigureAwait(false);
            outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAckS2C, ReadOnlyMemory<byte>.Empty));
        }

        logger.LogInformation(
            "World [C2S] MapEnterAck (0x{Opcode:X8}) -> [S2C] AppearanceSetup + ZoneReadyAck at Zone={Zone} ({X}, {Y}, {Z}) on session {SessionId}.",
            WorldOpcodes.ZoneMapEnterAckC2S,
            session.ZoneId,
            session.X,
            session.Y,
            session.Z,
            session.SessionId);
        return true;
    }

    private async ValueTask<bool> HandleMapLoadedAckAsync(
        WorldSessionState session,
        ChannelWriter<RawPacketFrame> outboundWriter,
        CancellationToken cancellationToken)
    {
        if (!session.MapEnterAcked)
        {
            // Defer final unlock until 0x12347A7E confirms UE4 finished loading the level.
            session.PendingMapLoadedAck = true;
            outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAckS2C, ReadOnlyMemory<byte>.Empty));
            logger.LogInformation(
                "World [C2S] Early MapReady (0x{Opcode:X8}) before MapEnterAck -> [S2C] ZoneReadyAck (unlock deferred) on session {SessionId}.",
                WorldOpcodes.ZoneMapLoadedAckC2S,
                session.SessionId);
            return true;
        }

        if (!session.SetupEmitted)
        {
            await EmitPostMapLoadSetupAsync(session, outboundWriter, cancellationToken).ConfigureAwait(false);
        }

        await EmitPostSpawnUnlockAsync(session, outboundWriter, cancellationToken).ConfigureAwait(false);
        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneReadyAckS2C, ReadOnlyMemory<byte>.Empty));

        logger.LogInformation(
            "World [C2S] MapReady (0x{Opcode:X8}) -> [S2C] PostSpawnUnlock + ZoneReadyAck at Zone={Zone} ({X}, {Y}, {Z}) on session {SessionId}.",
            WorldOpcodes.ZoneMapLoadedAckC2S,
            session.ZoneId,
            session.X,
            session.Y,
            session.Z,
            session.SessionId);
        return true;
    }

    private async Task EmitPostMapLoadSetupAsync(
        WorldSessionState session,
        ChannelWriter<RawPacketFrame> outboundWriter,
        CancellationToken cancellationToken)
    {
        session.SetupEmitted = true;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var timestamp = new GateTimestamp
        {
            Seconds = now.ToUnixTimeSeconds(),
            Nanos = (int)((now.Ticks % TimeSpan.TicksPerSecond) * 100)
        };

        ulong visualGuid = (ulong)(session.Equipment.Count > 0 ? session.Equipment[^1].ItemGuid + 6L : 2892951727577603710L);
        byte[] packedVisual = EncodePackedVarints([visualGuid]);

        List<RawPacketFrame> setupBatch =
        [
            new RawPacketFrame(WorldOpcodes.ZonePlayerStatsUpdateS2C, BuildStatsDeltaVitalsA(session).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActorStateNotifyS2C, BuildActorControllerState(session, 1883608798u, slotType: 4u, targetEntityId: session.EntityId, lifeMode: 2, sequence: 4, includeTransform: false).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActorStateNotifyS2C, BuildActorControllerState(session, 1883534806u, slotType: 4u, targetEntityId: session.EntityId, lifeMode: 2, sequence: 6, includeTransform: false).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActorStateNotifyS2C, BuildActorControllerState(session, 1881173758u, slotType: 6u, targetEntityId: session.EntityId, lifeMode: 2, sequence: 8, includeTransform: false).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActorStateNotifyS2C, BuildActorControllerState(session, 1883633464u, slotType: 10u, targetEntityId: session.EntityId, lifeMode: 2, sequence: 12, includeTransform: false).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActorAttrTimerNotifyS2C, BuildActorAttrTimer(session, 1890502648u, 10, 2400, 2400, 2, 16).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZonePlayerAppearanceNotifyS2C, BuildAppearanceNotify(session, timestamp).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZonePlayerEntityReadyNotifyS2C, new ZonePlayerEntityReadyNotify { EntityId = session.EntityId }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneWeaponVisualSync1S2C, new ZoneWeaponVisualSyncNotify { PackedVisualGuids = ByteString.CopyFrom(packedVisual) }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneWeaponVisualSync2S2C, new ZoneWeaponVisualSyncNotify { PackedVisualGuids = ByteString.CopyFrom(packedVisual) }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZonePlayerStatsUpdateS2C, BuildStatsDeltaVitalsB(session).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneInputControlNotifyS2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneInputControlNotifyS2C, new ZoneInputControlNotify { UnknownField2 = 1 }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActiveSkillBarNotifyS2C, BuildActiveSkillBar(session, unlockAll: true).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneFeatureUnlockNotifyS2C, BuildFeatureUnlocks([148, 152, 142, 140, 120, 124, 122, 128]).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneReadySubAck14S2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneReadySubAck15S2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneReadySubAck16S2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneReadySubAck17S2C, ReadOnlyMemory<byte>.Empty)
        ];

        if (session.ZoneId == TutorialZoneId)
        {
            var cutsceneStart = new ZoneCutsceneStartNotify
            {
                Body = new ZoneCutsceneStartBody
                {
                    CutsceneName = "SNR_FI_CS_01_Nightmare",
                    Position = new WorldVector3 { X = session.X, Y = session.Y, Z = session.Z },
                    Heading = session.Heading,
                    ExtraTag = "None",
                    ServerTime = timestamp,
                    Flag6 = 1
                }
            };
            setupBatch.Add(new RawPacketFrame(WorldOpcodes.ZoneCutsceneStartNotifyS2C, cutsceneStart.ToByteArray()));
        }

        setupBatch.Add(new RawPacketFrame(WorldOpcodes.ZoneCurrentZoneNotifyS2C, new ZoneCurrentZoneNotify { ZoneId = session.ZoneId }.ToByteArray()));
        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.Lz4BatchS2C, Lz4BlockCodec.EncodeBatchedFrames([.. setupBatch])));
    }

    private async Task EmitPostSpawnUnlockAsync(
        WorldSessionState session,
        ChannelWriter<RawPacketFrame> outboundWriter,
        CancellationToken cancellationToken)
    {
        if (session.PostSpawnUnlocked)
        {
            return;
        }

        session.PostSpawnUnlocked = true;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var timestamp = new GateTimestamp
        {
            Seconds = now.ToUnixTimeSeconds(),
            Nanos = (int)((now.Ticks % TimeSpan.TicksPerSecond) * 100)
        };

        List<RawPacketFrame> unlockBatch =
        [
            new RawPacketFrame(WorldOpcodes.ZoneActorStateNotifyS2C, BuildActorControllerState(session, 1890514916u, slotType: 14u, targetEntityId: session.EntityId, lifeMode: 2, sequence: 20, includeTransform: false).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneEntityCombatStateNotifyS2C, BuildCombatState(session, timestamp).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActorAttrTimerNotifyS2C, BuildActorAttrTimer(session, 1890502648u, 34, 2400, 2400, 2, 22).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActorAttrTimerNotifyS2C, BuildActorAttrTimer(session, 4239782034u, 32, 20000, 20000, 16, 22).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActorStateLinkNotifyS2C, new ZoneActorStateLinkNotify { StateHash = 1890816116u, EntityId = session.EntityId, SlotType = 34, TargetEntityId = session.EntityId, ParentHash = 1891038500u }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActorStateLinkNotifyS2C, new ZoneActorStateLinkNotify { StateHash = 1883457472u, EntityId = session.EntityId, SlotType = 40, TargetEntityId = session.EntityId }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActorStateNotifyS2C, BuildActorControllerState(session, 1901294888u, slotType: 38u, targetEntityId: session.EntityId, lifeMode: 2, sequence: 34, includeTransform: true).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActorStateNotifyS2C, BuildActorControllerState(session, 1891494238u, slotType: 40u, targetEntityId: session.EntityId, lifeMode: 2, sequence: 36, includeTransform: true, stateFlagA: 162156, stateFlagB: 162156).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneTickMarkerNotifyS2C, new ZoneTickMarkerNotify { TickId = 279, ServerTime = timestamp }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneHudFlagsNotifyS2C, new ZoneHudFlagsNotify { TickId = 279, Body = new ZoneHudFlagsBody { F1 = 5, F2 = 18, F4 = 128, F5 = 128 } }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneCurrentZoneNotifyS2C, new ZoneCurrentZoneNotify { ZoneId = session.ZoneId }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneEquipmentPresetTimersS2C, BuildEquipmentPresetTimers(session).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActiveSkillBarNotifyS2C, BuildActiveSkillBar(session, unlockAll: true).ToByteArray())
        ];

        if (session.ZoneId == TutorialZoneId)
        {
            unlockBatch.Add(new RawPacketFrame(WorldOpcodes.ZoneFeatureUnlockNotifyS2C, BuildFeatureUnlocks([118]).ToByteArray()));
            unlockBatch.Add(new RawPacketFrame(WorldOpcodes.ZoneInputControlNotifyS2C, ReadOnlyMemory<byte>.Empty));
            unlockBatch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneQuestAcceptNotifyS2C,
                new ZoneQuestLifecycleNotify { QuestId = 7015825462339568901UL }.ToByteArray()));
        }
        else
        {
            unlockBatch.Add(new RawPacketFrame(WorldOpcodes.ZoneFeatureUnlockNotifyS2C, BuildFeatureUnlocks([148, 152, 142, 140, 120, 124, 128, 118]).ToByteArray()));
            unlockBatch.Add(new RawPacketFrame(WorldOpcodes.ZonePlayerUnlockPosNotifyS2C, new ZonePlayerUnlockPosNotify
            {
                EntityId = session.EntityId,
                Position = new WorldVector3 { X = session.X, Y = session.Y, Z = session.Z },
                Heading = session.Heading
            }.ToByteArray()));
            unlockBatch.Add(new RawPacketFrame(WorldOpcodes.ZoneInputControlNotifyS2C, new ZoneInputControlNotify { UnknownField2 = 1 }.ToByteArray()));
            unlockBatch.Add(new RawPacketFrame(WorldOpcodes.ZoneFeatureUnlockNotifyS2C, BuildFeatureUnlocks([122]).ToByteArray()));
            unlockBatch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneQuestAcceptNotifyS2C,
                new ZoneQuestLifecycleNotify { QuestId = 7015827489580451970UL }.ToByteArray()));
        }

        if (gameDataRepository is not null)
        {
            IReadOnlyList<StaticNpcSpawnEntity> npcSpawns = await gameDataRepository
                .GetStaticNpcSpawnsByZoneAsync((int)session.ZoneId, cancellationToken)
                .ConfigureAwait(false);
            foreach (StaticNpcSpawnEntity spawn in npcSpawns.Take(50))
            {
                NpcTemplateEntity? tmpl = await gameDataRepository
                    .GetNpcTemplateAsync(spawn.NpcId, cancellationToken)
                    .ConfigureAwait(false);
                NpcSpawnDefinition? def = null;
                gameDataRepository.CachedCatalog?.NpcSpawnsByEntity?.TryGetValue((ulong)spawn.Id, out def);
                ulong npcEntityId = def is not null
                    ? def.EntityId
                    : 26420000UL + (ulong)(Math.Abs(spawn.Id) % 100_000L);
                int npcMaxHp = def is { MaxHp: > 0 } ? def.MaxHp : (tmpl?.MaxHp > 0 ? tmpl.MaxHp : 2600);
                uint npcHeading = def is not null ? def.Yaw : unchecked((uint)Math.Max(0, spawn.Yaw));
                bool isHostile = def?.IsHostile ?? ((tmpl?.IsHostile == true) || IsVerifiedHostileTutorialNpc(spawn.NpcId));
                float runSpeed = def is { RunSpeed: > 0f } ? def.RunSpeed : (tmpl?.MoveSpeed > 0 ? tmpl.MoveSpeed : 400.0f);
                float walkSpeed = def is { WalkSpeed: > 0f } ? def.WalkSpeed : 220.0f;

                var npcState = new NpcRuntimeState
                {
                    EntityId = npcEntityId,
                    NpcTemplateId = spawn.NpcId,
                    MaxHp = npcMaxHp,
                    Level = def is { Level: > 0 } ? def.Level : (tmpl?.Level > 0 ? tmpl.Level : 18),
                    MoveSpeed = runSpeed,
                    WalkSpeed = walkSpeed,
                    RunSpeed = runSpeed,
                    PatrolWaypoints = def?.PatrolWaypoints ?? [],
                    PatrolWaypointIndex = def is { PatrolWaypoints.Count: >= 2 } ? 1 : 0,
                    AggroRangeCm = ResolveNpcAggroRangeCm(tmpl),
                    IsHostile = isHostile,
                    HomeX = spawn.PosX,
                    HomeY = spawn.PosY,
                    HomeZ = spawn.PosZ,
                    HomeHeading = npcHeading,
                    CurrentHp = npcMaxHp,
                    X = spawn.PosX,
                    Y = spawn.PosY,
                    Z = spawn.PosZ,
                    Heading = npcHeading
                };

                lock (session.SyncRoot)
                {
                    session.SpawnedNpcs[npcEntityId] = npcState;
                    if (spawn.NpcId == 2020018 || (session.PrimaryCombatNpcEntityId == 0 && isHostile))
                    {
                        session.PrimaryCombatNpcEntityId = npcEntityId;
                    }
                }

                unlockBatch.Add(new RawPacketFrame(WorldOpcodes.ZoneNpcSpawnNotifyS2C, BuildNpcSpawnNotify(npcState).ToByteArray()));
            }
        }

        unlockBatch.Add(new RawPacketFrame(WorldOpcodes.ZoneReadySubAck18S2C, ReadOnlyMemory<byte>.Empty));
        unlockBatch.Add(new RawPacketFrame(WorldOpcodes.ZoneReadySubAck19S2C, ReadOnlyMemory<byte>.Empty));
        unlockBatch.Add(new RawPacketFrame(WorldOpcodes.ZoneReadyAck20S2C, ReadOnlyMemory<byte>.Empty));

        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.Lz4BatchS2C, Lz4BlockCodec.EncodeBatchedFrames([.. unlockBatch])));
    }

    public async Task<int> RespawnZoneNpcsAsync(
        WorldSessionState session,
        List<RawPacketFrame> batch,
        CancellationToken cancellationToken)
    {
        lock (session.SyncRoot)
        {
            foreach (NpcRuntimeState existing in session.SpawnedNpcs.Values)
            {
                batch.Add(new RawPacketFrame(
                    WorldOpcodes.ZoneEntityDespawnNotifyS2C,
                    new ZoneEntityDespawnNotify { EntityId = existing.EntityId, Reason2 = 1 }.ToByteArray()));
            }

            session.SpawnedNpcs.Clear();
            session.RespawningNpcs.Clear();
            session.PendingPlayerHits.Clear();
            session.DefeatedTutorialNpcTemplates.Clear();
            session.PrimaryCombatNpcEntityId = 0;
            session.CurrentTargetEntityId = 0;
        }

        if (gameDataRepository is null)
        {
            return 0;
        }

        IReadOnlyList<StaticNpcSpawnEntity> npcSpawns = await gameDataRepository
            .GetStaticNpcSpawnsByZoneAsync((int)session.ZoneId, cancellationToken)
            .ConfigureAwait(false);
        int spawnedCount = 0;
        foreach (StaticNpcSpawnEntity spawn in npcSpawns.Take(50))
        {
            NpcTemplateEntity? tmpl = await gameDataRepository
                .GetNpcTemplateAsync(spawn.NpcId, cancellationToken)
                .ConfigureAwait(false);
            ulong npcEntityId = 26420000UL + (ulong)(Math.Abs(spawn.Id) % 100_000L);
            int npcMaxHp = tmpl?.MaxHp > 0 ? tmpl.MaxHp : 2600;
            uint npcHeading = unchecked((uint)Math.Max(0, spawn.Yaw));
            bool isHostile = (tmpl?.IsHostile == true) || IsVerifiedHostileTutorialNpc(spawn.NpcId);

            var npcState = new NpcRuntimeState
            {
                EntityId = npcEntityId,
                NpcTemplateId = spawn.NpcId,
                MaxHp = npcMaxHp,
                Level = tmpl?.Level > 0 ? tmpl.Level : 18,
                MoveSpeed = tmpl?.MoveSpeed > 0 ? tmpl.MoveSpeed : 400.0f,
                AggroRangeCm = ResolveNpcAggroRangeCm(tmpl),
                IsHostile = isHostile,
                HomeX = spawn.PosX,
                HomeY = spawn.PosY,
                HomeZ = spawn.PosZ,
                HomeHeading = npcHeading,
                CurrentHp = npcMaxHp,
                X = spawn.PosX,
                Y = spawn.PosY,
                Z = spawn.PosZ,
                Heading = npcHeading
            };

            lock (session.SyncRoot)
            {
                session.SpawnedNpcs[npcEntityId] = npcState;
                if (spawn.NpcId == 2020018 || (session.PrimaryCombatNpcEntityId == 0 && isHostile))
                {
                    session.PrimaryCombatNpcEntityId = npcEntityId;
                }
            }

            batch.Add(new RawPacketFrame(WorldOpcodes.ZoneNpcSpawnNotifyS2C, BuildNpcSpawnNotify(npcState).ToByteArray()));
            spawnedCount++;
        }

        return spawnedCount;
    }

    private async ValueTask<bool> HandleCutsceneFinishAsync(
        WorldSessionState session,
        ChannelWriter<RawPacketFrame> outboundWriter,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var timestamp = new GateTimestamp
        {
            Seconds = now.ToUnixTimeSeconds(),
            Nanos = (int)((now.Ticks % TimeSpan.TicksPerSecond) * 100)
        };

        // Handle mid-tutorial ("SNR_FI_CS_20_MeetYan") and final tutorial ("SNR_FI_CS_05_Barrack_B") cutscenes verified from 231357.pcapng.
        if (session.CutsceneCompleted)
        {
            if (string.Equals(session.ActiveCutsceneName, "SNR_FI_CS_20_MeetYan", StringComparison.Ordinal) &&
                session.ZoneId == TutorialZoneId)
            {
                session.ActiveCutsceneName = string.Empty;
                session.TutorialStage = 6;
                const ulong CutscenePropId = 26683464UL;
                WorldObjectRecord? cutsceneProp = _tutorialDirector.ResolveWorldObject(CutscenePropId);
                List<RawPacketFrame> bossEndBatch =
                [
                    new RawPacketFrame(WorldOpcodes.ZoneCutsceneStopNotifyS2C, new ZoneCutsceneStopNotify { CutsceneName = "SNR_FI_CS_20_MeetYan" }.ToByteArray()),
                    new RawPacketFrame(WorldOpcodes.ZoneInputControlNotifyS2C, new ZoneInputControlNotify { UnknownField2 = 1 }.ToByteArray()),
                    new RawPacketFrame(
                        WorldOpcodes.ZoneQuestCompleteNotifyS2C,
                        new ZoneQuestLifecycleNotify { QuestId = 7015825462339568901UL }.ToByteArray()),
                    new RawPacketFrame(WorldOpcodes.ZonePropDespawnNotifyS2C, new ZonePropDespawnNotify { PropEntityId = CutscenePropId, Reason = 1 }.ToByteArray()),
                    new RawPacketFrame(WorldOpcodes.ZonePropDespawnNotifyS2C, new ZonePropDespawnNotify { PropEntityId = 26492560UL, Reason = 1 }.ToByteArray()),
                    new RawPacketFrame(WorldOpcodes.ZonePropDespawnNotifyS2C, new ZonePropDespawnNotify { PropEntityId = 26489224UL, Reason = 1 }.ToByteArray())
                ];
                lock (session.SyncRoot)
                {
                    foreach (NpcRuntimeState boss in session.SpawnedNpcs.Values.Where(n => n.NpcTemplateId is 2020016 or 20060016))
                    {
                        bossEndBatch.Add(new RawPacketFrame(
                            WorldOpcodes.ZoneEntityDespawnNotifyS2C,
                            new ZoneEntityDespawnNotify { EntityId = boss.EntityId, Reason2 = 1 }.ToByteArray()));
                    }
                }

                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.Lz4BatchS2C, Lz4BlockCodec.EncodeBatchedFrames([.. bossEndBatch])));
                await TriggerMapTransitionAsync(session, OpenWorldZoneId, outboundWriter, cancellationToken).ConfigureAwait(false);
                logger.LogInformation(
                    "World [C2S] CutsceneFinish (SNR_FI_CS_20_MeetYan, Prop={PropId} [{Category}]) -> persisted & teleported to Open World zone {ZoneId} on session {SessionId}.",
                    CutscenePropId,
                    cutsceneProp?.Category ?? "fallback",
                    OpenWorldZoneId,
                    session.SessionId);
                return true;
            }

            if ((string.Equals(session.ActiveCutsceneName, "SNR_FI_CS_05_Barrack_B", StringComparison.Ordinal) ||
                 session.TutorialStage >= 5) &&
                session.ZoneId == TutorialZoneId)
            {
                session.ActiveCutsceneName = string.Empty;
                session.TutorialStage = 6;
                RawPacketFrame[] barrackFinishBatch =
                [
                    new RawPacketFrame(WorldOpcodes.ZoneCutsceneStopNotifyS2C, new ZoneCutsceneStopNotify { CutsceneName = "SNR_FI_CS_05_Barrack_B" }.ToByteArray()),
                    new RawPacketFrame(WorldOpcodes.ZoneInputControlNotifyS2C, new ZoneInputControlNotify { UnknownField2 = 1 }.ToByteArray()),
                    new RawPacketFrame(
                        WorldOpcodes.ZoneQuestCompleteNotifyS2C,
                        new ZoneQuestLifecycleNotify { QuestId = 7015825462339568901UL }.ToByteArray()),
                    new RawPacketFrame(WorldOpcodes.ZonePropDespawnNotifyS2C, new ZonePropDespawnNotify { PropEntityId = 26683464UL, Reason = 1 }.ToByteArray()),
                    new RawPacketFrame(WorldOpcodes.ZonePropDespawnNotifyS2C, new ZonePropDespawnNotify { PropEntityId = 26492560UL, Reason = 1 }.ToByteArray()),
                    new RawPacketFrame(WorldOpcodes.ZonePropDespawnNotifyS2C, new ZonePropDespawnNotify { PropEntityId = 26489224UL, Reason = 1 }.ToByteArray())
                ];
                outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.Lz4BatchS2C, Lz4BlockCodec.EncodeBatchedFrames(barrackFinishBatch)));
                await TriggerMapTransitionAsync(session, OpenWorldZoneId, outboundWriter, cancellationToken).ConfigureAwait(false);
                return true;
            }

            // Always emit input-control unlock on any cutscene skip/finish so player controls never freeze.
            outboundWriter.TryWrite(new RawPacketFrame(
                WorldOpcodes.ZoneInputControlNotifyS2C,
                new ZoneInputControlNotify { UnknownField2 = 1 }.ToByteArray()));
            return true;
        }

        session.CutsceneCompleted = true;
        session.ActiveCutsceneName = string.Empty;

        List<RawPacketFrame> finishBatch =
        [
            new RawPacketFrame(
                WorldOpcodes.ZonePlayerUnlockPosNotifyS2C,
                new ZonePlayerUnlockPosNotify
                {
                    EntityId = session.EntityId,
                    Position = new WorldVector3 { X = session.X, Y = session.Y, Z = session.Z },
                    Heading = session.Heading
                }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneCutsceneStopNotifyS2C, new ZoneCutsceneStopNotify { CutsceneName = "SNR_FI_CS_01_Nightmare" }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneInputControlNotifyS2C, new ZoneInputControlNotify { UnknownField2 = 1 }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActiveSkillBarNotifyS2C, BuildActiveSkillBar(session, unlockAll: true).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneFeatureUnlockNotifyS2C, BuildFeatureUnlocks([148, 152, 142, 140, 120, 124, 128, 118]).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneTutorialStepNotifyS2C, _tutorialDirector.BuildTutorialStepNotify("1_Tutorial_FI_Combat_00").ToByteArray()),
            // Unlock WASD locomotion immediately on tutorial start (1_Tutorial_FI_Combat_00 alone restricts WASD client-side until 2_Tutorial_FI_Move_00).
            new RawPacketFrame(WorldOpcodes.ZoneTutorialStepNotifyS2C, _tutorialDirector.BuildTutorialStepNotify("2_Tutorial_FI_Move_00").ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneFeatureUnlockNotifyS2C, BuildFeatureUnlocks([122]).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZonePlayerStatsUpdateS2C, BuildStatsDeltaVitalsC(session).ToByteArray()),
            new RawPacketFrame(
                WorldOpcodes.ZoneActorStateRemoveNotifyS2C,
                new ZoneActorStateRemoveNotify
                {
                    StateHash = 1891494238u,
                    EntityId = session.EntityId,
                    SlotType = 40u,
                    TargetEntityId = session.EntityId,
                    Sequence = 36,
                    Flag6 = 1
                }.ToByteArray()),
            new RawPacketFrame(
                WorldOpcodes.ZoneActorStateRemoveNotifyS2C,
                new ZoneActorStateRemoveNotify
                {
                    StateHash = 1901294888u,
                    EntityId = session.EntityId,
                    SlotType = 38u,
                    TargetEntityId = session.EntityId,
                    Sequence = 34,
                    Flag6 = 1
                }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActorStateNotifyS2C, BuildActorControllerState(session, 1895180990u, slotType: 44u, targetEntityId: session.EntityId, lifeMode: 2, sequence: 44, includeTransform: false).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneTargetRelationNotifyS2C, new ZoneTargetRelationNotify { EntityId = session.EntityId, Flag2 = 2 }.ToByteArray())
        ];

        if (session.SpawnedNpcs.TryGetValue(session.PrimaryCombatNpcEntityId, out NpcRuntimeState? npc))
        {
            finishBatch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneTargetSelectNotifyS2C,
                new ZoneTargetSelectNotify
                {
                    SourceEntityId = npc.EntityId,
                    TargetEntityId = session.EntityId,
                    Mode3 = 2,
                    OwnerEntityId = 1,
                    Mode5 = 2
                }.ToByteArray()));
            finishBatch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneTargetRelationNotifyS2C,
                new ZoneTargetRelationNotify
                {
                    EntityId = npc.EntityId,
                    Flag2 = 2
                }.ToByteArray()));
            finishBatch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneNpcMoveToNotifyS2C,
                new ZoneNpcMoveToNotify
                {
                    EntityId = npc.EntityId,
                    Transform = new WorldTransform
                    {
                        Position = new WorldVector3 { X = npc.X, Y = npc.Y, Z = npc.Z },
                        Heading = npc.Heading
                    }
                }.ToByteArray()));
            finishBatch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneEntityCombatStateNotifyS2C,
                new ZoneEntityCombatStateNotify
                {
                    EntityId = npc.EntityId,
                    Sequence = 8,
                    StateHash = 1895214766u,
                    TimerA = 5140,
                    TimerB = 4000,
                    Transform = new WorldTransform
                    {
                        Position = new WorldVector3 { X = npc.X, Y = npc.Y, Z = npc.Z },
                        Heading = npc.Heading
                    },
                    PositionOnly = new WorldTransform
                    {
                        Position = new WorldVector3 { X = session.X, Y = session.Y, Z = session.Z }
                    },
                    OwnerOrFlag = session.EntityId,
                    ServerTime = timestamp
                }.ToByteArray()));

            lock (session.SyncRoot)
            {
                npc.IsAggroed = true;
                npc.NpcCastSequence = 8;
                npc.PendingSkillHash = 1895214766u;
                npc.PendingEffectId = 1894885580u;
                npc.PendingDamage = 64;
                npc.PendingHitTimeMs = 1800;
                npc.PendingHitAtUtc = now.AddMilliseconds(900);
                npc.NextMoveUtc = now.AddMilliseconds(400);
                npc.NextAttackUtc = now.AddMilliseconds(2800);
            }
        }

        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.Lz4BatchS2C, Lz4BlockCodec.EncodeBatchedFrames([.. finishBatch])));
        logger.LogInformation(
            "World [C2S] CutsceneFinish (0x{Opcode:X8}) -> [S2C] PostCutsceneUnlock + CombatActivation (TargetNpc={TargetNpc}) on session {SessionId}.",
            WorldOpcodes.ZoneCutsceneFinishC2S,
            session.PrimaryCombatNpcEntityId,
            session.SessionId);
        return true;
    }

    private bool HandleTutorialPromptClose(
        WorldSessionState session,
        ChannelWriter<RawPacketFrame> outboundWriter)
    {
        string[] prompts =
        [
            "CD_Tutorial_DefenceAction_001",
            "CD_Tutorial_DashPolymorph_001",
            "CD_Tutorial_PCName_001",
            "CD_Tutorial_Map_001"
        ];

        int idx = Math.Clamp(session.TutorialPromptIndex, 0, prompts.Length - 1);
        string codexId = prompts[idx];
        session.TutorialPromptIndex++;

        List<RawPacketFrame> batch =
        [
            new RawPacketFrame(WorldOpcodes.ZoneInputControlNotifyS2C, new ZoneInputControlNotify { UnknownField2 = 1 }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneCodexDialogNotifyS2C, new ZoneCodexDialogNotify { CodexId = codexId }.ToByteArray())
        ];

        if (idx == 1)
        {
            // Unlock Dash & Glide morphs on CD_Tutorial_DashPolymorph_001 completion (231357.pcapng [1441..1512]).
            batch.Add(new RawPacketFrame(WorldOpcodes.ZoneGlideMorphEquipAckS2C, new ZoneMorphAckNotify { MorphId = 1000402u }.ToByteArray()));
            batch.Add(new RawPacketFrame(WorldOpcodes.ZoneDashMorphEquipAckS2C, new ZoneMorphAckNotify { MorphId = 1000202u }.ToByteArray()));
        }
        else if (idx == 3 && session.ZoneId == TutorialZoneId)
        {
            // After CD_Tutorial_Map_001, trigger final tutorial cutscene SNR_FI_CS_05_Barrack_B -> 20212 transition (231357.pcapng [3001]).
            session.ActiveCutsceneName = "SNR_FI_CS_05_Barrack_B";
            DateTimeOffset now = DateTimeOffset.UtcNow;
            batch.Add(new RawPacketFrame(
                WorldOpcodes.ZoneCutsceneStartNotifyS2C,
                new ZoneCutsceneStartNotify
                {
                    Body = new ZoneCutsceneStartBody
                    {
                        CutsceneName = "SNR_FI_CS_05_Barrack_B",
                        Position = ToWorldVector3(ResolveSafeSpawn(OpenWorldZoneId)),
                        Heading = 109700u,
                        ExtraTag = "None",
                        ServerTime = new GateTimestamp
                        {
                            Seconds = now.ToUnixTimeSeconds(),
                            Nanos = (int)((now.Ticks % TimeSpan.TicksPerSecond) * 100)
                        },
                        Flag6 = 1
                    }
                }.ToByteArray()));
        }

        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.Lz4BatchS2C, Lz4BlockCodec.EncodeBatchedFrames([.. batch])));
        logger.LogInformation(
            "World [C2S] TutorialPromptClose (0x{Opcode:X8}) -> [S2C] Codex={CodexId} (Idx={Idx}) on session {SessionId}.",
            WorldOpcodes.ZoneTutorialPromptCloseC2S,
            codexId,
            idx,
            session.SessionId);
        return true;
    }

    private bool HandleMorphActivate(
        WorldSessionState session,
        ChannelWriter<RawPacketFrame> outboundWriter)
    {
        uint morphId;
        float morphMoveSpeed = 1000.0f;
        float morphSpeedScale = 1.35f;
        int seqA;
        int seqB;
        lock (session.SyncRoot)
        {
            morphId = session.ActiveMorphId != 0 ? session.ActiveMorphId : 1000202u;
            if (gameDataRepository is not null &&
                gameDataRepository.Morphs.TryGetValue((int)morphId, out MorphTemplateRecord? morphRecord) &&
                morphRecord.MoveSpeed > 0f)
            {
                morphMoveSpeed = morphRecord.MoveSpeed;
                morphSpeedScale = Math.Clamp(morphRecord.MoveSpeed / 600.0f, 1.0f, 2.5f);
            }

            session.IsMorphed = true;
            session.MoveSpeed = morphMoveSpeed;
            session.DashGraceUntilUtc = DateTimeOffset.UtcNow.AddSeconds(5);
            seqA = session.ActorStateSequence += 2;
            seqB = session.ActorStateSequence += 2;
            session.MorphStateSeqA = seqA;
            session.MorphStateSeqB = seqB;
        }

        // Verified byte-for-byte from 231357.pcapng [1619..1628]:
        // C2S 0x1234444F -> S2C 0x12344440 (0B) + 0x12346FD7 (speed scale) + 0x12344A7B (1926950088)
        // + 0x12346F36 (morph_id=1000202 low-profile wolf capsule) + 0x12344A7B (1900079508) + 0x12346E77.
        var physics = new ZoneMorphPhysicsBlock
        {
            SpeedScale = new ZoneMorphFloatVal { Value = morphSpeedScale },
            HeightScale = new ZoneMorphFloatVal { Value = 1.0f }
        };

        RawPacketFrame[] batch =
        [
            new RawPacketFrame(WorldOpcodes.ZoneMorphActivateAckS2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(WorldOpcodes.ZoneMorphPhysicsNotifyS2C, new ZoneMorphPhysicsNotify { Physics = physics }.ToByteArray()),
            new RawPacketFrame(
                WorldOpcodes.ZoneActorStateNotifyS2C,
                BuildActorControllerState(session, 1926950088u, slotType: 286u, targetEntityId: session.EntityId, lifeMode: 2, sequence: seqA, includeTransform: false).ToByteArray()),
            new RawPacketFrame(
                WorldOpcodes.ZoneMorphTransformNotifyS2C,
                new ZoneMorphTransformNotify
                {
                    EntityId = session.EntityId,
                    MorphId = morphId,
                    Flag6 = 1,
                    Physics = physics
                }.ToByteArray()),
            new RawPacketFrame(
                WorldOpcodes.ZoneActorStateNotifyS2C,
                BuildActorControllerState(session, 1900079508u, slotType: 284u, targetEntityId: session.EntityId, lifeMode: 2, sequence: seqB, includeTransform: false).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZonePlayerStatsUpdateS2C, BuildStatsDeltaVitalsB(session).ToByteArray())
        ];
        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.Lz4BatchS2C, Lz4BlockCodec.EncodeBatchedFrames(batch)));
        logger.LogInformation(
            "World [C2S] DashMorphActivate (0x{Opcode:X8}) -> [S2C] 0x{Ack:X8} + 0x{Xform:X8} (MorphId={MorphId}, Speed={Speed}) on session {SessionId}.",
            WorldOpcodes.ZoneMorphActivateC2S,
            WorldOpcodes.ZoneMorphActivateAckS2C,
            WorldOpcodes.ZoneMorphTransformNotifyS2C,
            morphId,
            session.MoveSpeed,
            session.SessionId);
        return true;
    }

    private bool HandleMorphCancel(
        WorldSessionState session,
        ChannelWriter<RawPacketFrame> outboundWriter)
    {
        uint morphId;
        int seqA;
        int seqB;
        lock (session.SyncRoot)
        {
            session.IsMorphed = false;
            session.MoveSpeed = 600.0f;
            morphId = session.ActiveMorphId != 0 ? session.ActiveMorphId : 1000202u;
            seqA = session.MorphStateSeqA > 0 ? session.MorphStateSeqA : 228;
            seqB = session.MorphStateSeqB > 0 ? session.MorphStateSeqB : 240;
            session.MorphStateSeqA = 0;
            session.MorphStateSeqB = 0;
        }

        // Verified byte-for-byte from 231357.pcapng [1513..1524]:
        // C2S 0x12344441 -> S2C 0x12344442 (#2=1000202) + 0x12346F72 (6010 @ 2000ms) + 0x12344A7C (1926950088)
        // + 0x12346FD7 (0B) + 0x12346F36 (morph_id=2 human) + 0x12344A7C (1900079508) + 0x12346E77.
        var morphCooldown = new ZoneTutorialFeatureUnlockNotify
        {
            Entries = { new ZoneFeatureUnlockEntry { FeatureId = 6010, DurationMs = 2000, RemainingMs = 2000 } }
        };

        RawPacketFrame[] batch =
        [
            new RawPacketFrame(WorldOpcodes.ZoneMorphCancelAckS2C, new ZoneMorphAckNotify { MorphId = morphId }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneFeatureUnlockNotifyS2C, morphCooldown.ToByteArray()),
            new RawPacketFrame(
                WorldOpcodes.ZoneActorStateRemoveNotifyS2C,
                new ZoneActorStateRemoveNotify
                {
                    StateHash = 1926950088u,
                    EntityId = session.EntityId,
                    SlotType = 286u,
                    TargetEntityId = session.EntityId,
                    Sequence = seqA,
                    Flag6 = 1
                }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneMorphPhysicsNotifyS2C, ReadOnlyMemory<byte>.Empty),
            new RawPacketFrame(
                WorldOpcodes.ZoneMorphTransformNotifyS2C,
                new ZoneMorphTransformNotify
                {
                    EntityId = session.EntityId,
                    MorphId = 2u,
                    Flag6 = 1
                }.ToByteArray()),
            new RawPacketFrame(
                WorldOpcodes.ZoneActorStateRemoveNotifyS2C,
                new ZoneActorStateRemoveNotify
                {
                    StateHash = 1900079508u,
                    EntityId = session.EntityId,
                    SlotType = 284u,
                    TargetEntityId = session.EntityId,
                    Sequence = seqB,
                    Flag6 = 1
                }.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZonePlayerStatsUpdateS2C, BuildStatsDeltaVitalsB(session).ToByteArray())
        ];
        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.Lz4BatchS2C, Lz4BlockCodec.EncodeBatchedFrames(batch)));
        logger.LogInformation(
            "World [C2S] DashMorphCancel (0x{Opcode:X8}) -> [S2C] 0x{Ack:X8} + 0x{Xform:X8} (Human=2, Speed=600) on session {SessionId}.",
            WorldOpcodes.ZoneMorphCancelC2S,
            WorldOpcodes.ZoneMorphCancelAckS2C,
            WorldOpcodes.ZoneMorphTransformNotifyS2C,
            session.SessionId);
        return true;
    }

    private bool HandlePropInteractComplete(
        WorldSessionState session,
        ChannelWriter<RawPacketFrame> outboundWriter)
    {
        const ulong ForgePropEntityId = 26279418UL;
        WorldObjectRecord? propRecord = gameDataRepository is not null &&
            gameDataRepository.WorldObjects.TryGetValue(ForgePropEntityId, out WorldObjectRecord? foundProp)
            ? foundProp
            : null;
        // Verified in 231357.pcapng [2767..2783]: acknowledge forge prop 26279418, emit CD_Tutorial_Map_001 prompt,
        // refresh active skill bar, unlock input control, and despawn the interacted prop cleanly.
        RawPacketFrame[] batch =
        [
            new RawPacketFrame(
                WorldOpcodes.ZonePropInteract3S2C,
                new ZonePropInteractReply
                {
                    PropEntityId = ForgePropEntityId,
                    Detail5 = new ZonePropInteractDetail { ItemOrActionId = 18000008u }
                }.ToByteArray()),
            new RawPacketFrame(
                WorldOpcodes.ZoneCodexPromptTriggerS2C,
                new ZoneCodexDialogNotify { CodexId = "CD_Tutorial_Map_001" }.ToByteArray()),
            new RawPacketFrame(
                WorldOpcodes.ZoneActiveSkillBarNotifyS2C,
                BuildActiveSkillBar(session, unlockAll: true).ToByteArray()),
            new RawPacketFrame(
                WorldOpcodes.ZoneInputControlNotifyS2C,
                new ZoneInputControlNotify { UnknownField2 = 1 }.ToByteArray()),
            new RawPacketFrame(
                WorldOpcodes.ZonePropDespawnPrepareS2C,
                new ZonePropDespawnPrepareNotify { PropEntityId = ForgePropEntityId }.ToByteArray()),
            new RawPacketFrame(
                WorldOpcodes.ZonePropDespawnNotifyS2C,
                new ZonePropDespawnNotify { PropEntityId = ForgePropEntityId, Reason = 1 }.ToByteArray())
        ];
        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.Lz4BatchS2C, Lz4BlockCodec.EncodeBatchedFrames(batch)));
        logger.LogInformation(
            "World [C2S] PropInteract3 (0x{Opcode:X8}) -> despawned prop {PropId} (CatalogCategory={Category}) + unlocked controls on session {SessionId}.",
            WorldOpcodes.ZonePropInteract3C2S,
            ForgePropEntityId,
            propRecord?.Category ?? "fallback",
            session.SessionId);
        return true;
    }

    private bool HandleGrappleCast(
        WorldSessionState session,
        ChannelWriter<RawPacketFrame> outboundWriter)
    {
        float x;
        float y;
        float z;
        uint heading;
        int castSeq;
        int actionSlot;
        ulong targetId;
        lock (session.SyncRoot)
        {
            x = session.HasPlaintextPosition ? session.X : session.AnchorX;
            y = session.HasPlaintextPosition ? session.Y : session.AnchorY;
            z = session.HasPlaintextPosition ? session.Z : session.AnchorZ;
            if (x == 0f && y == 0f && z == 0f)
            {
                (x, y, z) = ResolveSafeSpawn(session.ZoneId);
            }

            heading = session.Heading;
            castSeq = session.CastSequence += 6;
            actionSlot = session.ActionSlotSequence += 2;
            targetId = session.CurrentTargetEntityId > 1 ? session.CurrentTargetEntityId : 1UL;
            session.DashGraceUntilUtc = DateTimeOffset.UtcNow.AddSeconds(3);
        }

        // Verified 62B 0x12344444 payload from 231357.pcapng [1288].
        var ack = new ZoneSkillChargeAck
        {
            CasterEntityId = session.EntityId,
            SkillHash = 1929163952u,
            CastSequence = castSeq,
            ActionSlot3 = actionSlot,
            Heading = heading,
            TargetEntityId = targetId,
            RangeCm = 2172.0f,
            Transform = new WorldTransform
            {
                Position = new WorldVector3 { X = x, Y = y, Z = z },
                Heading = heading
            },
            TimerA = 4860,
            TimerB = 2430,
            TimerC = 1350
        };
        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneGrappleCastAckS2C, ack.ToByteArray()));
        logger.LogDebug(
            "World [C2S] GrappleCast (0x{Opcode:X8}) -> [S2C] 0x{Ack:X8} (Seq={Seq}) on session {SessionId}.",
            WorldOpcodes.ZoneGrappleCastC2S,
            WorldOpcodes.ZoneGrappleCastAckS2C,
            castSeq,
            session.SessionId);
        return true;
    }

    private bool HandleEntityWarpRequest(
        WorldSessionState session,
        ChannelWriter<RawPacketFrame> outboundWriter)
    {
        float x;
        float y;
        float z;
        uint heading;
        lock (session.SyncRoot)
        {
            // Verified in 231357.pcapng [2356]->[2359]: grapple/traversal warp in Tutorial Zone 20202 lands on the
            // Courtyard Boss arena (-861240.06, 652510.94, -51142.94) and updates authoritative position cleanly.
            if (session.ZoneId == TutorialZoneId && session.TutorialStage >= 3)
            {
                x = -861240.0625f;
                y = 652510.9375f;
                z = -51142.9375f;
                heading = 16558u;
            }
            else
            {
                x = session.HasPlaintextPosition ? session.X : session.AnchorX;
                y = session.HasPlaintextPosition ? session.Y : session.AnchorY;
                z = session.HasPlaintextPosition ? session.Z : session.AnchorZ;
                if (x == 0f && y == 0f && z == 0f)
                {
                    (x, y, z) = ResolveSafeSpawn(session.ZoneId);
                }

                heading = session.Heading;
            }

            session.X = x;
            session.Y = y;
            session.Z = z;
            session.AnchorX = x;
            session.AnchorY = y;
            session.AnchorZ = z;
            session.Heading = heading;
            session.DashGraceUntilUtc = DateTimeOffset.UtcNow.AddSeconds(3);
            session.EncryptedMoveCreditCm = 0.0f;
            session.EncryptedStepsWithoutCast = 0;
        }

        outboundWriter.TryWrite(new RawPacketFrame(
            WorldOpcodes.ZoneEntityWarpNotifyS2C,
            new ZoneEntityWarpNotify
            {
                EntityId = session.EntityId,
                Transform = new WorldTransform
                {
                    Position = new WorldVector3 { X = x, Y = y, Z = z },
                    Heading = heading
                }
            }.ToByteArray()));
        return true;
    }

    private async ValueTask<bool> HandleZoneNameCheckAsync(
        WorldSessionState session,
        ReadOnlyMemory<byte> payload,
        ChannelWriter<RawPacketFrame> outboundWriter,
        CancellationToken cancellationToken)
    {
        // TODO: Unverified wire field — post-0x12347F6F C2S payloads are stream-encrypted; parse plaintext if unencrypted.
        if (TryParseProto(payload.Span, ZoneNameCheckRequest.Parser, out ZoneNameCheckRequest? req) &&
            !string.IsNullOrWhiteSpace(req.CharacterName))
        {
            bool available = await characterRepository
                .IsNameAvailableAsync(session.WorldCode, req.CharacterName, cancellationToken)
                .ConfigureAwait(false);
            var response = new ZoneNameCheckResponse
            {
                CharacterName = req.CharacterName,
                ErrorCode = available ? 0 : 7
            };
            outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneNameCheckResponseS2C, response.ToByteArray()));
            logger.LogInformation(
                "World [C2S] ZoneNameCheck (0x{Req:X8}, Name={Name}, Available={Available}) -> [S2C] 0x{Res:X8} on session {SessionId}.",
                WorldOpcodes.ZoneNameCheckRequestC2S,
                req.CharacterName,
                available,
                WorldOpcodes.ZoneNameCheckResponseS2C,
                session.SessionId);
        }
        else
        {
            // Stream-encrypted C2S payload: acknowledge availability using the session's current name so the tutorial naming dialog never hangs.
            var fallback = new ZoneNameCheckResponse
            {
                CharacterName = session.CharacterName,
                ErrorCode = 0
            };
            outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneNameCheckResponseS2C, fallback.ToByteArray()));
            logger.LogDebug(
                "World [C2S] ZoneNameCheck (0x{Req:X8}, encrypted {Len}B) -> [S2C] 0x{Res:X8} (Available=True, Name={Name}) on session {SessionId}.",
                WorldOpcodes.ZoneNameCheckRequestC2S,
                payload.Length,
                WorldOpcodes.ZoneNameCheckResponseS2C,
                session.CharacterName,
                session.SessionId);
        }

        return true;
    }

    private async ValueTask<bool> HandleZoneNameConfirmAsync(
        WorldSessionState session,
        ReadOnlyMemory<byte> payload,
        ChannelWriter<RawPacketFrame> outboundWriter,
        CancellationToken cancellationToken)
    {
        // TODO: Unverified wire field — post-0x12347F6F C2S payloads are stream-encrypted; parse plaintext if unencrypted.
        if (TryParseProto(payload.Span, ZoneCharacterNameConfirmRequest.Parser, out ZoneCharacterNameConfirmRequest? req) &&
            !string.IsNullOrWhiteSpace(req.CharacterName))
        {
            session.CharacterName = req.CharacterName.Trim();
            await characterRepository
                .UpdateCharacterNameAsync(session.CharacterId, session.CharacterName, cancellationToken)
                .ConfigureAwait(false);

            var response = new ZoneCharacterNameConfirmResponse
            {
                CharacterName = session.CharacterName,
                UnknownField4 = 1
            };
            outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneNameConfirmResponseS2C, response.ToByteArray()));
            logger.LogInformation(
                "World [C2S] ZoneNameConfirm (0x{Req:X8}, Name={Name}) -> [S2C] 0x{Res:X8} on session {SessionId}.",
                WorldOpcodes.ZoneNameConfirmRequestC2S,
                session.CharacterName,
                WorldOpcodes.ZoneNameConfirmResponseS2C,
                session.SessionId);
        }
        else
        {
            // Stream-encrypted C2S payload: confirm with the session's current name so tutorial progression continues cleanly.
            var fallback = new ZoneCharacterNameConfirmResponse
            {
                CharacterName = session.CharacterName,
                UnknownField4 = 1
            };
            outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneNameConfirmResponseS2C, fallback.ToByteArray()));
            logger.LogDebug(
                "World [C2S] ZoneNameConfirm (0x{Req:X8}, encrypted {Len}B) -> [S2C] 0x{Res:X8} (Name={Name}) on session {SessionId}.",
                WorldOpcodes.ZoneNameConfirmRequestC2S,
                payload.Length,
                WorldOpcodes.ZoneNameConfirmResponseS2C,
                session.CharacterName,
                session.SessionId);
        }

        return true;
    }

    /// <summary>
    /// Restores full HP/MP and teleports the character to the verified safe respawn point for the current zone.
    /// // TODO: Unverified wire field — wire [C2S] resurrection request opcode awaits capture; any unknown C2S opcode logs hex cleanly.
    /// </summary>
    public async ValueTask RespawnAtSafePlaceAsync(
        WorldSessionState session,
        ChannelWriter<RawPacketFrame> outboundWriter,
        CancellationToken cancellationToken)
    {
        uint safeZoneId = session.ZoneId == OpenWorldZoneId ? OpenWorldZoneId : TutorialZoneId;
        ZoneTemplateRecord? zoneRecord = gameDataRepository is not null &&
            gameDataRepository.Zones.TryGetValue((int)safeZoneId, out ZoneTemplateRecord? zr) &&
            (zr.PosX != 0f || zr.PosY != 0f || zr.PosZ != 0f)
            ? zr
            : null;
        ZoneSafePointEntity? safePoint = gameDataRepository is not null
            ? await gameDataRepository.GetDefaultSafePointAsync((int)safeZoneId, cancellationToken).ConfigureAwait(false)
            : null;
        float safeX = zoneRecord?.PosX ?? safePoint?.PosX ?? (safeZoneId == TutorialZoneId ? TutorialSpawn.X : OpenWorldSpawn.X);
        float safeY = zoneRecord?.PosY ?? safePoint?.PosY ?? (safeZoneId == TutorialZoneId ? TutorialSpawn.Y : OpenWorldSpawn.Y);
        float safeZ = zoneRecord?.PosZ ?? safePoint?.PosZ ?? (safeZoneId == TutorialZoneId ? TutorialSpawn.Z : OpenWorldSpawn.Z);
        uint safeHeading = zoneRecord is { Yaw: > 0 }
            ? (uint)zoneRecord.Yaw
            : safePoint is { Yaw: > 0 } ? (uint)safePoint.Yaw : 37864u;

        session.ZoneId = safeZoneId;
        session.X = safeX;
        session.Y = safeY;
        session.Z = safeZ;
        session.Heading = safeHeading;
        session.CurrentHp = session.MaxHp > 0 ? session.MaxHp : 5562;
        session.MaxHp = session.MaxHp > 0 ? session.MaxHp : 5562;
        session.CurrentMp = session.MaxMp > 0 ? session.MaxMp : 3000;
        session.MaxMp = session.MaxMp > 0 ? session.MaxMp : 3000;
        session.CurrentStamina = session.MaxStamina > 0 ? session.MaxStamina : 200;

        await characterRepository
            .UpdateCharacterPositionAsync(session.CharacterId, (int)safeZoneId, safeX, safeY, safeZ, cancellationToken)
            .ConfigureAwait(false);
        await characterRepository
            .UpdateCharacterVitalsAsync(session.CharacterId, session.CurrentHp, session.MaxHp, session.CurrentMp, session.MaxMp, cancellationToken)
            .ConfigureAwait(false);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var timestamp = new GateTimestamp
        {
            Seconds = now.ToUnixTimeSeconds(),
            Nanos = (int)((now.Ticks % TimeSpan.TicksPerSecond) * 100)
        };

        var actorState = new ZoneActorStateNotify
        {
            StateHash = 1803970572u,
            EntityId = session.EntityId,
            SlotType = 2u,
            TargetEntityId = session.EntityId,
            StateFlagA = 1,
            StateFlagB = 1,
            LifeMode = 2,
            Transform = new WorldTransform
            {
                Position = new WorldVector3 { X = safeX, Y = safeY, Z = safeZ },
                Heading = safeHeading
            },
            Sequence = (int)++session.MoveSequence,
            ActorFlags = 2
        };

        var mapEnter = new ZoneMapEnterNotify
        {
            ZoneId = safeZoneId,
            Position = new WorldVector3 { X = safeX, Y = safeY, Z = safeZ },
            InstanceGuid = 0x2826000000000000UL | session.ZoneId,
            PreviousZoneId = session.ZoneId,
            UnknownField8 = 1,
            UnknownField9 = 7650000,
            Heading = safeHeading
        };

        RawPacketFrame[] reviveBatch =
        [
            new RawPacketFrame(WorldOpcodes.ZonePlayerStatsUpdateS2C, BuildStatsDeltaVitalsA(session).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZonePlayerStatsUpdateS2C, BuildStatsDeltaVitalsB(session).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneActorStateNotifyS2C, actorState.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneMapEnterNotifyS2C, mapEnter.ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZonePlayerAppearanceNotifyS2C, BuildAppearanceNotify(session, timestamp).ToByteArray()),
            new RawPacketFrame(WorldOpcodes.ZoneCurrentZoneNotifyS2C, new ZoneCurrentZoneNotify { ZoneId = safeZoneId }.ToByteArray())
        ];

        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.Lz4BatchS2C, Lz4BlockCodec.EncodeBatchedFrames(reviveBatch)));
        logger.LogInformation(
            "World revived CharacterId={CharacterId} at safe place Zone={Zone} ({X}, {Y}, {Z}) HP={Hp}/{MaxHp}.",
            session.CharacterId,
            safeZoneId,
            safeX,
            safeY,
            safeZ,
            session.CurrentHp,
            session.MaxHp);
    }

    private bool HandleTargetSelect(
        WorldSessionState session,
        ReadOnlyMemory<byte> payload,
        ChannelWriter<RawPacketFrame> outboundWriter)
    {
        // TODO: Unverified wire field — C2S 0x12346F23 is stream-encrypted post-key-exchange (5B=select, 2B=clear).
        bool clearing = payload.Length <= 3;
        ulong selectedTargetId = 1;
        lock (session.SyncRoot)
        {
            if (!clearing)
            {
                ulong targetId = 1;
                if (TryParseProto(payload.Span, ZoneTargetSelectNotify.Parser, out ZoneTargetSelectNotify? decoded) &&
                    decoded.TargetEntityId > 1)
                {
                    targetId = decoded.TargetEntityId;
                }
                else if (session.PrimaryCombatNpcEntityId > 0 && session.SpawnedNpcs.ContainsKey(session.PrimaryCombatNpcEntityId))
                {
                    targetId = session.PrimaryCombatNpcEntityId;
                }
                else
                {
                    float refX = session.HasPlaintextPosition ? session.X : session.AnchorX;
                    float refY = session.HasPlaintextPosition ? session.Y : session.AnchorY;
                    targetId = session.SpawnedNpcs.Values
                        .Where(n => n.CurrentHp > 0 && n.IsHostile)
                        .OrderBy(n => ((n.X - refX) * (n.X - refX)) + ((n.Y - refY) * (n.Y - refY)))
                        .FirstOrDefault()?.EntityId ?? 1UL;
                }

                session.CurrentTargetEntityId = targetId > 1 ? targetId : 0UL;
                if (session.CurrentTargetEntityId > 0)
                {
                    session.PrimaryCombatNpcEntityId = session.CurrentTargetEntityId;
                    selectedTargetId = session.CurrentTargetEntityId;
                    if (!session.HasPlaintextPosition &&
                        (session.EncryptedMoveCreditCm > 0.0f || session.EncryptedStepsWithoutCast > 0) &&
                        session.SpawnedNpcs.TryGetValue(selectedTargetId, out NpcRuntimeState? selectedNpc))
                    {
                        AdvanceCombatAnchorByMoveCredit(
                            session,
                            selectedNpc,
                            session.ActiveWeaponSlot == 1 ? 1000 : 280);

                        // If blind move credit still left Anchor outside aggro reach of a newly selected downstream mob,
                        // pull Anchor to the edge of its aggro radius along the cave floor so its AI wakes up cleanly.
                        float dx = selectedNpc.X - session.AnchorX;
                        float dy = selectedNpc.Y - session.AnchorY;
                        float dist2D = MathF.Sqrt((dx * dx) + (dy * dy));
                        float targetEdge = MathF.Max(300.0f, selectedNpc.AggroRangeCm * 0.75f);
                        if (selectedNpc.IsHostile && dist2D > targetEdge && dist2D > 1.0f)
                        {
                            float ratio = (dist2D - targetEdge) / dist2D;
                            session.AnchorX += dx * ratio;
                            session.AnchorY += dy * ratio;
                            session.AnchorZ = EstimateSafeAnchorZ(session, session.AnchorX, session.AnchorY, selectedNpc.HomeZ);
                            session.EncryptedMoveCreditCm = 0.0f;
                        }
                    }
                }
            }
            else
            {
                session.CurrentTargetEntityId = 0;
                session.PrimaryCombatNpcEntityId = 0;
            }
        }

        var notify = new ZoneTargetSelectNotify
        {
            SourceEntityId = session.EntityId,
            TargetEntityId = clearing || selectedTargetId <= 1 ? 1UL : selectedTargetId,
            Mode3 = 2,
            OwnerEntityId = clearing || selectedTargetId <= 1 ? 1UL : session.EntityId
        };
        if (!clearing && selectedTargetId > 1)
        {
            notify.Mode5 = 2;
        }

        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneTargetSelectNotifyS2C, notify.ToByteArray()));
        logger.LogInformation(
            "World [C2S] TargetSelect (0x{Req:X8}, {Len}B, Clear={Clearing}) -> [S2C] 0x{Res:X8} Target={Target} on session {SessionId}.",
            WorldOpcodes.ZoneTargetSelectC2S,
            payload.Length,
            clearing,
            WorldOpcodes.ZoneTargetSelectNotifyS2C,
            notify.TargetEntityId,
            session.SessionId);

        if (!clearing &&
            selectedTargetId > 1 &&
            session.CutsceneCompleted &&
            session.SpawnedNpcs.TryGetValue(selectedTargetId, out NpcRuntimeState? clickedNpc) &&
            clickedNpc.IsHostile &&
            clickedNpc.CurrentHp > 0 &&
            (DateTimeOffset.UtcNow - session.LastSkillCastUtc) >= TimeSpan.FromMilliseconds(350))
        {
            return HandleSkillCast(
                session,
                ReadOnlyMemory<byte>.Empty,
                outboundWriter,
                forceRmbSkill: false,
                forceBasicAttack: true,
                sourceOpcode: WorldOpcodes.ZoneTargetSelectC2S);
        }

        return true;
    }

    private bool HandleSkillTrigger(
        WorldSessionState session,
        ReadOnlyMemory<byte> payload,
        ChannelWriter<RawPacketFrame> outboundWriter)
    {
        // Verified 231357.pcapng ([309], [613], [1001], [1226], [2130]) & live 235152.log:
        // C2S 0x12344457 (6B) pairs as a cast-phase/queue ack when a cast is already active (< 450ms),
        // or triggers the active weapon's 0-MP basic attack combo when pressed standalone while idle.
        if (session.CutsceneCompleted &&
            (DateTimeOffset.UtcNow - session.LastSkillCastUtc) >= TimeSpan.FromMilliseconds(450))
        {
            return HandleSkillCast(
                session,
                payload,
                outboundWriter,
                forceRmbSkill: false,
                forceBasicAttack: true,
                sourceOpcode: WorldOpcodes.ZoneSkillTriggerC2S);
        }

        logger.LogDebug(
            "World [C2S] SkillTrigger (0x{Opcode:X8}, {Len}B, animation-phase ack) on session {SessionId}.",
            WorldOpcodes.ZoneSkillTriggerC2S,
            payload.Length,
            session.SessionId);
        return true;
    }

    private bool HandleWeaponSwap(
        WorldSessionState session,
        ChannelWriter<RawPacketFrame> outboundWriter,
        uint triggerOpcode = WorldOpcodes.ZoneWeaponSwapRequestC2S) =>
        _equipmentHandler.HandleWeaponSwap(session, outboundWriter, triggerOpcode);

    private bool HandleCombatStateToggle(
        WorldSessionState session,
        ChannelWriter<RawPacketFrame> outboundWriter)
    {
        uint activeAutoBaseId;
        lock (session.SyncRoot)
        {
            activeAutoBaseId = session.ActiveWeaponSlot == 1 ? DaggerAutoBaseId : GreatswordAutoBaseId;
            session.InCombatStance = false;
            session.PendingCastEndAtUtc = null;
        }

        outboundWriter.TryWrite(new RawPacketFrame(
            WorldOpcodes.ZoneSkillInstanceEndNotifyS2C,
            new ZoneSkillInstanceEndNotify { InstanceHash = activeAutoBaseId, Flag2 = 0 }.ToByteArray()));
        outboundWriter.TryWrite(new RawPacketFrame(
            WorldOpcodes.ZoneSkillCastEndNotifyS2C,
            new ZoneSkillCastEndNotify { EntityId = session.EntityId, Flag2 = 0 }.ToByteArray()));
        return true;
    }

    private const uint GreatswordAutoBaseId = 1897506892u;
    private const uint DaggerAutoBaseId = 1895118858u;
    private const float RangeToleranceCm = 150.0f;
    public const int ActionLockInputBufferMs = 200;
    public const int ComboResetIdleMs = 2600;

    private readonly record struct SkillCastProfile(
        uint SkillHash,
        uint EffectId,
        int TimerA,
        int TimerB,
        int HitCount,
        int PerHitDamage,
        int HitTimeMs,
        int ReactionFlags,
        int MpCost,
        int ImpactDelayMs,
        int RangeCm = 350,
        int StaminaCost = 0,
        int CooldownMs = 1000,
        int WeaponSlot = 0,
        uint ParentSkillId = 0,
        int CooldownFeatureId = 0,
        bool IsDefenseBlock = false,
        int AnimationLockMs = 850);

    private static readonly SkillCastProfile BlockSkillProfile =
        new(1936926228u, 1909076552u, 4000, 2000, 0, 0, 4000, 70, 0, 0, RangeCm: 0, StaminaCost: 60, CooldownMs: 2000, WeaponSlot: 0, ParentSkillId: 1926432504u, CooldownFeatureId: 118, IsDefenseBlock: true, AnimationLockMs: 900);

    private static readonly SkillCastProfile PrimaryRmbSkillProfile =
        new(1912351328u, 1910778464u, 674, 1350, 1, 116, 198, 118, 34, 135, RangeCm: 350, CooldownMs: 6000, WeaponSlot: 0, ParentSkillId: 1897769536u, CooldownFeatureId: 120, AnimationLockMs: 650);

    private static readonly SkillCastProfile SecondaryRmbSkillProfile =
        new(1924544902u, 1894979982u, 2024, 1350, 1, 356, 1014, 156, 54, 440, RangeCm: 1450, CooldownMs: 12000, WeaponSlot: 1, ParentSkillId: 1895119842u, CooldownFeatureId: 152, AnimationLockMs: 1200);

    private static readonly SkillCastProfile[] GreatswordLmbProfiles =
    [
        // Verified Greatsword LMB 4-hit retail PCAP timings (231357.pcapng [625], [711]..[840]):
        // Hit 0->1: 852-880ms, Hit 1->2: 984-1011ms, Hit 2->3: 838ms, Hit 3->0 reset: 870ms.
        new(1895908316u, 1896301532u, 1398, 1350, 1, 82, 520, 30, 0, 230, RangeCm: 350, CooldownMs: 860, WeaponSlot: 0, ParentSkillId: 1897506892u, AnimationLockMs: 860),
        new(1896825994u, 1897350784u, 1398, 1350, 1, 104, 438, 118, 0, 140, RangeCm: 350, CooldownMs: 990, WeaponSlot: 0, ParentSkillId: 1897506892u, AnimationLockMs: 990),
        new(1896694938u, 1897219732u, 1200, 1350, 1, 112, 800, 162, 0, 265, RangeCm: 350, CooldownMs: 840, WeaponSlot: 0, ParentSkillId: 1897506892u, AnimationLockMs: 840),
        new(1897088176u, 1897612968u, 1398, 1350, 1, 96, 520, 142, 0, 140, RangeCm: 350, CooldownMs: 870, WeaponSlot: 0, ParentSkillId: 1897506892u, AnimationLockMs: 870)
    ];

    private static readonly SkillCastProfile[] DaggerLmbProfiles =
    [
        // Verified Secondary LMB 3-hit TimerA/TimerB timings from 231357.pcapng ([1254]..[1268], [2261]..[2289])
        new(1895103854u, 1894972782u, 1188, 1350, 1, 126, 480, 140, 0, 160, RangeCm: 1450, CooldownMs: 820, WeaponSlot: 1, ParentSkillId: 1895118858u, AnimationLockMs: 820),
        new(1895046634u, 1891463244u, 930, 1350, 1, 140, 460, 52, 0, 150, RangeCm: 1450, CooldownMs: 780, WeaponSlot: 1, ParentSkillId: 1895118858u, AnimationLockMs: 780),
        new(1894915604u, 1891332288u, 1848, 1350, 1, 164, 520, 32, 0, 170, RangeCm: 1450, CooldownMs: 960, WeaponSlot: 1, ParentSkillId: 1895118858u, AnimationLockMs: 960)
    ];

    private static readonly SkillCastProfile[] StarterHotbarProfiles =
    [
        // Greatsword hotbar active skills (verified CooldownFeatureIds 120/122/124/128, TimerA/TimerB, HitTimeMs & cast deltas from 231357.pcapng)
        new(1912351328u, 1910778464u, 674, 1350, 1, 116, 198, 118, 34, 135, RangeCm: 320, CooldownMs: 18000, WeaponSlot: 0, ParentSkillId: 1897769536u, CooldownFeatureId: 120, AnimationLockMs: 650),
        new(1911937964u, 1882443436u, 944, 1350, 1, 108, 220, 106, 90, 160, RangeCm: 1450, CooldownMs: 30000, WeaponSlot: 0, ParentSkillId: 1898294348u, CooldownFeatureId: 122, AnimationLockMs: 820),
        new(1911735536u, 1897039624u, 1350, 1350, 1, 146, 444, 136, 108, 170, RangeCm: 350, CooldownMs: 48000, WeaponSlot: 0, ParentSkillId: 1898032096u, CooldownFeatureId: 124, AnimationLockMs: 920),
        new(1934119240u, 1881660954u, 2024, 1350, 1, 494, 1106, 186, 164, 620, RangeCm: 350, CooldownMs: 24000, WeaponSlot: 0, ParentSkillId: 1898819232u, CooldownFeatureId: 128, AnimationLockMs: 1200),
        // Longbow hotbar active skills (verified CooldownFeatureIds 152/142/140/148 from 231357.pcapng [249]/[322]/[589])
        new(1924544902u, 1894979982u, 2024, 1350, 1, 356, 1014, 156, 54, 440, RangeCm: 1450, CooldownMs: 24000, WeaponSlot: 1, ParentSkillId: 1895119842u, CooldownFeatureId: 152, AnimationLockMs: 1200),
        new(1927947934u, 1927816886u, 1350, 1350, 1, 184, 650, 100, 50, 300, RangeCm: 1450, CooldownMs: 18000, WeaponSlot: 1, ParentSkillId: 1894858088u, CooldownFeatureId: 142, AnimationLockMs: 950),
        new(1929163952u, 1928650306u, 606, 1350, 1, 374, 550, 56, 62, 260, RangeCm: 1450, CooldownMs: 12000, WeaponSlot: 1, ParentSkillId: 1894071908u, CooldownFeatureId: 140, AnimationLockMs: 700),
        new(1891348088u, 1891149490u, 1350, 1350, 4, 130, 766, 176, 254, 355, RangeCm: 1450, CooldownMs: 30000, WeaponSlot: 1, ParentSkillId: 1891454478u, CooldownFeatureId: 148, AnimationLockMs: 1100),
        // Greatsword follow-up skills (auto-switches ActiveWeaponSlot -> 0 when cast from secondary)
        new(1912482400u, 1910778464u, 810, 1350, 1, 116, 198, 100, 30, 135, RangeCm: 320, CooldownMs: 12000, WeaponSlot: 0, ParentSkillId: 1897769536u, CooldownFeatureId: 120, AnimationLockMs: 650),
        new(1910516320u, 1905880654u, 1214, 1350, 1, 184, 598, 124, 45, 315, RangeCm: 320, CooldownMs: 18000, WeaponSlot: 0, ParentSkillId: 1897769536u, CooldownFeatureId: 120, AnimationLockMs: 920)
    ];

    private bool HandleSkillCast(
        WorldSessionState session,
        ReadOnlyMemory<byte> payload,
        ChannelWriter<RawPacketFrame> outboundWriter,
        bool forceRmbSkill = false,
        bool forceBasicAttack = false,
        uint sourceOpcode = WorldOpcodes.ZoneActionOrSkillCastC2S)
    {
        // TODO: Unverified wire field — C2S 0x12344473 is stream-encrypted post-key-exchange; drive verified live 231357 skill profiles until C2S KDF is hooked.
        DateTimeOffset now = DateTimeOffset.UtcNow;
        int castSeq;
        int actionSlot3;
        int actorStateSeq = 0;
        SkillCastProfile profile;
        NpcRuntimeState? targetNpc = null;
        bool autoLockedTarget = false;
        bool emitCombatStance = false;
        bool isLmbAutoAttack = false;
        bool autoSwappedWeapon = false;
        int activeWeaponSlot;
        uint activeAutoBaseId;
        uint nextComboVariantId = 0;
        int levelSummaryValue;
        int tier;
        int effectiveMpCost;
        int effectiveStaminaCost;
        int effectiveRangeCm;
        int effectiveCooldownMs;
        int currentMp;
        int maxMp;
        int currentStamina;
        float casterX;
        float casterY;
        float casterZ;
        uint casterHeading;
        bool isDashSkill = false;
        ResolvedSkillExecution resolvedSpec = default;
        string? rejectReason = null;
        bool rejectedByAnimationLock = false;

        lock (session.SyncRoot)
        {
            bool weaponSwapUnlocked = TutorialDirector.IsWeaponSwapUnlocked(session);
            if (!weaponSwapUnlocked && session.ActiveWeaponSlot != 0)
            {
                session.ActiveWeaponSlot = 0;
            }

            activeWeaponSlot = session.ActiveWeaponSlot;
            // Classic Mode RMB (53B 0x12344473 or standalone 6B 0x12344457) and Action Mode LMB (54/56/57B 0x12344473)
            // both drive the active weapon's 0-MP basic attack combo chain.
            bool isLmbLength = !forceRmbSkill && payload.Length is 53 or 54 or 56 or 57;
            bool isRmbCast = !forceBasicAttack && forceRmbSkill;

            // Ignore paired 15B hotbar confirmation sub-packets arriving within 150ms of the primary cast packet
            // so UE4's two-packet hotbar click doesn't self-reject with OnCooldown.
            if (!forceBasicAttack && !isLmbLength && !isRmbCast && payload.Length == 15 &&
                (now - session.LastSkillCastUtc) < TimeSpan.FromMilliseconds(150))
            {
                return true;
            }

            if (payload.Length >= 70 && !forceRmbSkill && !forceBasicAttack)
            {
                // 70-71B C2S 0x12344473 matches verified 'Q' defense/block cast in 231357.pcapng.
                // Resolve weapon-specific defense binding (auto-swapping to Greatsword when Iron Point Parry 1936926228u is cast from Longbow).
                profile = ResolveDefenseCastProfile(session);
            }
            else if (forceBasicAttack || isLmbLength)
            {
                // Verified 54B C2S 0x12344473 (PROTOCOL.md) maps to 0-MP LMB basic attack combo for the active weapon.
                // Reset ComboIndex to 0 if the player paused attacking longer than ComboResetIdleMs (2600ms).
                if (session.LastAutoAttackUtc != DateTimeOffset.MinValue &&
                    (now - session.LastAutoAttackUtc) > TimeSpan.FromMilliseconds(ComboResetIdleMs))
                {
                    session.AutoAttackComboStep = 0;
                }

                isLmbAutoAttack = true;
                SkillCastProfile[] lmbChain = activeWeaponSlot == 1 ? DaggerLmbProfiles : GreatswordLmbProfiles;
                int currentStep = session.AutoAttackComboStep % lmbChain.Length;
                profile = lmbChain[currentStep];
            }
            else if (isRmbCast)
            {
                // Verified 53B C2S 0x12344473 ([642]), standalone 6B 0x12344457 ([2130]/[2224]), and 15B 0x12344434
                // strictly execute the active weapon's RMB signature skill (never falling back to LMB basic attack).
                profile = activeWeaponSlot == 1 ? SecondaryRmbSkillProfile : PrimaryRmbSkillProfile;
            }
            else
            {
                // Gate 1 / Room 2 lock: only cycle Greatsword (WeaponSlot == 0) skills until TutorialDirector unlocks WeaponSwap (Stage >= 2).
                SkillCastProfile[] allowedPool = weaponSwapUnlocked
                    ? StarterHotbarProfiles
                    : StarterHotbarProfiles.Where(p => p.WeaponSlot == 0).ToArray();
                int startIdx = session.HotbarCycleIndex;
                SkillCastProfile chosen = allowedPool[startIdx % allowedPool.Length];
                for (int offset = 0; offset < allowedPool.Length; offset++)
                {
                    SkillCastProfile candidate = allowedPool[(startIdx + offset) % allowedPool.Length];
                    if (!session.SkillCooldownsUtc.TryGetValue(candidate.SkillHash, out DateTimeOffset cdUntil) || now >= cdUntil)
                    {
                        chosen = candidate;
                        session.HotbarCycleIndex = startIdx + offset + 1;
                        break;
                    }
                }

                if (session.HotbarCycleIndex == startIdx)
                {
                    session.HotbarCycleIndex++;
                }

                profile = chosen;
            }

            ResolvedSkillExecution execSpec = SkillExecutionEngine.Resolve(
                session,
                gameDataRepository,
                profile.SkillHash,
                profile.ParentSkillId,
                profile.MpCost,
                profile.StaminaCost,
                profile.RangeCm,
                profile.CooldownMs,
                profile.WeaponSlot);
            effectiveMpCost = (isLmbAutoAttack || session.InfiniteMp) ? 0 : execSpec.MpCost;
            effectiveStaminaCost = session.InfiniteMp ? 0 : execSpec.StaminaCost;
            effectiveRangeCm = execSpec.MaxRangeCm;
            effectiveCooldownMs = session.NoCooldown ? 0 : execSpec.CooldownMs;
            int requiredWeaponSlot = execSpec.WeaponSlot;
            isDashSkill = execSpec.IsDash;
            resolvedSpec = execSpec;

            activeAutoBaseId = activeWeaponSlot == 1 ? DaggerAutoBaseId : GreatswordAutoBaseId;
            levelSummaryValue = activeWeaponSlot == 1 ? 804 : 3344;
            tier = activeWeaponSlot == 1 ? 3 : 5;

            if (!profile.IsDefenseBlock)
            {
                float refX = session.HasPlaintextPosition ? session.X : session.AnchorX;
                float refY = session.HasPlaintextPosition ? session.Y : session.AnchorY;

                ulong targetId = session.CurrentTargetEntityId > 0
                    ? session.CurrentTargetEntityId
                    : session.PrimaryCombatNpcEntityId;

                if (targetId == 0 || !session.SpawnedNpcs.TryGetValue(targetId, out targetNpc) || targetNpc.CurrentHp <= 0)
                {
                    float maxAutoSelectDist = MathF.Max(effectiveRangeCm, activeWeaponSlot == 1 ? 1500.0f : 650.0f);
                    float maxAutoSelectDistSq = maxAutoSelectDist * maxAutoSelectDist;
                    targetNpc = session.SpawnedNpcs.Values
                        .Where(n => n.CurrentHp > 0 && n.IsHostile &&
                                    (((n.X - refX) * (n.X - refX)) + ((n.Y - refY) * (n.Y - refY))) <= maxAutoSelectDistSq)
                        .OrderBy(n => n.HasDiedOnce ? 1 : 0)
                        .ThenBy(n => ((n.X - refX) * (n.X - refX)) + ((n.Y - refY) * (n.Y - refY)))
                        .FirstOrDefault();

                    if (targetNpc is not null)
                    {
                        session.CurrentTargetEntityId = targetNpc.EntityId;
                        session.PrimaryCombatNpcEntityId = targetNpc.EntityId;
                        autoLockedTarget = true;
                    }
                }

                if (targetNpc is not null)
                {
                    if (session.HasPlaintextPosition)
                    {
                        casterX = session.X;
                        casterY = session.Y;
                        casterZ = session.Z;
                    }
                    else
                    {
                        AdvanceCombatAnchorByMoveCredit(session, targetNpc, effectiveRangeCm);
                        float estDistCm = Vector3.Distance(
                            new Vector3(session.AnchorX, session.AnchorY, session.AnchorZ),
                            new Vector3(targetNpc.X, targetNpc.Y, targetNpc.Z));

                        // While C2S 0x12347A62 movement payloads are stream-encrypted (HasPlaintextPosition == false),
                        // the UE4 client already enforces real 3D LOS & skill range before emitting C2S 0x12344473.
                        // If blind move-credit undercounted travel between cave rooms (e.g. Room 1 -> Room 2 at 74.8m),
                        // sync the server's estimated anchor cleanly into combat standoff range of the target.
                        if (effectiveRangeCm > 0 && estDistCm > effectiveRangeCm + RangeToleranceCm)
                        {
                            float dx = targetNpc.X - session.AnchorX;
                            float dy = targetNpc.Y - session.AnchorY;
                            float dist2D = MathF.Sqrt((dx * dx) + (dy * dy));
                            float standOff = MathF.Max(180.0f, effectiveRangeCm * 0.65f);
                            if (dist2D > standOff && dist2D > 1.0f)
                            {
                                float moveRatio = (dist2D - standOff) / dist2D;
                                session.AnchorX += dx * moveRatio;
                                session.AnchorY += dy * moveRatio;
                            }

                            session.AnchorZ = EstimateSafeAnchorZ(session, session.AnchorX, session.AnchorY, targetNpc.HomeZ);
                            session.EncryptedMoveCreditCm = 0.0f;
                        }

                        casterX = session.AnchorX;
                        casterY = session.AnchorY;
                        casterZ = session.AnchorZ;
                    }

                    float distanceCm = Vector3.Distance(
                        new Vector3(casterX, casterY, casterZ),
                        new Vector3(targetNpc.X, targetNpc.Y, targetNpc.Z));

                    if (session.HasPlaintextPosition && effectiveRangeCm > 0 && distanceCm > effectiveRangeCm + RangeToleranceCm)
                    {
                        rejectReason = $"OutOfRange (Dist={distanceCm:F1}cm > Allowed={effectiveRangeCm + RangeToleranceCm:F0}cm)";
                    }

                    casterHeading = ComputeWireHeading(targetNpc.X - casterX, targetNpc.Y - casterY);
                }
                else
                {
                    casterX = refX;
                    casterY = refY;
                    casterZ = session.HasPlaintextPosition ? session.Z : session.AnchorZ;
                    casterHeading = session.Heading;
                }
            }
            else
            {
                casterX = session.HasPlaintextPosition ? session.X : session.AnchorX;
                casterY = session.HasPlaintextPosition ? session.Y : session.AnchorY;
                casterZ = session.HasPlaintextPosition ? session.Z : session.AnchorZ;
                casterHeading = session.Heading;
            }

            DateTimeOffset earliestNextCastUtc = session.ActionLockUntilUtc > DateTimeOffset.MinValue
                ? session.ActionLockUntilUtc.AddMilliseconds(-ActionLockInputBufferMs)
                : DateTimeOffset.MinValue;

            // Enforce strict server-side animation lock (with 200ms input-buffer tail) so spam clicks never clip active swings.
            // Q Defense Block is an intentional retail cancel (verified 231357.pcapng [676], 25.7ms after swing start).
            // Allow hotbar skills (non-basic-attack) to weave/cancel an active basic-attack swing cleanly so UE4 never hangs on "Skill pending".
            bool canCancelAutoAttack = !isLmbAutoAttack && session.PendingPlayerHits.Count == 0;
            if (rejectReason is null && !profile.IsDefenseBlock && !canCancelAutoAttack && now < earliestNextCastUtc)
            {
                rejectedByAnimationLock = true;
                rejectReason = $"AnimationLocked ({(earliestNextCastUtc - now).TotalMilliseconds:F0}ms remaining)";
            }
            else if (rejectReason is null && !session.NoCooldown && !profile.IsDefenseBlock && !isLmbAutoAttack && !isRmbCast && now < session.GlobalCooldownUntilUtc)
            {
                rejectReason = $"GlobalCooldown ({(session.GlobalCooldownUntilUtc - now).TotalMilliseconds:F0}ms remaining)";
            }
            else if (rejectReason is null && !session.NoCooldown && !isLmbAutoAttack &&
                     session.SkillCooldownsUtc.TryGetValue(profile.SkillHash, out DateTimeOffset activeCdUntil) &&
                     now < activeCdUntil)
            {
                rejectReason = $"OnCooldown ({(activeCdUntil - now).TotalMilliseconds:F0}ms remaining)";
            }
            else if (rejectReason is null && effectiveMpCost > 0 && session.CurrentMp < effectiveMpCost)
            {
                rejectReason = $"InsufficientMP (Have={session.CurrentMp}, Need={effectiveMpCost})";
            }
            else if (rejectReason is null && effectiveStaminaCost > 0 && session.CurrentStamina < effectiveStaminaCost)
            {
                rejectReason = $"InsufficientStamina (Have={session.CurrentStamina}, Need={effectiveStaminaCost})";
            }

            currentMp = session.CurrentMp;
            maxMp = session.MaxMp > 0 ? session.MaxMp : 450;
            currentStamina = session.CurrentStamina;

            if (rejectReason is not null)
            {
                castSeq = session.CastSequence;
                actionSlot3 = session.ActionSlotSequence;
            }
            else
            {
                castSeq = session.CastSequence += 6;
                actionSlot3 = session.ActionSlotSequence += 2;
                actorStateSeq = session.ActorStateSequence += 2;
                session.EncryptedStepsWithoutCast = 0;
                session.LastSkillCastUtc = now;
                session.CurrentMp = Math.Max(0, session.CurrentMp - effectiveMpCost);
                session.CurrentStamina = Math.Max(0, session.CurrentStamina - effectiveStaminaCost);
                currentMp = session.CurrentMp;
                currentStamina = session.CurrentStamina;
                session.SkillCooldownsUtc[profile.SkillHash] = now.AddMilliseconds(effectiveCooldownMs);
                if (!profile.IsDefenseBlock && !isLmbAutoAttack)
                {
                    session.GlobalCooldownUntilUtc = now.AddMilliseconds(Math.Max(250, resolvedSpec.GlobalCooldownMs));
                }

                if (profile.CooldownFeatureId > 0 && effectiveCooldownMs > 0)
                {
                    session.ActiveFeatureCooldowns[profile.CooldownFeatureId] =
                        (effectiveCooldownMs, now.AddMilliseconds(effectiveCooldownMs));
                }

                if (requiredWeaponSlot >= 0 && requiredWeaponSlot != session.ActiveWeaponSlot &&
                    (requiredWeaponSlot == 0 || weaponSwapUnlocked))
                {
                    session.ActiveWeaponSlot = requiredWeaponSlot;
                    session.AutoAttackComboStep = 0;
                    activeWeaponSlot = requiredWeaponSlot;
                    activeAutoBaseId = activeWeaponSlot == 1 ? DaggerAutoBaseId : GreatswordAutoBaseId;
                    levelSummaryValue = activeWeaponSlot == 1 ? 804 : 3344;
                    tier = activeWeaponSlot == 1 ? 3 : 5;
                    autoSwappedWeapon = true;
                }

                if (isLmbAutoAttack)
                {
                    SkillCastProfile[] lmbChain = activeWeaponSlot == 1 ? DaggerLmbProfiles : GreatswordLmbProfiles;
                    int nextStep = (session.AutoAttackComboStep + 1) % lmbChain.Length;
                    session.AutoAttackComboStep = nextStep;
                    session.LastAutoAttackUtc = now;
                    nextComboVariantId = lmbChain[nextStep].SkillHash;
                }

                int resolvedAnimMs = resolvedSpec.AnimationDurationMs > 0
                    ? resolvedSpec.AnimationDurationMs
                    : (resolvedSpec.CastTimeMs > 0 ? resolvedSpec.CastTimeMs : profile.AnimationLockMs);
                int animationLockMs = Math.Clamp(resolvedAnimMs, 450, 2500);
                if (profile.IsDefenseBlock)
                {
                    // Verified 231357.pcapng [684]: Q defense block resets LMB combo chain back to Hit 0.
                    session.AutoAttackComboStep = 0;
                    session.BlockActiveUntilUtc = now.AddSeconds(2.5);
                    session.ActionLockUntilUtc = now.AddMilliseconds(animationLockMs);
                    session.PendingCastEndAtUtc = now.AddMilliseconds(animationLockMs);
                }
                else
                {
                    if (!session.InCombatStance)
                    {
                        session.InCombatStance = true;
                        emitCombatStance = true;
                    }

                    if (targetNpc is not null)
                    {
                        targetNpc.IsAggroed = true;

                        // Schedule staggered hits matching TLSkill.json hit_delay (or retail PCAP fallback) in the 20Hz simulation loop.
                        int impactDelayMs = resolvedSpec.HitFrameMs > 0
                            ? resolvedSpec.HitFrameMs
                            : Math.Max(120, profile.ImpactDelayMs);
                        int effectiveHitTimeMs = resolvedSpec.HitTimeMs > 0
                            ? resolvedSpec.HitTimeMs
                            : profile.HitTimeMs;
                        for (int hitIndex = 0; hitIndex < profile.HitCount; hitIndex++)
                        {
                            session.PendingPlayerHits.Add(new PendingPlayerSkillImpact
                            {
                                ExecSyncDueAtUtc = now.AddMilliseconds(Math.Max(60, impactDelayMs / 2) + (hitIndex * 95)),
                                DueAtUtc = now.AddMilliseconds(impactDelayMs + (hitIndex * 95)),
                                TargetEntityId = targetNpc.EntityId,
                                CastSequence = castSeq,
                                ActionSlot3 = actionSlot3,
                                SkillHash = profile.SkillHash,
                                EffectId = profile.EffectId,
                                RawDamage = profile.PerHitDamage + (hitIndex * 4),
                                HitTimeMs = effectiveHitTimeMs,
                                ReactionFlags = profile.ReactionFlags,
                                CooldownFeatureId = profile.CooldownFeatureId,
                                IsFinalHitOfCast = hitIndex == profile.HitCount - 1
                            });
                        }

                        // Hold the server-side action lock and skill-end recovery across the full retail animation duration.
                        int castDurationMs = Math.Max(animationLockMs, impactDelayMs + 260);
                        session.ActionLockUntilUtc = now.AddMilliseconds(castDurationMs);
                        session.PendingCastEndAtUtc = now.AddMilliseconds(castDurationMs);
                    }
                    else
                    {
                        session.ActionLockUntilUtc = now.AddMilliseconds(animationLockMs);
                        session.PendingCastEndAtUtc = now.AddMilliseconds(animationLockMs);
                    }
                }
            }
        }

        if (rejectReason is not null)
        {
            if (rejectedByAnimationLock)
            {
                // Do NOT emit 0x1234443B / 0x1234444A while a swing montage is actively playing; let CombatAndSkillEngine finish it naturally.
                logger.LogDebug(
                    "World [C2S] SkillCast IGNORED ({Reason}, Skill=0x{Skill:X8}) -> Target={Target} on session {SessionId}.",
                    rejectReason,
                    profile.SkillHash,
                    targetNpc?.EntityId ?? 0UL,
                    session.SessionId);
                return true;
            }

            // Emit clean skill-end for BOTH the rejected skill hash and active auto-attack (Flag2=0 omitted -> clears "Skill pending") + input-control unlock.
            outboundWriter.TryWrite(new RawPacketFrame(
                WorldOpcodes.ZoneSkillInstanceEndNotifyS2C,
                new ZoneSkillInstanceEndNotify { InstanceHash = profile.SkillHash, Flag2 = 0 }.ToByteArray()));
            if (profile.SkillHash != activeAutoBaseId)
            {
                outboundWriter.TryWrite(new RawPacketFrame(
                    WorldOpcodes.ZoneSkillInstanceEndNotifyS2C,
                    new ZoneSkillInstanceEndNotify { InstanceHash = activeAutoBaseId, Flag2 = 0 }.ToByteArray()));
            }

            outboundWriter.TryWrite(new RawPacketFrame(
                WorldOpcodes.ZoneSkillCastEndNotifyS2C,
                new ZoneSkillCastEndNotify { EntityId = session.EntityId, Flag2 = 0 }.ToByteArray()));
            outboundWriter.TryWrite(new RawPacketFrame(
                WorldOpcodes.ZonePlayerStatsUpdateS2C,
                new ZonePlayerStatsUpdate
                {
                    Delta = new ZonePlayerStatsDelta
                    {
                        CurrentMp = new ZoneStatIntValue { Value = currentMp },
                        CurrentStamina = new ZoneStatIntValue { Value = currentStamina },
                        LevelSummary = new ZonePlayerLevelSummary
                        {
                            Summary = new ZonePlayerLevelValue { Id = 12, Value = levelSummaryValue },
                            Tier = tier
                        },
                        Entries =
                        {
                            new ZoneStatEntry { StatId = 28, BaseValue = maxMp, TotalValue = maxMp }
                        }
                    },
                    UnknownField2 = ByteString.Empty
                }.ToByteArray()));
            outboundWriter.TryWrite(new RawPacketFrame(
                WorldOpcodes.ZoneInputControlNotifyS2C,
                new ZoneInputControlNotify { UnknownField2 = 1 }.ToByteArray()));

            logger.LogInformation(
                "World [C2S] SkillCast REJECTED ({Reason}, Skill=0x{Skill:X8}) -> Target={Target} on session {SessionId}.",
                rejectReason,
                profile.SkillHash,
                targetNpc?.EntityId ?? 0UL,
                session.SessionId);
            return true;
        }

        if (autoSwappedWeapon)
        {
            _equipmentHandler.EmitWeaponSwapBatch(session, activeWeaponSlot, outboundWriter, now);
        }

        if (autoLockedTarget && targetNpc is not null)
        {
            outboundWriter.TryWrite(new RawPacketFrame(
                WorldOpcodes.ZoneTargetSelectNotifyS2C,
                new ZoneTargetSelectNotify
                {
                    SourceEntityId = session.EntityId,
                    TargetEntityId = targetNpc.EntityId,
                    Mode3 = 2,
                    OwnerEntityId = session.EntityId,
                    Mode5 = 2
                }.ToByteArray()));
        }

        if (emitCombatStance)
        {
            outboundWriter.TryWrite(new RawPacketFrame(
                WorldOpcodes.ZoneTargetRelationNotifyS2C,
                new ZoneTargetRelationNotify
                {
                    EntityId = session.EntityId,
                    Flag2 = 2
                }.ToByteArray()));
        }

        var timestamp = new GateTimestamp
        {
            Seconds = now.ToUnixTimeSeconds(),
            Nanos = (int)((now.Ticks % TimeSpan.TicksPerSecond) * 100)
        };

        if (casterX == 0.0f && casterY == 0.0f && casterZ == 0.0f)
        {
            casterX = session.X;
            casterY = session.Y;
            casterZ = session.Z;
        }

        double aimRad = (casterHeading * Math.PI) / 65536.0;
        // Stationary Q Defense Block (Iron Point Parry / Overtaker) MUST keep PositionOnly == Transform (zero offset)
        // and never overwrite or translate the player's (X, Y, Z) coordinates.
        float aimX = profile.IsDefenseBlock
            ? casterX
            : (targetNpc is not null ? targetNpc.X : casterX + (MathF.Cos((float)aimRad) * 400.0f));
        float aimY = profile.IsDefenseBlock
            ? casterY
            : (targetNpc is not null ? targetNpc.Y : casterY + (MathF.Sin((float)aimRad) * 400.0f));
        float aimZ = profile.IsDefenseBlock
            ? casterZ
            : (targetNpc is not null ? targetNpc.Z : casterZ);
        ZoneDashMotion? dashMotion = null;

        if (isDashSkill && !profile.IsDefenseBlock)
        {
            (float destX, float destY, float destZ, ZoneDashMotion motion) = SkillExecutionEngine.ApplyDashMovement(
                session,
                resolvedSpec,
                casterX,
                casterY,
                casterZ,
                casterHeading,
                targetNpc,
                EstimateSafeAnchorZ,
                now,
                _floorGrid);
            aimX = destX;
            aimY = destY;
            aimZ = destZ;
            dashMotion = motion;
        }

        // Verified in 231357.pcapng (100% of 0x12344474 frames) and 135442.log:
        // Field #7 (Transform) MUST always be populated with valid world coordinates; omitting #7 causes UE4 to
        // deserialize default (0, 0, 0) and teleport the caster to world origin.
        // For dash/charge skills (Precision Dash 1911937964, [646]/[974]/[2073]), #10 (DashMotion) carries the
        // 270ms destination transform and #9 OwnerOrFlag=1 so UE4 dashes forward instead of snapping back to #7.
        var skillStart = new ZoneEntityCombatStateNotify
        {
            EntityId = session.EntityId,
            Sequence = castSeq,
            ActionSlot3 = actionSlot3,
            StateHash = profile.SkillHash,
            TimerA = (!profile.IsDefenseBlock && resolvedSpec.TimerAMs > 0) ? resolvedSpec.TimerAMs : profile.TimerA,
            TimerB = profile.TimerB,
            Transform = new WorldTransform
            {
                Position = new WorldVector3 { X = casterX, Y = casterY, Z = casterZ },
                Heading = casterHeading
            },
            PositionOnly = new WorldTransform
            {
                Position = new WorldVector3 { X = aimX, Y = aimY, Z = aimZ }
            },
            OwnerOrFlag = profile.IsDefenseBlock || isDashSkill || targetNpc is null ? 1UL : targetNpc.EntityId,
            DashMotion = dashMotion,
            ServerTime = timestamp
        };

        if (profile.IsDefenseBlock)
        {
            skillStart.AliveFlag = 1;
        }

        int resolvedCastMs = resolvedSpec.CastTimeMs > 0 ? resolvedSpec.CastTimeMs : skillStart.TimerA;
        int resolvedHitFrameMs = resolvedSpec.HitFrameMs > 0 ? resolvedSpec.HitFrameMs : Math.Max(120, profile.ImpactDelayMs);
        uint castOpcode = forceRmbSkill ? WorldOpcodes.ZoneSkillTriggerC2S : WorldOpcodes.ZoneActionOrSkillCastC2S;
        int loggedComboIndex = isLmbAutoAttack
            ? (session.AutoAttackComboStep == 0 ? (activeWeaponSlot == 1 ? 2 : 3) : session.AutoAttackComboStep - 1)
            : -1;
        logger.LogInformation(
            "[SkillTiming] Opcode=0x{Opcode:X8} Skill=0x{SkillHash:X8} Status={Status} Source={Source} ComboIndex={ComboIndex} CastMs={CastMs} HitFrameMs={HitFrameMs} TimerA={TimerA} TimerB={TimerB}",
            castOpcode,
            profile.SkillHash,
            resolvedSpec.CatalogHit ? "CatalogHit" : "FallbackMiss",
            resolvedSpec.TimingSource,
            loggedComboIndex,
            resolvedCastMs,
            resolvedHitFrameMs,
            skillStart.TimerA,
            skillStart.TimerB);

        var mpDelta = new ZonePlayerStatsUpdate
        {
            Delta = new ZonePlayerStatsDelta
            {
                CurrentMp = new ZoneStatIntValue { Value = currentMp },
                CurrentStamina = new ZoneStatIntValue { Value = currentStamina },
                LevelSummary = new ZonePlayerLevelSummary
                {
                    Summary = new ZonePlayerLevelValue { Id = 12, Value = levelSummaryValue },
                    Tier = tier
                },
                Entries =
                {
                    new ZoneStatEntry { StatId = 28, BaseValue = maxMp, TotalValue = maxMp }
                }
            },
            UnknownField2 = ByteString.Empty
        };

        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneEntityCombatStateNotifyS2C, skillStart.ToByteArray()));
        // Verified 231357.pcapng ([248]->[249], [308], [322], [544], [557], [570], [647]):
        // Emit 0x12346F72 radial hotbar cooldown immediately on cast start so the UE4 HUD displays accurate cooldown sweeps.
        if (profile.CooldownFeatureId > 0 && effectiveCooldownMs > 0)
        {
            outboundWriter.TryWrite(new RawPacketFrame(
                WorldOpcodes.ZoneFeatureUnlockNotifyS2C,
                new ZoneTutorialFeatureUnlockNotify
                {
                    Entries =
                    {
                        new ZoneFeatureUnlockEntry
                        {
                            FeatureId = profile.CooldownFeatureId,
                            DurationMs = effectiveCooldownMs,
                            RemainingMs = effectiveCooldownMs
                        }
                    }
                }.ToByteArray()));
        }

        outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZonePlayerStatsUpdateS2C, mpDelta.ToByteArray()));

        if (!profile.IsDefenseBlock && !isLmbAutoAttack)
        {
            int prevMontageSeq;
            uint prevMontageSlot;
            lock (session.SyncRoot)
            {
                prevMontageSeq = session.ActiveCastMontageSeq;
                prevMontageSlot = session.ActiveCastMontageSlotType;
                session.ActiveCastMontageSeq = actorStateSeq;
                session.ActiveCastMontageSlotType = (uint)castSeq;
            }

            if (prevMontageSeq > 0)
            {
                outboundWriter.TryWrite(new RawPacketFrame(
                    WorldOpcodes.ZoneActorStateRemoveNotifyS2C,
                    new ZoneActorStateRemoveNotify
                    {
                        StateHash = 1881241310u,
                        EntityId = session.EntityId,
                        SlotType = prevMontageSlot > 0 ? prevMontageSlot : 44u,
                        TargetEntityId = session.EntityId,
                        Sequence = prevMontageSeq,
                        Flag6 = 1
                    }.ToByteArray()));
            }

            // Verified active-skill actor combat montage state ([649], [977], [2076] in 231357.pcapng).
            outboundWriter.TryWrite(new RawPacketFrame(
                WorldOpcodes.ZoneActorStateNotifyS2C,
                new ZoneActorStateNotify
                {
                    StateHash = 1881241310u,
                    EntityId = session.EntityId,
                    SlotType = (uint)castSeq,
                    TargetEntityId = session.EntityId,
                    StateFlagA = 6000,
                    StateFlagB = 6000,
                    LifeMode = 2,
                    Sequence = actorStateSeq,
                    ParentHash = profile.SkillHash,
                    ActorFlags = 2
                }.ToByteArray()));
        }

        if (profile.IsDefenseBlock)
        {
            var blockFeatures = new ZoneTutorialFeatureUnlockNotify
            {
                Entries =
                {
                    new ZoneFeatureUnlockEntry { FeatureId = 118, DurationMs = 2000, RemainingMs = 2000 },
                    new ZoneFeatureUnlockEntry { FeatureId = 8000, DurationMs = 1000, RemainingMs = 1000 },
                    new ZoneFeatureUnlockEntry { FeatureId = 8002, DurationMs = 1000, RemainingMs = 1000 },
                    new ZoneFeatureUnlockEntry { FeatureId = 8004, DurationMs = 1000, RemainingMs = 1000 },
                    new ZoneFeatureUnlockEntry { FeatureId = 8006, DurationMs = 1000, RemainingMs = 1000 }
                }
            };
            outboundWriter.TryWrite(new RawPacketFrame(WorldOpcodes.ZoneFeatureUnlockNotifyS2C, blockFeatures.ToByteArray()));
        }

        if (isLmbAutoAttack && nextComboVariantId != 0)
        {
            outboundWriter.TryWrite(new RawPacketFrame(
                WorldOpcodes.ZoneActiveSkillBarNotifyS2C,
                new ZoneActiveSkillBarNotify
                {
                    PresetId = 1,
                    Entries =
                    {
                        new ZoneActiveSkillEntry
                        {
                            SkillId = activeAutoBaseId,
                            EquippedVariantOrFlag = nextComboVariantId,
                            UnknownField3 = 1
                        }
                    }
                }.ToByteArray()));
        }

        logger.LogInformation(
            "World [C2S] SkillCast (0x{Req:X8}, {Len}B, Seq={Seq}, Skill=0x{Skill:X8}, Block={IsBlock}, Swap={AutoSwap}, MpCost={MpCost}, StamCost={StamCost}, MP={Mp}/{MaxMp}, Stam={Stam}/{MaxStam}) -> Target={Target} on session {SessionId}.",
            sourceOpcode,
            payload.Length,
            castSeq,
            profile.SkillHash,
            profile.IsDefenseBlock,
            autoSwappedWeapon,
            effectiveMpCost,
            effectiveStaminaCost,
            currentMp,
            session.MaxMp,
            currentStamina,
            session.MaxStamina,
            targetNpc?.EntityId ?? 0UL,
            session.SessionId);
        return true;
    }

    private bool HandleMoveSync(
        WorldSessionState session,
        ReadOnlyMemory<byte> payload,
        ChannelWriter<RawPacketFrame> outboundWriter)
    {
        _ = outboundWriter;

        // Do NOT echo authoritative ZoneMoveSyncS2C back to the owning client on normal movement updates
        // so UE4 CharacterMovementComponent local prediction remains smooth without rubber-banding.
        if (TryParseProto(payload.Span, ZoneMoveSyncBroadcast.Parser, out ZoneMoveSyncBroadcast? decoded) &&
            decoded.State?.Position is { } pos)
        {
            lock (session.SyncRoot)
            {
                session.HasPlaintextPosition = true;
                session.X = pos.X;
                session.Y = pos.Y;
                session.Z = pos.Z;
                session.AnchorX = pos.X;
                session.AnchorY = pos.Y;
                session.AnchorZ = pos.Z;
                session.Heading = decoded.State.Heading;
                session.LastMovePacketUtc = DateTimeOffset.UtcNow;
            }
        }
        else
        {
            lock (session.SyncRoot)
            {
                float moveCreditStep = session.IsMorphed ? 1000.0f : 650.0f;
                session.EncryptedMoveCreditCm = MathF.Min(15000.0f, session.EncryptedMoveCreditCm + moveCreditStep);
                session.EncryptedStepsWithoutCast++;
                session.LastMovePacketUtc = DateTimeOffset.UtcNow;

                bool hasNearbyThreat = session.SpawnedNpcs.Values.Any(n =>
                    n.IsHostile &&
                    n.CurrentHp > 0 &&
                    n.IsAggroed &&
                    (((n.X - session.AnchorX) * (n.X - session.AnchorX)) + ((n.Y - session.AnchorY) * (n.Y - session.AnchorY))) <= 1650.0f * 1650.0f);

                if (hasNearbyThreat)
                {
                    if (session.EncryptedStepsWithoutCast >= 3)
                    {
                        AdvanceAnchorAwayFromAggroedNpc(session);
                    }
                }
                else
                {
                    AdvanceAnchorAlongExploration(session);
                }
            }

            logger.LogDebug(
                "World [C2S] MoveSync (0x{Opcode:X8}, encrypted {Len}B) tracked silently on session {SessionId}.",
                WorldOpcodes.ZoneMoveSyncC2S,
                payload.Length,
                session.SessionId);
        }

        return true;
    }

    private bool HandleEntityStop(
        WorldSessionState session,
        ReadOnlyMemory<byte> payload,
        ChannelWriter<RawPacketFrame> outboundWriter)
    {
        _ = outboundWriter;

        if (TryParseProto(payload.Span, ZoneEntityStopBroadcast.Parser, out ZoneEntityStopBroadcast? decoded) &&
            decoded.Transform?.Position is { } pos)
        {
            lock (session.SyncRoot)
            {
                session.HasPlaintextPosition = true;
                session.X = pos.X;
                session.Y = pos.Y;
                session.Z = pos.Z;
                session.AnchorX = pos.X;
                session.AnchorY = pos.Y;
                session.AnchorZ = pos.Z;
                session.Heading = decoded.Transform.Heading;
                session.MoveSequence++;
            }
        }
        else
        {
            logger.LogDebug(
                "World [C2S] EntityStop (0x{Opcode:X8}, encrypted {Len}B) acknowledged silently on session {SessionId}.",
                WorldOpcodes.ZoneEntityStopC2S,
                payload.Length,
                session.SessionId);
        }

        return true;
    }

    private bool HandleSplineMove(
        WorldSessionState session,
        ReadOnlyMemory<byte> payload,
        ChannelWriter<RawPacketFrame> outboundWriter)
    {
        _ = outboundWriter;

        if (TryParseProto(payload.Span, ZoneSplineMoveBroadcast.Parser, out ZoneSplineMoveBroadcast? decoded) &&
            decoded.Samples.Count > 0)
        {
            ZoneSplineSample last = decoded.Samples[^1];
            if (last.Position is not null)
            {
                lock (session.SyncRoot)
                {
                    session.HasPlaintextPosition = true;
                    session.X = last.Position.X;
                    session.Y = last.Position.Y;
                    session.Z = last.Position.Z;
                    session.AnchorX = last.Position.X;
                    session.AnchorY = last.Position.Y;
                    session.AnchorZ = last.Position.Z;
                    session.Heading = last.Heading;
                }
            }
        }
        else
        {
            logger.LogDebug(
                "World [C2S] SplineMove (0x{Opcode:X8}, encrypted {Len}B) acknowledged silently on session {SessionId}.",
                WorldOpcodes.ZoneSplineMoveC2S,
                payload.Length,
                session.SessionId);
        }

        return true;
    }

    private static ZonePlayerStats BuildPlayerStats(WorldSessionState session)
    {
        int maxHp = session.MaxHp > 0 ? session.MaxHp : 5562;
        int currentHp = session.CurrentHp > 0 ? Math.Min(session.CurrentHp, maxHp) : maxHp;
        int maxMp = session.MaxMp > 0 ? session.MaxMp : 3000;
        int currentMp = session.CurrentMp >= 0 ? Math.Min(session.CurrentMp, maxMp) : maxMp;
        int maxStamina = session.MaxStamina > 0 ? session.MaxStamina : 200;
        int currentStamina = session.CurrentStamina > 0 ? Math.Min(session.CurrentStamina, maxStamina) : maxStamina;

        var stats = new ZonePlayerStats
        {
            MaxHp = maxHp,
            LifeState = 2,
            CurrentHp = currentHp,
            CurrentMp = currentMp,
            CurrentStamina = currentStamina,
            LevelSummary = new ZonePlayerLevelSummary
            {
                Summary = new ZonePlayerLevelValue { Id = 12, Value = 3344 },
                Tier = 5
            },
            BaseCaps =
            {
                new ZoneStatCap { StatId = 1, Value = 20 },
                new ZoneStatCap { StatId = 2, Value = 20 },
                new ZoneStatCap { StatId = 3, Value = 20 },
                new ZoneStatCap { StatId = 4, Value = 20 },
                new ZoneStatCap { StatId = 253, Value = 20 }
            }
        };

        var entries = new Dictionary<int, ZoneStatEntry>
        {
            [1] = new() { StatId = 1, BaseValue = 20, TotalValue = 20 },
            [2] = new() { StatId = 2, BaseValue = 20, TotalValue = 20 },
            [3] = new() { StatId = 3, BaseValue = 20, TotalValue = 20 },
            [4] = new() { StatId = 4, BaseValue = 20, TotalValue = 20 },
            [5] = new() { StatId = 5, BaseValue = 4, BonusA = 60, TotalValue = 64 },
            [6] = new() { StatId = 6, BaseValue = 4, TotalValue = 4 },
            [7] = new() { StatId = 7, BonusA = 66, TotalValue = 66 },
            [10] = new() { StatId = 10, BonusA = 1350, TotalValue = 1350 },
            [12] = new() { StatId = 12, BonusA = 770, BonusB = 34, TotalValue = 804 },
            [13] = new() { StatId = 13, BonusB = 900, TotalValue = 900 },
            [14] = maxHp == 5562
                ? new ZoneStatEntry { StatId = 14, BaseValue = 3000, BonusA = 2370, BonusB = 192, TotalValue = 5562 }
                : new ZoneStatEntry { StatId = 14, BaseValue = maxHp, TotalValue = maxHp },
            [15] = new() { StatId = 15, BonusB = 720, TotalValue = 720 },
            [16] = new() { StatId = 16, BaseValue = 30000, BonusA = 374900, TotalValue = 404900 },
            [20] = new() { StatId = 20, BonusA = 454, TotalValue = 454 },
            [21] = new() { StatId = 21, BonusA = 444, TotalValue = 444 },
            [24] = new() { StatId = 24, BaseValue = 466, TotalValue = 466 },
            [28] = new() { StatId = 28, BaseValue = maxMp, TotalValue = maxMp },
            [29] = new() { StatId = 29, BaseValue = 580000, BonusB = 50000, TotalValue = 630000 },
            [33] = new() { StatId = 33, BaseValue = 1000, BonusB = 600, TotalValue = 1600 },
            [34] = new() { StatId = 34, BaseValue = 1000, BonusB = 600, TotalValue = 1600 },
            [35] = new() { StatId = 35, BaseValue = 1000, BonusB = 600, TotalValue = 1600 },
            [45] = new() { StatId = 45, BaseValue = 1000, TotalValue = 1000 },
            [46] = new() { StatId = 46, BaseValue = 1000, TotalValue = 1000 },
            [47] = new() { StatId = 47, BaseValue = 1000, TotalValue = 1000 },
            [48] = new() { StatId = 48, BaseValue = 400, BonusB = 400, TotalValue = 800 },
            [49] = new() { StatId = 49, BaseValue = 400, BonusB = 400, TotalValue = 800 },
            [50] = new() { StatId = 50, BaseValue = 400, BonusB = 400, TotalValue = 800 },
            [95] = new() { StatId = 95, BonusB = 900, TotalValue = 900 },
            [117] = new() { StatId = 117, BaseValue = 4000, TotalValue = 4000 },
            [119] = new() { StatId = 119, BaseValue = 4000, TotalValue = 4000 },
            [121] = new() { StatId = 121, BaseValue = 4000, TotalValue = 4000 },
            [123] = new() { StatId = 123, BaseValue = 4000, TotalValue = 4000 },
            [125] = new() { StatId = 125, BaseValue = 4000, TotalValue = 4000 },
            [127] = new() { StatId = 127, BaseValue = 4000, TotalValue = 4000 },
            [129] = new() { StatId = 129, BaseValue = 4000, TotalValue = 4000 },
            [131] = new() { StatId = 131, BaseValue = 4000, TotalValue = 4000 },
            [168] = new() { StatId = 168, BaseValue = 1200, TotalValue = 1200 },
            [189] = new() { StatId = 189, BonusB = 8000, TotalValue = 8000 },
            [199] = new() { StatId = 199, BaseValue = 60000, TotalValue = 60000 },
            [200] = new() { StatId = 200, BaseValue = maxStamina, TotalValue = maxStamina },
            [201] = new() { StatId = 201, BaseValue = 80000, TotalValue = 80000 },
            [253] = new() { StatId = 253, BaseValue = 20, TotalValue = 20 },
            [282] = new() { StatId = 282, BonusB = (int)MathF.Round(session.MoveSpeed), TotalValue = (int)MathF.Round(session.MoveSpeed) },
            [288] = new() { StatId = 288, BaseValue = 20000, BonusB = 1200, TotalValue = 21200 }
        };

        for (int id = 1; id <= 292; id++)
        {
            if (id is >= 177 and <= 180)
            {
                continue;
            }

            stats.Entries.Add(entries.TryGetValue(id, out ZoneStatEntry? populated)
                ? populated
                : new ZoneStatEntry { StatId = id });
        }

        return stats;
    }

    private static ZonePlayerStatsUpdate BuildStatsDeltaVitalsA(WorldSessionState session) => new()
    {
        Delta = new ZonePlayerStatsDelta
        {
            MaxHp = new ZoneStatIntValue { Value = session.MaxHp },
            HpRegen = new ZoneStatIntValue { Value = 404900 },
            CurrentMp = new ZoneStatIntValue { Value = session.CurrentMp },
            MpRegen = new ZoneStatIntValue { Value = 630000 },
            CurrentStamina = new ZoneStatIntValue { Value = session.CurrentStamina },
            StaminaRegen = new ZoneStatIntValue { Value = 80000 },
            LevelSummary = new ZonePlayerLevelSummary
            {
                Summary = new ZonePlayerLevelValue { Id = 12, Value = session.ActiveWeaponSlot == 1 ? 804 : 3344 },
                Tier = session.ActiveWeaponSlot == 1 ? 3 : 5
            },
            Entries =
            {
                new ZoneStatEntry { StatId = 14, BaseValue = session.MaxHp, TotalValue = session.MaxHp },
                new ZoneStatEntry { StatId = 28, BaseValue = session.MaxMp, TotalValue = session.MaxMp },
                new ZoneStatEntry { StatId = 200, BaseValue = session.MaxStamina, TotalValue = session.MaxStamina }
            }
        },
        UnknownField2 = ByteString.Empty
    };

    private static ZonePlayerStatsUpdate BuildStatsDeltaVitalsB(WorldSessionState session) => new()
    {
        Delta = new ZonePlayerStatsDelta
        {
            HpStateOrCurrent = new ZoneStatIntValue { Value = session.CurrentHp },
            CurrentHp = new ZoneStatIntValue { Value = session.CurrentHp },
            LevelSummary = new ZonePlayerLevelSummary
            {
                Summary = new ZonePlayerLevelValue { Id = 12, Value = 3344 },
                Tier = 5
            },
            Entries =
            {
                new ZoneStatEntry { StatId = 51, BonusB = 30, TotalValue = 30 },
                new ZoneStatEntry { StatId = 52, BonusB = 30, TotalValue = 30 },
                new ZoneStatEntry { StatId = 53, BonusB = 1000, TotalValue = 1000 },
                new ZoneStatEntry { StatId = 54, BonusB = 1000, TotalValue = 1000 },
                new ZoneStatEntry { StatId = 55, BonusB = 1000, TotalValue = 1000 },
                new ZoneStatEntry { StatId = 59, BonusB = 1000, TotalValue = 1000 },
                new ZoneStatEntry { StatId = 60, BonusB = 1000, TotalValue = 1000 },
                new ZoneStatEntry { StatId = 61, BonusB = 1000, TotalValue = 1000 },
                new ZoneStatEntry { StatId = 181, BonusB = 20000, TotalValue = 20000 },
                new ZoneStatEntry { StatId = 182, BonusB = 20000, TotalValue = 20000 }
            }
        },
        UnknownField2 = ByteString.Empty
    };

    private static ZonePlayerStatsUpdate BuildStatsDeltaVitalsC(WorldSessionState session) => new()
    {
        Delta = new ZonePlayerStatsDelta
        {
            HpStateOrCurrent = new ZoneStatIntValue { Value = session.CurrentHp },
            CurrentHp = new ZoneStatIntValue { Value = session.CurrentHp },
            CurrentMp = new ZoneStatIntValue { Value = session.CurrentMp },
            CurrentStamina = new ZoneStatIntValue { Value = session.CurrentStamina },
            LevelSummary = new ZonePlayerLevelSummary
            {
                Summary = new ZonePlayerLevelValue { Id = 12, Value = session.ActiveWeaponSlot == 1 ? 804 : 3344 },
                Tier = session.ActiveWeaponSlot == 1 ? 3 : 5
            },
            Entries =
            {
                new ZoneStatEntry { StatId = 28, BaseValue = session.MaxMp, TotalValue = session.MaxMp },
                new ZoneStatEntry { StatId = 200, BaseValue = session.MaxStamina, TotalValue = session.MaxStamina }
            }
        },
        UnknownField2 = ByteString.Empty
    };

    private static ZonePlayerAppearanceNotify BuildAppearanceNotify(WorldSessionState session, GateTimestamp? timestamp = null) => new()
    {
        Transform = new WorldTransform
        {
            Position = new WorldVector3 { X = session.X, Y = session.Y, Z = session.Z },
            Heading = session.Heading
        },
        TurnOrScale = 39.6f,
        UnknownField3 = 2,
        ActorStates =
        {
            new ZoneActorStateInline { StateHash = 1803970572u, EntityId = session.EntityId, SlotType = 2u, LifeMode = 2 },
            new ZoneActorStateInline { StateHash = 1883608798u, EntityId = session.EntityId, SlotType = 4u, LifeMode = 4 },
            new ZoneActorStateInline { StateHash = 1883534806u, EntityId = session.EntityId, SlotType = 4u, LifeMode = 6 },
            new ZoneActorStateInline { StateHash = 1881173758u, EntityId = session.EntityId, SlotType = 6u, LifeMode = 8 }
        },
        AppearanceBlob = ByteString.CopyFrom(session.AppearanceBlob),
        MoveSpeed = session.MoveSpeed,
        UnknownField17 = 4,
        UnknownField28 = 2,
        UnknownField30 = 1,
        UnknownField38 = new ZoneSlotTabEntry { TabId = 1 },
        MapInstanceId = 0x2826000000000000UL | session.ZoneId,
        WorldCode = session.WorldCode,
        UnknownField49 = 261,
        UnknownField50 =
        {
            new ZoneSlotTabEntry(),
            new ZoneSlotTabEntry { TabId = 1 }
        },
        UnknownField54 = 261,
        ServerTime = timestamp ?? new GateTimestamp { Seconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds() },
        Flags = new ZoneAppearanceFlags
        {
            UnknownField1 = 5,
            UnknownField4 = 128,
            UnknownField5 = 128
        }
    };

    private static byte[] BuildBitfield(int length, params (int Index, byte Value)[] overrides)
    {
        byte[] bytes = new byte[length];
        foreach ((int index, byte value) in overrides)
        {
            if (index >= 0 && index < length)
            {
                bytes[index] = value;
            }
        }

        return bytes;
    }

    private static ZoneUnlockedPresetsInfo BuildUnlockedPresetsInfo() => new()
    {
        UnknownField1 = 1,
        Entries =
        {
            new ZoneSlotTabEntry { TabId = 1 },
            new ZoneSlotTabEntry { TabId = 2 },
            new ZoneSlotTabEntry { TabId = 3 },
            new ZoneSlotTabEntry { TabId = 100 },
            new ZoneSlotTabEntry { TabId = 101 },
            new ZoneSlotTabEntry { TabId = 102 }
        }
    };

    private static ZoneWorldTimeScheduleNotify BuildWorldTimeSchedule(long nowSec) => new()
    {
        Group1 =
        {
            new ZoneWorldTimeWindow { WindowId = 110114208UL, Flag2 = 214, Value3 = 22428, StartTime = new GateTimestamp { Seconds = nowSec - 1800 }, EndTime = new GateTimestamp { Seconds = nowSec + 5400 } },
            new ZoneWorldTimeWindow { WindowId = 109852176UL, Flag2 = 216, Value3 = 22436, StartTime = new GateTimestamp { Seconds = nowSec - 3600 }, EndTime = new GateTimestamp { Seconds = nowSec + 3600 } }
        },
        Group2 =
        {
            new ZoneWorldTimeWindow { WindowId = 111031728UL, Flag2 = 214, Value3 = 22434, StartTime = new GateTimestamp { Seconds = nowSec - 1800 }, EndTime = new GateTimestamp { Seconds = nowSec + 5400 } },
            new ZoneWorldTimeWindow { WindowId = 110769696UL, Flag2 = 216, Value3 = 22422, StartTime = new GateTimestamp { Seconds = nowSec - 3600 }, EndTime = new GateTimestamp { Seconds = nowSec + 3600 } }
        },
        Group3 =
        {
            new ZoneWorldTimeWindow { WindowId = 111949248UL, Flag2 = 214, Value3 = 22438, StartTime = new GateTimestamp { Seconds = nowSec - 1800 }, EndTime = new GateTimestamp { Seconds = nowSec + 5400 } },
            new ZoneWorldTimeWindow { WindowId = 111687216UL, Flag2 = 216, Value3 = 22426, StartTime = new GateTimestamp { Seconds = nowSec - 3600 }, EndTime = new GateTimestamp { Seconds = nowSec + 3600 } }
        }
    };

    private static ZoneMoveSyncBroadcast BuildMoveSync(WorldSessionState session) => new()
    {
        EntityId = session.EntityId,
        State = new ZoneMoveState
        {
            Position = new WorldVector3 { X = session.X, Y = session.Y, Z = session.Z },
            Velocity = new ZoneMoveVector { X = 0, Y = 0, Z = 0 },
            Heading = session.Heading
        },
        Speed = 1200,
        MoveMode = ++session.MoveSequence * 2,
        UnknownField6 = 1
    };

    private async Task EnsureSessionStarterCollectionsAsync(WorldSessionState session, CancellationToken cancellationToken)
    {
        long signedId = unchecked((long)session.CharacterId);
        long baseGuid = 2892951727577600000L + (Math.Abs(signedId) % 1_000_000L);

        if (session.Equipment.Count == 0)
        {
            IReadOnlyList<StarterLoadoutSeed.EquipmentSeed> starterEquipment = gameDataRepository is not null
                ? await gameDataRepository.GetStarterEquipmentAsync(cancellationToken).ConfigureAwait(false)
                : StarterLoadoutSeed.StarterEquipment;

            session.Equipment = starterEquipment
                .Select(eq => new CharacterEquipmentEntity
                {
                    CharacterId = signedId,
                    EquipSlot = eq.EquipSlot,
                    ItemTemplateId = eq.ItemTemplateId,
                    ItemGuid = baseGuid + eq.EquipSlot
                })
                .ToArray();
        }

        if (session.Inventory.Count == 0)
        {
            session.Inventory =
            [
                new CharacterInventoryEntity
                {
                    CharacterId = signedId,
                    BagSlot = StarterLoadoutSeed.StarterPotionBagSlot,
                    ItemTemplateId = StarterLoadoutSeed.StarterPotionTemplateId,
                    Quantity = StarterLoadoutSeed.StarterPotionQuantity,
                    ItemGuid = baseGuid + 100L,
                    AcquiredAt = DateTimeOffset.UtcNow
                }
            ];
        }

        if (session.Skills.Count == 0)
        {
            IReadOnlyList<StarterLoadoutSeed.SkillSeed> starterSkills = gameDataRepository is not null
                ? await gameDataRepository.GetStarterSkillsAsync(cancellationToken).ConfigureAwait(false)
                : StarterLoadoutSeed.StarterSkills;

            session.Skills = starterSkills
                .Select(sk => new CharacterSkillEntity
                {
                    CharacterId = signedId,
                    SkillId = sk.SkillId,
                    SkillLevel = sk.SkillLevel,
                    EquippedVariantId = sk.EquippedVariantId,
                    SlotIndex = sk.SlotIndex,
                    Flags = sk.Flags
                })
                .ToArray();
        }

        if (gameDataRepository is not null && session.SkillTemplates.Count == 0)
        {
            if (gameDataRepository.CachedCatalog is { Skills.Count: > 0 } catalog)
            {
                session.SkillTemplates = catalog.Skills;
            }
            else
            {
                IEnumerable<int> templateIds = session.Skills.Select(x => x.SkillId)
                    .Concat(GreatswordLmbProfiles.Select(p => unchecked((int)p.SkillHash)))
                    .Concat(DaggerLmbProfiles.Select(p => unchecked((int)p.SkillHash)))
                    .Concat(StarterHotbarProfiles.Select(p => unchecked((int)p.SkillHash)))
                    .Append(unchecked((int)BlockSkillProfile.SkillHash));

                session.SkillTemplates = await gameDataRepository
                    .GetSkillTemplatesByIdsAsync(templateIds, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    private static ZoneSkillVariantTable BuildSkillVariantTable()
    {
        var table = new ZoneSkillVariantTable { UnknownField1 = 1 };
        foreach (StarterLoadoutSeed.SkillVariantSeed item in StarterLoadoutSeed.StarterSkillVariants)
        {
            table.Entries.Add(new ZoneSkillVariantEntry
            {
                SkillId = unchecked((uint)item.SkillId),
                PackedVariantIds = ByteString.CopyFrom(EncodePackedVarints(item.VariantIds.Select(v => unchecked((uint)v))))
            });
        }

        return table;
    }

    private static ZoneQuickslotBarPresetsNotify BuildQuickslotBarPresets()
    {
        var msg = new ZoneQuickslotBarPresetsNotify();
        for (int p = 1; p <= 3; p++)
        {
            var preset = new ZoneQuickslotBarPreset { PresetId = p };
            for (int s = 1; s <= 10; s++)
            {
                preset.PrimarySlots.Add(new ZoneQuickslotIndex { Index = s });
            }

            preset.SecondarySlots.Add(new ZoneQuickslotIndex());
            for (int t = 1; t <= 3; t++)
            {
                preset.SecondarySlots.Add(new ZoneQuickslotIndex { Index = t });
            }

            msg.Presets.Add(preset);
        }

        msg.BarPages.Add(new ZoneQuickslotIndex());
        for (int i = 1; i <= 10; i++)
        {
            msg.BarPages.Add(new ZoneQuickslotIndex { Index = i });
        }

        return msg;
    }

    private static ZoneGameplaySettingsNotify BuildGameplaySettings() => new()
    {
        Entries =
        {
            new ZoneGameplaySettingEntry { Value = 6 },
            new ZoneGameplaySettingEntry { SettingId = 1, Value = 20 },
            new ZoneGameplaySettingEntry { SettingId = 2 },
            new ZoneGameplaySettingEntry { SettingId = 3, Value = 2000 },
            new ZoneGameplaySettingEntry { SettingId = 4, Value = 2 },
            new ZoneGameplaySettingEntry { SettingId = 5, Value = 6 },
            new ZoneGameplaySettingEntry { SettingId = 6, Value = 6 },
            new ZoneGameplaySettingEntry { SettingId = 16, Value = 10 },
            new ZoneGameplaySettingEntry { SettingId = 17, Value = 2 },
            new ZoneGameplaySettingEntry { SettingId = 19, Value = 20 },
            new ZoneGameplaySettingEntry { SettingId = 20, Value = 60 }
        }
    };

    private static ZoneEquipmentLoadoutNotify BuildEquipmentLoadout(WorldSessionState session) =>
        EquipmentAndWeaponHandler.BuildEquipmentLoadout(session);

    private static ZoneEquipmentPresetTimersNotify BuildEquipmentPresetTimers(WorldSessionState session)
    {
        long ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return new ZoneEquipmentPresetTimersNotify
        {
            Body = new ZoneEquipmentPresetTimersBody
            {
                PresetA = 17389023865811199199UL,
                PresetB = 17397187739600772926UL,
                T3 = new GateTimestamp { Seconds = ts - 86400 },
                T4 = new GateTimestamp { Seconds = ts + 86400 },
                T5 = new GateTimestamp { Seconds = ts - 86400 },
                T6 = new GateTimestamp { Seconds = ts + 86400 },
                T7 = new GateTimestamp { Seconds = ts - 86400 },
                T8 = new GateTimestamp { Seconds = ts + 86400 }
            }
        };
    }

    private static ZoneSkillListNotify BuildSkillList(WorldSessionState session)
    {
        var msg = new ZoneSkillListNotify();
        foreach (CharacterSkillEntity sk in session.Skills)
        {
            msg.Skills.Add(new ZoneSkillRankEntry
            {
                SkillId = unchecked((uint)sk.SkillId),
                Level = sk.SkillLevel,
                UnknownField4 = 1,
                UnknownField6 = 1
            });
        }

        return msg;
    }

    private static ZoneSkillSummaryListNotify BuildSkillSummaryList(WorldSessionState session)
    {
        var msg = new ZoneSkillSummaryListNotify();
        foreach (CharacterSkillEntity sk in session.Skills)
        {
            msg.Skills.Add(new ZoneSkillIdEntry { SkillId = unchecked((uint)sk.SkillId) });
        }

        return msg;
    }

    private SkillCastProfile ResolveDefenseCastProfile(WorldSessionState session)
    {
        WeaponDefenseSkillBinding activeBinding = _equipmentHandler.ResolveActiveDefenseBinding(session);
        if (activeBinding.ActiveVariantSkillId != 0u)
        {
            return BlockSkillProfile with
            {
                SkillHash = activeBinding.ActiveVariantSkillId,
                ParentSkillId = activeBinding.BaseSkillId,
                WeaponSlot = session.ActiveWeaponSlot
            };
        }

        // Longbow (1926003110u, Overtaker) active variant wire ID is unverified; fall back to verified Greatsword
        // Iron Point Parry (1926432504u -> 1936926228u) with WeaponSlot=0 so HandleSkillCast auto-swaps cleanly.
        return BlockSkillProfile;
    }

    private ZoneActiveSkillBarNotify BuildActiveSkillBar(WorldSessionState session, bool unlockAll = false, bool hotbarOnly = false) =>
        _equipmentHandler.BuildActiveSkillBar(session, unlockAll, hotbarOnly);

    private static ZoneTutorialFeatureUnlockNotify BuildFeatureCooldownSnapshot(
        WorldSessionState session,
        int[] featureIds,
        DateTimeOffset now) =>
        EquipmentAndWeaponHandler.BuildFeatureCooldownSnapshot(session, featureIds, now);

    private static ZoneMovementParamsNotify BuildMovementParams()
    {
        ZoneMovementParamEntry Make(uint id, float p2b, float p4b, float p5a, float p5b, float p2a = 1.0f) => new()
        {
            ParamId = id,
            Block = new ZoneMovementParamBlock
            {
                BaseSpeed = 650.0f,
                Pair2 = new ZoneMovementFloatPair { Value1 = p2a, Value2 = p2b },
                Pair3 = new ZoneMovementFloatPair { Value1 = p2a, Value2 = p2b },
                Pair4 = new ZoneMovementFloatPair { Value2 = p4b },
                Pair5 = new ZoneMovementFloatPair { Value1 = p5a, Value2 = p5b }
            }
        };

        return new ZoneMovementParamsNotify
        {
            Entries =
            {
                Make(1892580586u, 0.537f, 3.85f, 1.0f, 0.7f),
                Make(1892655840u, 0.537f, 3.85f, 1.0f, 0.7f),
                Make(1897243744u, 6.2f, 9.0f, 1.8f, 1.0f, p2a: 8.0f),
                Make(1931873524u, 0.537f, 9.0f, 1.0f, 0.7f)
            }
        };
    }

    private static ZoneEntityCombatStateNotify BuildCombatState(WorldSessionState session, GateTimestamp timestamp) => new()
    {
        EntityId = session.EntityId,
        Sequence = 34,
        StateHash = 1891038500u,
        TimerA = 4000,
        TimerB = 2000,
        Transform = new WorldTransform
        {
            Position = new WorldVector3 { X = session.X, Y = session.Y, Z = session.Z },
            Heading = session.Heading
        },
        PositionOnly = new WorldTransform
        {
            Position = new WorldVector3 { X = session.X, Y = session.Y, Z = session.Z }
        },
        OwnerOrFlag = 1UL,
        AliveFlag = 1,
        ServerTime = timestamp
    };

    private static ZoneActorStateNotify BuildActorControllerState(
        WorldSessionState session,
        uint stateHash,
        uint slotType,
        ulong targetEntityId,
        int lifeMode,
        int sequence,
        bool includeTransform = true,
        int stateFlagA = 1,
        int stateFlagB = 1)
    {
        var msg = new ZoneActorStateNotify
        {
            StateHash = stateHash,
            EntityId = session.EntityId,
            SlotType = slotType,
            TargetEntityId = targetEntityId,
            StateFlagA = stateFlagA,
            StateFlagB = stateFlagB,
            LifeMode = lifeMode,
            ActorFlags = 2
        };

        if (sequence > 0)
        {
            msg.Sequence = sequence;
        }

        if (includeTransform)
        {
            msg.Transform = new WorldTransform
            {
                Position = new WorldVector3 { X = session.X, Y = session.Y, Z = session.Z },
                Heading = session.Heading
            };
        }

        return msg;
    }

    private static ZoneActorAttrTimerNotify BuildActorAttrTimer(
        WorldSessionState session,
        uint attrHash,
        int slotType,
        long valueA,
        long valueB,
        int seqA,
        int seqB) => new()
    {
        AttrHash = attrHash,
        EntityId = session.EntityId,
        SlotType = slotType,
        TargetEntityId = session.EntityId,
        ValueA = valueA,
        ValueB = valueB,
        Flag10 = 2,
        SeqA = seqA,
        SeqB = seqB,
        Flag17 = 2
    };

    private static ZoneReadyStatsReply BuildWeaponSwapStatsReply(WorldSessionState session, int activeWeaponSlot)
    {
        bool isSecondary = activeWeaponSlot == 1;
        int maxHp = session.MaxHp > 0 ? session.MaxHp : 5562;
        int maxMp = session.MaxMp > 0 ? session.MaxMp : 3000;
        var reply = new ZoneReadyStatsReply
        {
            Container = new ZoneReadyStatsContainer
            {
                Stats = new ZonePlayerStatsDelta
                {
                    MaxHp = new ZoneStatIntValue { Value = maxHp },
                    HpRegen = new ZoneStatIntValue { Value = 404900 },
                    CurrentMp = new ZoneStatIntValue { Value = session.CurrentMp },
                    LevelSummary = new ZonePlayerLevelSummary
                    {
                        Summary = new ZonePlayerLevelValue { Id = 12, Value = isSecondary ? 804 : 3344 },
                        Tier = isSecondary ? 3 : 5
                    },
                    Entries =
                    {
                        new ZoneStatEntry { StatId = 5, BaseValue = 4, BonusA = isSecondary ? 96 : 60, TotalValue = isSecondary ? 100 : 64 },
                        new ZoneStatEntry { StatId = 7, BonusA = isSecondary ? 32 : 66, TotalValue = isSecondary ? 32 : 66 },
                        new ZoneStatEntry { StatId = 10, BonusA = 1350, TotalValue = 1350 },
                        new ZoneStatEntry
                        {
                            StatId = 12,
                            BonusA = isSecondary ? 3200 : 770,
                            BonusB = isSecondary ? 144 : 34,
                            TotalValue = isSecondary ? 3344 : 804
                        },
                        new ZoneStatEntry { StatId = 16, BaseValue = 30000, BonusA = 374900, TotalValue = 404900 },
                        new ZoneStatEntry { StatId = 28, BaseValue = maxMp, TotalValue = maxMp },
                        new ZoneStatEntry { StatId = 208 }
                    }
                },
                Empty7 = ByteString.Empty
            }
        };

        if (isSecondary)
        {
            reply.Flag5 = 2;
        }
        else
        {
            reply.Flag6 = 2;
        }

        return reply;
    }

    private static ZoneScheduleTimersNotify BuildScheduleTimers()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return new ZoneScheduleTimersNotify
        {
            Body = new ZoneScheduleTimersBody
            {
                Id = 1UL,
                T2 = new GateTimestamp { Seconds = now - 86400 },
                T3 = new GateTimestamp { Seconds = now + 86400 },
                T4 = new GateTimestamp { Seconds = now - 86400 },
                T5 = new GateTimestamp { Seconds = now + 86400 },
                T6 = new GateTimestamp { Seconds = now - 86400 },
                Flag7 = 1,
                Id8 = 1UL,
                T9 = new GateTimestamp { Seconds = now + 86400 }
            }
        };
    }

    private static ZoneTutorialFeatureUnlockNotify BuildFeatureUnlocks(IEnumerable<int> ids)
    {
        var msg = new ZoneTutorialFeatureUnlockNotify();
        foreach (int id in ids)
        {
            msg.Entries.Add(new ZoneFeatureUnlockEntry { FeatureId = id });
        }

        return msg;
    }

    private static byte[] EncodePackedVarints(IEnumerable<uint> values)
    {
        using var ms = new MemoryStream();
        var cos = new CodedOutputStream(ms);
        foreach (uint v in values)
        {
            cos.WriteUInt32(v);
        }

        cos.Flush();
        return ms.ToArray();
    }

    private static byte[] EncodePackedVarints(IEnumerable<ulong> values)
    {
        using var ms = new MemoryStream();
        var cos = new CodedOutputStream(ms);
        foreach (ulong v in values)
        {
            cos.WriteUInt64(v);
        }

        cos.Flush();
        return ms.ToArray();
    }

    internal static ZoneNpcSpawnNotify BuildNpcSpawnNotify(NpcRuntimeState npc) => new()
    {
        EntityGuidA = 2404139430977010000UL + (npc.EntityId % 100_000UL),
        EntityGuidB = 2332081824104462924UL,
        EntityId = npc.EntityId,
        NpcTemplateId = npc.NpcTemplateId,
        Group6 = new ZoneSlotTabEntry { TabId = 1008 },
        Group7 = new ZoneSlotTabEntry { TabId = 1008 },
        Empty9 = ByteString.Empty,
        Flag10 = new ZoneSlotTabEntry { TabId = 2 },
        Transform = new WorldTransform
        {
            Position = new WorldVector3 { X = npc.X, Y = npc.Y, Z = npc.Z },
            Heading = npc.Heading
        },
        ScaleOrYaw = 80.0f,
        CurrentHp = npc.CurrentHp,
        Sub18 = new ZoneNpcSpawnSub18 { Flag1 = 2, Flag4 = 1 },
        Flag21 = new ZoneSlotTabEntry { TabId = 1 },
        UnknownField22 = 148,
        UnknownField26 = 1,
        Level = npc.Level > 0 ? npc.Level : 18,
        UnknownField29 = 1,
        UnknownField30 = 1,
        ZoneNpcId = npc.NpcTemplateId,
        Flag46 = 1,
        HpPercent = npc.MaxHp > 0 ? Math.Clamp((npc.CurrentHp * 100) / npc.MaxHp, 0, 100) : 100
    };

    private static bool IsVerifiedHostileTutorialNpc(int npcTemplateId) => npcTemplateId switch
    {
        2020018 or 2020020 or 20060008 or 20060004 or 2020016 or 20060016
            or 2020046 or 2020048 or 2020050 or 4020496 or 4020490 or 4020492 => true,
        _ => false
    };

    private static float ResolveNpcAggroRangeCm(NpcTemplateEntity? tmpl)
    {
        const float DefaultAggroRangeCm = 1200.0f;
        if (tmpl is null || string.IsNullOrWhiteSpace(tmpl.RawPropertiesJson))
        {
            return DefaultAggroRangeCm;
        }

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(tmpl.RawPropertiesJson);
            System.Text.Json.JsonElement root = doc.RootElement;
            if (root.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                foreach (string propName in new[] { "AggroRangeCm", "AggroRange", "SightRange", "DetectRange", "RecognitionRange" })
                {
                    if (root.TryGetProperty(propName, out System.Text.Json.JsonElement el) &&
                        el.ValueKind == System.Text.Json.JsonValueKind.Number &&
                        el.TryGetSingle(out float val) &&
                        val > 0.0f)
                    {
                        return val <= 50.0f ? val * 100.0f : Math.Clamp(val, 400.0f, 2000.0f);
                    }
                }
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // Fall back to default aggro radius on non-JSON fragments.
        }

        return DefaultAggroRangeCm;
    }

    private (float X, float Y, float Z) ResolveSafeSpawn(uint zoneId)
    {
        if (gameDataRepository?.CachedCatalog is { SafePoints.Count: > 0 } catalog)
        {
            ZoneSafePointEntity? match = catalog.SafePoints
                .Where(sp => sp.ZoneId == (int)zoneId)
                .OrderByDescending(sp => sp.IsDefaultSpawn)
                .ThenBy(sp => sp.Id)
                .FirstOrDefault();
            if (match is not null && (match.PosX != 0f || match.PosY != 0f || match.PosZ != 0f))
            {
                return (match.PosX, match.PosY, match.PosZ);
            }
        }

        return zoneId == OpenWorldZoneId ? OpenWorldSpawn : TutorialSpawn;
    }

    private static WorldVector3 ToWorldVector3((float X, float Y, float Z) pos) =>
        new() { X = pos.X, Y = pos.Y, Z = pos.Z };

    private (int MpCost, int StaminaCost, int RangeCm, int CooldownMs, int WeaponSlot) ResolveEffectiveSkillSpec(
        WorldSessionState session,
        SkillCastProfile profile)
    {
        SkillTemplateEntity? tpl = null;
        IReadOnlyDictionary<int, SkillTemplateEntity>? skillSource =
            session.SkillTemplates.Count > 0
                ? session.SkillTemplates
                : gameDataRepository?.CachedCatalog?.Skills;

        if (skillSource is { Count: > 0 })
        {
            int hashKey = unchecked((int)profile.SkillHash);
            int halfHashKey = unchecked((int)(profile.SkillHash >> 1));
            int parentKey = unchecked((int)profile.ParentSkillId);
            int halfParentKey = unchecked((int)(profile.ParentSkillId >> 1));

            if (!skillSource.TryGetValue(hashKey, out tpl) &&
                (profile.ParentSkillId == 0 || !skillSource.TryGetValue(parentKey, out tpl)) &&
                !skillSource.TryGetValue(halfHashKey, out tpl) &&
                profile.ParentSkillId != 0)
            {
                skillSource.TryGetValue(halfParentKey, out tpl);
            }
        }

        SkillSetComboMetadata? comboMeta = null;
        if (gameDataRepository?.CachedCatalog?.SkillSetCombos is { Count: > 0 } combos)
        {
            if (!combos.TryGetValue(profile.ParentSkillId, out comboMeta))
            {
                combos.TryGetValue(profile.SkillHash, out comboMeta);
            }
        }

        int rawMpCost = tpl is { ManaCost: > 0 }
            ? (tpl.ManaCost > 500 ? tpl.ManaCost / 10 : tpl.ManaCost)
            : (comboMeta is { IsBasicAttack: true } ? 0 : profile.MpCost);
        int mpCost = rawMpCost > 0 && session.MaxMp > 0 && session.MaxMp < 3000
            ? Math.Max(8, (int)Math.Round(rawMpCost * (session.MaxMp / 3000.0)))
            : rawMpCost;
        int staminaCost = profile.StaminaCost;
        int rangeCm = tpl is { RangeCm: > 0 }
            ? (tpl.RangeCm <= 50 ? tpl.RangeCm * 100 : tpl.RangeCm)
            : profile.RangeCm;
        int cooldownMs = tpl is { CooldownMs: > 0 } ? tpl.CooldownMs : profile.CooldownMs;

        int weaponSlot = profile.WeaponSlot;
        string weaponType = !string.IsNullOrWhiteSpace(tpl?.WeaponType)
            ? tpl.WeaponType
            : (comboMeta?.WeaponType ?? string.Empty);
        if (!string.IsNullOrWhiteSpace(weaponType))
        {
            if (weaponType.Contains("Dagger", StringComparison.OrdinalIgnoreCase) ||
                weaponType.Contains("Bow", StringComparison.OrdinalIgnoreCase) ||
                weaponType.Contains("Crossbow", StringComparison.OrdinalIgnoreCase) ||
                weaponType.Contains("Staff", StringComparison.OrdinalIgnoreCase) ||
                weaponType.Contains("Wand", StringComparison.OrdinalIgnoreCase))
            {
                weaponSlot = 1;
            }
            else if (weaponType.Contains("Sword", StringComparison.OrdinalIgnoreCase) ||
                     weaponType.Contains("Greatsword", StringComparison.OrdinalIgnoreCase))
            {
                weaponSlot = 0;
            }
        }

        return (mpCost, staminaCost, rangeCm, cooldownMs, weaponSlot);
    }

    internal static void AdvanceCombatAnchorByMoveCredit(
        WorldSessionState session,
        NpcRuntimeState npc,
        int desiredRangeCm)
    {
        if (session.EncryptedMoveCreditCm <= 0.0f)
        {
            return;
        }

        float dx = npc.X - session.AnchorX;
        float dy = npc.Y - session.AnchorY;
        float dist = MathF.Sqrt((dx * dx) + (dy * dy));
        float targetStandOff = MathF.Max(180.0f, (desiredRangeCm > 0 ? desiredRangeCm : 320.0f) * 0.65f);
        if (dist <= targetStandOff)
        {
            return;
        }

        float needed = dist - targetStandOff;
        float move = MathF.Min(needed, session.EncryptedMoveCreditCm);
        if (move <= 1.0f || dist <= 1.0f)
        {
            return;
        }

        session.EncryptedMoveCreditCm -= move;
        float ratio = move / dist;
        session.AnchorX += dx * ratio;
        session.AnchorY += dy * ratio;
        session.AnchorZ = EstimateSafeAnchorZ(session, session.AnchorX, session.AnchorY, npc.HomeZ);
    }

    internal static void AdvanceAnchorAlongExploration(WorldSessionState session)
    {
        if (session.EncryptedMoveCreditCm < 600.0f)
        {
            return;
        }

        NpcRuntimeState? nextEncounter = null;
        if (session.CurrentTargetEntityId > 0 &&
            session.SpawnedNpcs.TryGetValue(session.CurrentTargetEntityId, out NpcRuntimeState? selected) &&
            selected.IsHostile &&
            selected.CurrentHp > 0)
        {
            nextEncounter = selected;
        }
        else
        {
            nextEncounter = session.SpawnedNpcs.Values
                .Where(n => n.IsHostile && n.CurrentHp > 0 && !n.HasDiedOnce)
                .OrderBy(n => ((n.X - session.AnchorX) * (n.X - session.AnchorX)) + ((n.Y - session.AnchorY) * (n.Y - session.AnchorY)))
                .FirstOrDefault();
        }

        if (nextEncounter is null)
        {
            return;
        }

        float dx = nextEncounter.X - session.AnchorX;
        float dy = nextEncounter.Y - session.AnchorY;
        float dist2D = MathF.Sqrt((dx * dx) + (dy * dy));
        const float approachStopDist = 650.0f;
        if (dist2D <= approachStopDist)
        {
            return;
        }

        float step = MathF.Min(dist2D - approachStopDist, MathF.Min(session.EncryptedMoveCreditCm, 650.0f));
        if (step <= 1.0f || dist2D <= 1.0f)
        {
            return;
        }

        session.EncryptedMoveCreditCm -= step;
        float ratio = step / dist2D;
        session.AnchorX += dx * ratio;
        session.AnchorY += dy * ratio;
        session.AnchorZ = EstimateSafeAnchorZ(session, session.AnchorX, session.AnchorY, nextEncounter.HomeZ);
    }

    internal static void AdvanceAnchorAwayFromAggroedNpc(WorldSessionState session)
    {
        NpcRuntimeState? nearestThreat = session.SpawnedNpcs.Values
            .Where(n => n.IsHostile && n.CurrentHp > 0 && n.IsAggroed)
            .OrderBy(n => ((n.X - session.AnchorX) * (n.X - session.AnchorX)) + ((n.Y - session.AnchorY) * (n.Y - session.AnchorY)))
            .FirstOrDefault();
        if (nearestThreat is null)
        {
            return;
        }

        float dx = session.AnchorX - nearestThreat.X;
        float dy = session.AnchorY - nearestThreat.Y;
        float dist2D = MathF.Sqrt((dx * dx) + (dy * dy));
        if (dist2D > 1650.0f)
        {
            return;
        }

        float dirX;
        float dirY;
        if (dist2D > 5.0f)
        {
            dirX = dx / dist2D;
            dirY = dy / dist2D;
        }
        else
        {
            float homeDx = session.X - nearestThreat.X;
            float homeDy = session.Y - nearestThreat.Y;
            float homeLen = MathF.Sqrt((homeDx * homeDx) + (homeDy * homeDy));
            if (homeLen > 5.0f)
            {
                dirX = homeDx / homeLen;
                dirY = homeDy / homeLen;
            }
            else
            {
                dirX = 0.7071f;
                dirY = -0.7071f;
            }
        }

        session.AnchorX += dirX * 165.0f;
        session.AnchorY += dirY * 165.0f;
        session.AnchorZ = EstimateSafeAnchorZ(session, session.AnchorX, session.AnchorY, nearestThreat.HomeZ);

        float postDx = session.AnchorX - nearestThreat.X;
        float postDy = session.AnchorY - nearestThreat.Y;
        float postDist3D = MathF.Sqrt((postDx * postDx) + (postDy * postDy) + ((session.AnchorZ - nearestThreat.Z) * (session.AnchorZ - nearestThreat.Z)));
        if (postDist3D > 300.0f && nearestThreat.PendingHitAtUtc is not null)
        {
            nearestThreat.PendingHitAtUtc = null;
        }
    }

    private static float EstimateSafeAnchorZ(WorldSessionState session, float x, float y, float fallbackZ)
    {
        float bestDistSq = float.MaxValue;
        float bestZ = fallbackZ;
        foreach (NpcRuntimeState npc in session.SpawnedNpcs.Values)
        {
            float dx = npc.HomeX - x;
            float dy = npc.HomeY - y;
            float dSq = (dx * dx) + (dy * dy);
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                bestZ = npc.HomeZ;
            }
        }

        return bestZ;
    }

    internal static void AdvanceCombatAnchorTowardNpc(WorldSessionState session, NpcRuntimeState npc)
    {
        float dx = npc.X - session.AnchorX;
        float dy = npc.Y - session.AnchorY;
        float dist = MathF.Sqrt((dx * dx) + (dy * dy));
        if (dist <= 240.0f)
        {
            return;
        }

        if (dist > 1.0f)
        {
            float scale = (dist - 200.0f) / dist;
            session.AnchorX += dx * scale;
            session.AnchorY += dy * scale;
            session.AnchorZ = npc.Z;
        }
    }

    internal static uint ComputeWireHeading(float dx, float dy)
    {
        double radians = Math.Atan2(dy, dx);
        double scaled = (radians * 65536.0) / Math.PI;
        int wrapped = ((int)Math.Round(scaled) % 131072 + 131072) % 131072;
        return unchecked((uint)wrapped);
    }

    private static bool TryParseProto<TMessage>(
        ReadOnlySpan<byte> payload,
        MessageParser<TMessage> parser,
        [NotNullWhen(true)] out TMessage? message)
        where TMessage : class, IMessage<TMessage>
    {
        try
        {
            message = parser.ParseFrom(payload);
            return true;
        }
        catch (InvalidProtocolBufferException)
        {
            message = null;
            return false;
        }
    }
}
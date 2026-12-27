#if WITH_SSMP
using System;
using SilkConnect.Combat;
using SilkConnect.Room;
using SSMP.Networking.Packet;

namespace SilkConnect
{
    internal static class TestRuntime { internal static bool IsRoomTest => true; }
}
namespace SilkConnect.Room
{
    internal static class RoomEventTrace
    {
        internal static IDisposable? Measure(string stage, object? packet = null) => null;
    }
}
namespace SilkConnect.Tests
{
    // Use the pinned SSMP packet implementation, including its real string and
    // byte-array encoding. No substitute wire serializer is used in these tests.
    internal static class CombatPacketRules
    {
        private static readonly Type PacketType = typeof(IPacket).Assembly.GetType("SSMP.Networking.Packet.Packet", true)!;
        private static IPacket Packet(byte[]? bytes = null) => (IPacket)(bytes == null ? Activator.CreateInstance(PacketType)! : Activator.CreateInstance(PacketType, new object[] { bytes })!);
        private static byte[] Bytes(IPacket packet) => (byte[])PacketType.GetMethod("ToArray")!.Invoke(packet, null)!;
        private static CombatPacket Source(CombatKind kind) => new()
        {
            Kind = kind, Session = "0123456789abcdef0123456789abcdef", Visit = 23, Epoch = 901, Authority = true,
            EncounterId = 500, Attempt = 41, Entity = 12345, Lifecycle = 7, Revision = 39, Hp = 213, Life = EnemyLife.Alive,
            Attacker = 2, AttackerConnection = 72, AttackerVisit = 18, AttackSequence = 123, Damage = 13, Direction = 90,
            ObjectPath = "Dancer Control[0]/Core[2]", Prefab = "Dancer", Spawned = true,
            HitData = "{hit:1}", AttackType = 2, SpecialType = 4, SilkGeneration = 1, FirstHit = true, SilkAllowed = true,
            NailSource = true, NailAllowed = true, ReaperAllowed = true,
            X = 12.5f, Y = -2.25f, VelocityX = 3, VelocityY = -4, Facing = -1,
            Presentation = "[{animations:[{clip:Idle,time:1.25}]}]", NativeState = "[{fsm:Control,state:Idle}]"
        };
        internal static void Run(Action<bool, string> expect)
        {
            foreach (CombatKind kind in Enum.GetValues(typeof(CombatKind)))
            {
                if (kind == CombatKind.WorldPoseBatch) continue; // The batch has its own round-trip assertions below.
                var source = Source(kind);
                if (kind == CombatKind.PlayerClash) source.SmallClash = true;
                if (kind == CombatKind.WorldCurrencyDrop)
                {
                    source.DropX = 12.5f; source.DropY = -2.25f; source.DropZ = 0.75f;
                    source.DropSpeedMin = 4; source.DropSpeedMax = 9; source.DropAngleMin = 35; source.DropAngleMax = 145;
                    source.SmallGeoCount = 2; source.MediumGeoCount = 1; source.LargeGeoCount = 3;
                    source.LargeSmoothGeoCount = 4; source.ShellShardCount = 5;
                    source.DropGeoFlash = true; source.DropShardFlash = false;
                }
                var wire = Packet(); source.WriteData(wire); wire.Write(0x1234abcdu);
                var reader = Packet(Bytes(wire)); var restored = new CombatPacket(); restored.ReadData(reader);
                expect(reader.ReadUInt() == 0x1234abcdu, kind + " consumes its exact wire frame");
                expect(restored.Kind == kind && restored.Session == source.Session && restored.Visit == source.Visit && restored.Revision == source.Revision, kind + " routing and ordering round trip");
                if (kind == CombatKind.PlayerClash)
                {
                    expect(restored.ValidClash && restored.IsReliable && !restored.IsPose && restored.SmallClash &&
                        restored.X == source.X && restored.Y == source.Y && restored.Attacker == source.Attacker &&
                        restored.AttackerConnection == source.AttackerConnection && restored.AttackerVisit == source.AttackerVisit,
                        "clash is a distinct reliable event with contact point and sender");
                    expect(!restored.HasPresentation && !restored.HasNativeState && restored.Damage == 0 && restored.Entity == 0,
                        "clash cannot carry damage or native actor state");
                    restored.X = float.NaN; expect(!restored.ValidClash, "reject invalid clash point");
                    restored.X = 0; restored.Y = float.PositiveInfinity; expect(!restored.ValidClash, "reject infinite clash point");
                    restored.Y = 0; restored.Revision = 0; expect(!restored.ValidClash, "reject unsequenced clash");
                    continue;
                }
                if (source.IsDeathEffect)
                {
                    expect(restored.IsReliable && restored.HasDeathCorpse && restored.AttackType == source.AttackType &&
                        restored.SpecialType == source.SpecialType && restored.Direction == source.Direction && restored.Facing == source.Facing &&
                        restored.VelocityX == source.VelocityX && restored.VelocityY == source.VelocityY && restored.FirstHit,
                        kind + " preserves corpse choice, elements and native fling");
                    source.HasDeathCorpse = false;
                    var particles = Packet(); source.WriteData(particles);
                    var burst = new CombatPacket(); burst.ReadData(Packet(Bytes(particles)));
                    expect(!burst.HasDeathCorpse, kind + " particle-only event never invents a body");
                }
                else expect(!restored.HasDeathCorpse, kind + " cannot trigger a corpse");
                expect(restored.Presentation == source.Presentation, kind + " compressed presentation round trip");
                if (kind == CombatKind.WorldPose)
                {
                    expect(restored.Epoch == source.Epoch && restored.EncounterId == source.EncounterId && restored.Attempt == source.Attempt && restored.Entity == source.Entity && restored.Lifecycle == source.Lifecycle, "WorldPose keeps all authority/attempt/incarnation guards");
                    expect(restored.X == source.X && restored.Y == source.Y && restored.VelocityX == source.VelocityX && restored.VelocityY == source.VelocityY && restored.Facing == source.Facing, "WorldPose preserves motion");
                    expect(restored.ObjectPath.Length == 0 && restored.Prefab.Length == 0 && restored.HitData.Length == 0 && !restored.HasNativeState, "WorldPose excludes reliable-only payloads");
                }
                else if (kind == CombatKind.WorldVisual)
                    expect(restored.IsReliable && restored.X == source.X && restored.Y == source.Y &&
                        restored.Facing == source.Facing && restored.Entity == source.Entity && restored.Lifecycle == source.Lifecycle,
                        "WorldVisual carries reliable contact presentation and the corresponding pose for the same lifetime");
                else if (kind == CombatKind.PlayerPresentation)
                    expect(restored.Attacker == source.Attacker && restored.AttackerConnection == source.AttackerConnection && restored.AttackerVisit == source.AttackerVisit && !restored.HasNativeState, "player animation preserves original sender identity without native state");
                else if (kind == CombatKind.WorldCurrencyDrop)
                    expect(restored.DropX == source.DropX && restored.DropY == source.DropY && restored.DropZ == source.DropZ &&
                        restored.DropSpeedMin == source.DropSpeedMin && restored.DropSpeedMax == source.DropSpeedMax &&
                        restored.DropAngleMin == source.DropAngleMin && restored.DropAngleMax == source.DropAngleMax &&
                        restored.SmallGeoCount == source.SmallGeoCount && restored.MediumGeoCount == source.MediumGeoCount &&
                        restored.LargeGeoCount == source.LargeGeoCount && restored.LargeSmoothGeoCount == source.LargeSmoothGeoCount &&
                        restored.ShellShardCount == source.ShellShardCount && restored.DropGeoFlash == source.DropGeoFlash &&
                        restored.DropShardFlash == source.DropShardFlash, "WorldCurrencyDrop preserves base currency roll and fling parameters");
                else
                    expect(restored.Epoch == source.Epoch && restored.AttackSequence == source.AttackSequence && restored.HitData == source.HitData && restored.NativeState == source.NativeState && restored.SilkAllowed, kind + " reliable/unmodified metadata remains intact");
            }
            var checkpoint = Source(CombatKind.WorldCheckpoint);
            checkpoint.RecoveryOnly = true;
            var checkpointWire = Packet(); checkpoint.WriteData(checkpointWire);
            var received = new CombatPacket(); received.ReadData(Packet(Bytes(checkpointWire)));
            var baseline = new CombatPacket { Kind = CombatKind.WorldSnapshot }; baseline.CopyNativeFrom(received);
            expect(received.RecoveryOnly && received.IsReliable && received.Lifecycle == checkpoint.Lifecycle &&
                received.Revision == checkpoint.Revision && received.HasNativeState, "recovery-only checkpoint retains ordered incarnation identity");
            expect(baseline.HasNativeState && baseline.TryExpandNative(out var native, out _) && native == checkpoint.NativeState,
                "retained compressed checkpoint can be recovered from a newly built baseline");
            baseline.ClearNative();
            expect(!baseline.HasNativeState && received.HasNativeState, "clearing a terminal baseline leaves the source untouched");
            var presence = new PresencePacket { HasPosition = true, HasMap = true, Health = 4, Capacity = 5, RttMs = 23 };
            var latest = presence.ForSession("recipient");
            latest.X += .1f; latest.MapY += .01f; latest.RttMs += 2;
            expect(presence.ShouldRelay(null, 0) && !latest.ShouldRelay(presence, .75) && latest.ShouldRelay(presence, 1),
                "first presence is immediate and idle/jitter samples use the heartbeat");
            latest.MapY += .06f;
            expect(!latest.ShouldRelay(presence, .25) && latest.ShouldRelay(presence, .5), "map moves are gated and compare to last relayed value");
            latest.MapY = 0; latest.RttMs = 40;
            expect(latest.ShouldRelay(presence, .5), "meaningful RTT change is relayed");
            latest.Dead = true;
            expect(latest.ShouldRelay(presence, .1) && presence.ShouldRelay(latest, .1), "down and revive bypass the relay interval");
            latest.Dead = false; latest.Health = 2;
            expect(latest.ShouldRelay(presence, .1), "health changes bypass the relay interval");
            expect(presence.Session.Length == 0 && latest.Session == "recipient", "recipient copy preserves the cached presence sample");
            var compact = Source(CombatKind.WorldPose); compact.NativeState = "";
            compact.PoseQueuedAt = 123;
            var original = Source(CombatKind.WorldSnapshot); original.NativeState = "";
            var small = new LengthCountingPacket(); compact.WriteData(small);
            var full = new LengthCountingPacket(); original.WriteData(full);
            expect(small.Length < full.Length - 80, "compact world frame removes at least 80 bytes for representative paths");
            expect(small.Length == 116 && full.Length == 233, $"scoped pose with presentation is 116 bytes and the reliable snapshot is 233 bytes (observed {small.Length} versus {full.Length})");
            var frame = Packet(); compact.WriteData(frame);
            expect(Bytes(frame).Length == small.Length, "length counter matches real SSMP wire bytes");
            var wirePose = new CombatPacket(); wirePose.ReadData(Packet(Bytes(frame)));
            expect(wirePose.PoseQueuedAt == 0, "local queue timestamps never cross the wire");
            var plain = Source(CombatKind.WorldPose); plain.Session = "0000000000000010abcdef0123456789";
            plain.EncounterId = 0; plain.Attempt = 0; plain.Presentation = ""; plain.Facing = 1;
            var plainWire = Packet(); plain.WriteData(plainWire); plainWire.Write(123u);
            var plainBytes = Bytes(plainWire);
            var plainReader = Packet(plainBytes); wirePose.ReadData(plainReader);
            expect(plainBytes.Length == 66 && plainReader.ReadUInt() == 123u && !plain.RequiresChunk,
                "root world pose is exactly 62 bytes with no variable payload");
            expect(wirePose.Session == plain.Session && wirePose.EncounterId == 0 && wirePose.Attempt == 0 &&
                wirePose.Facing == 1 && !wirePose.HasPresentation, "compact room token preserves leading zeros and clears absent fields");
            plainBytes[21] |= 0x80;
            bool unknownPoseFlag = false;
            try { new CombatPacket().ReadData(Packet(plainBytes)); } catch (System.IO.InvalidDataException) { unknownPoseFlag = true; }
            expect(unknownPoseFlag, "unrecognized compact world pose flags are rejected");
            var poses = new WorldPoseSample[CombatPacket.MaxWorldPoses];
            for (int i = 0; i < poses.Length; i++) poses[i] = new WorldPoseSample((ulong)(123 + i), 2, 42,
                (i * 3, 17, 6, -9, i % 2 == 0 ? 1 : -1), i % 2 == 0 ? ((ushort)3599, (byte)173) : null);
            var batch = Source(CombatKind.WorldPoseBatch); batch.WorldPoses = poses;
            var batchWire = Packet(); batch.WriteData(batchWire); batchWire.Write(123u);
            var batchBytes = Bytes(batchWire);
            var batchReader = Packet(batchBytes); var readBatch = new CombatPacket(); readBatch.ReadData(batchReader);
            expect(batchBytes.Length == 872 && batchReader.ReadUInt() == 123u && !batch.RequiresChunk && !batch.IsReliable,
                "maximum mixed world pose batch uses a single bounded unreliable message");
            var decodedPoses = readBatch.WorldPoses;
            expect(decodedPoses.Length == poses.Length, "batched pose count round-trips");
            for (int i = 0; i < decodedPoses.Length; i++)
            {
                var pose = readBatch.ExpandWorldPose(i); var expected = poses[i];
                expect(pose.Kind == CombatKind.WorldPose && pose.Session == batch.Session && pose.Visit == batch.Visit &&
                    pose.EncounterId == batch.EncounterId && pose.Attempt == batch.Attempt && pose.Epoch == batch.Epoch &&
                    pose.Entity == expected.Entity && pose.Lifecycle == expected.Lifecycle && pose.Revision == expected.Revision &&
                    pose.Facing == expected.Facing && pose.X == expected.X && pose.Y == expected.Y &&
                    pose.VelocityX == expected.VelocityX && pose.VelocityY == expected.VelocityY &&
                    pose.ProjectileVisual == expected.ProjectileVisual, "batch unpacks the complete independent pose state");
                expect(RoomReceivePolicy.TryState(1, pose, out _, out var poseRevision, out _) && poseRevision == expected.Revision,
                    "unpacked pose is eligible for latest-per-entity receive coalescing");
            }
            batchBytes[39] = (byte)(CombatPacket.MaxWorldPoses + 1);
            bool oversizedBatch = false;
            try { readBatch.ReadData(Packet(batchBytes)); } catch (System.IO.InvalidDataException) { oversizedBatch = true; }
            expect(oversizedBatch, "batch count is validated before allocating pose entries");
            var dartSnapshot = Source(CombatKind.WorldSnapshot); dartSnapshot.ProjectileVisual = ((ushort)1201, (byte)51);
            var dartWire = Packet(); dartSnapshot.WriteData(dartWire);
            readBatch.ReadData(Packet(Bytes(dartWire)));
            expect(readBatch.WorldPoses.IsEmpty && readBatch.ProjectileVisual == dartSnapshot.ProjectileVisual &&
                readBatch.Presentation == dartSnapshot.Presentation, "reliable snapshot keeps the latest compact state plus the hierarchy keyframe");
            var bad = Packet(); bad.Write((byte)CombatKind.PlayerPresentation); bad.Write("session"); bad.Write(1);
            bad.Write((ushort)1); bad.Write(1UL); bad.Write(1); bad.Write(1u); bad.Write(PresentationCodec.MaximumCompressedBytes + 1);
            bool refused = false;
            try { new CombatPacket().ReadData(Packet(Bytes(bad))); } catch (System.IO.InvalidDataException) { refused = true; }
            expect(refused, "compact frame still rejects oversized compressed payloads");
            foreach (CombatKind kind in new[] { CombatKind.WorldPose, CombatKind.PlayerPresentation })
            {
                var wire = Packet(); Source(kind).WriteData(wire);
                var reused = Source(CombatKind.WorldSnapshot); reused.InvalidEncounter = reused.Entered = true;
                reused.ReadData(Packet(Bytes(wire)));
                expect(!reused.HasNativeState && reused.HitData.Length == 0 && !reused.Spawned && reused.Direction == 0 &&
                    !reused.InvalidEncounter && !reused.Entered && reused.Encounter == null, kind + " clears stale reliable payloads and metadata on reused parser");
            }
        }
        internal static void WorldPoseBatchReceive(Action<bool, string> expect)
        {
            var queue = new RoomReceiveQueue<RoomMessage>();
            var budget = new RoomReceivePolicy.ReliableBudget();
            var spawn = Source(CombatKind.WorldSnapshot);
            spawn.Lifecycle = spawn.Revision = 1;
            long lifetime = System.Diagnostics.Stopwatch.Frequency / 4;
            CombatPacket Batch(uint life, uint revision, bool second = false)
            {
                var batch = new CombatPacket { Kind = CombatKind.WorldPoseBatch, Session = spawn.Session, Visit = spawn.Visit,
                    Epoch = spawn.Epoch, EncounterId = spawn.EncounterId, Attempt = spawn.Attempt };
                var pose = new WorldPoseSample(spawn.Entity, life, revision, (1, 2, 3, 4, -1), ((ushort)2912, (byte)175));
                batch.WorldPoses = second ? new[] { pose, new WorldPoseSample(spawn.Entity + 1, 1, 1,
                    (5, 6, 7, 8, 1), null) } : new[] { pose };
                var wire = Packet(); batch.WriteData(wire);
                var decoded = new CombatPacket(); decoded.ReadData(Packet(Bytes(wire)));
                return decoded;
            }
            void Enqueue(CombatPacket packet, long now) => RoomReceivePolicy.Enqueue(queue, queue.Generation,
                packet.IsPose ? RoomMessage.CombatPose : RoomMessage.Combat, packet, spawn.Session, now);

            var first = Batch(1, 2, second: true);
            expect(!System.Runtime.CompilerServices.RuntimeHelpers.IsReferenceOrContainsReferences<WorldPoseSample>(),
                "batch samples carry only value fields and share the envelope route");
            var expectedWire = Packet();
            expectedWire.Write((byte)42); expectedWire.Write(0x0123456789abcdefUL); expectedWire.Write(0x0123456789abcdefUL);
            expectedWire.Write(23); expectedWire.Write(901UL); expectedWire.Write((ushort)500); expectedWire.Write(41UL);
            expectedWire.Write((byte)2);
            expectedWire.Write((byte)3); expectedWire.Write(12345UL); expectedWire.Write(1u); expectedWire.Write(2u);
            expectedWire.Write(1f); expectedWire.Write(2f); expectedWire.Write(3f); expectedWire.Write(4f);
            expectedWire.Write((ushort)2912); expectedWire.Write((byte)175);
            expectedWire.Write((byte)0); expectedWire.Write(12346UL); expectedWire.Write(1u); expectedWire.Write(1u);
            expectedWire.Write(5f); expectedWire.Write(6f); expectedWire.Write(7f); expectedWire.Write(8f);
            var encoded = Packet(); first.WriteData(encoded);
            expect(Bytes(encoded).AsSpan().SequenceEqual(Bytes(expectedWire)),
                "protocol 65 mixed batch matches the original SSMP byte layout including angle and alpha");
            foreach (var (offset, value) in new[] { (39, 0), (39, 25), (40, 4), (74, 255) })
            {
                var invalid = Bytes(expectedWire).AsSpan().ToArray(); invalid[offset] = (byte)value;
                if (offset == 74) invalid[73] = 255;
                bool rejected = false;
                try { new CombatPacket().ReadData(Packet(invalid)); } catch (System.IO.InvalidDataException) { rejected = true; }
                expect(rejected, $"reject invalid batch size, flags or angle at {offset} = {value}");
            }
            var builder = new WorldPoseBatchBuilder(27, spawn.Visit, spawn.Epoch, spawn.EncounterId, spawn.Attempt);
            CombatPacket? full = null;
            for (int i = 0; i < 24; i++) full = builder.Add(first.WorldPoses.Span[0]);
            var pendingTail = builder.Add(first.WorldPoses.Span[1]);
            var tail = builder.Flush();
            expect(full != null && full.WorldPoses.Length == 24 && !full.RequiresChunk && !full.IsReliable &&
                full.WorldPoses.Span[0].Entity == spawn.Entity && full.WorldPoses.Span[23].ProjectileVisual == (2912, 175) &&
                pendingTail == null && tail != null && tail.WorldPoses.Length == 1 && tail.WorldPoses.Span[0].Entity == spawn.Entity + 1 &&
                tail.Visit == spawn.Visit && tail.Epoch == spawn.Epoch && tail.EncounterId == spawn.EncounterId &&
                tail.Attempt == spawn.Attempt && builder.Flush() == null,
                "full batch stays immutable across a filtered tail and no empty envelope is produced");
            var scratch = first.ExpandWorldPose(0);
            expect(ReferenceEquals(first.ExpandWorldPose(1, scratch), scratch) && scratch.ProjectileVisual == null &&
                scratch.Entity == spawn.Entity + 1 && scratch.X == 5 && scratch.VelocityY == 8 && scratch.Facing == 1,
                "relay scratch replaces every motion field and clears a previous projectile visual");
            RoomReceivePolicy.Enqueue(queue, queue.Generation, RoomMessage.Combat, first, spawn.Session, 1);
            RoomReceivePolicy.Enqueue(queue, queue.Generation, RoomMessage.CombatPose, first, "old session", 1);
            expect(queue.Count == 0 && !RoomReceivePolicy.TryState(RoomMessage.CombatPose, first, out _, out _, out _),
                "wrong channel/session and the envelope itself cannot introduce pose state");

            for (int i = 0; i < RoomReceivePolicy.ReliableBudget.NonAuxLimit; i++)
                queue.Enqueue(queue.Generation, RoomMessage.Member, i, 1);
            Enqueue(spawn, 2);
            Enqueue(first, 3);
            expect(queue.ReliableCount == 5 && queue.StateCount == 2, "batch adds one state per actor behind the queued spawn");
            for (int i = 0; i < 4; i++)
                expect(budget.TryTake(queue, i, 32, 4, 100, out var item) && !item.IsState && (int)item.Packet == i,
                    "the first frame drains its reliable prefix in FIFO order");
            expect(!budget.TryTake(queue, 4, 32, 4, 100, out _) && queue.StateCount == 2,
                "no first pose crosses an undelivered spawn when regular work is capped");
            var latest = Batch(1, 3);
            Enqueue(latest, 5);
            latest.ReadData(Packet(Bytes(expectedWire)));
            Enqueue(Batch(1, 2), 6);
            expect(queue.Coalesced == 1 && queue.Skipped == 1 && queue.StateCount == 2,
                "only a newer revision replaces its actor while fenced");
            budget = default;
            expect(budget.TryTake(queue, 0, 32, 7, 100, out var snapshot) && snapshot.Packet == spawn,
                "spawn reaches the handler before the first pose");
            expect(budget.TryTake(queue, 1, 32, 7, 100, out var updated) && updated.IsState &&
                updated.Packet is CombatPacket { Kind: CombatKind.WorldPose, Revision: 3 } newest && newest.Entity == spawn.Entity &&
                newest.Session == spawn.Session && newest.Visit == spawn.Visit && newest.Epoch == spawn.Epoch &&
                newest.EncounterId == spawn.EncounterId && newest.Attempt == spawn.Attempt && newest.ProjectileVisual == (2912, 175) &&
                updated.FirstEnqueuedAt == 3 && updated.EnqueuedAt == 5 && updated.ExpiresAt == 5 + lifetime,
                "newest decoded angle/alpha and both arrival times survive the fence");
            expect(!budget.TryTake(queue, 2, 2, 7, 100, out _) && queue.StateCount == 1,
                "each batch entry costs a separate drain slot");
            expect(budget.TryTake(queue, 0, 32, 3 + lifetime, 4 + lifetime, out var expired) &&
                expired.Packet is CombatPacket { Kind: CombatKind.WorldPoseBatch } held && expired.BatchIndex == 1 &&
                held.WorldPoses.Span[1].Entity == spawn.Entity + 1 && expired.ExpiresAt == 3 + lifetime && queue.Skipped == 2,
                "the untouched actor expires at its original motion deadline");

            int oldGeneration = queue.Generation;
            queue.Reset(); budget = default;
            RoomReceivePolicy.Enqueue(queue, oldGeneration, RoomMessage.CombatPose, first, spawn.Session, 8);
            expect(queue.Count == 0, "a delayed batch from before reset cannot refill the queue");
            var retire = spawn.Copy(); retire.Revision = 2; retire.Life = EnemyLife.Retired;
            var reuse = spawn.Copy(); reuse.Lifecycle = 2;
            Enqueue(retire, 9); Enqueue(reuse, 10);
            Enqueue(Batch(2, 1), 11); Enqueue(Batch(1, 999), 12);
            expect(queue.ReliableCount == 2 && queue.StateCount == 2, "late traffic cannot coalesce across a reused ID");
            var owner = new SceneParticipant(1, 1, spawn.Visit);
            var ledger = new WorldCombatLedger(spawn.EncounterId);
            ledger.FollowEncounter(owner, spawn.Epoch, spawn.Attempt, true);
            expect(ledger.Publish(owner, spawn.Epoch, spawn.WorldState), "initialize the original checkout");
            foreach (var expected in new[] { retire, reuse })
                expect(budget.TryTake(queue, 0, 32, 13, 100, out var entry) && entry.Packet == expected &&
                    ledger.Publish(owner, expected.Epoch, expected.WorldState), "retirement and reuse are delivered in order");
            expect(budget.TryTake(queue, 2, 32, 13, 100, out var live) && live.Packet is CombatPacket { Lifecycle: 2 } current &&
                ledger.AcceptPose(owner, current.Epoch, current.Entity, current.Lifecycle, current.Revision),
                "the new checkout accepts its first pose");
            expect(budget.TryTake(queue, 3, 32, 13, 100, out var late) && late.Packet is CombatPacket { Lifecycle: 1 } old &&
                !ledger.AcceptPose(owner, old.Epoch, old.Entity, old.Lifecycle, old.Revision) &&
                ledger.IsCurrentPose(spawn.Entity, 2, 1) && queue.Count == 0,
                "a high-revision pose from the retired checkout cannot replace the live one");

            queue.Reset(); budget = default;
            var ordinary = first.ExpandWorldPose(0); ordinary.Revision = 1;
            Enqueue(ordinary, 15); Enqueue(first, 16);
            var otherAttempt = Batch(1, 1); otherAttempt.Attempt++;
            var otherEpoch = Batch(1, 1); otherEpoch.Epoch++;
            Enqueue(otherAttempt, 17); Enqueue(otherEpoch, 18);
            expect(queue.Coalesced == 1 && queue.StateCount == 4 &&
                budget.TryTake(queue, 0, 32, 19, 100, out var merged) && merged.FirstEnqueuedAt == 15 &&
                merged.Packet is CombatPacket { Kind: CombatKind.WorldPose, Revision: 2 } mergedPose &&
                mergedPose.Entity == ordinary.Entity && mergedPose.Attempt == ordinary.Attempt && mergedPose.Epoch == ordinary.Epoch,
                "single and batched poses share a stream only within the same epoch, attempt and lifecycle");
        }
        internal static void Timing(Action<bool, string> expect)
        {
            CombatTiming.BeginVisit(1); CombatTiming.Packet("WorldPose", 999, 0, 0);
            var window = CombatTiming.BeginWindow();
            CombatTiming.Packet("WorldPose", 100, 0, 20);
            using (CombatTiming.Measure("restore")) { }
            window.Stop(); CombatTiming.Packet("WorldPose", 200, 0, 40);
            var bounded = window.Inventory();
            expect(bounded["network"]!["WorldPose"]!.Value<long>("bytes") == 100, "bounded counters exclude before/after traffic");
            expect(bounded["restore"]!.Value<long>("calls") == 1, "bounded operation timing is independent");
            expect(CombatTiming.Inventory()["network"]!["WorldPose"]!.Value<long>("bytes") == 1299, "visit cumulative totals stay available");
            var second = CombatTiming.BeginWindow(); CombatTiming.BeginVisit(2); CombatTiming.Packet("WorldPose", 50, 0, 0);
            expect(second.Inventory()["window"]!.Value<string>("endedBy") == "scene-change" && !second.Inventory()["network"]!.HasValues, "scene changes end trace window before new visit traffic");
            expect((double)bounded["window"]!["seconds"]! >= 0 && (string)bounded["window"]!["scope"]! == "motion-trace", "measurement interval is explicit");
        }
    }
}
#endif

#if WITH_SSMP
namespace UnityEngine
{
    internal static class Time { internal static int frameCount => 0; }
}
#endif

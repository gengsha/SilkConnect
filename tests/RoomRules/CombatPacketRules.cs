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
                var source = Source(kind);
                var wire = Packet(); source.WriteData(wire); wire.Write(0x1234abcdu);
                var reader = Packet(Bytes(wire)); var restored = new CombatPacket(); restored.ReadData(reader);
                expect(reader.ReadUInt() == 0x1234abcdu, kind + " consumes its exact wire frame");
                expect(restored.Kind == kind && restored.Session == source.Session && restored.Visit == source.Visit && restored.Revision == source.Revision, kind + " routing and ordering round trip");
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
            expect(small.Length == 116 && full.Length == 232, $"scoped pose with presentation is 116 bytes and the reliable snapshot remains 232 bytes (observed {small.Length} versus {full.Length})");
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

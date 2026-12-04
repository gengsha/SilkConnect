#if WITH_SSMP
using System;
using SilkConnect.Combat;
using SSMP.Networking.Packet;

namespace SilkConnect.Room;

internal sealed class PresencePacket : IPacketData
{
    internal string Session = "";
    internal ushort Player;
    internal ulong Connection;
    internal uint VisitRevision;
    internal uint Sequence;
    internal bool IsEcho;
    internal uint ClientStampMs;
    internal short RttMs = -1;
    internal byte Health;
    internal byte Capacity;
    internal byte Temporary;
    internal bool Dead;
    internal float X;
    internal float Y;
    internal bool HasPosition;
    internal bool HasMap;
    internal float MapX;
    internal float MapY;

    internal PresencePacket ForSession(string session)
    {
        var copy = (PresencePacket)MemberwiseClone();
        copy.Session = session;
        return copy;
    }

    internal bool ShouldRelay(PresencePacket? prior, double elapsed)
    {
        if (prior == null || elapsed >= PresenceCadence.HeartbeatSeconds || Health != prior.Health || Capacity != prior.Capacity ||
            Temporary != prior.Temporary || Dead != prior.Dead || HasPosition != prior.HasPosition || HasMap != prior.HasMap ||
            (RttMs < 0) != (prior.RttMs < 0)) return true;
        if (elapsed < PresenceCadence.MovementIntervalSeconds) return false;
        return (HasPosition && PresenceCadence.Moved(X, Y, prior.X, prior.Y, PresenceCadence.WorldDelta)) ||
            (HasMap && PresenceCadence.Moved(MapX, MapY, prior.MapX, prior.MapY, PresenceCadence.MapDelta)) ||
            (RttMs >= 0 && Math.Abs(RttMs - prior.RttMs) >= PresenceCadence.RttDelta);
    }

    public bool IsReliable => false;
    public bool DropReliableDataIfNewerExists => true;

    public void WriteData(IPacket packet)
    {
        if (TestRuntime.IsRoomTest && packet is not LengthCountingPacket)
        {
            var counter = new LengthCountingPacket();
            WriteData(counter);
            CombatTiming.Packet(IsEcho ? "PresenceEcho" : Connection == 0 ? "PresenceUpload" : "PresenceRelay", counter.Length, 0, 0);
        }
        packet.Write(Session);
        packet.Write(Player);
        packet.Write(Connection);
        packet.Write(VisitRevision);
        packet.Write(Sequence);
        packet.Write(IsEcho);
        packet.Write(ClientStampMs);
        packet.Write(RttMs);
        packet.Write(Health);
        packet.Write(Capacity);
        packet.Write(Temporary);
        packet.Write(Dead);
        packet.Write(HasPosition);
        if (HasPosition)
        {
            packet.Write(X);
            packet.Write(Y);
        }
        packet.Write(HasMap);
        if (HasMap)
        {
            packet.Write(MapX);
            packet.Write(MapY);
        }
    }

    public void ReadData(IPacket packet)
    {
        Session = packet.ReadString();
        Player = packet.ReadUShort();
        Connection = packet.ReadULong();
        VisitRevision = packet.ReadUInt();
        Sequence = packet.ReadUInt();
        IsEcho = packet.ReadBool();
        ClientStampMs = packet.ReadUInt();
        RttMs = packet.ReadShort();
        Health = packet.ReadByte();
        Capacity = packet.ReadByte();
        Temporary = packet.ReadByte();
        Dead = packet.ReadBool();
        HasPosition = packet.ReadBool();
        if (HasPosition)
        {
            X = packet.ReadFloat();
            Y = packet.ReadFloat();
        }
        else { X = Y = 0; }
        HasMap = packet.ReadBool();
        if (HasMap)
        {
            MapX = packet.ReadFloat();
            MapY = packet.ReadFloat();
        }
        else { MapX = MapY = 0; }
    }
}
#endif

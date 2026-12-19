#if WITH_SSMP
// Wire protocol for SilkConnect.Rescue SSMP addon ("SilkConnectRescue").
// Design reference: hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only)
// HollowConnect/Wire.cs; serialized cleanly onto SSMP 0.3.1 IPacket.

using SSMP.Networking.Packet;

namespace SilkConnect.Rescue;

internal enum RescueChannel : byte
{
    Presence = 0,
    Event = 1
}

internal enum RescueKind : byte
{
    Hello = 0,
    Welcome = 1,
    Presence = 2,
    Roster = 3,
    Down = 4,
    CocoonHit = 5,
    Revived = 6,
    RescueStatus = 7,
    RescueAnchorRequest = 8,
    RescueAnchor = 9,
    RescueUnavailable = 10,
    GiveUpRequest = 11,
    SpectateRequest = 12,
    Spectating = 13,
    GiveUpDenied = 14,
    Returning = 15,
    BenchReady = 16,
    Returned = 17,
    Wipe = 18,
    Ready = 19,
    Release = 20,
    BenchRest = 21,
    BossDefeated = 22,
    BossVictory = 23,
    BossRecoveryRequest = 24,
    BossRevived = 25,
    BossSettlementReady = 26,
    Left = 27,
    BenchRevived = 28,
    CocoonStruck = 29
}

internal sealed class RescuePacket : IPacketData
{
    internal const string AddonId = "SilkConnectRescue";
    internal const string Protocol = "3";

    internal RescueKind Kind;
    internal string Session = "";
    internal uint Round;
    internal ushort Id;
    internal ushort Target;
    internal uint Serial;
    internal uint Aux;
    internal uint Visit;
    internal int Value;
    internal bool Flag;
    internal string Scene = "";
    internal string Key = "";
    internal string Name = "";
    internal float X;
    internal float Y;
    // Sender-only flag (not serialized on the wire) so pre-Down / pre-CocoonHit
    // Presence packets sent on RescueChannel.Event stay genuinely reliable in SSMP.
    internal bool ForceReliable;

    public bool IsReliable => ForceReliable || Kind is not (RescueKind.Presence or RescueKind.Roster);
    public bool DropReliableDataIfNewerExists => false;

    public void WriteData(IPacket packet)
    {
        packet.Write((byte)Kind);
        packet.Write(Session ?? "");
        packet.Write(Round);
        packet.Write(Id);
        packet.Write(Target);
        packet.Write(Serial);
        packet.Write(Aux);
        packet.Write(Visit);
        packet.Write(Value);
        packet.Write(Flag);
        packet.Write(Scene ?? "");
        packet.Write(Key ?? "");
        packet.Write(Name ?? "");
        packet.Write(X);
        packet.Write(Y);
    }

    public void ReadData(IPacket packet)
    {
        Kind = (RescueKind)packet.ReadByte();
        Session = packet.ReadString();
        Round = packet.ReadUInt();
        Id = packet.ReadUShort();
        Target = packet.ReadUShort();
        Serial = packet.ReadUInt();
        Aux = packet.ReadUInt();
        Visit = packet.ReadUInt();
        Value = packet.ReadInt();
        Flag = packet.ReadBool();
        Scene = packet.ReadString();
        Key = packet.ReadString();
        Name = packet.ReadString();
        X = packet.ReadFloat();
        Y = packet.ReadFloat();
    }
}
#endif

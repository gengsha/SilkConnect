#if WITH_SSMP
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;

namespace SilkConnect.Progress;

internal sealed class ProgressPacket : IPacketData
{
    internal string Session = "";
    internal uint RoomRevision;
    internal ProgressId Id;

    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public void WriteData(IPacket packet)
    {
        packet.Write(Session);
        packet.Write(RoomRevision);
        packet.Write((ushort)Id);
    }

    public void ReadData(IPacket packet)
    {
        string session = packet.ReadString();
        Session = session.Length == 32 ? session : "";
        RoomRevision = packet.ReadUInt();
        Id = (ProgressId)packet.ReadUShort();
    }
}
#endif

#if WITH_SSMP
using System;
using SSMP.Networking.Packet;

namespace SilkConnect.Combat;

internal sealed class RankingPacket : IPacketData
{
    internal string Session = "";
    internal int Visit;
    internal ulong Epoch;
    internal uint Revision;
    internal ushort EncounterId;
    internal ulong Attempt;
    internal bool Enabled;
    internal string Title = "";
    internal bool Finished;
    internal bool Completed;
    internal DamageRow[] Rows = Array.Empty<DamageRow>();

    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public void WriteData(IPacket packet)
    {
        if (TestRuntime.IsRoomTest && packet is not LengthCountingPacket)
        {
            var counter = new LengthCountingPacket();
            WriteData(counter);
            CombatTiming.Packet("Ranking", counter.Length, 0, 0);
        }
        packet.Write(Session);
        packet.Write(Visit);
        packet.Write(Epoch);
        packet.Write(Revision);
        packet.Write(EncounterId);
        packet.Write(Attempt);
        packet.Write(Enabled);
        packet.Write(Title);
        packet.Write(Finished);
        packet.Write(Completed);
        packet.Write((byte)Math.Min(Rows.Length, byte.MaxValue));
        for (int i = 0; i < Math.Min(Rows.Length, byte.MaxValue); i++)
        {
            var row = Rows[i];
            packet.Write(row.Connection);
            packet.Write(row.Name);
            packet.Write(row.Damage);
        }
    }

    public void ReadData(IPacket packet)
    {
        Session = packet.ReadString();
        Visit = packet.ReadInt();
        Epoch = packet.ReadULong();
        Revision = packet.ReadUInt();
        EncounterId = packet.ReadUShort();
        Attempt = packet.ReadULong();
        Enabled = packet.ReadBool();
        Title = packet.ReadString();
        Finished = packet.ReadBool();
        Completed = packet.ReadBool();
        Rows = new DamageRow[packet.ReadByte()];
        for (int i = 0; i < Rows.Length; i++)
            Rows[i] = new DamageRow(packet.ReadULong(), packet.ReadString(), packet.ReadInt());
    }
}
#endif

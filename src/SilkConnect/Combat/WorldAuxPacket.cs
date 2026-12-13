#if WITH_SSMP
using System;
using System.IO;
using SSMP.Networking.Packet;

namespace SilkConnect.Combat;

internal enum WorldAuxKind : byte { Spawn, Frame, Retire, Claim, Grant, Receipt, Outcome, SceneCue, JournalAward, StageState }
internal sealed class WorldAuxPacket : IPacketData
{
    internal WorldAuxKind Kind;
    internal string Session = "", Id = "", Prefab = "", Item = "", SourcePath = "", Scene = "", Persistence = "";
    internal int Visit;
    internal ulong Epoch, Attempt, Source;
    internal ushort Scope;
    internal byte Outcome;
    internal uint SourceLife = 1, Sequence;
    internal bool PersistentDrop, SemiPersistent;
    internal float X, Y, Z, Angle, ScaleX = 1, ScaleY = 1;
    private byte[] visual = Array.Empty<byte>();
    internal string Visual { get => PresentationCodec.Expand(visual); set => visual = PresentationCodec.Compress(value); }
    internal bool HasVisual => visual.Length != 0;
    internal bool SameVisual(WorldAuxPacket other) => visual.AsSpan().SequenceEqual(other.visual);
    internal int VisualBytes => visual.Length;
    internal void ClearVisual() => visual = Array.Empty<byte>();
    internal bool IsDrop => Item.Length != 0 || Persistence.Length != 0;
    internal WorldAuxPacket Copy() => (WorldAuxPacket)MemberwiseClone();
    internal bool Valid => Enum.IsDefined(typeof(WorldAuxKind), Kind) && Guid.TryParseExact(Id, "N", out _) &&
        Session.Length == 32 && Visit > 0 && Epoch != 0 && (Scope == 0 || Attempt != 0) && Sequence != 0 &&
        (Kind is WorldAuxKind.SceneCue or WorldAuxKind.JournalAward or WorldAuxKind.StageState || (Source != 0 && SourceLife != 0)) &&
        !string.IsNullOrEmpty(Prefab) && Prefab.Length <= 256 && Item.Length <= 128 &&
        SourcePath.Length <= 1024 && Scene.Length is > 0 and <= 128 && Persistence.Length <= 256 && visual.Length <= 16000 &&
        (Kind is WorldAuxKind.Outcome or WorldAuxKind.SceneCue or WorldAuxKind.JournalAward or WorldAuxKind.StageState ? Outcome != 0 : Outcome == 0) &&
        Finite(X) && Finite(Y) && Finite(Z) && Finite(Angle) && Finite(ScaleX) && Finite(ScaleY) &&
        Math.Abs(X) < 100000 && Math.Abs(Y) < 100000 && Math.Abs(Z) < 100000 && Math.Abs(ScaleX) <= 100 && Math.Abs(ScaleY) <= 100;
    private static bool Finite(float n) => !float.IsNaN(n) && !float.IsInfinity(n);
    public bool IsReliable => Kind != WorldAuxKind.Frame;
    public bool DropReliableDataIfNewerExists => false;
    public void WriteData(IPacket p)
    {
        p.Write((byte)Kind); p.Write(Outcome); p.Write(Session); p.Write(Visit); p.Write(Epoch); p.Write(Scope); p.Write(Attempt);
        p.Write(Id); p.Write(Source); p.Write(SourceLife); p.Write(Sequence); p.Write(Scene); p.Write(SourcePath);
        p.Write(Prefab); p.Write(Item); p.Write(PersistentDrop); p.Write(SemiPersistent); p.Write(Persistence);
        p.Write(X); p.Write(Y); p.Write(Z); p.Write(Angle); p.Write(ScaleX); p.Write(ScaleY);
        p.Write(visual.Length); p.Write(visual);
    }
    public void ReadData(IPacket p)
    {
        byte rawKind = p.ReadByte(); Kind = (WorldAuxKind)rawKind; Outcome = p.ReadByte(); Session = ReadBounded(p, 32); Visit = p.ReadInt(); Epoch = p.ReadULong();
        Scope = p.ReadUShort(); Attempt = p.ReadULong(); Id = ReadBounded(p, 32); Source = p.ReadULong(); SourceLife = p.ReadUInt();
        Sequence = p.ReadUInt(); Scene = ReadBounded(p, 128); SourcePath = ReadBounded(p, 1024); Prefab = ReadBounded(p, 256); Item = ReadBounded(p, 128);
        PersistentDrop = p.ReadBool(); SemiPersistent = p.ReadBool(); Persistence = ReadBounded(p, 256);
        X = p.ReadFloat(); Y = p.ReadFloat(); Z = p.ReadFloat(); Angle = p.ReadFloat(); ScaleX = p.ReadFloat(); ScaleY = p.ReadFloat();
        int length = p.ReadInt(); if (length is < 0 or > 16000) throw new InvalidDataException("World visual exceeds its budget.");
        visual = p.ReadBytes(length); if (visual.Length != length) throw new InvalidDataException("Incomplete world visual.");
        if (rawKind > (byte)WorldAuxKind.StageState) Kind = (WorldAuxKind)byte.MaxValue;
    }
    private static string ReadBounded(IPacket packet, int maximum)
    {
        string value = packet.ReadString();
        if (value == null || value.Length > maximum) throw new InvalidDataException("World auxiliary string exceeds its field budget.");
        return value;
    }
}
#endif

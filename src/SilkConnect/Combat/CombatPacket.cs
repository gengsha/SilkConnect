#if WITH_SSMP
using SSMP.Networking.Packet;

namespace SilkConnect.Combat;

internal enum CombatKind : byte { Baseline, Ready, Publish, Snapshot, HitRequest, Hit, Pose, ProjectileLaunch, ProjectileRetire,
    EncounterBaseline, EncounterEnter, EncounterReady, EncounterPublish, EncounterSnapshot, EncounterHitRequest, EncounterHit, EncounterWithdraw, EncounterPose, HitResult, EncounterHitResult, WorldBaseline, WorldReady, WorldPublish, WorldSnapshot, WorldPose, WorldHitRequest, WorldHit, WorldHitResult, EncounterPoseBaseline, WorldCheckpoint, EncounterCheckpoint, PlayerPresentation, ProjectilePose, WorldVisual, WorldAudio, Impact, WorldImpact, EncounterImpact, DeathEffect, WorldDeathEffect, EncounterDeathEffect, BossPresentation }

internal sealed class CombatPacket : IPacketData
{
    internal CombatKind Kind;
    internal string Session = "";
    internal int Visit;
    internal ulong Epoch;
    internal bool Authority;
    internal ulong Entity;
    internal uint Revision;
    internal long PoseQueuedAt; // Local diagnostics only.
    internal ulong PresentationPublisher;
    internal int Hp;
    internal EnemyLife Life;
    internal ushort Attacker;
    internal ulong AttackerConnection;
    internal int AttackerVisit;
    internal uint AttackSequence;
    internal int Damage;
    internal string HitData = "";
    internal float Direction;
    internal string ObjectPath = "", Prefab = "";
    private string? presentation = "";
    private byte[] encodedPresentation = System.Array.Empty<byte>();
    internal string Presentation
    {
        get => presentation ??= PresentationCodec.Expand(encodedPresentation);
        set
        {
            if (presentation == value) return;
            encodedPresentation = PresentationCodec.Compress(value);
            presentation = value;
        }
    }
    internal bool RequiresChunk
    {
        get
        {
            var counter = new LengthCountingPacket();
            WriteData(counter);
            return counter.Length > ushort.MaxValue;
        }
    }
    internal bool Spawned;
    internal bool IsWorld => Kind >= CombatKind.WorldBaseline && Kind <= CombatKind.WorldHitResult || Kind is CombatKind.WorldCheckpoint or CombatKind.WorldVisual or CombatKind.WorldAudio or CombatKind.WorldImpact or CombatKind.WorldDeathEffect;
    internal WorldEntityState WorldState => new(Entity, Lifecycle, Revision, ObjectPath, Prefab, Spawned, Hp, Life);
    internal uint Lifecycle = 1;
    internal int AttackType, SpecialType;
    internal byte SilkGeneration;
    internal bool FirstHit, SilkAllowed, NailSource, NailAllowed, ReaperAllowed;
    internal HitReceiptKey Receipt => new(EncounterId, Epoch, Attempt, Entity, Lifecycle, AttackerConnection, AttackerVisit, AttackSequence);
    internal void CopyAttack(CombatPacket other)
    {
        HitData = other.HitData;
        Lifecycle = other.Lifecycle; AttackType = other.AttackType; SpecialType = other.SpecialType;
        SilkGeneration = other.SilkGeneration; FirstHit = other.FirstHit; NailSource = other.NailSource;
    }

    internal float X;
    internal float Y;
    internal float VelocityX;
    internal float VelocityY;
    internal float Facing;

    private byte[] encodedNativeState = System.Array.Empty<byte>();
    private string? nativeState = "";
    internal string NativeState { get => nativeState ??= PresentationCodec.Expand(encodedNativeState); set { if (nativeState == value) return; nativeState = value; encodedNativeState = PresentationCodec.Compress(value); } }

    // Server relays compressed immutable payloads without decoding/recompressing.
    internal bool HasPresentation => encodedPresentation.Length != 0;
    internal bool HasNativeState => encodedNativeState.Length != 0;
    internal bool RecoveryOnly;
    internal bool TryExpandNative(out string state, out string error)
    {
        try { state = NativeState; error = ""; return true; }
        catch (System.Exception failure) when (failure is System.IO.InvalidDataException or System.IO.IOException or System.Text.DecoderFallbackException)
        { state = ""; error = "Invalid compressed native checkpoint: " + failure.Message; return false; }
    }
    internal void ClearNative() { nativeState = ""; encodedNativeState = System.Array.Empty<byte>(); }
    internal bool ValidPayloads => encodedPresentation.Length <= PresentationCodec.MaximumCompressedBytes && encodedNativeState.Length <= PresentationCodec.MaximumCompressedBytes;
    internal int PresentationBytes => encodedPresentation.Length;
    internal int NativeBytes => encodedNativeState.Length;
    internal void CopyPresentationFrom(CombatPacket source) { presentation = source.presentation; encodedPresentation = source.encodedPresentation; }
    internal void CopyNativeFrom(CombatPacket source) { nativeState = source.nativeState; encodedNativeState = source.encodedNativeState; }

    internal ushort EncounterId;
    internal ulong Attempt;
    internal bool InvalidEncounter;
    internal bool Entered;
    internal EncounterSnapshot? Encounter;
    internal bool IsEncounter => Kind is >= CombatKind.EncounterBaseline and <= CombatKind.EncounterPose || Kind is CombatKind.EncounterHitResult or CombatKind.EncounterPoseBaseline or CombatKind.EncounterCheckpoint or CombatKind.EncounterImpact or CombatKind.EncounterDeathEffect or CombatKind.BossPresentation;
    private bool CarriesEncounter => Kind is CombatKind.EncounterBaseline or CombatKind.EncounterPublish or CombatKind.EncounterSnapshot;
    internal bool IsPose => Kind is CombatKind.Pose or CombatKind.EncounterPose or CombatKind.WorldPose or CombatKind.PlayerPresentation or CombatKind.ProjectilePose;

    internal bool IsProjectile => Kind is CombatKind.ProjectileLaunch or CombatKind.ProjectileRetire or CombatKind.ProjectilePose;
    internal bool IsImpact => Kind is CombatKind.Impact or CombatKind.WorldImpact or CombatKind.EncounterImpact;
    internal bool IsDeathEffect => Kind is CombatKind.DeathEffect or CombatKind.WorldDeathEffect or CombatKind.EncounterDeathEffect;
    internal CombatPacket Copy() => (CombatPacket)MemberwiseClone();
    private bool CarriesPose => IsImpact || IsDeathEffect || Kind == CombatKind.BossPresentation || IsPose || Kind is CombatKind.EncounterPoseBaseline or CombatKind.WorldCheckpoint or CombatKind.EncounterCheckpoint || Kind == CombatKind.ProjectileLaunch || Kind is CombatKind.WorldPublish or CombatKind.WorldSnapshot or CombatKind.WorldVisual or CombatKind.WorldAudio;

    public bool IsReliable => !IsPose;
    public bool DropReliableDataIfNewerExists => false;

    public void WriteData(IPacket packet)
    {
        if (TestRuntime.IsRoomTest && packet is not LengthCountingPacket)
        { var counter = new LengthCountingPacket(); WriteData(counter); CombatTiming.Packet(Kind.ToString(), counter.Length, NativeBytes, PresentationBytes); }
        packet.Write((byte)Kind);
        packet.Write(Session);
        packet.Write(Visit);
        if (WriteCompact(packet)) return;
        if (IsImpact || IsDeathEffect || Kind == CombatKind.BossPresentation) packet.Write(PresentationPublisher);
        packet.Write(Epoch);
        packet.Write(Authority);
        packet.Write(Entity);
        packet.Write(Revision);
        packet.Write(Hp);
        packet.Write((byte)Life);
        packet.Write(Attacker);
        packet.Write(AttackerConnection);
        packet.Write(AttackerVisit);
        packet.Write(AttackSequence);
        packet.Write(Damage);
        packet.Write(Direction);
        packet.Write(HitData);
        packet.Write(encodedPresentation.Length); packet.Write(encodedPresentation);
        packet.Write(encodedNativeState.Length); packet.Write(encodedNativeState);
        packet.Write(Lifecycle); packet.Write(AttackType); packet.Write(SpecialType);
        packet.Write(SilkGeneration); packet.Write(FirstHit); packet.Write(SilkAllowed);
        packet.Write(NailSource); packet.Write(NailAllowed); packet.Write(ReaperAllowed);
        if (IsWorld) { packet.Write(ObjectPath); packet.Write(Prefab); packet.Write(Spawned); packet.Write(EncounterId); packet.Write(Attempt); }
        if (Kind == CombatKind.WorldCheckpoint) packet.Write(RecoveryOnly);
        if (IsEncounter)
        {
            packet.Write(EncounterId);
            packet.Write(Attempt);
            if (Kind == CombatKind.EncounterBaseline) packet.Write(Entered);
            if (CarriesEncounter)
            {
                packet.Write((byte)(Encounter?.Phase ?? EncounterPhase.Idle));
                if (Encounter is { } state)
                {
                    packet.Write(state.Revision);
                    packet.Write(state.ActiveWave);
                    packet.Write(state.QueuedWave);
                    packet.Write(checked((byte)state.Hp.Length));
                    foreach (int hp in state.Hp) packet.Write((int)hp);
                }
            }
        }
        if (!CarriesPose) return;
        packet.Write(X);
        packet.Write(Y);
        packet.Write(VelocityX);
        packet.Write(VelocityY);
        packet.Write(Facing);
    }

    // P45: high-rate streams carry only their validated identity and payload.
    // Paths, HP, hit metadata and native checkpoints stay on reliable messages.
    private bool WriteCompact(IPacket packet)
    {
        if (Kind == CombatKind.WorldPose)
        {
            packet.Write(Epoch); packet.Write(EncounterId); packet.Write(Attempt);
            packet.Write(Entity); packet.Write(Lifecycle); packet.Write(Revision);
            packet.Write(encodedPresentation.Length); packet.Write(encodedPresentation);
            packet.Write(X); packet.Write(Y); packet.Write(VelocityX); packet.Write(VelocityY); packet.Write(Facing);
            return true;
        }
        if (Kind == CombatKind.PlayerPresentation)
        {
            packet.Write(Attacker); packet.Write(AttackerConnection); packet.Write(AttackerVisit); packet.Write(Revision);
            packet.Write(encodedPresentation.Length); packet.Write(encodedPresentation);
            return true;
        }
        return false;
    }
    private bool ReadCompact(IPacket packet)
    {
        if (Kind != CombatKind.WorldPose && Kind != CombatKind.PlayerPresentation) return false;
        ClearNative(); RecoveryOnly = false;
        ObjectPath = Prefab = HitData = "";
        Hp = Damage = AttackType = SpecialType = 0; Direction = 0; Life = default; Authority = Spawned = false;
        InvalidEncounter = Entered = false; Encounter = null;
        AttackSequence = 0; SilkGeneration = 0; FirstHit = SilkAllowed = NailSource = NailAllowed = ReaperAllowed = false;
        if (Kind == CombatKind.WorldPose)
        {
            Attacker = 0; AttackerConnection = 0; AttackerVisit = 0;
            Epoch = packet.ReadULong(); EncounterId = packet.ReadUShort(); Attempt = packet.ReadULong();
            Entity = packet.ReadULong(); Lifecycle = packet.ReadUInt(); Revision = packet.ReadUInt();
            encodedPresentation = ReadPayload(packet); presentation = null;
            X = packet.ReadFloat(); Y = packet.ReadFloat(); VelocityX = packet.ReadFloat(); VelocityY = packet.ReadFloat(); Facing = packet.ReadFloat();
        }
        else
        {
            Epoch = Entity = Attempt = 0; EncounterId = 0; Lifecycle = 1;
            Attacker = packet.ReadUShort(); AttackerConnection = packet.ReadULong(); AttackerVisit = packet.ReadInt(); Revision = packet.ReadUInt();
            encodedPresentation = ReadPayload(packet); presentation = null;
            X = Y = VelocityX = VelocityY = Facing = 0;
        }
        return true;
    }

    private static byte[] ReadPayload(IPacket packet)
    {
        int size = packet.ReadInt();
        if (size < 0 || size > PresentationCodec.MaximumCompressedBytes) throw new System.IO.InvalidDataException("Combat payload exceeds its compressed budget.");
        return size == 0 ? System.Array.Empty<byte>() : packet.ReadBytes(size);
    }
    public void ReadData(IPacket packet)
    {
        Kind = (CombatKind)packet.ReadByte();
        Session = packet.ReadString();
        Visit = packet.ReadInt();
        if (ReadCompact(packet)) return;
        if (IsImpact || IsDeathEffect || Kind == CombatKind.BossPresentation) PresentationPublisher = packet.ReadULong();
        Epoch = packet.ReadULong();
        Authority = packet.ReadBool();
        Entity = packet.ReadULong();
        Revision = packet.ReadUInt();
        Hp = packet.ReadInt();
        Life = (EnemyLife)packet.ReadByte();
        Attacker = packet.ReadUShort();
        AttackerConnection = packet.ReadULong();
        AttackerVisit = packet.ReadInt();
        AttackSequence = packet.ReadUInt();
        Damage = packet.ReadInt();
        Direction = packet.ReadFloat();
        HitData = packet.ReadString();
        encodedPresentation = ReadPayload(packet);
        presentation = null;
        encodedNativeState = ReadPayload(packet);
        nativeState = null;
        Lifecycle = packet.ReadUInt(); AttackType = packet.ReadInt(); SpecialType = packet.ReadInt();
        SilkGeneration = packet.ReadByte(); FirstHit = packet.ReadBool(); SilkAllowed = packet.ReadBool();
        NailSource = packet.ReadBool(); NailAllowed = packet.ReadBool(); ReaperAllowed = packet.ReadBool();
        if (IsWorld) { ObjectPath = packet.ReadString(); Prefab = packet.ReadString(); Spawned = packet.ReadBool(); EncounterId = packet.ReadUShort(); Attempt = packet.ReadULong(); }
        RecoveryOnly = Kind == CombatKind.WorldCheckpoint && packet.ReadBool();
        if (IsEncounter)
        {
            EncounterId = packet.ReadUShort();
            Attempt = packet.ReadULong();
            if (Kind == CombatKind.EncounterBaseline) Entered = packet.ReadBool();
            if (CarriesEncounter)
            {
                var phase = (EncounterPhase)packet.ReadByte();
                if (phase != EncounterPhase.Idle)
                {
                    uint revision = packet.ReadUInt();
                    byte activeWave = packet.ReadByte(), queuedWave = packet.ReadByte();
                    int count = packet.ReadByte();
                    InvalidEncounter = count is < 1 or > EncounterDefinition.MaxEnemies;
                    var hp = InvalidEncounter ? System.Array.Empty<int>() : new int[count];
                    for (int i = 0; i < count; i++)
                    {
                        int value = packet.ReadInt();
                        if (!InvalidEncounter) hp[i] = value >= -1 ? value : int.MinValue;
                    }
                    Encounter = new EncounterSnapshot(Attempt, revision, phase, activeWave, queuedWave, hp);
                }
            }
        }
        if (!CarriesPose) return;
        X = packet.ReadFloat();
        Y = packet.ReadFloat();
        VelocityX = packet.ReadFloat();
        VelocityY = packet.ReadFloat();
        Facing = packet.ReadFloat();
    }
}
#endif

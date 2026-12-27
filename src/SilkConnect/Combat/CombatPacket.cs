#if WITH_SSMP
using System;
using System.Globalization;
using System.IO;
using SSMP.Networking.Packet;
using SilkConnect.Room;

namespace SilkConnect.Combat;

internal enum CombatKind : byte { Baseline, Ready, Publish, Snapshot, HitRequest, Hit, Pose, ProjectileLaunch, ProjectileRetire,
    EncounterBaseline, EncounterEnter, EncounterReady, EncounterPublish, EncounterSnapshot, EncounterHitRequest, EncounterHit, EncounterWithdraw, EncounterPose, HitResult, EncounterHitResult, WorldBaseline, WorldReady, WorldPublish, WorldSnapshot, WorldPose, WorldHitRequest, WorldHit, WorldHitResult, EncounterPoseBaseline, WorldCheckpoint, EncounterCheckpoint, PlayerPresentation, ProjectilePose, WorldVisual, WorldAudio, Impact, WorldImpact, EncounterImpact, DeathEffect, WorldDeathEffect, EncounterDeathEffect, BossPresentation, WorldPoseBatch, WorldCurrencyDrop, PlayerClash }

// Protocol 65 carries the route once. No per-entity strings, payloads or packet objects.
internal readonly struct WorldPoseSample
{
    internal readonly ulong Entity;
    internal readonly uint Lifecycle, Revision;
    internal readonly float X, Y, VelocityX, VelocityY, Facing;
    internal readonly (ushort Angle, byte Alpha)? ProjectileVisual;

    internal WorldPoseSample(ulong entity, uint lifecycle, uint revision,
        (float X, float Y, float Vx, float Vy, float Facing) pose, (ushort Angle, byte Alpha)? visual)
    {
        Entity = entity; Lifecycle = lifecycle; Revision = revision;
        X = pose.X; Y = pose.Y; VelocityX = pose.Vx; VelocityY = pose.Vy; Facing = pose.Facing;
        ProjectileVisual = visual;
    }
}

// One builder per route and flush. SSMP can still hold earlier packets when we start
// the next group, so transfer each array once and never refill or pool it.
internal struct WorldPoseBatchBuilder
{
    private readonly int visit;
    private readonly ulong epoch, attempt;
    private readonly ushort scope;
    private WorldPoseSample[]? buffer;
    private int remaining, count;

    internal WorldPoseBatchBuilder(int candidates, int visit, ulong epoch, ushort scope, ulong attempt)
    {
        remaining = candidates; count = 0; buffer = null;
        this.visit = visit; this.epoch = epoch; this.scope = scope; this.attempt = attempt;
    }

    internal CombatPacket? Add(in WorldPoseSample pose)
    {
        buffer ??= new WorldPoseSample[Math.Min(remaining, CombatPacket.MaxWorldPoses)];
        buffer[count++] = pose;
        remaining--;
        return count == buffer.Length ? Flush() : null;
    }

    internal CombatPacket? Flush()
    {
        if (buffer == null) return null;
        var packet = new CombatPacket { Kind = CombatKind.WorldPoseBatch, Visit = visit, Epoch = epoch,
            EncounterId = scope, Attempt = attempt, WorldPoses = new ReadOnlyMemory<WorldPoseSample>(buffer, 0, count) };
        buffer = null; count = 0;
        return packet;
    }
}

internal sealed class CombatPacket : IPacketData
{
    internal const int MaxWorldPoses = 24;
    internal const int WorldPoseBatchesPerSecond = 30;
    internal ReadOnlyMemory<WorldPoseSample> WorldPoses;
    // Angle in tenths of a degree, alpha in 1/255 units.
    internal (ushort Angle, byte Alpha)? ProjectileVisual;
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
    internal bool SmallClash;
    internal bool ValidClash => Kind == CombatKind.PlayerClash && Revision != 0 &&
        Math.Abs(X) <= 100000f && Math.Abs(Y) <= 100000f;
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
            if (Kind == CombatKind.WorldPoseBatch || (Kind is CombatKind.WorldPose or CombatKind.PlayerPresentation) && !HasPresentation) return false;
            var counter = new LengthCountingPacket();
            WriteData(counter);
            return counter.Length > ushort.MaxValue;
        }
    }
    internal bool Spawned;
    internal bool IsWorld => Kind >= CombatKind.WorldBaseline && Kind <= CombatKind.WorldHitResult || Kind is CombatKind.WorldCheckpoint or CombatKind.WorldVisual or CombatKind.WorldAudio or CombatKind.WorldImpact or CombatKind.WorldDeathEffect or CombatKind.WorldPoseBatch or CombatKind.WorldCurrencyDrop;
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

    // Base currency rolls from one native enemy death. These fields are only
    // populated by WorldCurrencyDrop packets and are intentionally separate
    // from the actor pose fields.
    internal float DropX, DropY, DropZ;
    internal float DropSpeedMin, DropSpeedMax, DropAngleMin, DropAngleMax;
    internal int SmallGeoCount, MediumGeoCount, LargeGeoCount, LargeSmoothGeoCount, ShellShardCount;
    internal bool DropGeoFlash, DropShardFlash;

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
    internal bool IsPose => Kind is CombatKind.Pose or CombatKind.EncounterPose or CombatKind.WorldPose or CombatKind.PlayerPresentation or CombatKind.ProjectilePose or CombatKind.WorldPoseBatch;

    internal bool IsProjectile => Kind is CombatKind.ProjectileLaunch or CombatKind.ProjectileRetire or CombatKind.ProjectilePose;
    internal bool IsImpact => Kind is CombatKind.Impact or CombatKind.WorldImpact or CombatKind.EncounterImpact;
    // Death events have no nail receipt. Reuse its bit to distinguish a native
    // body from particles alone, without changing the existing wire layout.
    internal bool HasDeathCorpse { get => IsDeathEffect && NailSource; set => NailSource = value; }
    internal bool IsDeathEffect => Kind is CombatKind.DeathEffect or CombatKind.WorldDeathEffect or CombatKind.EncounterDeathEffect;
    internal CombatPacket Copy() => (CombatPacket)MemberwiseClone();
    private bool CarriesPose => IsImpact || IsDeathEffect || Kind == CombatKind.BossPresentation || IsPose || Kind is CombatKind.EncounterPoseBaseline or CombatKind.WorldCheckpoint or CombatKind.EncounterCheckpoint || Kind == CombatKind.ProjectileLaunch || Kind is CombatKind.WorldPublish or CombatKind.WorldSnapshot or CombatKind.WorldVisual or CombatKind.WorldAudio;

    public bool IsReliable => !IsPose;
    public bool DropReliableDataIfNewerExists => false;

    public void WriteData(IPacket packet)
    {
        using var roomTrace = packet is LengthCountingPacket ? default : RoomEventTrace.Measure("packet.encode", this);
        if (TestRuntime.IsRoomTest && packet is not LengthCountingPacket)
        { var counter = new LengthCountingPacket(); WriteData(counter); CombatTiming.Packet(Kind.ToString(), counter.Length, NativeBytes, PresentationBytes); }
        packet.Write((byte)Kind);
        if (Kind == CombatKind.WorldPose) { WriteWorldPose(packet); return; }
        if (Kind == CombatKind.WorldPoseBatch) { WriteWorldPoseBatch(packet); return; }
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
        if (Kind == CombatKind.WorldCurrencyDrop)
        {
            packet.Write(DropX); packet.Write(DropY); packet.Write(DropZ);
            packet.Write(DropSpeedMin); packet.Write(DropSpeedMax); packet.Write(DropAngleMin); packet.Write(DropAngleMax);
            packet.Write(SmallGeoCount); packet.Write(MediumGeoCount); packet.Write(LargeGeoCount);
            packet.Write(LargeSmoothGeoCount); packet.Write(ShellShardCount);
            packet.Write(DropGeoFlash); packet.Write(DropShardFlash);
        }
        if (Kind == CombatKind.WorldCheckpoint) packet.Write(RecoveryOnly);
        if (Kind == CombatKind.WorldSnapshot)
        {
            packet.Write(ProjectileVisual.HasValue);
            if (ProjectileVisual.HasValue) WriteProjectileVisual(packet, ProjectileVisual.Value);
        }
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

    // World pose preserves the whole session token and all ownership guards.
    // Common scene actors omit the zero encounter fields and empty visual payload.
    private const byte ScopedPose = 1, NegativeFacing = 2, PosePresentation = 4;

    private void WriteSession(IPacket packet)
    {
        if (Session.Length != 32 ||
            !ulong.TryParse(Session.AsSpan(0, 16), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong low) ||
            !ulong.TryParse(Session.AsSpan(16, 16), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong high))
            throw new InvalidDataException("World pose session is not a 128-bit hexadecimal token.");
        packet.Write(low); packet.Write(high);
    }

    private void ReadSession(IPacket packet) => Session = string.Create(32,
        (First: packet.ReadULong(), Second: packet.ReadULong()), static (text, token) =>
        {
            WriteHex(text.Slice(0, 16), token.First);
            WriteHex(text.Slice(16, 16), token.Second);
        });

    private void WriteWorldPose(IPacket packet)
    {
        if (Facing != -1f && Facing != 1f) throw new InvalidDataException("World pose facing is not a sign.");
        bool scoped = EncounterId != 0 || Attempt != 0;
        WriteSession(packet); packet.Write(Visit);
        packet.Write((byte)((scoped ? ScopedPose : 0) | (Facing < 0 ? NegativeFacing : 0) | (HasPresentation ? PosePresentation : 0)));
        packet.Write(Epoch);
        if (scoped) { packet.Write(EncounterId); packet.Write(Attempt); }
        packet.Write(Entity); packet.Write(Lifecycle); packet.Write(Revision);
        packet.Write(X); packet.Write(Y); packet.Write(VelocityX); packet.Write(VelocityY);
        if (HasPresentation) { packet.Write(encodedPresentation.Length); packet.Write(encodedPresentation); }
    }

    private void ReadWorldPose(IPacket packet)
    {
        ReadSession(packet);
        Visit = packet.ReadInt();
        byte flags = packet.ReadByte();
        if ((flags & ~(ScopedPose | NegativeFacing | PosePresentation)) != 0)
            throw new InvalidDataException("World pose has unknown flags.");
        ResetCompactMetadata();
        Attacker = 0; AttackerConnection = 0; AttackerVisit = 0;
        Epoch = packet.ReadULong();
        bool scoped = (flags & ScopedPose) != 0;
        EncounterId = scoped ? packet.ReadUShort() : (ushort)0;
        Attempt = scoped ? packet.ReadULong() : 0;
        Entity = packet.ReadULong(); Lifecycle = packet.ReadUInt(); Revision = packet.ReadUInt();
        X = packet.ReadFloat(); Y = packet.ReadFloat(); VelocityX = packet.ReadFloat(); VelocityY = packet.ReadFloat();
        Facing = (flags & NegativeFacing) != 0 ? -1f : 1f;
        encodedPresentation = (flags & PosePresentation) != 0 ? ReadPayload(packet) : Array.Empty<byte>();
        presentation = null;
    }

    internal CombatPacket ExpandWorldPose(int index, CombatPacket? scratch = null)
    {
        ref readonly var pose = ref WorldPoses.Span[index];
        var packet = scratch ?? new CombatPacket();
        packet.Kind = CombatKind.WorldPose; packet.Session = Session; packet.Visit = Visit;
        packet.Epoch = Epoch; packet.EncounterId = EncounterId; packet.Attempt = Attempt;
        packet.Entity = pose.Entity; packet.Lifecycle = pose.Lifecycle; packet.Revision = pose.Revision;
        packet.X = pose.X; packet.Y = pose.Y; packet.VelocityX = pose.VelocityX; packet.VelocityY = pose.VelocityY;
        packet.Facing = pose.Facing; packet.ProjectileVisual = pose.ProjectileVisual;
        return packet;
    }

    private void WriteWorldPoseBatch(IPacket packet)
    {
        var poses = WorldPoses.Span;
        if (poses.Length is < 1 or > MaxWorldPoses)
            throw new InvalidDataException("Invalid world pose batch size.");
        WriteSession(packet);
        packet.Write(Visit); packet.Write(Epoch); packet.Write(EncounterId); packet.Write(Attempt);
        packet.Write((byte)poses.Length);
        foreach (ref readonly var pose in poses)
        {
            if (pose.Facing is not (-1f or 1f))
                throw new InvalidDataException("Invalid world pose batch entry.");
            const byte compactVisual = 1;
            packet.Write((byte)((pose.Facing < 0 ? NegativeFacing : 0) | (pose.ProjectileVisual.HasValue ? compactVisual : 0)));
            packet.Write(pose.Entity); packet.Write(pose.Lifecycle); packet.Write(pose.Revision);
            packet.Write(pose.X); packet.Write(pose.Y); packet.Write(pose.VelocityX); packet.Write(pose.VelocityY);
            if (pose.ProjectileVisual.HasValue) WriteProjectileVisual(packet, pose.ProjectileVisual.Value);
        }
    }

    private void ReadWorldPoseBatch(IPacket packet)
    {
        ResetCompactMetadata();
        encodedPresentation = Array.Empty<byte>(); presentation = null;
        Attacker = 0; AttackerConnection = 0; AttackerVisit = 0;
        ReadSession(packet);
        Visit = packet.ReadInt(); Epoch = packet.ReadULong(); EncounterId = packet.ReadUShort(); Attempt = packet.ReadULong();
        int count = packet.ReadByte();
        if (count is < 1 or > MaxWorldPoses) throw new InvalidDataException("Invalid world pose batch size.");
        var poses = new WorldPoseSample[count];
        for (int i = 0; i < count; i++)
        {
            const byte compactVisual = 1;
            byte flags = packet.ReadByte();
            if ((flags & ~(NegativeFacing | compactVisual)) != 0) throw new InvalidDataException("Invalid world pose batch flags.");
            poses[i] = new WorldPoseSample(packet.ReadULong(), packet.ReadUInt(), packet.ReadUInt(),
                (packet.ReadFloat(), packet.ReadFloat(), packet.ReadFloat(), packet.ReadFloat(), (flags & NegativeFacing) != 0 ? -1f : 1f),
                (flags & compactVisual) != 0 ? ReadProjectileVisual(packet) : null);
        }
        WorldPoses = poses;
    }

    private static void WriteProjectileVisual(IPacket packet, (ushort Angle, byte Alpha) visual)
    {
        packet.Write(visual.Angle); packet.Write(visual.Alpha);
    }

    private static (ushort Angle, byte Alpha) ReadProjectileVisual(IPacket packet)
    {
        ushort angle = packet.ReadUShort();
        if (angle >= 3600) throw new InvalidDataException("Invalid projectile angle.");
        return (angle, packet.ReadByte());
    }

    private static void WriteHex(Span<char> text, ulong bits)
    {
        const string hex = "0123456789abcdef";
        for (int i = text.Length - 1; i >= 0; --i, bits >>= 4) text[i] = hex[(int)(bits & 15)];
    }

    private bool WriteCompact(IPacket packet)
    {
        if (Kind is CombatKind.PlayerPresentation or CombatKind.PlayerClash)
        {
            packet.Write(Attacker); packet.Write(AttackerConnection); packet.Write(AttackerVisit); packet.Write(Revision);
            if (Kind == CombatKind.PlayerClash) { packet.Write(X); packet.Write(Y); packet.Write(SmallClash); }
            else { packet.Write(encodedPresentation.Length); packet.Write(encodedPresentation); }
            return true;
        }
        return false;
    }
    private void ResetCompactMetadata()
    {
        PoseQueuedAt = 0;
        PresentationPublisher = 0;
        ClearNative(); RecoveryOnly = false;
        ObjectPath = Prefab = HitData = "";
        Hp = Damage = AttackType = SpecialType = 0; Direction = 0; Life = default; Authority = Spawned = false;
        InvalidEncounter = Entered = false; Encounter = null;
        DropX = DropY = DropZ = DropSpeedMin = DropSpeedMax = DropAngleMin = DropAngleMax = 0f;
        SmallGeoCount = MediumGeoCount = LargeGeoCount = LargeSmoothGeoCount = ShellShardCount = 0;
        DropGeoFlash = DropShardFlash = false;
        AttackSequence = 0; SilkGeneration = 0; FirstHit = SilkAllowed = NailSource = NailAllowed = ReaperAllowed = false;
    }

    private bool ReadCompact(IPacket packet)
    {
        if (Kind is not (CombatKind.PlayerPresentation or CombatKind.PlayerClash)) return false;
        ResetCompactMetadata();
        Epoch = Entity = Attempt = 0; EncounterId = 0; Lifecycle = 1;
        Attacker = packet.ReadUShort(); AttackerConnection = packet.ReadULong(); AttackerVisit = packet.ReadInt(); Revision = packet.ReadUInt();
        X = Y = VelocityX = VelocityY = Facing = 0;
        SmallClash = false;
        if (Kind == CombatKind.PlayerClash)
        {
            encodedPresentation = Array.Empty<byte>(); presentation = "";
            X = packet.ReadFloat(); Y = packet.ReadFloat(); SmallClash = packet.ReadBool();
        }
        else { encodedPresentation = ReadPayload(packet); presentation = null; }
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
        using var roomTrace = RoomEventTrace.Measure("packet.decode", this);
        Kind = (CombatKind)packet.ReadByte();
        WorldPoses = default; ProjectileVisual = null;
        if (Kind == CombatKind.WorldPoseBatch) { ReadWorldPoseBatch(packet); return; }
        if (Kind == CombatKind.WorldPose) { ReadWorldPose(packet); return; }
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
        if (Kind == CombatKind.WorldCurrencyDrop)
        {
            DropX = packet.ReadFloat(); DropY = packet.ReadFloat(); DropZ = packet.ReadFloat();
            DropSpeedMin = packet.ReadFloat(); DropSpeedMax = packet.ReadFloat(); DropAngleMin = packet.ReadFloat(); DropAngleMax = packet.ReadFloat();
            SmallGeoCount = packet.ReadInt(); MediumGeoCount = packet.ReadInt(); LargeGeoCount = packet.ReadInt();
            LargeSmoothGeoCount = packet.ReadInt(); ShellShardCount = packet.ReadInt();
            DropGeoFlash = packet.ReadBool(); DropShardFlash = packet.ReadBool();
        }
        RecoveryOnly = Kind == CombatKind.WorldCheckpoint && packet.ReadBool();
        if (Kind == CombatKind.WorldSnapshot && packet.ReadBool()) ProjectileVisual = ReadProjectileVisual(packet);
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

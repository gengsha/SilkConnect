// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// HollowConnect.Core/Party.cs, RescueRules.cs, RescueAnchor.cs.
// Adapted for Hollow Knight: Silksong multiplayer rescue, personal return, boss-room failure,
// anchor relocation, unsafe-rescue fallback, and party-wipe barrier.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SilkConnect.Rescue;

/// <summary>
/// Pure server-side rescue party state machine. Invoked exclusively from the server's
/// single-threaded Unity update queue.
/// </summary>
public sealed class RescueParty
{
    public const double FreshnessSeconds = 2.0;
    public const float RescueEnvelopeRadius = 5.0f;
    // Native landing searches may backtrack the trail or fall up to 20 units.
    private const float AnchorRadius = 48f;
    public const int CocoonHitsToBreak = 2;

    public string Session { get; } = Guid.NewGuid().ToString("N");
    public uint Round { get; private set; }
    public bool Resetting { get; private set; }
    public bool RescueEnabled { get; set; } = true;
    public int RescueLimit { get; set; }
    public bool SpectateAfterExhaustion { get; set; }

    public readonly Dictionary<ushort, RescueMember> Members = new();
    private readonly Dictionary<string, int> departedRescues = new(StringComparer.Ordinal);

    public static bool IsDefeated(RescueLife life) => life is RescueLife.Down or RescueLife.Spectating;

    public bool CanBeRescued(RescueMember member) =>
        RescueEnabled && (RescueLimit <= 0 || member.RescuesUsed < RescueLimit);

    public void Join(ushort id, string name, string? identity = null)
    {
        if (Members.ContainsKey(id)) return;
        string safeName = name ?? "";
        Members[id] = new RescueMember
        {
            Id = id,
            Name = safeName,
            Identity = identity,
            Life = RescueLife.Loading,
            RescuesUsed = identity != null && departedRescues.TryGetValue(identity, out var used) ? used : 0
        };
    }

    public void Leave(ushort id)
    {
        if (Members.TryGetValue(id, out var member) && member.Identity is { } identity &&
            (departedRescues.Count < 4096 || departedRescues.ContainsKey(identity)))
            departedRescues[identity] = member.RescuesUsed;
        Members.Remove(id);
    }

    public bool Presence(
        ushort id,
        uint round,
        uint sequence,
        string scene,
        uint visit,
        float x,
        float y,
        bool ready,
        double now,
        bool inBossBattle = false)
    {
        if (round != Round || !Members.TryGetValue(id, out var m) || sequence <= m.Sequence ||
            string.IsNullOrEmpty(scene) || scene.Length > 128 || !Finite(x) || !Finite(y))
            return false;

        m.Sequence = sequence;
        m.Seen = now;

        // Down's reliable coordinates are the death anchor. A delayed heartbeat from
        // before death (or an earlier room) must never overwrite them.
        if (!IsDefeated(m.Life))
        {
            m.Scene = scene;
            m.Visit = visit;
            m.X = x;
            m.Y = y;
            m.InBossBattle = inBossBattle;
        }

        // A delayed Alive heartbeat cannot resurrect a downed or returning player.
        if (!Resetting && !IsDefeated(m.Life) && m.Life != RescueLife.Returning)
            m.Life = ready ? RescueLife.Alive : RescueLife.Loading;

        return true;
    }

    internal static bool MatchesDownPresence(RescueMember member, string scene, uint visit, float x, float y, double now) =>
        member.Sequence != 0 && visit != 0 && member.Visit == visit && member.Scene == scene &&
        now >= member.Seen && now - member.Seen <= FreshnessSeconds && InAnchorRange(member.X, member.Y, x, y);

    internal static bool InAnchorRange(float startX, float startY, float x, float y)
    {
        if (!Finite(x) || !Finite(y)) return false;
        float dx = x - startX, dy = y - startY;
        return dx * dx + dy * dy <= AnchorRadius * AnchorRadius;
    }

    public bool Down(
        ushort id,
        uint round,
        uint serial,
        string scene,
        uint visit,
        float x,
        float y,
        double now,
        bool inBossBattle = false)
    {
        if (Resetting || round != Round || !Members.TryGetValue(id, out var m) || serial <= m.DownSerial ||
            IsDefeated(m.Life) || m.Life == RescueLife.Returning ||
            string.IsNullOrEmpty(scene) || scene.Length > 128 || !Finite(x) || !Finite(y))
            return false;

        if (m.Scene != scene) m.InBossBattle = false;
        m.Scene = scene;
        m.Visit = visit;
        m.X = x;
        m.Y = y;
        m.Seen = now;
        m.InBossBattle = inBossBattle || m.InBossBattle;
        m.DownSerial = serial;
        m.InitialAnchorX = x;
        m.InitialAnchorY = y;
        m.CocoonHits = 0;
        m.RescueAnchorSerial = 0;
        m.LastRescueVersion = 0;
        bool hasSameSceneSurvivor = HasSameSceneLivingTeammate(id, scene);
        bool enterExhaustedSpectate = !CanBeRescued(m) && SpectateAfterExhaustion && (m.InBossBattle || hasSameSceneSurvivor);
        m.Life = enterExhaustedSpectate ? RescueLife.Spectating : RescueLife.Down;
        m.SpectatingDueToExhaustion = enterExhaustedSpectate;
        m.LifeVersion++;
        return true;
    }

    public bool HasSameSceneLivingTeammate(ushort id, string scene)
    {
        if (string.IsNullOrEmpty(scene)) return false;
        foreach (var p in Members.Values)
            if (p.Id != id && p.Scene == scene && p.Life is RescueLife.Alive or RescueLife.Loading)
                return true;
        return false;
    }

    public bool CanRescue(ushort rescuer, ushort target, uint round, uint targetSerial, double now)
    {
        if (Resetting || round != Round || rescuer == target ||
            !Members.TryGetValue(rescuer, out var a) || !Members.TryGetValue(target, out var b) ||
            a.Life != RescueLife.Alive || b.Life != RescueLife.Down ||
            !CanBeRescued(b) || b.DownSerial != targetSerial ||
            a.Scene != b.Scene || now - a.Seen > FreshnessSeconds || now - b.Seen > FreshnessSeconds)
            return false;

        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        // Client enforces physical needle hit on RescueCocoonView; server verifies envelope
        // accounting for Longclaw/crest reach and a recent moving heartbeat.
        return dx * dx + dy * dy <= RescueEnvelopeRadius * RescueEnvelopeRadius;
    }

    // Hit counts belong to the downed player so teammates can contribute to one cocoon.
    public int HitCocoon(ushort rescuer, ushort target, uint round, uint serial, uint visit, uint hitSequence, double now)
    {
        if (!CanRescue(rescuer, target, round, serial, now)) return 0;
        var attacker = Members[rescuer];
        if (visit != attacker.Visit || hitSequence <= attacker.LastCocoonHitSequence) return 0;
        attacker.LastCocoonHitSequence = hitSequence;
        var member = Members[target];
        if (++member.CocoonHits < CocoonHitsToBreak) return member.CocoonHits;
        member.RescuesUsed++;
        member.Life = RescueLife.Alive;
        member.LifeVersion++;
        member.LastRescueVersion = member.LifeVersion;
        return CocoonHitsToBreak;
    }

    public bool ReviveAfterBoss(ushort id, uint round, uint serial, string scene, ushort survivor, double now)
    {
        if (Resetting || round != Round || serial == 0 ||
            !Members.TryGetValue(id, out var member) || !IsDefeated(member.Life) ||
            member.DownSerial != serial || member.Scene != scene || survivor == id ||
            !Members.TryGetValue(survivor, out var living) ||
            living.Life is not (RescueLife.Alive or RescueLife.Loading) ||
            living.Scene != scene || now < living.Seen || now - living.Seen >= FreshnessSeconds ||
            !Finite(living.X) || !Finite(living.Y))
            return false;

        // Boss victory rescue is independent of the needle-rescue budget and places
        // the revived player beside the surviving participant.
        member.X = living.X;
        member.Y = living.Y;
        member.Seen = now;
        member.Life = RescueLife.Alive;
        member.SpectatingDueToExhaustion = false;
        member.LifeVersion++;
        member.LastRescueVersion = member.LifeVersion;
        return true;
    }

    private static void BeginReturn(RescueMember member)
    {
        member.ReturnScene = member.CheckpointScene;
        member.ReturnMarker = member.CheckpointMarker;
        member.ReturnRespawnType = member.CheckpointRespawnType;
        member.Life = RescueLife.Returning;
        member.SpectatingDueToExhaustion = false;
        member.LifeVersion++;
    }

    public bool ReturnWithoutRescue(ushort id)
    {
        if (Resetting || !Members.TryGetValue(id, out var m) || m.Life != RescueLife.Down || CanBeRescued(m) ||
            !ValidCheckpoint(m.CheckpointScene, m.CheckpointMarker, m.CheckpointRespawnType))
            return false;
        BeginReturn(m);
        return true;
    }

    public bool GiveUp(ushort id, uint round, uint serial)
    {
        if (Resetting || round != Round || !Members.TryGetValue(id, out var m) ||
            !IsDefeated(m.Life) || m.DownSerial != serial ||
            !ValidCheckpoint(m.CheckpointScene, m.CheckpointMarker, m.CheckpointRespawnType))
            return false;
        bool anyAlive = false;
        foreach (var p in Members.Values)
            if (!IsDefeated(p.Life)) { anyAlive = true; break; }
        if (!anyAlive) return false;
        BeginReturn(m);
        return true;
    }

    public bool StartSpectating(ushort id, uint round, uint serial, string scene)
    {
        if (!SpectateAfterExhaustion || Resetting || round != Round ||
            !Members.TryGetValue(id, out var m) || m.Life != RescueLife.Down ||
            m.DownSerial != serial || m.Scene != scene ||
            !HasSameSceneLivingTeammate(id, scene))
            return false;
        m.Life = RescueLife.Spectating;
        m.SpectatingDueToExhaustion = !CanBeRescued(m);
        m.LifeVersion++;
        return true;
    }

    public bool GiveUpOrSpectate(ushort id, uint round, uint serial, string scene)
    {
        if (Resetting || round != Round || !Members.TryGetValue(id, out var member) ||
            member.Life != RescueLife.Down || member.DownSerial != serial || member.Scene != scene)
            return false;
        return StartSpectating(id, round, serial, scene) || GiveUp(id, round, serial);
    }

    public bool FinishReturn(ushort id, uint round, uint serial, uint sequence, string scene, uint visit, float x, float y, double now)
    {
        if (Resetting || round != Round || !Members.TryGetValue(id, out var m) || m.Life != RescueLife.Returning ||
            m.DownSerial != serial || string.IsNullOrEmpty(scene) || scene.Length > 128 ||
            (m.ReturnScene.Length != 0 && scene != m.ReturnScene) || !Finite(x) || !Finite(y))
            return false;

        m.Life = RescueLife.Alive;
        m.LifeVersion++;
        m.Scene = scene;
        m.Visit = visit;
        m.X = x;
        m.Y = y;
        m.Seen = now;
        m.InBossBattle = false;
        m.Sequence = Math.Max(m.Sequence, sequence);
        return true;
    }

    /// <summary>
    /// Only defeated occupants of a failed boss room return to their personal benches;
    /// players outside the room or travelling keep their own native scene transitions.
    /// Zero-allocation fast path when no member is defeated inside a boss encounter.
    /// </summary>
    public RescueMember[] FailBossRooms(
        Func<ushort, string, bool>? occupiesScene = null,
        Func<string, bool>? hasExternalOccupant = null)
    {
        if (Resetting || Members.Count == 0) return Array.Empty<RescueMember>();

        bool anyDefeatedInBoss = false;
        foreach (var m in Members.Values)
        {
            if (IsDefeated(m.Life) && m.InBossBattle)
            {
                anyDefeatedInBoss = true;
                break;
            }
        }
        if (!anyDefeatedInBoss) return Array.Empty<RescueMember>();

        List<string>? failedScenes = null;
        List<string>? checkedScenes = null;
        foreach (var m in Members.Values)
        {
            if (!IsDefeated(m.Life) || !m.InBossBattle) continue;
            string scene = m.Scene;
            if (checkedScenes != null && ContainsOrdinal(checkedScenes, scene)) continue;
            (checkedScenes ??= new List<string>(2)).Add(scene);

            if (hasExternalOccupant != null && hasExternalOccupant(scene)) continue;

            bool hasLivingOccupant = false;
            foreach (var other in Members.Values)
            {
                if (other.Life is not (RescueLife.Alive or RescueLife.Loading)) continue;
                bool inScene = occupiesScene != null ? occupiesScene(other.Id, scene) : other.Scene == scene;
                if (inScene)
                {
                    hasLivingOccupant = true;
                    break;
                }
            }
            if (!hasLivingOccupant)
                (failedScenes ??= new List<string>(2)).Add(scene);
        }

        if (failedScenes == null) return Array.Empty<RescueMember>();

        List<RescueMember>? returning = null;
        foreach (var m in Members.Values)
        {
            if (!IsDefeated(m.Life) || !ContainsOrdinal(failedScenes, m.Scene) ||
                !ValidCheckpoint(m.CheckpointScene, m.CheckpointMarker, m.CheckpointRespawnType))
                continue;
            (returning ??= new List<RescueMember>(4)).Add(m);
        }

        if (returning == null) return Array.Empty<RescueMember>();

        var result = returning.ToArray();
        for (int i = 0; i < result.Length; i++) BeginReturn(result[i]);
        return result;
    }

    private static bool ContainsOrdinal(List<string> list, string value)
    {
        for (int i = 0; i < list.Count; i++)
            if (string.Equals(list[i], value, StringComparison.Ordinal))
                return true;
        return false;
    }

    public bool BeginWipe()
    {
        if (Resetting || Members.Count == 0) return false;
        foreach (var m in Members.Values)
            if (!IsDefeated(m.Life)) return false;

        Round++;
        Resetting = true;
        foreach (var m in Members.Values)
        {
            m.ReturnScene = m.CheckpointScene;
            m.ReturnMarker = m.CheckpointMarker;
            m.ReturnRespawnType = m.CheckpointRespawnType;
            m.Life = RescueLife.Resetting;
            m.SpectatingDueToExhaustion = false;
            m.ResetReady = false;
        }
        return true;
    }

    public bool Ready(ushort id, uint round, string scene, uint visit = 0)
    {
        if (!Resetting || round != Round || !Members.TryGetValue(id, out var m) ||
            string.IsNullOrEmpty(scene) || scene.Length > 128 ||
            (m.ReturnScene.Length != 0 && m.ReturnScene != scene))
            return false;

        m.Scene = scene;
        if (visit != 0) m.Visit = visit;
        m.InBossBattle = false;
        m.ResetReady = true;
        return true;
    }

    public bool TryRelease()
    {
        if (!Resetting || Members.Count == 0) return false;
        foreach (var m in Members.Values)
            if (!m.ResetReady) return false;

        Resetting = false;
        foreach (var m in Members.Values)
        {
            m.Life = RescueLife.Alive;
            m.LifeVersion++;
        }
        return true;
    }

    public bool Rest(ushort id, uint round, uint serial, string scene)
    {
        if (Resetting || round != Round || !Members.TryGetValue(id, out var m) ||
            serial <= m.RestSerial || m.Life is not (RescueLife.Alive or RescueLife.Loading) ||
            m.Scene != scene)
            return false;

        m.RestSerial = serial;
        m.RescuesUsed = 0;
        return true;
    }

    /// <summary>
    /// When a living teammate rests at a bench, revive any other teammate who is currently
    /// spectating due to rescue exhaustion right in place (preserving their current scene/anchor).
    /// </summary>
    public RescueMember[] ReviveExhaustedSpectatorsOnBenchRest(ushort resterId, uint round, double now)
    {
        if (Resetting || round != Round || !Members.TryGetValue(resterId, out var rester) ||
            rester.Life is not (RescueLife.Alive or RescueLife.Loading))
            return Array.Empty<RescueMember>();

        var revived = Members.Values
            .Where(m => m.Id != resterId && m.Life == RescueLife.Spectating && m.SpectatingDueToExhaustion)
            .OrderBy(m => m.Id)
            .ToArray();

        foreach (var member in revived)
        {
            member.Life = RescueLife.Alive;
            member.SpectatingDueToExhaustion = false;
            member.Seen = now;
            member.LifeVersion++;
            member.LastRescueVersion = member.LifeVersion;
        }

        return revived;
    }

    /// <summary>
    /// Terrain can disappear between needle-hit acceptance and the victim's reliable Revived
    /// delivery. Transition that exact episode to Returning using LastRescueVersion as a one-use proof
    /// without fabricating a second death.
    /// </summary>
    public bool ReturnUnsafeRescue(ushort id, uint round, uint deathSerial, uint acceptedVersion, string scene)
    {
        if (Resetting || round != Round || deathSerial == 0 || acceptedVersion == 0 ||
            !Members.TryGetValue(id, out var m) || m.Life is not (RescueLife.Alive or RescueLife.Loading) ||
            m.DownSerial != deathSerial || m.LifeVersion != acceptedVersion || m.LastRescueVersion != acceptedVersion ||
            string.IsNullOrEmpty(scene) || scene != m.Scene ||
            !ValidCheckpoint(m.CheckpointScene, m.CheckpointMarker, m.CheckpointRespawnType))
            return false;

        m.LastRescueVersion = 0;
        BeginReturn(m);
        return true;
    }

    /// <summary>
    /// Only the downed player's client may relocate its own cocoon anchor within the same death.
    /// </summary>
    public bool MoveRescueAnchor(ushort id, uint round, uint deathSerial, uint revision,
        string scene, float x, float y, double now)
    {
        if (Resetting || round != Round || revision == 0 || revision > int.MaxValue ||
            !Members.TryGetValue(id, out var m) || m.Life != RescueLife.Down || !CanBeRescued(m) ||
            m.DownSerial != deathSerial || string.IsNullOrEmpty(scene) || scene != m.Scene ||
            revision <= m.RescueAnchorSerial || !InAnchorRange(m.InitialAnchorX, m.InitialAnchorY, x, y) ||
            now < m.Seen || now - m.Seen > FreshnessSeconds)
            return false;

        m.X = x;
        m.Y = y;
        m.RescueAnchorSerial = revision;
        m.Seen = now;
        m.LifeVersion++;
        return true;
    }

    public static bool ValidCheckpoint(string? scene, string? marker, int type) =>
        scene != null && marker != null && scene.Length <= 128 && marker.Length <= 128 &&
        type is >= 0 and <= 2 && (scene.Length != 0 || type == 2);

    public static bool Finite(float value) =>
        !float.IsNaN(value) && !float.IsInfinity(value) && Math.Abs(value) < 1000000f;
}

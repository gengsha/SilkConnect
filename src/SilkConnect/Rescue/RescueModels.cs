// Design and state-model rules adapted from hollowConnect v0.3.3
// (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// HollowConnect.Core/Party.cs, EntryProtectionWindow.cs, HollowConnect/RescueOptions.cs.
// Adapted for Hollow Knight: Silksong (1.0.30000, Steam build 22479045).

using System;

namespace SilkConnect.Rescue;

public enum RescueLife : byte
{
    Loading = 0,
    Alive = 1,
    Down = 2,
    Resetting = 3,
    Returning = 4,
    Spectating = 5
}

public sealed class RescueMember
{
    public ushort Id;
    public string Name = "";
    internal string? Identity;
    public string Scene = "";
    public uint Visit;
    public string CheckpointScene = "";
    public string CheckpointMarker = "";
    public int CheckpointRespawnType;
    public string ReturnScene = "";
    public string ReturnMarker = "";
    public int ReturnRespawnType;
    public RescueLife Life;
    public uint Sequence;
    public uint DownSerial;
    internal int CocoonHits;
    internal uint LastCocoonHitSequence;
    public uint LifeVersion;
    public uint RescueAnchorSerial;
    internal float InitialAnchorX, InitialAnchorY;
    public uint LastRescueVersion;
    public float X;
    public float Y;
    public bool ResetReady;
    public bool InBossBattle;
    public bool SpectatingDueToExhaustion;
    public int RescuesUsed;
    public uint RestSerial;
    public double Seen;
}

/// <summary>
/// Host-authoritative rescue configuration matching hollowConnect v0.3.3 defaults.
/// </summary>
public readonly struct RescueSettings
{
    public static readonly int[] LimitPresets = { 0, 1, 2, 3, 5, 10 };

    public bool RescueEnabled { get; }
    /// <summary>0 means unlimited rescues per bench rest; positive values cap rescues until bench rest.</summary>
    public int RescueLimit { get; }
    public bool BossVictoryRescue { get; }
    public bool SpectateAfterExhaustion { get; }
    public bool EntryProtection { get; }

    public static RescueSettings Default => new(
        rescueEnabled: true,
        rescueLimit: 0,
        bossVictoryRescue: true,
        spectateAfterExhaustion: false,
        entryProtection: true);

    public RescueSettings(
        bool rescueEnabled,
        int rescueLimit,
        bool bossVictoryRescue,
        bool spectateAfterExhaustion,
        bool entryProtection)
    {
        RescueEnabled = rescueEnabled;
        RescueLimit = NormalizeLimit(rescueLimit);
        BossVictoryRescue = bossVictoryRescue;
        SpectateAfterExhaustion = spectateAfterExhaustion;
        EntryProtection = entryProtection;
    }

    public static int NormalizeLimit(int limit) => Math.Max(0, Math.Min(999, limit));

    /// <summary>
    /// When the host changes RescueLimit from unlimited (0) to a finite limit (&gt; 0),
    /// DeathSpectate automatically defaults to enabled (host may still toggle it off manually).
    /// </summary>
    public static bool ComputeLinkedDeathSpectate(int previousLimit, int nextLimit, bool currentDeathSpectate)
    {
        int prev = NormalizeLimit(previousLimit);
        int next = NormalizeLimit(nextLimit);
        if (prev == 0 && next > 0) return true;
        return currentDeathSpectate;
    }

    public int PackFlags() =>
        (RescueEnabled ? 1 : 0) |
        (EntryProtection ? 2 : 0) |
        (BossVictoryRescue ? 0 : 4) |
        (SpectateAfterExhaustion ? 8 : 0);

    public static RescueSettings Unpack(int flags, int limit) => new(
        rescueEnabled: (flags & 1) != 0,
        rescueLimit: limit,
        bossVictoryRescue: (flags & 4) == 0,
        spectateAfterExhaustion: (flags & 8) != 0,
        entryProtection: (flags & 2) != 0);
}

/// <summary>
/// A single scene visit gets one entry grace window only after native arrival,
/// control restoration, and sync are ready. Losing input later in combat cannot
/// reopen the protection window.
/// </summary>
public sealed class EntryProtectionWindow
{
    public const double DefaultDurationSeconds = 1.5;

    private double readySince = -1;

    public bool Active { get; private set; }

    public void Begin()
    {
        Active = true;
        readySince = -1;
    }

    public void Clear()
    {
        Active = false;
        readySince = -1;
    }

    public bool Update(bool ready, double now, double seconds = DefaultDurationSeconds)
    {
        if (!Active) return false;
        if (!ready)
        {
            readySince = -1;
            return true;
        }
        if (readySince < 0) readySince = now;
        if (now - readySince >= seconds) Active = false;
        return Active;
    }
}

/// <summary>
/// Pure Silksong hazard classification verified against GlobalEnums.HazardType (build 22479045).
/// </summary>
public static class RescueHazardRules
{
    public const int HazardEnemy = 1;

    /// <summary>
    /// True for terrain hazards (SPIKES=2, ACID=3, LAVA=4, PIT=5, COAL=6, ZAP=7,
    /// SINK=9, STEAM=10, RESPAWN_PIT=11, COAL_SPIKES=12) that backtrack safe trail footprints
    /// first when lethal (health == 0). Non-lethal terrain hits remain on native DieFromHazard.
    /// </summary>
    public static bool IsTerrainHazard(int hazardType) =>
        hazardType is >= 2 and <= 12 and not 8;

    /// <summary>
    /// Entry protection shields only against enemy damage (HazardType.ENEMY == 1),
    /// preserving native terrain hazard recovery.
    /// </summary>
    public static bool BlockedByEntryProtection(int hazardType) => hazardType == HazardEnemy;

    /// <summary>
    /// Steel Soul (permadeathMode != Off) and non-lethal deaths must never be intercepted
    /// by multiplayer cocoon rescue.
    /// </summary>
    public static bool ShouldInterceptDie(
        bool connected,
        bool rescueEnabled,
        bool spectateAfterExhaustion,
        bool inBossEncounter,
        int permadeathMode,
        bool nonLethal,
        bool alreadyHandled,
        bool hasSameRoomLivingTeammate = false)
    {
        if (!connected || alreadyHandled || nonLethal || permadeathMode != 0) return false;
        return rescueEnabled || (spectateAfterExhaustion && (inBossEncounter || hasSameRoomLivingTeammate));
    }
}

public readonly struct BossReviveRestorePlan
{
    public bool RestoreHeroControlNow { get; }
    public bool RestoreCameraToHeroNow { get; }
    public bool DeferPostCutsceneControlWatch { get; }

    public BossReviveRestorePlan(bool restoreHeroControlNow, bool restoreCameraToHeroNow, bool deferPostCutsceneControlWatch)
    {
        RestoreHeroControlNow = restoreHeroControlNow;
        RestoreCameraToHeroNow = restoreCameraToHeroNow;
        DeferPostCutsceneControlWatch = deferPostCutsceneControlWatch;
    }
}

/// <summary>
/// Pure cutscene-safety decision logic for Boss death revival so revived teammates
/// become visible/physical immediately without stealing native cutscene control or camera framing.
/// </summary>
public static class RescueCutsceneRules
{
    public static BossReviveRestorePlan EvaluateBossReviveRestore(
        bool gameStateCutscene,
        bool heroCutsceneMovement,
        bool dialogueBusy,
        bool externalControlLock,
        bool cameraExternallyControlled)
    {
        bool cutsceneActive = gameStateCutscene || heroCutsceneMovement || dialogueBusy || externalControlLock;
        if (cutsceneActive)
        {
            return new BossReviveRestorePlan(
                restoreHeroControlNow: false,
                restoreCameraToHeroNow: false,
                deferPostCutsceneControlWatch: true);
        }

        return new BossReviveRestorePlan(
            restoreHeroControlNow: true,
            restoreCameraToHeroNow: !cameraExternallyControlled,
            deferPostCutsceneControlWatch: false);
    }
}

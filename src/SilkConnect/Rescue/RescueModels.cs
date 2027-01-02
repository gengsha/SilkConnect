// Design and state-model rules adapted from hollowConnect v0.3.3
// (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// HollowConnect.Core/Party.cs, EntryProtectionWindow.cs, HollowConnect/RescueOptions.cs.
// Adapted for Hollow Knight: Silksong (1.0.30000, Steam build 22479045).

using System;
using System.Collections.Generic;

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

internal static class PersonalDeathRules
{
    // A returning player still runs HeroController.Die. Only a wipe/ended encounter
    // is permission for a shared enemy to treat the whole party as dead.
    internal static bool KeepCombat(bool returning, bool resetting, bool ended, bool sameVisit,
        bool sameScene, RescueLife peer, double age, bool observing) =>
        returning && !resetting && !ended && sameVisit && sameScene && !observing &&
        peer is RescueLife.Alive or RescueLife.Loading && age >= 0 && age < RescueParty.FreshnessSeconds;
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
    public const bool DefaultEntryProtection = false;

    public bool EntryProtection { get; }

    public static RescueSettings Default => new(
        rescueEnabled: true,
        rescueLimit: 0,
        bossVictoryRescue: true,
        spectateAfterExhaustion: false,
        entryProtection: DefaultEntryProtection);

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
/// A scene visit gets one fixed real-time window from activation, regardless of
/// when input, camera, or room synchronization is ready.
/// </summary>
public sealed class EntryProtectionWindow
{
    public const double DurationSeconds = 1.5;

    private int? sceneHandle;
    private double expiresAt;

    public bool Update(int activeSceneHandle, double now)
    {
        if (sceneHandle != activeSceneHandle)
        {
            sceneHandle = activeSceneHandle;
            expiresAt = now + DurationSeconds;
        }
        return now < expiresAt;
    }
}

/// <summary>
/// Pure Silksong hazard classification verified against GlobalEnums.HazardType (build 22479045).
/// </summary>
public static class RescueHazardRules
{
    public const int HazardEnemy = 1;

    internal static bool IsFrostTraversal(bool frostDeath, bool swimming, bool sliding) =>
        frostDeath && (swimming || sliding);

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

/// <summary>
/// Thread-safe server inbox that preserves early packets received after NetServer starts
/// (before the first Unity Update tick) while synchronously fencing off packets from
/// prior stopped sessions, including same-frame stop/restart transitions.
/// </summary>
public sealed class RescueServerQueue
{
    private readonly object gate = new();
    private readonly Queue<(int Generation, Action Action)> items = new();
    private int generation;
    private bool running;
    private bool resetRequired;

    public int CurrentGeneration
    {
        get { lock (gate) return generation; }
    }

    public void Enqueue(Action action)
    {
        if (action == null) return;
        lock (gate)
            items.Enqueue((generation, action));
    }

    public void MarkShutdown()
    {
        lock (gate)
        {
            generation++;
            items.Clear();
            resetRequired = true;
        }
    }

    public void SyncLifecycle(bool isStarted, out bool needsStartReset, out bool needsStopReset)
    {
        lock (gate)
        {
            needsStartReset = false;
            needsStopReset = false;
            if (!isStarted)
            {
                if (running || resetRequired || items.Count > 0)
                {
                    generation++;
                    items.Clear();
                    running = false;
                    resetRequired = false;
                    needsStopReset = true;
                }
                return;
            }

            if (!running || resetRequired)
            {
                running = true;
                resetRequired = false;
                needsStartReset = true;
            }
        }
    }

    public int DrainCurrent(List<Action> destination, int maxItems = 2048)
    {
        destination.Clear();
        lock (gate)
        {
            if (items.Count == 0) return 0;
            int currentGen = generation;
            int processed = 0;
            while (processed < maxItems && items.Count > 0)
            {
                var item = items.Dequeue();
                processed++;
                if (item.Generation == currentGen)
                    destination.Add(item.Action);
            }
            return destination.Count;
        }
    }
}

/// <summary>
/// Bounded retry cadence for the initial Rescue Hello handshake and unacknowledged Down packets.
/// </summary>
public static class RescueRetryPolicy
{
    public const float HelloInitialDelaySeconds = 0.5f;
    public const float HelloSecondDelaySeconds = 1.0f;
    public const float HelloMaxDelaySeconds = 2.0f;

    public const float DownAckTimeoutSeconds = 5.0f;
    public const float DownFirstRetrySeconds = 0.75f;
    public const float DownRetryIntervalSeconds = 1.25f;

    public static float ComputeHelloDelay(int attempt) => attempt switch
    {
        <= 1 => HelloInitialDelaySeconds,
        2 => HelloSecondDelaySeconds,
        _ => HelloMaxDelaySeconds
    };
}

/// <summary>
/// Normalizes Silksong checkpoint metadata for rescue protocol validation without mutating
/// native PlayerData fields (e.g. third-party or native tempRespawnScene with tempRespawnType == -1).
/// </summary>
public static class RescueCheckpointRules
{
    public static int NormalizeRespawnType(int respawnType) =>
        respawnType is >= 0 and <= 2 ? respawnType : 0;

    public static void ResolveCheckpoint(
        bool isMemoryScene,
        string? dreamReturnScene,
        string? tempRespawnScene,
        string? tempRespawnMarker,
        int tempRespawnType,
        string? respawnScene,
        string? respawnMarkerName,
        int respawnType,
        out string destination,
        out string marker,
        out int normalizedRespawnType)
    {
        if (isMemoryScene && !string.IsNullOrEmpty(dreamReturnScene))
        {
            destination = dreamReturnScene!;
            marker = "door_dreamReturn";
            normalizedRespawnType = 2;
            return;
        }

        if (!string.IsNullOrEmpty(tempRespawnScene))
        {
            destination = tempRespawnScene!;
            marker = tempRespawnMarker ?? "";
            normalizedRespawnType = NormalizeRespawnType(tempRespawnType);
            return;
        }

        destination = respawnScene ?? "";
        marker = respawnMarkerName ?? "";
        normalizedRespawnType = NormalizeRespawnType(respawnType);
    }
}

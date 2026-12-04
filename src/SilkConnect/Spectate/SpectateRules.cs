// Pure C# voluntary spectating rules, command parsing, target resolution, and respawn-anchor preservation.
// Design inspired by hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// HollowConnect/VoluntaryObservation.cs and TeammateTeleportCommand.cs.
// Extended for Hollow Knight: Silksong with `/watch <player>` (same-scene & cross-scene spectating with
// target-following) and `/unwatch` (clean native return to the player's own last respawn point).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SilkConnect.Spectate;

public enum SpectatePhase : byte
{
    Inactive = 0,
    TransitioningToTarget = 1,
    Observing = 2,
    ReturningToRespawn = 3
}

public enum WatchParseError : byte
{
    None = 0,
    MissingTarget = 1,
    InvalidSyntax = 2
}

public enum WatchResolveError : byte
{
    None = 0,
    NoTeammates = 1,
    SelfTarget = 2,
    NotFound = 3,
    DuplicateExact = 4,
    AmbiguousPrefix = 5
}

public enum WatchRejectReason : byte
{
    None = 0,
    NotConnected = 1,
    NotPlayable = 2,
    InSceneTransition = 3,
    Paused = 4,
    HeroDead = 5,
    RescueActive = 6,
    EmergencyRecoveryActive = 7,
    AlreadyTransitioning = 8,
    AlreadyReturning = 9,
    TargetIsObserving = 10,
    AlreadyWatchingTarget = 11,
    TargetSceneUnknown = 12,
    NotWatching = 13
}

public readonly struct WatchPeerCandidate
{
    public readonly ushort Id;
    public readonly string Name;
    public readonly string Scene;
    public readonly bool Connected;
    public readonly bool IsObserving;

    public WatchPeerCandidate(ushort id, string name, string scene, bool connected, bool isObserving)
    {
        Id = id;
        Name = name ?? "";
        Scene = scene ?? "";
        Connected = connected;
        IsObserving = isObserving;
    }
}

public readonly struct SavedRespawnAnchor
{
    public const string NativeFallbackScene = "Tut_01";
    public const string NativeFallbackMarker = "Death Respawn Marker Init";

    public readonly string RespawnScene;
    public readonly string RespawnMarkerName;
    public readonly int RespawnType;
    public readonly string TempRespawnScene;
    public readonly string TempRespawnMarker;
    public readonly int TempRespawnType;

    public bool HasTempRespawn =>
        !string.IsNullOrWhiteSpace(TempRespawnScene) && TempRespawnType >= 0;

    public string EffectiveScene =>
        HasTempRespawn ? TempRespawnScene : RespawnScene;

    public string EffectiveMarker =>
        HasTempRespawn ? TempRespawnMarker : RespawnMarkerName;

    public SavedRespawnAnchor(
        string respawnScene,
        string respawnMarkerName,
        int respawnType,
        string tempRespawnScene,
        string tempRespawnMarker,
        int tempRespawnType)
    {
        RespawnScene = respawnScene ?? "";
        RespawnMarkerName = respawnMarkerName ?? "";
        RespawnType = respawnType;
        TempRespawnScene = tempRespawnScene ?? "";
        TempRespawnMarker = tempRespawnMarker ?? "";
        TempRespawnType = tempRespawnType;
    }

    public static SavedRespawnAnchor Capture(
        string? respawnScene,
        string? respawnMarkerName,
        int respawnType,
        string? tempRespawnScene,
        string? tempRespawnMarker,
        int tempRespawnType,
        string? fallbackScene = null)
    {
        string scene = !string.IsNullOrWhiteSpace(respawnScene)
            ? respawnScene!.Trim()
            : (!string.IsNullOrWhiteSpace(fallbackScene) ? fallbackScene!.Trim() : NativeFallbackScene);

        string marker = !string.IsNullOrWhiteSpace(respawnMarkerName)
            ? respawnMarkerName!.Trim()
            : NativeFallbackMarker;

        int rType = !string.IsNullOrWhiteSpace(respawnScene) ? respawnType : 0;

        bool hasTemp = !string.IsNullOrWhiteSpace(tempRespawnScene) && tempRespawnType >= 0;
        string tScene = hasTemp ? tempRespawnScene!.Trim() : "";
        string tMarker = hasTemp && !string.IsNullOrWhiteSpace(tempRespawnMarker) ? tempRespawnMarker!.Trim() : "";
        int tType = hasTemp ? tempRespawnType : -1;

        return new SavedRespawnAnchor(scene, marker, rType, tScene, tMarker, tType);
    }
}

public static class WatchCommandParser
{
    public static bool TryParseTarget(string[]? arguments, out string target, out WatchParseError error)
    {
        target = "";
        error = WatchParseError.None;
        if (arguments == null || arguments.Length < 2)
        {
            error = WatchParseError.MissingTarget;
            return false;
        }

        // SSMP splits chat arguments on ASCII whitespace without quote handling.
        // Rejoin arguments[1..] and parse either a single unquoted token or a quoted name.
        string raw = string.Join(" ", arguments.Skip(1)).Trim();
        if (raw.Length == 0)
        {
            error = WatchParseError.MissingTarget;
            return false;
        }

        if (raw[0] == '"' || raw[0] == '\'')
        {
            char quote = raw[0];
            var sb = new StringBuilder();
            bool closed = false;
            int i = 1;
            for (; i < raw.Length; i++)
            {
                if (raw[i] == quote)
                {
                    closed = true;
                    i++;
                    break;
                }
                sb.Append(raw[i]);
            }
            if (!closed || raw.Substring(i).Trim().Length > 0)
            {
                error = WatchParseError.InvalidSyntax;
                return false;
            }
            target = sb.ToString().Trim();
            if (target.Length == 0)
            {
                error = WatchParseError.MissingTarget;
                return false;
            }
            return true;
        }

        if (arguments.Length > 2)
        {
            error = WatchParseError.InvalidSyntax;
            return false;
        }

        target = raw;
        return true;
    }

    public static bool TryResolveTarget(
        string query,
        ushort? localPlayerId,
        string? localPlayerName,
        IReadOnlyList<WatchPeerCandidate>? candidates,
        out WatchPeerCandidate matched,
        out WatchResolveError error,
        out IReadOnlyList<string> ambiguousNames)
    {
        matched = default;
        error = WatchResolveError.None;
        ambiguousNames = Array.Empty<string>();

        string trimmed = (query ?? "").Trim();
        if (trimmed.Length == 0)
        {
            error = WatchResolveError.NotFound;
            return false;
        }

        var online = (candidates ?? Array.Empty<WatchPeerCandidate>())
            .Where(c => c.Connected && (!localPlayerId.HasValue || c.Id != localPlayerId.Value) && !string.IsNullOrWhiteSpace(c.Name))
            .ToArray();

        bool matchesSelfExact = !string.IsNullOrWhiteSpace(localPlayerName) &&
                                string.Equals(localPlayerName!.Trim(), trimmed, StringComparison.OrdinalIgnoreCase);

        if (online.Length == 0)
        {
            error = matchesSelfExact ? WatchResolveError.SelfTarget : WatchResolveError.NoTeammates;
            return false;
        }

        var exact = online.Where(c => string.Equals(c.Name, trimmed, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (exact.Length == 1)
        {
            matched = exact[0];
            return true;
        }
        if (exact.Length > 1)
        {
            error = WatchResolveError.DuplicateExact;
            ambiguousNames = exact.Take(5).Select(c => c.Name).ToArray();
            return false;
        }

        if (matchesSelfExact)
        {
            error = WatchResolveError.SelfTarget;
            return false;
        }

        var prefix = online.Where(c => c.Name.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (prefix.Length == 1)
        {
            matched = prefix[0];
            return true;
        }
        if (prefix.Length > 1)
        {
            error = WatchResolveError.AmbiguousPrefix;
            ambiguousNames = prefix.Take(5).Select(c => c.Name).ToArray();
            return false;
        }

        error = WatchResolveError.NotFound;
        return false;
    }
}

public static class WatchGuard
{
    public const double DefaultFollowCooldownSeconds = 0.6;
    public const double DefaultFollowDebounceSeconds = 0.45;

    public static WatchRejectReason EvaluateEnter(
        bool connected,
        bool playable,
        bool inSceneTransition,
        bool isPaused,
        bool heroDead,
        bool rescueActive,
        bool emergencyRecoveryActive,
        SpectatePhase currentPhase)
    {
        if (!connected) return WatchRejectReason.NotConnected;
        if (emergencyRecoveryActive) return WatchRejectReason.EmergencyRecoveryActive;
        if (currentPhase == SpectatePhase.TransitioningToTarget) return WatchRejectReason.AlreadyTransitioning;
        if (currentPhase == SpectatePhase.ReturningToRespawn) return WatchRejectReason.AlreadyReturning;
        if (rescueActive) return WatchRejectReason.RescueActive;
        if (inSceneTransition) return WatchRejectReason.InSceneTransition;
        if (isPaused) return WatchRejectReason.Paused;
        if (!playable) return WatchRejectReason.NotPlayable;
        if (heroDead) return WatchRejectReason.HeroDead;
        // Observing -> switching target is explicitly allowed!
        return WatchRejectReason.None;
    }

    public static WatchRejectReason EvaluateTarget(
        in WatchPeerCandidate target,
        ushort? currentTargetId,
        SpectatePhase currentPhase)
    {
        if (!target.Connected) return WatchRejectReason.TargetSceneUnknown;
        if (target.IsObserving) return WatchRejectReason.TargetIsObserving;
        if (currentPhase == SpectatePhase.Observing && currentTargetId.HasValue && currentTargetId.Value == target.Id)
            return WatchRejectReason.AlreadyWatchingTarget;
        return WatchRejectReason.None;
    }

    public static WatchRejectReason EvaluateExit(SpectatePhase currentPhase) => currentPhase switch
    {
        SpectatePhase.Observing => WatchRejectReason.None,
        SpectatePhase.TransitioningToTarget => WatchRejectReason.None,
        SpectatePhase.ReturningToRespawn => WatchRejectReason.AlreadyReturning,
        _ => WatchRejectReason.NotWatching
    };

    public static bool ShouldFollowTargetSceneChange(
        SpectatePhase phase,
        string? localBaseScene,
        string? targetBaseScene,
        bool targetConnected,
        bool targetIsObserving,
        bool targetSceneReachable,
        double sceneMismatchDurationSeconds,
        double secondsSinceLastTransition,
        double debounceSeconds = DefaultFollowDebounceSeconds,
        double cooldownSeconds = DefaultFollowCooldownSeconds)
    {
        if (phase != SpectatePhase.Observing) return false;
        if (!targetConnected || targetIsObserving || !targetSceneReachable) return false;
        if (string.IsNullOrWhiteSpace(targetBaseScene)) return false;
        if (string.Equals(localBaseScene ?? "", targetBaseScene, StringComparison.Ordinal)) return false;
        if (sceneMismatchDurationSeconds < debounceSeconds) return false;
        if (secondsSinceLastTransition < cooldownSeconds) return false;
        return true;
    }

    public static bool EvaluateRespawnArrival(
        int currentSceneHandle,
        int originSceneHandle,
        string? currentSceneName,
        string? currentBaseScene,
        string? expectedRespawnScene,
        bool isInSceneTransition,
        bool respawningHero,
        bool hasFinishedEnteringScene,
        bool isPlaying,
        bool heroInPosition)
    {
        if (currentSceneHandle == originSceneHandle) return false;
        if (isInSceneTransition || respawningHero || !hasFinishedEnteringScene || !isPlaying || !heroInPosition)
            return false;

        if (string.IsNullOrWhiteSpace(expectedRespawnScene))
            return true;

        return string.Equals(currentBaseScene ?? "", expectedRespawnScene, StringComparison.Ordinal) ||
               string.Equals(currentSceneName ?? "", expectedRespawnScene, StringComparison.Ordinal);
    }
}

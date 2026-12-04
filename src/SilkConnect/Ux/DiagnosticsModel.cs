// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// src/HollowConnect.Core/DebugDiagnostics.cs & src/HollowConnect/EmergencyBenchRecovery.cs.
// Pure C# bounded diagnostic event ring, scalar safety snapshot, privacy-redacted JSON formatter,
// and Silksong safe emergency bench target resolver (no Unity/SSMP dependencies).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SilkConnect.Ux;

public enum UxDebugSeverity
{
    Info = 0,
    Warning = 1,
    Critical = 2
}

public sealed class UxDebugEvent
{
    public long Sequence { get; internal set; }
    public double Time { get; internal set; }
    public UxDebugSeverity Severity { get; internal set; }
    public string Code { get; internal set; } = "";
    public string Scene { get; internal set; } = "";
    public string Detail { get; internal set; } = "";
}

public sealed class UxDebugEventRing
{
    private readonly UxDebugEvent[] events;
    private int next;
    private int count;
    private long sequence;

    public UxDebugEventRing(int capacity = 128)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        events = new UxDebugEvent[capacity];
    }

    public int Count => count;
    public int Capacity => events.Length;

    public void Add(double time, UxDebugSeverity severity, string code, string scene = "", string detail = "")
    {
        if (string.IsNullOrEmpty(code)) return;
        events[next] = new UxDebugEvent
        {
            Sequence = ++sequence,
            Time = time,
            Severity = severity,
            Code = Limit(code, 96),
            Scene = Limit(scene, 96),
            Detail = Limit(detail, 240)
        };
        next = (next + 1) % events.Length;
        if (count < events.Length) count++;
    }

    public IReadOnlyList<UxDebugEvent> Snapshot()
    {
        var result = new List<UxDebugEvent>(count);
        int first = (next - count + events.Length) % events.Length;
        for (int i = 0; i < count; i++) result.Add(events[(first + i) % events.Length]);
        return result;
    }

    private static string Limit(string? value, int max)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value!.Length <= max ? value : value.Substring(0, max);
    }
}

public readonly struct EmergencyBenchTarget
{
    public string Scene { get; }
    public string Marker { get; }
    public int RespawnType { get; }

    public EmergencyBenchTarget(string scene, string marker, int respawnType)
    {
        Scene = scene;
        Marker = marker;
        RespawnType = respawnType;
    }
}

public static class EmergencyBenchTargetResolver
{
    // Verified against Silksong 1.0.30000 (Steam build 22479045) scene bundles:
    // - Bonetown/RestBench (RespawnMarker pathId 19479) is the starting hub bench,
    //   broken during Skull King invasion until skullKingBenchMended=true.
    // - Bone_04/RestBench (RestBench pathId 11398, RespawnMarker pathId 10035) is an
    //   unconditionally free, ungated early Marrow bench used as fallback during
    //   Skull King invasion or Act 3 (blackThreadWorld).
    public static EmergencyBenchTarget Resolve(bool blackThreadWorld, bool skullKingInvaded, bool skullKingBenchMended)
    {
        bool bonetownIntact = !blackThreadWorld && (!skullKingInvaded || skullKingBenchMended);
        return bonetownIntact
            ? new EmergencyBenchTarget("Bonetown", "RestBench", 1)
            : new EmergencyBenchTarget("Bone_04", "RestBench", 1);
    }
}

// Narrow, scalar runtime snapshot safe to export publicly: never dumps save files,
// player names, IP addresses, or auth tokens.
public sealed class SilkSafetySnapshot
{
    public string SceneName = "";
    public string GameManagerScene = "";
    public string EntryGateName = "";
    public string GameStateName = "";
    public string TransitionState = "";
    public string CameraMode = "";
    public string RespawnScene = "";
    public string RespawnMarkerName = "";
    public string TempRespawnScene = "";
    public string DreamReturnScene = "";
    public string LanguageCode = "";
    public int ProfileId;
    public int RespawnType;
    public int PeerCount;
    public int LocalRttMs = -1;
    public int OffscreenVisibleCount;
    public int CrossRoomVisibleCount;
    public uint RescueRound;
    public bool Connected;
    public bool IsInSceneTransition;
    public bool HasActiveSceneLoad;
    public bool HasFinishedEnteringScene;
    public bool RespawningHero;
    public bool IsPaused;
    public bool DisablePause;
    public bool AtBench;
    public bool BlackThreadWorld;
    public bool SkullKingInvaded;
    public bool SkullKingBenchMended;
    public bool HeroInPosition;
    public bool HeroCanInput;
    public bool HeroAcceptingInput;
    public bool HeroControlRelinquished;
    public bool HeroDead;
    public bool HeroHazardDeath;
    public bool HeroHazardRespawning;
    public bool HeroTransitioning;
    public bool HeroBoxInactive;
    public bool BodySimulated = true;
    public bool CameraFrozen;
    public bool RescueEnabled;
    public bool RescueDown;
    public bool RescueSpectating;
    public bool RescueReturning;
    public bool RescueResetting;
    public bool RescueChangingScene;
    public bool EmergencyBenchActive;

    public bool HasTransientLockRisk => RiskCodes().Count > 0;

    private bool InExpectedLockState =>
        IsInSceneTransition || HasActiveSceneLoad || RespawningHero || IsPaused ||
        HeroDead || HeroHazardDeath || HeroHazardRespawning ||
        RescueDown || RescueSpectating || RescueReturning || RescueResetting || EmergencyBenchActive;

    public List<string> RiskCodes()
    {
        var result = new List<string>();
        if (IsInSceneTransition && !HasActiveSceneLoad && !RespawningHero)
            result.Add("transition-flag-without-scene-load");
        if (!InExpectedLockState && HeroControlRelinquished && !HeroAcceptingInput)
            result.Add("hero-control-lock");
        if (!InExpectedLockState && HeroBoxInactive)
            result.Add("hero-box-left-inactive");
        if (!InExpectedLockState && !BodySimulated)
            result.Add("hero-rigidbody-disabled");
        if (!InExpectedLockState && HasFinishedEnteringScene && !HeroInPosition && !HeroAcceptingInput &&
            HeroTransitioning && TransitionState == "EXITING_SCENE")
            result.Add("hero-exit-without-native-load");
        if (!Connected && (RescueDown || RescueSpectating || RescueReturning || RescueResetting))
            result.Add("rescue-transient-while-offline");
        if (!InExpectedLockState && DisablePause && !AtBench && GameStateName == "PLAYING")
            result.Add("pause-disabled-during-play");
        return result;
    }
}

public static class SafeDiagnosticsFormatter
{
    public static string Format(SilkSafetySnapshot snapshot, IReadOnlyList<UxDebugEvent>? events, string generatedUtc)
    {
        if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
        var b = new StringBuilder(4096);
        b.Append("{\"generatedUtc\":").Append(JsonString(generatedUtc));
        Field(b, "scene", snapshot.SceneName);
        Field(b, "gameManagerScene", snapshot.GameManagerScene);
        Field(b, "entryGate", snapshot.EntryGateName);
        Field(b, "gameState", snapshot.GameStateName);
        Field(b, "transitionState", snapshot.TransitionState);
        Field(b, "cameraMode", snapshot.CameraMode);
        Field(b, "respawnScene", snapshot.RespawnScene);
        Field(b, "respawnMarker", snapshot.RespawnMarkerName);
        Field(b, "tempRespawnScene", snapshot.TempRespawnScene);
        Field(b, "dreamReturnScene", snapshot.DreamReturnScene);
        Field(b, "language", snapshot.LanguageCode);
        Number(b, "profileId", snapshot.ProfileId);
        Number(b, "respawnType", snapshot.RespawnType);
        Number(b, "peerCount", snapshot.PeerCount);
        Number(b, "localRttMs", snapshot.LocalRttMs);
        Number(b, "offscreenVisibleCount", snapshot.OffscreenVisibleCount);
        Number(b, "crossRoomVisibleCount", snapshot.CrossRoomVisibleCount);
        Number(b, "rescueRound", (long)snapshot.RescueRound);
        Bool(b, "connected", snapshot.Connected);
        Bool(b, "isInSceneTransition", snapshot.IsInSceneTransition);
        Bool(b, "hasActiveSceneLoad", snapshot.HasActiveSceneLoad);
        Bool(b, "hasFinishedEnteringScene", snapshot.HasFinishedEnteringScene);
        Bool(b, "respawningHero", snapshot.RespawningHero);
        Bool(b, "isPaused", snapshot.IsPaused);
        Bool(b, "disablePause", snapshot.DisablePause);
        Bool(b, "atBench", snapshot.AtBench);
        Bool(b, "blackThreadWorld", snapshot.BlackThreadWorld);
        Bool(b, "skullKingInvaded", snapshot.SkullKingInvaded);
        Bool(b, "skullKingBenchMended", snapshot.SkullKingBenchMended);
        Bool(b, "heroInPosition", snapshot.HeroInPosition);
        Bool(b, "heroCanInput", snapshot.HeroCanInput);
        Bool(b, "heroAcceptingInput", snapshot.HeroAcceptingInput);
        Bool(b, "heroControlRelinquished", snapshot.HeroControlRelinquished);
        Bool(b, "heroDead", snapshot.HeroDead);
        Bool(b, "heroHazardDeath", snapshot.HeroHazardDeath);
        Bool(b, "heroHazardRespawning", snapshot.HeroHazardRespawning);
        Bool(b, "heroTransitioning", snapshot.HeroTransitioning);
        Bool(b, "heroBoxInactive", snapshot.HeroBoxInactive);
        Bool(b, "bodySimulated", snapshot.BodySimulated);
        Bool(b, "cameraFrozen", snapshot.CameraFrozen);
        Bool(b, "rescueEnabled", snapshot.RescueEnabled);
        Bool(b, "rescueDown", snapshot.RescueDown);
        Bool(b, "rescueSpectating", snapshot.RescueSpectating);
        Bool(b, "rescueReturning", snapshot.RescueReturning);
        Bool(b, "rescueResetting", snapshot.RescueResetting);
        Bool(b, "rescueChangingScene", snapshot.RescueChangingScene);
        Bool(b, "emergencyBenchActive", snapshot.EmergencyBenchActive);
        Bool(b, "hasTransientLockRisk", snapshot.HasTransientLockRisk);

        b.Append(",\"risks\":[");
        var risks = snapshot.RiskCodes();
        for (int i = 0; i < risks.Count; i++)
        {
            if (i > 0) b.Append(',');
            b.Append(JsonString(risks[i]));
        }

        b.Append("],\"events\":[");
        if (events != null)
        {
            for (int i = 0; i < events.Count; i++)
            {
                if (i > 0) b.Append(',');
                var e = events[i];
                b.Append("{\"sequence\":").Append(e.Sequence)
                    .Append(",\"time\":").Append(e.Time.ToString(CultureInfo.InvariantCulture));
                Field(b, "severity", e.Severity.ToString());
                Field(b, "code", e.Code);
                Field(b, "scene", e.Scene);
                Field(b, "detail", Redact(e.Detail));
                b.Append('}');
            }
        }
        b.Append("]}");
        return b.ToString();
    }

    public static string Redact(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        string result = Regex.Replace(value!, @"(?i)(player|name|ip|token)\s*=\s*[^,\s;]+", "$1=<redacted>");
        result = Regex.Replace(result, @"\b(?:\d{1,3}\.){3}\d{1,3}\b", "<redacted>");
        return result;
    }

    private static void Field(StringBuilder b, string name, string? value) =>
        b.Append(",\"").Append(name).Append("\":").Append(JsonString(value));

    private static void Number(StringBuilder b, string name, long value) =>
        b.Append(",\"").Append(name).Append("\":").Append(value.ToString(CultureInfo.InvariantCulture));

    private static void Bool(StringBuilder b, string name, bool value) =>
        b.Append(",\"").Append(name).Append("\":").Append(value ? "true" : "false");

    private static string JsonString(string? value)
    {
        value ??= "";
        var b = new StringBuilder(value.Length + 2).Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '\\': b.Append("\\\\"); break;
                case '"': b.Append("\\\""); break;
                case '\r': b.Append("\\r"); break;
                case '\n': b.Append("\\n"); break;
                case '\t': b.Append("\\t"); break;
                default: b.Append(c); break;
            }
        }
        return b.Append('"').ToString();
    }
}

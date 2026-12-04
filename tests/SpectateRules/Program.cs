using System;
using System.Collections.Generic;
using SilkConnect.Spectate;

namespace SpectateRulesTests;

internal static class Program
{
    private static int passed;
    private static int failed;

    private static void Check(bool condition, string name)
    {
        if (condition) passed++;
        else
        {
            failed++;
            Console.Error.WriteLine("FAIL: " + name);
        }
    }

    private static int Main()
    {
        TestParseTarget();
        TestResolveTarget();
        TestSavedRespawnAnchor();
        TestEnterAndExitGuards();
        TestFollowAndArrivalRules();

        Console.WriteLine($"SpectateRules tests: {passed} passed, {failed} failed.");
        return failed == 0 ? 0 : 1;
    }

    private static void TestParseTarget()
    {
        Check(!WatchCommandParser.TryParseTarget(null, out _, out var err) && err == WatchParseError.MissingTarget,
            "null args rejected as MissingTarget");
        Check(!WatchCommandParser.TryParseTarget(new[] { "/watch" }, out _, out err) && err == WatchParseError.MissingTarget,
            "missing arg rejected as MissingTarget");
        Check(!WatchCommandParser.TryParseTarget(new[] { "/watch", "   " }, out _, out err) && err == WatchParseError.MissingTarget,
            "whitespace-only arg rejected");

        Check(WatchCommandParser.TryParseTarget(new[] { "/watch", "SilkHost" }, out var target, out err) &&
              err == WatchParseError.None && target == "SilkHost",
            "simple single token parsed");

        Check(WatchCommandParser.TryParseTarget(new[] { "/watch", "\"Player", "Two\"" }, out target, out err) &&
              err == WatchParseError.None && target == "Player Two",
            "double-quoted name with space parsed");

        Check(WatchCommandParser.TryParseTarget(new[] { "/watch", "'Silk", "Knight'" }, out target, out err) &&
              err == WatchParseError.None && target == "Silk Knight",
            "single-quoted name with space parsed");

        Check(!WatchCommandParser.TryParseTarget(new[] { "/watch", "Player", "Two" }, out _, out err) &&
              err == WatchParseError.InvalidSyntax,
            "unquoted multi-word rejected as InvalidSyntax");

        Check(!WatchCommandParser.TryParseTarget(new[] { "/watch", "\"Unclosed", "Name" }, out _, out err) &&
              err == WatchParseError.InvalidSyntax,
            "unclosed quote rejected as InvalidSyntax");

        Check(!WatchCommandParser.TryParseTarget(new[] { "/watch", "\"Player", "Two\"", "extra" }, out _, out err) &&
              err == WatchParseError.InvalidSyntax,
            "trailing token after quote rejected");

        Check(!WatchCommandParser.TryParseTarget(new[] { "/watch", "\"\"" }, out _, out err) &&
              err == WatchParseError.MissingTarget,
            "empty quoted string rejected");
    }

    private static void TestResolveTarget()
    {
        var peers = new List<WatchPeerCandidate>
        {
            new(1, "SilkHost", "Tut_02", connected: true, isObserving: false),
            new(2, "SilkGuest", "Tut_01", connected: true, isObserving: false),
            new(3, "Alice", "Bonetown", connected: true, isObserving: false),
            new(4, "Alina", "Bonetown", connected: true, isObserving: false),
            new(5, "OfflineBuddy", "Tut_01", connected: false, isObserving: false)
        };

        // Exact match (case-insensitive)
        Check(WatchCommandParser.TryResolveTarget("silkhost", 2, "SilkGuest", peers, out var m, out var err, out _) &&
              err == WatchResolveError.None && m.Id == 1 && m.Name == "SilkHost",
            "exact case-insensitive match");

        // Unique prefix match (excluding local player 2 SilkGuest so 'Silk' uniquely matches SilkHost!)
        Check(WatchCommandParser.TryResolveTarget("Silk", 2, "SilkGuest", peers, out m, out err, out _) &&
              err == WatchResolveError.None && m.Id == 1,
            "unique prefix excluding self");

        // Ambiguous prefix match
        Check(!WatchCommandParser.TryResolveTarget("Ali", 2, "SilkGuest", peers, out _, out err, out var amb) &&
              err == WatchResolveError.AmbiguousPrefix && amb.Count == 2,
            "ambiguous prefix reports AmbiguousPrefix and matching names");

        // Self target rejected cleanly
        Check(!WatchCommandParser.TryResolveTarget("SilkGuest", 2, "SilkGuest", peers, out _, out err, out _) &&
              err == WatchResolveError.SelfTarget,
            "self target rejected with SelfTarget");

        // Self target when alone in room still reports SelfTarget
        var alone = new List<WatchPeerCandidate> { new(2, "SilkGuest", "Tut_01", true, false) };
        Check(!WatchCommandParser.TryResolveTarget("SilkGuest", 2, "SilkGuest", alone, out _, out err, out _) &&
              err == WatchResolveError.SelfTarget,
            "self target when alone reports SelfTarget");

        // No teammates
        Check(!WatchCommandParser.TryResolveTarget("Anyone", 2, "SilkGuest", alone, out _, out err, out _) &&
              err == WatchResolveError.NoTeammates,
            "empty room reports NoTeammates");

        // Offline peer is not matched
        Check(!WatchCommandParser.TryResolveTarget("OfflineBuddy", 2, "SilkGuest", peers, out _, out err, out _) &&
              err == WatchResolveError.NotFound,
            "offline peer is not resolved");

        // Duplicate exact names
        var dupes = new List<WatchPeerCandidate>
        {
            new(1, "Hornet", "Tut_01", true, false),
            new(3, "Hornet", "Tut_02", true, false)
        };
        Check(!WatchCommandParser.TryResolveTarget("Hornet", 2, "SilkGuest", dupes, out _, out err, out amb) &&
              err == WatchResolveError.DuplicateExact && amb.Count == 2,
            "duplicate exact names rejected");
    }

    private static void TestSavedRespawnAnchor()
    {
        // Normal bench save (no temp respawn)
        var bench = SavedRespawnAnchor.Capture("Bonetown", "RestBench", 1, null, null, -1, "Tut_02");
        Check(bench.RespawnScene == "Bonetown" && bench.RespawnMarkerName == "RestBench" && bench.RespawnType == 1,
            "captures bench respawn fields");
        Check(!bench.HasTempRespawn && bench.EffectiveScene == "Bonetown" && bench.EffectiveMarker == "RestBench",
            "bench effective scene/marker");

        // Save with valid temp respawn
        var temp = SavedRespawnAnchor.Capture("Bonetown", "RestBench", 1, "Tut_02", "TempMarker", 0, "Tut_03");
        Check(temp.HasTempRespawn && temp.EffectiveScene == "Tut_02" && temp.EffectiveMarker == "TempMarker",
            "preserves active temp respawn");

        // Temp respawn with type -1 is treated as inactive
        var clearedTemp = SavedRespawnAnchor.Capture("Tut_01", "Death Respawn Marker Init", 0, "Tut_02", "TempMarker", -1, "Tut_02");
        Check(!clearedTemp.HasTempRespawn && clearedTemp.EffectiveScene == "Tut_01",
            "temp respawn with type -1 treated as inactive");

        // Empty respawnScene falls back to fallbackScene then NativeFallbackScene
        var fb1 = SavedRespawnAnchor.Capture("", "", 1, "", "", -1, "Tut_01");
        Check(fb1.RespawnScene == "Tut_01" && fb1.RespawnMarkerName == SavedRespawnAnchor.NativeFallbackMarker && fb1.RespawnType == 0,
            "empty respawnScene falls back to current scene");

        var fb2 = SavedRespawnAnchor.Capture(null, null, 0, null, null, -1, null);
        Check(fb2.RespawnScene == SavedRespawnAnchor.NativeFallbackScene && fb2.RespawnMarkerName == SavedRespawnAnchor.NativeFallbackMarker,
            "completely empty respawn falls back to Tut_01 native init marker");
    }

    private static void TestEnterAndExitGuards()
    {
        Check(WatchGuard.EvaluateEnter(true, true, false, false, false, false, false, SpectatePhase.Inactive) == WatchRejectReason.None,
            "normal alive connected state can enter watch");

        Check(WatchGuard.EvaluateEnter(true, true, false, false, false, false, false, SpectatePhase.Observing) == WatchRejectReason.None,
            "observing player can switch target via /watch");

        Check(WatchGuard.EvaluateEnter(false, true, false, false, false, false, false, SpectatePhase.Inactive) == WatchRejectReason.NotConnected,
            "disconnected rejected");
        Check(WatchGuard.EvaluateEnter(true, true, false, false, false, true, false, SpectatePhase.Inactive) == WatchRejectReason.RescueActive,
            "rescue active rejected");
        Check(WatchGuard.EvaluateEnter(true, true, false, false, false, false, true, SpectatePhase.Inactive) == WatchRejectReason.EmergencyRecoveryActive,
            "emergency recovery active rejected");
        Check(WatchGuard.EvaluateEnter(true, true, true, false, false, false, false, SpectatePhase.Inactive) == WatchRejectReason.InSceneTransition,
            "scene transition rejected");
        Check(WatchGuard.EvaluateEnter(true, true, false, true, false, false, false, SpectatePhase.Inactive) == WatchRejectReason.Paused,
            "paused rejected");
        Check(WatchGuard.EvaluateEnter(true, true, false, false, true, false, false, SpectatePhase.Inactive) == WatchRejectReason.HeroDead,
            "dead hero rejected");
        Check(WatchGuard.EvaluateEnter(true, true, false, false, false, false, false, SpectatePhase.TransitioningToTarget) == WatchRejectReason.AlreadyTransitioning,
            "already transitioning rejected");
        Check(WatchGuard.EvaluateEnter(true, true, false, false, false, false, false, SpectatePhase.ReturningToRespawn) == WatchRejectReason.AlreadyReturning,
            "already returning rejected");

        // Target checks
        var validPeer = new WatchPeerCandidate(1, "SilkHost", "Tut_02", true, false);
        var observingPeer = new WatchPeerCandidate(3, "Watcher", "Tut_02", true, true);
        Check(WatchGuard.EvaluateTarget(in validPeer, null, SpectatePhase.Inactive) == WatchRejectReason.None,
            "valid active peer allowed");
        Check(WatchGuard.EvaluateTarget(in observingPeer, null, SpectatePhase.Inactive) == WatchRejectReason.TargetIsObserving,
            "observing peer rejected as watch target");
        Check(WatchGuard.EvaluateTarget(in validPeer, 1, SpectatePhase.Observing) == WatchRejectReason.AlreadyWatchingTarget,
            "already watching same target rejected");
        Check(WatchGuard.EvaluateTarget(in validPeer, 3, SpectatePhase.Observing) == WatchRejectReason.None,
            "switching to a different valid peer allowed");

        // Exit checks
        Check(WatchGuard.EvaluateExit(SpectatePhase.Inactive) == WatchRejectReason.NotWatching,
            "unwatch when inactive rejected");
        Check(WatchGuard.EvaluateExit(SpectatePhase.Observing) == WatchRejectReason.None,
            "unwatch when observing allowed");
        Check(WatchGuard.EvaluateExit(SpectatePhase.TransitioningToTarget) == WatchRejectReason.None,
            "unwatch while transitioning allowed");
        Check(WatchGuard.EvaluateExit(SpectatePhase.ReturningToRespawn) == WatchRejectReason.AlreadyReturning,
            "unwatch while already returning rejected");
    }

    private static void TestFollowAndArrivalRules()
    {
        // Auto-follow checks
        Check(!WatchGuard.ShouldFollowTargetSceneChange(SpectatePhase.Inactive, "Tut_01", "Tut_02", true, false, true, 1.0, 2.0),
            "no follow when inactive");
        Check(!WatchGuard.ShouldFollowTargetSceneChange(SpectatePhase.Observing, "Tut_02", "Tut_02", true, false, true, 1.0, 2.0),
            "no follow when same scene");
        Check(!WatchGuard.ShouldFollowTargetSceneChange(SpectatePhase.Observing, "Tut_02", "Tut_03", true, false, true, 0.2, 2.0),
            "no follow before debounce");
        Check(!WatchGuard.ShouldFollowTargetSceneChange(SpectatePhase.Observing, "Tut_02", "Tut_03", true, false, true, 0.6, 0.2),
            "no follow before cooldown");
        Check(!WatchGuard.ShouldFollowTargetSceneChange(SpectatePhase.Observing, "Tut_02", "Tut_03", true, true, true, 1.0, 2.0),
            "no follow if target itself became observer");
        Check(!WatchGuard.ShouldFollowTargetSceneChange(SpectatePhase.Observing, "Tut_02", "Tut_03", true, false, false, 1.0, 2.0),
            "no follow if scene unreachable");
        Check(WatchGuard.ShouldFollowTargetSceneChange(SpectatePhase.Observing, "Tut_02", "Tut_03", true, false, true, 0.5, 1.0),
            "follow triggers once debounce and cooldown satisfied");

        // Respawn arrival checks
        Check(!WatchGuard.EvaluateRespawnArrival(10, 10, "Tut_01", "Tut_01", "Tut_01", false, false, true, true, true),
            "same scene handle does not confirm respawn arrival");
        Check(!WatchGuard.EvaluateRespawnArrival(11, 10, "Tut_01", "Tut_01", "Tut_01", true, false, true, true, true),
            "in transition does not confirm arrival");
        Check(!WatchGuard.EvaluateRespawnArrival(11, 10, "Tut_01", "Tut_01", "Tut_01", false, true, true, true, true),
            "respawningHero true does not confirm arrival");
        Check(!WatchGuard.EvaluateRespawnArrival(11, 10, "Tut_01", "Tut_01", "Tut_01", false, false, false, true, true),
            "not finished entering scene does not confirm arrival");
        Check(!WatchGuard.EvaluateRespawnArrival(11, 10, "Tut_02", "Tut_02", "Tut_01", false, false, true, true, true),
            "wrong scene does not confirm arrival");
        Check(WatchGuard.EvaluateRespawnArrival(11, 10, "Tut_01", "Tut_01", "Tut_01", false, false, true, true, true),
            "fresh scene handle matching expected respawn scene confirms arrival");
        Check(WatchGuard.EvaluateRespawnArrival(11, 10, "Bonetown_boss", "Bonetown", "Bonetown", false, false, true, true, true),
            "base scene match confirms arrival");
    }
}

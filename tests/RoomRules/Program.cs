using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using SilkConnect.Combat;
using NativeGcSchedule = SilkConnect.NativeGcSchedule;
using GcDecision = SilkConnect.NativeGcSchedule.Decision;
using IndexedPath = SilkConnect.IndexedPath;
using SilkConnect.Progress;
using SilkConnect.Rescue;
using SilkConnect.Room;
using SilkConnect.Skins;
#if WITH_SSMP
using NodeArray = Newtonsoft.Json.Linq.JArray;
#endif

bool jsonMode = false;
bool listMode = false;
string? filter = null;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--json": jsonMode = true; break;
        case "--list": listMode = true; break;
        case "--filter" when i + 1 < args.Length: filter = args[++i]; break;
        default:
            Console.Error.WriteLine($"Unknown argument: {args[i]}");
            return 2;
    }
}

var groups = new List<(string Name, Action<Action<bool, string>> Body)>
{
    ("DeathPresentation", Expect =>
    {
        Expect(!CorpseRules.StalledLanding(1.49f, 6, 12f) && CorpseRules.StalledLanding(1.5f, 6, 12f) &&
               !CorpseRules.StalledLanding(30f, 0, 12f) && !CorpseRules.StalledLanding(30f, 6, 0f),
            "one-shot landing requires a known clip length and a full second of grace");
        Expect(CorpseRules.VisualScript("ActiveCorpse") && CorpseRules.VisualScript("CorpseRegular") &&
            CorpseRules.VisualScript("FlingChildrenOnStart") && CorpseRules.VisualMachine("corpse_chunk_flinger") &&
            CorpseRules.VisualMachine("Shove From Wall"), "ordinary bodies, chunk flingers and wall shove are cosmetic");
        foreach (string sideEffect in new[] { "CorpseItems", "DamageHero", "DamageEnemies", "CollectableItemPickup", "PersistentBoolItem", "EventRegister", "HealthManager", "UnknownScript" })
            Expect(!CorpseRules.VisualScript(sideEffect), "never run " + sideEffect + " as a death visual");
        Expect(!CorpseRules.VisualMachine("Death") && !CorpseRules.VisualMachine("Control"), "scripted boss outcomes stay separate");
        var keys = Enumerable.Range(0, 5).Select(i => CorpseRules.ChildKey("Corpse Coral Big Jellyfish", i)).ToArray();
        Expect(keys.Distinct().Count() == 5 && keys.All(CorpseRules.IsChild) && !CorpseRules.IsChild("Coral Swimmer Small (5)") &&
            keys[0] != CorpseRules.ChildKey("Other", 0), "offspring use distinct prefab slots, not ambient enemy names");
    }),
    ("LocalTraversal", Expect =>
    {
        Expect(LocalTraversalRules.IsLocal("Understore Automaton") && LocalTraversalRules.IsLocal("Understore Automaton (10)(Clone)") &&
            !LocalTraversalRules.IsLocal("Understore Automaton EX (1)(Clone)"),
            "Underworks Clawline targets stay local without excluding EX battle waves");
        Expect(LocalTraversalRules.IsLocal("Peaks Drifter (21)") && LocalTraversalRules.IsLocal("Crystal Drifter Giant(Clone)"),
            "Mount Fay route enemies are local for authored and pooled instances");
        Expect(LocalTraversalRules.IsLocal("Coral Crust Tree Activator") && LocalTraversalRules.IsLocal("Coral Crust Tree Spike Grey (1)") &&
            LocalTraversalRules.IsLocal("Coral Crust Tree Plat Mid Red") && LocalTraversalRules.IsLocal("Swamp Bounce Pod (2)(Clone)"),
            "Coral switches, temporary footholds, and Bilewater bounce pods stay local");
        Expect(LocalTraversalRules.IsLocal("Bone Goomba Bounce Fly") && LocalTraversalRules.IsLocal("Shellwood Bounce Bloom (3)") &&
            LocalTraversalRules.IsLocal("greymoor_balloon_large"), "other confirmed traversal families stay local");
        Expect(LocalTraversalRules.IsLocal("Clam Air") && LocalTraversalRules.IsLocal("Clam Air (6)(Clone)") &&
            LocalTraversalRules.IsLocal("Clam Ground (1)") && !LocalTraversalRules.IsLocal("Clam Goomba"),
            "only the clam family that controls the updraft stays local");
        Expect(!LocalTraversalRules.IsLocal("Swamp Drifter") && !LocalTraversalRules.IsLocal("Coral Spike Goomba") &&
            !LocalTraversalRules.IsLocal("Understore Automaton EX") && !LocalTraversalRules.IsLocal("Pinstress Boss"),
            "combat enemies do not match the traversal exclusions");
    }),
    ("BossAudioScope", Expect =>
    {
        Expect(!BossAudioScopeRules.IsLocalAudioSource("Abyss_Cocoon", "Boss Control[0]/Lost Lace Boss[0]") &&
            !BossAudioScopeRules.IsLocalAudioSource("Abyss_Cocoon", "Boss Control[0]/Lost Lace Boss[0]/Death Control[0]"),
            "Lost Lace middle-death and P3 combat music remains shared");
        Expect(BossAudioScopeRules.IsLocalAudioSource("Abyss_Cocoon", "Boss Control[0]/Superjump Sequence[0]/Control[0]"),
            "Lost Lace rise and finale music stays local");
        Expect(!BossAudioScopeRules.IsLocalAudioSource("Abyss_Cocoon", "Boss Control[0]/Intro Control[0]") &&
            !BossAudioScopeRules.IsLocalAudioSource("Abyss_Cocoon", "Boss Control[0]/Boss Title[0]/Title Control[0]") &&
            !BossAudioScopeRules.IsLocalAudioSource("Bone_East_12", "Boss Control[0]/Lost Lace Boss[0]/Death Control[0]") &&
            !BossAudioScopeRules.IsLocalAudioSource("Abyss_Cocoon", "Boss Control[0]/Lost Lace Boss Replica[0]"),
            "shared introduction, other scenes, and unrelated source names remain eligible for room sync");
    }),
    ("RescuePlacement", Expect =>
    {
        Expect(RescuePlacementRules.ArenaTrail(true, 12.59f, 13f) &&
               !RescuePlacementRules.ArenaTrail(false, 12.59f, 13f) &&
               !RescuePlacementRules.ArenaTrail(true, -12.59f, 13f) &&
               !RescuePlacementRules.ArenaTrail(true, 12.59f, 25f) &&
               RescuePlacementRules.ArenaTrail(false, -2f, 6f),
            "rushing water can backtrack up to the Armada deck but never to a distant or deep platform");
        Expect(!RescuePlacementRules.ArenaApproach(100.62f, 91.62f, 100.62f) &&
               !RescuePlacementRules.ArenaApproach(91.62f, 91.62f, 100.62f) &&
               !RescuePlacementRules.ArenaApproach(100f, 90f, float.NaN),
            "a lower platform cannot borrow a rescuer from the upper arena");
        Expect(RescuePlacementRules.ArenaApproach(100.62f, 91.62f, 92f) &&
               RescuePlacementRules.ArenaApproach(100.62f, 100.62f, 103f),
            "a witnessed deep platform and nearby jump remain eligible");
        var nearby = new[] { new RescueMarkerPoint(13f, 5f), new RescueMarkerPoint(float.NaN, 0f) };
        Expect(RescuePlacementRules.HasNearbyNativeMarker(0f, 0f,
                new[] { new RescueMarkerPoint(11f, 0f) }),
            "a marker inside the local authored window keeps native placement");
        Expect(!RescuePlacementRules.HasNearbyNativeMarker(0f, 0f, nearby),
            "a distant or invalid marker does not force rescue relocation");
        Expect(RescuePlacementRules.HasNearbyNativeMarker(0f, 0f,
                new[] { new RescueMarkerPoint(RescuePlacementRules.NativeMarkerRadius, 0f) }),
            "the native marker radius boundary is inclusive");
        Expect(!RescuePlacementRules.HasNearbyNativeMarker(float.NaN, 0f,
                new[] { new RescueMarkerPoint(0f, 0f) }),
            "invalid death coordinates never select an authored marker");
    }),
    ("NativeGcSchedule", Expect =>
    {
        Expect(NativeGcSchedule.ValidLimits(128, 30) && NativeGcSchedule.ValidLimits(2048, 600),
            "both legacy configuration boundaries remain readable");
        Expect(!NativeGcSchedule.ValidLimits(127, 60) && !NativeGcSchedule.ValidLimits(2049, 60) &&
               !NativeGcSchedule.ValidLimits(512, 29) && !NativeGcSchedule.ValidLimits(512, 601) &&
               !NativeGcSchedule.ValidLimits(double.NaN, 60) && !NativeGcSchedule.ValidLimits(512, double.PositiveInfinity),
            "invalid settings retain native behavior");

        var gc = new NativeGcSchedule(2048, 600);
        GcDecision Step(double used, double now, double threshold = 1024, int count = 1,
            bool playing = true, bool opaque = false) => gc.Evaluate(used, threshold, now, count, playing, opaque);
        Expect(gc.ExtraMiB == 512 && gc.WaitSeconds == 60, "persisted settings are capped");
        Expect(Step(1024, 0) == GcDecision.Native && Step(1025, 0, playing: false) == GcDecision.Native && !gc.Pending,
            "no request below or at threshold, or in menus");
        Expect(Step(1536, 1) == GcDecision.HeapLimit && !gc.Pending, "first-frame overshoot passes immediately");
        Expect(Step(1025, 2) == GcDecision.Defer && gc.Pending && gc.LimitMiB == 1536,
            "a gameplay request can wait above the native threshold");
        Expect(Step(1535, 61.99) == GcDecision.Defer && gc.RequestedAt == 2,
            "repeated requests do not move the start time");
        Expect(Step(1535, 62) == GcDecision.WaitLimit && !gc.Pending, "exact time limit releases");
        Expect(Step(1025, 65) == GcDecision.Defer && Step(1536, 66) == GcDecision.HeapLimit && !gc.Pending,
            "exact heap limit releases a pending request");
        Expect(Step(1127, 68, 1126.4) == GcDecision.Defer && gc.LimitMiB == 1536 &&
               Step(1537, 69, 1536) == GcDecision.HeapLimit, "native stutter increases cannot raise the total limit");
        Expect(Step(385, 70, 384) == GcDecision.Defer && gc.LimitMiB == 576 &&
               Step(576, 71, 400) == GcDecision.HeapLimit, "small heaps have a proportional cap that never slides up");
        Expect(Step(1025, 80) == GcDecision.Defer && Step(1030, 81, opaque: true) == GcDecision.SceneFade && !gc.Pending,
            "confirmed post-load black frame releases a waiting request");
        Expect(Step(1025, 82, opaque: true) == GcDecision.SceneFade && !gc.Pending,
            "an already safe transition needs no extra frame");
        Expect(Step(1025, 85) == GcDecision.Defer && Step(1030, 86, playing: false) == GcDecision.LeftGameplay && !gc.Pending,
            "leaving gameplay does not suppress the native branch");
        Expect(Step(1025, 90) == GcDecision.Defer && gc.Cancel() && !gc.Cancel() && !gc.Pending,
            "skipped native request clears a pending deadline exactly once");
        Expect(Step(1025, 91) == GcDecision.Defer && Step(555, 93) == GcDecision.Native && !gc.Pending,
            "a recovered heap ends the request");
        Expect(Step(1025, 100) == GcDecision.Defer && Step(1050, 165, count: 2) == GcDecision.Defer &&
               gc.RequestedAt == 165 && !gc.Continuing(1), "manual collection invalidates the old deadline even after rapid refill");
        gc.LowMemory(2);
        Expect(Step(1051, 166, count: 2) == GcDecision.LowMemory && !gc.Pending &&
               Step(1052, 167, count: 2) == GcDecision.LowMemory, "low-memory bypass lasts until a collection");
        Expect(Step(1052, 168, count: 3) == GcDecision.Defer, "new collection clears pressure bypass");
        Expect(Step(1052, 167, count: 3) == GcDecision.WaitLimit && !gc.Pending, "clock rollback cannot extend the wait");
        gc = new NativeGcSchedule(128, 30);
        Expect(Step(1025, 200) == GcDecision.Defer && gc.LimitMiB == 1152 && Step(1152, 201) == GcDecision.HeapLimit,
            "lower configured heap ceiling wins");
        Expect(Step(1025, 210) == GcDecision.Defer && Step(1025, 240) == GcDecision.WaitLimit,
            "shorter configured time limit wins");

        gc = new NativeGcSchedule(512, 60);
        GcDecision Sample(int mib, double used, double now, double threshold = 1024, int count = 5) =>
            gc.Evaluate(used, threshold, now, count, true, false, mib);
        Expect(Sample(512, 1536, 0) == GcDecision.HeapLimit && Sample(4096, 1536, 1) == GcDecision.HeapLimit,
            "control and unsupported sample sizes use production limits");
        Expect(Sample(2048, 576, 2, 384) == GcDecision.HeapLimit, "small heaps retain the proportional limit");
        Expect(Sample(2048, 1536, 3) == GcDecision.Defer && gc.LimitMiB == 3072 &&
               Sample(2048, 3072, 4) == GcDecision.HeapLimit, "large sample has a bounded 3 GiB total ceiling");
        Expect(Sample(2048, 1800, 5) == GcDecision.Defer && Sample(2048, 1800, 65) == GcDecision.WaitLimit,
            "the same wait cap applies to both samples");
        Expect(Sample(512, 1025, 70) == GcDecision.Defer && Sample(2048, 1536, 71) == GcDecision.HeapLimit,
            "changing sample cannot extend an older request");
        Expect(Sample(2048, 1800, 72) == GcDecision.Defer && Sample(0, 1800, 73) == GcDecision.HeapLimit,
            "production limits resume immediately after the sample");
        gc.LowMemory(5);
        Expect(Sample(2048, 1537, 74) == GcDecision.LowMemory && Sample(2048, 1537, 75, count: 6) == GcDecision.Defer,
            "large sample retains the native low-memory bypass");

        int availableMiB = 4096, reads = 0;
        int ReadMemory() { reads++; return availableMiB; }
        gc = new NativeGcSchedule(512, 60, ReadMemory);
        Expect(Step(1536, 100) == GcDecision.HeapLimit && Step(1025, 101) == GcDecision.Defer &&
               Step(1535, 102) == GcDecision.Defer && reads == 0, "no probe on initial overshoot or below the base ceiling");
        Expect(Step(1536, 103) == GcDecision.Defer && gc.LimitMiB == 2048 && gc.RequestedAt == 101 && reads == 1,
            "a pending request borrows up to 512 MiB at the base ceiling without moving its deadline");
        availableMiB = 2048;
        Expect(Step(1600, 103.99) == GcDecision.Defer && gc.BurstMiB == 512 && reads == 1 &&
               Step(1600, 104) == GcDecision.Defer && gc.BurstMiB == 256 && reads == 2,
            "pressure checks are throttled and a falling surplus shrinks the active grant");
        availableMiB = 8192;
        Expect(Step(1650, 105) == GcDecision.Defer && gc.BurstMiB == 256,
            "the same request cannot grow again after a shrink");
        availableMiB = 1400;
        Expect(Step(1650, 106) == GcDecision.HeapLimit && gc.BurstMiB == 0 && !gc.Pending,
            "low physical or commit headroom withdraws a running grant");
        foreach (var (free, burst) in new[] { (-1, 0), (2047, 0), (2048, 128), (2560, 256), (3072, 384), (3584, 512) })
        {
            availableMiB = free;
            Expect(Step(1025, 110) == GcDecision.Defer &&
                   Step(1536, 111) == (burst == 0 ? GcDecision.HeapLimit : GcDecision.Defer) &&
                   gc.BurstMiB == burst && (burst == 0 || Step(1536 + burst, 112) == GcDecision.HeapLimit),
                $"available {free} MiB grants exactly {burst} MiB, including telemetry failure and exact ceilings");
        }
        Expect(Step(1025, 120) == GcDecision.Defer && Step(1536, 179) == GcDecision.Defer &&
               Step(1600, 180) == GcDecision.WaitLimit, "a late grant cannot extend the 60 second wait");
        Expect(Step(1025, 200) == GcDecision.Defer && Step(1536, 201) == GcDecision.Defer &&
               Step(1550, 202, opaque: true) == GcDecision.SceneFade, "opaque fade takes precedence over a grant");
        Expect(Step(1025, 210) == GcDecision.Defer && Step(1536, 211) == GcDecision.Defer &&
               gc.Evaluate(1550, 1024, 212, 1, true, false, transitioning: true) == GcDecision.HeapLimit,
            "a transition removes the adaptive allowance");
        Expect(Step(1025, 220) == GcDecision.Defer && Step(1536, 221) == GcDecision.Defer &&
               Step(1536, 222, count: 2) == GcDecision.HeapLimit && gc.BurstMiB == 0,
            "manual GC clears the previous grant even after rapid refill");
        Expect(Step(1025, 230) == GcDecision.Defer && Step(1536, 231) == GcDecision.Defer,
            "a new request may grow independently");
        gc.LowMemory(1);
        Expect(Step(1600, 231.01) == GcDecision.LowMemory, "low-memory notification bypasses even the probe interval");
        reads = 0;
        Expect(Sample(512, 1025, 240) == GcDecision.Defer && Sample(512, 1536, 241) == GcDecision.HeapLimit &&
               Sample(2048, 1500, 242) == GcDecision.Defer && Sample(0, 1536, 243) == GcDecision.HeapLimit && reads == 0,
            "fixed samples and their inherited requests never acquire an adaptive grant");
        Expect(Step(513, 250, 512) == GcDecision.Defer && Step(768, 251, 512) == GcDecision.HeapLimit && reads == 0,
            "smaller native heaps cannot borrow");
        gc = new NativeGcSchedule(256, 60, ReadMemory);
        Expect(Step(1025, 260) == GcDecision.Defer && Step(1280, 261) == GcDecision.HeapLimit && reads == 0,
            "a lower configured ceiling is respected even with ample memory");
        if (OperatingSystem.IsWindows())
            Expect(SilkConnect.NativeGcMemory.ReadAvailableMiB() >= 0, "Windows memory telemetry is readable");
    }),
    ("IndexedPath", Expect =>
    {
        static int Scan(string[] names, string path, out int visits)
        {
            visits = 0;
            var cursor = new IndexedPath(path.AsSpan());
            if (!cursor.Read() || cursor.HasNext) return -1;
            for (int i = 0; i < names.Length; i++)
            {
                visits++;
                if (cursor.MatchNext(names[i])) return i;
            }
            return -1;
        }
        // Model the old root selection only, counting the candidate and all prior roots visited by PathOf.
        static int Reference(string[] names, string path, out int visits)
        {
            visits = 0;
            for (int i = 0; i < names.Length; i++)
            {
                visits++;
                int ordinal = 0;
                for (int j = 0; j < i; j++) { visits++; if (names[j] == names[i]) ordinal++; }
                if ($"{names[i]}[{ordinal}]" == path) return i;
            }
            return -1;
        }
        string[] roots = { "Gate", "gate", "", "Gate", "Gate[old]", "$scene:Boss" };
        foreach (var key in new[] { "Gate[0]", "gate[0]", "[0]", "Gate[1]", "Gate[old][0]", "$scene:Boss[0]",
            "Gate[2]", "Gate[00]", "Gate[+0]", "Gate[ 0]", "Gate[-0]", "Gate[2147483648]", "Gate[]", "Gate[", "", "/", "Gate[0]/" })
            Expect(Scan(roots, key, out _) == Reference(roots, key, out _), $"canonical root matches original ordinal for '{key}'");
        (roots[1], roots[3]) = (roots[3], roots[1]);
        Expect(Scan(roots, "Gate[1]", out _) == 1, "a fresh lookup observes reordered roots");
        const string full = "$scene:Arena/Boss Scene[0]/Arm[old][+1]/[00]";
        Expect(IndexedPath.InScene(full, null).SequenceEqual(full.AsSpan()) && IndexedPath.InScene(full, "arena").IsEmpty &&
            IndexedPath.InScene(full, "Are").IsEmpty && IndexedPath.InScene("Boss Scene[0]", "Arena").IsEmpty,
            "active path stays literal and loader prefixes require an exact ordinal name and separator");
        var nested = new IndexedPath(IndexedPath.InScene(full, "Arena"));
        Expect(nested.Read() && nested.MatchNext("Boss Scene") && nested.Read() && !nested.MatchNext("Arm[old]") &&
            !nested.MatchNext("Other") && nested.MatchNext("Arm[old]") && nested.Read() && nested.MatchNext("") && !nested.HasNext,
            "children use last bracket, legacy integer parsing and independent equal-name counts");
        foreach (var key in new[] { "A[0]//B[0]", "A[0]/B[0]/", "A[0]/B[-1]", "A[0]/B[0]x", "A[0]/B", "A[0]/B[2147483648]" })
        {
            var invalid = new IndexedPath(key.AsSpan());
            Expect(invalid.Read() && invalid.HasNext && !invalid.Read(), $"malformed child rejected for '{key}'");
        }
        var names = Enumerable.Range(0, 256).Select(i => i % 2 == 0 ? "Other" : "Gate").ToArray();
        foreach (var key in new[] { "Gate[127]", "Gate[128]" })
        {
            int expected = Reference(names, key, out int before);
            int actual = Scan(names, key, out int after);
            Expect(expected == actual && after == names.Length && before == names.Length * (names.Length + 1) / 2,
                $"single pass for late hit or absent root '{key}'");
            if (!jsonMode && filter == "IndexedPath") Console.WriteLine($"{key}: {before} reference / {after} single-pass root visits.");
        }
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) Scan(names, "Gate[127]", out _);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Expect(allocated == 0, $"warm parsing and scanning of managed names allocates zero bytes (observed {allocated})");
    }),
    ("RoomReceiveQueue", Expect =>
    {
        var queue = new RoomReceiveQueue<int>();
        int generation = queue.Generation;
        queue.Enqueue(generation, 1, "snapshot", 100);
        queue.Enqueue(generation, 2, "baseline", 102);
        queue.Enqueue(generation, 3, "settlement", 103);
        Expect(queue.TryTake(0, 2, 120, 115, out var first) && (string)first.Packet == "snapshot" && first.EnqueuedAt == 100,
            "over-budget frame still starts the first delivery");
        Expect(!queue.TryTake(1, 2, 120, 115, out _) && queue.Count == 2, "deadline defers following deliveries intact");
        Expect(queue.TryTake(0, 1, 120, 130, out var second) && (string)second.Packet == "baseline" &&
            !queue.TryTake(1, 1, 120, 130, out _), "FIFO preserves snapshot-before-baseline and honors count limit");
        queue.Reset();
        queue.Enqueue(generation, 3, "old delayed settlement", 122);
        queue.Enqueue(queue.Generation, 4, "new member identity", 123);
        Expect(queue.Count == 1 && queue.TryTake(0, 2, 124, 130, out var member) && member.Kind == 4,
            "reconnect clears queued packets and rejects deferred delivery from the old generation");
    }),
    ("FrameFirstReceive", Expect =>
    {
        var q = new RoomReceiveQueue<int>();
        var key = new RoomReceiveQueue<int>.StateKey(2, "room", 7, 3, 9, 4, 42, 1, 10);
        q.Enqueue(q.Generation, 1, "baseline", 10);
        q.EnqueueState(q.Generation, 2, "old pose", 11, key, 1, 100);
        q.EnqueueState(q.Generation, 2, "latest pose", 12, key, 3, 100);
        q.EnqueueState(q.Generation, 2, "reordered pose", 13, key, 2, 100);
        Expect(q.Count == 2 && q.Coalesced == 1 && q.Skipped == 1, "burst keeps the newest revision without growing the state queue");
        Expect(!q.TryTake(0, 32, 14, 100, out _, allowReliable: false), "state cannot overtake its baseline when the reliable lane is capped");
        Expect(q.TryTake(0, 32, 14, 100, out var baseline) && (string)baseline.Packet == "baseline", "baseline is delivered first");
        Expect(q.TryTake(1, 32, 15, 100, out var pose) && (string)pose.Packet == "latest pose" && pose.FirstEnqueuedAt == 11 && pose.EnqueuedAt == 12,
            "coalescing preserves both latest and original wait timestamps");
        q.EnqueueState(q.Generation, 2, "expired", 20, key, 4, 5);
        Expect(q.TryTake(0, 32, 30, 100, out var expired) && expired.IsState && expired.ExpiresAt <= 30 && q.Skipped == 2,
            "expired state is identified for skipping and consumes bounded dequeue work");
        q.Reset();
        var otherLifecycle = new RoomReceiveQueue<int>.StateKey(2, "room", 7, 3, 9, 4, 42, 2, 10);
        q.EnqueueState(q.Generation, 2, "life1", 1, key, 100, 100);
        q.EnqueueState(q.Generation, 2, "life2", 2, otherLifecycle, 1, 100);
        Expect(q.Count == 2, "pool reuse never coalesces distinct entity lifecycles");
        q.Reset();
        q.EnqueueState(q.Generation, 2, "old", 0, key, 1, 100);
        q.EnqueueState(q.Generation, 2, "ready", 1, otherLifecycle, 1, 100);
        q.Enqueue(q.Generation, 1, "first", 2, 80);
        q.EnqueueState(q.Generation, 2, "new", 3, key, 2, 100);
        q.Enqueue(q.Generation, 1, "second", 4, 40);
        q.EnqueueState(q.Generation, 2, "latest", 5, key, 3, 100);
        Expect(q.TryTake(0, 32, 6, 100, out var ready, allowReliable: false) && (string)ready.Packet == "ready" &&
            !q.TryTake(1, 32, 6, 100, out _, allowReliable: false), "a refreshed head cannot block another ready lifecycle or bypass its own fence");
        Expect(q.OldestReliableWait(7) == 5 && q.ReliableBytes == 120 && q.PeakReliableCount == 2 && q.PeakReliableBytes == 120,
            "reliable high water and oldest wait exclude state work");
        Expect(q.TryTake(1, 32, 7, 100, out var first) && (string)first.Packet == "first" && q.ReliableBytes == 40 &&
            q.OldestReliableWait(7) == 3 && !q.TryTake(2, 32, 7, 100, out _, allowReliable: false), "updated state still requires the second prefix");
        Expect(q.TryTake(2, 32, 8, 100, out var second) && (string)second.Packet == "second" && q.ReliableBytes == 0 &&
            q.OldestReliableWait(8) == 0 && q.MaxReliableWait == 5 && q.DrainedReliable == 2 && q.DrainedReliableBytes == 120 &&
            q.PeakReliableBytes == 120, "reliable drain totals and peaks survive an empty queue");
        Expect(q.TryTake(3, 32, 8, 100, out var latest) && (string)latest.Packet == "latest" && latest.FirstEnqueuedAt == 0,
            "moving across fences keeps the first wait timestamp and newest sample");
        q.EnqueueState(q.Generation, 2, "a", 9, key, 4, 100);
        q.EnqueueState(q.Generation, 2, "b", 9, otherLifecycle, 2, 100);
        q.EnqueueState(q.Generation, 2, "a2", 10, key, 5, 100);
        Expect(q.TryTake(0, 32, 11, 100, out var sameFence) && (string)sameFence.Packet == "a2", "same-fence replacement keeps state order");
        q.Reset();
        q.Enqueue(q.Generation - 1, 1, "stale", 12, 999);
        Expect(q.Count == 0 && q.ReliableBytes == 0 && q.PeakReliableCount == 0 && q.PeakReliableBytes == 0 &&
            q.MaxReliableWait == 0 && q.DrainedReliable == 0 && q.DrainedReliableBytes == 0, "reconnect resets pressure metrics and rejects stale work");
        // A reliable burst keeps all settlements in order while the state lane
        // gets a turn after at most three reliable deliveries once its fence is met.
        q.EnqueueState(q.Generation, 2, "state", 1, key, 1, 1000000);
        for (int i = 0; i < 1000; i++) q.Enqueue(q.Generation, 1, i, 1);
        int expected = 0, stateIndex = -1, index = 0;
        while (q.TryTake(0, 32, 2, 100, out var item))
        {
            if (item.IsState) stateIndex = index;
            else if ((int)item.Packet != expected++) throw new InvalidOperationException("reliable settlement reordered/lost");
            index++;
        }
        Expect(expected == 1000 && stateIndex <= 3 && stateIndex >= 0, "all reliable events eventually apply and eligible state has a bounded turn");
        q.Reset();
        for (int i = 0; i < 10000; i++) q.EnqueueState(q.Generation, 2, "pose", i, key, (ulong)i, 100000);
        Expect(q.Count == 1 && q.Coalesced == 9999, "10000 realtime samples collapse to one latest state");
        q.Reset();
        for (int i = 0; i < 600; i++) q.EnqueueState(q.Generation, 2, "pose", 1,
            new RoomReceiveQueue<int>.StateKey(2, "room", 7, 3, 9, 4, (ulong)i, 1, 10), 1, 100);
        q.Enqueue(q.Generation, 1, "reliable after state capacity", 2);
        Expect(q.StateCount == 512 && q.ReliableCount == 1 && q.Skipped == 88, "bounded state capacity never drops reliable events");
        q.Reset();
        for (int i = 0; i < 100; i++) { q.EnqueueState(q.Generation, 2, "same", 1, key, 1, 100); q.TryTake(0, 32, 2, 100, out _); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++) { q.EnqueueState(q.Generation, 2, "same", 1, key, 1, 100); q.TryTake(0, 32, 2, 100, out _); }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect(allocated == 0, $"steady receive scheduling allocates zero bytes after warmup (observed {allocated})");
#if WITH_SSMP
        var budget = new RoomReceivePolicy.ReliableBudget();
        q.Reset();
        for (int i = 0; i < 4; i++) q.Enqueue(q.Generation, 1, i, 1);
        for (uint i = 1; i <= 12; i++) q.Enqueue(q.Generation, 3, new WorldAuxPacket { Kind = WorldAuxKind.StageState, Sequence = i }, 1);
        q.EnqueueState(q.Generation, 2, "eligible", 1, key, 1, 100);
        q.Enqueue(q.Generation, 3, new WorldAuxPacket { Kind = WorldAuxKind.Retire }, 1);
        for (int i = 0; i < 16; i++)
        {
            if (i == 4) Expect(!budget.TryTake(q, i, 32, 10, 10, out _), "auxiliary burst cannot exceed the shared drain deadline");
            Expect(budget.TryTake(q, i, 32, 2, 10, out var next) &&
                (i < 4 ? (int)next.Packet == i : ((WorldAuxPacket)next.Packet).Sequence == i - 3),
                "four regular and twelve auxiliary deliveries keep FIFO within the same frame");
        }
        Expect(budget.TryTake(q, 16, 32, 2, 10, out var eligible) && eligible.IsState &&
            !budget.TryTake(q, 17, 32, 2, 10, out _) && q.ReliableCount == 1,
            "the shared reliable cap defers retirement but still permits an eligible state");
        budget = default;
        for (int i = 0; i < 5; i++) q.Enqueue(q.Generation, 1, i, 1);
        q.EnqueueState(q.Generation, 2, "fenced", 1, key, 2, 100);
        q.Enqueue(q.Generation, 3, new WorldAuxPacket { Kind = WorldAuxKind.Spawn }, 1);
        Expect(budget.TryTake(q, 0, 32, 2, 10, out var retired) && retired.Packet is WorldAuxPacket { Kind: WorldAuxKind.Retire },
            "the next frame resumes at the deferred FIFO head");
        for (int i = 0; i < 4; i++) Expect(budget.TryTake(q, i + 1, 32, 2, 10, out var regular) && (int)regular.Packet == i,
            "auxiliary work does not consume the regular allowance");
        Expect(!budget.TryTake(q, 5, 32, 2, 10, out _) && q.ReliableCount == 2 && q.StateCount == 1,
            "neither an auxiliary event nor a fenced state can pass the fifth regular event");

        var incoming = new RoomReceiveQueue<RoomMessage>();
        long lifetime = Stopwatch.Frequency / 4;
        void QueueAux(WorldAuxPacket packet, long at) => RoomReceivePolicy.Enqueue(incoming, incoming.Generation,
            RoomMessage.WorldAuxiliary, packet, packet.Session, at);
        var spawn = new WorldAuxPacket { Kind = WorldAuxKind.Spawn, Session = new string('a', 32), Id = new string('1', 32),
            Sequence = 1, Scene = "test", Prefab = "effect", Source = 1, Visit = 1, Epoch = 1 };
        QueueAux(spawn, 1);
        long baseBytes = incoming.ReliableBytes;
        var sample = spawn.Copy(); sample.Kind = WorldAuxKind.Frame; sample.Sequence = 2;
        QueueAux(sample, lifetime);
        var refresh = sample.Copy(); refresh.Sequence++;
        QueueAux(refresh, lifetime + 1);
        var transient = sample.Copy(); transient.Id = new string('2', 32);
        QueueAux(transient, lifetime + 1);
        Expect(incoming.StateCount == 1 && incoming.Coalesced == 1 && incoming.PressureSkipped == 1 && incoming.Skipped == 1,
            "at one motion lifetime only new unscoped transient frame slots are throttled");
        var scoped = transient.Copy(); scoped.Scope = 1; scoped.Attempt = 1;
        var pickup = transient.Copy(); pickup.Item = "drop";
        var persistent = transient.Copy(); persistent.Id = new string('3', 32); persistent.Persistence = "persist";
        QueueAux(scoped, lifetime + 1); QueueAux(pickup, lifetime + 1); QueueAux(persistent, lifetime + 1);
        Expect(incoming.StateCount == 4 && incoming.PressureSkipped == 1 && incoming.ReliableBytes == baseBytes,
            "encounter and collectible updates remain eligible and do not inflate reliable bytes");
        var repair = spawn.Copy(); repair.Visual = "compressed repair"; repair.Sequence = 4;
        QueueAux(repair, lifetime + 1);
        Expect(repair.VisualBytes > 0 && incoming.ReliableBytes == 2 * baseBytes + repair.VisualBytes,
            "reliable auxiliary estimate includes the stored visual length");
        var grant = pickup.Copy(); grant.Kind = WorldAuxKind.Grant;
        var retire = repair.Copy(); retire.Kind = WorldAuxKind.Retire; retire.Sequence++;
        QueueAux(grant, lifetime + 1); QueueAux(retire, lifetime + 1);
        var checkpoint = new CombatPacket { Kind = CombatKind.WorldCheckpoint, NativeState = "checkpoint", Presentation = "edge" };
        RoomReceivePolicy.Enqueue(incoming, incoming.Generation, RoomMessage.Combat, checkpoint, "", lifetime + 1);
        Expect(incoming.ReliableCount == 5 && incoming.TryTake(0, 32, lifetime + 2, long.MaxValue, out var initial) &&
            initial.Packet == spawn, "repairs, grants, retirements and native checkpoints remain in the reliable FIFO under pressure");
        var recovered = transient.Copy(); recovered.Id = new string('4', 32);
        QueueAux(recovered, lifetime + 2);
        Expect(incoming.StateCount == 5 && incoming.PressureSkipped == 1, "fresh reliable head restores admission even before the FIFO empties");
        var facts = new object[] { repair, grant, retire, checkpoint };
        int factIndex = 0;
        while (incoming.TryTake(0, 32, lifetime + 3, long.MaxValue, out var work))
        {
            if (work.IsState) continue;
            Expect(work.Packet == facts[factIndex++], "critical facts keep their original order through pressure recovery");
            if (work.Packet == checkpoint) Expect(work.EstimatedBytes >= checkpoint.NativeBytes + checkpoint.PresentationBytes,
                "checkpoint estimate includes both encoded payloads");
        }
        Expect(factIndex == facts.Length && incoming.ReliableBytes == 0 && incoming.DrainedReliableBytes == incoming.PeakReliableBytes,
            "all critical facts drain and release their byte charges");
        incoming.Reset();
        Expect(incoming.PressureSkipped == 0, "pressure skips are connection-local");

        var motion = new CombatPacket { Kind = CombatKind.WorldPose, Session = "s", Visit = 7, Epoch = 4, Entity = 42, Revision = 10 };
        Expect(RoomReceivePolicy.TryState(1, motion, out var motionKey, out var seq, out var presence) && seq == 10 && !presence,
            "pure world motion is replaceable");
        motion.NativeState = "checkpoint";
        Expect(!RoomReceivePolicy.TryState(1, motion, out _, out _, out _), "native checkpoint remains reliable deferred work");
        motion.ClearNative(); motion.Presentation = "visual edge";
        Expect(!RoomReceivePolicy.TryState(1, motion, out _, out _, out _), "visual payload cannot be erased by motion-only state");
        var worldVisual = new CombatPacket { Kind = CombatKind.WorldVisual, Session = "s", Visit = 7, Epoch = 4, Entity = 42, Revision = 11, Presentation = "visual" };
        Expect(RoomReceivePolicy.TryState(1, worldVisual, out var worldVisualKey, out var visualSeq, out var visualPresence, out var isVisual) &&
            visualSeq == 11 && !visualPresence && isVisual && !worldVisualKey.Equals(motionKey),
            "WorldVisual coalesces independently from WorldPose without clogging reliable FIFO");
        var encMotion = new CombatPacket { Kind = CombatKind.EncounterPose, Session = "s", Visit = 7, Epoch = 4, EncounterId = 127, Attempt = 1, Entity = 1, Revision = 12 };
        var encVisual = new CombatPacket { Kind = CombatKind.EncounterPose, Session = "s", Visit = 7, Epoch = 4, EncounterId = 127, Attempt = 1, Entity = 1, Revision = 13, Presentation = "visual" };
        Expect(RoomReceivePolicy.TryState(1, encMotion, out var encMotionKey, out _, out _, out var encMotionVisual) && !encMotionVisual &&
            RoomReceivePolicy.TryState(1, encVisual, out var encVisualKey, out var encVisualSeq, out _, out var encVisualFlag) &&
            encVisualSeq == 13 && encVisualFlag && !encMotionKey.Equals(encVisualKey),
            "EncounterPose with presentation coalesces on a distinct visual stream from motion-only EncounterPose");
        motion.Kind = CombatKind.PlayerPresentation; motion.Attacker = 2; motion.AttackerConnection = 11;
        Expect(RoomReceivePolicy.TryState(1, motion, out var playerKey, out _, out _), "complete player animation can be replaced");
        motion.AttackerConnection = 12;
        RoomReceivePolicy.TryState(1, motion, out var reconnectedKey, out _, out _);
        Expect(!playerKey.Equals(reconnectedKey), "reconnected player animation has a new state identity");
        motion.Kind = CombatKind.WorldHit;
        Expect(!RoomReceivePolicy.TryState(1, motion, out _, out _, out _), "combat hits cannot expire or coalesce");
        Expect(RoomReceivePolicy.TryState(1, new PresencePacket { Session = "s", Player = 2, Connection = 11, Sequence = 99 }, out _, out var presenceSeq, out var isPresence) && isPresence && presenceSeq == 99,
            "presence uses its own freshness lifetime");
#endif
    }),
    ("PerformanceTraceRetention", Expect =>
    {
#if WITH_SSMP
        string path = System.IO.Path.GetTempFileName();
        try
        {
            SilkConnect.PerformanceTrace.Configure(true, 10000);
            SilkConnect.PerformanceTrace.MarkGc(10, 123);
            for (int i = 0; i < 100000; i++) SilkConnect.PerformanceTrace.BeginCombat().End();
            SilkConnect.PerformanceTrace.MarkGc(11, 456);
            SilkConnect.PerformanceTrace.BeginSync(39).End(always: true);
            Expect(SilkConnect.PerformanceTrace.Export(path, out _), "trace export succeeds after 100000 suppressed hot spans");
            var lines = System.IO.File.ReadAllLines(path);
            Expect(lines[0].Contains("firstEventId=1,") && lines.Any(line => line.StartsWith("event,1,0,") && line.EndsWith(",2,10,123")),
                "suppressed span IDs do not evict the first committed event");
            Expect(lines.Any(line => line.StartsWith("summary,3,100000,")), "summary still counts all suppressed spans");
            Expect(lines.Any(line => line.StartsWith("summary,39,1,")), "highest sync trace kind has complete accumulator and export storage");
        }
        finally { SilkConnect.PerformanceTrace.Configure(false, 100); System.IO.File.Delete(path); }
#endif
    }),
    ("WorldPoseCadence", Expect =>
    {
        var idle = (10f, 20f, 0f, 0f, 1f);
        var noisy = (10.01f, 20.01f, -.02f, .04f, 1f);
        Expect(!WorldPoseCadence.ShouldSend(noisy, idle, false, false), "quiet native jitter stays under the deadband");
        Expect(WorldPoseCadence.ShouldSend(noisy, idle, false, true), "periodic repair survives quiet suppression");
        Expect(WorldPoseCadence.ShouldSend(noisy, idle, true, false), "first sample bypasses the deadband");
        Expect(WorldPoseCadence.ShouldSend((10.04f, 20f, 0f, 0f, 1f), idle, false, false), "accumulated movement is measured from the last sent pose");
        var moving = (10.01f, 20f, 1f, 0f, 1f);
        Expect(WorldPoseCadence.ShouldSend(moving, idle, false, false) && WorldPoseCadence.ShouldSend(idle, moving, false, false),
            "movement and stopping are sent immediately");
        Expect(WorldPoseCadence.ShouldSend((10f, 20f, 0f, 0f, -1f), idle, false, false), "facing changes bypass the deadband");
    }),
    ("ModPackCompatibility", Expect =>
    {
        Expect(ModPackRules.AllowTravel(false, true, true, true), "offline travel stays native");
        Expect(ModPackRules.AllowTravel(true, false, false, false), "living member may travel");
        Expect(!ModPackRules.AllowTravel(true, true, false, false), "cocoon blocks travel");
        Expect(!ModPackRules.AllowTravel(true, false, true, false), "death spectator cannot travel");
        Expect(!ModPackRules.AllowTravel(true, false, false, true), "voluntary spectator cannot travel");
        Expect(ModPackRules.WakeHealthBar(true, 20, 15), "replica damage wakes bar");
        Expect(!ModPackRules.WakeHealthBar(false, 20, 15), "authority already has native hit");
        foreach (int hp in new[] { -1, 0, 20, 21 })
            Expect(!ModPackRules.WakeHealthBar(true, 20, hp), $"no damage cue at {hp}");
    }),
    ("RankingPush", Expect =>
    {
        var ranking = new DamageRanking();
        var host = new RankingPush();
        var guest = new RankingPush();
        Expect(host.TrySend(0, 500, 3, 7, changed: false, immediate: true), "initial baseline is immediate and starts the recipient timer");
        for (uint hit = 1; hit <= 80; hit++)
        {
            if (!ranking.Settle(new(12, 1, hit), "Host", 3, 0)) throw new InvalidOperationException("unique hit was not settled");
            if (host.TrySend(hit * 5, 500, 3, 7, changed: true, immediate: false))
                throw new InvalidOperationException("rapid hit bypassed ranking cadence");
        }
        Expect(ranking.Snapshot().Single().Damage == 240 && host.Pending, "rapid hits settle immediately while one cumulative send is pending");
        Expect(guest.TrySend(490, 500, 3, 7, changed: false, immediate: true), "late recipient receives the current tally immediately");
        Expect(host.TrySend(500, 500, 3, 7, changed: false, immediate: false) && !host.Pending, "trailing update sends even when hits stop");
        ranking.Settle(new(15, 2, 1), "Guest", 7, 0);
        Expect(!host.TrySend(501, 500, 3, 7, changed: true, immediate: false) &&
            !guest.TrySend(501, 500, 3, 7, changed: true, immediate: false), "per-recipient timers coalesce another hit");
        Expect(host.TrySend(502, 500, 3, 7, changed: false, immediate: true) &&
            guest.TrySend(502, 500, 3, 7, changed: false, immediate: true) && ranking.Snapshot().Sum(row => row.Damage) == 247,
            "terminal state delivers the cumulative tally immediately to both recipients");
        Expect(host.TrySend(503, 500, 3, 7, changed: false, immediate: true), "completion can immediately follow settlement");
        Expect(!host.TrySend(510, 500, 3, 7, changed: true, immediate: false) &&
            !host.TrySend(1010, 500, 4, 8, changed: false, immediate: false) && !host.Pending,
            "a new attempt or authority invalidates old pending work");
        Expect(!new RankingPush().TrySend(1010, 500, 4, 8, changed: false, immediate: false), "a new visit inherits no pending ranking");
    }),
    ("WorldReferenceLifetimes", Expect =>
    {
        var references = new WorldReferenceLifetimes();
        const string key = "$entity:501:7:9:1";
        Expect(!references.IsExpired(key, 501, 7), "unknown required dependency must block promotion");
        Expect(references.Observe(2, 9, 1, 1, EnemyLife.Alive), "accept live reference evidence");
        Expect(!references.IsExpired(key, 501, 7), "missing live object cannot be skipped");
        Expect(references.Observe(2, 9, 1, 2, EnemyLife.Retired), "accept authoritative retired pool checkout");
        Expect(references.IsExpired(key, 501, 7), "absent retired checkout resolves expired");
        Expect(references.IsExpired(key + "/child[0]", 501, 7), "retirement covers descendants of exact checkout");
        Expect(!references.IsExpired(key, 502, 7) && !references.IsExpired(key, 501, 8), "scope and attempt cannot share tombstones");
        Expect(!references.Observe(1, 9, 1, 100, EnemyLife.Alive), "old authority cannot erase retirement");
        Expect(!references.Observe(2, 9, 1, 1, EnemyLife.Alive), "reordered live snapshot cannot resurrect checkout");
        Expect(!references.Observe(3, 9, 1, 2, EnemyLife.Alive), "new authority cannot revive same ended lifecycle");
        Expect(references.Observe(3, 9, 2, 1, EnemyLife.Alive), "pool reuse has a new live lifecycle");
        Expect(references.IsExpired(key, 501, 7), "old reference never aliases reused live checkout");
        Expect(!references.IsExpired("$entity:501:7:9:2", 501, 7), "new live dependency remains mandatory");
        Expect(!references.IsExpired("$entity:501:7:9:3", 501, 7), "future lifecycle remains mandatory");
        Expect(!references.Observe(3, 9, 1, 500, EnemyLife.Retired), "stale lifecycle cannot retire new checkout");
        Expect(references.Observe(3, 10, 1, 1, EnemyLife.Dead), "death evidence needs no local prefab");
        Expect(references.IsExpired("$entity:501:7:10:1", 501, 7), "absent dead actor resolves expired");
        Expect(!references.IsExpired("$entity:501:7:9:0", 501, 7) && !references.IsExpired("$entity:501:7:9:bad", 501, 7), "invalid identities never resolve expired");
        references.Clear();
        Expect(!references.IsExpired(key, 501, 7), "scene/attempt reset clears all retirement authority");
    }),
    ("WorldSnapshotOrder", Expect =>
    {
        Expect(WorldSnapshotOrder.Accept(2, 3, 5, 1, 3, 5), "handoff installs identical HP revision with fresh native state");
        Expect(!WorldSnapshotOrder.Accept(2, 3, 5, 2, 3, 5), "same-epoch duplicate cannot rewind native state");
        Expect(!WorldSnapshotOrder.Accept(3, 3, 4, 2, 3, 5), "new authority cannot rewind HP publication");
        Expect(!WorldSnapshotOrder.Accept(2, 3, 4, 2, 3, 5), "same-epoch old revision rejected");
        Expect(WorldSnapshotOrder.Accept(2, 3, 6, 2, 3, 5), "new publication accepted");
        Expect(!WorldSnapshotOrder.Accept(1, 3, 99, 2, 3, 5), "old authority cannot reinstall any revision");
        Expect(!WorldSnapshotOrder.Accept(3, 2, 99, 2, 3, 5), "new epoch cannot resurrect old pool lifecycle");
        Expect(WorldSnapshotOrder.Accept(3, 4, 1, 2, 3, 5), "new checkout starts its own revision");
        Expect(!WorldSnapshotOrder.Accept(0, 1, 1, 0, 1, 0), "unadmitted epoch rejected");
    }),
    ("EncounterSceneView", Expect =>
    {
        Expect(!EncounterViewRules.CanObserve(false, 4, EncounterPhase.Fighting), "no scene baseline means no replica view");
        Expect(!EncounterViewRules.CanObserve(true, 0, EncounterPhase.Fighting), "idle encounter has no replica attempt");
        Expect(!EncounterViewRules.CanObserve(true, 4, EncounterPhase.Opening), "opening does not activate passive enemy replicas");
        Expect(EncounterViewRules.CanObserve(true, 4, EncounterPhase.Fighting), "scene visitor sees combat without local entry");
        Expect(EncounterViewRules.CanObserve(true, 4, EncounterPhase.Completed), "completed attempt remains visible to late visitors");
    }),
    ("EncounterEntryRules", Expect =>
    {
        // Auto-detection of Wave 1 self-waking entry actors (e.g., Bone_East_25, Hang_04, Bone_Steel_Servant).
        Expect(EncounterEntryRules.CanAutoDetectEntryActor(false, false, 1, true, false, true),
            "wave 1 active non-BattleSceneEnemy actor without trigger collider auto-detects as entry actor");
        Expect(!EncounterEntryRules.CanAutoDetectEntryActor(true, false, 1, true, false, true),
            "explicit EntryAlert controllers defer to catalog entry actor list");
        Expect(!EncounterEntryRules.CanAutoDetectEntryActor(false, true, 1, true, false, true),
            "trigger-started arenas never unfreeze wave 1 enemies before entry");
        Expect(!EncounterEntryRules.CanAutoDetectEntryActor(false, false, 3, true, false, true),
            "later waves (e.g., Dust_03 wave 3/5/7 or Hang_04_boss wave 8/14) never auto-detect");
        Expect(!EncounterEntryRules.CanAutoDetectEntryActor(false, false, 1, false, false, true),
            "inactive wave 1 enemies stay frozen");
        Expect(!EncounterEntryRules.CanAutoDetectEntryActor(false, false, 1, true, true, true),
            "BattleSceneEnemy-managed wave actors do not auto-detect");
        Expect(!EncounterEntryRules.CanAutoDetectEntryActor(false, false, 1, true, false, false),
            "ordinary wave 1 enemies without StartBattle or controller wake event stay frozen");

        // Pre-battle simulation isolation during remote active fights.
        Expect(EncounterEntryRules.AllowsPreBattleSimulation(true, 1, 0, false),
            "detected entry actor may wake locally before any active fight");
        Expect(!EncounterEntryRules.AllowsPreBattleSimulation(true, 1, 0, true),
            "late visitor freezes detected entry actor while remote fight is active");
        Expect(!EncounterEntryRules.AllowsPreBattleSimulation(true, 1, 1, false),
            "already applied wave transitions to authority simulation rules");
        Expect(!EncounterEntryRules.AllowsPreBattleSimulation(false, 1, 0, false),
            "non-entry actors remain frozen before admission");

        // Native StartBattle acceptance across Category A, explicit EntryAlert, and Category B controllers.
        Expect(!EncounterEntryRules.AcceptsNativeStartCall(false, false, false, false, true, false),
            "dead or transitioning hero never starts an encounter");
        Expect(EncounterEntryRules.AcceptsNativeStartCall(true, false, false, false, true, false),
            "scanned controller without own trigger collider or explicit EntryAlert accepts native StartBattle");
        Expect(!EncounterEntryRules.AcceptsNativeStartCall(true, false, true, false, true, false),
            "trigger-collider controller still requires local trigger contact or native OnTriggerEnter2D");
        Expect(EncounterEntryRules.AcceptsNativeStartCall(true, false, true, false, true, true),
            "trigger-collider controller accepts after verified local OnTriggerEnter2D");
        Expect(!EncounterEntryRules.AcceptsNativeStartCall(true, true, false, false, true, false),
            "explicit EntryAlert controller still requires its alert range or wake event");
        Expect(!EncounterEntryRules.AcceptsNativeStartCall(true, false, false, false, false, false),
            "manual non-scanned controller (e.g., Song_04) keeps strict native trigger verification");

        // Late-join admission covers triggers, 2+ gate bounds, detected alert ranges, and unenclosed arenas.
        Expect(!EncounterEntryRules.CanAdmitLateJoin(false, false, false, false),
            "remote visitor far outside arena is not prematurely admitted");
        Expect(EncounterEntryRules.CanAdmitLateJoin(false, false, true, false),
            "late visitor entering detected Wake Range is admitted");
        Expect(EncounterEntryRules.CanAdmitLateJoin(false, false, false, true),
            "late visitor approaching single-gate or gateless active/completed arena is admitted");

        // Gate enclosure distinguishes opposing horizontal/vertical gates from single-sided multi-collider gate clusters.
        Expect(!EncounterEntryRules.HasEnclosingHorizontalGates(3, 25.6f, 28.4f),
            "Dust_Chef 3-collider single-side gate (dx=2.8) is not misclassified as horizontal enclosure");
        Expect(!EncounterEntryRules.HasEnclosingHorizontalGates(4, 17.9f, 22.3f),
            "Bone_18 4-collider single-side gate (dx=4.4) is not misclassified as horizontal enclosure");
        Expect(!EncounterEntryRules.HasEnclosingHorizontalGates(2, 2.9f, 2.9f),
            "Ward_09 2-collider single gate (dx=0) is not misclassified as horizontal enclosure");
        Expect(EncounterEntryRules.HasEnclosingHorizontalGates(4, 39.3f, 76.4f),
            "Song_04 opposing left/right gates (dx=37.1) form a horizontal enclosure");
        Expect(EncounterEntryRules.IsInsideGateEnclosure(4, 39.3f, 76.4f, 5.4f, 5.4f, 56f, 6f),
            "hero between opposing horizontal gates is inside enclosure");
        Expect(!EncounterEntryRules.IsInsideGateEnclosure(4, 39.3f, 76.4f, 5.4f, 5.4f, 20f, 6f),
            "hero outside opposing horizontal gates is not inside enclosure");
        Expect(EncounterEntryRules.HasEnclosingVerticalGates(6, 14.4f, 15.7f, 74.6f, 91.5f),
            "Cog_10_Destroyed vertical shaft gates (dx=1.3, dy=16.8) form a vertical enclosure");
        Expect(EncounterEntryRules.IsInsideGateEnclosure(6, 14.4f, 15.7f, 74.6f, 91.5f, 15f, 80f),
            "hero inside vertical shaft gates is inside enclosure");
        Expect(!EncounterEntryRules.IsInsideGateEnclosure(6, 14.4f, 15.7f, 74.6f, 91.5f, 15f, 70f),
            "hero below vertical shaft gates is not inside enclosure");
        Expect(!EncounterEntryRules.IsOnArenaSideOfSingleGate(3, 25.6f, 28.4f, 43.1f, 21.5f),
            "Dust_Chef visitor on approach ledge outside gate is kept out until crossing the gate");
        Expect(EncounterEntryRules.IsOnArenaSideOfSingleGate(3, 25.6f, 28.4f, 43.1f, 38.0f),
            "Dust_Chef visitor on kitchen arena side of gate is eligible for late-join");
        Expect(EncounterEntryRules.IsOnArenaSideOfSingleGate(1, 143.8f, 143.8f, 137.6f, 133.0f),
            "Bone_East_25 visitor on arena side of right exit gate is eligible for late-join");
        Expect(!EncounterEntryRules.IsOnArenaSideOfSingleGate(1, 143.8f, 143.8f, 137.6f, 146.0f),
            "visitor past right exit gate is not treated as inside arena");
        Expect(EncounterEntryRules.IsOnArenaSideOfSingleGate(0, 0f, 0f, 34.6f, 30f),
            "gateless arena imposes no gate-side restriction");

        // Native BattleScene settlement must never skip EndBattle just because EnemyDeathEffects or BossOutcomeSync set the PD flag early.
        Expect(!EncounterEntryRules.IsNativeSettlementComplete(true, false, false, false, true, true, false),
            "pre-set defeat flag (e.g. Dust_Chef EDE or BossOutcomeSync) must NOT treat unended BattleScene as complete");
        Expect(!EncounterEntryRules.IsNativeSettlementComplete(true, true, true, false, true, true, false),
            "running EndBattle coroutine (during battleEndPause) is not complete until coroutine finishes");
        Expect(EncounterEntryRules.IsNativeSettlementComplete(true, true, true, true, true, true, false),
            "finished EndBattle coroutine with completion flag set completes settlement");
        Expect(!EncounterEntryRules.IsNativeSettlementComplete(true, true, true, false, false, false, true),
            "flagless BattleScene waits for running EndBattle coroutine to finish");
        Expect(!EncounterEntryRules.IsNativeSettlementComplete(true, true, true, true, false, false, false),
            "flagless BattleScene waits for gate colliders to disable");
        Expect(EncounterEntryRules.IsNativeSettlementComplete(true, true, true, true, false, false, true),
            "flagless BattleScene completes once EndBattle finishes and gates disable");
        Expect(EncounterEntryRules.IsNativeSettlementComplete(true, true, false, false, true, true, false),
            "already-completed native controller without active EndBattle reports complete");
    }),
#if WITH_SSMP
    ("WorldVisualHandoff", Expect =>
    {
        var ledger = new WorldAuxLedger();
        WorldAuxPacket Spawn(int id, ushort scope, ulong epoch, string item = "") => new()
        {
            Id = id.ToString("x32"), Kind = WorldAuxKind.Spawn, Source = 7, Scene = "arena", Scope = scope,
            Epoch = epoch, Sequence = 1, Prefab = "dust", Visual = "frame", Item = item
        };
        var old = Spawn(1, 0, 40);
        foreach (var packet in new[] { old, Spawn(2, 0, 40, "drop"), Spawn(3, 1, 40), Spawn(4, 0, 41) })
            Expect(ledger.TryPublish(packet, "arena", "boss", out _), "admit checkout");
        ledger.ExpireVisuals("arena", 0, 41);
        ledger.ExpireVisuals("arena", 0, 41);
        old.Epoch = 41;
        Expect(ledger.LiveVisuals == 2 && ledger.LiveDrops == 1 && ledger.LiveVisualBytes == 3 * old.VisualBytes &&
            ledger.RetiredCount == 1 && !ledger.TryPublish(old, "arena", "boss", out _) &&
            !ledger.Replay("arena", ("late", 3)).Any(p => p.Id == old.Id),
            "only prior-epoch transient effects expire; drops, other scopes and current frames survive");
        var duringReplay = new WorldAuxLedger();
        foreach (var packet in new[] { Spawn(5, 1, 40), Spawn(6, 1, 40) })
            Expect(duringReplay.TryPublish(packet, "arena", "boss", out _), "stage scoped visual");
        using var stream = duringReplay.Replay("arena", ("late", 3)).GetEnumerator();
        Expect(stream.MoveNext(), "replay resolves the first encounter");
        duringReplay.ExpireVisuals("arena", 1, 41);
        Expect(!stream.MoveNext(), "a promotion during replay cannot resend a retired sibling");
        Expect(ProjectileVisualRules.IsSilentReplica(false, true, false, true, 2f, attackGroup: true) &&
            !ProjectileVisualRules.IsSilentReplica(false, true, true, true, 2f, attackGroup: true) &&
            !ProjectileVisualRules.IsSilentReplica(false, true, false, true, .9f, attackGroup: true) &&
            !ProjectileVisualRules.RefreshesAttack(false, true, false) && ProjectileVisualRules.RefreshesAttack(false, true, true) &&
            ProjectileVisualRules.RefreshesAttack(true, false, false),
            "First Weaver slots require a hierarchy refresh; root-only poses cannot keep expired hitboxes live");
        Expect(ProjectileVisualRules.IsSilentReplica(true, true, false, true, 2f) &&
            !ProjectileVisualRules.IsSilentReplica(true, true, false, true, 1.1f),
            "silent replica attack expires, but not between solo repairs");
        Expect(!ProjectileVisualRules.IsSilentReplica(false, true, false, true, 3f) &&
            !ProjectileVisualRules.IsSilentReplica(true, false, false, true, 3f) &&
            !ProjectileVisualRules.IsSilentReplica(true, true, true, true, 3f) &&
            !ProjectileVisualRules.IsSilentReplica(true, true, false, false, 3f),
            "silence cannot retire authored, unfrozen, authoritative or terminal actors");
        Expect(ProjectileVisualRules.Allowed(true, false, 0, 2700, 255) && ProjectileVisualRules.Allowed(true, true, 1, 0, 0) &&
            !ProjectileVisualRules.Allowed(false, false, 0, 0, 255) && !ProjectileVisualRules.Allowed(true, false, 0, 0, 12) &&
            !ProjectileVisualRules.Allowed(true, false, 1, 0, 255) && !ProjectileVisualRules.Allowed(true, false, 0, 3600, 255),
            "ordinary attacks can rotate, not fade or override authored actors");
        Expect(!ProjectileVisualRules.Changed((3598, 255), (2, 255)) &&
            ProjectileVisualRules.Changed((3598, 255), (2700, 255)) && ProjectileVisualRules.Changed(null, (0, 255)),
            "launch and sudden turn send angles but wraparound jitter does not");
    }),
    ("WorldAuxCapacity", Expect =>
    {
        var server = new WorldAuxLedger();
        var client = new WorldAuxOrder();
        var template = new WorldAuxPacket { Kind = WorldAuxKind.Spawn, Session = new string('a', 32), Visit = 1,
            Scene = "arena", Prefab = "dust", Source = 7, Epoch = 1, Sequence = 1, Visual = "keyframe" };
        WorldAuxPacket Spawn(int index)
        {
            var packet = template.Copy(); packet.Id = index.ToString("x32"); return packet;
        }
        bool Publish(WorldAuxPacket packet) => server.TryPublish(packet, "arena", "source", out _);
        var first = Spawn(1);
        Expect(Publish(first) && client.Accept(first.Id, 1, 1, false) && server.LiveVisuals == 1 &&
            server.LiveVisualBytes == first.VisualBytes && first.HasVisual, "live visual is charged once");
        var frame = first.Copy(); frame.Kind = WorldAuxKind.Frame; frame.Sequence = 2; frame.Visual = "updated presentation";
        Expect(Publish(frame) && client.Accept(first.Id, 1, 2, false) && server.LiveVisualBytes == frame.VisualBytes,
            "replacement releases the previous compressed payload");
        var replay = server.Replay("arena", ("late", 3)).Single();
        Expect(replay.Kind == WorldAuxKind.Spawn && replay.Visual == frame.Visual && replay.Sequence == 2 &&
            !server.Replay("elsewhere", ("late", 3)).Any(), "late visitors receive the latest complete Spawn only in their scene");
        var stop = first.Copy(); stop.Kind = WorldAuxKind.Retire;
        Expect(!Publish(stop) && !client.Accept(stop.Id, 1, 1, true), "an old stop cannot retire newer state");
        stop.Sequence = 3; stop.SourceLife++;
        Expect(!Publish(stop), "a different source lifetime cannot replace or retire a checkout");
        stop.SourceLife--; stop.Epoch = 2; stop.Sequence = 1;
        Expect(server.TryPublish(stop, "arena", "source", out var sentStop) && !sentStop.HasVisual && stop.HasVisual &&
            client.Accept(first.Id, 2, 1, true), "a successor can retire an active checkout without retaining its visual");
        Expect(server.LiveVisuals == 0 && server.LiveVisualBytes == 0 && server.RetiredCount == 1 &&
            client.ActiveCount == 0 && client.TerminalCount == 1 && !server.Replay("arena", ("late", 3)).Any(),
            "retired checkouts leave only terminal proofs and are absent from replay");
        var successor = first.Copy(); successor.Epoch = 3;
        Expect(!Publish(frame) && !Publish(first) && !Publish(successor) && !client.Accept(first.Id, 1, 2, false) &&
            !client.Accept(first.Id, 3, 1, false), "late frames, repair Spawns and new authorities cannot revive an ended ID");

        for (int i = 2; i <= WorldAuxOrder.MaxVisualIds; i++)
        {
            var packet = Spawn(i);
            if (!Publish(packet) || !client.Accept(packet.Id, 1, 1, false)) throw new InvalidOperationException($"premature visual exhaustion at {i}");
            packet.Kind = WorldAuxKind.Retire; packet.Sequence++;
            if (!Publish(packet) || !client.Accept(packet.Id, 1, 2, true)) throw new InvalidOperationException($"missing terminal reservation at {i}");
        }
        Expect(server.RetiredCount == WorldAuxOrder.MaxVisualIds && server.RetiredCount > 2048 && client.TerminalCount == server.RetiredCount &&
            server.LiveVisualBytes == 0 && !Publish(Spawn(20000)) && server.VisualRefusals == 1,
            "compact terminal budget outlasts the old combined limit and refuses new effects at saturation");
        Expect(!Publish(successor) && server.VisualRefusals == 1 && !client.Accept(first.Id, 5, 1, false),
            "saturation does not evict the earliest stop proof");

        var drop = Spawn(20001); drop.Item = "item"; drop.PersistentDrop = true; drop.Persistence = "marker";
        Expect(Publish(drop) && server.LiveDrops == 1 && client.Accept(drop.Id, 1, 1, false), "visual pressure cannot consume a drop reservation");
        if (!server.TryGetDrop(drop.Id, out var owned)) throw new InvalidOperationException("missing stored drop");
        var audience = new HashSet<(string, int)> { ("host", 1), ("guest", 2) };
        Expect(server.TryGrant(owned, audience, out var grant) && grant.Valid && !grant.HasVisual && grant.Item == drop.Item &&
            grant.Persistence == drop.Persistence && grant.PersistentDrop && grant.Kind == WorldAuxKind.Grant && server.LiveVisualBytes == 0,
            "commit preserves reward data while releasing visual bytes at full visual pressure");
        client.CommitGrant(drop.Id);
        Expect(!server.TryGrant(owned, audience, out _) && !Publish(drop) && !client.Accept(drop.Id, 9, 1, false) &&
            server.LiveDrops == 0 && server.GrantCount == 1, "duplicate claims and an authority change cannot reopen a grant");
        Expect(!server.Acknowledge(drop.Id, ("guest", 1)) && !server.Acknowledge(drop.Id, ("late", 2)) &&
            server.Acknowledge(drop.Id, ("host", 1)) && !server.Acknowledge(drop.Id, ("host", 1)),
            "receipts are restricted to the original session and slot, once per recipient");
        server.ClearScene("arena"); client.Clear();
        Expect(server.RetiredCount == 0 && server.GrantCount == 1 && server.Replay("other", ("guest", 2)).Single().Id == drop.Id &&
            !server.Replay("other", ("host", 1)).Any() && !server.Replay("arena", ("late", 2)).Any(),
            "scene cleanup preserves only eligible unacknowledged reward deliveries");
        client.CommitGrant(drop.Id);
        Expect(!client.Accept(drop.Id, 10, 1, false) && server.Acknowledge(drop.Id, ("guest", 2)) &&
            !server.Replay("other", ("guest", 2)).Any() && !Publish(drop) && server.GrantCount == 1,
            "replay before Spawn and final receipt both preserve the committed ID");
        Expect(Publish(first) && client.Accept(first.Id, 1, 1, false), "a vacated scene and a new visit release visual history");
        var elsewhere = Spawn(20002);
        Expect(server.TryPublish(elsewhere, "other", "source", out _), "a second scene can hold its own active checkout");
        server.ClearScene("arena");
        Expect(server.LiveVisuals == 1 && server.LiveVisualBytes == elsewhere.VisualBytes &&
            server.Replay("other", ("guest", 2)).Single().Id == elsewhere.Id, "scene cleanup is isolated");
        server.Clear();
        Expect(server.GrantCount == 0 && server.LiveVisualBytes == 0 && server.VisualRefusals == 0 && Publish(drop),
            "room shutdown clears all grants and counters");
        for (int i = 1; i <= WorldAuxOrder.MaxLiveVisuals; i++)
            if (!Publish(Spawn(i))) throw new InvalidOperationException($"live capacity exhausted at {i}");
        Expect(!Publish(Spawn(20003)) && Publish(frame) && Publish(stop) && Publish(Spawn(20003)),
            "a full live table still accepts updates and retires, immediately freeing an active slot");
        for (int i = 1; i < WorldAuxOrder.MaxDropIds; i++)
        {
            var collectible = Spawn(30000 + i); collectible.Persistence = "native";
            if (!Publish(collectible)) throw new InvalidOperationException($"drop capacity exhausted at {i}");
        }
        var overflow = Spawn(50000); overflow.Item = "overflow";
        Expect(!Publish(overflow) && server.DropRefusals == 1 && server.TryGetDrop(drop.Id, out var reserved) &&
            server.TryGrant(reserved, new() { ("guest", 2) }, out _), "even a full drop ledger can commit an admitted reward");
    }),
#endif
    ("StageStateCache", Expect =>
    {
        var cache = new StageStateCache<int>();
        for (int i = 0; i < StageStateCache<int>.PerSceneCapacity; i++)
            Expect(cache.Store("Memory_Coral_Tower", $"Node[{i}]", 1, i), $"accepts stage state {i} within per-scene budget");
        Expect(!cache.Store("Memory_Coral_Tower", "OverflowNode", 1, 999),
            "per-scene budget caps unbounded growth in a single scene");
        Expect(cache.Store("Memory_Coral_Tower", "Node[0]", 1, 777),
            "updating an existing stage key succeeds even when the scene is at capacity");
        Expect(cache.Store("Bone_East_08", "Song Golem Floor[0]", 3, 42) && cache.CountForScene("Bone_East_08") == 1,
            "a full Boss arena never starves stage states in another scene");
        Expect(cache.ClearScene("Memory_Coral_Tower") && cache.CountForScene("Memory_Coral_Tower") == 0 &&
            cache.CountForScene("Bone_East_08") == 1,
            "vacating a scene clears only that scene's stale stage states for clean retries");
        cache.Clear();
        for (int s = 0; s < StageStateCache<int>.MaxScenes; s++)
            Expect(cache.Store($"Scene_{s}", "Obj", 1, s), $"tracks scene {s} within max scene cap");
        Expect(!cache.Store("Scene_Overflow", "Obj", 1, 0), "max scene cap prevents unbounded cross-scene growth");
    }),
    ("Nameplate", Expect =>
    {
        int index = 0;
        Expect(NameplateRules.ReadScalar("𠮷A", ref index) == 0x20bb7 && index == 1, "one supplementary glyph, not two surrogates");
        index = 0;
        Expect(NameplateRules.ReadScalar("\ud800木", ref index) == -1 && index == 0, "ignore malformed surrogate only");
        Expect(NameplateRules.ReadScalar("□", ref index) == 0x25a1, "literal square stays a real character");
        foreach (var name in new[] { "樱羽艾玛", "さくらの騎士", "Sora桜", "𠮷", "カナ", "ｻｸﾗ", "\ud800木" })
            Expect(NameplateRules.NeedsCjkPreset(name), "CJK name: " + name);
        foreach (var name in new[] { "Knight", "STARA", "", "123", "🌸", "\ud800" })
            Expect(!NameplateRules.NeedsCjkPreset(name), "default name: " + name);
    }),
    ("CutsceneVisibility", Expect =>
    {
        bool Hide(bool unavailable = false, bool sequence = false, bool cutscene = false, bool movement = false,
            bool locked = false, bool pause = false, bool replaced = false, bool toolActor = false) =>
            CutsceneVisibilityRules.ShouldHide(unavailable, sequence, cutscene, movement, locked, pause, replaced, toolActor);
        Expect(Hide(sequence: true) && Hide(cutscene: true) && Hide(movement: true), "native and authored sequences hide peers");
        Expect(Hide(locked: true, pause: true) && Hide(locked: true, replaced: true), "local cinematic control hides peers");
        Expect(!Hide(locked: true, replaced: true, toolActor: true), "Linecaster/tool renderer swaps keep teammates visible");
        Expect(Hide(locked: true, pause: true, replaced: true, toolActor: true) && Hide(cutscene: true, toolActor: true),
            "true cutscenes and pause locks still hide peers even if a tool actor is active");
        Expect(!Hide() && !Hide(locked: true) && !Hide(pause: true) && !Hide(replaced: true), "ordinary gameplay and isolated locks leave peers visible");
        Expect(!Hide(unavailable: true, sequence: true, cutscene: true, movement: true), "rescue and spectating retain their own visibility policy");
    }),
    ("ServerSendBudget", Expect =>
    {
        int used = 0;
        long resetAt = 0;
        const long window = 1000;
        Expect(ServerSendBudget.TryConsume(ref used, ref resetAt, 100, window, 30000) && used == 30000 && resetAt == 1100,
            "first packet consumes budget in a fresh window");
        Expect(!ServerSendBudget.TryConsume(ref used, ref resetAt, 200, window, 25000) && used == 30000,
            "second packet exceeding 48KB defers to the next window");
        Expect(ServerSendBudget.TryConsume(ref used, ref resetAt, 1100, window, 55000) && used == 55000,
            "fresh window allows a single large packet up to the 65KB SSMP cap");
        Expect(!ServerSendBudget.TryConsume(ref used, ref resetAt, 1200, window, 100),
            "subsequent packets defer after a single oversized-window packet");
        ServerSendBudget.MarkWindowFull(ref used, ref resetAt, 1300, window);
        Expect(!ServerSendBudget.TryConsume(ref used, ref resetAt, 1400, window, 100) && resetAt == 2300,
            "SSMP addon overflow marks the window full until the next tick");
        Expect(ServerSendBudget.RequiresChunk(65536) && !ServerSendBudget.RequiresChunk(65535),
            "chunk threshold matches SSMP 65535-byte limit");
        Expect(ServerSendBudget.IsAddonOverflow(new InvalidOperationException("Addon packet data size (65636 bytes) exceeds the 65535 bytes limit for normal updates.")) &&
            !ServerSendBudget.IsAddonOverflow(new InvalidOperationException("other")),
            "overflow classifier matches SSMP addon size exception");
    }),
    ("BossOutcomeRules", Expect =>
    {
        Expect(BossOutcomeRules.ShouldRelayAftermathEvent("Organ_01", BossOutcomeRules.PhantomFinale) &&
            BossOutcomeRules.GetSceneAftermathAction("Organ_01", BossOutcomeRules.PhantomFinale) == LocalAftermathAction.PhantomFinalParry &&
            !BossOutcomeRules.ShouldRelayAftermathEvent("Dust_09", BossOutcomeRules.PhantomFinale) &&
            BossOutcomeRules.GetSceneAftermathAction("Dust_09", BossOutcomeRules.PhantomFinale) == LocalAftermathAction.None &&
            !BossOutcomeRules.ShouldRelayAftermathEvent("Organ_01", "BATTLE END"),
            "Phantom hands off the final block only in Organ_01, never a global battle end");
        const string bellBeast = "$scene:Bone_05_boss/Boss Scene[0]/Bone Beast[0]";
        const string moorwing = "$scene:Greymoor_08_boss/Vampire Gnat Scene[0]/Vampire Gnat[0]";
        Expect(BossOutcomeRules.TryGetLocalCorpseAftermath("Bone_05", bellBeast, out var bellCompanion) && bellCompanion == null &&
            !BossOutcomeRules.TryGetLocalCorpseAftermath("Bone_05_boss", bellBeast, out _),
            "Bell Beast's additive actor resolves in its owning room");
        Expect(BossOutcomeRules.TryGetLocalCorpseAftermath("Greymoor_08", moorwing, out var moorCompanion) && moorCompanion == null &&
            !BossOutcomeRules.TryGetLocalCorpseAftermath("Bone_05", moorwing, out _),
            "Moorwing's additive actor resolves only in Greymoor_08");
        Expect(BossOutcomeRules.ShouldRelayAftermathEvent("Greymoor_08", "VAMPIRE GNAT END") &&
            !BossOutcomeRules.ShouldRelayAftermathEvent("Bone_05", "VAMPIRE GNAT END"),
            "Moorwing's gate fallback stays in Greymoor_08");
        // Clover_10 includes Dancer B cleanup.
        Expect(BossOutcomeRules.TryGetLocalCorpseAftermath("Clover_10", "Boss Scene[0]/Dancer Control[0]/Dancer A[0]", out var companion) &&
            companion == "Boss Scene[0]/Dancer Control[0]/Dancer B[0]",
            "Clover Dancers spawns local Corpse Green Prince and hides Dancer B");
        Expect(!BossOutcomeRules.IsSyncableDefeatFlag("UnlockedFastTravelTeleport") && BossOutcomeRules.IsSyncableDefeatFlag("defeatedMossMother"),
            "the Bell Eater NPC grants Beastling Call locally; only pure defeat flags propagate");
        Expect(BossOutcomeRules.GetCorpsePresentation("Shellwood_11b_Memory", "Boss Scene[0]/Flower Queen Boss[0]")?.MemoryVictory == true &&
            BossOutcomeRules.GetCorpsePresentation("Memory_Ant_Queen", "Boss Scene[0]/Hunter Queen Boss[0]")?.MemoryVictory == true &&
            BossOutcomeRules.GetCorpsePresentation("Memory_Ant_Queen", "Boss Scene[0]/Flower Queen Boss[0]") == null &&
            BossOutcomeRules.GetCorpsePresentation("Bone_05", bellBeast)?.MemoryVictory == false &&
            BossOutcomeRules.GetSceneAftermathAction("Memory_Coral_Tower", BossOutcomeRules.CoralKingSpearEndEvent) == LocalAftermathAction.None &&
            BossOutcomeRules.GetSceneAftermathAction("Memory_Coral_Tower", BossOutcomeRules.CoralKingExitEvent) == LocalAftermathAction.None,
            "only final memory outcomes can witness victory, never an unrelated corpse, attack or exit");
        Expect(BossOutcomeRules.TryGetLocalCorpseAftermath("Shellwood_11b_memory", "Boss Scene[0]/Flower Queen Boss[0]", out companion) && companion == null,
            "Flower Queen spawns local Corpse Flower Queen");
        Expect(BossOutcomeRules.TryGetLocalCorpseAftermath("Memory_Ant_Queen", "Boss Scene[0]/Hunter Queen Boss[0]", out companion) && companion == null,
            "Hunter Queen spawns local Corpse Hunter Queen");
        Expect(BossOutcomeRules.TryGetLocalCorpseAftermath("Song_Tower_01", "Boss Scene[0]/Lace Boss2 New[0]", out companion) && companion == null,
            "Lace (Tower) spawns local Corpse Lace2");
        Expect(!BossOutcomeRules.TryGetLocalCorpseAftermath("Bone_East_25", "Battle Scene[0]/Wave 1[0]/Bone Hunter Throw[0]", out _),
            "ordinary enemies do not spawn local Boss aftermath corpses");

        // Scene-scoped aftermath event relay and premature exit/silk-heart guards.
        Expect(!BossOutcomeRules.ShouldRelayAftermathEvent("Song_Tower_01", "SILK HEART APPEAR"),
            "Song_Tower_01 keeps SILK HEART APPEAR local to each player's Corpse Lace2 dialogue");
        Expect(BossOutcomeRules.ShouldRelayAftermathEvent("Ward_02", "SILK HEART APPEAR") &&
            BossOutcomeRules.GetSceneAftermathAction("Ward_02", "SILK HEART APPEAR") == LocalAftermathAction.WardConductorSilkHeart,
            "Ward_02 advances guest Boss Scene[Control] to Silk Heart");
        Expect(BossOutcomeRules.ShouldRelayAftermathEvent("Memory_Coral_Tower", "BOSS DEFEATED") &&
            BossOutcomeRules.GetSceneAftermathAction("Memory_Coral_Tower", "BOSS DEFEATED") == LocalAftermathAction.CoralKingHeartDeath,
            "Coral King triggers per-player Heart Death on guest");
        Expect(BossOutcomeRules.ShouldRelayAftermathEvent("Slab_10b", BossOutcomeRules.FirstWeaverSpireNpcEvent) &&
            !BossOutcomeRules.ShouldRelayAftermathEvent("Bone_05", BossOutcomeRules.FirstWeaverSpireNpcEvent) &&
            BossOutcomeRules.GetSceneAftermathAction("Slab_10b", BossOutcomeRules.FirstWeaverSpireNpcEvent) == LocalAftermathAction.FirstWeaverSpireNpc,
            "First Weaver SPIRE NPC ACTIVATE is scoped to Slab_10b");
        Expect(BossOutcomeRules.ShouldRelayAftermathEvent("Abyss_Cocoon", BossOutcomeRules.LostLaceDefeatedEvent) &&
            !BossOutcomeRules.ShouldRelayAftermathEvent("Song_Tower_01", BossOutcomeRules.LostLaceDefeatedEvent) &&
            BossOutcomeRules.GetSceneAftermathAction("Abyss_Cocoon", BossOutcomeRules.LostLaceDefeatedEvent) == LocalAftermathAction.LostLaceSuperjump,
            "Lost Lace LACE DEFEATED is scoped to Abyss_Cocoon and starts local Superjump finale");
        Expect(BossOutcomeRules.ShouldRelayAftermathEvent("Cradle_03", BossOutcomeRules.CradleClearEffectsEvent) &&
            BossOutcomeRules.GetSceneAftermathAction("Cradle_03", BossOutcomeRules.CradleClearEffectsEvent) == LocalAftermathAction.CradleDeathSequence,
            "Cradle_03 preserves local Silk Boss Death Type aftermath");
        Expect(!BossOutcomeRules.ShouldRelayAftermathEvent("Clover_10", "BOSS DEFEAT") &&
            !BossOutcomeRules.ShouldRelayAftermathEvent("Memory_Coral_Tower", BossOutcomeRules.CoralKingExitEvent),
            "memory exit events never yank teammates out before their own Heart Death completes");
    }),
    ("EncounterFrames", Expect =>
    {
        var frames = new EncounterFrames<string>();
        frames.Follow(4, 8);
        Expect(frames.Store(4, 8, 1, 700, "first"), "retain native checkpoint before authority departure");
        Expect(frames.Store(4, 8, 3, 5, "third"), "retain an out-of-order actor ID");
        Expect(frames.Store(4, 8, 2, 4, "second"), "per-actor sequence does not starve slower actor");
        Expect(!frames.Store(4, 8, 1, 699, "stale"), "reordered frame cannot replace a newer checkpoint");
        Expect(!frames.Store(4, 8, 1, 700, "duplicate"), "duplicate frame cannot replace checkpoint");
        frames.Follow(4, 9);
        Expect(frames.Snapshot().Select(frame => frame.Entity).SequenceEqual(new ulong[] { 1, 2, 3 }),
            "handoff retains all actors in entity order");
        Expect(frames.TryGet(1, out var retained) && retained.Epoch == 8 && retained.Data == "first" && !frames.TryGet(4, out _),
            "same-attempt lookup can inherit the previous epoch only for the requested actor");
        Expect(!frames.Store(4, 8, 4, 900, "old-owner"), "old authority cannot introduce new actor after handoff");
        Expect(frames.Store(4, 9, 1, 2, "promoted"), "new authority sequence may restart below old sequence");
        Expect(frames.TryGet(1, out var promoted) && promoted.Epoch == 9 && promoted.Data == "promoted", "successor replaces only its actor");
        Expect(frames.TryGet(2, out var other) && other.Epoch == 8 && other.Data == "second", "unsampled actor keeps its last known checkpoint");
        Expect(!frames.Store(3, 9, 1, 1000, "old-attempt"), "old attempt is rejected");
        frames.Follow(5, 10);
        Expect(!frames.TryGet(1, out _) && !frames.TryGet(2, out _) && !frames.Snapshot().Any(), "retry clears all prior attempt checkpoints");
        Expect(!frames.Store(4, 10, 1, 1000, "old-life"), "previous attempt cannot refill new attempt");
        Expect(!frames.Store(5, 10, 0, 1, "invalid"), "zero entity is rejected");
        Expect(!frames.Store(5, 10, 1, 0, "invalid"), "zero pose revision is rejected");
    }),
    ("NativeDamageWrites", Expect =>
    {
        var target = new object();
        var phase = new DamageObservation<object>();
        phase.Write(target, 13, -1000);
        Expect(phase.Applied == 13, "native overkill is capped before synchronous phase refill");
        var nonlethal = new DamageObservation<object>();
        nonlethal.Write(target, 13, -1000); nonlethal.Write(target, -1000, 1);
        Expect(nonlethal.Applied == 12, "nonlethal native clamp retains one HP");
        var redirects = new DamageObservation<object>();
        var redirected = new object();
        redirects.Write(redirected, 20, 17); redirects.Write(target, 10, 8);
        Expect(redirects.Applied == 5, "redirected native HP targets retain actual deduction");
        Expect(redirects.Debits().Contains((redirected, 20, 3)) && redirects.Debits().Contains((target, 10, 2)),
            "each written target carries its own debit and prior HP");
        var blocked = new DamageObservation<object>();
        Expect(blocked.Applied == 0, "native blocked hit has no HP write credit");
        blocked.Write(target, 20, 30);
        Expect(blocked.Applied == 0, "native healing is never ranked as damage");
    }),
    ("NativeBossAdmissionAndJournal", Expect =>
    {
        var whale = NativeBossCatalog.Definitions.Single(item => item.Encounter.Id == NativeBossCatalog.WhaleId);
        Expect(whale.ContainsSimulationObject(NativeBossCatalog.WhaleSimulation, NativeBossCatalog.WhaleHead) &&
            whale.ContainsSimulationObject(NativeBossCatalog.WhaleSimulation, NativeBossCatalog.WhaleRoot) &&
            !whale.ContainsSimulationObject(NativeBossCatalog.WhaleScene, NativeBossCatalog.WhaleHead) &&
            !whale.ContainsSimulationObject(NativeBossCatalog.WhaleSimulation, NativeBossCatalog.WhaleRoot + "Extra[0]") &&
            !whale.ContainsSimulationObject(NativeBossCatalog.WhaleSimulation, "Boss Scene[0]/Escape Scene[0]"),
            "queued authored health stays in the exact boss subtree even before the simulation root rebinds");
        Expect(whale.MatchesControllerObject(NativeBossCatalog.WhaleSimulation, NativeBossCatalog.WhaleHead) &&
            !whale.MatchesControllerObject(NativeBossCatalog.WhaleScene, NativeBossCatalog.WhaleHead) &&
            !whale.MatchesControllerObject(NativeBossCatalog.WhaleSimulation, NativeBossCatalog.WhaleRoot),
            "the independently bound controller uses the exact additive scene and path, separate from its simulation root");
        Expect(whale.MatchesLocalJournalKill(NativeBossCatalog.WhaleSimulation, NativeBossCatalog.WhaleHead,
            "Control", "Death Explode", "Blueblood Whale"), "the authored Blueblood Whale action records locally");

        var boss = new NativeBossDefinition(900, "Arena", "Root[0]/Controller[0]", "Opening and Ending", "Start", "Defeat", "",
            simulationScene: "Actors", simulationRoot: "Root[0]", controllerScene: "Actors",
            localJournalKill: ("Award", "Boss Record"));
        Expect(boss.MatchesControllerObject("Actors", "Root[0]/Controller[0]") &&
            !boss.MatchesControllerObject("Actors", "Root[0]/Controller[1]") &&
            !boss.MatchesControllerObject("Actors", "Root[0]/Controller[0]/Summon[0]"),
            "another boss reuses the rule without exempting nearby actors from freezing");
        Expect(boss.MatchesLocalJournalKill("Actors", "Root[0]/Controller[0]", "Opening and Ending", "Award", "Boss Record"),
            "another boss opts into the local award rule");
        Expect(!boss.MatchesLocalJournalKill("Arena", "Root[0]/Controller[0]", "Opening and Ending", "Award", "Boss Record") &&
            !boss.MatchesLocalJournalKill("Actors", "Root[0]/Controller[1]", "Opening and Ending", "Award", "Boss Record") &&
            !boss.MatchesLocalJournalKill("Actors", "Root[0]/Controller[0]", "Other FSM", "Award", "Boss Record") &&
            !boss.MatchesLocalJournalKill("Actors", "Root[0]/Controller[0]", "Opening and Ending", "Other State", "Boss Record") &&
            !boss.MatchesLocalJournalKill("Actors", "Root[0]/Controller[0]", "Opening and Ending", "Award", "Other Record"),
            "only the configured scene, object, FSM, state and record skip forwarding");
        var unconfigured = new NativeBossDefinition(901, "Arena", "Root[0]", "Control", "Start", "Defeat", "",
            terminalObservedState: "Award", playsLocalTerminalSequence: true);
        Expect(!unconfigured.MatchesLocalJournalKill("Arena", "Root[0]", "Control", "Award", "Boss Record"),
            "a local ending alone does not opt out of journal forwarding");
    }),
    ("NativeBossLifecycle", Expect =>
    {
        var definition = NativeBossCatalog.Definitions.Single(item => item.Encounter.Scene == "Cog_Dancers").Encounter;
        var ledger = new EncounterLedger(definition);
        var host = new SceneParticipant(1, 10, 1);
        var guest = new SceneParticipant(2, 20, 2);
        ledger.Enter(host); ledger.Enter(guest);
        Expect(ledger.Admit(guest, 0, 0) == EncounterAdmission.NewAuthority, "native entry elects guest despite host scene presence");
        ulong epoch = ledger.Epoch, attempt = ledger.Snapshot!.Attempt;
        Expect(ledger.Acknowledge(guest, epoch, attempt), "native objects prepared before authority ready");
        Expect(ledger.Publish(guest, epoch, new(attempt, 2, EncounterPhase.Fighting, 1, 0, new[] { 1 })), "terminal sentinel starts independently of actor HP");
        Expect(ledger.SettleDamage(new(20, 2, 1), "Guest", 100, 85), "native actor damage ranks without sentinel mutation");
        uint version = ledger.RankingRevision;
        Expect(!ledger.SettleDamage(new(20, 2, 1), "Guest", 100, 85) && ledger.RankingRevision == version, "replayed damage cannot advance ranking");
        Expect(ledger.Snapshot.Phase == EncounterPhase.Fighting && ledger.Snapshot.Hp[0] == 1, "actor phase damage cannot complete boss");
        Expect(ledger.Admit(host, epoch, attempt) == EncounterAdmission.Joined, "late visitor admitted independently");
        Expect(ledger.Leave(guest) && ledger.Ranking.Snapshot()[0].Damage == 15, "handoff preserves complete boss ranking");
        Expect(!ledger.Publish(guest, epoch, new(attempt, 3, EncounterPhase.Settling, 1, 0, new[] { 0 })), "old authority cannot terminate boss");
        Expect(!ledger.RotateUnreadyAuthority(), "a lone admitted native entrant cannot rotate");
        var third = new SceneParticipant(3, 30, 3);
        Expect(ledger.Enter(third) && !ledger.RotateUnreadyAuthority(), "a mere visitor cannot take over a stalled encounter");
        ulong stalledEpoch = ledger.Epoch;
        Expect(ledger.Admit(third, stalledEpoch, attempt) == EncounterAdmission.Joined && ledger.RotateUnreadyAuthority() &&
            ledger.Authority is { } rotated && rotated.Equals(third) && ledger.Snapshot!.Attempt == attempt &&
            !ledger.Acknowledge(host, stalledEpoch, attempt) && ledger.Ranking.Snapshot()[0].Damage == 15,
            "timeout promotes an admitted entrant, preserves the attempt and invalidates old readiness");
        Expect(ledger.Leave(third) && ledger.Acknowledge(host, ledger.Epoch, attempt) && !ledger.RotateUnreadyAuthority(),
            "successor waits for its ready barrier and then remains the authority");
        Expect(ledger.SettleDamage(new(10, 1, 2), "Host", 200, 180) && ledger.RankingRevision > version, "new phase HP retains prior credit and independent version");
        Expect(ledger.Publish(host, ledger.Epoch, new(attempt, 3, EncounterPhase.Settling, 1, 0, new[] { 0 })) &&
            ledger.Publish(host, ledger.Epoch, new(attempt, 4, EncounterPhase.Completed, 1, 0, new[] { 0 })), "authored terminal continuation settles once");
        Expect(!ledger.Publish(host, ledger.Epoch, new(attempt, 5, EncounterPhase.Fighting, 1, 0, new[] { 1 })), "completed native attempt cannot return to phase one");
        var order = new RankingOrder();
        Expect(order.Accept(500, 1, 8, 9) && order.Accept(501, 1, 1, 1), "controller ranking epochs are independent");
        Expect(!order.Accept(500, 1, 8, 9) && !order.Accept(500, 1, 7, 99), "ranking rejects duplicate and old authority");
        Expect(order.Accept(500, 2, 9, 1) && !order.Accept(500, 1, 10, 100), "new attempt rejects previous attempt ranking");
        var retry = new EncounterLedger(definition); retry.Enter(host); retry.Admit(host, 0, 0);
        ulong first = retry.Snapshot!.Attempt;
        retry.SettleDamage(new(10, 1, 1), "Host", 100, 90);
        retry.Withdraw(host, retry.Epoch, first); retry.Admit(host, retry.Epoch, 0);
        Expect(retry.Snapshot!.Attempt > first && retry.Ranking.Snapshot().Length == 0, "retry opens new attempt and clears ranking");
    }),
    ("NativeBossPresentation", Expect =>
    {
        var definition = NativeBossCatalog.Definitions.Single(item => item.HasAftermath).Encounter;
        var room = new EncounterLedger(definition);
        var guest = new SceneParticipant(2, 20, 2);
        var host = new SceneParticipant(1, 10, 1);
        room.Enter(guest);
        room.Enter(host);
        room.Admit(guest, 0, 0);
        ulong attempt = room.Snapshot!.Attempt;
        ulong epoch = room.Epoch;
        room.Admit(host, epoch, attempt);
        Expect(!room.AcceptBossPresentation(host, epoch, attempt, 1), "replica cannot publish the fake-death effect");
        Expect(!room.AcceptBossPresentation(guest, epoch, attempt, 1), "opening authority cannot publish a fighting milestone");
        room.Acknowledge(guest, epoch, attempt);
        room.Publish(guest, epoch, new(attempt, 2, EncounterPhase.Fighting, 1, 0, new[] { 1 }));
        Expect(!room.AcceptBossPresentation(guest, epoch, attempt, 3), "an unknown milestone is rejected");
        Expect(room.AcceptBossPresentation(guest, epoch, attempt, 1), "fake death is a live presentation");
        Expect(!room.AcceptBossPresentation(guest, epoch, attempt, 1), "fake death is presented once per attempt");
        Expect(room.Snapshot!.Phase == EncounterPhase.Fighting, "fake death does not complete the encounter");
        room.Leave(guest);
        room.Acknowledge(host, room.Epoch, attempt);
        Expect(!room.AcceptBossPresentation(guest, epoch, attempt, 2), "stale authority cannot publish after handoff");
        Expect(!room.AcceptBossPresentation(host, room.Epoch, attempt, 1), "handoff cannot replay a fake death in the same attempt");
        Expect(room.AcceptBossPresentation(host, room.Epoch, attempt, 2), "terminal knockdown can follow handoff");
        Expect(room.Snapshot!.Phase == EncounterPhase.Fighting, "terminal knockdown awaits the separate grant");
        room.Withdraw(host, room.Epoch, attempt);
        room.Admit(host, room.Epoch, 0);
        ulong retry = room.Snapshot!.Attempt;
        room.Acknowledge(host, room.Epoch, retry);
        room.Publish(host, room.Epoch, new(retry, 2, EncounterPhase.Fighting, 1, 0, new[] { 1 }));
        Expect(!room.AcceptBossPresentation(host, room.Epoch, attempt, 1), "previous attempt cannot publish into a retry");
        Expect(room.AcceptBossPresentation(host, room.Epoch, retry, 1), "new attempt can present fake death again");
    }),
    ("ScopedCombat", Expect =>
    {
        var a = new WorldCombatLedger(3);
        var b = new WorldCombatLedger(4);
        var host = new SceneParticipant(1, 10, 1);
        var guest = new SceneParticipant(2, 20, 2);
        WorldEntityState State(uint life, uint revision, EnemyLife phase = EnemyLife.Alive) =>
            new(0xc000000000000001, life, revision, "Bell(Clone)[0]", "Bell", true, 1, phase);
        a.FollowEncounter(guest, 2, 7, false);
        Expect(!a.Publish(guest, 2, State(1, 1)), "encounter object waits for its own ready barrier");
        a.FollowEncounter(guest, 2, 7, true);
        b.FollowEncounter(host, 2, 9, true);
        Expect(a.Publish(guest, 2, State(1, 1)) && b.Publish(host, 2, State(1, 1)), "same entity id is independent across controllers");
        Expect(!a.Publish(host, 2, State(1, 2)), "scene owner cannot publish guest-owned encounter objects");
        Expect(a.AcceptPose(guest, 2, State(1, 1).Id, 1, 50), "first encounter object pose");
        a.FollowEncounter(guest, 2, 7, true);
        Expect(!a.AcceptPose(guest, 2, State(1, 1).Id, 1, 49), "refreshing controller identity preserves pose ordering");
        a.FollowEncounter(host, 3, 7, false);
        Expect(a.Snapshot().Length == 1 && !a.Ready, "handoff preserves summon and projectile incarnations behind barrier");
        Expect(!a.Publish(guest, 2, State(1, 2)), "old encounter authority is rejected");
        a.FollowEncounter(host, 3, 7, true);
        Expect(a.AcceptPose(host, 3, State(1, 1).Id, 1, 1), "new authority starts a fresh pose stream");
        Expect(a.Publish(host, 3, State(1, 2, EnemyLife.Retired)), "pool retirement is retained");
        Expect(!a.Publish(host, 3, State(1, 3)), "old pool incarnation cannot resurrect");
        Expect(a.Publish(host, 3, State(2, 1)), "pool reuse creates a new incarnation");
        a.FollowEncounter(host, 4, 8, true);
        Expect(a.Snapshot().Length == 0 && a.Attempt == 8, "retry clears the previous independent encounter stream");
        Expect(b.Snapshot().Length == 1 && b.Attempt == 9, "retry cannot clear another controller");
    }),
    ("EncounterDamage", Expect =>
    {
        var prior = new EncounterSnapshot(1, 1, EncounterPhase.Fighting, 1, 0, new[] { 20, 20, -1 });
        var next = new EncounterSnapshot(1, 2, EncounterPhase.Fighting, 1, 0, new[] { 20, 15, -1 });
        Expect(!next.TryDamage(1, prior, out _, out _), "blocked actor cannot absorb another actor's environmental damage");
        Expect(next.TryDamage(2, prior, out int before, out int after) && before == 20 && after == 15, "credit only the named damaged actor");
        Expect(!next.TryDamage(0, prior, out _, out _) && !next.TryDamage(4, prior, out _, out _), "invalid actor has no fallback sum");
        Expect(!next.TryDamage(3, prior, out _, out _), "future wave is not credited");
        var retry = new EncounterSnapshot(2, 1, EncounterPhase.Fighting, 1, 0, new[] { 10, 10, -1 });
        Expect(!retry.TryDamage(2, prior, out _, out _), "retry cannot inherit previous-attempt credit");
        var terminal = new EncounterSnapshot(1, 3, EncounterPhase.Fighting, 1, 0, new[] { 20, 0, -1 });
        Expect(terminal.TryDamage(2, next, out before, out after) && before == 15 && after == 0, "last hit records only remaining health");
    }),
    ("PlayerAnimationCadence", Expect =>
    {
        var cadence = new PresentationCadence<(string Clip, uint Serial, float Fps, int Wrap, bool Playing, bool Enabled, int Animator)>();
        var idle = ("Idle", 1u, 12f, 1, true, true, 10);
        Expect(cadence.CanSample(0) && cadence.ShouldSend(idle, 0), "initial animation publishes immediately");
        Expect(!cadence.CanSample(.05), "sampling remains bounded to 10Hz");
        Expect(cadence.CanSample(.1) && !cadence.ShouldSend(idle, .1), "unchanged animation avoids JSON and packet");
        Expect(!cadence.ShouldSend(idle, .8) && cadence.ShouldSend(idle, .86), "idle repairs lost UDP state after 850ms");
        Expect(cadence.ShouldSend(("Idle", 2u, 12f, 1, true, true, 10), .9), "same clip restart keeps playback serial");
        Expect(cadence.ShouldSend(("Idle", 2u, 24f, 1, true, true, 10), 1), "speed changes publish");
        Expect(cadence.ShouldSend(("Idle", 2u, 24f, 0, true, true, 10), 1.1), "wrap changes publish");
        Expect(cadence.ShouldSend(("Idle", 2u, 24f, 0, false, true, 10), 1.2), "stop publishes");
        Expect(cadence.ShouldSend(("Idle", 2u, 24f, 0, false, false, 10), 1.3), "disable publishes");
        Expect(cadence.ShouldSend(("Idle", 2u, 24f, 0, false, false, 11), 1.4), "replacement animator publishes");
        cadence.Reset();
        Expect(cadence.CanSample(1.41) && cadence.ShouldSend(idle, 1.41), "connection visit and audience reset force a full frame");
        Expect(AnimationPlaybackRules.IsAdvancing(playing: true, paused: false, realtime: false, timeScale: 1f) &&
            !AnimationPlaybackRules.IsAdvancing(playing: true, paused: false, realtime: false, timeScale: 0f) &&
            AnimationPlaybackRules.IsAdvancing(playing: true, paused: false, realtime: true, timeScale: 0f) &&
            !AnimationPlaybackRules.IsAdvancing(playing: true, paused: true, realtime: true, timeScale: 1f),
            "animation advancement respects timeScale pause, animator pause, and realtime clocks");
        Expect(AnimationPlaybackRules.NormalizeTime(8f / 12f, 12, 7, 3, AnimationPlaybackRules.WrapOnce, playing: false) == 6f / 12f,
            "finished Once animation holds its final frame rather than wrapping to frame zero");
        Expect(AnimationPlaybackRules.Drift(5.2f / 4f, 4f / 4f, 4, 5, 0, AnimationPlaybackRules.WrapOnce, playing: false) == 0f &&
            Math.Abs(AnimationPlaybackRules.Drift(1f / 4f, 4f / 4f, 4, 5, 0, AnimationPlaybackRules.WrapOnce, playing: false) - 3f / 4f) < .0001f,
            "Once drift clamps finished frames without masking mid-clip lag");
        Expect(AnimationPlaybackRules.NormalizeTime(7f / 12f, 12, 7, 3, AnimationPlaybackRules.WrapLoopSection, playing: true) == 3f / 12f &&
            AnimationPlaybackRules.NormalizeTime(2f / 12f, 12, 7, 3, AnimationPlaybackRules.WrapLoopSection, playing: true) == 2f / 12f,
            "LoopSection phase correction folds the loop segment without disturbing the intro");
        Expect(Math.Abs(AnimationPlaybackRules.NormalizeTime(5.4f / 12f, 12, 4, 3, AnimationPlaybackRules.WrapLoopSection, playing: true) - 3.4f / 12f) < .0001f &&
            AnimationPlaybackRules.Drift(4.8f / 12f, 3.4f / 12f, 12, 4, 3, AnimationPlaybackRules.WrapLoopSection, playing: true) <= .5f / 12f + .0001f,
            "single-frame LoopSection holds stay on the final frame without drift resets");
        Expect(Math.Abs(AnimationPlaybackRules.Drift(6f / 12f, 3f / 12f, 12, 7, 3, AnimationPlaybackRules.WrapLoopSection, playing: true) - 1f / 12f) < .0001f,
            "LoopSection drift uses the loop segment period");
        Expect(Math.Abs(AnimationPlaybackRules.NormalizeTime(15f / 12f, 12, 6, 0, AnimationPlaybackRules.WrapLoop, playing: true) - 3f / 12f) < .0001f,
            "Loop phase normalization wraps into the clip frame count");
        Expect(Math.Abs(AnimationPlaybackRules.NormalizeTime(10.2f / 12f, 12, 4, 0, AnimationPlaybackRules.WrapPingPong, playing: true) - 4.2f / 12f) < .0001f &&
            Math.Abs(AnimationPlaybackRules.NormalizeTime(4.9f / 12f, 12, 4, 0, AnimationPlaybackRules.WrapPingPong, playing: false) - 2f / 12f) < .0001f &&
            Math.Abs(AnimationPlaybackRules.Drift(10.1f / 12f, 4.2f / 12f, 12, 4, 0, AnimationPlaybackRules.WrapPingPong, playing: true) - .1f / 12f) < .0001f,
            "PingPong normalizes both playing cycles and paused reflected frames");
        var overrideState = new PlayerAnimationState("Idle", 4, .2f, 12, 1, true, true, preferOverride: true);
        Expect(PlayerAnimationState.TryDecode(overrideState.Encode(), out var decodedOverride) && decodedOverride.PreferOverride &&
            decodedOverride.Clip == "Idle", "same-named override clips preserve override library resolution");
        var baseState = new PlayerAnimationState("Run", 5, .1f, 12, 1, true, true);
        Expect(PlayerAnimationState.TryDecode(baseState.Encode(), out var decodedBase) && !decodedBase.PreferOverride,
            "base-library clips remain on the base animation library path");
    }),
#if WITH_SSMP
    ("SsmpUpdateOverflow", SilkConnect.Tests.SsmpUpdateOverflowRules.Run),
    ("CombatPacketWire", SilkConnect.Tests.CombatPacketRules.Run),
    ("WorldPoseBatchReceive", SilkConnect.Tests.CombatPacketRules.WorldPoseBatchReceive),
    ("CombatTimingWindow", SilkConnect.Tests.CombatPacketRules.Timing),
#endif
    ("SkinTextureBudget", Expect =>
    {
        const long mib = SkinTextureBudget.MiB;
        var budget = new SkinTextureBudget(1024);
        Expect(budget.Limit == 1024 * mib && budget.IdleLimit == 128 * mib, "default total and idle caps");
        Expect(new SkinTextureBudget(256).IdleLimit == 64 * mib && new SkinTextureBudget(4096).Limit == 4096 * mib,
            "smaller budgets shrink idle storage and large limits use 64-bit bytes");
        long rgba = SkinTextureBudget.PixelBytes(8192, 8192, 4, 1);
        Expect(rgba == 256 * mib, "maximum non-readable RGBA32 atlas has one 256 MiB copy");
        Expect(SkinTextureBudget.PixelBytes(4096, 4096, 3, 1) == 48 * mib, "RGB24 uses three bytes per pixel");
        Expect(SkinTextureBudget.PixelBytes(5, 2, 1, 3) == 13, "odd Alpha8 mip dimensions clamp at one");
        Expect(SkinTextureBudget.PixelBytes(1, 8, 4, 2) == 48, "partial mip chains count only present levels");
        long peak = SkinTextureBudget.PeakBytes(8192, 8192, 8 * mib);
        Expect(peak == 520 * mib, "PNG buffer, decoded pixels and upload overlap");
        Expect(SkinTextureBudget.PeakBytes(4, 2, 5, 33, true) == 5 + 2 * 44 + 3 * 33,
            "readable theme includes the original RGB24 mip chain, raw backup and readable RGBA replacement");
        Expect(budget.Plan(1, 504 * mib, peak, 0) == SkinDecodeAdmission.Ready, "exact estimated peak fits");
        Expect(budget.Plan(1, 504 * mib + 1, peak, 0) == SkinDecodeAdmission.Decline,
            "bound textures and backups are never reclaimed to fit another byte");
        Expect(budget.Plan(1, 600 * mib, peak, 95 * mib) == SkinDecodeAdmission.Decline,
            "insufficient idle space leaves the idle cache intact");
        Expect(budget.Plan(1, 600 * mib, peak, 96 * mib) == SkinDecodeAdmission.Trim,
            "enough idle space requests eviction before decoding");
        budget.Released(1, 64 * mib);
        budget.Released(1, 32 * mib);
        Expect(budget.Releasing(1) == 96 * mib && budget.Plan(1, 504 * mib, peak, 0) == SkinDecodeAdmission.Wait,
            "scheduled destruction cannot fund a decode in the same frame");
        Expect(budget.Releasing(2) == 0 && budget.Plan(2, 504 * mib, peak, 0) == SkinDecodeAdmission.Ready,
            "decode can resume on the next frame");
        budget.Started(2);
        Expect(budget.Plan(2, 0, 1, 0) == SkinDecodeAdmission.Wait && budget.Plan(3, 0, 1, 0) == SkinDecodeAdmission.Ready,
            "local, remote and theme requests share one frame slot");
        Expect(budget.Plan(3, 0, SkinTextureBudget.PeakBytes(8192, 8192, 1, rgba), 0) == SkinDecodeAdmission.Decline,
            "a single oversized readable theme is declined before making a raw backup");

        object previous = new(), remote = new(), pending = new(), hud = new(), unused = new();
        var cache = new Dictionary<string, Dictionary<string, SkinAtlas<object>>>
        {
            ["old"] = new() { ["body"] = new(previous, 64, 1), ["cape"] = new(unused, 48, 5) },
            ["new"] = new() { ["body"] = new(pending, 64, 4), ["hud"] = new(hud, 32, 3), ["remote"] = new(remote, 64, 2) }
        };
        var pinned = new HashSet<object> { previous, remote, pending };
        var idle = SkinAtlas<object>.Idle(cache, pinned, out long idleBytes);
        Expect(idleBytes == 80 && idle.Count == 2 && idle[0].Key == "hud" && idle[1].Key == "cape",
            "LRU spans packs and excludes old sprite copies, remote bindings and pending atlases");
        cache["new"]["hud"].LastUse = 6;
        pinned.Remove(previous);
        idle = SkinAtlas<object>.Idle(cache, pinned, out idleBytes);
        Expect(idleBytes == 144 && idle[0].Atlas.Texture == previous && idle[1].Atlas.Texture == unused,
            "a completed hot swap frees the prior binding and a cache hit refreshes recency");
        pinned.UnionWith(new[] { previous, unused, hud });
        Expect(SkinAtlas<object>.Idle(cache, pinned, out idleBytes).Count == 0 && idleBytes == 0,
            "a fully pinned cache has no eviction candidates");

        byte[] payload = new byte[8193];
        new Random(17).NextBytes(payload);
        using var zipData = new System.IO.MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(zipData, System.IO.Compression.ZipArchiveMode.Create, true))
        using (var output = zip.CreateEntry("Knight/atlas0.png").Open()) output.Write(payload);
        zipData.Position = 0;
        using var source = new System.IO.Compression.ZipArchive(zipData);
        using var input = source.Entries[0].Open();
        Expect(SkinPackMetadata.ReadPngBuffer(input, source.Entries[0].Length, payload.Length)?.SequenceEqual(payload) == true,
            "bounded single-buffer read preserves every byte of the ZIP entry");
        using var changed = new System.IO.MemoryStream(payload);
        Expect(SkinPackMetadata.ReadPngBuffer(changed, payload.Length, payload.Length - 1) == null && changed.Position == 0,
            "a larger file is rejected before reading the payload");
        Expect(SkinPackMetadata.ReadPngBuffer(changed, payload.Length - 1, payload.Length) == null,
            "reject unexpected trailing bytes");
        changed.Position = 0;
        Expect(SkinPackMetadata.ReadPngBuffer(changed, payload.Length + 1, payload.Length + 1) == null,
            "a truncated file cannot produce a padded image");
    }),
    ("PresentationCapture", Expect =>
    {
        // Use distinct references with equal values to model pooled components.
        string first = new string('a', 2), second = new string('b', 2), replacement = new string('a', 2);
        var components = new List<object> { first, new object(), second, null! };
        var initial = PresentationComponents.Refresh(components, Array.Empty<string>());
        Expect(initial.Length == 2 && ReferenceEquals(initial[0], first) && ReferenceEquals(initial[1], second),
            "first binding preserves typed indices among unrelated components and missing scripts");
        components[1] = new object();
        Expect(ReferenceEquals(initial, PresentationComponents.Refresh(components, initial)),
            "an unrelated change reuses the same typed bindings");
        components[0] = replacement;
        var replaced = PresentationComponents.Refresh(components, initial);
        Expect(!ReferenceEquals(initial, replaced) && ReferenceEquals(replaced[0], replacement),
            "a new instance with the same value must replace the old binding");
        components.Reverse();
        var reordered = PresentationComponents.Refresh(components, replaced);
        Expect(ReferenceEquals(reordered[0], second) && ReferenceEquals(reordered[1], replacement),
            "same-count reordering updates the wire indices");
        components.Add(first);
        var extended = PresentationComponents.Refresh(components, reordered);
        Expect(extended.Length == 3 && ReferenceEquals(extended[2], first), "new component is appended in wire order");
        components.RemoveAt(components.Count - 1);
        var reduced = PresentationComponents.Refresh(components, extended);
        Expect(reduced.Length == 2 && ReferenceEquals(reduced[1], replacement), "removing a suffix releases old references");
        components.Clear();
        Expect(ReferenceEquals(PresentationComponents.Refresh(components, reduced), Array.Empty<string>()),
            "an emptied node retains no stale component references");
        components.Add(first);
        components.Add(second);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1024; i++) initial = PresentationComponents.Refresh(components, initial);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect(allocated == 0, $"stable managed component selection allocated {allocated} bytes over 1024 checks");

        int limit = PresentationCodec.MaximumBytes;
        string ascii = new string('a', limit);
        string mixed = new string('\u4e1d', limit / 3) + "a";
        string supplementary = string.Concat(Enumerable.Repeat("\U0001F9F5", limit / 4));
        Expect(ReferenceEquals(ascii, PresentationCodec.BoundNativeCheckpoint(ascii)), "exact ASCII byte limit is accepted");
        Expect(ReferenceEquals(mixed, PresentationCodec.BoundNativeCheckpoint(mixed)) &&
            PresentationCodec.Expand(PresentationCodec.Compress(mixed)) == mixed, "exact three-byte UTF-8 limit survives the codec");
        Expect(ReferenceEquals(supplementary, PresentationCodec.BoundNativeCheckpoint(supplementary)),
            "supplementary characters at the byte limit are accepted intact");
        Expect(PresentationCodec.BoundNativeCheckpoint("") == "", "an absent checkpoint stays absent");

        // Keep the original encoding path as a byte-for-byte and managed allocation reference.
        static byte[] ReferenceDeflate(string text)
        {
            byte[] input = System.Text.Encoding.UTF8.GetBytes(text);
            using var stream = new System.IO.MemoryStream();
            using (var zip = new System.IO.Compression.DeflateStream(stream, System.IO.Compression.CompressionLevel.Fastest, true))
                zip.Write(input, 0, input.Length);
            return stream.ToArray();
        }
        var random = new Random(65);
        string varied = new string(Enumerable.Range(0, limit).Select(_ => (char)random.Next(32, 127)).ToArray());
        byte[] retained = PresentationCodec.Compress(varied);
        foreach (string sample in new[] { supplementary, mixed, ascii, "[{}]", "\u4e1d" })
            Expect(PresentationCodec.Compress(sample).AsSpan().SequenceEqual(ReferenceDeflate(sample)),
                $"unchanged deflate bytes, including an exact write after pool reuse ({sample.Length} characters)");
        Expect(retained.AsSpan().SequenceEqual(ReferenceDeflate(varied)) && PresentationCodec.Expand(retained) == varied,
            "later compression cannot overwrite retained wire data");
        Expect(PresentationCodec.Compress("").Length == 0, "empty presentation has no deflate header");
        bool refused = false;
        try { PresentationCodec.Compress(mixed + "x"); } catch (ArgumentException) { refused = true; }
        Expect(refused, "reject a single extra UTF-8 byte before compression");
        bool malformed = false;
        try { PresentationCodec.Compress("\ud800"); } catch (System.Text.EncoderFallbackException) { malformed = true; }
        Expect(malformed, "unpaired surrogate cannot be silently replaced");
        const int encodes = 16;
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < encodes; i++) ReferenceDeflate(mixed);
        long originalBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < encodes; i++) PresentationCodec.Compress(mixed);
        long pooledBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        if (!jsonMode && filter == "PresentationCapture")
            Console.WriteLine($"{encodes} warm encodes, {limit} UTF-8 bytes each, allocated {originalBytes} reference / {pooledBytes} pooled bytes.");
        Expect(originalBytes - pooledBytes >= (long)encodes * limit / 2,
            $"warm encoding should save at least half the input size per call ({originalBytes} vs {pooledBytes} bytes)");
        string overflow = PresentationCodec.BoundNativeCheckpoint(mixed + "x");
        Expect(overflow == PresentationCodec.BoundNativeCheckpoint(ascii + "x") &&
            overflow == PresentationCodec.BoundNativeCheckpoint(supplementary + "x"),
            "one byte over the limit produces the same explicit failure regardless of character count");
        using var marker = JsonDocument.Parse(PresentationCodec.Expand(PresentationCodec.Compress(overflow)));
        Expect(marker.RootElement.GetArrayLength() == 1 &&
            marker.RootElement[0].GetProperty("unavailable").GetString()!.Contains("UTF-8"),
            "an oversized checkpoint round-trips as an unavailable marker that blocks promotion");
#if WITH_SSMP

        // Synthetic protocol-65 hierarchy. Keep Json.NET's original parser as the reference.
        const string rootNode = """{"p":"","active":true,"rootScale":[-1,1,1],"rootWorldScale":[1,1,1],"drillerAngle":359.9,"contact":[1],"colliders":[[3,0.1,0.2,1,2]],"damageAmounts":[2],"layer":8,"simulated":true}""";
        const string childNode = """{"p":"Beam[0]","parent":"","active":true,"position":[1,2,3],"rotation":[0,0,30],"scale":[1,1,1],"authoredFade":0.125,"render":[{"enabled":true,"color":[1,0.5,1,0.25]}],"animations":[{"clip":"Fire","time":0.75,"serial":3,"playing":true}],"particles":[{"playing":true,"emitting":true,"seed":4294967295}]}""";
        string hierarchy = "[" + rootNode + "," + string.Join(",", Enumerable.Range(0, 16)
            .Select(i => childNode.Replace("Beam[0]", $"Beam[{i}]"))) + "]";
        var expected = NodeArray.Parse(hierarchy);
        var decoded = PresentationCodec.DecodeNodes(hierarchy);
        Expect(decoded != null && Newtonsoft.Json.Linq.JToken.DeepEquals(expected, decoded),
            "snapshot fields, numeric types, contact and visual hierarchy match the original parser");
        Expect(decoded != null && !((Newtonsoft.Json.IJsonLineInfo)decoded[0]).HasLineInfo(),
            "presentation nodes carry no unused line annotations");
        foreach (string sample in new[] { "[]", "[null,42,{\"gone\":true}]", "[{\"active\":true,\"active\":false}]",
            "[{\"p\":\"\\u4e1d\\n\\\"\",\"futureField\":[1,2,3]}] /* tail */", "[{\"p\":\"" + new string('z', 5000) + "\"}]" })
            Expect(Newtonsoft.Json.Linq.JToken.DeepEquals(NodeArray.Parse(sample), PresentationCodec.DecodeNodes(sample)),
                $"compatible empty, mixed, duplicate, escaped, unknown and long tokens ({sample.Length} characters)");
        foreach (string invalid in new[] { "", "{}", "[{\"p\":", "[] []", "[] garbage", "[{}]".PadRight(limit + 1) })
            Expect(PresentationCodec.DecodeNodes(invalid) == null, $"reject invalid hierarchy ({invalid.Length} characters)");
        string full = "[" + string.Join(",", Enumerable.Repeat("{}", 256)) + "]";
        Expect(PresentationCodec.DecodeNodes(full.PadRight(limit))?.Count == 256 &&
            PresentationCodec.DecodeNodes(full[..^1] + ",{}]") == null, "keep exact character and node limits");
        Expect(Newtonsoft.Json.Linq.JToken.DeepEquals(expected, decoded), "reader reuse cannot mutate earlier snapshots");

        const int decodes = 32;
        long decodeStart = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < decodes; i++) NodeArray.Parse(hierarchy);
        long referenceBytes = GC.GetAllocatedBytesForCurrentThread() - decodeStart;
        decodeStart = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < decodes; i++) PresentationCodec.DecodeNodes(hierarchy);
        long decodedBytes = GC.GetAllocatedBytesForCurrentThread() - decodeStart;
        if (!jsonMode && filter == "PresentationCapture")
            Console.WriteLine($"{decodes} warm decodes, {expected.Count} nodes, {hierarchy.Length} characters each, allocated {referenceBytes} reference / {decodedBytes} optimized bytes.");
        Expect(decodedBytes < referenceBytes, $"warm decoding reduces managed allocations ({referenceBytes} vs {decodedBytes} bytes)");
#endif
    }),
    ("CombatFraming", Expect =>
    {
        var data = new byte[6000]; new Random(29).NextBytes(data);
        var stream = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");
        var parts = DatagramFragments.Split(data, stream, 1, 1200);
        Expect(parts.Length > 1 && parts.All(part => part.Length <= 1200), "bounded datagram fragments");
        Expect(parts[0].AsSpan(0, 32).SequenceEqual(Convert.FromHexString(
            "3246435333221100554477668899AABBCCDDEEFF010000000000060070170000")),
            "SCF2 preserves the 32-byte wire header including mixed-endian GUID bytes");
#if WITH_SSMP
        var packetType = SsmpFragmentPackets.PacketType;
        Expect(packetType.Module.ModuleVersionId == SsmpRuntimeIdentity.ModuleMvid, "verified SSMP 0.3.1 runtime");
        var fromBytes = packetType.GetConstructor(new[] { typeof(byte[]) })!;
        var toArray = packetType.GetMethod("ToArray")!;
        byte[] TransportBytes(object packet) => (byte[])toArray.Invoke(packet, null)!;
        var sent = new List<(SSMP.Networking.Packet.IPacket Packet, bool Reliable)>();
        Action<SSMP.Networking.Packet.IPacket, bool> capture = (packet, reliable) => sent.Add((packet, reliable));
        var sendPacket = capture.GetType().GetMethod("Invoke")!;
        SsmpFragmentPackets.Send(capture, sendPacket, parts, true);
        SsmpFragmentPackets.Send(capture, sendPacket, parts, false);
        Expect(sent.Count == 2 * parts.Length, "both reliability modes send all fragments");
        for (int i = 0; i < sent.Count; i++)
        {
            var part = parts[i % parts.Length];
            var wire = TransportBytes(sent[i].Packet);
            Expect(sent[i].Reliable == (i < parts.Length) && wire.AsSpan().SequenceEqual(part) &&
                wire.AsSpan().SequenceEqual(TransportBytes(fromBytes.Invoke(new object[] { part }))),
                $"SSMP fragment {i} preserves original bytes, length, order and reliability");
            wire[0] ^= 1;
            Expect(wire[0] != part[0] && sent[i].Packet.ReadBytes(part.Length).AsSpan().SequenceEqual(part),
                $"SSMP transport and retained fragment {i} own independent bytes and read cursors");
        }

        // Compare the two packet constructors with the same reflective dispatch and
        // real SSMP ToArray used by SendPacket. Excludes Split and the socket itself.
        int bytesSent = 0;
        Action<SSMP.Networking.Packet.IPacket, bool> sink = (packet, _) => bytesSent += TransportBytes(packet).Length;
        void SendWritable()
        {
            var ctorArgs = new object[1];
            object[] argsForSend = { null!, true };
            foreach (var part in parts)
            {
                ctorArgs[0] = part;
                argsForSend[0] = fromBytes.Invoke(ctorArgs);
                sendPacket.Invoke(sink, argsForSend);
            }
        }
        for (int i = 0; i < 16; i++) { SendWritable(); SsmpFragmentPackets.Send(sink, sendPacket, parts, true); }
        const int sends = 128;
        bytesSent = 0;
        long startBytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < sends; i++) SendWritable();
        long writableBytes = GC.GetAllocatedBytesForCurrentThread() - startBytes;
        int referenceSent = bytesSent;
        bytesSent = 0;
        startBytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < sends; i++) SsmpFragmentPackets.Send(sink, sendPacket, parts, true);
        long readOnlyBytes = GC.GetAllocatedBytesForCurrentThread() - startBytes;
        Expect(bytesSent == referenceSent && bytesSent == sends * parts.Sum(part => part.Length), "both paths deliver every byte");
        Expect(readOnlyBytes < writableBytes, $"SSMP fragment wrapping allocation decreases ({writableBytes} vs {readOnlyBytes})");
        if (!jsonMode && filter == "CombatFraming")
            Console.WriteLine($"{sends} x {parts.Length} SSMP fragments, {bytesSent} transport bytes, allocated {writableBytes} writable / {readOnlyBytes} read-only bytes.");
#endif
        var receiver = new DatagramFragments.Receiver();
        byte[]? complete = null;
        foreach (var part in parts.Reverse()) complete = receiver.Accept(part, part.Length, 0) ?? complete;
        Expect(complete != null && complete.SequenceEqual(data), "out of order reconstruction");
        Expect(parts.All(part => receiver.Accept(part, part.Length, .1) == null), "duplicate frame cannot replay");
        var missing = DatagramFragments.Split(data, stream, 2, 1200);
        foreach (var part in missing.Skip(1)) Expect(receiver.Accept(part, part.Length, .2) == null, "missing fragment cannot become a packet");
        var next = DatagramFragments.Split(data, stream, 3, 1200);
        complete = null;
        foreach (var part in next) complete = receiver.Accept(part, part.Length, .3) ?? complete;
        Expect(complete != null && complete.SequenceEqual(data), "lost frame does not corrupt next heartbeat");
        receiver.Accept(next[0], next[0].Length, 3);
        Expect(receiver.Pending == 1, "expired incomplete frame is released");
        var independent = new DatagramFragments.Receiver();
        Expect(independent.Accept(parts[0], parts[0].Length, 0) == null, "second connection has independent reassembly");
        var conflict = DatagramFragments.Split(data, stream, 4, 1200);
        receiver.Accept(conflict[0], conflict[0].Length, 3);
        var changed = (byte[])conflict[0].Clone(); changed[^1] ^= 1;
        receiver.Accept(changed, changed.Length, 3);
        Expect(conflict.All(part => receiver.Accept(part, part.Length, 3) == null), "conflicting duplicate poisons only its frame");
        Expect(!DatagramFragments.IsFragment(new byte[4], 4), "native small packet remains native");

        // Reuse a single socket buffer and vary the stride after two normal pieces.
        // Each earlier slice must still be comparable and recoverable after fallback.
        var mixed = DatagramFragments.Split(data, stream, 5, 1200);
        int width = 1200 - DatagramFragments.HeaderSize;
        Array.Resize(ref mixed[2], 1180); Array.Resize(ref mixed[3], 1220);
        Buffer.BlockCopy(data, 3 * width - 20, mixed[3], DatagramFragments.HeaderSize, width + 20);
        var socketBuffer = new byte[1400];
        complete = null;
        foreach (int index in new[] { 0, 1, 2, 0, 4, 3, 5 })
        {
            mixed[index].CopyTo(socketBuffer, 0);
            complete = receiver.Accept(socketBuffer, mixed[index].Length, 3.1) ?? complete;
            Array.Fill(socketBuffer, (byte)0xcc);
        }
        Expect(complete != null && complete.SequenceEqual(data), "uneven fragments survive duplicate, reordering and socket reuse");

        var maximum = new byte[DatagramFragments.MaximumFrame]; new Random(19).NextBytes(maximum);
        var many = DatagramFragments.Split(maximum, stream, 6, 732);
        complete = null;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = many.Length - 1; i >= 0; i--) complete = receiver.Accept(many[i], many[i].Length, 3.2) ?? complete;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect(many.Length == 94 && complete != null && complete.SequenceEqual(maximum), "maximum frame reconstructs tail first at minimum MTU");
        Expect(allocated < maximum.Length + 16384, $"maximum frame uses one output and bounded metadata (observed {allocated} bytes)");
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1024; i++) receiver.Accept(many[0], many[0].Length, 3.3);
        allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect(allocated == 0, $"warm duplicate checks allocate zero bytes (observed {allocated})");

        var pendingLimit = new DatagramFragments.Receiver();
        var small = new byte[1201];
        for (uint id = 1; id <= 32; id++)
        {
            var opening = DatagramFragments.Split(small, stream, id, 1200)[0];
            pendingLimit.Accept(opening, opening.Length, 0);
        }
        var extra = DatagramFragments.Split(small, stream, 33, 1200);
        var repeat = DatagramFragments.Split(small, stream, 1, 1200)[0];
        pendingLimit.Accept(repeat, repeat.Length, 2);
        pendingLimit.Accept(extra[0], extra[0].Length, 2);
        Expect(pendingLimit.Pending == 32 && pendingLimit.Accept(extra[1], extra[1].Length, 2) == null,
            "32 pending frames stay live at the exact deadline and prevent a 33rd admission");
        pendingLimit.Accept(extra[0], extra[0].Length, 2.01);
        Expect(pendingLimit.Pending == 1 && pendingLimit.Accept(extra[1], extra[1].Length, 2.01) != null,
            "pending expiry frees admission and duplicates never renew creation time");

        var history = new DatagramFragments.Receiver();
        int delivered = 0;
        for (uint id = 1; id <= 513; id++)
            foreach (var piece in DatagramFragments.Split(small, stream, id, 1200))
                if (history.Accept(piece, piece.Length, 0) != null) delivered++;
        history.Accept(repeat, repeat.Length, 2);
        Expect(delivered == 512 && history.Pending == 0, "completed history gates admission through the exact two-second deadline");
        history.Accept(repeat, repeat.Length, 2.01);
        Expect(history.Pending == 1, "expired history permits the same sequence again");
        string json = new string('x', 10000) + "\\u4e1d";
        string encoded = PresentationCodec.Encode(json);
        Expect(encoded.Length < json.Length && PresentationCodec.Decode(encoded) == json, "bounded presentation round trip");
        bool bounded = false;
        try { PresentationCodec.Encode(new string('x', 65537)); } catch (ArgumentException) { bounded = true; }
        Expect(bounded, "presentation expansion budget");
        var compressed = PresentationCodec.Compress(json);
        Expect(PresentationCodec.Expand(compressed) == json && compressed.Length < encoded.Length, "network carries compressed bytes without base64 expansion");
        byte[] oversized;
        using (var compressionBuffer = new System.IO.MemoryStream())
        { using (var zip = new System.IO.Compression.DeflateStream(compressionBuffer, System.IO.Compression.CompressionLevel.Fastest, true)) { var raw = new byte[65537]; zip.Write(raw, 0, raw.Length); } oversized = compressionBuffer.ToArray(); }
        bool expansionRefused = false;
        try { PresentationCodec.Expand(oversized); } catch (System.IO.InvalidDataException) { expansionRefused = true; }
        Expect(expansionRefused, "opaque relay still bounds decompression at consuming client");
    }),
    ("BoneReplicaState", Expect =>
    {
        var recovery = new BoneRecoveryState("Charge Antic", true, 11, 0, 2);
        Expect(BoneRecoveryState.TryDecode(recovery.Encode(), false, out var restored) && recovery.Equals(restored), "Goomba recovery round trip");
        Expect(!BoneRecoveryState.TryDecode(recovery.Encode(), true, out _), "reject another prefab's state");
        Expect(!BoneRecoveryState.TryDecode("bone/1:Charge|1|11|0|2", false, out _), "reject unsafe mid-action entry");
        Expect(!BoneRecoveryState.TryDecode("bone/1:Idle|0|32|0|2", true, out _), "reject invalid contact layer");
        var animation = new PlayerAnimationState("Run|Left", uint.MaxValue, .125f, 24, 2, true, false);
        Expect(PlayerAnimationState.TryDecode(animation.Encode(), out var decodedAnimation) &&
            decodedAnimation.Clip == animation.Clip && decodedAnimation.Serial == animation.Serial &&
            decodedAnimation.Time == animation.Time && decodedAnimation.Fps == animation.Fps &&
            decodedAnimation.Wrap == animation.Wrap && decodedAnimation.Playing && !decodedAnimation.Enabled,
            "compact player animation preserves playback and clip name");
        Expect(!PlayerAnimationState.TryDecode("anim/1|1|NaN|24|2|3|Run", out _) &&
            !PlayerAnimationState.TryDecode("anim/1|1|0|24|2|8|Run", out _), "reject invalid compact animation time or flags");
        var view = new BoneVisualState("Charge", 23, .125f, 12, 1, 2, 11, 3, 31);
        Expect(BoneVisualState.TryDecode(view.Encode(), out var decoded) && view.Equals(decoded) && decoded.Time == view.Time,
            "compact animation and contact round trip");
        var later = new BoneVisualState("Charge", 23, .5f, 12, 1, 2, 11, 3, 31);
        Expect(view.Equals(later), "advancing playback alone does not publish a visual delta");
        Expect(!BoneVisualState.TryDecode("bone/1|Charge|1|NaN|12|1|2|11|3|31", out _), "reject nonfinite playback time");
    }),
    ("PacketInbox", Expect =>
    {
        var inbox = new PacketInbox<int>(1);
        inbox.EnqueuePacket(1);
        inbox.EnqueuePacket(2);
        inbox.EnqueueLifecycle(3);
        Expect(inbox.TakeDropped() == 1 && inbox.TakeDropped() == 0, "overflow is counted once");
        Expect(inbox.TryDequeue(out var first) && first == 1, "first accepted packet keeps its place");
        inbox.EnqueuePacket(4);
        Expect(inbox.TryDequeue(out var second) && second == 3 && inbox.TryDequeue(out var third) && third == 4 &&
            !inbox.TryDequeue(out _), "lifecycle events survive overflow and preserve order");

        var peers = new PacketInbox<int>(8, peerCapacity: 1, peerRate: 1);
        peers.EnqueuePacket(1, 21);
        peers.EnqueuePacket(2, 21);
        peers.EnqueuePacket(3, 22);
        Expect(peers.TryDequeue(out first) && first == 1 && peers.TryDequeue(out second) && second == 3,
            "one sender cannot exhaust the queue for its peers");
        peers.EnqueuePacket(4, 21);
        Expect(!peers.TryDequeue(out _) && peers.TakeDropped() == 2, "rate limit survives an emptied queue");
        peers.ForgetPeer(21);
        peers.EnqueuePacket(5, 21);
        Expect(peers.TryDequeue(out third) && third == 5, "a disconnected peer does not leave a rate limit behind");
    }),
    ("WorldCombat", Expect =>
    {
        var sampling = new WorldSampleSet<WorldSampleSlot>();
        var firstSlot = new WorldSampleSlot();
        var secondSlot = new WorldSampleSlot();
        var thirdSlot = new WorldSampleSlot();
        sampling.Track(firstSlot); sampling.Track(secondSlot); sampling.Track(thirdSlot);
        sampling.Track(firstSlot);
        Expect(sampling.ActiveCount == 3 && sampling.Next() == firstSlot, "repeated activation adds no duplicate sample");
        sampling.Track(firstSlot, dormant: true);
        Expect(sampling.ActiveCount == 2 && sampling.ParkedCount == 1 && sampling.Next() == thirdSlot && sampling.Next() == secondSlot,
            "parking the current checkout leaves both remaining samples reachable this sweep");
        sampling.Remove(thirdSlot); sampling.Remove(thirdSlot);
        Expect(sampling.Next() == secondSlot && sampling.Next(dormant: true) == firstSlot, "detached identities leave both rotations");
        sampling.Track(firstSlot);
        Expect(sampling.ActiveCount == 2 && sampling.ParkedCount == 0 && sampling.Next() == firstSlot,
            "native reactivation rejoins the active rotation once");
        for (int i = 0; i < 4096; i++)
        {
            var transient = new WorldSampleSlot();
            sampling.Track(transient); sampling.Track(transient, dormant: true); sampling.Remove(transient);
        }
        Expect(sampling.ActiveCount == 2 && sampling.ParkedCount == 0 && sampling.Next() == secondSlot && sampling.Next() == firstSlot,
            "4096 released checkouts add no work to the active or wake rotation");
        long allocationStart = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++)
        {
            var slot = sampling.Next(); sampling.Track(slot, dormant: true); sampling.Track(sampling.Next(dormant: true));
        }
        long sampleAllocations = GC.GetAllocatedBytesForCurrentThread() - allocationStart;
        Expect(sampleAllocations == 0, $"warm sampling rotations allocate zero bytes (observed {sampleAllocations})");
        sampling.Track(firstSlot, dormant: true); sampling.Clear(); sampling.Track(firstSlot);
        Expect(sampling.ActiveCount == 1 && sampling.ParkedCount == 0 && sampling.Next() == firstSlot && secondSlot.SampleIndex == -1,
            "scope reset clears active and parked membership and cursors");
#if WITH_SSMP
        var previous = new CombatPacket { Kind = CombatKind.WorldSnapshot, Entity = 9, Lifecycle = 1, Revision = 1,
            Life = EnemyLife.Alive, Spawned = true, Presentation = "beam", NativeState = "restore", ProjectileVisual = (500, 240) };
        var update = new CombatPacket { Kind = CombatKind.WorldPublish, Entity = 9, Lifecycle = 1, Revision = 2, Life = EnemyLife.Alive,
            Spawned = true, X = 12, Y = 34, Facing = -1 };
        var retained = new CombatPacket { Entity = 9, Lifecycle = 1, Life = EnemyLife.Alive };
        WorldFrameRetention.Capture(retained, update, previous);
        Expect(retained.Presentation == "beam" && retained.NativeState == "restore" && retained.X == 12,
            "an HP-only live update keeps recovery and presentation for its incarnation");
        var nextLife = new CombatPacket { Entity = 9, Lifecycle = 2, Life = EnemyLife.Alive };
        var newCheckout = update.Copy(); newCheckout.Lifecycle++;
        WorldFrameRetention.Capture(nextLife, newCheckout, previous);
        Expect(!nextLife.HasPresentation && !nextLife.HasNativeState, "a reused slot cannot inherit its previous checkout's payloads");
        var references = new WorldReferenceLifetimes();
        foreach (var terminalLife in new[] { EnemyLife.Retired, EnemyLife.Dead })
        {
            var terminal = new CombatPacket { Kind = CombatKind.WorldSnapshot, Entity = 9, Lifecycle = 1, Revision = 2,
                Life = terminalLife, Spawned = true };
            var stop = update.Copy(); stop.Life = terminalLife; stop.ProjectileVisual = (30, 25);
            if (terminalLife == EnemyLife.Dead) { stop.NativeState = "stale"; stop.Presentation = "stale"; }
            WorldFrameRetention.Capture(terminal, stop, previous);
            Expect(terminal.X == 12 && terminal.Y == 34 && terminal.Facing == -1 && terminal.NativeBytes == 0 &&
                terminal.PresentationBytes == 0 && terminal.ProjectileVisual == null && previous.HasPresentation && previous.HasNativeState,
                "terminal baseline keeps the corpse origin without retaining or mutating visual and recovery data");
            Expect(WorldFrameRetention.EvidenceOnly(terminal, false, false, false) &&
                !WorldFrameRetention.EvidenceOnly(terminal, true, false, false) && !WorldFrameRetention.EvidenceOnly(terminal, false, true, false) &&
                !WorldFrameRetention.EvidenceOnly(terminal, false, false, true) &&
                !WorldFrameRetention.EvidenceOnly(terminal, false, false, false, hasAdoptableNative: true),
                "bound actors, queued snapshots, effects, and adoptable native intro clones still require application");
            references.Clear();
            Expect(references.Observe(2, terminal.Entity, terminal.Lifecycle, terminal.Revision, terminal.Life) &&
                references.IsExpired("$entity:501:7:9:1", 501, 7) && !references.Observe(3, 9, 1, 3, EnemyLife.Alive) &&
                references.Observe(3, 9, 2, 1, EnemyLife.Alive) && !references.IsExpired("$entity:501:7:9:2", 501, 7),
                "identity evidence survives authority handoff while the new lifecycle remains mandatory");
            terminal.Spawned = false;
            Expect(!WorldFrameRetention.EvidenceOnly(terminal, false, false, false) && !WorldFrameRetention.EvidenceOnly(previous, false, false, false),
                "authored terminal objects and live dynamic objects remain on the normal binding path");
        }
#endif
        var ledger = new WorldCombatLedger();
        var host = new SceneParticipant(1, 10, 1);
        var guest = new SceneParticipant(2, 20, 2);
        WorldEntityState State(uint life, uint revision, int hp, EnemyLife phase = EnemyLife.Alive) =>
            new(100, life, revision, "Boss[0]", "Boss", false, hp, phase);
        Expect(ledger.Enter(host) && ledger.Enter(guest), "scene membership");
        Expect(!ledger.Publish(host, 1, State(1, 1, 100)), "baseline barrier");
        Expect(ledger.Acknowledge(host, 1), "authority ready");
        Expect(ledger.Publish(host, 1, State(1, 1, 100)), "initial lifecycle");
        // Authored scope-0 enemies absent on authority (persistent-dead or world-variant gated)
        // can publish an initial Retired tombstone and still activate cleanly on lifecycle 2.
        var absentLedger = new WorldCombatLedger();
        Expect(absentLedger.Enter(host) && absentLedger.Enter(guest) && absentLedger.Acknowledge(host, 1), "absent ledger setup");
        WorldEntityState Absent(ulong id, uint life, uint revision, EnemyLife phase, bool spawned = false) =>
            new(id, life, revision, "Normal World[0]/Bone Thumper[0]", "Bone Thumper", spawned, phase == EnemyLife.Alive ? 45 : 0, phase);
        Expect(absentLedger.Publish(host, 1, Absent(101, 1, 1, EnemyLife.Retired)), "authored scope-0 absent enemy can publish initial Retired tombstone");
        Expect(!absentLedger.IsLive(101, 1) && !absentLedger.AcceptPose(host, 1, 101, 1, 1), "initially retired authored enemy rejects live poses");
        Expect(!absentLedger.Publish(host, 1, Absent(101, 1, 2, EnemyLife.Alive)), "retired lifecycle 1 cannot become alive without lifecycle increment");
        Expect(absentLedger.Publish(host, 1, Absent(101, 2, 1, EnemyLife.Alive)), "initially retired authored enemy can activate cleanly on lifecycle 2");
        Expect(!absentLedger.Publish(host, 1, Absent(102, 1, 1, EnemyLife.Dead)), "initial authored tombstone must use Retired rather than Dead");
        Expect(!absentLedger.Publish(host, 1, Absent(103, 1, 1, EnemyLife.Retired, spawned: true)), "dynamic spawns still require initial Alive publication");
        var scopedAbsent = new WorldCombatLedger(5);
        scopedAbsent.FollowEncounter(host, 1, 1, true);
        Expect(!scopedAbsent.Publish(host, 1, Absent(104, 1, 1, EnemyLife.Retired)), "encounter-scoped ledgers do not publish initial Retired tombstones");
        Expect(AbsentAuthoredEnemyRules.ShouldDeferInitialAbsentCheck(0, true, true, false, false, false, false, 0, false, 1, 2) &&
            !AbsentAuthoredEnemyRules.ShouldDeferInitialAbsentCheck(0, true, true, false, false, false, false, 0, false, 2, 2),
            "authority waits settle frames before deciding an inactive authored enemy is absent");
        Expect(AbsentAuthoredEnemyRules.CanPublishInitialAbsent(0, true, true, false, false, false, false, 0, isDead: true, activeInHierarchy: false, hasSaveOrWorldGate: false, 2, 2) &&
            AbsentAuthoredEnemyRules.CanPublishInitialAbsent(0, true, true, false, false, false, false, 0, isDead: false, activeInHierarchy: false, hasSaveOrWorldGate: true, 2, 2) &&
            !AbsentAuthoredEnemyRules.CanPublishInitialAbsent(0, true, true, false, false, false, false, 0, isDead: false, activeInHierarchy: false, hasSaveOrWorldGate: false, 2, 2) &&
            !AbsentAuthoredEnemyRules.CanPublishInitialAbsent(0, true, true, false, hasSpecialDeath: true, false, false, 0, isDead: true, activeInHierarchy: false, hasSaveOrWorldGate: true, 2, 2) &&
            !AbsentAuthoredEnemyRules.CanPublishInitialAbsent(0, true, true, false, false, isBossActor: true, false, 0, isDead: true, activeInHierarchy: false, hasSaveOrWorldGate: true, 2, 2) &&
            !AbsentAuthoredEnemyRules.CanPublishInitialAbsent(0, true, true, false, false, false, isAuthoredBell: true, 0, isDead: true, activeInHierarchy: false, hasSaveOrWorldGate: true, 2, 2),
            "only settled non-boss authored enemies that are dead or save/world-gated publish initial absent tombstones");
        Expect(AbsentAuthoredEnemyRules.ShouldDeactivateOnTerminal(EnemyLife.Dead, false) &&
            AbsentAuthoredEnemyRules.ShouldDeactivateOnTerminal(EnemyLife.Retired, true) &&
            !AbsentAuthoredEnemyRules.ShouldDeactivateOnTerminal(EnemyLife.Retired, false),
            "Retired tombstones hide visible replicas without mutating activeSelf under inactive parents");
        Expect(!AbsentAuthoredEnemyRules.ShouldHideUnconfirmedReplica(0, false, true, 1, false, true, false, false, false, true, 0, 0, false, true, false, 2.0f, 2.5f, true) &&
            AbsentAuthoredEnemyRules.ShouldHideUnconfirmedReplica(0, false, true, 1, false, true, false, false, false, true, 0, 0, false, true, false, 2.5f, 2.5f, true) &&
            !AbsentAuthoredEnemyRules.ShouldHideUnconfirmedReplica(0, false, true, 1, false, true, false, false, false, true, 0, 0, false, true, false, 3.0f, 3.0f, false) &&
            AbsentAuthoredEnemyRules.ShouldHideUnconfirmedReplica(0, false, true, 1, false, true, false, false, false, true, 0, 0, false, true, false, 4.0f, 4.0f, false) &&
            !AbsentAuthoredEnemyRules.ShouldHideUnconfirmedReplica(0, false, true, 1, false, true, false, false, false, true, 1, 1, false, true, false, 5.0f, 5.0f, true) &&
            !AbsentAuthoredEnemyRules.ShouldHideUnconfirmedReplica(0, false, true, 1, false, true, false, false, false, true, 0, 0, true, true, false, 5.0f, 5.0f, true) &&
            !AbsentAuthoredEnemyRules.ShouldHideUnconfirmedReplica(0, false, true, 1, false, true, false, false, false, true, 0, 0, false, false, false, 5.0f, 5.0f, true) &&
            AbsentAuthoredEnemyRules.ShouldRestoreUnconfirmedHidden(true, 0) &&
            !AbsentAuthoredEnemyRules.ShouldRestoreUnconfirmedHidden(true, 1) &&
            AbsentAuthoredEnemyRules.NormalizeInitialAbsentLife(true, EnemyLife.Dead) == EnemyLife.Retired &&
            AbsentAuthoredEnemyRules.NormalizeInitialAbsentLife(true, EnemyLife.Retired) == EnemyLife.Retired &&
            AbsentAuthoredEnemyRules.NormalizeInitialAbsentLife(true, EnemyLife.Alive) == EnemyLife.Alive &&
            AbsentAuthoredEnemyRules.NormalizeInitialAbsentLife(false, EnemyLife.Dead) == EnemyLife.Dead,
            "unconfirmed replica fallback hides stale ghosts after grace and keeps initial absent tombstones from upgrading to Dead");
        Expect(PresenceCadence.IsPeerOnline(true, false, false) &&
            PresenceCadence.IsPeerOnline(false, true, false) &&
            PresenceCadence.IsPeerOnline(false, false, true) &&
            !PresenceCadence.IsPeerOnline(false, false, false),
            "peer liveness accepts SSMP client table, authoritative local server, or fresh Presence without accepting dead orphans");
        Expect(ledger.AcceptPose(host, 1, 100, 1, 100), "pose sequence belongs to incarnation");
        Expect(!ledger.AcceptPose(host, 1, 100, 1, 99), "out of order pose rejected");
        Expect(ledger.Publish(host, 1, State(1, 2, 20)), "accepted damage");
        Expect(ledger.Publish(host, 1, State(1, 3, 100)), "native phase refill is not terminal");
        Expect(!ledger.Publish(guest, 1, State(1, 4, 1)), "replica cannot publish");
        Expect(ledger.Publish(host, 1, State(1, 4, 0, EnemyLife.Dead)), "native phase death");
        Expect(!ledger.Publish(host, 1, State(1, 5, 100)), "dead incarnation cannot resurrect");
        Expect(ledger.Publish(host, 1, State(2, 1, 100)), "pool reuse is new incarnation");
        Expect(ledger.AcceptPose(host, 1, 100, 2, 1), "pool reuse resets pose ordering");
        Expect(!ledger.AcceptPose(host, 1, 100, 1, 1000), "old pool incarnation pose rejected");
        Expect(!ledger.Publish(host, 1, State(1, 900, 1)), "old incarnation rejected");
        Expect(ledger.Leave(host) && ledger.Epoch == 2 && !ledger.Ready, "handoff snapshot barrier");
        Expect(ledger.Snapshot().Single().Lifecycle == 2, "handoff preserves lifecycle");
        Expect(!ledger.Publish(host, 1, State(2, 2, 1)), "old authority rejected");
        Expect(ledger.Acknowledge(guest, 2) && ledger.Publish(guest, 2, State(2, 2, 50)), "successor continues");
        Expect(ledger.AcceptPose(guest, 2, 100, 2, 1), "successor starts independent pose stream");
        Expect(!ledger.AcceptPose(host, 1, 100, 2, 1000), "old authority pose rejected");
        Expect(ledger.Leave(guest) && ledger.Snapshot().Length == 0, "independent visit clears actors");
        ulong roomEpoch = 0;
        ulong NextEpoch() => ++roomEpoch;
        var stalled = new WorldCombatLedger(allocateEpoch: NextEpoch);
        Expect(stalled.Enter(host) && stalled.Enter(guest), "stalled world has two candidates");
        ulong stalledEpoch = stalled.Epoch;
        Expect(stalled.RotateUnreadyAuthority() && stalled.Authority is { } promoted && promoted.Equals(guest) && stalled.Epoch > stalledEpoch &&
            !stalled.Acknowledge(host, stalledEpoch) && !stalled.Ready, "timeout retries with the next candidate and fences the old epoch");
        Expect(stalled.Acknowledge(guest, stalled.Epoch) && !stalled.RotateUnreadyAuthority(), "ready authority does not rotate");
        var reclaimed = new WorldCombatLedger(allocateEpoch: NextEpoch);
        Expect(reclaimed.Enter(host) && reclaimed.Acknowledge(host, reclaimed.Epoch) && reclaimed.Leave(host),
            "the original empty scene can be reclaimed");
        var reopened = new WorldCombatLedger(allocateEpoch: NextEpoch);
        Expect(reopened.Enter(host) && reopened.Epoch > reclaimed.Epoch && !reopened.Acknowledge(host, reclaimed.Epoch),
            "a recreated scene rejects the previous epoch");
        var receipts = new HitReceiptWindow<int>(2);
        HitReceiptKey Key(uint seq, ulong connection = 10, uint life = 1) => new(1, 2, 3, 4, life, connection, 5, seq);
        Expect(receipts.Add(Key(1), 1) && !receipts.Add(Key(1), 2), "duplicate receipt rejected");
        Expect(receipts.Add(Key(2), 2) && receipts.Take(Key(2), out var value) && value == 2, "out of order settlement");
        Expect(!receipts.Take(Key(2), out _), "receipt awards once");
        Expect(!receipts.Take(Key(1, life: 2), out _), "lifecycle bound receipt");
        Expect(receipts.Add(Key(3), 3) && !receipts.Take(Key(1), out _), "pending storage is bounded");
        receipts.RemoveConnection(10);
        Expect(receipts.Count == 0, "disconnect clears pending grants");
        var scoped = new HitReceiptWindow<int>();
        HitReceiptKey World(ulong epoch, uint life) => new(0, epoch, 0, 1UL << 63, life, 10, 1, 1);
        var dedicated = new HitReceiptKey(0, 1, 0, 1, 1, 10, 1, 2);
        scoped.Add(World(1, 1), 1); scoped.Add(dedicated, 2);
        scoped.Synchronize(true, 0, 2);
        Expect(!scoped.Take(World(1, 1), out _) && scoped.Take(dedicated, out _), "world epoch invalidation does not erase dedicated hits");
        scoped.Add(World(2, 1), 1);
        scoped.Synchronize(true, 0, 2, 0, 1UL << 63, 2);
        Expect(!scoped.Take(World(2, 1), out _), "old lifecycle silk permission invalidated");
        var encounterReceipt = new HitReceiptKey(3, 2, 1, 1, 1, 10, 1, 3);
        scoped.Add(encounterReceipt, 1); scoped.Synchronize(false, 4, 9, 2);
        Expect(scoped.Count == 1, "independent controller does not invalidate a hit");
        scoped.Synchronize(false, 3, 2, 2);
        Expect(scoped.Count == 0, "retry invalidates pending prior-attempt silk");
    }),
    ("CombatCoverage", Expect =>
    {
        Expect(EncounterCatalog.Definitions.Count(definition => definition.NativeBoss == null) == 68, "68 nonempty controllers, Mother kept in dedicated adapter");
        Expect(EncounterCatalog.Definitions.Select(d => d.Id).Distinct().Count() == EncounterCatalog.Definitions.Length, "unique controller wire IDs including native Boss profiles");
        Expect(EncounterCatalog.ForScene("Memory_Coral_Tower").Length == 4, "four chambers route independently");
        Expect(EncounterCatalog.ForScene("Ant_04_mid").Length == 2, "world variants remain independent");
        Expect(EncounterCatalog.ForScene("Under_07c").Length == 0, "empty native shell is excluded");
        foreach (var definition in EncounterCatalog.Definitions)
            Expect(EncounterSnapshot.Opening(definition, 1).IsValid(definition), $"valid full native layout {definition.Scene}/{definition.Id}");
        var ant = EncounterCatalog.ForScene("Ant_05b")[0];
        Expect(Enumerable.Range(0, ant.EnemyCount).Any(i => ant.Enemy(i).Hp == 30000000), "native large HP is preserved");
    }),
    ("RoomVisitOrdering", Expect =>
    {
        var stage = new MemberVisit();
        Expect(stage.Apply(new VisitStamp(1, 1), 1, "Library_13", 2, true, true) && stage.QuestStage &&
            stage.Apply(new VisitStamp(1, 2), 2, "Library_11", 2, true, true) && !stage.QuestStage &&
            !stage.Apply(new VisitStamp(1, 1), 1, "Library_13", 2, true, true) && !stage.QuestStage,
            "stage eligibility cannot leak to another scene or be restored by a delayed member update");
        Expect(stage.Apply(new VisitStamp(1, 3), 3, "Library_13", 2, true, true) &&
            stage.MarkDisconnectedLocally() && !stage.QuestStage, "disconnect clears stage eligibility");
        Expect(stage.Apply(new VisitStamp(2, 1), 1, "Bone_East_08", 2, true, true) && stage.QuestStage &&
            !stage.IsInScene("Library_13") && stage.Apply(new VisitStamp(2, 2), 2, "Bone_East_08", 2, true) &&
            !stage.Apply(new VisitStamp(2, 1), 1, "Bone_East_08", 2, true, true) && !stage.QuestStage,
            "rematch requires an eligible current visit in the same arena");
        Expect(BossOutcomeRules.GetCorpsePresentation("Bone_East_08", BossOutcomeRules.BeastflyPath) is { ReleaseGates: false, PlayOpeningEffects: true } &&
            BossOutcomeRules.GetCorpsePresentation("Bone_East_08", "Bone Flyer Giant[0]") == null,
            "only the additive Beastfly hunt owns a local corpse");
        Expect(!BossOutcomeRules.ShouldRelayAftermathEvent("Library_13", BossOutcomeRules.TormentedEndEvent) &&
            !BossOutcomeRules.IsSyncableDefeatFlag("defeatedTormentedTrobbio") &&
            BossOutcomeRules.GetCorpsePresentation("Library_13", BossOutcomeRules.TormentedPath) is { ReleaseGates: false, PlayOpeningEffects: true } &&
            BossOutcomeRules.GetCorpsePresentation("Slab_10b", BossOutcomeRules.TormentedPath) == null,
            "Tormented finale and quest settlement run locally, not via global defeat or gate messages");
        var member = new MemberVisit();
        Expect(member.Apply(new VisitStamp(1, 1), 5, "Tut_01", 2, true), "initial join");
        Expect(member.IsInScene("Tut_01"), "initial visibility");
        Expect(!member.Apply(new VisitStamp(1, 1), 5, "Tut_01", 2, true), "duplicate");
        Expect(member.Apply(new VisitStamp(1, 3), 6, "Tut_02", 2, true), "new visit first");
        Expect(!member.Apply(new VisitStamp(1, 2), 5, "", 2, true), "late leave");
        Expect(!member.Apply(new VisitStamp(1, 4), 5, "Tut_01", 2, true), "old visit with newer revision");
        Expect(!member.IsInScene("Tut_01"), "old scene hidden");
        Expect(member.IsInScene("Tut_02"), "new scene visible");
        Expect(member.Apply(new VisitStamp(1, 5), 7, "Tut_01", 2, true), "return visit");
        Expect(!member.Apply(new VisitStamp(1, 4), 6, "", 2, true), "late leave after return");
        Expect(member.Apply(new VisitStamp(1, 6), 7, "", 0, false), "disconnect");
        Expect(!member.Apply(new VisitStamp(1, 7), 8, "Tut_01", 2, true), "disconnected generation cannot return");
        Expect(!member.IsInScene("Tut_01"), "disconnect hidden");
        Expect(member.Apply(new VisitStamp(2, 1), 1, "Tut_01", 1, true), "reused transport id after reconnect");
        Expect(!member.Apply(new VisitStamp(1, uint.MaxValue), 10, "Tut_02", 2, true), "old generation with high revision");
        Expect(!member.Apply(new VisitStamp(2, 2), 2, "Tut_02", 5, true), "invalid slot");
        Expect(member.IsInScene("Tut_01") && member.Slot == 1, "rejected messages preserve current slot and scene");
    }),
    ("MotionHistory", Expect =>
    {
        var history = new PositionHistory();
        var zero = System.Numerics.Vector3.Zero;
        Expect(history.Add(zero, 1), "first sample installs immediately");
        Expect(!history.Add(new System.Numerics.Vector3(1, 0, 0), 1.05f), "ordinary sample interpolates");
        Expect(Math.Abs(history.Evaluate(1.075f).X - .5f) < .001f, "render frame advances between samples");
        Expect(Math.Abs(history.Evaluate(1.2f).X - 1) < .001f, "non-player never extrapolates");
        history.Clear(); history.Add(zero, 1); history.Add(new System.Numerics.Vector3(1, 0, 0), 1.05f);
        Expect(history.Evaluate(1.13f, true).X > 1 && history.Evaluate(1.13f, true).X <= 3, "only players use bounded prediction");
        Expect(Math.Abs(history.Evaluate(1.4f, true).X - 1) < .001f, "player forecast fades after missing updates");
        Expect(history.Add(new System.Numerics.Vector3(20, 0, 0), 1.5f), "teleport discards prior history");
        history.Clear(); Expect(!history.HasSamples, "lifecycle reset removes history");
    }),
    ("ProjectileLifecycle", Expect =>
    {
        var projectiles = new ProjectileOrder();
        Expect(!projectiles.TryApply(0, false), "zero projectile id rejected");
        Expect(projectiles.TryApply(3, true), "retirement before launch retained");
        Expect(!projectiles.TryApply(3, false) && !projectiles.TryApply(3, true), "retirement absorbs late launch and duplicate retirement");
        Expect(projectiles.TryApply(2, false), "out-of-order distinct live launch allowed");
        Expect(!projectiles.TryApply(2, false), "live launch deduplicated");
        Expect(projectiles.TryPose(2, 2) && !projectiles.TryPose(2, 1) && !projectiles.TryPose(2, 2), "projectile pose duplicates and reorder cannot rewind");
        Expect(!projectiles.TryPose(3, 10) && !projectiles.TryPose(4, 1), "poses cannot resurrect retired or unspawned shots");
        Expect(projectiles.TryApply(2, true) && !projectiles.TryApply(2, false), "retired launch cannot return");
        Expect(!projectiles.TryPose(2, 3), "retirement stops subsequent motion");
        Expect(projectiles.TryApply(66, false) && !projectiles.TryApply(2, false), "expired window rejects old id after array slot reuse");
        var projectileLedger = new SceneCombatLedger();
        var shooter = new SceneParticipant(1, 1, 1);
        var successor = new SceneParticipant(2, 2, 1);
        Expect(projectileLedger.Enter(shooter) && projectileLedger.Enter(successor), "projectile participants");
        Expect(!projectileLedger.ApplyProjectile(shooter, 1, 3, 1, false), "no projectile before source baseline");
        Expect(projectileLedger.AcknowledgeBaseline(shooter, 1) &&
            projectileLedger.Publish(shooter, 1, 3, new EnemyState(1, 15, EnemyLife.Alive)), "projectile source ready");
        Expect(!projectileLedger.ApplyProjectile(successor, 1, 3, 1, false) &&
            projectileLedger.ApplyProjectile(shooter, 1, 3, 1, false), "only authority launches");
        Expect(projectileLedger.Leave(shooter) && projectileLedger.AcknowledgeBaseline(successor, 2), "projectile handoff");
        Expect(!projectileLedger.ApplyProjectile(successor, 1, 3, 1, false) &&
            projectileLedger.ApplyProjectile(successor, 2, 3, 1, false), "sequence reusable only with new epoch scope");
        Expect(projectileLedger.Publish(successor, 2, 3, new EnemyState(2, 0, EnemyLife.Dead)) &&
            !projectileLedger.ApplyProjectile(successor, 2, 3, 2, false), "dead source cannot launch");
    }),
    ("SceneCombatLedger", Expect =>
    {
        var ledger = new SceneCombatLedger();
        var first = new SceneParticipant(1, 1, 1);
        var second = new SceneParticipant(2, 2, 5);
        var living = new EnemyState(1, 10, EnemyLife.Alive);
        const ulong crawler = 1;
        Expect(ledger.Enter(first), "first arrival");
        Expect(ledger.Enter(second), "second arrival");
        Expect(!ledger.Enter(new SceneParticipant(1, 1, 2)), "cannot overlap visits for one player");
        ulong epoch = ledger.Epoch;
        Expect(!ledger.Publish(first, epoch, crawler, living), "authority must apply baseline first");
        Expect(!ledger.AcknowledgeBaseline(second, epoch), "guest cannot activate authority");
        Expect(ledger.AcknowledgeBaseline(first, epoch), "authority acknowledges baseline");
        Expect(!ledger.RotateUnreadyAuthority(), "ready single-enemy authority does not rotate");
        Expect(!ledger.IsLive(crawler), "no live traffic before spawn");
        Expect(ledger.Publish(first, epoch, crawler, living) && ledger.IsLive(crawler), "spawn permits live traffic");
        Expect(!ledger.Publish(first, epoch, crawler, living), "duplicate spawn");
        Expect(!ledger.Publish(second, epoch, crawler, new EnemyState(2, 5, EnemyLife.Alive)), "guest cannot publish results");
        Expect(ledger.Publish(first, epoch, crawler, new EnemyState(2, 5, EnemyLife.Alive)), "absolute HP update");
        Expect(ledger.Snapshot()[crawler].Hp == 5, "late-join baseline");
        Expect(ledger.Leave(first), "authority exit");
        Expect(!ledger.Publish(second, ledger.Epoch, crawler, new EnemyState(3, 0, EnemyLife.Dead)), "handoff must apply baseline");
        Expect(!ledger.AcknowledgeBaseline(first, epoch), "previous authority revoked");
        var stalledEpoch = ledger.Epoch;
        Expect(!ledger.RotateUnreadyAuthority(), "no timeout rotation without a second participant");
        var third = new SceneParticipant(3, 3, 1);
        Expect(ledger.Enter(third) && ledger.RotateUnreadyAuthority() && ledger.Authority is { } rotated && rotated.Equals(third) &&
            ledger.Snapshot()[crawler].Hp == 5 && !ledger.AcknowledgeBaseline(second, stalledEpoch),
            "timeout retains the baseline and invalidates the previous owner and epoch");
        Expect(ledger.Leave(third) && ledger.AcknowledgeBaseline(second, ledger.Epoch), "successor ready");
        Expect(ledger.Publish(second, ledger.Epoch, crawler, new EnemyState(3, 0, EnemyLife.Dead)), "successor kills enemy");
        Expect(!ledger.Publish(second, ledger.Epoch, crawler, new EnemyState(4, 8, EnemyLife.Alive)), "death tombstone prevents resurrection");
        Expect(!ledger.Publish(first, epoch, crawler, living), "late old authority packet");
        Expect(ledger.Publish(second, ledger.Epoch, 2, living), "dynamic instance uses another ID");
        Expect(ledger.Publish(second, ledger.Epoch, 2, new EnemyState(2, 0, EnemyLife.Retired)), "retire temporary instance");
        Expect(!ledger.IsLive(crawler) && !ledger.IsLive(2), "death and retirement disable transient traffic");
        Expect(!ledger.Publish(second, ledger.Epoch, 2, new EnemyState(3, 10, EnemyLife.Alive)), "retired identity cannot be reused");
        Expect(ledger.Leave(second), "room empties");
        Expect(ledger.Snapshot().Count == 0, "empty room drops temporary state");
        Expect(ledger.Enter(new SceneParticipant(1, 3, 2)) && ledger.Epoch > epoch, "fresh encounter has a new epoch");
    }),
    ("CombatPacketOrdering", Expect =>
    {
        var living = new EnemyState(1, 10, EnemyLife.Alive);
        var attacks = new AttackSequenceWindow();
        Expect(!attacks.TryAccept(0), "zero is not a hit");
        Expect(attacks.TryAccept(3), "new hit");
        Expect(attacks.TryAccept(1), "distinct reordered hit");
        Expect(!attacks.TryAccept(1) && !attacks.TryAccept(3), "duplicated hits");
        Expect(attacks.TryAccept(70) && attacks.TryAccept(7), "reordered hit within the retained window");
        Expect(!attacks.TryAccept(6), "expired hit cannot replay");

        var replica = new CombatReplicaTimeline();
        var dead = new EnemyState(4, 0, EnemyLife.Dead);
        Expect(!replica.AcceptSnapshot(2, dead), "buffer death before baseline");
        Expect(!replica.Begin(1), "superseded baseline cannot activate");
        Expect(!replica.AcceptSnapshot(2, living), "older update cannot replace buffered death");
        Expect(replica.Begin(2) && replica.Advance(new EnemyState(2, 5, EnemyLife.Alive)), "baseline starts current epoch");
        Expect(replica.Drain(out var buffered) && buffered.Life == EnemyLife.Dead && replica.State.Revision == 4, "drain reordered death");
        Expect(!replica.AcceptSnapshot(1, new EnemyState(8, 10, EnemyLife.Alive)), "old authority cannot overwrite death");
        Expect(!replica.AcceptSnapshot(2, living), "same epoch old snapshot rejected");
        Expect(replica.Begin(3) && !replica.Advance(dead), "handoff preserves the current revision");
        Expect(!replica.AcceptsLiveTraffic(2) && !replica.AcceptsLiveTraffic(3), "late poses cannot touch dead actors");
        Expect(!replica.AcceptSnapshot(3, new EnemyState(5, 5, EnemyLife.Alive)), "newer revision cannot resurrect dead identity");
        var retired = new EnemyState(5, 0, EnemyLife.Retired);
        Expect(replica.AcceptSnapshot(3, retired), "death may transition to retirement");
        Expect(replica.Begin(4) && !replica.AcceptSnapshot(4, new EnemyState(6, 10, EnemyLife.Alive)), "handoff preserves retirement");
        var reordered = new CombatReplicaTimeline();
        Expect(!reordered.AcceptSnapshot(5, retired) && !reordered.AcceptSnapshot(6, new EnemyState(6, 10, EnemyLife.Alive)),
            "retirement buffered before baseline still rejects future stale life");
        Expect(reordered.Begin(5) && reordered.Drain(out var tombstone) && tombstone.Life == EnemyLife.Retired,
            "late join receives terminal baseline even without spawn");
        Expect(!reordered.AcceptsLiveTraffic(5) && !reordered.AcceptsLiveTraffic(6), "retired actor rejects old and new epoch pose");
        var nextVisit = new CombatReplicaTimeline();
        Expect(nextVisit.Begin(6) && nextVisit.Advance(living) && !nextVisit.AcceptsLiveTraffic(5) && nextVisit.AcceptsLiveTraffic(6),
            "fresh encounter accepts only its own epoch");
    }),
    ("ProgressRetry", Expect =>
    {
        var shared = new ProgressLedger();
        var offers = new ProgressOfferRetry();
        const ProgressId movement = ProgressId.DriftersCloak;
        const ProgressId claim = ProgressId.Journal;
        Expect(offers.IsDue(shared, movement, 0), "a new native movement receipt is immediately eligible");
        offers.Offered(movement, 0);
        Expect(!offers.IsDue(shared, movement, 0) && !offers.IsDue(shared, movement, 0.99f),
            "the same sample's receipt scan and a subsequent commit cannot double-send movement");
        Expect(offers.IsDue(shared, claim, 0), "one pending offer does not delay another fact");
        Expect(offers.IsDue(shared, movement, 1), "the first retry is available after one second");
        offers.Offered(movement, 1);
        Expect(!offers.IsDue(shared, movement, 2) && offers.IsDue(shared, movement, 3),
            "a new scene scan observes the same two-second delay");
        Expect(offers.IsDue(shared, movement, 4), "checking eligibility without an offer consumes no attempt");
        Expect(shared.Merge(movement), "the server can still confirm a pending movement fact");
        offers.Acknowledge(movement);
        Expect(!offers.IsDue(shared, movement, 300), "a confirmed claim stays silent");

        Expect(ProgressCatalog.Unlocks.Where(source => source.UsesWeaverAbilityShrine).Select(source => source.Id)
            .ToHashSet().SetEquals(new[] { ProgressId.Silkspear, ProgressId.ThreadStorm, ProgressId.Sharpdart }) &&
            ProgressCatalog.MovementAbilities.Where(source => source.UsesWeaverAbilityShrine).Select(source => source.Id)
                .ToHashSet().SetEquals(new[] { ProgressId.SwiftStep, ProgressId.ClingGrip }) &&
            ProgressCatalog.MovementAbilities.Where(source => source.AllowNativeScene).Select(source => source.Id)
                .SequenceEqual(new[] { ProgressId.Clawline, ProgressId.DriftersCloak }),
            "only ordinary ability shrines use idle-shrine settlement, with native-scene rules for Clawline and Brolly");

        const ProgressId pending = ProgressId.DeepDocksCraftmetal;
        var times = new List<int>();
        var other = new List<int>();
        for (int second = 0; second < 120; second++)
        {
            if (offers.IsDue(shared, claim, second))
            {
                times.Add(second);
                offers.Offered(claim, second);
            }
            if (offers.IsDue(shared, pending, second))
            {
                other.Add(second);
                offers.Offered(pending, second);
            }
        }
        Expect(times.SequenceEqual(new[] { 0, 1, 3, 7, 16, 32, 62, 92 }),
            "120 one-second scans of an unconfirmed Journal yield eight offers including the initial one");
        Expect(other.SequenceEqual(new[] { 0, 1, 3, 7, 15, 31, 61, 91 }),
            "later retries for simultaneous facts are staggered without increasing the 30-second cap");
        Expect(!shared.Contains(claim) && !offers.IsDue(shared, claim, 121) && offers.IsDue(shared, claim, 122),
            "silence never settles a claim and a changed host policy gets another opportunity");
        offers.Offered(pending, 121);
        offers.Offered(claim, 122);
        Expect(shared.Merge(claim), "the host can accept the next retry");
        offers.Acknowledge(claim);
        Expect(!offers.IsDue(shared, claim, 125), "confirmation stops even a capped retry");
        var newSave = new ProgressOfferRetry();
        Expect(newSave.IsDue(shared, pending, 125) && !newSave.IsDue(shared, claim, 125),
            "a new save has fresh timers and still honors the room ledger");
        shared.Clear();
        Expect(offers.IsDue(shared, claim, 125) && !offers.IsDue(shared, pending, 125),
            "acknowledgement removes only its own timer");
        offers.Offered(pending, 1000);
        Expect(!offers.IsDue(shared, pending, 1000) && offers.IsDue(shared, pending, 1030),
            "resuming after a long pause schedules from the latest offer without a catch-up burst");
        offers.Clear();
        Expect(offers.IsDue(shared, pending, 1001), "connection reset immediately reopens pending claims");
    }),
    ("ProgressLedger", Expect =>
    {
        var shared = new ProgressLedger();
        Expect(!shared.Merge((ProgressId)65535) && !shared.Merge(ProgressId.None), "reject unregistered source and reserved baseline marker");
        Expect(shared.Merge(ProgressId.CoralBellshrineKey), "native source settles once");
        Expect(!shared.Merge(ProgressId.CoralBellshrineKey), "concurrent same-source claim merges");
        Expect(shared.Merge(ProgressId.Journal), "permanent unlock merges independently");
        Expect(shared.Merge(ProgressId.BlastedStepsCraftmetal) && shared.Merge(ProgressId.UnderworksCraftmetal), "different sources for the same item both settle");
        Expect(shared.Merge(ProgressId.WhisperingVaultsPaleOil), "fixed Library Pale Oil is a registered source");
        Expect(!shared.Merge(ProgressId.BlastedStepsCraftmetal) && !shared.Merge(ProgressId.WhisperingVaultsPaleOil) && shared.Claims.Count() == 5, "replay cannot grow the room ledger");
        Expect(shared.Merge(ProgressId.DeepDocksCraftmetal) && !shared.Merge(ProgressId.DeepDocksCraftmetal), "chest metal has a separate source and settles exactly once");
        Expect(shared.Merge(ProgressId.GreatGourmandCompleted) && shared.Merge(ProgressId.GreatGourmandPaleOil), "quest completion and its reward settle independently");
        Expect(shared.Contains(ProgressId.CoralBellshrineKey), "spent inventory cannot revoke a claim");
        shared.Clear();
        Expect(!shared.Claims.Any() && shared.Merge(ProgressId.CoralBellshrineKey), "room restart clears the ledger");
        Expect(ProgressCatalog.Pickups.Select(source => source.Id).Distinct().Count() == ProgressCatalog.Pickups.Length,
            "each fixed pickup has its own registered ID");
        Expect(ProgressCatalog.Pickups.Select(source => (source.Scene, source.Marker)).Distinct().Count() == ProgressCatalog.Pickups.Length,
            "independent fixed pickups cannot claim the same native receipt");
        Expect(ProgressCatalog.Pickups.Count(source => source.Item == "Tool Metal") == 6 &&
            ProgressCatalog.Pickups.Count(source => source.Item == "Crest Socket Unlocker") == 18 &&
            ProgressCatalog.Pickups.Count(source => source.Item == "Simple Key") == 2 &&
            ProgressCatalog.Pickups.Count(source => source.Item == "Pale_Oil") == 2,
            "world pickup coverage matches all simple keys, craftmetal, pale oil, and memory lockets");
        Expect(shared.Merge(ProgressId.MemoryLocketHalfway_01) && shared.Merge(ProgressId.MemoryLocketArborium_05) &&
            !shared.Merge(ProgressId.MemoryLocketHalfway_01), "the same item settles once per locket source");
        Expect(ProgressCatalog.Fleas.Length == 30 && ProgressCatalog.Fleas.Select(source => source.Flag).Distinct().Count() == 30,
            "each scene-based flea has its own native flag");
        Expect(ProgressCatalog.Fleas.Select(source => source.Id).Distinct().Count() == 30 &&
            shared.Merge(ProgressId.FleaBone_06) && shared.Merge(ProgressId.FleaSlab_Cell) && !shared.Merge(ProgressId.FleaBone_06),
            "the room deduplicates each flea independently");
        Expect(ProgressCatalog.Unlocks.Count(source => source.Flag != null) == 6 &&
            ProgressCatalog.Unlocks.Count(source => source.Flag == null) == 8 &&
            ProgressCatalog.Unlocks.Where(source => source.Flag != null).Select(source => source.Flag).Distinct().Count() == 6,
            "each base crest and silk skill maps to its own native unlock");
        Expect(ProgressCatalog.Unlocks.Select(source => source.Id).Distinct().Count() == 14 &&
            ProgressCatalog.Unlocks.Select(source => source.Asset).Distinct().Count() == 14 &&
            ProgressCatalog.Unlocks.All(source => ProgressCatalog.Contains(source.Id)),
            "all skill and crest IDs and assets are independent and registered");
        Expect(shared.Merge(ProgressId.Silkspear) && shared.Merge(ProgressId.CrestReaper) &&
            !shared.Merge(ProgressId.Silkspear) && !shared.Merge(ProgressId.CrestReaper),
            "repeated skill and crest offers settle independently and only once");
        Expect(ProgressCatalog.Contains(ProgressId.DivingBellKey) && shared.Merge(ProgressId.DivingBellKey) &&
            !shared.Merge(ProgressId.DivingBellKey), "the diving bell key is an independent one-time source");
        Expect(ProgressCatalog.Contains(ProgressId.SilkSoar) && shared.Merge(ProgressId.SilkSoar) &&
            !shared.Merge(ProgressId.SilkSoar), "Silk Soar eligibility is independent of the diving bell key");
        Expect(ProgressCatalog.MovementAbilities.Select(source => source.Flag).Distinct().Count() == 7 &&
            ProgressCatalog.MovementAbilities.All(source => ProgressCatalog.Contains(source.Id)),
            "Route B immediate movement and combat unlocks use distinct native flags and catalog IDs");
        Expect(shared.Merge(ProgressId.SwiftStep) && shared.Merge(ProgressId.ClingGrip) &&
            shared.Merge(ProgressId.DriftersCloak) && shared.Merge(ProgressId.Clawline) &&
            shared.Merge(ProgressId.FaydownCloak) && shared.Merge(ProgressId.NeedleStrike) &&
            shared.Merge(ProgressId.Needolin) &&
            !shared.Merge(ProgressId.SwiftStep) && !shared.Merge(ProgressId.ClingGrip) && !shared.Merge(ProgressId.Clawline),
            "all Route B movement and combat unlocks are independently deduplicated");
        Expect(ProgressCatalog.MovementAbilities.Single(source => source.Id == ProgressId.DriftersCloak).AllowNativeScene &&
            ProgressCatalog.GatedAbilities.Length == 3 && ProgressCatalog.GatedAbilities.Select(source => source.Receipt).Distinct().Count() == 3 &&
            ProgressCatalog.GatedAbilities.Select(source => source.NativeFlag).Distinct().Count() == 3 &&
            ProgressCatalog.GatedAbilities.All(source => ProgressCatalog.Contains(source.Id)),
            "chapter-key gated abilities have stable, independent eligibility receipts and native flags");
        Expect(ProgressCatalog.MovementAbilities.Single(source => source.Id == ProgressId.SilkSoar).RemoteReceipt == "Abyss/SilkSoarEligibility",
            "protocol 16 Silk Soar receipt survives the Route B ability catalog move");
        Expect(ProgressCatalog.ShopMaps.Length == 16 && ProgressCatalog.ShopMaps.Select(map => map.Asset).Distinct().Count() == 16 &&
            ProgressCatalog.ShopMaps.Select(map => map.Flag).Distinct().Count() == 16 &&
            ProgressCatalog.ShopMaps.Select(map => map.Id).Distinct().Count() == 16 && ProgressCatalog.ShopMaps.All(map => ProgressCatalog.Contains(map.Id)) &&
            ProgressCatalog.ShopMaps.Where(map => map.FromBayShop).Select(map => map.Id)
                .ToHashSet().SetEquals(new[] { ProgressId.BayTownMap, ProgressId.BaySeaMap }),
            "the sixteen Mapper and Bay shop map assets have independent source IDs and native flags");
        Expect(shared.Merge(ProgressId.MapMossGrotto) && shared.Merge(ProgressId.MapFarFields) && !shared.Merge(ProgressId.MapMossGrotto),
            "area-map purchases settle once per map");
    }),
    ("FacilityOwnership", Expect =>
    {
        var shared = new ProgressLedger();
        Expect(ProgressCatalog.Bellways.Length == 10 &&
            ProgressCatalog.Bellways.Select(station => station.Flag).Distinct().Count() == 10 &&
            ProgressCatalog.Bellways.Select(station => station.Scene).Distinct().Count() == 10 &&
            ProgressCatalog.Bellways.Select(station => station.Id).Distinct().Count() == 10 &&
            ProgressCatalog.Bellways.All(station => ProgressCatalog.Contains(station.Id)),
            "all ten permanent Bellway tolls have independent source IDs and native flags");
        Expect(shared.Merge(ProgressId.BellwayDeepDocks) && shared.Merge(ProgressId.BellwayFarFields) &&
            !shared.Merge(ProgressId.BellwayDeepDocks), "Bellway ownership merges per station");
        Expect(ProgressCatalog.Benches.Length == 12 &&
            ProgressCatalog.Benches.Select(bench => bench.Scene).Distinct().Count() == 12 &&
            ProgressCatalog.Benches.Select(bench => bench.Id).Distinct().Count() == 12 &&
            ProgressCatalog.Benches.All(bench => ProgressCatalog.Contains(bench.Id)) &&
            ProgressCatalog.Benches.Single(bench => bench.RepairFlag != null).Id == ProgressId.BenchChoralChambers,
            "permanent bench tolls are independently registered and only the broken bench requires a repair flag");
        Expect(shared.Merge(ProgressId.BenchFarFieldsBellway) && shared.Merge(ProgressId.BenchFarFieldsEast) &&
            !shared.Merge(ProgressId.BenchFarFieldsBellway), "separate bench and station tolls can be claimed in the same area");
    }),
    ("FragmentReconciliation", Expect =>
    {
        Expect(ProgressCatalog.Fragments.Select(source => source.Id).Distinct().Count() == ProgressCatalog.Fragments.Length,
            "each fragment source has its own registered ID");
        Expect(ProgressCatalog.Fragments.Where(source => source.SourceType == FragmentSourceType.WorldPickup)
            .Select(source => (source.Scene, source.Marker)).Distinct().Count() == 27,
            "one fixed world fragment per native receipt");
        Expect(ProgressCatalog.Fragments.Select(source => (source.SourceType, source.Scene, source.Marker, source.Key)).Distinct().Count() == 38,
            "all 20 mask shards and 18 spool fragments have distinct native identities");
        Expect(FragmentRules.CanAdd(FragmentKind.Mask, 5, 0, 0) && FragmentRules.CanAdd(FragmentKind.Spool, 9, 0, 0),
            "an empty save can accept either kind");
        Expect(FragmentRules.CanAdd(FragmentKind.Mask, 6, 2, 6) && FragmentRules.CanAdd(FragmentKind.Spool, 10, 1, 3),
            "known receipts include already fused fragments");
        Expect(!FragmentRules.CanAdd(FragmentKind.Mask, 6, 2, 5) && !FragmentRules.CanAdd(FragmentKind.Spool, 9, 1, 0),
            "legacy balances with incomplete identities cannot accept new sources");
        Expect(!FragmentRules.CanAdd(FragmentKind.Mask, 5, 4, 4) && !FragmentRules.CanAdd(FragmentKind.Spool, 9, 2, 2),
            "out-of-range remainders cannot settle during native fusion");
        Expect(!FragmentRules.CanAdd(FragmentKind.Mask, 10, 0, 20) && !FragmentRules.CanAdd(FragmentKind.Spool, 18, 0, 18),
            "full collections cannot overflow vanilla limits");
        int maskLimit = 5, maskRem = 0, maskUpgrades = 0;
        for (int i = 0; i < 20; i++)
        {
            Expect(FragmentRules.CanAdd(FragmentKind.Mask, maskLimit, maskRem, i), $"mask step {i} accepted");
            var step = FragmentRules.StepAdd(FragmentKind.Mask, maskLimit, maskRem);
            maskLimit = step.NextLimit; maskRem = step.NextRemainder;
            if (step.Upgraded) maskUpgrades++;
        }
        Expect(maskLimit == 10 && maskRem == 0 && maskUpgrades == 5 && !FragmentRules.CanAdd(FragmentKind.Mask, maskLimit, maskRem, 20),
            "20 mask shards synthesize exactly 5 full masks and stop at vanilla cap");
        int spoolLimit = 9, spoolRem = 0, spoolUpgrades = 0;
        for (int i = 0; i < 18; i++)
        {
            Expect(FragmentRules.CanAdd(FragmentKind.Spool, spoolLimit, spoolRem, i), $"spool step {i} accepted");
            var step = FragmentRules.StepAdd(FragmentKind.Spool, spoolLimit, spoolRem);
            spoolLimit = step.NextLimit; spoolRem = step.NextRemainder;
            if (step.Upgraded) spoolUpgrades++;
        }
        Expect(spoolLimit == 18 && spoolRem == 0 && spoolUpgrades == 9 && !FragmentRules.CanAdd(FragmentKind.Spool, spoolLimit, spoolRem, 18),
            "18 spool fragments synthesize exactly 9 extra silk segments and stop at vanilla cap");
        Expect(FragmentRules.CanAddUpgrade(UpgradeKind.ToolPouch, 0, 0) && FragmentRules.CanAddUpgrade(UpgradeKind.ToolPouch, 3, 3) &&
            !FragmentRules.CanAddUpgrade(UpgradeKind.ToolPouch, 4, 4) && !FragmentRules.CanAddUpgrade(UpgradeKind.ToolPouch, 2, 1),
            "tool pouch upgrades enforce exact receipt parity and vanilla cap of 4");
        Expect(FragmentRules.CanAddUpgrade(UpgradeKind.ToolKit, 0, 0) && FragmentRules.CanAddUpgrade(UpgradeKind.ToolKit, 3, 3) &&
            !FragmentRules.CanAddUpgrade(UpgradeKind.ToolKit, 4, 4) && !FragmentRules.CanAddUpgrade(UpgradeKind.ToolKit, 1, 0),
            "tool kit upgrades enforce exact receipt parity and vanilla cap of 4");
    }),
    ("CompleteItemAndFragmentCatalog", Expect =>
    {
        var all = ProgressCatalog.AllIds();
        Expect(all.Distinct().Count() == all.Length, "all registered ProgressIds across every table are globally unique");
        Expect(all.All(ProgressCatalog.Contains), "ProgressCatalog.Contains accepts every registered ID");
        Expect(!ProgressCatalog.Contains(ProgressId.None), "ProgressId.None is reserved and not a claimable ID");

        int simpleKeys = ProgressCatalog.Pickups.Count(p => p.Item == "Simple Key") +
            ProgressCatalog.ShopCollectables.Count(s => s.Item == "Simple Key");
        int craftmetals = ProgressCatalog.Pickups.Count(p => p.Item == "Tool Metal") +
            ProgressCatalog.ShopCollectables.Count(s => s.Item == "Tool Metal");
        int paleOils = ProgressCatalog.Pickups.Count(p => p.Item == "Pale_Oil") + 1; // + GreatGourmandPaleOil
        int memoryLockets = ProgressCatalog.Pickups.Count(p => p.Item == "Crest Socket Unlocker") +
            ProgressCatalog.ShopCollectables.Count(s => s.Item == "Crest Socket Unlocker");
        Expect(simpleKeys == 5 && craftmetals == 8 && paleOils == 3 && memoryLockets == 21 &&
            ProgressCatalog.ShopCollectables.Any(source => source.Id == ProgressId.BaySimpleKey) &&
            ProgressCatalog.ShopCollectables.Any(source => source.Id == ProgressId.BayShopMemoryLocket),
            "complete non-currency collectable counts match 5 Simple Keys, 8 Craftmetal, 3 Pale Oils, 21 Memory Lockets");

        Expect(ProgressCatalog.Upgrades.Count(u => u.Kind == UpgradeKind.ToolPouch) == 4 &&
            ProgressCatalog.Upgrades.Count(u => u.Kind == UpgradeKind.ToolKit) == 4,
            "complete upgrade catalog has 4 Tool Pouch and 4 Tool Kit sources");
        Expect(ProgressCatalog.Fragments.Count(f => f.Kind == FragmentKind.Mask) == 20 &&
            ProgressCatalog.Fragments.Count(f => f.Kind == FragmentKind.Spool) == 18,
            "complete fragment catalog has 20 Mask Shards and 18 Spool Fragments");

        Expect(ProgressCatalog.Tools.Length == 59 &&
            ProgressCatalog.Tools.Select(t => t.Asset).Distinct().Count() == 59 &&
            new[] { "Deep Pearl", "Treasure Tracker", "Salt Satchel", "Linecaster" }
                .All(asset => ProgressCatalog.Tools.Any(tool => tool.Asset == asset)) &&
            ProgressCatalog.Tools.All(t => t.Asset is not ("Extractor" or "Silk Snare" or "WebShot Forge" or "WebShot Architect" or "WebShot Weaver")),
            "tool catalog has all 59 permanent non-story non-exclusive Red/Blue/Yellow tools");
        Expect(ProgressCatalog.Tools.Where(t => t.ReplacedBy != ProgressId.None)
            .All(t => ProgressCatalog.Tools.Any(target => target.Id == t.ReplacedBy)) &&
            ProgressCatalog.Tools.Single(t => t.Id == ProgressId.ToolCurveClaws).ReplacedBy == ProgressId.None,
            "every tool ReplacedBy points to a registered upgraded tool and Curve Claws mirrors native non-locking behavior");

        var brokenSilkShot = ProgressCatalog.Pickups.Single(p => p.Id == ProgressId.BrokenSilkShot);
        Expect(brokenSilkShot.Scene == "Shadow_Weavehome" && brokenSilkShot.Item == "Broken SilkShot" &&
            ProgressCatalog.Upgrades.Any(u => u.Id == ProgressId.ToolPouchCaravan && u.SourceType == UpgradeSourceType.PersistentBool),
            "Broken SilkShot pickup and real Fleatopia Caravan Tool Pouch source are registered");

        bool hasCurrencyOrSlab = ProgressCatalog.Pickups.Any(p => p.Item.Contains("Rosary") || p.Item.Contains("Shard") || p.Item.Contains("Slab")) ||
            ProgressCatalog.ShopCollectables.Any(s => s.Item.Contains("Rosary") || s.Item.Contains("Shard") || s.Item.Contains("Slab"));
        Expect(!hasCurrencyOrSlab, "currency-exchange items and Slab keys are intentionally excluded");

        var wardKey = ProgressCatalog.ShopCollectables.Single(s => s.Id == ProgressId.WardKey);
        Expect(wardKey.WorldScene == "Song_Enclave" && wardKey.WorldFlag == "collectedWardKey" &&
            wardKey.MatchesShopAsset("City Merchant Ward Key", "MerchantEnclaveWardKey"),
            "Ward Key unifies its Song_Enclave ground pickup and Jubilana shop source");

        var festivalOil = ProgressCatalog.Pickups.Single(p => p.Id == ProgressId.FleaFestivalPaleOil);
        Expect(festivalOil.MatchesPath(festivalOil.Path) && festivalOil.AlternatePaths.Length == 2 &&
            festivalOil.AlternatePaths.All(festivalOil.MatchesPath) && festivalOil.MatchesPath(festivalOil.Marker + "[0]"),
            "Flea Festival Pale Oil matches all three pinata scene variants and detached pickup");

        var bone18 = ProgressCatalog.Pickups.Single(p => p.Id == ProgressId.Bone18MemoryLocket);
        Expect(bone18.MatchesPath(bone18.Path) && bone18.MatchesPath(bone18.AlternatePaths[0]),
            "Bone_18 Memory Locket matches both normal and Black Thread world variants");

        var bonebottomKey = ProgressCatalog.ShopCollectables.Single(s => s.Id == ProgressId.BonebottomSimpleKey);
        Expect(bonebottomKey.MatchesShopAsset("Bonebottom Faith Token", null) &&
            bonebottomKey.MatchesShopAsset("Grindle Simple Key", null) &&
            bonebottomKey.MatchesShopAsset("Other", "PurchasedBonebottomFaithToken"),
            "Act 3 Grindle fallback shop assets share the same source identity as early-act shops");

        var ledger = new ProgressLedger();
        Expect(all.All(ledger.Merge) && !all.Any(ledger.Merge) && ledger.Claims.Count() == all.Length,
            "ProgressLedger accepts every catalog ID once and deduplicates every replay");
    }),
    ("SaveJoinSummary", Expect =>
    {
        Expect(SaveJoinSummaryRules.ResolveAct(false, false, false, false, false, false, false, false, false, false, false, false, false) == 1,
            "fresh save resolves to Act 1");
        Expect(SaveJoinSummaryRules.ResolveAct(false, false, false, true, false, false, false, false, false, false, false, false, false) == 2 &&
            SaveJoinSummaryRules.ResolveAct(false, false, false, false, false, false, false, false, true, false, false, false, false) == 2,
            "Citadel or Act 2 milestones resolve to Act 2");
        Expect(SaveJoinSummaryRules.ResolveAct(true, false, false, true, true, true, true, true, true, true, true, true, true) == 3 &&
            SaveJoinSummaryRules.ResolveAct(false, true, false, false, false, false, false, false, false, false, false, false, false) == 3,
            "Black Thread World or Act 3 wakeup resolves to Act 3");

        Expect(SaveJoinSummaryRules.CountKeyAbilities(false, false, false, false, false, false, false, false) == 0 &&
            SaveJoinSummaryRules.CountKeyAbilities(true, true, true, false, false, false, false, false) == 3 &&
            SaveJoinSummaryRules.CountKeyAbilities(true, true, true, true, true, true, true, true) == 8,
            "key ability counter spans 0..8");

        Expect(SaveJoinSummaryRules.FormatPlaytime(0f) == "00:00" &&
            SaveJoinSummaryRules.FormatPlaytime(505f * 60f) == "08:25" &&
            SaveJoinSummaryRules.FormatPlaytime(-12f) == "00:00",
            "playtime formatting handles zero, multi-hour, and invalid negative durations");

        var act2Zh = SaveJoinSummaryRules.FormatSummary(new SaveJoinSummarySnapshot(
            slot: 2, isNewGame: false, isSteelSoul: false, actNumber: 2,
            keyAbilityCount: 5, keyAbilityTotal: 8, maxHealth: 7, playTimeSeconds: 505f * 60f,
            hasCompletionPercent: true, completionPercent: 74.4f, hasFullPlayerData: true), "ZH");
        Expect(act2Zh == "存档 2 · 第 2 幕 · 关键能力 5/8 · 血量 7 · 74% · 08:25", $"ZH existing save summary: {act2Zh}");

        var act3En = SaveJoinSummaryRules.FormatSummary(new SaveJoinSummarySnapshot(
            slot: 1, isNewGame: false, isSteelSoul: true, actNumber: 3,
            keyAbilityCount: 8, keyAbilityTotal: 8, maxHealth: 10, playTimeSeconds: 1860f * 60f,
            hasCompletionPercent: false, completionPercent: 0f, hasFullPlayerData: true), "EN");
        Expect(act3En == "Save 1 · Steel Soul · Act 3 · Abilities 8/8 · Masks 10 · 31:00", $"EN Steel Soul Act 3 summary: {act3En}");

        var newGameJa = SaveJoinSummaryRules.FormatSummary(new SaveJoinSummarySnapshot(
            slot: 3, isNewGame: true, isSteelSoul: true, actNumber: 1,
            keyAbilityCount: 0, keyAbilityTotal: 8, maxHealth: 0, playTimeSeconds: 0f,
            hasCompletionPercent: false, completionPercent: 0f, hasFullPlayerData: true), "JA");
        Expect(newGameJa == "新規セーブ（スロット 3） · スティールソウル · 第 1 幕 · 能力 0/8", $"JA new Steel Soul summary: {newGameJa}");

        var statsOnlyFallback = SaveJoinSummaryRules.FormatSummary(new SaveJoinSummarySnapshot(
            slot: 4, isNewGame: false, isSteelSoul: false, actNumber: 0,
            keyAbilityCount: 0, keyAbilityTotal: 8, maxHealth: 6, playTimeSeconds: 95f * 60f,
            hasCompletionPercent: false, completionPercent: 0f, hasFullPlayerData: false), "ZH");
        Expect(statsOnlyFallback == "存档 4 · 血量 6 · 01:35", $"ZH stats-only fallback omits unknown act/ability count: {statsOnlyFallback}");
    }),
    ("BossDamageRanking", Expect =>
    {
        var first = new SceneParticipant(1, 1, 1);
        var second = new SceneParticipant(2, 2, 5);
        var ranking = new SceneCombatLedger();
        Expect(ranking.Enter(first) && ranking.Enter(second), "ranked encounter starts with two visits");
        var hitOne = new DamageFrom(first.Connection, first.Visit, 1);
        var hitTwo = new DamageFrom(second.Connection, second.Visit, 1);
        Expect(!ranking.Ranking.Settle(hitOne, "One", 120, 120), "a blocked hit earns no points");
        Expect(ranking.Ranking.Settle(hitOne, "One", 120, 115), "only settled HP counts");
        Expect(!ranking.Ranking.Settle(hitOne, "One", 115, 110), "duplicate hit cannot get credit twice");
        Expect(ranking.Leave(first) && ranking.Ranking.Snapshot()[0].Damage == 5, "handoff keeps the former authority's damage");
        Expect(ranking.Ranking.Settle(hitTwo, "Two", 3, -5), "last hit settles");
        Expect(ranking.Ranking.Snapshot()[1].Damage == 3, "overkill is capped by remaining HP");
        Expect(ranking.Leave(second) && ranking.Ranking.Snapshot().Length == 0, "an empty scene clears ranking with the encounter");
    }),
    ("MemoryEncounterLifetime", Expect =>
    {
        var host = new SceneParticipant(1, 31, 5);
        var guest = new SceneParticipant(2, 32, 6);
        var tower = EncounterCatalog.ForScene("Memory_Coral_Tower");
        var chamber = tower.Single(d => d.Id == 133);
        var roof = tower.Single(d => d.Id == 135);
        Expect(tower.Count(d => d.IsSealedEntrance("BG Control", true, "Stay Closed")) == 3,
            "the first three native tower entrances stay closed after completion");
        Expect(roof.HasRoofExit && roof.IsSealedEntrance("BG Control", true, "Close 2", true) &&
            !roof.IsSealedEntrance("BG Control", true, "Close 2", false) &&
            !roof.IsSealedEntrance("BG Control", false, "Close 2", true) &&
            !chamber.IsSealedEntrance("BG Control", true, "Close 2", true),
            "only the final tower chamber leaves its entrance in Close 2 once the roof opens");
        Expect(!chamber.IsSealedEntrance("BG Control", false, "Stay Closed") &&
            !chamber.IsSealedEntrance("BG Control", true, "Close 2") &&
            !chamber.IsSealedEntrance("Control", true, "Stay Closed") &&
            !EncounterCatalog.Song04.IsSealedEntrance("BG Control", true, "Stay Closed"),
            "exit colliders, unfinished gates, unrelated FSMs and other scenes must still block settlement");
        const string parent = "Battle Scenes[0]/Battle Scene Chamber 2[0]/Wave 3a - Big Jellyfish[0]/Coral Big Jellyfish[0]";
        const string child = parent + "/Corpse Coral Big Jellyfish(Clone)[0]/Jellyfish[0]/Coral Swimmer Small";
        int wave = chamber.Enemy(Enumerable.Range(0, chamber.EnemyCount).Single(i => chamber.EnemyPath(i) == parent)).Wave;
        Expect(chamber.IsPreloadedSwimmer(wave, child + "[0]") && chamber.IsPreloadedSwimmer(wave, child + " (5)[0]"),
            "prewarmed jellyfish children do not count as native wave slots");
        Expect(!chamber.IsPreloadedSwimmer(wave, parent) && !chamber.IsPreloadedSwimmer(wave, parent + "/Coral Swimmer Small[0]") &&
            !chamber.IsPreloadedSwimmer(wave, child + " Enemy[0]") && !chamber.IsPreloadedSwimmer(wave + 1, child + "[0]") &&
            !chamber.IsPreloadedSwimmer(wave, child.Replace(parent, "Other[0]") + "[0]"),
            "unregistered parents, other waves and unrelated enemies remain subject to strict binding");
        foreach (var definition in tower.Concat(EncounterCatalog.ForScene("Memory_Ant_Queen")))
        foreach (var phase in new[] { EncounterPhase.Settling, EncounterPhase.Completed })
        {
            var ledger = new EncounterLedger(definition);
            var end = new EncounterSnapshot(1, 2, phase, (byte)definition.WaveCount, 0, new int[definition.EnemyCount]);
            Expect(ledger.Enter(host) && ledger.Enter(guest) && ledger.Admit(host, 0, 0) == EncounterAdmission.NewAuthority &&
                ledger.Acknowledge(host, ledger.Epoch, 1) && ledger.Publish(host, ledger.Epoch, end) && ledger.Leave(host) &&
                ledger.Snapshot == end, "a remaining visitor retains the same memory run");
            ledger.Leave(guest);
            Expect(ledger.Snapshot == null && ledger.Enter(host) && ledger.Admit(host, ledger.Epoch, 1) == EncounterAdmission.Rejected &&
                ledger.Admit(host, ledger.Epoch, 0) == EncounterAdmission.NewAuthority && ledger.Snapshot?.Attempt == 2 &&
                ledger.Snapshot.Phase == EncounterPhase.Opening, "an empty memory resets terminal state but never reuses the attempt");
        }
    }),
    ("Song04EncounterLedger", Expect =>
    {
        var encounter = new EncounterLedger(EncounterCatalog.Song04);
        var corridor = new SceneParticipant(10, 33, 6);
        var entrant = new SceneParticipant(11, 34, 8);
        Expect(encounter.Enter(corridor) && encounter.Enter(entrant) && encounter.Authority == null,
            "scene load order gives no authority");
        Expect(encounter.Admit(entrant, 0, 0) == EncounterAdmission.NewAuthority && !encounter.HasEntered(corridor),
            "first actual entrant gets authority regardless of presence order");
        var opening = encounter.Snapshot!;
        ulong encounterEpoch = encounter.Epoch, attempt = opening.Attempt;
        var waveOne = new EncounterSnapshot(attempt, 2, EncounterPhase.Fighting, 1, 0,
            new int[] { 55, 55, -1, -1, -1, -1, -1, -1, -1, -1 });
        Expect(!encounter.Publish(entrant, encounterEpoch, waveOne) && !encounter.Acknowledge(corridor, encounterEpoch, attempt),
            "only the epoch owner can start after restoring the baseline");
        Expect(encounter.Acknowledge(entrant, encounterEpoch, attempt) && encounter.Publish(entrant, encounterEpoch, waveOne), "commit wave one");
        Expect(!encounter.CanHit(corridor, encounterEpoch, attempt, 1) && !encounter.CanHit(entrant, encounterEpoch, attempt, 3),
            "reject corridor hits and hits on future enemies");
        Expect(encounter.Admit(corridor, encounterEpoch, attempt) == EncounterAdmission.Joined && encounter.CanHit(corridor, encounterEpoch, attempt, 1),
            "local admission enables hits on current enemies");
        var skippedWave = new EncounterSnapshot(attempt, 4, EncounterPhase.Fighting, 2, 0,
            new int[] { 5, 0, 15, 0, 48, -1, -1, -1, -1, -1 });
        Expect(!encounter.Publish(entrant, encounterEpoch, skippedWave), "wave one cannot advance with a survivor");
        var waveTwo = new EncounterSnapshot(attempt, 5, EncounterPhase.Fighting, 2, 0,
            new int[] { 0, 0, 15, 0, 48, -1, -1, -1, -1, -1 });
        Expect(encounter.Publish(entrant, encounterEpoch, waveTwo) && !encounter.Publish(entrant, encounterEpoch, waveOne),
            "full snapshot can overtake older updates and deaths cannot regress");
        var revive = new EncounterSnapshot(attempt, 6, EncounterPhase.Fighting, 2, 0,
            new int[] { 0, 1, 15, 0, 48, -1, -1, -1, -1, -1 });
        Expect(!encounter.Publish(entrant, encounterEpoch, revive), "higher revision cannot resurrect a dead slot");
        var refill = new EncounterSnapshot(attempt, 6, EncounterPhase.Fighting, 2, 0,
            new int[] { 0, 0, 16, 0, 48, -1, -1, -1, -1, -1 });
        Expect(encounter.Publish(entrant, encounterEpoch, refill), "a live slot accepts native healing within its catalog cap");
        var queueThree = new EncounterSnapshot(attempt, 7, EncounterPhase.Fighting, 2, 3,
            new int[] { 0, 0, 0, 0, 0, -1, -1, -1, -1, -1 });
        Expect(encounter.Publish(entrant, encounterEpoch, queueThree) && encounter.Leave(entrant) && encounter.Authority is { } promoted && promoted.Equals(corridor) &&
            encounter.Snapshot!.QueuedWave == 3 && !encounter.Ready, "handoff retains the queued wave and pauses publication");
        Expect(!encounter.CanHit(corridor, encounterEpoch, attempt, 3) && !encounter.Acknowledge(corridor, encounterEpoch, attempt) &&
            encounter.Acknowledge(corridor, encounter.Epoch, attempt), "handoff rejects the previous epoch");
        var waveFive = new EncounterSnapshot(attempt, 8, EncounterPhase.Fighting, 5, 0,
            new int[] { 0, 0, 0, 0, 0, 0, 0, 0, 11, 48 });
        Expect(encounter.Publish(corridor, encounter.Epoch, waveFive) && encounter.CanHit(corridor, encounter.Epoch, attempt, 9),
            "wave four survivor remains targetable in wave five");
        var tooEarly = new EncounterSnapshot(attempt, 9, EncounterPhase.Completed, 5, 0,
            new int[] { 0, 0, 0, 0, 0, 0, 0, 0, 11, 0 });
        Expect(!encounter.Publish(corridor, encounter.Epoch, tooEarly), "final settlement waits for surviving actors");
        var retry = new EncounterLedger(EncounterCatalog.Song04);
        Expect(retry.Enter(entrant) && retry.Admit(entrant, 0, 0) == EncounterAdmission.NewAuthority &&
            retry.Withdraw(entrant, retry.Epoch, retry.Snapshot!.Attempt) && retry.Snapshot == null && !retry.Ready,
            "last fighting entrant dying ends that attempt");
        Expect(retry.Leave(entrant) == false && retry.Enter(entrant) && retry.Admit(entrant, retry.Epoch, attempt) == EncounterAdmission.Rejected &&
            retry.Admit(entrant, retry.Epoch, 0) == EncounterAdmission.NewAuthority && retry.Snapshot!.Attempt > attempt,
            "readmission rejects the old attempt and allocates a new ID");
        ulong reopenedAttempt = retry.Snapshot!.Attempt;
        Expect(retry.Acknowledge(entrant, retry.Epoch, reopenedAttempt), "the second attempt can start after restoring its own baseline");
        var reopenWave = new EncounterSnapshot(reopenedAttempt, 2, EncounterPhase.Fighting, 1, 0,
            new int[] { 55, 55, -1, -1, -1, -1, -1, -1, -1, -1 });
        Expect(retry.Publish(entrant, retry.Epoch, reopenWave) && retry.CanHit(entrant, retry.Epoch, reopenedAttempt, 1),
            "the fresh wave recreates the original live slots");
        Expect(!retry.CanHit(entrant, retry.Epoch, attempt, 1) && !retry.Publish(entrant, retry.Epoch, waveTwo) &&
            !retry.Withdraw(entrant, retry.Epoch, attempt) && ReferenceEquals(retry.Snapshot, reopenWave),
            "packets with the first attempt cannot damage, advance, or withdraw the fresh wave even with the current epoch");
        var settled = new EncounterSnapshot(attempt, 10, EncounterPhase.Settling, 5, 0, new int[EncounterCatalog.Song04.EnemyCount]);
        Expect(encounter.Publish(corridor, encounter.Epoch, settled) && encounter.Leave(corridor) &&
            encounter.Snapshot?.Phase == EncounterPhase.Settling, "settlement survives an empty scene");
        var late = new SceneParticipant(12, 35, 9);
        Expect(encounter.Enter(late) && encounter.Admit(late, encounter.Epoch, attempt) == EncounterAdmission.NewAuthority &&
            encounter.Acknowledge(late, encounter.Epoch, attempt), "a new entrant can finish pending native settlement");
        var finished = new EncounterSnapshot(attempt, 11, EncounterPhase.Completed, 5, 0, new int[EncounterCatalog.Song04.EnemyCount]);
        Expect(encounter.Publish(late, encounter.Epoch, finished) && encounter.Leave(late) && encounter.Snapshot == finished &&
            encounter.Enter(entrant) && encounter.Admit(entrant, encounter.Epoch, attempt) == EncounterAdmission.Joined &&
            !encounter.HasEntered(entrant), "late completion persists without reopening admission or choosing an owner");
    }),
    ("GenericEncounterLedger", Expect =>
    {
        var normal = EncounterCatalog.ForVisit("Bone_18").Single();
        var threaded = EncounterCatalog.ForVisit("Bone_18", true).Single();
        Expect(normal.Id == 111 && threaded.Id == normal.Id && normal.WaveCount == 3 && normal.EnemyCount == 5 &&
            normal.ControllerPath.StartsWith("Quest Scene[0]/", StringComparison.Ordinal) &&
            threaded.ControllerPath.StartsWith("Black Thread States[0]/", StringComparison.Ordinal),
            "Bone_18 shares one ledger but preserves local native controllers");
        Expect(Enumerable.Range(0, normal.EnemyCount).All(i => normal.Enemy(i) == threaded.Enemy(i) &&
            normal.EnemyPath(i)!.StartsWith(normal.ControllerPath + "/", StringComparison.Ordinal) &&
            threaded.EnemyPath(i) == threaded.ControllerPath + normal.EnemyPath(i)!.Substring(normal.ControllerPath.Length)),
            "each Pilgrim slot follows its own wave and local actor path");
        Expect(EncounterCatalog.ForScene("Bone_18").Single(d => d.Id == 110).ControllerPath == threaded.ControllerPath &&
            EncounterCatalog.Definitions.Where(d => d.Scene != "Bone_18").All(d =>
                ReferenceEquals(EncounterCatalog.ForVisit(d.Scene, true), EncounterCatalog.ForScene(d.Scene))),
            "native catalogue and unrelated chapter battles stay separate");
        foreach (var scene in new[] { "Greymoor_04", "Ant_04_mid" })
        foreach (var leader in EncounterCatalog.ForScene(scene))
        {
            var visitor = EncounterCatalog.ForScene(scene).Single(d => d.Id != leader.Id);
            var joined = leader.WavesUnder(visitor)!;
            Expect(joined.Id == leader.Id && joined.ControllerPath == visitor.ControllerPath &&
                joined.CompletionFlag == visitor.CompletionFlag && joined.WaveCount == leader.WaveCount &&
                joined.EnemyCount == leader.EnemyCount && Enumerable.Range(0, leader.EnemyCount).All(i =>
                    joined.Enemy(i) == leader.Enemy(i) && joined.EnemyPath(i) == visitor.ControllerPath +
                    leader.EnemyPath(i)!.Substring(leader.ControllerPath.Length)), $"{scene}/{leader.Id}: share waves but keep local clear");
            var winner = new EncounterLedger(leader);
            var other = new EncounterLedger(visitor);
            var ledgers = new Dictionary<ushort, EncounterLedger> { [leader.Id] = winner, [visitor.Id] = other };
            var first = new SceneParticipant(1, 21, 3);
            var second = new SceneParticipant(2, 22, 4);
            Expect(other.ActiveAlternative(ledgers) == null && winner.Enter(first) && winner.Enter(second) &&
                winner.Admit(first, 0, 0) == EncounterAdmission.NewAuthority && other.ActiveAlternative(ledgers) == winner &&
                winner.Admit(second, winner.Epoch, winner.Snapshot!.Attempt) == EncounterAdmission.Joined &&
                winner.Authority?.Equals(first) == true && other.Snapshot == null, $"{scene}/{leader.Id}: simultaneous entry follows first trigger");
            Expect(winner.Leave(first) && winner.Leave(second) && other.ActiveAlternative(ledgers) == null,
                $"{scene}/{leader.Id}: abandoned encounter does not block a new native start");
        }
        Expect(EncounterCatalog.Definitions.Count(d => d.OtherWorldId != 0) == 4 && normal.WavesUnder(threaded) == null,
            "no automatic borrowing across other encounters");
        var corridor = new SceneParticipant(10, 33, 6);
        var entrant = new SceneParticipant(11, 34, 8);
        var smallDefinition = new EncounterDefinition(101, "Test_Encounter", "Battle A[0]", "", null, 1,
            new byte[] { 0, 0 }, new (byte, string, int)[] { (1, "A", 4), (2, "B", 5), (2, "C", 6) });
        var secondDefinition = new EncounterDefinition(102, smallDefinition.Scene, "Battle B[0]", "", null, 1,
            new byte[] { 0 }, new (byte, string, int)[] { (1, "A", 4) });
        var small = new EncounterLedger(smallDefinition);
        var neighbor = new EncounterLedger(secondDefinition);
        Expect(small.Enter(entrant) && small.Enter(corridor) && neighbor.Enter(entrant) && neighbor.Enter(corridor),
            "both controllers accept scene visitors independently");
        Expect(small.Admit(entrant, 0, 0) == EncounterAdmission.NewAuthority &&
            neighbor.Admit(corridor, 0, 0) == EncounterAdmission.NewAuthority && !small.HasEntered(corridor) && !neighbor.HasEntered(entrant),
            "entry and authority belong to the controller, not the scene");
        var smallOpen = small.Snapshot!;
        var secondOpen = neighbor.Snapshot!;
        Expect(smallOpen.Hp.Length == 3 && secondOpen.Hp.Length == 1 && smallOpen.IsValid(smallDefinition) && secondOpen.IsValid(secondDefinition),
            "opening allocates the definition's variable slot count");
        Expect(!smallOpen.IsValid(secondDefinition) && !secondOpen.IsValid(smallDefinition), "an unrelated controller cannot use the wrong sized snapshot");
        Expect(small.Acknowledge(entrant, small.Epoch, smallOpen.Attempt) && neighbor.Acknowledge(corridor, neighbor.Epoch, secondOpen.Attempt),
            "authority acknowledges each controller's own baseline");
        var smallLive = new EncounterSnapshot(smallOpen.Attempt, 2, EncounterPhase.Fighting, 1, 0, new int[] { 4, -1, -1 });
        Expect(small.Publish(entrant, small.Epoch, smallLive) && !neighbor.Publish(corridor, neighbor.Epoch, smallLive) && neighbor.Snapshot == secondOpen,
            "a valid three-slot publication cannot advance a one-slot controller");
        var invalidSmall = new EncounterSnapshot(smallOpen.Attempt, 3, EncounterPhase.Fighting, 1, 0, new int[] { 5, -1, -1 });
        Expect(!small.Publish(entrant, small.Epoch, invalidSmall), "enemy HP cannot exceed the controller's slot limit");
        var blackThread = EncounterCatalog.Song04;
        var btDouble = new EncounterSnapshot(1, 2, EncounterPhase.Fighting, 1, 0,
            new int[] { 110, 220, -1, -1, -1, -1, -1, -1, -1, -1 });
        var btOver = new EncounterSnapshot(1, 3, EncounterPhase.Fighting, 1, 0,
            new int[] { 221, 55, -1, -1, -1, -1, -1, -1, -1, -1 });
        Expect(blackThread.SupportsBlackThread && btDouble.IsValid(blackThread) && !btOver.IsValid(blackThread),
            "Act 3 black-threadable gauntlets accept up to 4x native HP and reject values above that bound");
        var bayFort04 = EncounterCatalog.ForScene("Bay_Fort_04").Single(item => item.Id == 154);
        Expect(!bayFort04.SupportsBlackThread && bayFort04.MaxEnemyHp(0) == bayFort04.Enemy(0).Hp,
            "non-BlackThread gauntlets retain their exact base HP cap");
        Expect(small.AcceptHitSequence(entrant, 7) && neighbor.AcceptHitSequence(entrant, 7) && !small.AcceptHitSequence(entrant, 7),
            "each controller deduplicates the same attack sequence independently");
        Expect(small.Withdraw(entrant, small.Epoch, smallOpen.Attempt) &&
            small.Admit(entrant, small.Epoch, 0) == EncounterAdmission.NewAuthority && small.Snapshot!.Attempt > smallOpen.Attempt &&
            neighbor.Epoch == 1 && neighbor.Ready && neighbor.Snapshot == secondOpen, "retry does not reset neighboring controller state");
        var maxSlots = Enumerable.Range(0, EncounterDefinition.MaxEnemies).Select(i => ((byte)1, $"Enemy {i}", (int)4)).ToArray();
        var maxDefinition = new EncounterDefinition(103, smallDefinition.Scene, "Battle C[0]", "", null, 0, new byte[] { 0 }, maxSlots);
        Expect(EncounterSnapshot.Opening(maxDefinition, 1).IsValid(maxDefinition), "the full 64-slot snapshot is supported");
        bool rejectedOverLimit = false;
        try
        {
            _ = new EncounterDefinition(104, smallDefinition.Scene, "Battle D[0]", "", null, 0,
                new byte[] { 0 }, maxSlots.Append(((byte)1, "Overflow", (int)4)).ToArray());
        }
        catch (ArgumentException) { rejectedOverLimit = true; }
        Expect(rejectedOverLimit, "a definition cannot allocate more than the wire limit");
    }),
    ("DualClientSim", Expect =>
    {
        // Deterministic millisecond-speed dual-client protocol race simulator with packet reordering & duplicate delivery.
        var rng = new Random(20261130);
        var roomProgress = new ProgressLedger();
        var hostReceipts = new HashSet<ProgressId>();
        var guestReceipts = new HashSet<ProgressId>();
        var pendingDeliveries = new List<Action>();

        void OfferFrom(HashSet<ProgressId> senderReceipts, ProgressId id)
        {
            senderReceipts.Add(id);
            // Queue normal + duplicate + out-of-order deliveries into the simulated network.
            pendingDeliveries.Add(() => { if (roomProgress.Merge(id)) { hostReceipts.Add(id); guestReceipts.Add(id); } });
            pendingDeliveries.Add(() => { roomProgress.Merge(id); }); // duplicate replay
        }

        var sources = new[]
        {
            ProgressId.CoralBellshrineKey, ProgressId.FleaBone_06, ProgressId.Silkspear,
            ProgressId.MapMossGrotto, ProgressId.BellwayDeepDocks, ProgressId.BenchMossGrotto
        };
        foreach (var src in sources)
        {
            OfferFrom(hostReceipts, src);
            OfferFrom(guestReceipts, src); // concurrent same-source race
        }
        // Shuffle network delivery order deterministically.
        for (int i = pendingDeliveries.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (pendingDeliveries[i], pendingDeliveries[j]) = (pendingDeliveries[j], pendingDeliveries[i]);
        }
        foreach (var deliver in pendingDeliveries) deliver();

        Expect(roomProgress.Claims.Count() == sources.Length, "sim: concurrent shuffled claims converge to exact source count");
        Expect(hostReceipts.SetEquals(sources) && guestReceipts.SetEquals(sources), "sim: both clients converge to identical receipt sets");

        // Simulate 5-epoch authority ping-pong with stale & reordered replica packets.
        var simCombat = new SceneCombatLedger();
        var simReplica = new CombatReplicaTimeline();
        var pHost = new SceneParticipant(0, 1, 10);
        var pGuest = new SceneParticipant(1, 2, 10);
        Expect(simCombat.Enter(pHost) && simCombat.Enter(pGuest), "sim: both enter combat scene");
        ulong e1 = simCombat.Epoch;
        Expect(simCombat.AcknowledgeBaseline(pHost, e1), "sim: host baseline ack");
        var s1 = new EnemyState(1, 50, EnemyLife.Alive);
        Expect(simCombat.Publish(pHost, e1, 1, s1), "sim: host spawns enemy");
        Expect(simReplica.Begin(e1) && simReplica.Advance(s1), "sim: guest applies spawn");

        // Handoff to guest while an out-of-order stale host packet arrives afterwards.
        Expect(simCombat.Leave(pHost) && simCombat.Authority!.Value.Equals(pGuest), "sim: handoff promotes guest");
        ulong e2 = simCombat.Epoch;
        Expect(simCombat.AcknowledgeBaseline(pGuest, e2), "sim: guest acks epoch 2");
        var s2 = new EnemyState(2, 20, EnemyLife.Alive);
        var s3 = new EnemyState(3, 0, EnemyLife.Dead);
        Expect(simCombat.Publish(pGuest, e2, 1, s2) && simCombat.Publish(pGuest, e2, 1, s3), "sim: guest damages and kills enemy");
        Expect(!simCombat.Publish(pHost, e1, 1, new EnemyState(99, 50, EnemyLife.Alive)), "sim: stale epoch 1 packet rejected after handoff");
        Expect(simReplica.Begin(e2) && simReplica.AcceptSnapshot(e2, s3) && !simReplica.AcceptSnapshot(e1, s1),
            "sim: replica accepts terminal epoch 2 death and rejects delayed epoch 1 packet");

        // Simulate rapid reconnect generation tracking under packet reordering.
        var visits = new MemberVisit();
        var shuffledVisits = new (VisitStamp Stamp, int Visit, string Scene, int Slot, bool Connected)[]
        {
            (new VisitStamp(1, 3), 6, "Song_04", 2, true),
            (new VisitStamp(1, 1), 5, "Tut_01", 2, true),
            (new VisitStamp(1, 2), 5, "", 2, true),
            (new VisitStamp(2, 1), 1, "Tut_01", 2, true),
            (new VisitStamp(1, 9), 7, "Song_10", 2, true),
            (new VisitStamp(2, 2), 2, "Song_04", 2, true)
        };
        foreach (var v in shuffledVisits) visits.Apply(v.Stamp, v.Visit, v.Scene, v.Slot, v.Connected);
        Expect(visits.IsInScene("Song_04") && visits.Visit == 2 && visits.Slot == 2,
            "sim: reordered cross-generation visit stream converges to latest generation and visit");
    }),
    ("TeleportAndEncounterRanking", Expect =>
    {
        Expect(TeleportCommandParser.TryParseTarget(new[] { "/tp", "SilkHost" }, out var simple, out _) && simple == "SilkHost",
            "unquoted teammate name parses cleanly");
        Expect(TeleportCommandParser.TryParseTarget(new[] { "/tp", "\"Silk", "Host", "Two\"" }, out var quoted, out _) && quoted == "Silk Host Two",
            "quoted teammate name with spaces parses cleanly");
        Expect(TeleportCommandParser.TryParseTarget(new[] { "/tp", "'Hornet One'" }, out var singleQuoted, out _) && singleQuoted == "Hornet One",
            "single-quoted teammate name parses cleanly");
        Expect(!TeleportCommandParser.TryParseTarget(new[] { "/tp" }, out _, out _), "missing argument is rejected");
        Expect(!TeleportCommandParser.TryParseTarget(new[] { "/tp", "Two", "Words" }, out _, out _), "unquoted spaces are rejected");
        Expect(!TeleportCommandParser.TryParseTarget(new[] { "/tp", "\"Unclosed" }, out _, out _), "unclosed quote is rejected");

        var roster = new (ushort Id, string Name)[] { (1, "SilkHost"), (2, "SilkGuest"), (3, "Hornet Prime") };
        Expect(TeleportCommandParser.TryResolveTarget("silkhost", roster, out var id1, out var name1, out _) && id1 == 1 && name1 == "SilkHost",
            "exact case-insensitive match resolves uniquely");
        Expect(TeleportCommandParser.TryResolveTarget("Hornet", roster, out var id3, out var name3, out _) && id3 == 3 && name3 == "Hornet Prime",
            "unique prefix match resolves cleanly");
        Expect(!TeleportCommandParser.TryResolveTarget("Silk", roster, out _, out _, out var ambig) && ambig.Contains("SilkHost"),
            "ambiguous prefix reports matching candidates");
        Expect(!TeleportCommandParser.TryResolveTarget("Missing", roster, out _, out _, out _), "unknown teammate is rejected");
        Expect(!TeleportCommandParser.TryResolveTarget("SilkHost", Array.Empty<(ushort, string)>(), out _, out _, out _), "empty room is rejected");

        // Entry-gate ranking avoids special/cutscene/respawn-mutating index-0 gates in SceneTeleportMap.
        Expect(TeleportCommandParser.SelectEntryGate(new[] { "door_caravanTravelEnd", "right1", "left1", "door2" }) == "right1",
            "Coral_Judge_Arena skips door_caravanTravelEnd (which overwrites respawnScene) in favor of a plain cardinal gate");
        Expect(TeleportCommandParser.SelectEntryGate(new[] { "door_slabCaged", "right8", "left1" }) == "right8",
            "Slab_03 skips door_slabCaged in favor of a plain cardinal gate");
        Expect(TeleportCommandParser.SelectEntryGate(new[] { "door_curseSequenceEnd", "left1" }) == "left1",
            "Shellwood_25b skips door_curseSequenceEnd in favor of left1");
        Expect(TeleportCommandParser.SelectEntryGate(new[] { "door_wakeTiedUp", "bot1" }) == "bot1",
            "Bay_Pirate_Intro skips door_wakeTiedUp in favor of bot1");
        Expect(TeleportCommandParser.SelectEntryGate(new[] { "door_arriveFromTower", "door1", "top1", "left1" }) == "top1",
            "Cog_Dancers skips door_arriveFromTower and door1 in favor of plain cardinal top1");
        Expect(TeleportCommandParser.SelectEntryGate(new[] { "door_fastTravelExit", "left1", "right1" }) == "left1",
            "Bellway scenes skip door_fastTravelExit in favor of plain cardinal left1");
        Expect(TeleportCommandParser.SelectEntryGate(new[] { "door_caravanTravelEnd", "door1", "door2" }) == "door1",
            "scenes without cardinal gates prefer plain doorN over door_caravanTravelEnd");
        Expect(TeleportCommandParser.SelectEntryGate(new[] { "door_memoryEnd", "bot_sub", "door_fastTravelExit" }) == "bot_sub",
            "Bay_Treasure_Island prefers directional bot_sub over door_memoryEnd");
        Expect(TeleportCommandParser.SelectEntryGate(new[] { "bot1 firstEntry", "left_firstEntrance", "right_cutsceneEntry", "door1" }) == "door1",
            "firstEntry/firstEntrance/cutsceneEntry directional variants do not beat a plain doorN");
        Expect(TeleportCommandParser.SelectEntryGate(new[] { "door_test", "door_entry" }) == "door_entry",
            "Abyss_Cocoon prefers generic door_entry over door_test");
        Expect(TeleportCommandParser.SelectEntryGate(new[] { "door_wakeOnGround" }) == "door_wakeOnGround",
            "scenes with only a special gate fall back to it cleanly");
        Expect(TeleportCommandParser.SelectEntryGate(new[] { "", "left1" }) == "left1",
            "empty gate entries are skipped");
        Expect(TeleportCommandParser.SelectEntryGate(Array.Empty<string>()) == null &&
            TeleportCommandParser.SelectEntryGate(null) == null,
            "null or empty gate lists return null");

        // Server target evaluation never falls back to scene origin (0, 0) when coordinates are missing.
        Expect(TeleportCommandParser.EvaluateServerTarget(1, 2, false, "Peak_04", true, 128f, 20f) == TeleportResult.TargetMissing,
            "disconnected or missing target returns TargetMissing");
        Expect(TeleportCommandParser.EvaluateServerTarget(1, 1, true, "Peak_04", true, 128f, 20f) == TeleportResult.SameTarget,
            "self teleport request returns SameTarget");
        Expect(TeleportCommandParser.EvaluateServerTarget(1, 2, true, "", true, 128f, 20f) == TeleportResult.TargetBusy &&
            TeleportCommandParser.EvaluateServerTarget(1, 2, true, null, true, 128f, 20f) == TeleportResult.TargetBusy,
            "target without an active scene returns TargetBusy");
        Expect(TeleportCommandParser.EvaluateServerTarget(1, 2, true, "Peak_05d", false, 0f, 0f) == TeleportResult.TargetBusy,
            "target without reported scene position returns TargetBusy instead of granting (0, 0) void origin");
        Expect(TeleportCommandParser.EvaluateServerTarget(1, 2, true, "Peak_05d", true, float.NaN, 190f) == TeleportResult.TargetBusy &&
            TeleportCommandParser.EvaluateServerTarget(1, 2, true, "Peak_05d", true, 190f, float.PositiveInfinity) == TeleportResult.TargetBusy &&
            TeleportCommandParser.EvaluateServerTarget(1, 2, true, "Peak_05d", true, 5000f, 190f) == TeleportResult.TargetBusy,
            "non-finite or out-of-range coordinates return TargetBusy");
        Expect(TeleportCommandParser.EvaluateServerTarget(1, 2, true, "Peak_05d", true, 180.5f, 192.2f) == TeleportResult.Granted,
            "connected teammate with valid scene coordinates is Granted");

        var enc = new EncounterLedger(EncounterCatalog.Song04);
        var host = new SceneParticipant(1, 10, 5);
        var guest = new SceneParticipant(2, 11, 6);
        Expect(enc.Enter(host) && enc.Enter(guest) && enc.Admit(host, 0, 0) == EncounterAdmission.NewAuthority &&
            enc.Admit(guest, enc.Epoch, enc.Snapshot!.Attempt) == EncounterAdmission.Joined,
            "encounter ranking initializes with first entrant and admits second entrant");
        Expect(enc.Ranking.Settle(new DamageFrom(host.Connection, host.Visit, 1), "SilkHost", 500, 100),
            "encounter ranking accepts >255 int damage totals");
        Expect(enc.Ranking.Settle(new DamageFrom(guest.Connection, guest.Visit, 1), "SilkGuest", 300, 50),
            "guest hit credits separately");
        Expect(enc.Leave(host) && enc.Ranking.Snapshot().Length == 2 && enc.Ranking.Snapshot()[0].Damage == 400,
            "authority handoff preserves encounter damage ranking across waves");
        Expect(enc.Withdraw(guest, enc.Epoch, enc.Snapshot!.Attempt) && enc.Ranking.Snapshot().Length == 0,
            "encounter retry clears prior attempt ranking");
    }),
    ("TeammateTeleportSequence", Expect =>
    {
        // 2-player room (1 teammate): always targets that sole teammate.
        var solo = new TeammateTeleportSequence(new Random(7));
        solo.Prepare(new ushort[] { 42 });
        Expect(solo.Count == 1 && solo.CurrentTarget == 42, "two-player room targets the sole online teammate");
        Expect(!solo.Complete(41) && solo.Count == 1 && solo.CurrentTarget == 42, "wrong target completion does not advance sequence");
        Expect(solo.Complete(42) && solo.Count == 0, "completing the current target advances sequence");
        solo.Prepare(new ushort[] { 42, 42 });
        Expect(solo.Count == 1 && solo.CurrentTarget == 42, "two-player room wraps cleanly and deduplicates IDs");

        // 3-player room (2 teammates): visits both once per round, appends newcomers, avoids back-to-back wrap repeat.
        var trio = new TeammateTeleportSequence(new Random(11));
        trio.Prepare(new ushort[] { 2, 3 });
        var firstRound = trio.Targets.ToArray();
        Expect(firstRound.Length == 2 && firstRound.Distinct().Count() == 2 &&
            firstRound.Contains((ushort)2) && firstRound.Contains((ushort)3),
            "three-player room queues both teammates once in random order");
        Expect(trio.Complete(firstRound[0]), "completing first target pops it");
        // Calling Prepare before completing the second target preserves the remaining target and appends newcomers.
        trio.Prepare(new ushort[] { 3, 2, 4 });
        Expect(trio.Targets.SequenceEqual(new[] { firstRound[1], (ushort)4 }),
            "newly joined teammate is appended to the active round without disturbing remaining targets");
        Expect(trio.Complete(firstRound[1]) && trio.Complete(4) && trio.Count == 0,
            "remaining and newly joined teammates complete in sequence");
        trio.Prepare(new ushort[] { 2, 3, 4 });
        Expect(trio.Count == 3 && trio.Targets.Distinct().Count() == 3 && trio.CurrentTarget != 4,
            "next round covers all teammates once and avoids repeating the immediately preceding target");

        // Departed teammates are removed without skipping remaining targets.
        var depart = new TeammateTeleportSequence(new Random(13));
        depart.Prepare(new ushort[] { 2, 3, 4 });
        Expect(depart.Complete(depart.CurrentTarget), "first target completes");
        var remaining = depart.Targets.ToArray();
        ushort departed = remaining[0];
        depart.Prepare(remaining.Skip(1));
        Expect(depart.Targets.SequenceEqual(remaining.Skip(1)) && !depart.Targets.Contains(departed),
            "departed teammate is removed without skipping remaining queued targets");

        // All remaining targets departing while earlier targets stay online starts a fresh round.
        var reshuffle = new TeammateTeleportSequence(new Random(17));
        reshuffle.Prepare(new ushort[] { 2, 3 });
        ushort visited = reshuffle.CurrentTarget;
        Expect(reshuffle.Complete(visited), "visited target completes");
        reshuffle.Prepare(new[] { visited });
        Expect(reshuffle.Count == 1 && reshuffle.CurrentTarget == visited,
            "when all unvisited teammates leave, remaining online teammate starts a fresh round");

        // Empty room clears sequence state completely.
        reshuffle.Prepare(Array.Empty<ushort>());
        Expect(reshuffle.Count == 0, "empty room clears sequence");

        // Multi-seed check: 3-player room never repeats back-to-back on round wrap and covers both initial orders.
        var seenFirst = new HashSet<ushort>();
        for (int seed = 0; seed < 40; seed++)
        {
            var seq = new TeammateTeleportSequence(new Random(seed));
            seq.Prepare(new ushort[] { 10, 20 });
            ushort a = seq.CurrentTarget;
            seenFirst.Add(a);
            Expect(seq.Complete(a), "seed round1 first");
            seq.Prepare(new ushort[] { 10, 20 });
            ushort b = seq.CurrentTarget;
            Expect(b != a && seq.Complete(b), "seed round1 second visits the other teammate");
            seq.Prepare(new ushort[] { 10, 20 });
            Expect(seq.CurrentTarget != b, "round2 start avoids repeating the just-completed teammate");
        }
        Expect(seenFirst.Count == 2, "initial round randomizes which teammate comes first across seeds");

        // 4-player room wrap visits all non-repeating starts across seeds.
        var seenWrapStarts = new HashSet<ushort>();
        for (int seed = 0; seed < 60; seed++)
        {
            var seq = new TeammateTeleportSequence(new Random(seed));
            seq.Prepare(new ushort[] { 1, 2, 3 });
            ushort last = 0;
            while (seq.Count > 0)
            {
                last = seq.CurrentTarget;
                Expect(seq.Complete(last), "complete 4-player round1 target");
            }
            seq.Prepare(new ushort[] { 1, 2, 3 });
            Expect(seq.Count == 3 && seq.Targets.Distinct().Count() == 3 && seq.CurrentTarget != last,
                "4-player wrap stays a full permutation without back-to-back repeat");
            if (last == 3) seenWrapStarts.Add(seq.CurrentTarget);
        }
        Expect(seenWrapStarts.Contains(1) && seenWrapStarts.Contains(2),
            "4-player round wrap randomizes across all other teammates");
    }),
    ("Playtest018Regressions", Expect =>
    {
        // #1 High Halls Forum additive subscene mapping & defeat catalog coverage
        var hangEncounters = EncounterCatalog.ForScene("Hang_04");
        var forum = hangEncounters.SingleOrDefault(e => e.Id == 130);
        Expect(forum != null && forum.Scene == "Hang_04" && forum.SimulationScene == "Hang_04_boss",
            "Hang_04 hosts High Halls Forum encounter 130 with simulation scene Hang_04_boss");
        Expect(EncounterCatalog.ForScene("Hang_04_boss").Length == 0,
            "additive subscene Hang_04_boss is not registered as an active host scene");
        Expect(EncounterCatalog.Definitions.All(e => !e.Scene.EndsWith("_boss", StringComparison.OrdinalIgnoreCase)),
            "no EncounterDefinition registers an additive *_boss scene as its active host Scene");
        Expect(EncounterDefeatCatalog.TryGetById(ProgressId.ArenaHang04Forum, out var hangDefeat) &&
            hangDefeat.BlocksScene("Hang_04") && hangDefeat.BlocksScene("Hang_04_boss"),
            "ArenaHang04Forum defeat source blocks both host scene Hang_04 and additive Hang_04_boss");
        Expect(EncounterDefeatCatalog.All.All(source => source.Scenes.All(scene =>
            !scene.EndsWith("_boss", StringComparison.OrdinalIgnoreCase) ||
            source.BlocksScene(scene.Substring(0, scene.Length - 5)))),
            "every EncounterDefeatSource covering a *_boss additive scene also blocks its parent scene");

        // #2 Whiteward Surgeon's Key progress catalog entry
        Expect(ProgressCatalog.Contains(ProgressId.WardBossKey),
            "ProgressCatalog includes WardBossKey (Surgeon's Key)");
        var wardKey = ProgressCatalog.Pickups.SingleOrDefault(p => p.Id == ProgressId.WardBossKey);
        Expect(wardKey.Id == ProgressId.WardBossKey && wardKey.Scene == "Ward_07" &&
            wardKey.Item == "Ward Boss Key" && wardKey.PlayerDataBool == "collectedWardBossKey" &&
            wardKey.AlternatePaths.Length == 1,
            "WardBossKey pickup defines Ward_07 primary + return-corpse paths and collectedWardBossKey flag");

        // #4 Expanded local traversal/trap rules
        Expect(LocalTraversalRules.IsLocal("Centipede Trap") && LocalTraversalRules.IsLocal("Centipede Trap (2)") &&
            LocalTraversalRules.IsLocal("Spike Lazy Flyer") && LocalTraversalRules.IsLocal("Pierce Dmg Receiver") &&
            LocalTraversalRules.IsLocal("Music Box Bell") && LocalTraversalRules.IsLocal("Music Box Bell (1)"),
            "environmental traps and pogo bells always run locally");
        Expect(LocalTraversalRules.IsIndestructibleTrapHp(999999) && LocalTraversalRules.IsIndestructibleTrapHp(9999999) &&
            !LocalTraversalRules.IsIndestructibleTrapHp(5000),
            "indestructible trap HP threshold isolates traps without catching normal bosses");
        Expect(LocalTraversalRules.IsHeroCorpseName("Hornet Cocoon Corpse") &&
            LocalTraversalRules.IsHeroCorpseName("Hornet Cocoon Corpse(Clone)") &&
            LocalTraversalRules.IsHeroCorpseName("Hornet Cocoon Corpse (1)") &&
            !LocalTraversalRules.IsHeroCorpseName("SilkConnectRescueCocoon_1") &&
            !LocalTraversalRules.IsHeroCorpseName("Gloomfly Cocoon S (3)") &&
            !LocalTraversalRules.IsHeroCorpseName("") &&
            !LocalTraversalRules.IsHeroCorpseName(null),
            "hero death cocoon name matching covers native clones without matching rescue or enemy cocoons");
        Expect(LocalTraversalRules.IsLocal("Hornet Cocoon Corpse") && LocalTraversalRules.IsLocal("Hornet Cocoon Corpse(Clone)"),
            "native death cocoon is always classified as strictly local");
        Expect(LocalTraversalRules.CanLocalHeroHitDeathCocoon(
            isHeroCorpse: true, isRemoteReplay: false, isLocalHeroAttack: true,
            localHeroDead: false, localRescueInactive: false, localSpectating: false),
            "living playable local hero attack can break own death cocoon");
        Expect(!LocalTraversalRules.CanLocalHeroHitDeathCocoon(
            isHeroCorpse: true, isRemoteReplay: false, isLocalHeroAttack: false,
            localHeroDead: false, localRescueInactive: false, localSpectating: false),
            "remote player attack or detached remote effect cannot break local death cocoon");
        Expect(!LocalTraversalRules.CanLocalHeroHitDeathCocoon(
            isHeroCorpse: true, isRemoteReplay: true, isLocalHeroAttack: true,
            localHeroDead: false, localRescueInactive: false, localSpectating: false),
            "forwarded authority hit replay cannot break local death cocoon");
        Expect(!LocalTraversalRules.CanLocalHeroHitDeathCocoon(
            isHeroCorpse: true, isRemoteReplay: false, isLocalHeroAttack: true,
            localHeroDead: true, localRescueInactive: false, localSpectating: false),
            "dead local hero state blocks death cocoon break so rosaries cannot be lost");
        Expect(!LocalTraversalRules.CanLocalHeroHitDeathCocoon(
            isHeroCorpse: true, isRemoteReplay: false, isLocalHeroAttack: true,
            localHeroDead: false, localRescueInactive: true, localSpectating: false),
            "downed or bench-returning rescue state blocks death cocoon break");
        Expect(!LocalTraversalRules.CanLocalHeroHitDeathCocoon(
            isHeroCorpse: true, isRemoteReplay: false, isLocalHeroAttack: true,
            localHeroDead: false, localRescueInactive: false, localSpectating: true),
            "spectating state blocks death cocoon break");
        Expect(LocalTraversalRules.CanLocalHeroHitDeathCocoon(
            isHeroCorpse: false, isRemoteReplay: true, isLocalHeroAttack: false,
            localHeroDead: true, localRescueInactive: true, localSpectating: true),
            "non-corpse HitResponse targets remain unaffected by death cocoon guard");

        // #5 Local disconnect cleanup prevents stale duplicate teammate entries across reconnects
        var visit = new MemberVisit();
        Expect(visit.Apply(new VisitStamp(1, 1), 1, "Ward_02", 1, true) && visit.Connected && visit.IsInScene("Ward_02"),
            "member visit begins connected in scene");
        Expect(visit.MarkDisconnectedLocally() && !visit.Connected && !visit.IsInScene("Ward_02") && visit.Scene.Length == 0,
            "local native disconnect immediately clears connected state and scene membership");
        Expect(!visit.MarkDisconnectedLocally(), "second local disconnect is idempotent");
        Expect(!visit.Apply(new VisitStamp(1, 2), 2, "Ward_02", 1, true),
            "stale same-connection packet cannot resurrect a locally disconnected member");
        Expect(visit.Apply(new VisitStamp(2, 1), 1, "Ward_02", 1, true) && visit.Connected,
            "new connection generation cleanly re-activates member slot");

        // #6 Promotion barrier rules prevent sole-successor deadlock on missing/failing checkpoints
        Expect(!PromotionBarrierRules.CanFallbackMissingCheckpoint(0.5f, hasPendingWork: false),
            "missing checkpoint waits during initial grace window for chunked delivery");
        Expect(!PromotionBarrierRules.CanFallbackMissingCheckpoint(3.0f, hasPendingWork: true),
            "missing checkpoint waits while pending snapshot/checkpoint work remains queued");
        Expect(PromotionBarrierRules.CanFallbackMissingCheckpoint(PromotionBarrierRules.MissingCheckpointGraceSeconds, hasPendingWork: false),
            "missing checkpoint falls back cleanly after grace window when no pending work remains");
        Expect(!PromotionBarrierRules.CanFallbackRestoreFailure(1.0f) &&
            PromotionBarrierRules.CanFallbackRestoreFailure(PromotionBarrierRules.RestoreFailureGraceSeconds),
            "restore failure falls back after bounded grace window");
        Expect(!PromotionBarrierRules.CanDropStuckPending(1.0f) &&
            PromotionBarrierRules.CanDropStuckPending(PromotionBarrierRules.RestoreFailureGraceSeconds),
            "unresolvable pending snapshots drop after bounded grace window");
    })
};

if (listMode)
{
    if (jsonMode) Console.WriteLine(JsonSerializer.Serialize(groups.Select(g => g.Name).ToArray()));
    else foreach (var g in groups) Console.WriteLine(g.Name);
    return 0;
}

var selected = string.IsNullOrEmpty(filter)
    ? groups
    : groups.Where(g => g.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

if (selected.Count == 0)
{
    Console.Error.WriteLine($"No rule groups matched filter '{filter}'.");
    return 2;
}

var totalTimer = Stopwatch.StartNew();
var groupResults = new List<object>();
int totalPassed = 0;
int totalFailed = 0;

foreach (var (name, body) in selected)
{
    var sw = Stopwatch.StartNew();
    int passed = 0;
    var failures = new List<string>();
    void Check(bool condition, string scenario)
    {
        if (condition) passed++;
        else failures.Add(scenario);
    }
    try
    {
        body(Check);
    }
    catch (Exception ex)
    {
        failures.Add($"Unhandled {ex.GetType().Name}: {ex.Message}");
    }
    sw.Stop();
    totalPassed += passed;
    totalFailed += failures.Count;
    groupResults.Add(new
    {
        group = name,
        status = failures.Count == 0 ? "passed" : "failed",
        passed,
        failed = failures.Count,
        durationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
        failures
    });
    if (!jsonMode)
    {
        if (failures.Count == 0)
            Console.WriteLine($"{name}: {passed} checks passed ({sw.Elapsed.TotalMilliseconds:F1} ms).");
        else
            Console.WriteLine($"{name}: {passed} passed, {failures.Count} FAILED -> {string.Join("; ", failures)}");
    }
}

totalTimer.Stop();
if (jsonMode)
{
    var summary = new
    {
        status = totalFailed == 0 ? "passed" : "failed",
        passed = totalPassed,
        failed = totalFailed,
        total = totalPassed + totalFailed,
        durationMs = Math.Round(totalTimer.Elapsed.TotalMilliseconds, 2),
        groups = groupResults
    };
    Console.WriteLine(JsonSerializer.Serialize(summary));
}
else
{
    Console.WriteLine($"Total: {totalPassed} passed, {totalFailed} failed ({totalTimer.Elapsed.TotalMilliseconds:F1} ms).");
}
return totalFailed == 0 ? 0 : 1;

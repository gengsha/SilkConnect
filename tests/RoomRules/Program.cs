using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using SilkConnect.Combat;
using SilkConnect.Progress;
using SilkConnect.Room;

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
    ("BossOutcomeRules", Expect =>
    {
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
        Expect(frames.Store(4, 8, 2, 4, "second"), "per-actor sequence does not starve slower actor");
        Expect(!frames.Store(4, 8, 1, 699, "stale"), "reordered frame cannot replace a newer checkpoint");
        Expect(!frames.Store(4, 8, 1, 700, "duplicate"), "duplicate frame cannot replace checkpoint");
        frames.Follow(4, 9);
        Expect(frames.Snapshot().Count() == 2, "handoff retains all actors in the same attempt");
        Expect(!frames.Store(4, 8, 3, 900, "old-owner"), "old authority cannot introduce new actor after handoff");
        Expect(frames.Store(4, 9, 1, 2, "promoted"), "new authority sequence may restart below old sequence");
        Expect(frames.Snapshot().Single(frame => frame.Entity == 1).Data == "promoted", "successor replaces only its actor");
        Expect(frames.Snapshot().Single(frame => frame.Entity == 2).Epoch == 8, "unsampled actor keeps its last known checkpoint");
        Expect(!frames.Store(3, 9, 1, 1000, "old-attempt"), "old attempt is rejected");
        frames.Follow(5, 10);
        Expect(!frames.Snapshot().Any(), "retry clears all prior attempt checkpoints");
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
    }),
#if WITH_SSMP
    ("CombatPacketWire", SilkConnect.Tests.CombatPacketRules.Run),
    ("CombatTimingWindow", SilkConnect.Tests.CombatPacketRules.Timing),
#endif
    ("CombatFraming", Expect =>
    {
        var data = new byte[6000]; new Random(29).NextBytes(data);
        var stream = Guid.NewGuid();
        var parts = DatagramFragments.Split(data, stream, 1, 1200);
        Expect(parts.Length > 1 && parts.All(part => part.Length <= 1200), "bounded datagram fragments");
        var receiver = new DatagramFragments.Receiver();
        byte[]? complete = null;
        foreach (var part in parts.Reverse()) complete = receiver.Accept(part, part.Length, 0) ?? complete;
        Expect(complete != null && complete.SequenceEqual(data), "out of order reconstruction");
        Expect(parts.All(part => receiver.Accept(part, part.Length, .1) == null), "duplicate frame cannot replay");
        var missing = DatagramFragments.Split(data, stream, 2, 1200);
        foreach (var part in missing.Skip(1)) Expect(receiver.Accept(part, part.Length, .2) == null, "missing fragment cannot become a packet");
        var next = DatagramFragments.Split(data, stream, 3, 1200);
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
        Expect(conflict.Skip(1).All(part => receiver.Accept(part, part.Length, 3) == null), "conflicting duplicate poisons only its frame");
        Expect(!DatagramFragments.IsFragment(new byte[4], 4), "native small packet remains native");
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
            !PlayerAnimationState.TryDecode("anim/1|1|0|24|2|4|Run", out _), "reject invalid compact animation time or flags");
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
        var ledger = new WorldCombatLedger();
        var host = new SceneParticipant(1, 10, 1);
        var guest = new SceneParticipant(2, 20, 2);
        WorldEntityState State(uint life, uint revision, int hp, EnemyLife phase = EnemyLife.Alive) =>
            new(100, life, revision, "Boss[0]", "Boss", false, hp, phase);
        Expect(ledger.Enter(host) && ledger.Enter(guest), "scene membership");
        Expect(!ledger.Publish(host, 1, State(1, 1, 100)), "baseline barrier");
        Expect(ledger.Acknowledge(host, 1), "authority ready");
        Expect(ledger.Publish(host, 1, State(1, 1, 100)), "initial lifecycle");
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
        Expect(EncounterCatalog.Definitions.Count(definition => definition.NativeBoss == null) == 57, "57 nonempty controllers, Mother kept in dedicated adapter");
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
            ProgressCatalog.Unlocks.Count(source => source.Flag == null) == 6 &&
            ProgressCatalog.Unlocks.Where(source => source.Flag != null).Select(source => source.Flag).Distinct().Count() == 6,
            "each base crest and silk skill maps to its own native unlock");
        Expect(ProgressCatalog.Unlocks.Select(source => source.Id).Distinct().Count() == 12 &&
            ProgressCatalog.Unlocks.Select(source => source.Asset).Distinct().Count() == 12 &&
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
            ProgressCatalog.GatedAbilities.Length == 6 && ProgressCatalog.GatedAbilities.Select(source => source.Receipt).Distinct().Count() == 6 &&
            ProgressCatalog.GatedAbilities.Select(source => source.NativeFlag).Distinct().Count() == 6 &&
            ProgressCatalog.GatedAbilities.All(source => ProgressCatalog.Contains(source.Id)),
            "chapter-key gated abilities have stable, independent eligibility receipts and native flags");
        Expect(ProgressCatalog.AllowsUntrustedGuestProgress(ProgressId.DriftersCloak) &&
            ProgressCatalog.AllowsUntrustedGuestProgress(ProgressId.QuestBrollyGet) &&
            !ProgressCatalog.AllowsUntrustedGuestProgress(ProgressId.NeedleStrike),
            "Brolly ability and completion claims are the only guest-origin progress trusted without the opt-in");
        Expect(ProgressCatalog.MovementAbilities.Single(source => source.Id == ProgressId.SilkSoar).RemoteReceipt == "Abyss/SilkSoarEligibility",
            "protocol 16 Silk Soar receipt survives the Route B ability catalog move");
        Expect(ProgressCatalog.ShopMaps.Length == 14 && ProgressCatalog.ShopMaps.Select(map => map.Asset).Distinct().Count() == 14 &&
            ProgressCatalog.ShopMaps.Select(map => map.Flag).Distinct().Count() == 14 &&
            ProgressCatalog.ShopMaps.Select(map => map.Id).Distinct().Count() == 14 && ProgressCatalog.ShopMaps.All(map => ProgressCatalog.Contains(map.Id)),
            "the fourteen Mapper shop assets have independent source IDs and native flags");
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
        Expect(simpleKeys == 4 && craftmetals == 8 && paleOils == 3 && memoryLockets == 20,
            "complete non-currency collectable counts match 4 Simple Keys, 8 Craftmetal, 3 Pale Oils, 20 Memory Lockets");

        Expect(ProgressCatalog.Upgrades.Count(u => u.Kind == UpgradeKind.ToolPouch) == 4 &&
            ProgressCatalog.Upgrades.Count(u => u.Kind == UpgradeKind.ToolKit) == 4,
            "complete upgrade catalog has 4 Tool Pouch and 4 Tool Kit sources");
        Expect(ProgressCatalog.Fragments.Count(f => f.Kind == FragmentKind.Mask) == 20 &&
            ProgressCatalog.Fragments.Count(f => f.Kind == FragmentKind.Spool) == 18,
            "complete fragment catalog has 20 Mask Shards and 18 Spool Fragments");

        Expect(ProgressCatalog.Tools.Length == 55 &&
            ProgressCatalog.Tools.Select(t => t.Asset).Distinct().Count() == 55 &&
            ProgressCatalog.Tools.All(t => t.Asset is not ("Extractor" or "Silk Snare" or "WebShot Forge" or "WebShot Architect" or "WebShot Weaver")),
            "tool catalog has all 55 permanent non-story non-exclusive Red/Blue/Yellow tools");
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

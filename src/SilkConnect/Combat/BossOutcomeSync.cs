#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Combat;

// Universal Boss outcome, explicit journal, EDE setPlayerDataBool, and per-player
// aftermath cue synchronization across all 47 Silksong Bosses (Protocol 62).
// Policy confirmed from refined 47-Boss static scan (20261207T155100Z-b84c2e91):
// - Pure-flag Bosses broadcast authoritative
//   PlayerData defeat flags and release standard BG Control gates on peers.
// - The 12 H5 per-player aftermath Bosses (Silk Heart / Memory Heart / Bind / Extract)
//   NEVER overwrite peer defeat flags remotely; instead they relay safe native local
//   continuation triggers (e.g. SILK HEART APPEAR / WARD TRAPDOOR OPEN) so each
//   player completes their own interaction and collects their own reward.
internal static class BossOutcomeSync
{
    internal const byte AwardJournalKill = 1;
    internal const byte AwardJournalComplete = 2;
    internal const byte AwardDefeatFlag = 3;
    internal const byte AwardAftermathEvent = 4;
    internal const byte AwardLocalCorpse = 5;

    // All 45 distinct scenes hosting the 47 canonical Bosses (+ additive Boss scenes).
    private static readonly HashSet<string> BossScenes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Bone_05", "Bone_05_boss", "Bellway_Centipede_Arena", "Bonetown", "Bonetown_boss", "Bone_15",
        "Bone_East_08", "Bone_East_08_boss_golem", "Bone_East_08_boss_beastfly",
        "Ward_02", "Ward_02_boss", "Cog_Dancers", "Cog_Dancers_boss",
        "Greymoor_05", "Greymoor_05_boss", "Greymoor_08", "Greymoor_08_boss",
        "Belltown_Shrine", "Ant_19", "Peak_07", "Clover_10", "Clover_19",
        "Coral_11", "Coral_27", "Coral_29", "Coral_33", "Coral_39", "Coral_Judge_Arena",
        "Dock_09", "Library_13", "Shadow_18", "Shellwood_18", "Shellwood_22", "Shellwood_11b_memory",
        "Slab_10b", "Slab_16b", "Tut_03", "Weave_03", "Memory_Ant_Queen", "Memory_Coral_Tower",
        "Organ_01", "Room_CrowCourt_02", "Dust_Chef", "Bone_Steel_Servant", "Crawl_10",
        "Abyss_Cocoon", "Cradle_03", "Hang_07", "Hang_17b", "Bone_East_12", "Bone_East_18b",
        "Song_Tower_01", "Belltown_08", "Crawl_04", CombatCatalog.BlueAngelScene,
        EncounterCatalog.FortHulkScene, EncounterCatalog.ArmadaScene, EncounterCatalog.TownAssaultScene,
        NativeBossCatalog.TreasureScene, NativeBossCatalog.WhaleScene, NativeBossCatalog.GullScene
    };

    private static readonly int CoralKingExitHash = EventRegister.GetEventHashCode(BossOutcomeRules.CoralKingExitEvent);
    private static readonly Dictionary<int, string> ObservedAftermathByHash = new();

    private static readonly FieldInfo? EdeSetPdBoolField = AccessTools.Field(typeof(EnemyDeathEffects), "setPlayerDataBool");
    private static readonly FieldInfo? EdeJournalRecordField = AccessTools.Field(typeof(EnemyDeathEffects), "journalRecord");
    private static readonly FieldInfo? EdeAwardFullJournalField = AccessTools.Field(typeof(EnemyDeathEffects), "awardFullJournalEntry");
    private static readonly FieldInfo? EdeCorpsePrefabField = AccessTools.Field(typeof(EnemyDeathEffects), "corpsePrefab");
    private static readonly FieldInfo? EdeCorpseSpawnPointField = AccessTools.Field(typeof(EnemyDeathEffects), "corpseSpawnPoint");
    private static readonly FieldInfo? EdeCorpseRecyclableField = AccessTools.Field(typeof(EnemyDeathEffects), "isCorpseRecyclable");

    private static GameObject? localBellCorpse, localMoorwingCorpse, localGiantConchflyCorpse;
    private static GameObject? localBlueAngelCorpse;
    private static bool giantConchflyMourningPending;
    private static PlayMakerFSM? phantom, phantomStage;
    private static bool phantomPending, phantomLocal;

    // Visitors who fought the boss get their own authored pickup on the corpse.
    // Keep the ledger fact pending until they collect it or leave the room.
    internal static bool BlueAngelLocalRewardPending => localBlueAngelCorpse != null && localBlueAngelCorpse.activeInHierarchy;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameObject, object> localAftermath = new();
    private static readonly object LocalMarker = new();

    internal static bool IsLocalAftermathEffect(GameObject? source)
    {
        if (source == null) return false;
        for (var node = source.transform; node != null; node = node.parent)
            if (localAftermath.TryGetValue(node.gameObject, out _)) return true;
        return false;
    }

    private static void MarkLocalAftermath(GameObject corpse)
    {
        if (BeastflyHunt.Assisting && corpse.name == "Corpse Giant Bone Flyer Quest(Clone)")
            corpse.transform.Find("Item Chunk/Collectable Item Pickup")?.gameObject.SetActive(false);
        if (!localAftermath.TryGetValue(corpse, out _)) localAftermath.Add(corpse, LocalMarker);
        if (TestRuntime.IsRoomTest) log?.Invoke($"[boss-outcome] local aftermath owns effects corpse={corpse.name}");
    }
    internal static bool BellEndingInProgress => localBellCorpse != null && localBellCorpse.activeInHierarchy;
    private static Action<WorldAuxPacket>? sendPacket;
    private static Action<string>? log;
    private static bool installed, replaying;
    private static uint sequence;
    private static readonly HashSet<string> sentInVisit = new(StringComparer.Ordinal);
    private static readonly HashSet<string> appliedInVisit = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (WorldAuxPacket Packet, float Deadline)> pendingCorpses = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (GameObject Prefab, Vector3 SpawnPoint, bool Recyclable)> localCorpseTemplates = new(StringComparer.Ordinal);

    private static PlayMakerFSM? assistingStage;

    internal static void CheckTormentedOutro(Fsm fsm, FsmState state)
    {
        // SwitchState sets ActiveState before EnterState. Route the clone's NEXT
        // transition, not just the actions, so the native release timer can finish.
        if (fsm.Name != "Control" || fsm.GameObject == null || fsm.GameObject.name != "Corpse Tormented Trobbio(Clone)") return;
        if (state.Name == "Dialogue Pause" && fsm.GetState(assistingStage != null ? "Spawn Pause" : "Complete Quest") is { } next)
        {
            foreach (var edge in state.Transitions)
                if (edge.EventName == "NEXT") { edge.ToState = next.Name; edge.ToFsmState = next; }
        }
        else if (state.Name == "Spawn Item" && assistingStage != null && assistingStage.ActiveStateName == "Preparing Stage")
            assistingStage.SetState("End Battle");
    }

    // Mirror only the two combat roots. Leave Control in Preparing Stage: its
    // Trobbio Ready 2 transition would write a local kill and spawn a reward.
    internal static bool TryAssistTormentedStage()
    {
        var stage = FindSceneFsm("Grand Stage Scene[0]", "Control");
        if (stage == null || stage.ActiveStateName != "Preparing Stage" ||
            stage.transform.Find("Second_Stage") is not { } prep ||
            stage.transform.Find("Third_Stage_refight") is not { } set ||
            stage.transform.Find("Boss Scene TormentedTrobbio") is not { } fight) return false;
        assistingStage = stage;
        prep.gameObject.SetActive(false);
        set.gameObject.SetActive(true);
        fight.gameObject.SetActive(true);
        return true;
    }

    private static bool BeforePlayerDataSetBool(string boolName, bool value) =>
        !value || (boolName != "encounteredTormentedTrobbio" || assistingStage == null) &&
        (boolName != BossOutcomeRules.BeastflyFlag || !BeastflyHunt.Assisting);

    internal static bool IsBossScene(string scene) => !string.IsNullOrEmpty(scene) && BossScenes.Contains(scene);

    internal static void Install(Harmony harmony, Action<WorldAuxPacket> send, Action<string> logger)
    {
        sendPacket = send;
        log = logger;
        if (installed) return;
        installed = true;

        PatchTypeOnEnter(harmony, "RecordJournalKill", nameof(AfterRecordJournalKill));
        PatchTypeOnEnter(harmony, "RecordJournalKillV2", nameof(AfterRecordJournalKillV2));
        PatchTypeOnEnter(harmony, "CompleteJournalRecord", nameof(AfterCompleteJournalRecord));
        PatchTypeOnEnter(harmony, "CompleteJournalRecordV2", nameof(AfterCompleteJournalRecord));

        if (AccessTools.Method(typeof(PlayerData), nameof(PlayerData.SetBool), new[] { typeof(string), typeof(bool) }) is { } setBool)
            harmony.Patch(setBool, prefix: new HarmonyMethod(typeof(BossOutcomeSync), nameof(BeforePlayerDataSetBool)),
                postfix: new HarmonyMethod(typeof(BossOutcomeSync), nameof(AfterPlayerDataSetBool)));

        ObservedAftermathByHash.Clear();
        foreach (string name in BossOutcomeRules.GeneralAftermathEvents)
            ObservedAftermathByHash[EventRegister.GetEventHashCode(name)] = name;
        foreach (string name in BossOutcomeRules.ScopedAftermathEvents)
            ObservedAftermathByHash[EventRegister.GetEventHashCode(name)] = name;

        // Patch the int-hash overload because SendEventToRegisterDelay bypasses the string overload
        // and calls EventRegister.SendEvent(int, GameObject) directly, while the string overload
        // also delegates to this int-hash entry point.
        if (AccessTools.Method(typeof(EventRegister), nameof(EventRegister.SendEvent), new[] { typeof(int), typeof(GameObject) }) is { } sendEventHash)
            harmony.Patch(sendEventHash, postfix: new HarmonyMethod(typeof(BossOutcomeSync), nameof(AfterEventRegisterSendHash)));
    }

    private static void PatchTypeOnEnter(Harmony harmony, string typeName, string postfixName)
    {
        var type = AccessTools.TypeByName(typeName);
        var method = type != null ? AccessTools.Method(type, "OnEnter", Type.EmptyTypes) : null;
        if (method != null)
            harmony.Patch(method, postfix: new HarmonyMethod(typeof(BossOutcomeSync), postfixName));
    }

    internal static void Reset()
    {
        phantom = phantomStage = null;
        phantomPending = phantomLocal = false;
        sentInVisit.Clear();
        appliedInVisit.Clear();
        localCorpseTemplates.Clear();
        pendingCorpses.Clear();
        NativeDeathPresentation.ResetLocalFinalHits();
        localBellCorpse = localMoorwingCorpse = localGiantConchflyCorpse = null;
        giantConchflyMourningPending = false;
        localBlueAngelCorpse = null;
    }

    internal static void CacheLocalCorpseSource(string scene, string objectPath, GameObject actor)
    {
        if (actor == null || !BossOutcomeRules.TryGetLocalCorpseAftermath(scene, objectPath, out _)) return;
        if (actor.GetComponent<EnemyDeathEffects>() is not { } effects || effects == null) return;
        if (EdeCorpsePrefabField?.GetValue(effects) is not GameObject prefab || prefab == null) return;
        var spawnPoint = EdeCorpseSpawnPointField?.GetValue(effects) is Vector3 offset ? offset : Vector3.zero;
        bool recyclable = EdeCorpseRecyclableField?.GetValue(effects) is true;
        localCorpseTemplates[objectPath] = (prefab, spawnPoint, recyclable);
    }

    internal static void ObserveAuthoritativeDeathEffects(EnemyDeathEffects effects, HealthManager health, GameObject? corpse)
    {
        if (replaying || effects == null || health == null) return;
        if (CombatRuntime.IsDedicatedBoss(health)) return;
        if (!WorldCombat.TryBossOutcomeContext(health.gameObject, out var basePacket)) return;
        if (basePacket.Scene == CombatCatalog.MotherScene || basePacket.Scene == "Bone_East_12") return;

        string actorPath = CombatSceneObjects.PathOf(health.transform);
        if (BossOutcomeRules.GetCorpsePresentation(basePacket.Scene, actorPath) is { } presentation)
        {
            if (corpse != null)
            {
                MarkLocalAftermath(corpse);
                if (actorPath == CombatCatalog.BlueAngelPath && basePacket.Scene == CombatCatalog.BlueAngelScene)
                    localBlueAngelCorpse = corpse;
            }
            var spawnPoint = EdeCorpseSpawnPointField?.GetValue(effects) is Vector3 offset ? offset : Vector3.zero;
            var origin = health.transform.TransformPoint(spawnPoint);
            bool useNativeCorpsePose = corpse != null && presentation.UseNativePose;
            var corpsePosition = useNativeCorpsePose ? corpse!.transform.position : origin;
            float facing = useNativeCorpsePose ? corpse!.transform.localScale.x : health.transform.localScale.x;
            Publish(basePacket, AwardLocalCorpse, actorPath,
                presentation.PlayOpeningEffects && effects.SkipKillFreeze,
                corpsePosition.x, corpsePosition.y, corpsePosition.z, facing);
        }

        string pdFlag = EdeSetPdBoolField?.GetValue(effects) as string ?? "";
        if (pdFlag.Length != 0 && BossOutcomeRules.IsSyncableDefeatFlag(pdFlag))
            Publish(basePacket, AwardDefeatFlag, pdFlag, false);

        if (EdeJournalRecordField?.GetValue(effects) is EnemyJournalRecord record && record != null && !string.IsNullOrEmpty(record.name))
        {
            // Relay standard death-effect journal records for Boss scenes, special-death Bosses, or EDE flag Bosses.
            bool isBossContext = health.hasSpecialDeath || pdFlag.Length != 0 || IsBossScene(basePacket.Scene);
            if (isBossContext)
            {
                bool full = EdeAwardFullJournalField?.GetValue(effects) is true;
                Publish(basePacket, full ? AwardJournalComplete : AwardJournalKill, record.name, true);
            }
        }
    }

    private static void AfterRecordJournalKill(FsmStateAction __instance) => PublishJournalKill(__instance, hasPopupOption: false);
    private static void AfterRecordJournalKillV2(FsmStateAction __instance) => PublishJournalKill(__instance, hasPopupOption: true);

    private static void PublishJournalKill(FsmStateAction action, bool hasPopupOption)
    {
        if (replaying || action == null) return;
        if (AccessTools.Field(action.GetType(), "Record")?.GetValue(action) is not FsmObject obj ||
            obj.Value is not EnemyJournalRecord record || record == null || string.IsNullOrEmpty(record.name)) return;
        if (!WorldCombat.TryBossOutcomeContext(action.Fsm?.GameObject, out var packet)) return;
        if (packet.Scope != 0 && action.Fsm?.Owner is PlayMakerFSM machine &&
            EncounterCatalog.ForScene(packet.Scene).FirstOrDefault(definition => definition.Id == packet.Scope)?.NativeBoss is { } profile &&
            profile.MatchesLocalJournalKill(machine.gameObject.scene.name, TransformPath.PathOf(machine.transform),
                machine.FsmName, action.State.Name, record.name)) return;
        // Each Phantom control runs its own Death Explode / RecordJournalKill.
        if (packet.Scene == BossOutcomeRules.PhantomScene && record.name == "Phantom") return;
        if (packet.Scene == NativeStageSync.TrobbioScene && action.State.Name == "Complete Quest" &&
            action.Fsm?.GameObject?.name == "Corpse Tormented Trobbio(Clone)") return;
        bool popup = !hasPopupOption || AccessTools.Field(action.GetType(), "ShowPopup")?.GetValue(action) is not FsmBool fb || fb.Value;
        Publish(packet, AwardJournalKill, record.name, popup);
    }

    private static void AfterCompleteJournalRecord(FsmStateAction __instance)
    {
        if (replaying || __instance == null) return;
        if (AccessTools.Field(__instance.GetType(), "Record")?.GetValue(__instance) is not FsmObject obj ||
            obj.Value is not EnemyJournalRecord record || record == null || string.IsNullOrEmpty(record.name)) return;
        bool popup = AccessTools.Field(__instance.GetType(), "ShowPopup")?.GetValue(__instance) is not FsmBool fb || fb.Value;
        if (!WorldCombat.TryBossOutcomeContext(__instance.Fsm?.GameObject, out var packet)) return;
        Publish(packet, AwardJournalComplete, record.name, popup);
    }

    private static void AfterPlayerDataSetBool(string boolName, bool value)
    {
        if (replaying || !value || string.IsNullOrEmpty(boolName) || !BossOutcomeRules.IsSyncableDefeatFlag(boolName)) return;
        if (!WorldCombat.TryBossOutcomeContext(null, out var packet)) return;
        if (packet.Scene == CombatCatalog.MotherScene || packet.Scene == "Bone_East_12" ||
            (packet.Scene == "Coral_Judge_Arena" && boolName == "defeatedLastJudge")) return;
        if (boolName == CombatCatalog.BlueAngelDefeated && packet.Scene != CombatCatalog.BlueAngelScene) return;
        Publish(packet, AwardDefeatFlag, boolName, false);
    }

    private static void AfterEventRegisterSendHash(int __0)
    {
        if (__0 == SilkMotherWeb.ClearHash) SilkMotherWeb.ObserveClear();
        if (__0 == CoralKingExitHash &&
            string.Equals(SceneManager.GetActiveScene().name, "Memory_Coral_Tower", StringComparison.OrdinalIgnoreCase))
        {
            EnsureCoralKingExitMemory();
            return;
        }
        if (replaying || !ObservedAftermathByHash.TryGetValue(__0, out string? eventName)) return;
        if (eventName == BossOutcomeRules.MoorwingEndEvent && localMoorwingCorpse != null)
        {
            localMoorwingCorpse = null;
            return;
        }
        if (!WorldCombat.TryBossOutcomeContext(null, out var packet)) return;
        if (!IsBossScene(packet.Scene)) return;
        // Corpse Blue Angel broadcasts this locally on each participating peer.
        if (packet.Scene == CombatCatalog.BlueAngelScene && eventName == "BOSS DEFEATED") return;
        if (packet.Scene == BossOutcomeRules.BeastflyScene && eventName is "GOLEM DEATH" or "BOSS DEFEATED" &&
            SceneManager.GetSceneByName(BossOutcomeRules.BeastflyAdditive).isLoaded) return;
        if (!BossOutcomeRules.ShouldRelayAftermathEvent(packet.Scene, eventName)) return;
        Publish(packet, AwardAftermathEvent, eventName, false);
    }

    private static void Publish(WorldAuxPacket basePacket, byte subtype, string name, bool popup,
        float x = 0f, float y = 0f, float z = 0f, float scaleX = 1f)
    {
        if (sendPacket == null || string.IsNullOrEmpty(name) || name.Length > 256) return;
        string dedupKey = subtype + ":" + name;
        if (!sentInVisit.Add(dedupKey)) return;
        var packet = basePacket.Copy();
        packet.Kind = WorldAuxKind.JournalAward;
        packet.Outcome = subtype;
        packet.Prefab = name;
        packet.PersistentDrop = popup;
        packet.X = x; packet.Y = y; packet.Z = z;
        packet.ScaleX = scaleX < 0f ? -1f : 1f;
        packet.Sequence = checked(++sequence);
        packet.Id = StableAwardId(packet.Session, packet.Visit, packet.Scene, subtype, name);
        sendPacket(packet);
        log?.Invoke($"[boss-outcome] publish subtype={subtype} name={name} scene={packet.Scene}");
    }

    internal static void Apply(WorldAuxPacket packet)
    {
        if (packet.Kind != WorldAuxKind.JournalAward || string.IsNullOrEmpty(packet.Prefab)) return;
        string dedupKey = packet.Outcome + ":" + packet.Prefab;
        if (!appliedInVisit.Add(dedupKey)) return;
        sentInVisit.Add(dedupKey);

        replaying = true;
        try
        {
            switch (packet.Outcome)
            {
                case AwardJournalKill:
                    if (EnemyJournalManager.GetRecord(packet.Prefab) is { } killRecord)
                    {
                        EnemyJournalManager.RecordKill(killRecord, packet.PersistentDrop);
                        log?.Invoke($"[boss-outcome] applied journal-kill record={packet.Prefab}");
                    }
                    break;
                case AwardJournalComplete:
                    if (EnemyJournalManager.GetRecord(packet.Prefab) is { } fullRecord)
                    {
                        while (fullRecord.KillCount < fullRecord.KillsRequired - 1)
                            EnemyJournalManager.RecordKill(fullRecord, false);
                        EnemyJournalManager.RecordKill(fullRecord, packet.PersistentDrop);
                        log?.Invoke($"[boss-outcome] applied journal-complete record={packet.Prefab}");
                    }
                    break;
                case AwardDefeatFlag:
                    if (!BossOutcomeRules.IsSyncableDefeatFlag(packet.Prefab) || PlayerData.instance == null ||
                        (packet.Prefab == CombatCatalog.BlueAngelDefeated && packet.Scene != CombatCatalog.BlueAngelScene)) return;
                    if (packet.Prefab == BossOutcomeRules.BeastflyFlag && !BeastflyHunt.HasWish(PlayerData.instance)) break;
                    if (packet.Prefab == CombatCatalog.BlueAngelDefeated && BlueAngelLocalRewardPending) break;
                    if (!PlayerData.instance.GetBool(packet.Prefab))
                    {
                        PlayerData.instance.SetBool(packet.Prefab, true);
                        log?.Invoke($"[boss-outcome] applied defeat-flag flag={packet.Prefab} scene={packet.Scene}");
                    }
                    if (packet.Prefab == CombatCatalog.BlueAngelDefeated)
                    {
                        // Death:Achievement has already run on the authority. Use the native
                        // return branch locally so each visitor can see an unclaimed reward.
                        SetBlueAngelReturnState();
                        break;
                    }
                    if (packet.Scene != BossOutcomeRules.GiantConchflyScene || packet.Prefab != BossOutcomeRules.GiantConchflyFlag)
                        ReleaseStandardBattleGates();
                    break;
                case AwardLocalCorpse:
                    if (BossOutcomeRules.GetCorpsePresentation(packet.Scene, packet.Prefab)?.MemoryVictory == true)
                        Rescue.RescueClient.ObserveMemoryVictory(packet.Scene);
                    if (!SpawnLocalAftermathCorpse(packet))
                    {
                        appliedInVisit.Remove(dedupKey);
                        pendingCorpses[packet.Prefab] = (packet, Time.unscaledTime + 8f);
                    }
                    break;
                case AwardAftermathEvent:
                    if (!BossOutcomeRules.ShouldRelayAftermathEvent(packet.Scene, packet.Prefab)) return;
                    if (packet.Prefab == BossOutcomeRules.MoorwingEndEvent && localMoorwingCorpse != null &&
                        localMoorwingCorpse.activeInHierarchy) return;
                    switch (BossOutcomeRules.GetSceneAftermathAction(packet.Scene, packet.Prefab))
                    {
                        case LocalAftermathAction.PhantomFinalParry:
                            phantomPending = !phantomLocal;
                            break;
                        case LocalAftermathAction.CradleDeathSequence:
                            TriggerCradleDeathAftermath();
                            break;
                        case LocalAftermathAction.CoralKingHeartDeath:
                            Rescue.RescueClient.ObserveMemoryVictory(packet.Scene);
                            TriggerCoralKingAftermath();
                            break;
                        case LocalAftermathAction.WardConductorSilkHeart:
                            TriggerWardConductorSilkHeart();
                            break;
                        case LocalAftermathAction.FirstWeaverSpireNpc:
                            TriggerFirstWeaverAftermath();
                            break;
                        case LocalAftermathAction.LostLaceSuperjump:
                            TriggerLostLaceAftermath();
                            break;
                        default:
                            EventRegister.SendEvent(packet.Prefab, null);
                            break;
                    }
                    log?.Invoke($"[boss-outcome] applied aftermath-event event={packet.Prefab} scene={packet.Scene}");
                    break;
            }
        }
        finally { replaying = false; }
    }

    // HP reaches zero before the last exchange. Only the native Final Parry is
    // a handoff, not a lethal hit, a completed quest, or a remote gate release.
    internal static void TickPhantom()
    {
        if (SceneManager.GetActiveScene().name != BossOutcomeRules.PhantomScene) return;
        if (phantomStage == null) phantomStage = FindSceneFsm("Boss Scene[0]", "Control");
        if (phantomStage == null || phantomStage.ActiveStateName != "Start Battle")
            return;
        if (phantom == null) phantom = FindSceneFsm(BossOutcomeRules.PhantomPath, "Control");
        if (phantom == null) return;
        if (!phantomLocal)
        {
            if (PlayerData.instance.defeatedPhantom || HeroController.UnsafeInstance is not { } hero || hero.cState.dead) return;
            WorldAuxPacket? cue = null;
            if (!phantomPending && (phantom.ActiveStateName != "Final Parry" ||
                !WorldCombat.TryBossOutcomeContext(phantom.gameObject, out cue))) return;
            // Wait for both the native arena trigger and the authored actor binding.
            // Releasing the replica also drops queued visual poses and restores its FSM.
            var control = WorldCombat.BeginSceneAftermath(BossOutcomeRules.PhantomPath, "Control");
            if (control == null) return;
            phantomLocal = true;
            phantomPending = false;
            if (cue != null) Publish(cue, AwardAftermathEvent, BossOutcomeRules.PhantomFinale, false);
            else control.SendEvent("FINAL BLOCK");
            log?.Invoke($"[boss-outcome] Phantom local finale authority={cue != null} state={control.ActiveStateName}");
        }
    }

    internal static bool InPhantomFinale => phantomLocal && phantomStage != null &&
        phantomStage.ActiveStateName == "Start Battle";

    internal static void RetryLocalCorpses()
    {
        if (giantConchflyMourningPending) TryStartGiantConchflyMourning();
        if (pendingCorpses.Count == 0) return;
        foreach (var pair in pendingCorpses.ToArray())
        {
            var (packet, deadline) = pair.Value;
            replaying = true;
            try
            {
                if (SpawnLocalAftermathCorpse(packet))
                {
                    appliedInVisit.Add(AwardLocalCorpse + ":" + packet.Prefab);
                    pendingCorpses.Remove(pair.Key);
                }
                else if (Time.unscaledTime >= deadline)
                {
                    pendingCorpses.Remove(pair.Key);
                    log?.Invoke($"[boss-outcome] local-corpse missing prefab scene={packet.Scene} path={packet.Prefab}");
                }
            }
            finally { replaying = false; }
        }
    }

    private static bool SpawnLocalAftermathCorpse(WorldAuxPacket packet)
    {
        if (BossOutcomeRules.GetCorpsePresentation(packet.Scene, packet.Prefab) is not { } presentation) return true;
        if (packet.Prefab == BossOutcomeRules.TormentedPath && assistingStage == null &&
            FindSceneFsm("Grand Stage Scene[0]", "Control")?.ActiveStateName != "Trobbio Ready 2") return true;
        bool blueAngel = packet.Scene == CombatCatalog.BlueAngelScene && packet.Prefab == CombatCatalog.BlueAngelPath;
        if (blueAngel && (BlueAngelLocalRewardPending || PlayerData.instance?.GetBool(CombatCatalog.BlueAngelDefeated) == true ||
            FindSceneFsm(CombatCatalog.BlueAngelRoot, "Intro Sequence")?.ActiveStateName != "Boss Entry")) return true;
        bool bellBeast = packet.Prefab == BossOutcomeRules.BellBeastPath;
        if (bellBeast && PlayerData.instance?.GetBool("defeatedBellBeast") == true) return true;
        var openingEffects = presentation.PlayOpeningEffects ? FindSceneTransform(packet.Prefab)?.GetComponent<EnemyDeathEffects>() : null;
        if (presentation.PlayOpeningEffects && openingEffects == null) return false;
        GameObject? corpsePrefab = null;
        bool recyclable = false;
        if (localCorpseTemplates.TryGetValue(packet.Prefab, out var cached) && cached.Prefab != null)
        {
            corpsePrefab = cached.Prefab;
            recyclable = cached.Recyclable;
        }
        else if (FindSceneTransform(packet.Prefab) is { } live &&
                 live.GetComponent<EnemyDeathEffects>() is { } effects &&
                 EdeCorpsePrefabField?.GetValue(effects) is GameObject livePrefab && livePrefab != null)
        {
            corpsePrefab = livePrefab;
            recyclable = EdeCorpseRecyclableField?.GetValue(effects) is true;
        }
        if (corpsePrefab == null) return false;
        if (presentation.HideActor) HideSceneActor(packet.Prefab);
        if (presentation.CompanionPath is { } companionPath) HideSceneActor(companionPath);
        if (presentation.ReleaseGates) ReleaseStandardBattleGates();
        float depth = presentation.UseNativePose ? packet.Z : 0.0085f;
        var spawnPos = new Vector3(packet.X, packet.Y, depth);
        var corpse = recyclable
            ? ObjectPool.Spawn(corpsePrefab, null, spawnPos, Quaternion.identity, true)
            : UnityEngine.Object.Instantiate(corpsePrefab, spawnPos, Quaternion.identity);
        if (corpse == null) return false;
        MarkLocalAftermath(corpse);
        if (blueAngel) localBlueAngelCorpse = corpse;
        if (packet.Prefab == BossOutcomeRules.BellBeastPath) localBellCorpse = corpse;
        if (packet.Prefab == BossOutcomeRules.MoorwingPath) localMoorwingCorpse = corpse;
        if (BossOutcomeRules.IsGiantConchfly(packet.Scene, packet.Prefab)) localGiantConchflyCorpse = corpse;
        var scale = corpse.transform.localScale;
        scale.x = Mathf.Abs(scale.x) * (packet.ScaleX < 0f ? -1f : 1f);
        corpse.transform.localScale = scale;
        if (!corpse.activeSelf) corpse.SetActive(true);
        if (openingEffects != null)
        {
            // The journal award owns both the corpse and the opening burst. A separate
            // live-only death packet can be drained after the actor has been hidden.
            var offset = EdeCorpseSpawnPointField?.GetValue(openingEffects) is Vector3 point ? point : Vector3.zero;
            var origin = new Vector3(packet.X, packet.Y, packet.Z) - openingEffects.transform.TransformVector(offset);
            NativeDeathPresentation.Play(openingEffects, origin, packet.PersistentDrop, corpse);
        }
        if (NativeDeathPresentation.PlayLocalFinalHit(corpse, bellBeast ? 5.27f : null) is { } burst && TestRuntime.IsRoomTest)
            log?.Invoke($"[boss-outcome] {(bellBeast ? "Bell Beast" : corpsePrefab.name)} final hit prefab={burst.name} active={burst.activeInHierarchy} position={burst.transform.position}");
        log?.Invoke($"[boss-outcome] spawned local-corpse scene={packet.Scene} path={packet.Prefab} corpse={corpse.name}");
        TryStartGiantConchflyMourning();
        return true;
    }

    internal static void QueueGiantConchflyMourning()
    {
        giantConchflyMourningPending = true;
        TryStartGiantConchflyMourning();
    }

    private static void TryStartGiantConchflyMourning()
    {
        if (!giantConchflyMourningPending || SceneManager.GetActiveScene().name != BossOutcomeRules.GiantConchflyScene ||
            FindSceneFsm(BossOutcomeRules.GiantConchflyController, "Control") is not { } control) return;
        if (control.ActiveStateName is "Ready" or "Restart Ready")
        {
            // This visitor never closed its arena. Use the same path as a completed save.
            giantConchflyMourningPending = false;
            control.SetState("All Defeated");
        }
        else if (control.ActiveStateName is "Start Pause" or "Start Pause S" or "Battle Start" &&
                 localGiantConchflyCorpse != null && localGiantConchflyCorpse.activeInHierarchy)
        {
            giantConchflyMourningPending = false;
            control.SetState("Send Mourn Driller");
            log?.Invoke("[boss-outcome] started local Coral_11 mourning with the authoritative corpse");
        }
        else if (control.ActiveStateName is "Send Mourn Driller" or "End Pause" or "Battle End" or "All Defeated")
        {
            giantConchflyMourningPending = false;
        }
    }

    private static void TriggerCoralKingAftermath()
    {
        if (!string.Equals(SceneManager.GetActiveScene().name, "Memory_Coral_Tower", StringComparison.OrdinalIgnoreCase)) return;
        EventRegister.SendEvent("BOSS DEFEATED", null);
        EventRegister.SendEvent(BossOutcomeRules.CoralKingSpearEndEvent, null);
        var control = WorldCombat.BeginSceneAftermath("Boss Scene[0]/Coral King[0]", "Control")
            ?? FindSceneFsm("Boss Scene[0]/Coral King[0]", "Control");
        if (control != null &&
            control.ActiveStateName is not ("Death Stagger" or "Heart Death Start" or "Death Fall" or "Hornet Dash" or
                "Hornet Connect" or "Grab Idle" or "Yank" or "Pull Out" or "Hornet Land" or "Seth Check" or
                "Get Item" or "Final Rumble" or "Event"))
        {
            control.SetState("Death Stagger");
            log?.Invoke("[boss-outcome] started local Memory_Coral_Tower Heart Death via Coral King[Death Stagger]");
        }
    }

    private static void EnsureCoralKingExitMemory()
    {
        var controller = FindSceneFsm("Boss Scene[0]", "Control");
        if (controller != null && controller.ActiveStateName == "Pause")
        {
            controller.SetState("Exit Memory");
            log?.Invoke("[boss-outcome] nudged late-join Memory_Coral_Tower Boss Scene[Control] to Exit Memory");
        }
    }

    private static void TriggerWardConductorSilkHeart()
    {
        PlayMakerFSM? bossScene = null;
        foreach (var root in CombatSceneObjects.Roots())
        {
            if (root == null || !string.Equals(root.scene.name, "Ward_02_boss", StringComparison.OrdinalIgnoreCase)) continue;
            if (TransformPath.PathOf(root.transform) != "Boss Scene[0]") continue;
            foreach (var fsm in root.GetComponents<PlayMakerFSM>())
                if (fsm != null && fsm.FsmName == "Control") { bossScene = fsm; break; }
            if (bossScene != null) break;
        }
        if (bossScene != null && bossScene.ActiveStateName is not ("Silk Heart" or "Battle End" or "Open Gate"))
        {
            bossScene.SetState("Silk Heart");
            log?.Invoke("[boss-outcome] advanced Ward_02_boss Boss Scene[Control] to Silk Heart");
            return;
        }
        EventRegister.SendEvent("SILK HEART APPEAR", null);
    }

    private static void TriggerFirstWeaverAftermath()
    {
        if (!string.Equals(SceneManager.GetActiveScene().name, "Slab_10b", StringComparison.OrdinalIgnoreCase)) return;
        HideSceneActor("Boss Scene[0]/First Weaver[0]");
        ReleaseStandardBattleGates();
        EventRegister.SendEvent(BossOutcomeRules.FirstWeaverBattleEndEvent, null);
        EventRegister.SendEvent(BossOutcomeRules.FirstWeaverSpireNpcEvent, null);
    }

    private static void TriggerLostLaceAftermath()
    {
        if (!string.Equals(SceneManager.GetActiveScene().name, "Abyss_Cocoon", StringComparison.OrdinalIgnoreCase)) return;
        HideSceneActor("Boss Control[0]/Lost Lace Boss[0]");
        EventRegister.SendEvent("CLEAN UP PROJECTILES", null);
        EventRegister.SendEvent(BossOutcomeRules.LostLaceDefeatedEvent, null);
        var superjump = FindSceneFsm("Boss Control[0]/Superjump Sequence[0]", "Control");
        if (superjump != null && superjump.ActiveStateName == "Dormant")
        {
            superjump.SetState("Start Pause");
            log?.Invoke("[boss-outcome] started local Abyss_Cocoon Superjump Sequence via Start Pause");
        }
    }

    private static void SetBlueAngelReturnState()
    {
        SetBlueAngelDefeatedState(CombatCatalog.BlueAngelRoot, "Intro Sequence");
        SetBlueAngelDefeatedState(CombatCatalog.BlueAngelWater, "Control");
        HideSceneActor(CombatCatalog.BlueAngelPath);
        HideSceneActor(CombatCatalog.BlueAngelBubblePath);
    }

    private static void SetBlueAngelDefeatedState(string path, string fsmName)
    {
        if (FindSceneFsm(path, fsmName) is { isActiveAndEnabled: true } fsm && fsm.ActiveStateName != "Defeated")
            fsm.SetState("Defeated");
    }

    private static void HideSceneActor(string path)
    {
        WorldCombat.HideSceneActor(path);
        if (FindSceneTransform(path) is { } target && target.gameObject.activeSelf)
            target.gameObject.SetActive(false);
    }

    private static Transform? FindSceneTransform(string path) => CombatSceneObjects.Find(path);

    private static PlayMakerFSM? FindSceneFsm(string path, string fsmName)
    {
        if (FindSceneTransform(path) is not { } target) return null;
        foreach (var fsm in target.GetComponents<PlayMakerFSM>())
            if (fsm != null && fsm.FsmName == fsmName) return fsm;
        return null;
    }

    private static void TriggerCradleDeathAftermath()
    {
        if (SceneManager.GetActiveScene().name != SilkMotherIntro.Scene) return;
        SilkMotherIntro.EndFight();
        SilkMotherPresentation.ClearRubble();
        EventRegister.SendEvent("ATTACK CLEAR", null);
        EventRegister.SendEvent(BossOutcomeRules.CradleClearEffectsEvent, null);
        foreach (var root in CombatSceneObjects.Roots())
        {
            if (root == null) continue;
            if (TransformPath.Find(root.transform, "Boss Scene[0]/Intro Sequence[0]/Challenge Region[0]") is { } challenge &&
                challenge.gameObject.activeSelf)
                challenge.gameObject.SetActive(false);
        }
        var phase = WorldCombat.BeginSceneAftermath("Boss Scene[0]/Silk Boss[0]", "Phase Control")
            ?? FindSceneFsm("Boss Scene[0]/Silk Boss[0]", "Phase Control");
        if (phase != null &&
            phase.ActiveStateName is not ("Death Type" or "Start Death Sequence" or "Start Death Sequence Curse" or "Disappear"))
        {
            // Dispatch after releasing the frozen replica so blade FSMs can handle it.
            EventRegister.SendEvent("SILK STAGGERED", null);
            phase.SetState("Death Type");
            log?.Invoke("[boss-outcome] started local Cradle_03 Death Sequence via Phase Control[Death Type]");
        }
    }

    private static void ReleaseStandardBattleGates()
    {
        // Safely open closed standard BG Control gates across loaded scenes when a non-cataloged
        // Boss finishes remotely; skips gates already owned by a NativeBossEncounter.
        int count = SceneManager.sceneCount;
        for (int s = 0; s < count; s++)
        {
            var sc = SceneManager.GetSceneAt(s);
            if (!sc.isLoaded) continue;
            foreach (var root in sc.GetRootGameObjects())
            {
                foreach (var fsm in root.GetComponentsInChildren<PlayMakerFSM>(false))
                {
                    if (fsm == null || !fsm.isActiveAndEnabled) continue;
                    bool isBgControl = fsm.FsmName == "BG Control";
                    if (!isBgControl &&
                        (fsm.gameObject.name.IndexOf("Gate", StringComparison.OrdinalIgnoreCase) < 0 ||
                         fsm.GetComponent<TransitionPoint>() != null))
                        continue;
                    if (fsm.Fsm != null && WorldCombat.IsManagedBossGate(fsm.Fsm)) continue;
                    var state = fsm.Fsm?.ActiveState;
                    if (state?.Transitions == null) continue;
                    string? openEvent = null;
                    bool stateLooksClosed = !isBgControl &&
                        state.Name != null && state.Name.IndexOf("Close", StringComparison.OrdinalIgnoreCase) >= 0;
                    for (int i = 0; i < state.Transitions.Length; i++)
                    {
                        string ev = state.Transitions[i].EventName;
                        if (isBgControl && ev == "BG OPEN") { openEvent = ev; break; }
                        if (stateLooksClosed && ev == "GATE OPEN") { openEvent = ev; break; }
                    }
                    if (openEvent != null) fsm.SendEvent(openEvent);
                }
            }
        }
    }

    private static string StableAwardId(string session, int visit, string scene, byte subtype, string name)
    {
        string identity = string.Join("|", "boss-award", session, visit, scene, subtype, name);
        using var hash = System.Security.Cryptography.SHA256.Create();
        byte[] digest = hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(identity));
        var id = new byte[16];
        Array.Copy(digest, id, id.Length);
        return new Guid(id).ToString("N");
    }
}
#endif

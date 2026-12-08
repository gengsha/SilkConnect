#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Combat;

// Universal Boss outcome, explicit journal, EDE setPlayerDataBool, and per-player
// aftermath cue synchronization across all 47 Silksong Bosses (Protocol 62).
// Policy confirmed from refined 47-Boss static scan (20261207T155100Z-b84c2e91):
// - Pure-flag Bosses (32 non-H5 flags + roofCrabDefeated) broadcast authoritative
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
        "Song_Tower_01", "Belltown_08", "Crawl_04"
    };

    // Pure-flag Boss defeat PlayerData bools (verified in completion_mechanisms.csv).
    // Explicitly EXCLUDES all 12 H5 per-player aftermath flags so teammates never lose
    // local Silk Heart / Memory Heart / Bind / Extract sequences.
    private static readonly HashSet<string> SyncableDefeatFlags = new(StringComparer.Ordinal)
    {
        "UnlockedFastTravelTeleport",
        "skullKingKilled",
        "skullKingDefeated",
        "skullKingDefeatedBlackThreaded",
        "defeatedBoneFlyerGiantGolemScene",
        "defeatedCogworkDancers",
        "defeatedVampireGnatBoss",
        "defeatedBoneFlyerGiant",
        "defeatedWhiteCloverstag",
        "defeatedCoralDrillers",
        "defeatedCoralDrillerSolo",
        "defeatedZapCoreEnemy",
        "garmondBlackThreadDefeated",
        "defeatedGreyWarrior",
        "defeatedLastJudge",
        "defeatedDockForemen",
        "defeatedTrobbio",
        "defeatedTormentedTrobbio",
        "DefeatedSwampShaman",
        "defeatedSplinterQueen",
        "defeatedSeth",
        "defeatedBroodMother",
        "defeatedMossMother",
        "defeatedPhantom",
        "defeatedCrowCourt",
        "defeatedRoachkeeperChef",
        "defeatedSongChevalierBoss",
        "defeatedLace1",
        "defeatedAntTrapper",
        "defeatedWispPyreEffigy",
        "roofCrabDefeated"
    };

    private static readonly int CoralKingExitHash = EventRegister.GetEventHashCode(BossOutcomeRules.CoralKingExitEvent);
    private static readonly Dictionary<int, string> ObservedAftermathByHash = new();

    private static readonly FieldInfo? EdeSetPdBoolField = AccessTools.Field(typeof(EnemyDeathEffects), "setPlayerDataBool");
    private static readonly FieldInfo? EdeJournalRecordField = AccessTools.Field(typeof(EnemyDeathEffects), "journalRecord");
    private static readonly FieldInfo? EdeAwardFullJournalField = AccessTools.Field(typeof(EnemyDeathEffects), "awardFullJournalEntry");
    private static readonly FieldInfo? EdeCorpsePrefabField = AccessTools.Field(typeof(EnemyDeathEffects), "corpsePrefab");
    private static readonly FieldInfo? EdeCorpseSpawnPointField = AccessTools.Field(typeof(EnemyDeathEffects), "corpseSpawnPoint");
    private static readonly FieldInfo? EdeCorpseRecyclableField = AccessTools.Field(typeof(EnemyDeathEffects), "isCorpseRecyclable");

    private static Action<WorldAuxPacket>? sendPacket;
    private static Action<string>? log;
    private static bool installed, replaying;
    private static uint sequence;
    private static readonly HashSet<string> sentInVisit = new(StringComparer.Ordinal);
    private static readonly HashSet<string> appliedInVisit = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (GameObject Prefab, Vector3 SpawnPoint, bool Recyclable)> localCorpseTemplates = new(StringComparer.Ordinal);

    internal static bool IsBossScene(string scene) => !string.IsNullOrEmpty(scene) && BossScenes.Contains(scene);
    internal static bool IsSyncableDefeatFlag(string flag) => !string.IsNullOrEmpty(flag) && SyncableDefeatFlags.Contains(flag);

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
            harmony.Patch(setBool, postfix: new HarmonyMethod(typeof(BossOutcomeSync), nameof(AfterPlayerDataSetBool)));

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
        sentInVisit.Clear();
        appliedInVisit.Clear();
        localCorpseTemplates.Clear();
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

    internal static void ObserveAuthoritativeDeathEffects(EnemyDeathEffects effects, HealthManager health)
    {
        if (replaying || effects == null || health == null) return;
        if (CombatRuntime.IsDedicatedBoss(health)) return;
        if (!WorldCombat.TryBossOutcomeContext(health.gameObject, out var basePacket)) return;
        if (basePacket.Scene == CombatCatalog.MotherScene || basePacket.Scene == "Bone_East_12") return;

        string actorPath = CombatSceneObjects.PathOf(health.transform);
        if (BossOutcomeRules.TryGetLocalCorpseAftermath(basePacket.Scene, actorPath, out _))
        {
            var spawnPoint = EdeCorpseSpawnPointField?.GetValue(effects) is Vector3 offset ? offset : Vector3.zero;
            var worldPos = health.transform.TransformPoint(spawnPoint);
            float facing = health.transform.localScale.x < 0f ? -1f : 1f;
            Publish(basePacket, AwardLocalCorpse, actorPath, false, worldPos.x, worldPos.y, worldPos.z, facing);
        }

        string pdFlag = EdeSetPdBoolField?.GetValue(effects) as string ?? "";
        if (pdFlag.Length != 0 && SyncableDefeatFlags.Contains(pdFlag))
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

    private static void AfterRecordJournalKill(FsmStateAction __instance)
    {
        if (replaying || __instance == null) return;
        if (AccessTools.Field(__instance.GetType(), "Record")?.GetValue(__instance) is not FsmObject obj ||
            obj.Value is not EnemyJournalRecord record || record == null || string.IsNullOrEmpty(record.name)) return;
        if (!WorldCombat.TryBossOutcomeContext(__instance.Fsm?.GameObject, out var packet)) return;
        Publish(packet, AwardJournalKill, record.name, true);
    }

    private static void AfterRecordJournalKillV2(FsmStateAction __instance)
    {
        if (replaying || __instance == null) return;
        if (AccessTools.Field(__instance.GetType(), "Record")?.GetValue(__instance) is not FsmObject obj ||
            obj.Value is not EnemyJournalRecord record || record == null || string.IsNullOrEmpty(record.name)) return;
        bool popup = AccessTools.Field(__instance.GetType(), "ShowPopup")?.GetValue(__instance) is not FsmBool fb || fb.Value;
        if (!WorldCombat.TryBossOutcomeContext(__instance.Fsm?.GameObject, out var packet)) return;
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
        if (replaying || !value || string.IsNullOrEmpty(boolName) || !SyncableDefeatFlags.Contains(boolName)) return;
        if (!WorldCombat.TryBossOutcomeContext(null, out var packet)) return;
        if (packet.Scene == CombatCatalog.MotherScene || packet.Scene == "Bone_East_12") return;
        Publish(packet, AwardDefeatFlag, boolName, false);
    }

    private static void AfterEventRegisterSendHash(int __0)
    {
        if (__0 == CoralKingExitHash &&
            string.Equals(SceneManager.GetActiveScene().name, "Memory_Coral_Tower", StringComparison.OrdinalIgnoreCase))
        {
            EnsureCoralKingExitMemory();
            return;
        }
        if (replaying) return;
        if (!ObservedAftermathByHash.TryGetValue(__0, out string? eventName)) return;
        if (!WorldCombat.TryBossOutcomeContext(null, out var packet)) return;
        if (!IsBossScene(packet.Scene)) return;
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
                    if (!SyncableDefeatFlags.Contains(packet.Prefab) || PlayerData.instance == null) return;
                    if (!PlayerData.instance.GetBool(packet.Prefab))
                    {
                        PlayerData.instance.SetBool(packet.Prefab, true);
                        log?.Invoke($"[boss-outcome] applied defeat-flag flag={packet.Prefab} scene={packet.Scene}");
                    }
                    ReleaseStandardBattleGates();
                    break;
                case AwardLocalCorpse:
                    SpawnLocalAftermathCorpse(packet);
                    break;
                case AwardAftermathEvent:
                    if (!BossOutcomeRules.ShouldRelayAftermathEvent(packet.Scene, packet.Prefab)) return;
                    switch (BossOutcomeRules.GetSceneAftermathAction(packet.Scene, packet.Prefab))
                    {
                        case LocalAftermathAction.CradleDeathSequence:
                            TriggerCradleDeathAftermath();
                            break;
                        case LocalAftermathAction.CoralKingHeartDeath:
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

    private static void SpawnLocalAftermathCorpse(WorldAuxPacket packet)
    {
        if (!BossOutcomeRules.TryGetLocalCorpseAftermath(packet.Scene, packet.Prefab, out string? companionPath)) return;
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
        HideSceneActor(packet.Prefab);
        if (companionPath != null) HideSceneActor(companionPath);
        ReleaseStandardBattleGates();
        if (corpsePrefab == null)
        {
            log?.Invoke($"[boss-outcome] local-corpse missing prefab scene={packet.Scene} path={packet.Prefab}");
            return;
        }
        var spawnPos = new Vector3(packet.X, packet.Y, 0.0085f);
        var corpse = recyclable
            ? ObjectPool.Spawn(corpsePrefab, null, spawnPos, Quaternion.identity, true)
            : UnityEngine.Object.Instantiate(corpsePrefab, spawnPos, Quaternion.identity);
        if (corpse == null) return;
        var scale = corpse.transform.localScale;
        scale.x = Mathf.Abs(scale.x) * (packet.ScaleX < 0f ? -1f : 1f);
        corpse.transform.localScale = scale;
        if (!corpse.activeSelf) corpse.SetActive(true);
        log?.Invoke($"[boss-outcome] spawned local-corpse scene={packet.Scene} path={packet.Prefab} corpse={corpse.name}");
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

    private static void HideSceneActor(string path)
    {
        WorldCombat.HideSceneActor(path);
        if (FindSceneTransform(path) is { } target && target.gameObject.activeSelf)
            target.gameObject.SetActive(false);
    }

    private static Transform? FindSceneTransform(string path)
    {
        foreach (var root in CombatSceneObjects.Roots())
        {
            if (root == null) continue;
            if (TransformPath.Find(root.transform, path) is { } found) return found;
        }
        return null;
    }

    private static PlayMakerFSM? FindSceneFsm(string path, string fsmName)
    {
        if (FindSceneTransform(path) is not { } target) return null;
        foreach (var fsm in target.GetComponents<PlayMakerFSM>())
            if (fsm != null && fsm.FsmName == fsmName) return fsm;
        return null;
    }

    private static void TriggerCradleDeathAftermath()
    {
        if (SceneManager.GetActiveScene().name != "Cradle_03") return;
        EventRegister.SendEvent("ATTACK CLEAR", null);
        EventRegister.SendEvent("SILK STAGGERED", null);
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

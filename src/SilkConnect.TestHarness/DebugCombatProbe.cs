using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect;

// Isolated debug runs can inventory the live room and observe native hit settlement.
internal sealed partial class DebugCombatProbe : IDisposable
{
    private static DebugCombatProbe? active;
    private readonly Harmony harmony = new("org.silkconnect.debug-combat");
    private readonly Action<string> log;

    internal DebugCombatProbe(Action<string> log)
    {
        this.log = log;
        var method = AccessTools.Method(typeof(HealthManager), "TakeDamage", new[] { typeof(HitInstance) });
        if (method == null) throw new MissingMethodException(nameof(HealthManager), "TakeDamage");
        harmony.Patch(method, prefix: new HarmonyMethod(typeof(DebugCombatProbe), nameof(BeforeDamage)),
            postfix: new HarmonyMethod(typeof(DebugCombatProbe), nameof(AfterDamage)));
        harmony.Patch(AccessTools.Method(typeof(HealthManager), nameof(HealthManager.Hit), new[] { typeof(HitInstance) }),
            prefix: new HarmonyMethod(typeof(DebugCombatProbe), nameof(ReportMotherContact)));
        active = this;
    }

    private static readonly System.Reflection.FieldInfo JournalRecord = AccessTools.Field(typeof(EnemyDeathEffects), "journalRecord");

    internal static JObject Inventory()
    {
        var scene = SceneManager.GetActiveScene();
        var definitions = Combat.EncounterCatalog.ForScene(scene.name);
        var encounters = new JArray(scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<BattleScene>(true))
            .Select(battle => EncounterInventory(scene, battle, definitions.FirstOrDefault(definition =>
                definition.ControllerPath == PathOf(battle.transform)))));
        return new JObject
        {
            ["scene"] = scene.name,
            ["loadedScenes"] = new JArray(Enumerable.Range(0, SceneManager.sceneCount).Select(index => SceneManager.GetSceneAt(index).name)),
            ["worldObjects"] = Combat.WorldCombat.ProbeInventory(),
            ["timing"] = Combat.CombatTiming.Inventory(),
            ["nativeBosses"] = Combat.NativeBossEncounter.ProbeInventory(),
            ["hero"] = HeroController.instance != null ? Position(HeroController.instance.transform) : null,
            ["encounters"] = encounters,
            ["song04"] = scene.name == "Song_04" ? encounters.FirstOrDefault(entry => entry.Value<int?>("id") == Combat.EncounterCatalog.Song04.Id)?.DeepClone() : null,
            ["mossMother"] = scene.name != "Tut_03" ? null : new JObject
            {
                ["encountered"] = PlayerData.instance.encounteredMossMother,
                ["defeated"] = PlayerData.instance.defeatedMossMother,
                ["shards"] = PlayerData.instance.ShellShards,
                ["rosaries"] = PlayerData.instance.geo,
                ["journalKills"] = new JArray(EnemyJournalManager.GetKilledEnemies().Select(record => new JObject
                {
                    ["record"] = record.name,
                    ["kills"] = record.KillCount
                })),
                ["drops"] = new JArray(UnityEngine.Object.FindObjectsByType<ShellShard>(FindObjectsSortMode.None)
                    .Select(drop => new JObject { ["path"] = PathOf(drop.transform), ["position"] = Position(drop.transform) })),
                ["alerts"] = new JArray(scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<AlertRange>(true))
                    .Where(range => PathOf(range.transform).Contains("Battle Scene", StringComparison.Ordinal))
                    .Select(range => new JObject
                    {
                        ["path"] = PathOf(range.transform), ["position"] = Position(range.transform),
                        ["inRange"] = range.IsHeroInRange(),
                        ["colliders"] = new JArray(range.GetComponents<Collider2D>().Select(collider => new JObject
                        {
                            ["center"] = new JArray(collider.bounds.center.x, collider.bounds.center.y),
                            ["size"] = new JArray(collider.bounds.size.x, collider.bounds.size.y)
                        }))
                    })),
                ["gates"] = new JArray(scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<TransitionPoint>(true))
                    .Select(gate => new JObject
                    {
                        ["path"] = PathOf(gate.transform), ["active"] = gate.gameObject.activeInHierarchy,
                        ["door"] = gate.isADoor, ["blocked"] = TransitionPoint.IsTransitionBlocked,
                        ["target"] = gate.targetScene, ["entry"] = gate.entryPoint, ["position"] = Position(gate.transform)
                    })),
                ["controllers"] = new JArray(scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(true))
                    .Where(machine => machine.gameObject.name is "Battle Scene" or "Mossbone Mother" || machine.gameObject.name.StartsWith("Battle Gate Mossbone", StringComparison.Ordinal))
                    .Select(machine => new JObject
                    {
                        ["path"] = PathOf(machine.transform), ["fsm"] = machine.FsmName, ["state"] = machine.ActiveStateName,
                        ["states"] = new JArray(machine.FsmStates.Select(state => new JObject
                        {
                            ["name"] = state.Name,
                            ["transitions"] = new JArray(state.Transitions.Select(t => t.EventName + ":" + t.ToState)),
                            ["actions"] = new JArray(state.Actions.Select(action => action.GetType().Name))
                        }))
                    }))
            },
            ["spawnSources"] = new JArray(scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(true))
                .Where(machine => machine.name.StartsWith("Gloomfly Cocoon", StringComparison.Ordinal))
                .Select(machine => new JObject
                {
                    ["path"] = PathOf(machine.transform), ["state"] = machine.ActiveStateName,
                    ["active"] = machine.gameObject.activeInHierarchy,
                    ["x"] = machine.transform.position.x, ["y"] = machine.transform.position.y,
                    ["fly"] = machine.FsmVariables.FindFsmGameObject("Gloomfly")?.Value is { } fly && fly != null
                        ? new JObject { ["name"] = fly.name, ["active"] = fly.activeSelf, ["id"] = fly.GetInstanceID() }
                        : null
                })),
            ["enemies"] = new JArray(Combat.CombatSceneObjects.Roots().SelectMany(root => root.GetComponentsInChildren<HealthManager>(true))
                .Select(enemy => new JObject
                {
                    ["path"] = PathOf(enemy.transform),
                    ["active"] = enemy.gameObject.activeInHierarchy,
                    ["position"] = Position(enemy.transform),
                    ["hp"] = enemy.hp,
                    ["dead"] = enemy.isDead,
                    ["specialDeath"] = enemy.hasSpecialDeath,
                    ["shardDrops"] = enemy.name == "Mossbone Mother"
                        ? (int?)AccessTools.Field(typeof(HealthManager), "shellShardDrops").GetValue(enemy) : null,
                    ["journalRecord"] = enemy.name == "Mossbone Mother" && enemy.GetComponent<EnemyDeathEffects>() is { } deathEffects
                        ? (JournalRecord.GetValue(deathEffects) as EnemyJournalRecord)?.name : null,
                    ["x"] = enemy.transform.position.x,
                    ["y"] = enemy.transform.position.y,
                    ["objectId"] = enemy.GetInstanceID(),
                    ["gameObjectId"] = enemy.gameObject.GetInstanceID(),
                    ["bodyType"] = enemy.GetComponent<Rigidbody2D>()?.bodyType.ToString(),
                    ["invincible"] = enemy.IsInvincible,
                    ["hitboxes"] = enemy.name == "Mossbone Mother" ? new JArray(enemy.GetComponentsInChildren<Collider2D>(false)
                        .Where(collider => collider.enabled)
                        .Select(collider => new JObject
                        {
                            ["path"] = PathOf(collider.transform), ["layer"] = collider.gameObject.layer,
                            ["x"] = collider.bounds.center.x, ["y"] = collider.bounds.center.y,
                            ["width"] = collider.bounds.size.x, ["height"] = collider.bounds.size.y
                        })) : null,
                    ["colliders"] = enemy.GetComponentsInChildren<Collider2D>(false).Count(collider => collider.isActiveAndEnabled),
                    ["behaviours"] = new JArray(enemy.GetComponentsInChildren<MonoBehaviour>(true)
                        .Where(behaviour => behaviour != null)
                        .Select(behaviour => $"{behaviour.GetType().Name}:{behaviour.enabled}")),
                    ["fsms"] = new JArray(enemy.GetComponentsInChildren<PlayMakerFSM>(true).Select(machine => new JObject
                    {
                        ["name"] = machine.FsmName,
                        ["state"] = machine.ActiveStateName,
                        ["enabled"] = machine.enabled,
                        ["objectReferences"] = new JArray(machine.FsmVariables.GameObjectVariables.Select(item => new JObject
                        {
                            ["name"] = item.Name,
                            ["value"] = item.Value != null ? item.Value.name : null,
                            ["sceneObject"] = item.Value != null && item.Value.scene.IsValid()
                        })),
                        ["spawnActions"] = new JArray(machine.FsmStates.SelectMany(state => state.Actions
                            .Where(action => action.GetType().Name.Contains("Spawn", StringComparison.Ordinal))
                            .Select(action => new JObject
                            {
                                ["state"] = state.Name,
                                ["action"] = action.GetType().Name,
                                ["prefab"] = (AccessTools.Field(action.GetType(), "gameObject")?.GetValue(action) as HutongGames.PlayMaker.FsmGameObject)?.Value?.name
                            })))
                    }))
                }))
        };
    }

    private static JObject EncounterInventory(Scene scene, BattleScene battle, Combat.EncounterDefinition? definition)
    {
        var waves = AccessTools.Field(typeof(BattleScene), "waves").GetValue(battle) as List<BattleWave> ?? new List<BattleWave>();
        var gates = (GameObject)AccessTools.Field(typeof(BattleScene), "gates").GetValue(battle);
        var wakeObject = (GameObject?)AccessTools.Field(typeof(BattleScene), "activeBeforeBattle").GetValue(battle);
        var reward = (GameObject?)AccessTools.Field(typeof(BattleScene), "activeAfterBattle").GetValue(battle);
        string? completionFlag = AccessTools.Field(typeof(BattleScene), "setPDBoolOnEnd").GetValue(battle) as string;
        var gateMachines = gates != null ? gates.GetComponentsInChildren<PlayMakerFSM>(true) : Array.Empty<PlayMakerFSM>();
        var gateColliders = gates != null ? gates.GetComponentsInChildren<Collider2D>(true) : Array.Empty<Collider2D>();
        return new JObject
        {
            ["id"] = definition == null ? null : (JToken)definition.Id,
            ["hero"] = Position(HeroController.instance.transform),
            ["wakeState"] = wakeObject != null ? wakeObject.GetComponents<PlayMakerFSM>().FirstOrDefault(machine => machine.FsmName == "Control")?.ActiveStateName : null,
            ["beforeObject"] = wakeObject != null ? PathOf(wakeObject.transform) : null,
            ["rewardObject"] = reward != null ? PathOf(reward.transform) : null,
            ["rewardActive"] = reward != null && reward.activeInHierarchy,
            ["wakeTrigger"] = wakeObject != null && wakeObject.TryGetComponent<BoxCollider2D>(out var wake) ? ColliderInfo(wake) : null,
            ["controller"] = PathOf(battle.transform),
            ["active"] = battle.isActiveAndEnabled,
            ["started"] = (bool)AccessTools.Field(typeof(BattleScene), "started").GetValue(battle),
            ["completed"] = (bool)AccessTools.Field(typeof(BattleScene), "completed").GetValue(battle),
            ["completionFlagName"] = completionFlag,
            ["completionFlag"] = string.IsNullOrEmpty(completionFlag) ? null : (JToken)PlayerData.instance.GetBool(completionFlag),
            ["currentWaveIndex"] = (int)AccessTools.Field(typeof(BattleScene), "currentWave").GetValue(battle),
            ["currentEnemies"] = (int)AccessTools.Field(typeof(BattleScene), "currentEnemies").GetValue(battle),
            ["enemiesToNext"] = (int)AccessTools.Field(typeof(BattleScene), "enemiesToNext").GetValue(battle),
            ["entryTriggers"] = new JArray(battle.GetComponents<Collider2D>().Where(collider => collider.isTrigger).Select(ColliderInfo)),
            ["waves"] = new JArray(waves.Where(wave => wave != null).Select(wave => new JObject
            {
                ["path"] = PathOf(wave.transform),
                ["active"] = wave.gameObject.activeInHierarchy,
                ["remainingToAdvance"] = (int)AccessTools.Field(typeof(BattleWave), "remainingEnemyToEnd").GetValue(wave),
                ["enemies"] = new JArray(wave.GetComponentsInChildren<HealthManager>(true).Select(enemy => new JObject
                {
                    ["path"] = PathOf(enemy.transform),
                    ["active"] = enemy.gameObject.activeInHierarchy,
                    ["position"] = Position(enemy.transform),
                    ["hp"] = enemy.hp,
                    ["dead"] = enemy.isDead
                }))
            })),
            ["gateFsms"] = new JArray(gateMachines.Select(machine => new JObject
            {
                ["path"] = PathOf(machine.transform), ["name"] = machine.FsmName, ["state"] = machine.ActiveStateName
            })),
            ["gateColliders"] = new JArray(gateColliders.Select(ColliderInfo)),
            ["transitions"] = new JArray(scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<TransitionPoint>(true))
                .Select(point => new JObject
                {
                    ["name"] = point.name,
                    ["active"] = point.isActiveAndEnabled,
                    ["destination"] = point.targetScene,
                    ["entry"] = point.entryPoint,
                    ["position"] = Position(point.transform)
                }))
        };
    }

    private static JObject ColliderInfo(Collider2D collider) => new()
    {
        ["path"] = PathOf(collider.transform),
        ["active"] = collider.isActiveAndEnabled,
        ["trigger"] = collider.isTrigger,
        ["center"] = new JArray(collider.bounds.center.x, collider.bounds.center.y),
        ["size"] = new JArray(collider.bounds.size.x, collider.bounds.size.y)
    };

    private static JObject Position(Transform transform) => new()
    {
        ["x"] = transform.position.x, ["y"] = transform.position.y
    };

    // Fixture placement stops outside the authored west combat gate. The test
    // must still walk across the gate and native wake range; it proves arena
    // admission, not traversal of Library's surrounding exploration maze.
    internal static void ApproachLibrary(HeroController hero)
    {
        if (!TestRuntime.IsRoomTest || SceneManager.GetActiveScene().name != "Library_02")
            throw new InvalidOperationException("Library approach requires the isolated Library_02 room test.");
        var root = SceneManager.GetActiveScene().GetRootGameObjects().SelectMany(item => item.GetComponentsInChildren<Transform>(true))
            .Single(item => PathOf(item) == "GameObject[0]/Battle Scene Control[0]");
        if (root.GetComponentsInChildren<BattleScene>(true).Any(battle =>
            (bool)AccessTools.Field(typeof(BattleScene), "started").GetValue(battle)))
            throw new InvalidOperationException("Library fixture placement is only allowed before native admission.");
        var gate = root.GetComponentsInChildren<PlayMakerFSM>(true).Single(machine => machine.FsmName == "BG Control" &&
            PathOf(machine.transform) == "GameObject[0]/Battle Scene Control[0]/Battle Scene[0]/Gates[0]/Battle Gate[0]");
        if (gate.GetComponentsInChildren<Collider2D>(true).Any(collider => collider.isActiveAndEnabled && !collider.isTrigger))
            throw new InvalidOperationException("Library's west combat gate is closed before fixture placement.");
        hero.transform.position = new Vector3(gate.transform.position.x - 5.5f, 33.6f, hero.transform.position.z);
        if (hero.GetComponent<Rigidbody2D>() is { } body) { body.position = hero.transform.position; body.linearVelocity = Vector2.zero; }
    }

    internal static void ApproachMoorwing(HeroController hero)
    {
        if (!TestRuntime.IsRoomTest || SceneManager.GetActiveScene().name != "Greymoor_08" ||
            hero.sceneEntryGate == null || hero.sceneEntryGate.name != "right1" || PlayerData.instance.defeatedVampireGnatBoss)
            throw new InvalidOperationException("Moorwing placement requires a fresh isolated Greymoor_08 test from right1.");

        var arena = SceneManager.GetSceneByName("Greymoor_08_boss");
        var range = arena.IsValid() && arena.isLoaded
            ? arena.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<BoxCollider2D>())
                .SingleOrDefault(collider => collider.name == "Fight Start Range" && collider.isTrigger && collider.isActiveAndEnabled)
            : null;
        if (range == null || hero.transform.position.x <= range.bounds.max.x + 4f)
            throw new InvalidOperationException("Moorwing placement requires the loaded native fight range and a hero approaching from the east.");

        // The arena's east approach is level on the y=3 terrain tile.
        float x = range.bounds.max.x + 4f;
        var floor = Physics2D.Raycast(new Vector2(x, 8f), Vector2.down, 6f, 1 << 8);
        if (floor.collider == null || floor.collider.isTrigger || Mathf.Abs(floor.point.y - 3f) > 0.1f)
            throw new InvalidOperationException("Moorwing's east approach floor was not found.");

        var body = hero.GetComponent<Rigidbody2D>() ?? throw new InvalidOperationException("Hero body is missing.");
        var position = new Vector3(x, floor.point.y + 1.9f, hero.transform.position.z);
        hero.transform.position = position;
        body.position = position;
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
    }

    internal static JObject ApproachBlueWhale(HeroController hero)
    {
        var player = PlayerData.instance;
        var from = hero.transform.position;
        var arena = SceneManager.GetSceneByName("Bay_Island_Basement_boss");
        if (!TestRuntime.IsRoomTest || SceneManager.GetActiveScene().name != "Bay_Island_Basement" ||
            hero.sceneEntryGate == null || hero.sceneEntryGate.name != "top1" || !hero.CanInput() ||
            player.GetBool("BaySubmersibleDidFirstTravel") || player.GetBool("blueWhale_encountered") ||
            !arena.isLoaded || from.y < 200f)
            throw new InvalidOperationException("Blue Whale placement requires a fresh isolated basement test from top1.");

        var bossScene = arena.GetRootGameObjects().Single(root => root.name == "Boss Scene").transform;
        var controller = bossScene.GetComponents<PlayMakerFSM>().Single(fsm => fsm.FsmName == "Control");
        var range = bossScene.Find("Start Range").GetComponent<BoxCollider2D>();
        if (controller.ActiveStateName != "Idle" || !range.isActiveAndEnabled || !range.isTrigger)
            throw new InvalidOperationException("Blue Whale's native start range must be idle and active.");

        // Land through the top of the native trigger, on the arena side of the closed west gate.
        var bounds = range.bounds;
        var position = new Vector3(bounds.min.x + 28f, bounds.max.y + 5f, from.z);
        var obstruction = Physics2D.Raycast(position, Vector2.down, position.y - bounds.center.y, 1 << 8);
        if (obstruction.collider != null)
            throw new InvalidOperationException($"Blue Whale's descent into Start Range is blocked by {obstruction.collider.name} at {obstruction.point}.");

        var body = hero.GetComponent<Rigidbody2D>() ?? throw new InvalidOperationException("Hero body is missing.");
        hero.transform.position = position;
        body.position = position;
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        return new JObject
        {
            ["fromX"] = from.x, ["fromY"] = from.y, ["x"] = position.x, ["y"] = position.y,
            ["startRangeTop"] = bounds.max.y
        };
    }

    internal static JObject StageBlueWhaleEscape(HeroController hero)
    {
        var arena = SceneManager.GetSceneByName("Bay_Island_Basement_boss");
        if (!TestRuntime.IsRoomTest || SceneManager.GetActiveScene().name != "Bay_Island_Basement" ||
            hero.sceneEntryGate == null || hero.sceneEntryGate.name != "top1" || hero.cState.dead || !arena.isLoaded)
            throw new InvalidOperationException("Blue Whale escape placement requires the isolated basement test from top1.");

        var head = FindEnemy(Combat.NativeBossCatalog.WhaleHead, includeInactive: true);
        var gate = arena.GetRootGameObjects().Single(root => root.name == "Boss Scene").transform
            .Find("Battle Gates/Blue Whale Gate");
        if (head == null || !head.GetComponents<PlayMakerFSM>().Any(fsm => fsm.FsmName == "Control" && fsm.ActiveStateName == "Dead") ||
            !gate.GetComponents<PlayMakerFSM>().Any(fsm => fsm.FsmName == "Control" && fsm.ActiveStateName is "Open" or "Opened") ||
            gate.GetComponentsInChildren<Collider2D>().Any(collider => collider.isActiveAndEnabled && !collider.isTrigger))
            throw new InvalidOperationException("Blue Whale's native ending must finish and release the west gate.");

        // Start over the water just east of the released gate. A native left dash
        // clears the ledge and the player still crosses the gate and exit trigger.
        var from = hero.transform.position;
        var position = new Vector3(gate.position.x + 4f, gate.position.y - 1f, from.z);
        int journalKills = EnemyJournalManager.GetKilledEnemies().SingleOrDefault(record => record.name == "Blueblood Whale")?.KillCount ?? 0;
        if (Physics2D.OverlapCircle(position, 0.6f, 1 << 8) != null)
            throw new InvalidOperationException("Blue Whale's west escape staging point is obstructed.");
        // Clear the native surface constraint before relocating a swimmer.
        hero.GetComponent<HeroWaterController>().ExitWaterRegionIfInside();
        var body = hero.GetComponent<Rigidbody2D>() ?? throw new InvalidOperationException("Hero body is missing.");
        hero.transform.position = position;
        body.position = position;
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        return new JObject
        {
            ["fromX"] = from.x, ["fromY"] = from.y, ["x"] = position.x, ["y"] = position.y,
            ["journalKills"] = journalKills
        };
    }

    internal static JObject ApproachBlueAngel(HeroController hero)
    {
        var scene = SceneManager.GetActiveScene();
        if (!TestRuntime.IsRoomTest || scene.name != "Bay_Cave_10" ||
            hero.sceneEntryGate == null || hero.sceneEntryGate.name != "right1" || !hero.CanInput() ||
            PlayerData.instance.GetBool("defeatedBlueAngel"))
            throw new InvalidOperationException("Blue Angel placement requires an isolated Bay_Cave_10 test from right1 before defeat.");

        var bossScene = scene.GetRootGameObjects().Single(root => root.name == "Boss Scene").transform;
        var intro = bossScene.GetComponents<PlayMakerFSM>().Single(fsm => fsm.FsmName == "Intro Sequence");
        var range = bossScene.Find("Refight Range").GetComponent<BoxCollider2D>();
        var from = hero.transform.position;
        float east = range.bounds.max.x;
        float x = east + 4f;
        if (intro.ActiveStateName != "Encountered" || !range.isActiveAndEnabled || !range.isTrigger || from.x <= x)
            throw new InvalidOperationException("Blue Angel's native refight range must be active with the hero approaching from the east.");

        // Keep the ray in the lower approach passage under the right1 entry shaft.
        var floor = Physics2D.Raycast(new Vector2(x, 16f), Vector2.down, 7f, 1 << 8);
        if (floor.collider == null || floor.collider.isTrigger || floor.distance < 1f)
            throw new InvalidOperationException("Blue Angel's lower approach floor was not found outside Refight Range.");

        var body = hero.GetComponent<Rigidbody2D>() ?? throw new InvalidOperationException("Hero body is missing.");
        var position = new Vector3(x, floor.point.y + 1.9f, from.z);
        hero.transform.position = position;
        body.position = position;
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        return new JObject
        {
            ["fromX"] = from.x, ["fromY"] = from.y, ["x"] = position.x, ["y"] = position.y,
            ["floor"] = PathOf(floor.collider.transform), ["floorY"] = floor.point.y, ["fightRangeEastX"] = east
        };
    }

    internal static JObject ApproachBlueblood(HeroController hero)
    {
        var scene = SceneManager.GetActiveScene();
        var player = PlayerData.instance;
        if (!TestRuntime.IsRoomTest || scene.name != "Bay_Treasure_Island" ||
            hero.sceneEntryGate == null || hero.sceneEntryGate.name != "door_arrive" || !hero.CanInput() ||
            player.GetBool("bayPirateBossFinalEncountered") || player.GetBool("upgradedSeafarerCrest"))
            throw new InvalidOperationException("Blueblood placement requires a fresh isolated Treasure Island visit from door_arrive.");

        var root = scene.GetRootGameObjects().Single(candidate => candidate.name == "Boss Scene Control");
        var boss = root.transform.Find("Boss Scene/Bay Pirate Boss");
        var control = boss.GetComponents<PlayMakerFSM>().Single(fsm => fsm.FsmName == "Control");
        var intro = boss.Find("Final Intro NPC");
        var range = intro.GetComponent<BoxCollider2D>();
        var dialogue = intro.GetComponents<PlayMakerFSM>().Single(fsm => fsm.FsmName == "Control");
        if (control.ActiveStateName != "Final Idle" || dialogue.ActiveStateName != "Idle" ||
            !range.isActiveAndEnabled || !range.isTrigger)
            throw new InvalidOperationException("Blueblood's native introduction must be waiting with its entry trigger enabled.");

        // The story's submarine entry is below the clifftop. Land on the native floor west of the intro trigger.
        var bounds = range.bounds;
        float x = bounds.min.x - 4f;
        var floor = Physics2D.Raycast(new Vector2(x, bounds.max.y + 1.5f), Vector2.down, 4f, 1 << 8);
        if (floor.collider == null || floor.collider.isTrigger || Mathf.Abs(floor.point.y - 55f) > 0.3f)
            throw new InvalidOperationException("Blueblood's clifftop floor was not found west of the intro trigger.");

        var body = hero.GetComponent<Rigidbody2D>() ?? throw new InvalidOperationException("Hero body is missing.");
        var from = hero.transform.position;
        var position = new Vector3(x, floor.point.y + 1.9f, from.z);
        hero.SetHeroParent(null);
        hero.transform.position = position;
        body.position = position;
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        if (GameCameras.instance != null && GameCameras.instance.cameraController is { } camera)
            camera.SnapTo(position.x, position.y);
        return new JObject
        {
            ["fromX"] = from.x, ["fromY"] = from.y, ["x"] = position.x, ["y"] = position.y,
            ["floorY"] = floor.point.y, ["triggerWestX"] = bounds.min.x
        };
    }

    // Exercise the real coroutine on an inert source, never the boss or its FSM.
    internal static JObject Clash(HeroController hero, string variant)
    {
        var scene = SceneManager.GetActiveScene();
        if (!TestRuntime.IsRoomTest || scene.name != "Organ_01" || hero.sceneEntryGate?.name != "left1" ||
            !hero.CanInput() || variant is not ("normal" or "small") ||
            scene.GetRootGameObjects().Single(root => root.name == "Boss Scene").GetComponents<PlayMakerFSM>()
                .Single(f => f.FsmName == "Control").ActiveStateName != "Init")
            throw new InvalidOperationException("Expected isolated pre-battle Organ_01/left1.");
        var source = new GameObject("Clash probe");
        source.SetActive(false);
        UnityEngine.Object.Destroy(source, 1f);
        var damage = source.AddComponent<DamageHero>();
        bool small = variant == "small";
        AccessTools.Field(typeof(DamageHero), "noClashFreeze").SetValue(damage, small);
        var field = AccessTools.Field(typeof(DamageHero), "ClashEvents");
        var events = Activator.CreateInstance(field.FieldType, true);
        AccessTools.Field(field.FieldType, "OnClashRight").SetValue(events, new UnityEngine.Events.UnityEvent());
        field.SetValue(damage, events);
        var point = source.transform.position = new Vector3(hero.transform.position.x, hero.transform.position.y + 1, 0);
        var routine = (System.Collections.IEnumerator)AccessTools.Method(typeof(DamageHero), "NailClash")
            .Invoke(damage, new object[] { 0f, small ? "Nail Attack" : "Untagged", point });
        hero.StartCoroutine(routine);
        return new JObject { ["small"] = small, ["x"] = point.x, ["y"] = point.y,
            ["audioLimitMs"] = Mathf.CeilToInt(GlobalSettings.Audio.AudioEventFrequencyLimit * 1000f) };
    }

    internal static JObject ApproachPhantom(HeroController hero)
    {
        var scene = SceneManager.GetActiveScene();
        if (!TestRuntime.IsRoomTest || scene.name != "Organ_01" || hero.sceneEntryGate == null ||
            hero.sceneEntryGate.name != "left1" || !hero.CanInput() || PlayerData.instance.GetBool("defeatedPhantom"))
            throw new InvalidOperationException("Expected an isolated, undefeated Organ_01/left1 visit.");

        var stage = scene.GetRootGameObjects().Single(root => root.name == "Boss Scene");
        var trigger = stage.GetComponent<BoxCollider2D>();
        if (!trigger.isActiveAndEnabled || !trigger.isTrigger || stage.GetComponents<PlayMakerFSM>()
                .Single(f => f.FsmName == "Control").ActiveStateName != "Init")
            throw new InvalidOperationException("Phantom entry trigger is not waiting for the hero.");

        // Land between the east gate and the trigger. Only the subsequent walk starts the organ sequence.
        float east = trigger.bounds.max.x;
        float x = east + 2f;
        var floor = Physics2D.Raycast(new Vector2(x, trigger.bounds.center.y), Vector2.down, 14f, 1 << 8);
        if (floor.collider == null || floor.collider.isTrigger || floor.normal.y < 0.8f || floor.point.y < trigger.bounds.min.y)
            throw new InvalidOperationException("No safe floor east of the Phantom trigger.");
        var from = hero.transform.position;
        var position = new Vector3(x, floor.point.y + 1.9f, from.z);
        var body = hero.GetComponent<Rigidbody2D>();
        hero.SetHeroParent(null);
        hero.transform.position = position;
        body.position = position;
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        if (GameCameras.instance != null && GameCameras.instance.cameraController != null)
            GameCameras.instance.cameraController.SnapTo(position.x, position.y);
        return new JObject { ["fromX"] = from.x, ["fromY"] = from.y, ["x"] = x, ["y"] = position.y,
            ["floorY"] = floor.point.y, ["east"] = east };
    }

    internal static JObject ApproachGiantGull(HeroController hero)
    {
        var scene = SceneManager.GetActiveScene();
        if (!TestRuntime.IsRoomTest || scene.name != "Bay_Island_Pillars" ||
            hero.sceneEntryGate == null || hero.sceneEntryGate.name != "bot_sub" ||
            PlayerData.instance.GetBool("defeatedBayGull"))
            throw new InvalidOperationException("Giant Gull placement requires a fresh isolated Bay_Island_Pillars visit from bot_sub.");

        var bossScene = scene.GetRootGameObjects().Single(root => root.name == "Boss Scene").transform;
        var gull = bossScene.Find("Bay Gull Huge");
        var control = gull.GetComponents<PlayMakerFSM>().Single(fsm => fsm.FsmName == "Control");
        var range = gull.Find("Wake Range").GetComponent<BoxCollider2D>();
        if (control.ActiveStateName != "Rest" || !range.isActiveAndEnabled || !range.isTrigger)
            throw new InvalidOperationException("The Giant Gull must be resting with its native Wake Range enabled.");

        // The submarine entry is below the arena. Stage on the authored roof just west of Wake Range.
        var bounds = range.bounds;
        float x = bounds.min.x - 1.8f;
        var floor = Physics2D.Raycast(new Vector2(x, bounds.min.y + 2f), Vector2.down, 3f, 1 << 8);
        if (floor.collider == null || floor.collider.isTrigger || Mathf.Abs(floor.point.y - bounds.min.y) > 0.3f)
            throw new InvalidOperationException("The Giant Gull's roof was not found outside Wake Range.");

        var body = hero.GetComponent<Rigidbody2D>() ?? throw new InvalidOperationException("Hero body is missing.");
        var from = hero.transform.position;
        var position = new Vector3(x, floor.point.y + 1.9f, from.z);
        hero.SetHeroParent(null);
        hero.transform.position = position;
        body.position = position;
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        var camera = GameCameras.instance != null ? GameCameras.instance.cameraController : null;
        if (camera != null) camera.SnapTo(position.x, position.y);
        return new JObject
        {
            ["fromX"] = from.x, ["fromY"] = from.y, ["x"] = position.x, ["y"] = position.y,
            ["floorY"] = floor.point.y, ["wakeRangeWestX"] = bounds.min.x
        };
    }

    internal static JObject ApproachBayArmada(HeroController hero, string step)
    {
        var scene = SceneManager.GetActiveScene();
        if (!TestRuntime.IsRoomTest || scene.name != "Bay_Armada" ||
            hero.sceneEntryGate == null || hero.sceneEntryGate.name != "bot2" ||
            step is not ("A" or "B" or "B-edge" or "A-emerge" or "B-emerge" or "A-status" or "B-status"))
            throw new InvalidOperationException("Armada placement requires an isolated Bay_Armada visit from bot2.");

        bool sectionA = step[0] == 'A';
        string group = step.Substring(0, 1);
        var roots = scene.GetRootGameObjects();
        var range = roots.Single(root => root.name == "Battle Scene " + group).GetComponent<BoxCollider2D>();
        if (!range.isActiveAndEnabled || !range.isTrigger ||
            roots.Single(root => root.name == "Post Battle Scene Group " + group).activeInHierarchy)
            throw new InvalidOperationException($"The Armada {group} battle trigger is unavailable or already cleared.");

        var ship = roots.Single(root => root.name == (sectionA ? "Pirate_Sub_midsize" : "Pirate_Sub_large"));
        var submarine = ship.GetComponent<PirateSubControl>();
        var animator = (Animator)AccessTools.Field(typeof(PirateSubControl), "animator").GetValue(submarine)
            ?? throw new InvalidOperationException($"The Armada {group} submarine is missing its authored Animator reference.");
        var deckName = sectionA ? "terrain collider (1)" : "terrain collider (2)";
        var deck = ship.transform.Find("anim parent/art/colliders/" + deckName).GetComponent<BoxCollider2D>();
        float west = range.bounds.min.x;
        float x = west - 2.2f;
        var deckBounds = deck.bounds;
        bool arrived = (bool)AccessTools.Field(typeof(PirateSubControl), "hasArrived").GetValue(submarine);
        int arrivalState = (int)AccessTools.Field(typeof(PirateSubControl), "arriveAnimId").GetValue(submarine);
        var state = animator.GetCurrentAnimatorStateInfo(0);
        bool emerging = animator.enabled && (animator.IsInTransition(0) ||
            state.shortNameHash == arrivalState && state.normalizedTime < 1f);
        bool deckReady = arrived && !emerging && deck.isActiveAndEnabled && !deck.isTrigger &&
            deckBounds.min.x < x && deckBounds.max.x > west + 2f;
        var result = new JObject
        {
            ["nativeArrivalTriggered"] = arrived, ["emerging"] = emerging, ["deckReady"] = deckReady,
            ["deckTop"] = deckBounds.max.y, ["triggerWestX"] = west
        };
        if (step.EndsWith("-status", StringComparison.Ordinal)) return result;

        float y;
        if (step.EndsWith("-emerge", StringComparison.Ordinal))
        {
            // Enter the actual watercraft trigger with the hero collider. The game animates the submarine.
            var appear = (TriggerEnterEvent)AccessTools.Field(typeof(PirateSubControl), "triggerEnterEvent").GetValue(submarine);
            var trigger = appear.GetComponents<BoxCollider2D>()
                .Where(collider => collider.isActiveAndEnabled && collider.isTrigger)
                .OrderByDescending(collider => collider.bounds.size.x).First();
            var bounds = trigger.bounds;
            x = bounds.center.x;
            y = Mathf.Clamp(sectionA ? 25f : 45f, bounds.min.y + 2f, bounds.max.y - 2f);
            if (x >= west - 2f || !trigger.OverlapPoint(new Vector2(x, y)))
                throw new InvalidOperationException($"The Armada {group} submarine trigger is not reachable before battle.");
            result["appearTrigger"] = PathOf(trigger.transform);
        }
        else
        {
            if (!deckReady) throw new InvalidOperationException($"The Armada {group} submarine has not surfaced: {result}.");
            if (step == "B-edge")
            {
                deck = ship.transform.Find("anim parent/art/colliders/terrain collider").GetComponent<BoxCollider2D>();
                deckBounds = deck.bounds;
                x = deckBounds.min.x + 4f;
                result["edgeX"] = deckBounds.min.x;
            }
            var floor = Physics2D.RaycastAll(new Vector2(x, deckBounds.max.y + 1f), Vector2.down, 2f, 1 << 8)
                .FirstOrDefault(hit => hit.collider == deck);
            if (floor.collider == null)
                throw new InvalidOperationException($"The Armada {group} deck is not walkable at x={x:F2}, y={deckBounds.max.y:F2}.");
            y = floor.point.y + 1.9f;
            result["floorY"] = floor.point.y;
        }

        var body = hero.GetComponent<Rigidbody2D>() ?? throw new InvalidOperationException("Hero body is missing.");
        var from = hero.transform.position;
        var position = new Vector3(x, y, from.z);
        hero.SetHeroParent(null);
        hero.transform.position = position;
        body.position = position;
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        var camera = GameCameras.instance != null ? GameCameras.instance.cameraController : null;
        if (camera != null) camera.SnapTo(position.x, position.y);
        result["fromX"] = from.x;
        result["fromY"] = from.y;
        result["x"] = x;
        result["y"] = y;
        return result;
    }

    internal static JObject ApproachBone18(HeroController hero)
    {
        var scene = SceneManager.GetActiveScene();
        if (!TestRuntime.IsRoomTest || scene.name != "Bone_18" || hero.sceneEntryGate?.name != "left1" ||
            !hero.CanInput() || !PlayerData.instance.hasWalljump ||
            SceneData.instance.PersistentBools.GetValueOrDefault("Bone_18", "Battle Scene"))
            throw new InvalidOperationException("Expected a fresh Bone_18 visit from left1 with Cling Grip.");
        var battle = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<BattleScene>())
            .Single(candidate => candidate.isActiveAndEnabled);
        var range = battle.transform.Find("Pilgrim Stomper Fight NPC/Wake Range").GetComponent<BoxCollider2D>();
        if (!range.isActiveAndEnabled || !range.isTrigger || range.bounds.min.x is < 32f or > 34f)
            throw new InvalidOperationException("Expected an active Pilgrim wake range.");
        float x = range.bounds.min.x - 4f;
        var floor = Physics2D.Raycast(new Vector2(x, 23f), Vector2.down, 5f, 1 << 8);
        if (floor.collider == null || floor.collider.isTrigger || Mathf.Abs(floor.point.y - 20f) > 0.6f)
            throw new InvalidOperationException($"No upper arena floor at {x}, y={floor.point.y}.");
        var from = hero.transform.position;
        var position = new Vector3(x, floor.point.y + 1.6f, from.z);
        var body = hero.GetComponent<Rigidbody2D>();
        hero.SetHeroParent(null);
        hero.transform.position = position;
        body.position = position;
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        GameCameras.instance?.cameraController?.SnapTo(position.x, position.y);
        return new JObject { ["fromX"] = from.x, ["fromY"] = from.y, ["x"] = x, ["floorY"] = floor.point.y,
            ["wakeX"] = range.bounds.min.x, ["arena"] = PathOf(battle.transform), ["floor"] = PathOf(floor.transform) };
    }

    internal static JObject ApproachSlabCloakedBattle(HeroController hero)
    {
        var scene = SceneManager.GetActiveScene();
        if (!TestRuntime.IsRoomTest || scene.name != "Slab_16" || hero.sceneEntryGate?.name != "top1" ||
            !hero.CanInput() || PlayerData.instance.slab_cloak_battle_completed)
            throw new InvalidOperationException("Placement requires an unfinished Slab_16 visit from top1.");
        var controller = scene.GetRootGameObjects().Single(root => root.name == "Event Control")
            .transform.Find("Battle Cloaked Scene");
        // The inspect cutscene calls StartBattle after the hero lands in the arena.
        var inspect = controller != null ? controller.Find("Start Inspect") : null;
        var range = inspect != null ? inspect.GetComponent<BoxCollider2D>() : null;
        if (range == null || !range.isActiveAndEnabled || !range.isTrigger || inspect!.GetComponent<PlayMakerNPC>() == null)
            throw new InvalidOperationException("The cloaked battle inspect prompt is unavailable.");
        var prompt = range.bounds.center;
        // The platform starts at x=22.90, just west of the prompt's x=23.56 edge.
        float x = range.bounds.min.x - 0.5f;
        var floor = Physics2D.Raycast(new Vector2(x, prompt.y + 2f), Vector2.down, 3f, 1 << 8);
        if (floor.collider == null || floor.collider.isTrigger || Mathf.Abs(floor.point.y - prompt.y) > 0.75f)
            throw new InvalidOperationException($"No inspect platform at x={x:F2}, y={prompt.y:F2}.");
        var body = hero.GetComponent<Rigidbody2D>() ?? throw new InvalidOperationException("Hero body is missing.");
        var from = hero.transform.position;
        var position = new Vector3(x, floor.point.y + 1.5f, from.z);
        hero.SetHeroParent(null);
        hero.transform.position = position;
        body.position = position;
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        GameCameras.instance?.cameraController?.SnapTo(position.x, position.y);
        return new JObject { ["fromX"] = from.x, ["fromY"] = from.y, ["x"] = x, ["y"] = position.y, ["inspectX"] = prompt.x };
    }

    internal static JObject ApproachFortHulk(HeroController hero)
    {
        var scene = SceneManager.GetActiveScene();
        if (!TestRuntime.IsRoomTest || scene.name != "Bay_Fort_08" ||
            hero.sceneEntryGate == null || hero.sceneEntryGate.name != "left1" || !hero.CanInput() ||
            PlayerData.instance.GetBool("bayFort08_battleCompleted"))
            throw new InvalidOperationException("Fort Hulk placement requires a fresh isolated Bay_Fort_08 visit from left1.");

        var shrine = scene.GetRootGameObjects().Single(root => root.name == "Crest Get Shrine");
        var range = shrine.GetComponent<BoxCollider2D>();
        var control = shrine.GetComponents<PlayMakerFSM>().Single(fsm => fsm.FsmName == "Control");
        if (!range.isActiveAndEnabled || !range.isTrigger || control.ActiveStateName != "Idle")
            throw new InvalidOperationException($"The Seafarer shrine is unavailable (state={control.ActiveStateName}).");

        float x = range.bounds.center.x;
        var floor = Physics2D.Raycast(new Vector2(x, range.bounds.max.y + 2f), Vector2.down, 3.5f, 1 << 8);
        if (floor.collider == null || floor.collider.isTrigger || Mathf.Abs(floor.point.y - 37f) > 0.25f)
            throw new InvalidOperationException($"The Seafarer shrine floor is missing at x={x:F2}.");

        var body = hero.GetComponent<Rigidbody2D>() ?? throw new InvalidOperationException("Hero body is missing.");
        var from = hero.transform.position;
        var position = new Vector3(x, floor.point.y + 1.9f, from.z);
        hero.SetHeroParent(null);
        hero.transform.position = position;
        body.position = position;
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        var camera = GameCameras.instance != null ? GameCameras.instance.cameraController : null;
        if (camera != null) camera.SnapTo(position.x, position.y);
        return new JObject
        {
            ["fromX"] = from.x, ["fromY"] = from.y, ["x"] = position.x, ["y"] = position.y,
            ["floorY"] = floor.point.y
        };
    }

    internal static JObject PlaceKelpPirateCrew(HeroController hero, string stage)
    {
        var scene = SceneManager.GetActiveScene();
        if (!TestRuntime.IsRoomTest || scene.name != "Bay_Cave_11" ||
            hero.sceneEntryGate == null || hero.sceneEntryGate.name != "left1" || !hero.CanInput() ||
            stage is not ("inspect" or "join" or "exit" or "outside"))
            throw new InvalidOperationException("Kelp Pirate Crew placement requires an isolated Bay_Cave_11 visit from left1.");

        var battle = scene.GetRootGameObjects().Single(root => root.name == "Battle Scene");
        float x = 3.8f, floorY = 7f;
        float? inspectX = null;
        if (stage is "inspect" or "join")
        {
            var inspect = battle.transform.Find("Wave Final/Bay Pirate Hulk Kelp Variant/Inspect Region");
            var range = inspect.GetComponent<BoxCollider2D>();
            var control = inspect.GetComponents<PlayMakerFSM>().Single(fsm => fsm.FsmName == "Control");
            if (!range.isTrigger || stage == "inspect" && (!range.isActiveAndEnabled || control.ActiveStateName != "Unencountered"))
                throw new InvalidOperationException("Kelp Pirate Crew's first native inspect prompt is unavailable.");
            inspectX = inspect.TransformPoint(range.offset).x;
            x = stage == "join" ? inspectX.Value : range.bounds.min.x - 1.6f;
            floorY = 51f;
        }
        else if (stage == "exit" && battle.transform.Find("Gates/Battle Gate Kelp").GetComponentsInChildren<Collider2D>(true)
                 .Any(collider => collider.isActiveAndEnabled && !collider.isTrigger))
            throw new InvalidOperationException("Kelp Pirate Crew's battle gate still blocks the exit.");

        // At the inspect prompt the authored terrain box reaches y=51.112, just above the y=51 tile edge.
        var floor = Physics2D.Raycast(new Vector2(x, floorY + 3f), Vector2.down, 3.2f, 1 << 8);
        if (floor.collider == null || floor.collider.isTrigger || Mathf.Abs(floor.point.y - floorY) > 0.2f)
            throw new InvalidOperationException($"Kelp Pirate Crew's authored {stage} floor was not found at x={x:F3}. " +
                (floor.collider != null ? $"Ray hit {floor.collider.name} at y={floor.point.y:F3}." : "Ray hit nothing."));

        var body = hero.GetComponent<Rigidbody2D>() ?? throw new InvalidOperationException("Hero body is missing.");
        var from = hero.transform.position;
        var position = new Vector3(x, floor.point.y + 1.9f, from.z);
        hero.transform.position = position;
        body.position = position;
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        return new JObject
        {
            ["fromX"] = from.x, ["fromY"] = from.y, ["x"] = x, ["y"] = position.y,
            ["floorY"] = floor.point.y, ["inspectX"] = inspectX
        };
    }

    internal static JObject ApproachFourthChorus(HeroController hero, string stage)
    {
        var scene = SceneManager.GetActiveScene();
        if (!TestRuntime.IsRoomTest || scene.name != "Bone_East_08" ||
            hero.sceneEntryGate == null || hero.sceneEntryGate.name != "right1" || !hero.CanInput() ||
            stage is not ("music" or "fight" or "exit" or "beastfly") || PlayerData.instance.defeatedSongGolem != (stage is "exit" or "beastfly"))
            throw new InvalidOperationException("Fourth Chorus placement requires an isolated Bone_East_08 visit from right1 with the matching defeat state.");

        if (stage == "exit") return StageFourthChorusExit(hero);

        var roots = scene.GetRootGameObjects();
        var boss = roots.Single(root => root.name == "Boss Scene").transform;
        var range = boss.Find("Start Range").GetComponent<BoxCollider2D>();
        var platform = boss.Find("Lava Plats/Song Golem Floor (4)").GetComponent<BoxCollider2D>();
        var from = hero.transform.position;
        // A guest may receive the host's fight state before placement. Inactive colliders have empty bounds.
        float rangeEastX = range.transform.TransformPoint(range.offset + Vector2.right * (range.size.x * 0.5f)).x;
        float x = rangeEastX + 3.5f;
        float rayY = platform.bounds.max.y + 3f;
        if (!range.isTrigger || from.x <= x)
            throw new InvalidOperationException("Fourth Chorus placement requires the native fight trigger and an approach from the east.");

        if (stage == "beastfly")
        {
            var arena = SceneManager.GetSceneByName("Bone_East_08_boss_beastfly");
            if (!arena.isLoaded) throw new InvalidOperationException("Missing rematch arena.");
            var rematch = arena.GetRootGameObjects().Single(root => root.name == "Boss Scene Beastfly").transform;
            range = rematch.Find("Beastfly States/Active/Bone Flyer Giant/Wake Range").GetComponent<BoxCollider2D>();
            rangeEastX = range.transform.TransformPoint(range.offset + Vector2.right * (range.size.x * 0.5f)).x;
            platform = rematch.Find("Lava Plats/Song Golem Floor 5").GetComponent<BoxCollider2D>();
            x = platform.bounds.center.x;
            rayY = platform.bounds.max.y + 3f;
            if (!range.isTrigger || x <= rangeEastX || x >= from.x) throw new InvalidOperationException("Expected a platform east of the wake range.");
        }
        if (stage == "music")
        {
            // Enter the eastern Music Region on solid terrain before crossing the lava gap.
            var region = roots.Single(root => root.name == "Music Region").GetComponents<BoxCollider2D>()
                .Single(collider => collider.isActiveAndEnabled && collider.isTrigger && collider.bounds.min.x > rangeEastX);
            x = region.bounds.max.x - 2f;
            rayY = 10.5f;
            if (from.x <= region.bounds.max.x)
                throw new InvalidOperationException("Fourth Chorus music placement requires the hero outside the eastern Music Region.");
        }

        // The rematch has overlapping terrain. Require an actual hit on the live platform,
        // not whichever collider Unity happens to return first.
        var floor = stage == "beastfly"
            ? Physics2D.RaycastAll(new Vector2(x, rayY), Vector2.down, 4.5f, 1 << 8).FirstOrDefault(hit => hit.collider == platform)
            : Physics2D.Raycast(new Vector2(x, rayY), Vector2.down, 4.5f, 1 << 8);
        if (floor.collider == null || floor.collider.isTrigger || (stage == "fight" && floor.collider != platform))
            throw new InvalidOperationException($"Fourth Chorus {stage} placement could not find the expected floor.");

        var body = hero.GetComponent<Rigidbody2D>() ?? throw new InvalidOperationException("Hero body is missing.");
        var position = new Vector3(x, floor.point.y + 1.9f, from.z);
        hero.transform.position = position;
        body.position = position;
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        return new JObject
        {
            ["stage"] = stage, ["fromX"] = from.x, ["fromY"] = from.y, ["x"] = position.x, ["y"] = position.y,
            ["floor"] = PathOf(floor.collider.transform), ["floorY"] = floor.point.y,
            ["fightRangeEastX"] = rangeEastX, ["fightRangeActive"] = range.isActiveAndEnabled
        };
    }

    private static JObject StageFourthChorusExit(HeroController hero)
    {
        // Stage below the east gate on the native ledge. The route still has to walk into right1.
        const float x = 148.7f;
        var floor = Physics2D.Raycast(new Vector2(x, 20.5f), Vector2.down, 3f, 1 << 8);
        if (floor.collider == null || floor.collider.isTrigger || Mathf.Abs(floor.point.y - 18f) > 0.25f)
            throw new InvalidOperationException("Fourth Chorus exit placement could not find the native eastern ledge.");

        var body = hero.GetComponent<Rigidbody2D>() ?? throw new InvalidOperationException("Hero body is missing.");
        var from = hero.transform.position;
        var position = new Vector3(x, floor.point.y + 1.9f, from.z);
        hero.transform.position = position;
        body.position = position;
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        return new JObject
        {
            ["fromX"] = from.x, ["fromY"] = from.y, ["x"] = position.x, ["y"] = position.y,
            ["floor"] = PathOf(floor.collider.transform), ["floorY"] = floor.point.y
        };
    }

    internal static JObject ApproachCarmelita(HeroController hero)
    {
        var scene = SceneManager.GetActiveScene();
        if (!TestRuntime.IsRoomTest || scene.name != "Memory_Ant_Queen" ||
            hero.sceneEntryGate == null || hero.sceneEntryGate.name != "door_wakeInMemory" ||
            !hero.CanInput() || PlayerData.instance.defeatedAntQueen)
            throw new InvalidOperationException("Carmelita placement requires a fresh isolated memory test after waking up.");

        var bossScene = scene.GetRootGameObjects().Single(root => root.name == "Boss Scene").transform;
        var region = bossScene.Find("Challenge Region");
        var trigger = region.GetComponent<BoxCollider2D>();
        var challenge = region.GetComponents<PlayMakerFSM>().Single(fsm => fsm.FsmName == "Challenge");
        float x = trigger.bounds.min.x - 3f;
        if (!trigger.isActiveAndEnabled || !trigger.isTrigger || challenge.ActiveStateName != "Idle" ||
            hero.transform.position.x >= x)
            throw new InvalidOperationException("Carmelita's native challenge region is not waiting for a visitor from the left.");

        // Chunk 0 4 has a level floor at y=18 east of the final approach wall.
        var floor = Physics2D.Raycast(new Vector2(x, 21f), Vector2.down, 4f, 1 << 8);
        if (floor.collider == null || floor.collider.isTrigger || Mathf.Abs(floor.point.y - 18f) > 0.1f)
            throw new InvalidOperationException("Carmelita's approach floor was not found.");

        var body = hero.GetComponent<Rigidbody2D>() ?? throw new InvalidOperationException("Hero body is missing.");
        var from = hero.transform.position;
        var position = new Vector3(x, floor.point.y + 1.9f, from.z);
        hero.transform.position = position;
        body.position = position;
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        return new JObject { ["fromX"] = from.x, ["fromY"] = from.y, ["x"] = position.x, ["y"] = position.y };
    }

    internal const string SilkMotherScene = "Cradle_03";
    internal const string SilkMotherPath = "Boss Scene[0]/Silk Boss[0]";

    private static Transform SilkMotherIntro(HeroController hero)
    {
        var scene = SceneManager.GetActiveScene();
        if (!TestRuntime.IsRoomTest || scene.name != SilkMotherScene ||
            hero.sceneEntryGate == null || hero.sceneEntryGate.name != "left2")
            throw new InvalidOperationException("Silk Mother setup requires an isolated Cradle_03 test entered from left2.");
        return scene.GetRootGameObjects().Single(root => root.name == "Boss Scene").transform.Find("Intro Sequence");
    }

    internal static void ApproachSilkMother(HeroController hero)
    {
        var intro = SilkMotherIntro(hero);
        var region = intro.Find("Challenge Region").GetComponent<BoxCollider2D>();
        if (!region.isActiveAndEnabled || !region.isTrigger ||
            !intro.GetComponents<PlayMakerFSM>().Any(fsm => fsm.FsmName == "First Challenge" && fsm.ActiveStateName == "Idle"))
            throw new InvalidOperationException("Silk Mother's native challenge region is not waiting for a visitor.");
        float x = region.bounds.center.x;
        var floor = Physics2D.Raycast(new Vector2(x, 134f), Vector2.down, 3f, 1 << 8);
        if (floor.collider == null || floor.collider.isTrigger || Mathf.Abs(floor.point.y - 132f) > 0.1f)
            throw new InvalidOperationException("Silk Mother's challenge floor was not found.");

        var body = hero.GetComponent<Rigidbody2D>() ?? throw new InvalidOperationException("Hero body is missing.");
        var position = new Vector3(x, floor.point.y + 1.9f, hero.transform.position.z);
        hero.transform.position = position;
        body.position = position;
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
    }

    internal static bool SilkMotherCanStrike(HealthManager enemy) => enemy.GetComponents<PlayMakerFSM>()
        .FirstOrDefault(machine => machine.FsmName == "Phase Control")?.ActiveStateName is
            "P1" or "P2" or "P3" or "P4" or "P5" or "P6";

    internal static JObject ChallengeSilkMother(HeroController hero)
    {
        var region = SilkMotherIntro(hero).Find("Challenge Region");
        var fsm = region.GetComponents<PlayMakerFSM>().Single(machine => machine.FsmName == "Challenge");
        var npc = region.GetComponent<PlayMakerNPC>();
        string before = fsm.ActiveStateName;
        var trigger = region.GetComponent<BoxCollider2D>();
        float x = hero.transform.position.x;
        if (!trigger.isActiveAndEnabled || before != "In Region" || !hero.CanInteract() ||
            x < trigger.bounds.min.x || x > trigger.bounds.max.x ||
            !npc.isActiveAndEnabled || npc.IsDisabled || npc.IsBlocked)
            throw new InvalidOperationException($"Native Silk Mother challenge is unavailable (state={before}, x={x:F2}, canInteract={hero.CanInteract()}).");

        // The native interaction manager queues this same NPC action on a key edge.
        npc.QueueInteraction();
        return new JObject { ["x"] = x, ["before"] = before, ["after"] = fsm.ActiveStateName };
    }

    internal static void ApproachMother(HeroController hero)
    {
        if (!TestRuntime.IsRoomTest || SceneManager.GetActiveScene().name != "Tut_03")
            throw new InvalidOperationException("Mossbone Mother approach requires the isolated Tut_03 test.");
        PlayerData.instance.isInvincible = true;
        var scene = SceneManager.GetActiveScene();
        var control = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(true))
            .Single(machine => machine.name == "Mossbone Mother" && machine.FsmName == "Control" && machine.isActiveAndEnabled);
        var proximity = control.FsmStates.Single(state => state.Name == "Dormant").Actions.OfType<CheckAlertRangeByName>().Single();
        var range = control.GetComponentsInChildren<AlertRange>(true).Single(item => item.name == proximity.alertRangeName);
        var bounds = range.GetComponent<Collider2D>().bounds;
        hero.transform.position = new Vector3(bounds.center.x, bounds.center.y, hero.transform.position.z);
    }

    internal static void ApproachCocoon(HeroController hero)
    {
#if WITH_SSMP
        var scene = SceneManager.GetActiveScene();
        if (!TestRuntime.IsRoomTest || scene.name != Combat.CombatCatalog.GloomflyScene)
            throw new InvalidOperationException("Cocoon approach requires the isolated room test in Abyss_02.");
        var machine = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(false))
            .Single(fsm => fsm.FsmName == "Control" && PathOf(fsm.transform) == Combat.CombatCatalog.CocoonPath);
        PlayerData.instance.isInvincible = true;
        Vector3 point = machine.transform.position;
        hero.transform.position = new Vector3(point.x - 0.6f, point.y, hero.transform.position.z);
#else
        throw new InvalidOperationException("Cocoon approach requires the room build.");
#endif
    }

#if WITH_SSMP
    internal static JObject GloomflyHealthAction(string action, int hp, HeroController hero)
    {
        if (!TestRuntime.IsRoomTest || Room.RoomPlugin.Client?.IsConnected != true ||
            SceneManager.GetActiveScene().name != Combat.CombatCatalog.GloomflyScene)
            throw new InvalidOperationException("Health action requires a connected isolated Gloomfly test.");
        var cocoon = SceneManager.GetActiveScene().GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(false))
            .Single(fsm => fsm.FsmName == "Control" && PathOf(fsm.transform) == Combat.CombatCatalog.CocoonPath);
        var fly = cocoon.FsmVariables.FindFsmGameObject(Combat.CombatCatalog.GloomflyVariable)?.Value;
        if (fly == null || !fly.activeInHierarchy || fly.GetComponent<HealthManager>() is not { isDead: false } health)
            throw new InvalidOperationException("The native Gloomfly has not hatched.");
        return HealthAction(health, action, hp, hero);
    }

    internal static JObject LibraryHealthAction(string path, string action, int hp, HeroController hero)
    {
        var scene = SceneManager.GetActiveScene();
        if (!TestRuntime.IsRoomTest || Room.RoomPlugin.Client?.IsConnected != true || scene.name != "Library_02" ||
            !path.StartsWith(Combat.EncounterCatalog.LibraryEntry.ControllerPath + "/", StringComparison.Ordinal))
            throw new InvalidOperationException("Health action requires an isolated first Library encounter slot.");
        var health = FindEnemy(path, includeInactive: false) ?? throw new InvalidOperationException("The encounter slot is inactive.");
        return HealthAction(health, action, hp, hero);
    }

    private static JObject HealthAction(HealthManager health, string action, int hp, HeroController hero)
    {
        int before = health.hp;
        NailImbuementConfig? imbuement = null;
        switch (action)
        {
            case "read":
                break;
            case "setHp" when hp is >= 0 and <= 50:
                RunHealthAction(new SetHP { target = HealthTarget(health), hp = new FsmInt { Value = hp } });
                break;
            case "addHp" when hp is >= 1 and <= 50:
                RunHealthAction(new AddHP { target = HealthTarget(health), amount = new FsmInt { Value = hp }, healToMax = new FsmBool() });
                break;
            case "specialOn" or "specialOff":
                RunHealthAction(new SetSpecialDeath
                {
                    target = HealthTarget(health), hasSpecialDeath = new FsmBool { Value = action == "specialOn" }
                });
                break;
            case "fireNeedle" or "poisonNeedle":
                if (!hero.CanAttack()) throw new InvalidOperationException("The hero cannot attack yet.");
                var nail = hero.GetComponentInChildren<HeroNailImbuement>(true) ??
                    throw new InvalidOperationException("Native HeroNailImbuement was not found.");
                nail.SetElement(action == "fireNeedle" ? NailElements.Fire : NailElements.Poison);
                imbuement = nail.GetConfig(nail.GetCurrentElement(includeNailArt: false)) ??
                    throw new InvalidOperationException("Native nail imbuement was not found.");
                var (anchor, dx, dy) = ComputeApproach(health, hp);
                Attack(hero, health, dx, dy, anchor);
                break;
            default:
                throw new ArgumentException("Unsupported isolated health action.", nameof(action));
        }
        var tags = health.GetComponent<TagDamageTaker>();
        return new JObject
        {
            ["action"] = action, ["imbuement"] = imbuement?.name, ["before"] = before, ["hp"] = health.hp,
            ["nailDamage"] = PlayerData.instance.nailDamage,
            ["nativeEffect"] = imbuement == null ? null : new JObject
            {
                ["tag"] = imbuement.DamageTag != null ? imbuement.DamageTag.name : null,
                ["lagHitCount"] = imbuement.LagHits?.HitCount,
                ["lagHitDelay"] = imbuement.LagHits?.HitDelay
            },
            ["dead"] = health.isDead, ["specialDeath"] = health.hasSpecialDeath, ["objectId"] = health.GetInstanceID(),
            ["tags"] = tags == null ? new JArray() : new JArray(tags.TaggedDamage.Keys.Select(tag => tag.name))
        };
    }

    private static FsmOwnerDefault HealthTarget(HealthManager health) => new()
    {
        OwnerOption = OwnerDefaultOption.SpecifyGameObject,
        GameObject = new FsmGameObject { Value = health.gameObject }
    };

    private static void RunHealthAction(FsmStateAction action)
    {
        // Use a detached PlayMaker state to execute the shipped action on the selected actor.
        action.Init(new FsmState(new Fsm()));
        action.OnEnter();
    }

    internal static JObject ApplyCollectorExtraDamage(string source, int damage, HeroController hero)
    {
        if (!TestRuntime.IsRoomTest || Room.RoomPlugin.Client?.IsConnected != true ||
            SceneManager.GetActiveScene().name != Combat.CombatCatalog.CollectorScene)
            throw new InvalidOperationException("Extra damage probe requires a connected Collector room test.");
        if (damage < 1 || damage > Combat.CombatCatalog.MaxHp(Combat.CombatCatalog.Collector))
            throw new ArgumentOutOfRangeException(nameof(damage));
        var enemy = FindEnemy(Combat.CombatCatalog.CollectorPath, includeInactive: false);
        if (enemy == null || enemy.isDead || enemy.hp <= 0)
            throw new InvalidOperationException("No live Collector in the active scene.");
        int before = enemy.hp;
        switch (source)
        {
            case "ticker":
                // Seed one target and run exactly one native ticker update in the fixture.
                var fixture = new GameObject("SilkConnect damage ticker test");
                try
                {
                    var ticker = fixture.AddComponent<DamageEffectTicker>();
                    ticker.enabled = false;
                    var targets = (List<GameObject>)AccessTools.Field(typeof(DamageEffectTicker), "enemyList").GetValue(ticker);
                    targets.Add(enemy.gameObject);
                    AccessTools.Field(typeof(DamageEffectTicker), "damageInterval").SetValue(ticker, 0.2f);
                    AccessTools.Field(typeof(DamageEffectTicker), "damageAmount").SetValue(ticker, damage);
                    AccessTools.Field(typeof(DamageEffectTicker), "timer").SetValue(ticker, 0.2f);
                    AccessTools.Method(typeof(DamageEffectTicker), "Update").Invoke(ticker, null);
                }
                finally { UnityEngine.Object.Destroy(fixture); }
                break;
            case "hit":
                enemy.ApplyExtraDamage(new HitInstance
                {
                    Source = hero.gameObject, DamageDealt = damage, Multiplier = 1f, AttackType = AttackTypes.Nail
                });
                break;
            default:
                throw new ArgumentException("Use ticker or hit.", nameof(source));
        }
        return new JObject
        {
            ["source"] = source, ["before"] = before, ["after"] = enemy.hp, ["dead"] = enemy.isDead
        };
    }
#endif

    internal static void SpikeOfflineGloomfly()
    {
#if WITH_SSMP
        var scene = SceneManager.GetActiveScene();
        if (!TestRuntime.IsRoomTest || scene.name != Combat.CombatCatalog.GloomflyScene ||
            Room.RoomPlugin.Client?.IsConnected != false)
            throw new InvalidOperationException("Spike probe requires a disconnected room test in Abyss_02.");
        var roots = scene.GetRootGameObjects();
        var cocoon = roots.SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(false))
            .Single(fsm => fsm.FsmName == "Control" && PathOf(fsm.transform) == Combat.CombatCatalog.CocoonPath);
        var fly = cocoon.FsmVariables.FindFsmGameObject(Combat.CombatCatalog.GloomflyVariable)?.Value;
        var enemy = fly != null ? fly.GetComponent<HealthManager>() : null;
        if (enemy == null || enemy.isDead || !fly!.activeInHierarchy)
            throw new InvalidOperationException("The cocoon has no active fly to strike.");
        var spike = roots.SelectMany(root => root.GetComponentsInChildren<Collider2D>(false))
            .First(collider => PathOf(collider.transform) == "Spike Collider (5)[0]");
        // Reproduce the observed native spike hit without waiting for idle AI to cross the hazard.
        enemy.Hit(new HitInstance
        {
            Source = spike.gameObject, AttackType = AttackTypes.Spikes,
            DamageDealt = 1000, Multiplier = 1, IsFirstHit = true
        });
#else
        throw new InvalidOperationException("The spike probe requires the room build.");
#endif
    }

#if WITH_SSMP
    private static readonly AccessTools.FieldRef<CollectableItemPickup, double> SpinePickupTime =
        AccessTools.FieldRefAccess<CollectableItemPickup, double>("canPickupTime");
    private static readonly AccessTools.FieldRef<CollectableItemPickup, bool> SpinePickupActivated =
        AccessTools.FieldRefAccess<CollectableItemPickup, bool>("activatedRead");
#endif

    internal static JObject ProbeSpine(HeroController hero, string argument)
    {
#if WITH_SSMP
        if (!TestRuntime.IsRoomTest || SceneManager.GetActiveScene().name != "Bone_East_14")
            throw new InvalidOperationException("The spine probe requires the isolated Bone_East_14 room test.");
        if (argument == "approach")
        {
            // The two room variants place their mid-room Spine Floater at x=62.75.
            const float x = 65.25f;
            var floor = Physics2D.Raycast(new Vector2(x, 21f), Vector2.down, 10f, 1 << 8);
            if (floor.collider == null || floor.collider.isTrigger || floor.normal.y < 0.7f)
                throw new InvalidOperationException("The Spine Floater approach floor was not found.");
            var body = hero.GetComponent<Rigidbody2D>() ?? throw new InvalidOperationException("Hero body is missing.");
            var position = new Vector3(x, floor.point.y + 1.9f, hero.transform.position.z);
            hero.transform.position = position;
            body.position = position;
            body.linearVelocity = Vector2.zero;
            Physics2D.SyncTransforms();
            return Position(hero.transform);
        }

        if (argument == "pickups" || argument.StartsWith("collect:", StringComparison.Ordinal))
        {
            // Include active native pickups even while their pool places them outside the active scene.
            var pickups = UnityEngine.Object.FindObjectsByType<CollectableItemPickup>(FindObjectsSortMode.None)
                .Where(pickup => pickup.isActiveAndEnabled && pickup.Item?.name == "Common Spine" && !SpinePickupActivated(pickup));
            if (argument == "pickups")
                return new JObject { ["pickups"] = new JArray(pickups.Select(pickup => new JObject
                {
                    ["instance"] = pickup.gameObject.GetInstanceID(),
                    ["ready"] = Time.timeAsDouble >= SpinePickupTime(pickup),
                    ["x"] = pickup.transform.position.x,
                    ["y"] = pickup.transform.position.y
                })) };
            if (!int.TryParse(argument.Substring("collect:".Length), out int pickupId) ||
                pickups.SingleOrDefault(pickup => pickup.gameObject.GetInstanceID() == pickupId) is not { } targetPickup)
                throw new InvalidOperationException("Choose an active local Common Spine pickup.");
            if (Time.timeAsDouble < SpinePickupTime(targetPickup))
                throw new InvalidOperationException("The native pickup delay is still active.");
            AccessTools.Method(typeof(CollectableItemPickup), "DoPickupInstant").Invoke(targetPickup, Array.Empty<object>());
            if (!SpinePickupActivated(targetPickup)) throw new InvalidOperationException("Native pickup did not activate.");
            return new JObject { ["instance"] = pickupId, ["item"] = "Common Spine" };
        }

        var spines = UnityEngine.Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)
            .Where(machine => machine.FsmName == "Control" && Combat.SpineFloaterVolley.IsSpine(machine.name)).ToArray();
        if (argument == "state")
            return new JObject
            {
                ["commonSpine"] = CollectableItemManager.GetItemByName("Common Spine")?.CollectedAmount ?? 0,
                ["spines"] = new JArray(spines.Select(spine => new JObject
                {
                    ["instance"] = spine.gameObject.GetInstanceID(),
                    ["state"] = spine.ActiveStateName,
                    ["x"] = spine.transform.position.x,
                    ["y"] = spine.transform.position.y,
                    ["angle"] = spine.transform.eulerAngles.z,
                    ["parent"] = spine.transform.parent?.name,
                    ["hasResponder"] = spine.GetComponent<ReceivedDamageProxy>() != null
                }))
            };
        if (!int.TryParse(argument, out int instance) || !hero.CanAttack())
            throw new InvalidOperationException("Choose a local spine when the player can attack.");
        var target = spines.SingleOrDefault(spine => spine.gameObject.GetInstanceID() == instance && spine.ActiveStateName == "Thunk");
        var hurtbox = target != null ? target.GetComponents<Collider2D>().FirstOrDefault(c => c.isActiveAndEnabled) : null;
        if (hurtbox == null) throw new InvalidOperationException("The selected local spine has no active hurtbox.");
        Vector3 anchor = hurtbox.bounds.center;
        float offset = Physics2D.Linecast(anchor, anchor + Vector3.left, 1 << 8).collider == null ? -0.75f : 0.75f;
        AttackAt(hero, anchor, offset, 0f);
        return new JObject { ["instance"] = instance, ["x"] = anchor.x, ["y"] = anchor.y };
#else
        throw new InvalidOperationException("The spine probe requires the room build.");
#endif
    }

    internal const string BlueAngelPath = "Boss Scene[0]/Blue Angel[0]";

    internal static bool TryBlueAngelAttack(HeroController hero)
    {
        var enemy = FindEnemy(BlueAngelPath, includeInactive: false);
        if (!hero.CanAttack() || enemy == null || enemy.isDead || enemy.IsInvincible ||
            enemy.GetComponent<Renderer>() is { enabled: false } || FindPrimaryHurtbox(enemy) == null) return false;
        Attack(hero, enemy);
        return true;
    }

    internal static bool TryBlueWhaleAttack(HeroController hero)
    {
        var enemy = FindEnemy(Combat.NativeBossCatalog.WhaleHead, includeInactive: false);
        if (enemy == null || enemy.isDead || enemy.IsInvincible || enemy.transform.position.y < 7f ||
            FindPrimaryHurtbox(enemy) == null) return false;

        // The needle probe repositions Hornet above the surface for this hit.
        hero.GetComponent<HeroWaterController>().ExitWaterRegionIfInside();
        if (!hero.CanAttack()) return false;
        Attack(hero, enemy);
        return true;
    }

    internal static void Attack(HeroController hero, string path)
    {
        var enemy = FindEnemy(path, includeInactive: false);
        if (enemy == null || enemy.isDead)
            throw new ArgumentException("Choose an active, living enemy from the combat inventory.");
        if (!hero.CanAttack()) throw new InvalidOperationException("The hero cannot attack yet.");
        Attack(hero, enemy);
    }

    internal static HealthManager? FindEnemy(string path, bool includeInactive) => Combat.CombatSceneObjects.Roots()
        .SelectMany(root => root.GetComponentsInChildren<HealthManager>(includeInactive))
        .SingleOrDefault(candidate => PathOf(candidate.transform) == path);

    internal static Collider2D? FindPrimaryHurtbox(HealthManager enemy)
    {
        var ownNonTrigger = enemy.GetComponents<Collider2D>()
            .FirstOrDefault(c => c.isActiveAndEnabled && !c.isTrigger && c.bounds.size.sqrMagnitude > 0.01f);
        if (ownNonTrigger != null) return ownNonTrigger;
        var ownAny = enemy.GetComponents<Collider2D>()
            .FirstOrDefault(c => c.isActiveAndEnabled && c.GetComponent<AlertRange>() == null && c.gameObject.layer == enemy.gameObject.layer && c.bounds.size.sqrMagnitude > 0.01f);
        if (ownAny != null) return ownAny;
        return enemy.GetComponentsInChildren<Collider2D>(false)
            .FirstOrDefault(c => c.isActiveAndEnabled && !c.isTrigger && c.gameObject.layer == enemy.gameObject.layer && c.GetComponent<AlertRange>() == null && c.bounds.size.sqrMagnitude > 0.01f);
    }

    private static bool IsTerrainBlocked(HealthManager enemy, Vector2 from, Vector2 to)
    {
        try
        {
            foreach (var hit in Physics2D.LinecastAll(from, to))
            {
                if (hit.collider == null || hit.collider.isTrigger) continue;
                if (hit.transform.IsChildOf(enemy.transform)) continue;
                if (HeroController.instance != null && hit.transform.IsChildOf(HeroController.instance.transform)) continue;
                if (hit.collider.gameObject.layer == 8) return true;
            }
        }
        catch { }
        return false;
    }

    internal static (Vector3 Anchor, float XOffset, float YOffset) ComputeApproach(HealthManager enemy, int misses)
    {
        // Use the enemy's own non-trigger hurtbox when available so flying or large enemies are struck reliably
        // without accidentally using wide AlertRange trigger colliders or standing out of needle reach.
        var collider = FindPrimaryHurtbox(enemy);
        Vector3 anchor = collider != null ? collider.bounds.center : enemy.transform.position;
        float halfW = collider != null ? Mathf.Clamp(collider.bounds.extents.x, 0.25f, 1.4f) : 0.45f;
        float halfH = collider != null ? Mathf.Clamp(collider.bounds.extents.y, 0.25f, 1.2f) : 0.45f;
        float sideDist = Mathf.Clamp(halfW + 0.35f, 1.0f, 1.55f);
        float closeDist = Mathf.Clamp(halfW + 0.1f, 0.75f, 1.15f);
        float yDelta = Mathf.Clamp(halfH * 0.5f, 0.3f, 0.7f);

        // Mild velocity lead for moving targets without overshooting stationary attacks.
        if (enemy.GetComponent<Rigidbody2D>() is { } body && body.bodyType == RigidbodyType2D.Dynamic)
            anchor += new Vector3(Mathf.Clamp(body.linearVelocity.x * 0.04f, -0.35f, 0.35f),
                                  Mathf.Clamp(body.linearVelocity.y * 0.03f, -0.25f, 0.25f), 0f);

        float preferredSign = -1f;
        Vector2 origin = new(anchor.x, anchor.y);
        if (IsTerrainBlocked(enemy, origin, new Vector2(anchor.x - sideDist, anchor.y)) &&
            !IsTerrainBlocked(enemy, origin, new Vector2(anchor.x + sideDist, anchor.y)))
            preferredSign = 1f;

        var (dx, dy) = (misses % 8) switch
        {
            0 => (preferredSign * sideDist, 0f),
            1 => (-preferredSign * sideDist, 0f),
            2 => (preferredSign * closeDist, 0f),
            3 => (-preferredSign * closeDist, 0f),
            4 => (preferredSign * closeDist, -yDelta),
            5 => (-preferredSign * closeDist, -yDelta),
            6 => (preferredSign * closeDist, yDelta),
            _ => (-preferredSign * closeDist, yDelta)
        };
        return (anchor, dx, dy);
    }

    internal const string GiantConchflyController = "Black Thread States Thread Only Variant[0]/Normal World[0]/Boss Scene[0]";

    internal static bool IsGiantConchfly(string scene, string path) => scene == "Coral_11" &&
        (path == GiantConchflyController + "/Driller A[0]" || path == GiantConchflyController + "/Driller B[0]");

    internal static bool GiantConchfliesAreFighting(HealthManager enemy) =>
        enemy.transform.parent?.GetComponents<PlayMakerFSM>().Any(fsm =>
            fsm.FsmName == "Control" && fsm.ActiveStateName == "Battle Start") == true;

    // Coral_27's boss can keep a hurtbox while it digs into the walls. Only
    // approach from the open part of this arena, within normal jump height.
    internal static bool InCoralDrillerArena(Vector2 point) =>
        point.x is >= 10f and <= 35.5f && point.y is >= 33.25f and <= 40.5f;

    internal static bool CanApproachCoralDriller(HeroController hero, HealthManager enemy, Vector3 anchor,
        float dx, float dy, bool giantPair)
    {
        Vector2 landing = new(anchor.x + dx, anchor.y + dy);
        // Coral_11 uses the chamber between its two inner gates, below the ceiling.
        bool inside = giantPair
            ? landing.x is >= 43.2f and <= 66.8f && landing.y is >= 15.6f and <= 32.8f
            : InCoralDrillerArena(landing);
        if (!inside || IsTerrainBlocked(enemy, anchor, landing) ||
            IsTerrainBlocked(enemy, hero.transform.position, landing)) return false;
        const int terrain = 1 << 8;
        // Check space for Hornet's body, and require arena floor below.
        // OverlapBox also catches a point inside terrain when linecasts start inside it.
        return Physics2D.OverlapBox(landing, new Vector2(0.95f, 2.3f), 0f, terrain) == null &&
            Physics2D.Raycast(landing, Vector2.down, 8.4f, terrain).collider != null;
    }

    internal static void Attack(HeroController hero, HealthManager enemy, float xOffset = -0.75f, float yOffset = 0f, Vector3? anchorOverride = null)
    {
        // Room QA leaves clients next to a contact-damage enemy while commands
        // are issued. Keep the isolated attacker alive without modifying its hit.
        if (TestRuntime.IsRoomTest) PlayerData.instance.isInvincible = true;
        Vector3 position = anchorOverride ?? enemy.transform.position;
        float x = position.x + xOffset;
        float y = position.y + yOffset;
        if (TestRuntime.IsRoomTest && SceneManager.GetActiveScene().name == "Bone_05" && enemy.name == "Bone Beast")
        {
            const float floorClearance = 1.568f;
            var floor = Physics2D.Raycast(new Vector2(x, 3.568f), Vector2.down, 1.7f, 1 << 8);
            y = Mathf.Max(y, floor.collider != null ? floor.point.y + floorClearance : 3.568f);
        }
        AttackAt(hero, position, xOffset, y - position.y);
    }

    private static void AttackAt(HeroController hero, Vector3 anchor, float xOffset, float yOffset)
    {
        hero.transform.position = new Vector3(anchor.x + xOffset, anchor.y + yOffset, hero.transform.position.z);
        Physics2D.SyncTransforms();
        if (xOffset < 0) hero.FaceRight(); else hero.FaceLeft();
        var attack = AccessTools.Method(typeof(HeroController), "Attack", new[] { typeof(GlobalEnums.AttackDirection) });
        attack.Invoke(hero, new object[] { GlobalEnums.AttackDirection.normal });
    }

    [HarmonyPriority(Priority.First)]
    private static void ReportMotherContact(HealthManager __instance, HitInstance __0)
    {
        if (active == null) return;
        if (TestRuntime.IsRoomTest && __0.Source != null && HeroController.UnsafeInstance is { } hero &&
            __0.Source.transform.IsChildOf(hero.transform))
            active.log($"contact=local enemy=\"{PathOf(__instance.transform)}\" attack={__0.AttackType} hp={__instance.hp}");
        if (__instance.name != "Mossbone Mother") return;
        active.log($"contact=mother source=\"{__0.Source?.name}\" attack={__0.AttackType} invincible={__instance.IsInvincible} hp={__instance.hp}");
    }

    private static void BeforeDamage(HealthManager __instance, out int __state) => __state = __instance.hp;

    private static void AfterDamage(HealthManager __instance, HitInstance __0, int __state)
    {
        if (active == null || __instance == null || __instance.hp >= __state) return;
        var source = __0.Source;
        string owner = "unknown";
        if (source != null)
        {
            var hero = HeroController.instance;
            if (hero != null && source.transform.IsChildOf(hero.transform)) owner = "local";
#if WITH_SSMP
            if (Room.RoomPlugin.Client?.Api is { } api)
            {
                foreach (var player in api.ClientManager.Players)
                    if (player.PlayerContainer != null && source.transform.IsChildOf(player.PlayerContainer.transform))
                    {
                        owner = $"remote:{player.Id}";
                        break;
                    }
            }
#endif
        }
        active.log($"enemy=\"{PathOf(__instance.transform)}\" source=\"{(source != null ? PathOf(source.transform) : "")}\" owner={owner} attack={__0.AttackType} hpBefore={__state} hpAfter={__instance.hp} dead={__instance.isDead}");
    }

    internal static string PathOf(Transform transform) => TransformPath.PathOf(transform);

    public void Dispose()
    {
        active = null;
        harmony.UnpatchSelf();
    }
}

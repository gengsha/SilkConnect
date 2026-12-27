#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect;

internal sealed partial class DebugCombatProbe
{
    // Record the actual native callbacks, including short, enemy-free hazard waves
    // that may begin and end between two RPC observations.
    private readonly Dictionary<BattleScene, List<int>> towerStarts = new();
    private bool observingTower;

    private static void ObserveTowerWave(BattleWave __instance)
    {
        if (active == null || __instance.gameObject.scene.name != "Memory_Coral_Tower") return;
        var battle = __instance.GetComponentInParent<BattleScene>();
        if (!battle || !active.towerStarts.TryGetValue(battle, out var starts)) return;
        var waves = (List<BattleWave>)AccessTools.Field(typeof(BattleScene), "waves").GetValue(battle);
        starts.Add(waves.IndexOf(__instance) + 1);
    }

    internal JObject CoralTower(HeroController hero, string command)
    {
        var scene = SceneManager.GetActiveScene();
        var parts = command.Split('-');
        if (!TestRuntime.IsRoomTest || scene.name != "Memory_Coral_Tower" || hero.sceneEntryGate?.name != "door_wakeInMemory" ||
            parts.Length != 2 || parts[0] is not ("stage" or "read") || !int.TryParse(parts[1], out int section) || section is < 1 or > 5)
            throw new InvalidOperationException("Expected an isolated Coral Tower memory and section 1-5.");
        var roots = scene.GetRootGameObjects();
        var boss = roots.Single(o => o.name == "Boss Scene");
        var chambers = roots.Single(o => o.name == "Battle Scenes").transform;
        var root = section == 5 ? boss : chambers.Find($"Battle Scene Chamber {section}").gameObject;
        var pd = PlayerData.instance;
        var result = new JObject
        {
            ["section"] = section, ["hero"] = Position(hero.transform), ["input"] = hero.CanInput(), ["attack"] = hero.CanAttack(),
            ["encountered"] = pd.encounteredCoralKing, ["defeated"] = pd.defeatedCoralKing, ["heart"] = pd.CollectedHeartCoral
        };
        if (parts[0] == "stage")
        {
            if (!hero.CanInput() || pd.defeatedCoralKing || pd.CollectedHeartCoral) throw new InvalidOperationException("Hero unavailable or memory already cleared.");
            var trigger = root.GetComponent<BoxCollider2D>();
            if (!trigger.isActiveAndEnabled || !trigger.isTrigger) throw new InvalidOperationException("Inactive tower trigger.");
            var box = trigger.bounds;
            // Use the side of each chamber that the previous exit leads to.
            float x = section is 2 or 3 or 5 ? box.max.x + 3f : box.min.x - 3f;
            float y = new[] { 0f, 255f, 281f, 332f, 358.64f, 549f }[section];
            var ground = Physics2D.Raycast(new Vector2(x, y + 2f), Vector2.down, 3f, 1 << 8);
            if (section == 4 && (!ground.collider || ground.collider.isTrigger || Mathf.Abs(ground.point.y - y) > .3f))
            {
                // The first platform may be lowered until entry. Jump from the tile lip instead.
                x = 37.5f;
                y = 358f;
                ground = Physics2D.Raycast(new Vector2(x, y + 2f), Vector2.down, 3f, 1 << 8);
            }
            if (!ground.collider || ground.collider.isTrigger || ground.normal.y < .95f || Mathf.Abs(ground.point.y - y) > .3f)
                throw new InvalidOperationException($"No safe approach at ({x}, {y}); trigger {box}, floor {ground.point}");
            var body = hero.GetComponent<Rigidbody2D>();
            hero.transform.position = new Vector3(x, ground.point.y + 1.65f, hero.transform.position.z);
            body.position = hero.transform.position;
            body.linearVelocity = Vector2.zero;
            Physics2D.SyncTransforms();
            result["landing"] = Position(hero.transform);
            result["goal"] = box.center.x;
            result["floor"] = PathOf(ground.transform);
        }
        if (section == 5)
        {
            result["controller"] = TowerState(root);
            var king = root.transform.Find("Coral King");
            if (king) result["king"] = TowerActor(king.GetComponent<HealthManager>());
            result["death"] = GameObject.Find("Memory Heart Death(Clone)") != null;
            return result;
        }
        var battle = root.GetComponent<BattleScene>();
        if (!observingTower)
        {
            harmony.Patch(AccessTools.Method(typeof(BattleWave), "WaveStarted"),
                postfix: new HarmonyMethod(typeof(DebugCombatProbe), nameof(ObserveTowerWave)));
            observingTower = true;
        }
        if (!towerStarts.TryGetValue(battle, out var sequence)) towerStarts.Add(battle, sequence = new List<int>());
        result["sequence"] = new JArray(sequence);
        result["started"] = (bool)AccessTools.Field(typeof(BattleScene), "started").GetValue(battle);
        result["completed"] = (bool)AccessTools.Field(typeof(BattleScene), "completed").GetValue(battle);
        var gates = root.transform.Find("Gates");
        result["gates"] = gates.GetComponentsInChildren<Collider2D>().Count(c => c.isActiveAndEnabled && !c.isTrigger);
        result["doors"] = new JArray(gates.GetComponentsInChildren<PlayMakerFSM>(true).Where(f => f.FsmName == "BG Control").Select(f => new JObject
        {
            ["name"] = f.name, ["state"] = f.ActiveStateName,
            ["solid"] = f.GetComponentsInChildren<Collider2D>().Any(c => c.isActiveAndEnabled && !c.isTrigger)
        }));
        result["outro"] = root.transform.Find(section == 4 ? "End Scene" : "Battle Outro")?.GetComponent<PlayMakerFSM>()?.ActiveStateName;
        var definition = Combat.EncounterCatalog.ForScene(scene.name).Single(d => d.Id == section + 131);
        var slots = Enumerable.Range(0, definition.EnemyCount).ToDictionary(i => definition.EnemyPath(i)!, i => definition.Enemy(i).Wave);
        result["actors"] = new JArray(root.GetComponentsInChildren<HealthManager>().Where(h => !h.isDead && h.hp > 0 && slots.ContainsKey(PathOf(h.transform)))
            .Select(h => { var actor = TowerActor(h); actor["wave"] = slots[PathOf(h.transform)]; return actor; }));
        return result;
    }

    private static string? TowerState(GameObject go) => go.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Control")?.ActiveStateName;
    private static JObject TowerActor(HealthManager h) => new()
    {
        ["path"] = PathOf(h.transform), ["hp"] = h.hp, ["state"] = TowerState(h.gameObject),
        ["hurt"] = h.gameObject.activeInHierarchy && !h.IsInvincible && FindPrimaryHurtbox(h) != null,
        ["x"] = h.transform.position.x, ["y"] = h.transform.position.y, ["z"] = h.transform.position.z
    };
}
#endif

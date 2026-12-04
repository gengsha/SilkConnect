using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect;

// In-game frame-accurate wait evaluator so external test runners avoid file-polling loops.
internal sealed class DebugWait
{
    internal readonly string RequestId;
    private readonly JObject spec;
    private readonly float startReal = Time.realtimeSinceStartup;
    private readonly float deadline;

    internal DebugWait(string requestId, JObject spec)
    {
        RequestId = requestId;
        this.spec = spec;
        int timeoutMs = Math.Clamp(spec.Value<int?>("timeoutMs") ?? 15000, 100, 120000);
        deadline = startReal + timeoutMs / 1000f;
    }

    internal bool TryFinish(GameManager? manager, HeroController? hero, int? slot, int visit, string scene,
        bool ready, bool menuReady, out bool matched, out JObject report)
    {
        var unmet = new List<string>();
        Evaluate(manager, hero, slot, visit, scene, ready, menuReady, unmet);
        int elapsedMs = Mathf.RoundToInt((Time.realtimeSinceStartup - startReal) * 1000f);

        if (unmet.Count == 0)
        {
            matched = true;
            report = new JObject
            {
                ["matched"] = true,
                ["elapsedMs"] = elapsedMs,
                ["snapshot"] = Snapshot(manager, hero, slot, visit, scene, ready, menuReady)
            };
            return true;
        }

        if (Time.realtimeSinceStartup >= deadline)
        {
            matched = false;
            report = new JObject
            {
                ["matched"] = false,
                ["timeout"] = true,
                ["elapsedMs"] = elapsedMs,
                ["unmet"] = new JArray(unmet),
                ["snapshot"] = Snapshot(manager, hero, slot, visit, scene, ready, menuReady)
            };
            return true;
        }

        matched = false;
        report = null!;
        return false;
    }

    private void Evaluate(GameManager? manager, HeroController? hero, int? slot, int visit, string scene,
        bool ready, bool menuReady, List<string> unmet)
    {
        if (spec["scene"]?.Value<string>() is { } wantScene && scene != wantScene)
            unmet.Add($"scene={scene} != {wantScene}");
        if (spec["sceneNot"]?.Value<string>() is { } avoidScene && scene == avoidScene)
            unmet.Add($"scene={scene} == forbidden {avoidScene}");
        if (spec["slot"]?.Value<int?>() is { } wantSlot && slot != wantSlot)
            unmet.Add($"slot={slot} != {wantSlot}");
        if (spec["visitGt"]?.Value<int?>() is { } minVisit && visit <= minVisit)
            unmet.Add($"visit={visit} <= {minVisit}");
        if (spec["ready"]?.Value<bool?>() is { } wantReady && ready != wantReady)
            unmet.Add($"ready={ready} != {wantReady}");
        if (spec["menuReady"]?.Value<bool?>() is { } wantMenu && menuReady != wantMenu)
            unmet.Add($"menuReady={menuReady} != {wantMenu}");

#if WITH_SSMP
        var client = Room.RoomPlugin.Client;
        bool connected = client?.Api?.NetClient.IsConnected == true;
        bool roomReady = client?.IsConnected == true;
        bool hosting = Room.RoomPlugin.Server?.Api?.NetServer.IsStarted == true;
        if (spec["connected"]?.Value<bool?>() is { } wantConn && connected != wantConn)
            unmet.Add($"connected={connected} != {wantConn}");
        if (spec["roomReady"]?.Value<bool?>() is { } wantRoom && roomReady != wantRoom)
            unmet.Add($"roomReady={roomReady} != {wantRoom}");
        if (spec["hosting"]?.Value<bool?>() is { } wantHost && hosting != wantHost)
            unmet.Add($"hosting={hosting} != {wantHost}");
#endif

        if (spec["heroXMin"] != null || spec["heroXMax"] != null || spec["heroYMin"] != null ||
            spec["heroYMax"] != null || spec["heroCanInput"] != null || spec["heroOnGround"] != null)
        {
            if (hero == null)
            {
                unmet.Add("hero=null");
            }
            else
            {
                var pos = hero.transform.position;
                if (spec["heroXMin"]?.Value<float?>() is { } xMin && pos.x < xMin) unmet.Add($"hero.x={pos.x:F2} < {xMin}");
                if (spec["heroXMax"]?.Value<float?>() is { } xMax && pos.x > xMax) unmet.Add($"hero.x={pos.x:F2} > {xMax}");
                if (spec["heroYMin"]?.Value<float?>() is { } yMin && pos.y < yMin) unmet.Add($"hero.y={pos.y:F2} < {yMin}");
                if (spec["heroYMax"]?.Value<float?>() is { } yMax && pos.y > yMax) unmet.Add($"hero.y={pos.y:F2} > {yMax}");
                if (spec["heroCanInput"]?.Value<bool?>() is { } wantInput && hero.CanInput() != wantInput)
                    unmet.Add($"hero.canInput={hero.CanInput()} != {wantInput}");
                if (spec["heroOnGround"]?.Value<bool?>() is { } wantGround && hero.cState.onGround != wantGround)
                    unmet.Add($"hero.onGround={hero.cState.onGround} != {wantGround}");
            }
        }

        if (spec["playerDataBool"] is JObject pdBools && PlayerData.instance is { } pd)
        {
            foreach (var prop in pdBools.Properties())
            {
                bool expected = prop.Value.Value<bool>();
                bool actual = pd.GetBool(prop.Name);
                if (actual != expected) unmet.Add($"pd.{prop.Name}={actual} != {expected}");
            }
        }

        if (spec["sceneBool"] is JArray sbSpecs && SceneData.instance is { } sd)
        {
            foreach (var item in sbSpecs.OfType<JObject>())
            {
                string s = item.Value<string>("scene") ?? scene;
                string id = item.Value<string>("id") ?? "";
                bool expected = item.Value<bool>("value");
                bool actual = sd.PersistentBools.GetValueOrDefault(s, id);
                if (actual != expected) unmet.Add($"sceneBool[{s}:{id}]={actual} != {expected}");
            }
        }

        if (spec["encounterId"] != null || spec["encounterStarted"] != null || spec["encounterCompleted"] != null ||
            spec["encounterWave"] != null || spec["encounterEnemies"] != null || spec["encounterGateCollidersActive"] != null)
        {
            var activeScene = SceneManager.GetActiveScene();
            int? encId = spec["encounterId"]?.Value<int?>();
            var definitions = Combat.EncounterCatalog.ForScene(activeScene.name);
            var battles = activeScene.GetRootGameObjects()
                .SelectMany(r => r.GetComponentsInChildren<BattleScene>(true)).ToArray();
            BattleScene? battle = null;
            if (encId.HasValue)
            {
                var def = definitions.FirstOrDefault(d => d.Id == encId.Value);
                if (def != null)
                    battle = battles.FirstOrDefault(b => TransformPath.PathOf(b.transform) == def.ControllerPath);
            }
            else
            {
                battle = battles.FirstOrDefault();
            }

            if (battle == null)
            {
                unmet.Add("encounter=null");
            }
            else
            {
                bool started = (bool)AccessTools.Field(typeof(BattleScene), "started").GetValue(battle);
                bool completed = (bool)AccessTools.Field(typeof(BattleScene), "completed").GetValue(battle);
                int wave = (int)AccessTools.Field(typeof(BattleScene), "currentWave").GetValue(battle);
                int enemies = (int)AccessTools.Field(typeof(BattleScene), "currentEnemies").GetValue(battle);
                if (spec["encounterStarted"]?.Value<bool?>() is { } wantStarted && started != wantStarted)
                    unmet.Add($"encounter.started={started} != {wantStarted}");
                if (spec["encounterCompleted"]?.Value<bool?>() is { } wantDone && completed != wantDone)
                    unmet.Add($"encounter.completed={completed} != {wantDone}");
                if (spec["encounterWave"]?.Value<int?>() is { } wantWave && wave != wantWave)
                    unmet.Add($"encounter.wave={wave} != {wantWave}");
                if (spec["encounterEnemies"]?.Value<int?>() is { } wantEnemies && enemies != wantEnemies)
                    unmet.Add($"encounter.enemies={enemies} != {wantEnemies}");
                if (spec["encounterGateCollidersActive"]?.Value<int?>() is { } wantGates)
                {
                    var gates = AccessTools.Field(typeof(BattleScene), "gates").GetValue(battle) as GameObject;
                    int activeGates = gates != null ? gates.GetComponentsInChildren<Collider2D>(true).Count(c => c.isActiveAndEnabled) : 0;
                    if (activeGates != wantGates) unmet.Add($"encounter.gateCollidersActive={activeGates} != {wantGates}");
                }
            }
        }

        if (spec["fsm"] is JObject fsmSpec)
        {
            try
            {
                var go = DebugSceneQuery.ResolveTargetObject(fsmSpec);
                string fsmName = fsmSpec.Value<string>("fsmName") ?? "";
                string wantState = fsmSpec.Value<string>("state") ?? "";
                var fsm = go.GetComponents<PlayMakerFSM>().SingleOrDefault(f => f.FsmName == fsmName);
                if (fsm == null) unmet.Add($"fsm[{fsmName}]=null");
                else if (fsm.ActiveStateName != wantState) unmet.Add($"fsm[{fsmName}].state={fsm.ActiveStateName} != {wantState}");
            }
            catch (Exception ex)
            {
                unmet.Add($"fsm: {ex.Message}");
            }
        }
    }

    private static JObject Snapshot(GameManager? manager, HeroController? hero, int? slot, int visit, string scene,
        bool ready, bool menuReady)
    {
        var snap = new JObject
        {
            ["scene"] = scene,
            ["visit"] = visit,
            ["slot"] = slot,
            ["ready"] = ready,
            ["menuReady"] = menuReady && manager != null && !manager.IsInSceneTransition
        };
#if WITH_SSMP
        var client = Room.RoomPlugin.Client;
        snap["connected"] = client?.Api?.NetClient.IsConnected == true;
        snap["roomReady"] = client?.IsConnected == true;
        snap["hosting"] = Room.RoomPlugin.Server?.Api?.NetServer.IsStarted == true;
#endif
        if (hero != null)
        {
            var pos = hero.transform.position;
            snap["hero"] = new JObject
            {
                ["x"] = Math.Round(pos.x, 3),
                ["y"] = Math.Round(pos.y, 3),
                ["onGround"] = hero.cState.onGround,
                ["canInput"] = hero.CanInput()
            };
        }
        return snap;
    }
}

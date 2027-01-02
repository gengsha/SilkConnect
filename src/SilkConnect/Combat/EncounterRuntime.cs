#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilkConnect.Room;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Combat;

internal sealed class EncounterRuntime
{
    private readonly RoomClient room;
    private readonly NativeHitSettlement settlement;
    private readonly Action<string> log;
    private BattleEncounter[] controllers = Array.Empty<BattleEncounter>();
    private NativeBossEncounter[] bosses = Array.Empty<NativeBossEncounter>();
    private readonly Dictionary<HealthManager, BattleEncounter> enemyOwners = new();
    private ConditionalWeakTable<Fsm, BattleEncounter> machineOwners = new();
    private int visit;
    private float nextBossScan, nextBattleScan;
    private string scene = "";

    internal EncounterRuntime(Harmony harmony, RoomClient room, Action<string> log, NativeHitSettlement settlement)
    {
        this.settlement = settlement;
        this.room = room;
        this.log = log;
        BattleEncounter.Install(harmony, this);
        NativeBossEncounter.Install(harmony, this);
    }

    internal void Sample(int currentVisit, string currentScene)
    {
        if (!room.IsConnected) { if (visit != 0) Reset(); return; }
        if (visit != currentVisit || scene != currentScene)
        {
            Reset();
            visit = currentVisit;
            scene = currentScene;
            nextBossScan = nextBattleScan = 0;
            var definitions = EncounterCatalog.ForVisit(scene, PlayerData.instance?.blackThreadWorld == true);
            controllers = definitions.Where(definition => definition.NativeBoss == null).Select(definition => new BattleEncounter(definition, room, log, settlement, this)).ToArray();
            bosses = definitions.Where(definition => definition.NativeBoss != null).Select(definition => new NativeBossEncounter(definition.NativeBoss!, room, log)).ToArray();
        }
        if (bosses.Length != 0)
        {
            var machines = Array.Empty<PlayMakerFSM>();
            if (Time.unscaledTime >= nextBossScan && bosses.Any(boss => boss.NeedsController))
            {
                nextBossScan = Time.unscaledTime + .25f;
                machines = ControllerRoots(bosses.Select(boss => boss.Profile.Encounter.SimulationScene))
                    .SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(true)).ToArray();
            }
            foreach (var boss in bosses) boss.Sample(visit, machines);
        }
        if (Time.unscaledTime < nextBattleScan || controllers.All(controller => controller.BindingChecked)) return;
        nextBattleScan = Time.unscaledTime + (controllers.Any(controller => !controller.BindingChecked &&
            controller.Definition.SimulationScene != controller.Definition.Scene) ? .25f : 1f);
        var native = ControllerRoots(controllers.Select(controller => controller.Definition.SimulationScene))
            .SelectMany(root => root.GetComponentsInChildren<BattleScene>(true)).ToArray();
        foreach (var controller in controllers) controller.Sample(visit, native);
    }

    private static IEnumerable<GameObject> ControllerRoots(IEnumerable<string> sceneNames)
    {
        foreach (string name in sceneNames.Distinct(StringComparer.Ordinal))
        {
            var nativeScene = SceneManager.GetSceneByName(name);
            if (!nativeScene.IsValid() || !nativeScene.isLoaded) continue;
            foreach (var root in nativeScene.GetRootGameObjects()) yield return root;
        }
    }

    internal BattleEncounter? ForController(BattleScene controller)
    {
        if (!room.IsConnected || controllers.Length == 0) return null;
        string path = TransformPath.PathOf(controller.transform);
        return controllers.FirstOrDefault(candidate => candidate.Definition.ControllerPath == path && candidate.MatchesNativeController(controller));
    }

    internal void ObserveControllerWake(Fsm machine, string wakeEvent)
    {
        foreach (var controller in controllers)
            if (controller.Definition.EntryAlert?.WakeEvent == wakeEvent)
                controller.ObserveControllerWake(machine, wakeEvent);
    }

    internal BattleEncounter? BoundController(BattleScene controller) => controllers.FirstOrDefault(candidate => candidate.IsBoundTo(controller));
    internal BattleEncounter? ForGate(Fsm fsm) => controllers.FirstOrDefault(candidate => candidate.OwnsGate(fsm));
    internal void RegisterEnemy(HealthManager health, BattleEncounter owner)
    {
        if (!enemyOwners.TryGetValue(health, out var prior) || IndexOf(owner) < IndexOf(prior))
        {
            enemyOwners[health] = owner;
            WorldCombat.InvalidateDispatchCache();
        }
    }

    internal void RegisterMachine(Fsm fsm, BattleEncounter owner)
    {
        if (machineOwners.TryGetValue(fsm, out var prior))
        {
            if (IndexOf(prior) <= IndexOf(owner)) return;
            machineOwners.Remove(fsm);
        }
        machineOwners.Add(fsm, owner);
        WorldCombat.InvalidateDispatchCache();
    }

    internal void ForgetWorldBranch(IEnumerable<HealthManager> enemies, IEnumerable<Fsm> machines)
    {
        foreach (var enemy in enemies) enemyOwners.Remove(enemy);
        foreach (var machine in machines) machineOwners.Remove(machine);
        WorldCombat.InvalidateDispatchCache();
    }

    private int IndexOf(BattleEncounter owner) => Array.IndexOf(controllers, owner);

    internal BattleEncounter? ForEnemyMachine(Fsm fsm)
    {
        var trace = PerformanceTrace.BeginCombat();
        try
        {
            if (machineOwners.TryGetValue(fsm, out var bound)) return bound;
            if (enemyOwners.Count == 0 || fsm.Owner == null) return null;
            // A newly generated child may dispatch before the next scene sample.
            // Keep misses transient so a later bind or parent change can claim it.
            if (NativeChildOwnership.HealthOf(fsm.Owner.transform) is not { } health ||
                !enemyOwners.TryGetValue(health, out var owner) || !owner.RegisterDynamicMachine(fsm, health)) return null;
            RegisterMachine(fsm, owner);
            return owner;
        }
        finally { trace.End(); }
    }
    internal BattleEncounter? StartingWave(BattleWave wave) => controllers.FirstOrDefault(candidate => candidate.IsStarting(wave));
    internal bool AllowsEnemyUpdate(Fsm fsm) => ForEnemyMachine(fsm)?.AllowsEnemyUpdate(fsm) ?? true;
    internal int Visit => visit;
    internal bool OwnsAuthority(HealthManager health)
    {
        for (int i = 0; i < controllers.Length; i++) if (controllers[i].OwnsAuthority(health)) return true;
        return false;
    }
    internal bool Contains(HealthManager health)
    {
        if (enemyOwners.ContainsKey(health)) return true;
        for (int i = 0; i < controllers.Length; i++) if (controllers[i].OwnsEnemy(health)) return true;
        return false;
    }
    internal BattleEncounter? ForEnemy(HealthManager health)
    {
        if (enemyOwners.TryGetValue(health, out var cached)) return cached;
        for (int i = 0; i < controllers.Length; i++) if (controllers[i].OwnsEnemy(health)) return controllers[i];
        return null;
    }
    internal BattleEncounter? ById(ushort id)
    {
        for (int i = 0; i < controllers.Length; i++) if (controllers[i].Definition.Id == id) return controllers[i];
        return null;
    }
    internal (ulong Epoch, ulong Attempt, EncounterPhase Phase, bool Entered, bool Simulating)? StateFor(ushort id)
    {
        if (ById(id) is { } battle) return (battle.CurrentEpoch, battle.Attempt, battle.Phase, battle.HasEntered, battle.CanSimulate);
        for (int i = 0; i < bosses.Length; i++)
        {
            var native = bosses[i];
            if (native.Id != id) continue;
            if (native.KeepsCompletedSceneLocal) return null;
            return (native.Epoch, native.Attempt, native.Phase, native.HasEntered, native.CanSimulate);
        }
        return null;
    }
    internal bool CompletesThroughActorDeath(ushort id, string path)
    {
        for (int i = 0; i < bosses.Length; i++)
            if (bosses[i].Id == id && bosses[i].Profile.CompletesThroughActorDeath && bosses[i].Profile.DeathActorPath == path) return true;
        return false;
    }
    internal bool IsBossScope(ushort id)
    {
        for (int i = 0; i < bosses.Length; i++) if (bosses[i].Id == id) return true;
        return false;
    }
    internal NativeBossEncounter? ForBossGate(Fsm machine)
    {
        for (int i = 0; i < bosses.Length; i++) if (bosses[i].OwnsGate(machine)) return bosses[i];
        return null;
    }
    internal NativeBossEncounter? ForBossMachine(Fsm machine)
    {
        for (int i = 0; i < bosses.Length; i++) if (bosses[i].Owns(machine)) return bosses[i];
        return null;
    }
    internal ushort BossScope => bosses.Length == 1 ? bosses[0].Id : (ushort)0;
    internal bool HasActiveEncounter()
    {
        for (int i = 0; i < controllers.Length; i++)
            if (controllers[i].Phase is EncounterPhase.Fighting or EncounterPhase.Settling) return true;
        for (int i = 0; i < bosses.Length; i++)
            if (bosses[i].Phase is EncounterPhase.Fighting or EncounterPhase.Settling) return true;
        return false;
    }
    internal ushort AuthoredBossScope(Transform target)
    {
        if (bosses.Length == 0) return 0;
        string sceneName = target.gameObject.scene.name;
        foreach (var boss in bosses)
            if (!boss.KeepsCompletedSceneLocal && boss.Profile.SimulationScene == sceneName &&
                boss.Profile.ContainsSimulationObject(sceneName, TransformPath.PathOf(target))) return boss.Id;
        return 0;
    }
    internal bool IsBossAdmissionController(ushort id, Transform target)
    {
        for (int i = 0; i < bosses.Length; i++)
            if (bosses[i].Id == id)
                return bosses[i].Profile.MatchesControllerObject(target.gameObject.scene.name, TransformPath.PathOf(target));
        return false;
    }
    internal bool AwaitingBossEntry(ushort id)
    {
        for (int i = 0; i < bosses.Length; i++) if (bosses[i].Id == id) return bosses[i].AwaitingNativeEntry;
        return false;
    }
    internal NativeBossEncounter? LastJudge => bosses.FirstOrDefault(boss => boss.Id == NativeBossCatalog.LastJudgeId);
    internal bool KeepsJudgeIntroLocal() => LastJudge?.KeepsJudgeIntroLocal == true;

    internal bool ProtectsBossIntro(ushort id)
    {
        for (int i = 0; i < bosses.Length; i++) if (bosses[i].Id == id) return bosses[i].ProtectingSharedIntro;
        return false;
    }
    internal bool KeepsCompletedBossAftermathLocal(ushort id)
    {
        for (int i = 0; i < bosses.Length; i++)
            if (bosses[i].Id == id) return bosses[i].Phase >= EncounterPhase.Settling && bosses[i].AlreadyCompletedAftermath;
        return false;
    }
    internal bool UsesLocalAftermathAudio(PlayMakerFSM machine)
    {
        for (int i = 0; i < bosses.Length; i++) if (bosses[i].OwnsAftermathAudio(machine)) return true;
        return false;
    }
    internal bool BossWithQuietAftermath(Fsm machine)
    {
        for (int i = 0; i < bosses.Length; i++) if (bosses[i].QuietAftermath(machine)) return true;
        return false;
    }
    internal bool IsLocalBossNode(Transform target)
    {
        for (int i = 0; i < bosses.Length; i++) if (bosses[i].IsLocalNode(target)) return true;
        return false;
    }
    internal IEnumerable<(ushort Id, GameObject Object, bool AdmissionDriver)> SimulationRoots(IEnumerable<GameObject> roots)
    {
        var available = roots.ToArray();
        var seen = new HashSet<int>();
        foreach (var boss in bosses.Where(boss => !boss.KeepsCompletedSceneLocal))
            foreach (var root in available.Where(root => root.scene.name == boss.Profile.SimulationScene))
            {
                var target = TransformPath.Find(root.transform, boss.Profile.SimulationRoot);
                if (target != null && seen.Add(target.GetInstanceID())) yield return (boss.Id, target.gameObject, true);
                foreach (var path in boss.Profile.AttackEmitterPaths)
                {
                    var emitter = TransformPath.Find(root.transform, path);
                    if (emitter != null && seen.Add(emitter.GetInstanceID())) yield return (boss.Id, emitter.gameObject, false);
                }
            }
    }
    internal IReadOnlyList<string> AttackEmitterPaths(ushort id)
    {
        foreach (var boss in bosses)
            if (boss.Id == id && !boss.KeepsCompletedSceneLocal) return boss.Profile.AttackEmitterPaths;
        return Array.Empty<string>();
    }
    internal Newtonsoft.Json.Linq.JArray BossInventory() => new(bosses.Select(boss => boss.Inventory()));
    internal bool BeforeHit(HealthManager health, HitInstance hit, out CombatPacket? request)
    {
        request = null;
        var controller = controllers.FirstOrDefault(candidate => candidate.OwnsEnemy(health));
        return controller == null || controller.BeforeHit(health, hit, out request);
    }
    internal bool BeforeDamage(HealthManager health) => controllers.FirstOrDefault(candidate => candidate.OwnsEnemy(health))?.BeforeDamage(health) ?? true;
    internal void AfterDamage(HealthManager health, HitInstance hit, int priorHp, int applied) => controllers.FirstOrDefault(candidate => candidate.OwnsEnemy(health))?.AfterDamage(health, hit, priorHp, applied);

    internal void ForgetAttack(GameObject item)
    {
        foreach (var controller in controllers) controller.ForgetAttack(item);
    }

    internal void Receive(CombatPacket packet)
    {
        controllers.FirstOrDefault(controller => controller.Definition.Id == packet.EncounterId)?.Receive(packet);
        bosses.FirstOrDefault(controller => controller.Id == packet.EncounterId)?.Receive(packet);
    }
    internal bool ProbeWasDefeated(string path) => controllers.Any(controller => controller.MatchesRetiredActor(path));
    internal bool ProbeSong04Bell() => controllers.Any(controller => controller.ProbeThrowBell());
    internal bool ProbeSong04StaleTraffic() => controllers.Any(controller => controller.ProbeStaleTraffic());

    internal void Tick()
    {
        if (controllers.Length == 2 && controllers[0].Definition.OtherWorldId != 0)
        {
            var local = controllers[0].BindingChecked ? controllers[0] : controllers[1];
            var shared = local == controllers[0] ? controllers[1] : controllers[0];
            if (shared.TryJoinWorldFight(local))
            {
                local.Reset();
                controllers = new[] { shared };
            }
        }
        foreach (var controller in controllers) controller.Tick();
        foreach (var boss in bosses) boss.Tick();
    }

    internal void Reset()
    {
        foreach (var controller in controllers) controller.Reset();
        enemyOwners.Clear();
        machineOwners = new();
        controllers = Array.Empty<BattleEncounter>();
        bosses = Array.Empty<NativeBossEncounter>();
        visit = 0;
        scene = "";
    }
}
#endif

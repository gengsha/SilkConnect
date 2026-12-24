#if WITH_SSMP
// Runtime authority-only damage scaling & participant counter for SilkConnect Dynamic Health.
// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// - src/HKMP/Game/Client/Entity/BossDamageScaling.cs (authority-only HP debit scaling + extra damage)
// - src/HollowConnect/CoopRuntime.cs (CurrentBossHealthMultiplier 2s freshness & RescueLife filtering)
//
// Hook points in Silksong 1.0.30000:
// 1. HealthManager.TakeDamage(HitInstance) via NativeDamageCapture.WriteHp (runs AFTER SilkGain and
//    native attack modifiers, so 0-integer scaled hits still grant attacker silk & native hit effects,
//    and Damage Ranking automatically credits the scaled authority HP debit).
// 2. HealthManager.ApplyExtraDamage(int) & ApplyExtraDamage(HitInstance) via Harmony prefixes.
// Replicas never run TakeDamage and skip extra-damage scaling, preventing double subtraction.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using SilkConnect.Combat;
using SilkConnect.Rescue;
using SilkConnect.Room;
using UnityEngine;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace SilkConnect.Scaling;

internal static class DynamicHealthRuntime
{
    private static readonly FieldInfo? InitHpField = AccessTools.Field(typeof(HealthManager), "initHp");
    private static readonly FieldInfo? SendDamageToField = AccessTools.Field(typeof(HealthManager), "sendDamageTo");

    private static ConditionalWeakTable<HealthManager, DamageScalingBudget> budgets = new();
    private static readonly List<ParticipantSample> SampleScratch = new(8);
    private static readonly Dictionary<ushort, ParticipantSample> MergedPeers = new();
    private static Harmony? harmony;

    internal static int LastRawDamage { get; private set; }
    internal static int LastScaledDamage { get; private set; }
    internal static double LastMultiplier { get; private set; } = 1.0;
    internal static double LastRemainder { get; private set; }
    internal static EnemyScalingKind LastEnemyKind { get; private set; }
    internal static string LastTargetName { get; private set; } = "";
    internal static int TotalScaledHits { get; private set; }

    internal static void Install()
    {
        if (harmony != null) return;
        harmony = new Harmony("org.silkconnect.scaling");
        harmony.Patch(AccessTools.Method(typeof(HealthManager), "OnDisable", Type.EmptyTypes),
            postfix: new HarmonyMethod(typeof(DynamicHealthRuntime), nameof(ForgetBudget)));
        var extraInt = AccessTools.Method(typeof(HealthManager), nameof(HealthManager.ApplyExtraDamage), new[] { typeof(int) });
        if (extraInt != null)
        {
            harmony.Patch(extraInt, prefix: new HarmonyMethod(typeof(DynamicHealthRuntime), nameof(BeforeApplyExtraDamageInt)));
        }
        var extraHit = AccessTools.Method(typeof(HealthManager), nameof(HealthManager.ApplyExtraDamage), new[] { typeof(HitInstance) });
        if (extraHit != null)
        {
            harmony.Patch(extraHit, prefix: new HarmonyMethod(typeof(DynamicHealthRuntime), nameof(BeforeApplyExtraDamageHit)));
        }
        var setHp = AccessTools.Method(typeof(HutongGames.PlayMaker.Actions.SetHP), "OnEnter", Type.EmptyTypes);
        if (setHp != null)
        {
            harmony.Patch(setHp, postfix: new HarmonyMethod(typeof(DynamicHealthRuntime), nameof(AfterSetHpAction)));
        }
    }

    private static void AfterSetHpAction(HutongGames.PlayMaker.Actions.SetHP __instance)
    {
        if (__instance == null || __instance.hp == null || __instance.hp.IsNone) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.target);
        var health = target != null ? target.GetComponent<HealthManager>() : null;
        if (health == null || CombatRuntime.IsManagedReplica(health)) return;
        budgets.Remove(health);
        WorldCombat.NotifyAuthorityHealthReset(health);
    }

    internal static void Uninstall()
    {
        harmony?.UnpatchSelf();
        harmony = null;
        ClearBudgets();
    }

    internal static void ClearBudgets()
    {
        budgets = new ConditionalWeakTable<HealthManager, DamageScalingBudget>();
    }

    internal static void ForgetBudget(HealthManager __instance) => budgets.Remove(__instance);

    internal static void ResetTelemetry()
    {
        LastRawDamage = 0;
        LastScaledDamage = 0;
        LastMultiplier = 1.0;
        LastRemainder = 0.0;
        LastEnemyKind = EnemyScalingKind.Ordinary;
        LastTargetName = "";
        TotalScaledHits = 0;
    }

    internal static double CurrentMultiplier(EnemyScalingKind kind, out int activePlayers)
    {
        activePlayers = 0;
        var client = HealthScalingPlugin.Client;
        if (client == null || !client.HasRoomSettings) return 1.0;

        var settings = client.ActiveSettings;
        if (!settings.AppliesTo(kind)) return 1.0;

        string localScene = ResolveLocalBaseScene();
        if (string.IsNullOrEmpty(localScene)) return 1.0;

        var rescue = RescuePlugin.Client;
        bool localResetting = rescue?.Resetting == true;
        bool localReturning = rescue?.Returning == true;
        bool localObserving = Spectate.SpectateRuntime.IsObservingOrTransitioning;

        CollectPeerSamples(localScene, rescue, client);
        return HealthScalingRules.ComputeMultiplier(
            settings,
            kind,
            connected: true,
            localScene,
            localResetting,
            localReturning,
            localObserving,
            SampleScratch,
            out activePlayers);
    }

    internal static int ScaleAuthorityDamage(HealthManager health, int rawDamage)
    {
        if (health == null || rawDamage <= 0 || rawDamage >= 9999) return rawDamage;
        if (health.isDead || health.hp <= 0) return rawDamage;

        var client = HealthScalingPlugin.Client;
        if (client == null || !client.HasRoomSettings) return rawDamage;
        var settings = client.ActiveSettings;
        if (!settings.DynamicBossHealth && !settings.DynamicOrdinaryEnemyHealth) return rawDamage;

        // Never double-scale on a combat replica.
        if (CombatRuntime.IsManagedReplica(health)) return rawDamage;

        var target = ResolveDamageTarget(health);
        if (target == null || target.isDead || target.hp <= 0) return rawDamage;
        if (!ReferenceEquals(target, health) && CombatRuntime.IsManagedReplica(target)) return rawDamage;

        int initHp = ReadInitHp(target);
        var kind = ClassifyHealthManager(target, initHp);

        // Preserve 1-HP destructible props/switches even if Ordinary Enemy Dynamic Health is enabled.
        if (kind == EnemyScalingKind.Ordinary && initHp <= 1)
            return rawDamage;

        double multiplier = CurrentMultiplier(kind, out _);
        if (multiplier <= 1.0)
        {
            budgets.Remove(target);
            return rawDamage;
        }

        var budget = budgets.GetOrCreateValue(target);

        int scaled = budget.Scale(rawDamage, multiplier);
        LastRawDamage = rawDamage;
        LastScaledDamage = scaled;
        LastMultiplier = multiplier;
        LastRemainder = budget.Remainder;
        LastEnemyKind = kind;
        LastTargetName = target.gameObject.name;
        TotalScaledHits++;
        return scaled;
    }

    private static void BeforeApplyExtraDamageInt(HealthManager __instance, ref int damageAmount)
    {
        if (__instance == null || damageAmount <= 0 || damageAmount >= 9999) return;
        if (CombatRuntime.IsManagedReplica(__instance)) return;
        damageAmount = ScaleAuthorityDamage(__instance, damageAmount);
    }

    private static void BeforeApplyExtraDamageHit(HealthManager __instance, ref HitInstance hitInstance)
    {
        if (__instance == null || hitInstance.DamageDealt <= 0 || hitInstance.DamageDealt >= 9999) return;
        if (hitInstance.AttackType == AttackTypes.Generic) return;
        if (CombatRuntime.IsManagedReplica(__instance)) return;
        hitInstance.DamageDealt = ScaleAuthorityDamage(__instance, hitInstance.DamageDealt);
    }

    private static HealthManager ResolveDamageTarget(HealthManager health)
    {
        try
        {
            if (SendDamageToField?.GetValue(health) is HealthManager forwarded && forwarded != null)
                return forwarded;
        }
        catch { }
        return health;
    }

    private static int ReadInitHp(HealthManager health)
    {
        try
        {
            if (InitHpField?.GetValue(health) is int init && init > 0) return init;
        }
        catch { }
        return Math.Max(health.hp, 0);
    }

    private static EnemyScalingKind ClassifyHealthManager(HealthManager target, int initHp)
    {
        bool dedicatedBoss = CombatRuntime.IsDedicatedBoss(target);
        bool nativeBossScope = CombatRuntime.IsInNativeBossScope(target);
        string scene = target.gameObject.scene.name ?? "";
        string name = target.gameObject.name ?? "";
        string path = BuildHierarchyPath(target.transform);
        return HealthScalingRules.ClassifyEnemy(scene, name, path, initHp, dedicatedBoss, nativeBossScope);
    }

    private static string BuildHierarchyPath(Transform? t)
    {
        if (t == null) return "";
        var parts = new List<string>(6);
        int depth = 0;
        while (t != null && depth < 12)
        {
            parts.Add(t.name);
            t = t.parent;
            depth++;
        }
        parts.Reverse();
        var sb = new StringBuilder(64);
        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0) sb.Append('/');
            sb.Append(parts[i]);
        }
        return sb.ToString();
    }

    private static string ResolveLocalBaseScene()
    {
        try
        {
            string raw = UnitySceneManager.GetActiveScene().name;
            if (string.IsNullOrEmpty(raw)) return "";
            return GameManager.GetBaseSceneName(raw) ?? raw;
        }
        catch
        {
            return "";
        }
    }

    private static void CollectPeerSamples(string localScene, RescueClient? rescue, HealthScalingClient scalingClient)
    {
        SampleScratch.Clear();
        MergedPeers.Clear();

        // 1. Primary source: RoomPlugin.Client presence samples (updated every 0.25s, with 2s freshness window).
        var room = RoomPlugin.Client;
        if (room != null)
        {
            foreach (var p in room.SnapshotPresenceSamples())
            {
                if (!p.Connected) continue;
                string peerBase = NormalizeScene(p.Scene);
                var life = p.Dead ? ParticipantLife.Down : ParticipantLife.Alive;
                MergedPeers[p.Id] = new ParticipantSample(peerBase, p.SeenAgeSeconds, life);
            }
        }

        // 2. Refine / augment with RescueClient life states (accurately marks Returning, Resetting, Down, Spectating).
        if (rescue != null && rescue.Connected)
        {
            double now = RescueClient.Now;
            foreach (var kv in rescue.Peers)
            {
                var rp = kv.Value;
                if (rp == null) continue;
                string peerBase = NormalizeScene(rp.Scene);
                double age = Math.Max(0.0, now - rp.Seen);
                var life = MapRescueLife(rp.Life);
                if (MergedPeers.TryGetValue(kv.Key, out var existing))
                {
                    // Keep freshest seen age across room presence and rescue telemetry, but always trust RescueLife.
                    double bestAge = Math.Min(existing.SeenAgeSeconds, age);
                    string bestScene = !string.IsNullOrEmpty(peerBase) ? peerBase : existing.Scene;
                    MergedPeers[kv.Key] = new ParticipantSample(bestScene, bestAge, life);
                }
                else
                {
                    MergedPeers[kv.Key] = new ParticipantSample(peerBase, age, life);
                }
            }
        }

        // 3. Fallback if neither Room presence nor Rescue has populated yet, using SSMP IsInLocalScene.
        if (MergedPeers.Count == 0 && scalingClient.Api != null)
        {
            foreach (var p in scalingClient.Api.ClientManager.Players)
            {
                if (p == null || !p.IsInLocalScene) continue;
                MergedPeers[p.Id] = new ParticipantSample(localScene, 0.0, ParticipantLife.Alive);
            }
        }

        // 4. Voluntary observers (via /watch) never count toward Dynamic Health scaling.
        foreach (var kv in MergedPeers)
        {
            var s = kv.Value;
            if (Spectate.SpectateRuntime.IsPeerObserving(kv.Key))
                s = new ParticipantSample(s.Scene, s.SeenAgeSeconds, ParticipantLife.Observing);
            SampleScratch.Add(s);
        }
    }

    private static string NormalizeScene(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        try { return GameManager.GetBaseSceneName(raw!) ?? raw!; }
        catch { return raw!; }
    }

    private static ParticipantLife MapRescueLife(RescueLife life) => life switch
    {
        RescueLife.Alive => ParticipantLife.Alive,
        RescueLife.Down => ParticipantLife.Down,
        RescueLife.Resetting => ParticipantLife.Resetting,
        RescueLife.Returning => ParticipantLife.Returning,
        RescueLife.Spectating => ParticipantLife.Spectating,
        _ => ParticipantLife.Loading
    };
}
#endif

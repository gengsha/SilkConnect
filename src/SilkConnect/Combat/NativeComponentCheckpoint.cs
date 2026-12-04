#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;
namespace SilkConnect.Combat;

// Only mutable simulation inputs are copied. HP, death, drops and progression
// remain owned by their existing lifecycle/receipt ledgers.
internal static class NativeComponentCheckpoint
{
    private sealed class Motion
    {
        internal RigidbodyType2D Type;
        internal Vector2 Velocity;
        internal float Angular;
    }
    private static readonly ConditionalWeakTable<Rigidbody2D, Motion> restored = new();
    private static readonly ConditionalWeakTable<Transform, HashSet<Transform>> resetOnRelease = new();
    private static readonly string[] healthFields =
    {
        "invincible", "piercable", "invincibleFromDirection", "ignoreFlags", "doNotGiveSilk", "damageOverride",
        "preventInvincibleEffect", "preventInvincibleShake", "preventInvincibleAttackBlock", "invincibleRecoil",
        "immuneToNailAttacks", "immuneToExplosions", "immuneToBeams", "immuneToHunterWeapon", "immuneToCoal",
        "immuneToTraps", "immuneToWater", "immuneToSpikes", "immuneToLava", "evasionByHitRemaining"
    };
    private static readonly FieldInfo[] fields = healthFields.Select(name => AccessTools.Field(typeof(HealthManager), name)).ToArray();
    private static bool Owns(Transform root, Transform child, bool coreOnly = true)
    {
        if (WorldCombat.IsLocalBossNode(child) || coreOnly && NativeChildOwnership.IsTransient(root, child)) return false;
        for (var item = child; item != root && item != null; item = item.parent)
            if (WorldCombat.IsBoundRoot(item) || item.GetComponent<HealthManager>() != null) return false;
        return true;
    }
    private static string Relative(Transform root, Transform child) => child == root ? "" :
        NativeChildOwnership.Relative(root, child);
    internal static JArray Capture(Transform root)
    {
        using var measurement = CombatTiming.Measure("NativeComponentCheckpoint.Capture");
        var nodes = new JArray();

        foreach (var target in NativeChildOwnership.Nodes(root).Where(child => Owns(root, child)))
        {
            var node = new JObject { ["path"] = Relative(root, target), ["layer"] = target.gameObject.layer };
            if (target.GetComponent<Rigidbody2D>() is { } body)
                node["body"] = new JObject
                {
                    ["type"] = (int)body.bodyType, ["gravity"] = body.gravityScale,
                    ["linearDamping"] = body.linearDamping, ["angularDamping"] = body.angularDamping,
                    ["constraints"] = (int)body.constraints, ["simulated"] = body.simulated,
                    ["mass"] = body.mass, ["autoMass"] = body.useAutoMass,
                    ["fullContacts"] = body.useFullKinematicContacts, ["collisionDetection"] = (int)body.collisionDetectionMode,
                    ["interpolation"] = (int)body.interpolation, ["sleep"] = (int)body.sleepMode,
                    ["x"] = body.position.x, ["y"] = body.position.y, ["rotation"] = body.rotation,
                    ["vx"] = body.linearVelocity.x, ["vy"] = body.linearVelocity.y, ["angular"] = body.angularVelocity
                };
            var colliders = target.GetComponents<Collider2D>();
            if (colliders.Length != 0) node["colliders"] = new JArray(colliders.Select(collider => new JObject
                { ["type"] = collider.GetType().FullName, ["enabled"] = collider.enabled, ["trigger"] = collider.isTrigger }));
            if (target.GetComponent<HealthManager>() is { } health)
            {
                var state = new JObject();
                foreach (var field in fields) state[field.Name] = JToken.FromObject(field.GetValue(health));
                if (health.hasSpecialDeath) state["nativeDead"] = health.isDead;
                node["health"] = state;
            }
            if (node.Count > 2 || target == root) nodes.Add(node);
        }
        return nodes;
    }
    internal static void Prepare(Transform root, JArray nodes, List<Action> changes)
    {
        foreach (var transient in NativeChildOwnership.Nodes(root).Where(child => NativeChildOwnership.IsTransient(root, child)))
            resetOnRelease.GetOrCreateValue(root).Add(transient);
        var targets = NativeChildOwnership.Nodes(root).Where(child => Owns(root, child)).ToDictionary(child => Relative(root, child));
        foreach (var node in nodes.OfType<JObject>())
        {
            string path = node.Value<string>("path") ?? "";
            if (!targets.TryGetValue(path, out var target)) throw new InvalidOperationException("Native simulation child missing: " + path);
            int layer = node.Value<int>("layer");
            if (layer < 0 || layer > 31) throw new InvalidOperationException("Invalid native layer.");
            changes.Add(() => target.gameObject.layer = layer);
            if (node["body"] is JObject data)
            {
                var body = target.GetComponent<Rigidbody2D>();
                if (body == null)
                {
                    if (!NativeChildOwnership.IsTransient(root, target)) throw new InvalidOperationException("Native body missing: " + path);
                    changes.Add(() => resetOnRelease.GetOrCreateValue(root).Add(target));
                    continue;
                }
                var type = (RigidbodyType2D)data.Value<int>("type");
                if (!Enum.IsDefined(typeof(RigidbodyType2D), type)) throw new InvalidOperationException("Invalid native body type.");
                var motion = new Motion { Type = type, Velocity = new Vector2(data.Value<float>("vx"), data.Value<float>("vy")), Angular = data.Value<float>("angular") };
                changes.Add(() =>
                {
                    // Keep the replica kinematic until its authority barrier opens.
                    restored.Remove(body); restored.Add(body, motion);
                    body.gravityScale = data.Value<float>("gravity"); body.linearDamping = data.Value<float>("linearDamping");
                    body.angularDamping = data.Value<float>("angularDamping"); body.constraints = (RigidbodyConstraints2D)data.Value<int>("constraints");
                    body.mass = data.Value<float>("mass"); body.useAutoMass = data.Value<bool>("autoMass");
                    body.useFullKinematicContacts = data.Value<bool>("fullContacts");
                    body.collisionDetectionMode = (CollisionDetectionMode2D)data.Value<int>("collisionDetection");
                    body.interpolation = (RigidbodyInterpolation2D)data.Value<int>("interpolation");
                    body.sleepMode = (RigidbodySleepMode2D)data.Value<int>("sleep");
                    body.simulated = data.Value<bool>("simulated"); body.position = new Vector2(data.Value<float>("x"), data.Value<float>("y"));
                    body.rotation = data.Value<float>("rotation");
                });
            }
            if (node["colliders"] is JArray states)
            {
                var colliders = target.GetComponents<Collider2D>();
                if (states.Count != colliders.Length) throw new InvalidOperationException("Native collider count mismatch: " + path);
                for (int i = 0; i < states.Count; i++)
                {
                    var collider = colliders[i]; var state = states[i];
                    if (state.Value<string>("type") != collider.GetType().FullName) throw new InvalidOperationException("Native collider schema mismatch: " + path);
                    changes.Add(() => { collider.enabled = state.Value<bool>("enabled"); collider.isTrigger = state.Value<bool>("trigger"); });
                }
            }
            if (node["health"] is JObject stateData)
            {
                var health = target.GetComponent<HealthManager>() ?? throw new InvalidOperationException("Native HealthManager missing: " + path);
                if (health.hasSpecialDeath && stateData["nativeDead"] is { } nativeDead)
                { bool value = nativeDead.Value<bool>(); changes.Add(() => health.SetIsDead(value)); }
                foreach (var field in fields)
                    if (stateData.TryGetValue(field.Name, out var value))
                    {
                        object converted = value.ToObject(field.FieldType)!;
                        changes.Add(() => field.SetValue(health, converted));
                    }
            }
        }
    }
    internal static bool Release(Rigidbody2D body)
    {
        if (!restored.TryGetValue(body, out var motion)) return false;
        restored.Remove(body);
        NativeBodyLease.Restore(body, motion.Type, motion.Velocity, motion.Angular);
        NativeBodyLease.Release(body);
        return true;
    }
    internal static void ReleaseChildren(Transform root)
    {
        if (resetOnRelease.TryGetValue(root, out var reset))
        {
            foreach (var child in reset) if (child != null) child.gameObject.SetActive(false);
            resetOnRelease.Remove(root);
        }
        foreach (var body in NativeChildOwnership.Nodes(root).SelectMany(node => node.GetComponents<Rigidbody2D>()))
            if (Owns(root, body.transform, false)) { Release(body); NativeBodyLease.Release(body); }
    }
    internal static void SuspendChildren(Transform root)
    {
        foreach (var body in NativeChildOwnership.Nodes(root).SelectMany(node => node.GetComponents<Rigidbody2D>()))
            if (Owns(root, body.transform)) NativeBodyLease.Suspend(body);
    }
    internal static void Forget(Transform root)
    {
        resetOnRelease.Remove(root);
        foreach (var body in NativeChildOwnership.Nodes(root).SelectMany(node => node.GetComponents<Rigidbody2D>())) restored.Remove(body);
    }
}
#endif

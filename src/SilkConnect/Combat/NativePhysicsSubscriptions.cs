#if WITH_SSMP
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using HutongGames.PlayMaker;
using Newtonsoft.Json.Linq;
using UnityEngine;
namespace SilkConnect.Combat;

// Copy existing native observers, never replay action entry. Proxy APIs/fields
// checked in the selected Assembly-CSharp and PlayMaker assemblies (p37 evidence).
internal static class NativePhysicsSubscriptions
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private sealed class RestorePlan
    {
        internal readonly HashSet<Component> Sources = new();
        internal readonly HashSet<FsmGameObject> Variables = new();
        internal readonly HashSet<FsmStateAction> Actions;
        internal readonly List<Action> Restore = new();
        internal RestorePlan(HashSet<FsmStateAction> actions) { Actions = actions; }
    }
    private static readonly ConditionalWeakTable<Transform, RestorePlan> pending = new();
    private static bool IsProxy(Component component) => component is PlayMakerUnity2DProxy or PlayMakerProxyBase or CustomPlayMakerCollisionStay2D or CustomPlayMakerTriggerStay2D;
    private static readonly Dictionary<Type, FieldInfo[]> delegateFields = new();
    private static readonly Dictionary<Type, FieldInfo[]> objectFields = new();
    private static readonly Dictionary<Type, FieldInfo[]> componentFields = new();
    private static readonly Dictionary<Type, FieldInfo[]> variableFields = new();
    private static readonly FieldInfo onChange = AccessTools.Field(typeof(FsmGameObject), "OnChange");
    private static readonly FieldInfo collisionResponders = AccessTools.Field(typeof(CustomPlayMakerCollisionStay2D), "eventResponders");
    private static readonly FieldInfo triggerResponders = AccessTools.Field(typeof(CustomPlayMakerTriggerStay2D), "eventResponders");
    private static readonly FieldInfo collisionResponderOwner = AccessTools.Field(typeof(CustomPlayMakerPhysicsEvent<Collision2D>.EventResponder), "stateAction");
    private static readonly FieldInfo triggerResponderOwner = AccessTools.Field(typeof(CustomPlayMakerPhysicsEvent<Collider2D>.EventResponder), "stateAction");
    private sealed class ActionLayout
    {
        internal FsmState[] States = Array.Empty<FsmState>();
        internal FsmStateAction[][] Lists = Array.Empty<FsmStateAction[]>();
        internal FsmStateAction[] Actions = Array.Empty<FsmStateAction>();
        internal bool Matches(FsmState[] states) => ReferenceEquals(States, states) &&
            states.Length == Lists.Length && states.Select((state, index) => ReferenceEquals(state.Actions, Lists[index])).All(value => value);
    }
    private static readonly ConditionalWeakTable<Fsm, ActionLayout> layouts = new();
    private static IEnumerable<FieldInfo> Delegates(Type type)
    {
        if (delegateFields.TryGetValue(type, out var cached)) return cached;
        var fields = new List<FieldInfo>();
        // Event backing fields in PlayMakerProxyBase are private. Include their
        // declarations explicitly rather than losing inherited subscriptions.
        for (var current = type; current != null && current != typeof(Component); current = current.BaseType)
            foreach (var field in current.GetFields(Flags | BindingFlags.DeclaredOnly))
                if (typeof(Delegate).IsAssignableFrom(field.FieldType)) fields.Add(field);
        return delegateFields[type] = fields.ToArray();
    }
    internal static IEnumerable<FsmStateAction> Actions(IEnumerable<PlayMakerFSM> machines)
    {
        foreach (var machine in machines)
        {
            var fsm = machine.Fsm; var layout = layouts.GetOrCreateValue(fsm);
            if (!layout.Matches(fsm.States))
            {
                layout.States = fsm.States; layout.Lists = fsm.States.Select(state => state.Actions).ToArray();
                layout.Actions = layout.Lists.SelectMany(actions => actions).Distinct().ToArray();
            }
            foreach (var action in layout.Actions) yield return action;
        }
    }
    private static FieldInfo[] ObjectFields(FsmStateAction action)
    {
        var type = action.GetType();
        if (objectFields.TryGetValue(type, out var cached)) return cached;
        var fields = new List<FieldInfo>();
        for (var current = type; current != null && current != typeof(FsmStateAction); current = current.BaseType)
            fields.AddRange(current.GetFields(Flags | BindingFlags.DeclaredOnly));
        return objectFields[type] = fields.ToArray();
    }
    private static FieldInfo[] ComponentFields(FsmStateAction action)
    {
        var type = action.GetType();
        if (!componentFields.TryGetValue(type, out var cached)) componentFields[type] = cached = ObjectFields(action)
            .Where(field => typeof(UnityEngine.Object).IsAssignableFrom(field.FieldType) || field.FieldType == typeof(object)).ToArray();
        return cached;
    }
    private static FieldInfo[] VariableFields(FsmStateAction action)
    {
        var type = action.GetType();
        if (!variableFields.TryGetValue(type, out var cached)) variableFields[type] = cached = ObjectFields(action)
            .Where(field => typeof(FsmGameObject).IsAssignableFrom(field.FieldType) || typeof(FsmOwnerDefault).IsAssignableFrom(field.FieldType) || field.FieldType == typeof(object)).ToArray();
        return cached;
    }
    internal static IEnumerable<T> ReferencedComponents<T>(IEnumerable<FsmStateAction> actions) where T : Component
    {
        foreach (var action in actions)
        foreach (var field in ComponentFields(action))
            if ((field.FieldType.IsAssignableFrom(typeof(T)) || typeof(T).IsAssignableFrom(field.FieldType)) &&
                field.GetValue(action) is T component && component != null) yield return component;
    }
    private static IEnumerable<Component> Sources(Transform root, IEnumerable<FsmStateAction> actions) =>
        NativeChildOwnership.Nodes(root).SelectMany(node => node.GetComponents<Component>())
            .Concat(ReferencedComponents<Component>(actions)).Where(component => component != null && IsProxy(component)).Distinct();
    private static JArray Describe(Delegate? callbacks, HashSet<FsmStateAction> owned, Func<object?, JToken?> encode)
    {
        var result = new JArray();
        if (callbacks == null) return result;
        foreach (var callback in callbacks.GetInvocationList())
            if (callback.Target is FsmStateAction action && owned.Contains(action))
                result.Add(new JObject { ["target"] = encode(action), ["type"] = action.GetType().FullName, ["method"] = callback.Method.Name });
        return result;
    }
    internal static JArray Capture(Transform root, PlayMakerFSM[] machines, Func<object?, JToken?> encode)
    {
        using var measurement = CombatTiming.Measure("NativePhysicsSubscriptions.Capture");
        var actions = Actions(machines).ToArray(); var owned = new HashSet<FsmStateAction>(actions); var result = new JArray();
        foreach (var proxy in Sources(root, actions).Where(proxy => !NativeChildOwnership.IsTransient(root, proxy.transform)))
        {
            var record = new JObject { ["proxy"] = encode(proxy), ["fields"] = new JObject() };
            var fields = (JObject)record["fields"]!;
            foreach (var field in Delegates(proxy.GetType()))
            {
                var callbacks = Describe(field.GetValue(proxy) as Delegate, owned, encode);
                if (callbacks.Count != 0) fields[field.Name] = callbacks;
            }
            if (proxy is PlayMakerUnity2DProxy)
                record["flags"] = new JObject(proxy.GetType().GetFields(Flags).Where(field => field.FieldType == typeof(bool) && field.Name.StartsWith("Handle", StringComparison.Ordinal))
                    .Select(field => new JProperty(field.Name, field.GetValue(proxy))));
            if (proxy is CustomPlayMakerCollisionStay2D or CustomPlayMakerTriggerStay2D)
            {
                var callbacks = new JArray();
                if (AccessTools.Field(proxy.GetType(), "eventResponders").GetValue(proxy) is IEnumerable responders)
                    foreach (var responder in responders)
                        if (!(bool)AccessTools.Field(responder.GetType(), "pendingRemoval").GetValue(responder))
                            foreach (var callback in Describe(AccessTools.Field(responder.GetType(), "callback").GetValue(responder) as Delegate, owned, encode)) callbacks.Add(callback);
                record["responders"] = callbacks;
            }
            if (fields.Count != 0 || record["responders"] is JArray { Count: > 0 }) result.Add(record);
        }
        // Cross-object Collision2dEvent/Trigger2dEvent actions also observe the
        // selected FsmGameObject. Keep this observer without re-entering them.
        var visited = new HashSet<FsmGameObject>();
        foreach (var action in actions)
        foreach (var field in VariableFields(action))
        {
            object? raw = field.GetValue(action);
            var variable = raw as FsmGameObject ?? (raw as FsmOwnerDefault)?.GameObject;
            if (variable == null || !visited.Add(variable)) continue;
            var callbacks = Describe(onChange.GetValue(variable) as Delegate, owned, encode);
            if (callbacks.Count != 0) result.Add(new JObject { ["variableOwner"] = encode(action), ["field"] = field.Name,
                ["ownerDefault"] = raw is FsmOwnerDefault, ["callbacks"] = callbacks });
        }
        return result;
    }
    private static Delegate Bind(JToken record, Type delegateType, Func<JToken, Type, object?> decode)
    {
        var action = (FsmStateAction)decode(record["target"]!, typeof(FsmStateAction))!;
        if (action.GetType().FullName != record.Value<string>("type")) throw new InvalidOperationException("Physics callback action schema mismatch.");
        return Delegate.CreateDelegate(delegateType, action, record.Value<string>("method") ?? throw new FormatException("Missing physics callback method."));
    }
    internal static void Prepare(Transform root, PlayMakerFSM[] machines, JArray records, Func<JToken, Type, object?> decode, List<Action> changes)
    {
        if (records.Count > 1024) throw new FormatException("Too many native physics subscriptions.");
        // Snapshot local bindings before Restore overwrites the action's cached
        // proxy. An action may be subscribed on a different object locally.
        var plan = new RestorePlan(new HashSet<FsmStateAction>(Actions(machines)));
        plan.Sources.UnionWith(Sources(root, plan.Actions));
        foreach (var action in plan.Actions)
        foreach (var field in VariableFields(action))
        {
            object? raw = field.GetValue(action);
            var variable = raw as FsmGameObject ?? (raw as FsmOwnerDefault)?.GameObject;
            if (variable != null) plan.Variables.Add(variable);
        }
        if (pending.TryGetValue(root, out var prior))
        {
            plan.Sources.UnionWith(prior.Sources);
            plan.Variables.UnionWith(prior.Variables);
            plan.Actions.UnionWith(prior.Actions);
        }
        var restore = plan.Restore;
        foreach (var record in records.OfType<JObject>())
        {
            if (record["variableOwner"] is { } ownerRecord)
            {
                var owner = (FsmStateAction)decode(ownerRecord, typeof(FsmStateAction))!;
                var field = AccessTools.Field(owner.GetType(), record.Value<string>("field")) ?? throw new FormatException("Invalid native object observer.");
                object raw = field.GetValue(owner);
                var variable = record.Value<bool>("ownerDefault") ? ((FsmOwnerDefault)raw).GameObject : (FsmGameObject)raw;
                var callbacks = ((JArray)record["callbacks"]!).Select(item => (Action)Bind(item, typeof(Action), decode)).ToArray();
                plan.Variables.Add(variable);
                restore.Add(() => { foreach (var callback in callbacks) variable.OnChange += callback; });
                continue;
            }
            var proxy = (Component)decode(record["proxy"]!, typeof(Component))!;
            if (!IsProxy(proxy)) throw new FormatException("Unsupported native physics proxy.");
            plan.Sources.Add(proxy);
            foreach (var item in ((JObject)record["fields"]!).Properties())
            {
                var field = Delegates(proxy.GetType()).SingleOrDefault(field => field.Name == item.Name) ?? throw new FormatException("Invalid native physics callback field.");
                var callbacks = ((JArray)item.Value).Select(value => Bind(value, field.FieldType, decode)).ToArray();
                restore.Add(() => { foreach (var callback in callbacks) field.SetValue(proxy, Delegate.Combine(field.GetValue(proxy) as Delegate, callback)); });
            }
            if (record["flags"] is JObject flags)
                foreach (var item in flags.Properties())
                {
                    var field = proxy.GetType().GetField(item.Name, Flags);
                    if (proxy is not PlayMakerUnity2DProxy || field?.FieldType != typeof(bool) || !field.Name.StartsWith("Handle", StringComparison.Ordinal)) throw new FormatException("Invalid native proxy switch.");
                    bool value = item.Value.Value<bool>(); restore.Add(() => field.SetValue(proxy, value));
                }
            if (record["responders"] is JArray responders)
                foreach (var recordCallback in responders)
                {
                    if (proxy is CustomPlayMakerCollisionStay2D collision)
                    {
                        var callback = (Action<Collision2D>)Bind(recordCallback, typeof(Action<Collision2D>), decode);
                        var action = (FsmStateAction)callback.Target;
                        restore.Add(() => { var responder = collision.Add(action, callback); AccessTools.Field(action.GetType(), "responder")?.SetValue(action, responder); });
                    }
                    else if (proxy is CustomPlayMakerTriggerStay2D trigger)
                    {
                        var callback = (Action<Collider2D>)Bind(recordCallback, typeof(Action<Collider2D>), decode);
                        var action = (FsmStateAction)callback.Target;
                        restore.Add(() => { trigger.Add(action, callback); AccessTools.Field(action.GetType(), "addedCallback")?.SetValue(action, true); });
                    }
                    else throw new FormatException("Invalid native event responder proxy.");
                }
        }
        changes.Add(() => { pending.Remove(root); pending.Add(root, plan); });
    }
    private static void RemoveOwned(RestorePlan plan)
    {
        using var measurement = CombatTiming.Measure("NativePhysicsSubscriptions.RemoveOwned");
        var owned = plan.Actions;
        var removals = new List<FsmStateAction>();
        foreach (var proxy in plan.Sources)
        {
            if (proxy == null) continue;
            // Collect first because native Remove mutates the responder set.
            if (proxy is CustomPlayMakerCollisionStay2D collision)
            {
                FindOwnedResponders(collision, collisionResponders, collisionResponderOwner, owned, removals);
                foreach (var action in removals) collision.Remove(action);
            }
            else if (proxy is CustomPlayMakerTriggerStay2D trigger)
            {
                FindOwnedResponders(trigger, triggerResponders, triggerResponderOwner, owned, removals);
                foreach (var action in removals) trigger.Remove(action);
            }
            foreach (var field in Delegates(proxy.GetType()))
            {
                var callbacks = field.GetValue(proxy) as Delegate;
                if (callbacks == null) continue;
                var filtered = callbacks;
                foreach (var callback in callbacks.GetInvocationList())
                    if (callback.Target is FsmStateAction action && owned.Contains(action)) filtered = Delegate.Remove(filtered, callback);
                if (!ReferenceEquals(callbacks, filtered)) field.SetValue(proxy, filtered);
            }
        }
        foreach (var variable in plan.Variables)
        {
            var callbacks = onChange.GetValue(variable) as Delegate;
            if (callbacks == null) continue;
            foreach (var callback in callbacks.GetInvocationList())
                if (callback.Target is FsmStateAction target && owned.Contains(target)) variable.OnChange -= (Action)callback;
        }
    }
    private static void FindOwnedResponders(Component proxy, FieldInfo responders, FieldInfo owner,
        HashSet<FsmStateAction> owned, List<FsmStateAction> removals)
    {
        removals.Clear();
        if (responders.GetValue(proxy) is not IEnumerable registered) return;
        foreach (var responder in registered)
            if (owner.GetValue(responder) is FsmStateAction action && owned.Contains(action)) removals.Add(action);
    }

    internal static void Release(Transform root)
    {
        if (!pending.TryGetValue(root, out var plan)) return;
        pending.Remove(root);
        RemoveOwned(plan);
        foreach (var action in plan.Restore) action();
    }
    internal static void Forget(Transform root) => pending.Remove(root);
}
#endif

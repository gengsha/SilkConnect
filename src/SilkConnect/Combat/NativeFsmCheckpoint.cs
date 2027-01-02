#if WITH_SSMP
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using Newtonsoft.Json.Linq;
using UnityEngine;
namespace SilkConnect.Combat;

// A passive native FSM checkpoint. Loading it never calls SetState, OnEnter,
// OnExit or an action callback. A promoted owner resumes the active action list.
// The exact loaded graph and action types must match before any field is changed.
internal static class NativeFsmCheckpoint
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    private sealed class ActionSchema
    {
        internal readonly (FieldInfo Field, string Key)[] Fields;
        internal readonly long MinimumBytes;
        internal ActionSchema(Type type, List<FieldInfo> fields)
        {
            Fields = new (FieldInfo, string)[fields.Count];
            // The action envelope is always emitted. UTF-8 and JSON escaping can
            // only increase the length of a key or type name in UTF-16 units.
            MinimumBytes = "{\"type\":\"\",\"fields\":{}}".Length + (type.FullName?.Length ?? 0);
            var counted = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < fields.Count; i++)
            {
                var field = fields[i];
                string key = field.DeclaringType!.FullName + "/" + field.Name;
                Fields[i] = (field, key);
                // Encode may omit asset references and unsupported variable values.
                // Count only unconditional keys, once per JObject, with quotes,
                // colon and at least one byte for the value. Ignore commas.
                var t = field.FieldType;
                if ((t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(DelayedEvent) ||
                     t == typeof(List<Vector2>) || t == typeof(Vector2) || t == typeof(Vector3) || t == typeof(Quaternion)) &&
                    counted.Add(key)) MinimumBytes += key.Length + 4;
            }
        }
    }
    private static readonly Dictionary<Type, ActionSchema> actionFields = new();
    private static IEnumerable<PlayMakerFSM> Machines(Transform root) => NativeChildOwnership.Nodes(root).SelectMany(node => node.GetComponents<PlayMakerFSM>()).Where(machine =>
    {
        if (NativeChildOwnership.IsTransient(root, machine.transform) || WorldCombat.IsLocalBossMachine(machine) || WorldCombat.IsLocalBossNode(machine.transform)) return false;
        for (var t = machine.transform; t != root && t != null; t = t.parent)
            if (WorldCombat.IsBoundRoot(t) || t.GetComponent<HealthManager>() != null) return false;
        return true;
    });
    private static readonly Dictionary<(Type, string), FieldInfo> fields = new();
    private static Dictionary<UnityEngine.Object, JToken?>? encodedObjects;
    private static FieldInfo Field(Type type, string name)
    {
        var key = (type, name);
        if (!fields.TryGetValue(key, out var field)) fields[key] = field = AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);
        return field;
    }
    private static readonly Dictionary<Type, FieldInfo[]> valueFields = new();
    private static FieldInfo[] ValueFields(Type type)
    {
        if (!valueFields.TryGetValue(type, out var result)) valueFields[type] = result = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return result;
    }
    private static int restoreDepth;
    private static RestoreContext? restoreContext;
    // The index exists only during this synchronous promotion batch. Nested
    // actor restores share it; no Unity object cache survives the batch/scene.
    internal readonly struct RestoreBatch : IDisposable
    {
        internal RestoreBatch(bool begin) { restoreDepth++; }
        public void Dispose() { if (--restoreDepth == 0) restoreContext = null; }
    }
    internal static RestoreBatch BeginRestoreBatch() => new(true);
    private sealed class RestoreContext
    {
        private Dictionary<string, GameObject>? objects;
        private readonly Dictionary<(GameObject, string), Component[]> components = new();
        internal Dictionary<string, GameObject> Objects
        {
            get
            {
                if (objects != null) return objects;
                using var measurement = CombatTiming.Measure("NativeFsmCheckpoint.SceneIndex");
                objects = BuildSceneIndex();
                return objects;
            }
        }
        internal bool TryGetValue(string path, out GameObject value) => Objects.TryGetValue(path, out value) && value != null;
        internal Component[] Components(GameObject target, string name, bool refresh = false)
        {
            var key = (target, name);
            if (refresh || !components.TryGetValue(key, out var result))
                components[key] = result = target.GetComponents<Component>().Where(item => item != null && item.GetType().FullName == name).ToArray();
            return result;
        }
    }
    // Walk each sibling list once and carry the parent path forward. Preserve
    // depth-first first-path wins, active/additive scene prefixes and alias order.
    // This map still lives only for the synchronous restore batch.
    internal static Dictionary<string, GameObject> BuildSceneIndex()
    {
        var result = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        using (TransformPath.ReadSnapshot())
        {
            foreach (var root in CombatSceneObjects.Roots())
                Index(root.transform, CombatSceneObjects.PathOf(root.transform));
            WorldCombat.AddCheckpointAliases(result);
        }
        return result;

        void Index(Transform node, string path)
        {
            if (!result.ContainsKey(path)) result.Add(path, node.gameObject);
            int length = node.childCount;
            if (length == 0) return;
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int index = 0; index < length; index++)
            {
                var child = node.GetChild(index); string name = child.name;
                counts.TryGetValue(name, out int occurrence); counts[name] = occurrence + 1;
                Index(child, path + "/" + name + "[" + occurrence + "]");
            }
        }
    }
    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.DeclaredMethod(typeof(CheckOutOfCamera), "DoCheck"),
            prefix: new HarmonyMethod(typeof(NativeFsmCheckpoint), nameof(BeforeCheckOutOfCamera)));
    }

    private static bool BeforeCheckOutOfCamera(CheckOutOfCamera __instance, FsmOwnerDefault ___gameObject,
        ref Transform? ___targetTransform, ref Transform? ___camTransform)
    {
        if (___camTransform == null)
        {
            var cameras = GameCameras.SilentInstance;
            if (cameras == null || cameras.mainCamera == null) return false;
            ___camTransform = cameras.mainCamera.transform;
        }

        if (___targetTransform == null)
        {
            var target = __instance.Fsm.GetOwnerDefaultTarget(___gameObject);
            if (target == null) return false;
            ___targetTransform = target.transform;
        }
        return true;
    }

    private static ActionSchema Schema(Type type)
    {
        if (actionFields.TryGetValue(type, out var cached)) return cached;
        var result = new List<FieldInfo>();
        for (var t = type; t != null && typeof(FsmStateAction).IsAssignableFrom(t); t = t.BaseType)
            result.AddRange(t.GetFields(Fields).Where(field => !field.IsInitOnly && !field.IsStatic &&
                // The viewer's camera is process-local and cannot be restored from a peer path.
                !(t == typeof(CheckOutOfCamera) && field.Name == "camTransform") &&
                (field.FieldType.IsPrimitive || field.FieldType.IsEnum || field.FieldType == typeof(string) ||
                 field.FieldType == typeof(DelayedEvent) || typeof(NamedVariable).IsAssignableFrom(field.FieldType) || typeof(UnityEngine.Object).IsAssignableFrom(field.FieldType) ||
                 field.FieldType == typeof(List<Vector2>) || field.FieldType == typeof(Vector2) || field.FieldType == typeof(Vector3) || field.FieldType == typeof(Quaternion))));
        return actionFields[type] = new ActionSchema(type, result);
    }
    private static JToken? Encode(object? value)
    {
        if (value == null) return JValue.CreateNull();
        var type = value.GetType();
        // These scalars already have an unambiguous JSON representation. Avoid
        // creating a serializer and writer for each field in each checkpoint.
        if (value is bool or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or string)
            return new JValue(value);
        if (type.IsPrimitive || type.IsEnum) return JToken.FromObject(value);
        if (value is DelayedEvent delayed)
        {
            var fsm = (Fsm)Field(typeof(DelayedEvent), "fsm").GetValue(delayed);
            var queue = Field(typeof(Fsm), "delayedEvents").GetValue(fsm) as IList;
            return new JObject { ["delayedIndex"] = queue?.IndexOf(delayed) ?? -1 };
        }
        if (value is Fsm machine) return new JObject { ["machine"] = Encode(machine.Owner.gameObject), ["name"] = machine.Name };
        if (value is FsmState state) return new JObject { ["state"] = state.Name, ["owner"] = Encode(Field(typeof(FsmState), "fsm").GetValue(state)) };
        if (value is FsmStateAction action)
        {
            var owner = (FsmState)Field(typeof(FsmStateAction), "fsmState").GetValue(action);
            return new JObject { ["action"] = Array.IndexOf(owner.Actions, action), ["owner"] = Encode(owner) };
        }
        if (value is FsmEventTarget || value is FsmOwnerDefault || value is FsmEventData)
        {
            var fields = new JObject();
            foreach (var field in ValueFields(type))
            {
                var raw = field.GetValue(value);
                if (raw is NamedVariable variable) raw = variable.RawValue;
                if (Encode(raw) is { } encoded) fields[field.Name] = encoded;
            }
            return fields;
        }
        if (value is List<Vector2> vectors) return new JArray(vectors.Select(vector => new JArray(vector.x, vector.y)));
        if (value is Rect rect) return new JArray(rect.x, rect.y, rect.width, rect.height);
        if (value is Color color) return new JArray(color.r, color.g, color.b, color.a);
        if (value is Vector2 v2) return new JArray(v2.x, v2.y);
        if (value is Vector3 v3) return new JArray(v3.x, v3.y, v3.z);
        if (value is Quaternion q) return new JArray(q.x, q.y, q.z, q.w);
        if (value is UnityEngine.Object unity)
        {
            if (unity == null) return JValue.CreateNull();
            if (encodedObjects != null && encodedObjects.TryGetValue(unity, out var cached)) return cached;
            var go = unity is GameObject item ? item : (unity as Component)?.gameObject;
            // Assets are immutable authored inputs, resolved by the local graph.
            if (go == null || !go.scene.IsValid() || NativeChildOwnership.IsLocalSpinePart(go.transform)) return null;
            // Never resolve an expired checkout to a different instance with the same pool path.
            if (NativeChildOwnership.IsEffect(go.transform)) return JValue.CreateNull();
            string? entityPath = WorldCombat.CheckpointPath(go.transform);
            if (go.scene.name == "DontDestroyOnLoad" && entityPath == null) return null;
            var reference = new JObject { ["object"] = entityPath ?? NativeChildOwnership.PathOf(go.transform),
                ["component"] = unity is Component ? type.FullName : "",
                ["index"] = unity is Component component ? Array.IndexOf(go.GetComponents(type), component) : 0,
                ["transient"] = NativeChildOwnership.IsTransient(go.transform),
                // Missing effect-only references are expired pool outputs. Combat
                // dependencies stay mandatory and block promotion until received.
                ["effectOnly"] = go.GetComponentInChildren<HealthManager>(true) == null && go.GetComponentInChildren<DamageHero>(true) == null };
            if (encodedObjects != null) encodedObjects[unity] = reference;
            return reference;
        }
        return null;
    }
    private static object? Decode(JToken token, Type type, RestoreContext objects)
    {
        if (token.Type == JTokenType.Null) return null;
        if (typeof(UnityEngine.Object).IsAssignableFrom(type))
        {
            string path = token.Value<string>("object") ?? throw new FormatException("Missing native object path.");
            if (!objects.TryGetValue(path, out var go))
            {
                go = WorldCombat.ResolveCheckpointObject(path);
                if (go == null)
                {
                    if (WorldCombat.IsExpiredCheckpointObject(path) || token.Value<bool>("effectOnly") || token.Value<bool>("transient")) return null;
                    throw new InvalidOperationException("Native checkpoint dependency missing: " + path);
                }
            }
            string componentName = token.Value<string>("component") ?? "";
            if (componentName.Length == 0) return go;
            int index = token.Value<int>("index");
            var components = objects.Components(go, componentName);
            if (index >= components.Length && NativePhysicsCallbacks.EnsureProxy(go, componentName, index))
                components = objects.Components(go, componentName, refresh: true);
            if (index >= components.Length && token.Value<bool>("transient")) return null;
            if (index < 0 || index >= components.Length) throw new InvalidOperationException($"Native component layout mismatch: {path} component={componentName} index={index} available={string.Join(",", go.GetComponents<Component>().Where(item => item != null).Select(item => item.GetType().FullName))}");
            return components[index];
        }
        if (type == typeof(Fsm))
        {
            var go = (GameObject)Decode(token["machine"]!, typeof(GameObject), objects)!;
            return objects.Components(go, typeof(PlayMakerFSM).FullName!).Cast<PlayMakerFSM>().Single(item => item.FsmName == token.Value<string>("name")).Fsm;
        }
        if (type == typeof(FsmState)) return ((Fsm)Decode(token["owner"]!, typeof(Fsm), objects)!).States.Single(state => state.Name == token.Value<string>("state"));
        if (typeof(FsmStateAction).IsAssignableFrom(type)) return ((FsmState)Decode(token["owner"]!, typeof(FsmState), objects)!).Actions[token.Value<int>("action")];
        if (type == typeof(FsmEventTarget) || type == typeof(FsmOwnerDefault) || type == typeof(FsmEventData))
        {
            var value = Activator.CreateInstance(type)!;
            foreach (var field in ValueFields(type))
            {
                if (((JObject)token).TryGetValue(field.Name, out var encoded))
                {
                    if (typeof(NamedVariable).IsAssignableFrom(field.FieldType))
                        PrepareVariableField(value, field, encoded, objects)?.Invoke();
                    else field.SetValue(value, Decode(encoded, field.FieldType, objects));
                }
            }
            return value;
        }
        if (type == typeof(List<Vector2>))
        {
            if (token is not JArray vectors || vectors.Count > 64) throw new FormatException("Invalid native ray cache.");
            return vectors.Select(vector => new Vector2((float)vector[0]!, (float)vector[1]!)).ToList();
        }
        if (type == typeof(Rect)) return new Rect((float)token[0]!, (float)token[1]!, (float)token[2]!, (float)token[3]!);
        if (type == typeof(Color)) return new Color((float)token[0]!, (float)token[1]!, (float)token[2]!, (float)token[3]!);
        if (type == typeof(Vector2)) return new Vector2((float)token[0]!, (float)token[1]!);
        if (type == typeof(Vector3)) return new Vector3((float)token[0]!, (float)token[1]!, (float)token[2]!);
        if (type == typeof(Quaternion)) return new Quaternion((float)token[0]!, (float)token[1]!, (float)token[2]!, (float)token[3]!);
        return token.ToObject(type);
    }
    private static Type VariableType(NamedVariable variable) => variable is FsmEnum enumeration ? enumeration.EnumType :
        variable.GetType().GetProperty("Value")?.PropertyType ?? variable.RawValue?.GetType() ?? typeof(object);
    // An action that has not run on this peer may not have created its runtime
    // wrapper yet. Decode the scalar and defer setting the field until the
    // checkpoint has passed the remaining layout and dependency checks.
    private static Action? PrepareVariableField(object owner, FieldInfo field, JToken token, RestoreContext objects)
    {
        var variable = (NamedVariable?)field.GetValue(owner);
        if (variable != null)
        {
            var type = VariableType(variable);
            if (type == null) return null;
            var value = Decode(token, type, objects);
            return () => variable.RawValue = value;
        }
        if (token.Type == JTokenType.Null) return null;
        var created = (NamedVariable?)Activator.CreateInstance(field.FieldType) ??
            throw new InvalidOperationException($"Cannot restore native variable wrapper: {field.Name}.");
        var valueType = VariableType(created) ??
            throw new InvalidOperationException($"Cannot resolve native variable type: {field.Name}.");
        created.RawValue = Decode(token, valueType, objects);
        return () => field.SetValue(owner, created);
    }

    private static JArray CaptureEvents(Fsm fsm)
    {
        var output = new JArray();
        if (Field(typeof(Fsm), "delayedEvents").GetValue(fsm) is not IEnumerable events) return output;
        foreach (var item in events.Cast<DelayedEvent>())
            output.Add(new JObject { ["event"] = item.FsmEvent.Name, ["remaining"] = item.Timer, ["fired"] = item.Finished,
                ["delay"] = (float)Field(typeof(DelayedEvent), "delay").GetValue(item),
                ["target"] = Encode(Field(typeof(DelayedEvent), "eventTarget").GetValue(item)),
                ["data"] = Encode(Field(typeof(DelayedEvent), "eventData").GetValue(item)) });
        return output;
    }
    private static List<DelayedEvent> RestoreEvents(Fsm fsm, JArray events, RestoreContext objects)
    {
        var result = new List<DelayedEvent>();
        foreach (var node in events.OfType<JObject>())
        {
            var item = new DelayedEvent(fsm, node.Value<string>("event"), node.Value<float>("remaining"));
            Field(typeof(DelayedEvent), "delay").SetValue(item, node.Value<float>("delay"));
            Field(typeof(DelayedEvent), "eventFired").SetValue(item, node.Value<bool>("fired"));
            Field(typeof(DelayedEvent), "eventTarget").SetValue(item, Decode(node["target"]!, typeof(FsmEventTarget), objects));
            Field(typeof(DelayedEvent), "eventData").SetValue(item, Decode(node["data"]!, typeof(FsmEventData), objects));
            result.Add(item);
        }
        return result;
    }
    private sealed class AnimationBindings
    {
        internal readonly PlayMakerFSM[] Machines;
        internal readonly HashSet<FsmStateAction> Actions;
        internal readonly HashSet<tk2dSpriteAnimator> Animators;
        internal AnimationBindings(Transform root, PlayMakerFSM[] machines)
        {
            using var measurement = CombatTiming.Measure("NativeFsmCheckpoint.PrepareAnimationBindings");
            Machines = machines;
            Actions = new HashSet<FsmStateAction>(NativePhysicsSubscriptions.Actions(machines));
            Animators = new HashSet<tk2dSpriteAnimator>(NativeChildOwnership.Nodes(root)
                .SelectMany(node => node.GetComponents<tk2dSpriteAnimator>()));
            // The native tk2d actions retain their animator in fields such as
            // sprite, _sprite or animator. Keep the old target even when the
            // installed checkpoint switches the action to an external animator.
            Animators.UnionWith(NativePhysicsSubscriptions.ReferencedComponents<tk2dSpriteAnimator>(Actions));
            if (animationBindings.TryGetValue(root, out var prior))
            {
                Actions.UnionWith(prior.Actions);
                Animators.UnionWith(prior.Animators);
            }
        }
        internal void Detach()
        {
            foreach (var animator in Animators)
            {
                if (animator == null) continue;
                if (animator.AnimationCompleted is { } completed)
                    foreach (var callback in completed.GetInvocationList())
                        if (callback.Target is FsmStateAction action && Actions.Contains(action))
                            animator.AnimationCompleted -= (Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip>)callback;
                if (animator.AnimationEventTriggered is { } triggered)
                    foreach (var callback in triggered.GetInvocationList())
                        if (callback.Target is FsmStateAction action && Actions.Contains(action))
                            animator.AnimationEventTriggered -= (Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, int>)callback;
            }
        }
    }
    private static readonly ConditionalWeakTable<Transform, AnimationBindings> animationBindings = new();
    // Rebuild the five supported native delegates without replaying action entry.
    internal static void RebindCallbacks(Transform root)
    {
        using var measurement = CombatTiming.Measure("NativeFsmCheckpoint.RebindCallbacks");
        if (!animationBindings.TryGetValue(root, out var bindings)) return;
        animationBindings.Remove(root);
        bindings.Detach();
        NativePhysicsSubscriptions.Release(root);
        var completed = new List<Action>();
        foreach (var machine in bindings.Machines)
        {
            if (machine == null || machine.Fsm.ActiveState is not { } state || Field(typeof(FsmState), "activeActions").GetValue(state) is not IEnumerable active) continue;
            foreach (var action in active.Cast<FsmStateAction>())
            {
                string name = action.GetType().FullName ?? "";
                bool wait = name is "HutongGames.PlayMaker.Actions.Tk2dPlayAnimationWait" or "HutongGames.PlayMaker.Actions.Tk2dPlayAnimationWaitV2";
                bool events = name is "HutongGames.PlayMaker.Actions.Tk2dPlayAnimationWithEvents" or "HutongGames.PlayMaker.Actions.Tk2dPlayAnimationWithEventsV2" or "HutongGames.PlayMaker.Actions.Tk2dPlayAnimationWithEventsV3";
                bool watch = name is "HutongGames.PlayMaker.Actions.Tk2dWatchAnimationEvents" or "HutongGames.PlayMaker.Actions.Tk2dWatchAnimationEventsV2" or "HutongGames.PlayMaker.Actions.Tk2dWatchAnimationEventsV3";
                if (!wait && !events && !watch) continue;
                var actionType = action.GetType();
                var animator = AccessTools.Field(actionType, wait ? "sprite" : "_sprite")?.GetValue(action) as tk2dSpriteAnimator;
                if (animator == null) continue;
                if (!watch)
                {
                    AccessTools.Field(actionType, "expectedClip")?.SetValue(action, animator.CurrentClip);
                    AccessTools.Field(actionType, "hasExpectedClip")?.SetValue(action, animator.CurrentClip != null);
                }
                else if (name == "HutongGames.PlayMaker.Actions.Tk2dWatchAnimationEventsV3")
                {
                    var currentClipField = AccessTools.Field(actionType, "_currentClip");
                    if (currentClipField != null && currentClipField.GetValue(action) == null)
                        currentClipField.SetValue(action, animator.CurrentClip);
                }
                bool wantsComplete = wait || AccessTools.Field(actionType, "animationCompleteEvent")?.GetValue(action) != null;
                if (wantsComplete)
                    animator.AnimationCompleted += (Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip>)Delegate.CreateDelegate(typeof(Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip>), action, "AnimationCompleteDelegate");
                if ((events || watch) && AccessTools.Field(actionType, "animationTriggerEvent")?.GetValue(action) != null)
                    animator.AnimationEventTriggered += (Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, int>)Delegate.CreateDelegate(typeof(Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, int>), action, "AnimationEventDelegate");
                // Completion may occur while the ready acknowledgement is in
                // flight. Only the promoted owner resumes this already-ended
                // authored Once animation; arbitrary Stop never implies Finish.
                if (wantsComplete &&
                    !animator.Playing && animator.CurrentClip is { } clip && clip.wrapMode == tk2dSpriteAnimationClip.WrapMode.Once &&
                    animator.CurrentFrame >= clip.frames.Length - 1)
                {
                    var callback = (Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip>)Delegate.CreateDelegate(typeof(Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip>), action, "AnimationCompleteDelegate");
                    completed.Add(() => callback(animator, clip));
                }
            }
        }
        foreach (var callback in completed) callback();
    }
    internal static JArray Capture(Transform root) => CaptureCore(root, null)!;
    internal static string CaptureWorld(Transform root, ulong actorId)
    {
        var data = CaptureCore(root, actorId);
        return data == null ? PresentationCodec.NativeOverflow : PresentationCodec.WriteWorldCheckpoint(data);
    }
    private static JArray? CaptureCore(Transform root, ulong? worldActorId)
    {
        using var measurement = CombatTiming.Measure("NativeFsmCheckpoint.Capture");
        using var paths = TransformPath.ReadSnapshot();
        var machines = Machines(root).ToArray();
        CombatTiming.CheckpointProbe? probe = null;
        if (worldActorId is ulong id)
        {
            // Re-evaluate active states on every sample. A smaller state can fit
            // immediately after an overflow. Never reuse an actor's previous verdict.
            long minimum = 0;
            foreach (var machine in machines)
                if (machine.Fsm.ActiveState is { } state)
                    foreach (var action in state.Actions) minimum += Schema(action.GetType()).MinimumBytes;
            probe = CombatTiming.ObserveCheckpoint(id, minimum);
            if (minimum > PresentationCodec.MaximumBytes && probe == null) return null;
        }
        // References are immutable only during this synchronous capture. Never
        // retain paths across reparenting, pooling or a scene/authority change.
        var previousEncoding = encodedObjects; encodedObjects = new();
        try
        {
            var output = new JArray(new JObject
            {
                ["components"] = NativeComponentCheckpoint.Capture(root),
                ["physicsCallbacks"] = NativePhysicsSubscriptions.Capture(root, machines, Encode)
            });
            foreach (var machine in machines)
            {
                var fsm = machine.Fsm; var state = fsm.ActiveState;
                if (state == null) continue;
                var actions = state.Actions;
                var vars = new JObject();
                foreach (var variable in fsm.Variables.GetAllNamedVariables())
                    if (Encode(variable.RawValue) is { } value) vars[variable.Name] = value;
                var runtime = new JArray();
                foreach (var action in actions)
                {
                    var fields = new JObject();
                    foreach (var (field, key) in Schema(action.GetType()).Fields)
                    {
                        var raw = field.GetValue(action);
                        if (raw is NamedVariable variable) raw = variable.RawValue;
                        if (Encode(raw) is { } value) fields[key] = value;
                    }
                    runtime.Add(new JObject { ["type"] = action.GetType().FullName, ["fields"] = fields });
                }
                var active = Field(typeof(FsmState), "activeActions").GetValue(state) as IList;
                string relative = NativeChildOwnership.Relative(root, machine.transform);
                output.Add(new JObject { ["path"] = CombatSceneObjects.PathOf(machine.transform),
                    ["relative"] = relative, ["fsm"] = machine.FsmName,
                    ["state"] = state.Name, ["time"] = state.StateTime, ["delayed"] = CaptureEvents(fsm),
                    ["pending"] = (Field(typeof(Fsm), "switchToState").GetValue(fsm) as FsmState)?.Name,
                    ["started"] = fsm.Started, ["machineFinished"] = fsm.Finished,
                    ["entered"] = (bool)Field(typeof(Fsm), "activeStateEntered").GetValue(fsm),
                    ["elapsedReal"] = Time.realtimeSinceStartup - (float)Field(typeof(FsmState), "<RealStartTime>k__BackingField").GetValue(state),
                    ["finished"] = (bool)Field(typeof(FsmState), "finished").GetValue(state),
                    ["actionIndex"] = (int)Field(typeof(FsmState), "activeActionIndex").GetValue(state),
                    ["active"] = new JArray(active == null ? Array.Empty<int>() : active.Cast<FsmStateAction>().Select(action => Array.IndexOf(actions, action))),
                    ["actions"] = runtime, ["variables"] = vars,
                    ["realClock"] = Time.realtimeSinceStartup, ["fixedCycle"] = CustomPlayerLoop.FixedUpdateCycle });
            }
            probe?.MeasureFirst(root.name, output);
            return output;
        }
        finally { encodedObjects = previousEncoding; }
    }
    internal static void Forget(Transform root)
    {
        animationBindings.Remove(root);
        NativePhysicsSubscriptions.Forget(root);
        NativeComponentCheckpoint.Forget(root);
    }
    internal static bool Restore(Transform root, string data, out string error)
    {
        try
        {
            JArray parsed;
            using (CombatTiming.Measure("NativeFsmCheckpoint.Parse")) parsed = JArray.Parse(data);
            return Restore(root, parsed, out error);
        }
        catch (Newtonsoft.Json.JsonException exception) { error = "Invalid native checkpoint: " + exception.Message; return false; }
    }
    internal static bool Restore(Transform root, JArray data, out string error)
    {
        using var measurement = CombatTiming.Measure("NativeFsmCheckpoint.Restore");
        error = "";
        try
        {
            using var batch = BeginRestoreBatch();
            var objects = restoreContext ??= new RestoreContext();
            NativeChildOwnership.AddAliases(root, objects.Objects);
            var machines = Machines(root).ToArray();
            string originPath = TransformPath.PathOf(root);
            var changes = new List<Action>();
            foreach (var node in data.OfType<JObject>())
            {
                if (node["components"] is JArray components)
                {
                    using (CombatTiming.Measure("NativeFsmCheckpoint.PrepareComponents"))
                        NativeComponentCheckpoint.Prepare(root, components, changes);
                    if (node["physicsCallbacks"] is JArray observers)
                        using (CombatTiming.Measure("NativeFsmCheckpoint.PrepareCallbacks"))
                            NativePhysicsSubscriptions.Prepare(root, machines, observers, (token, type) => Decode(token, type, objects), changes);
                    string presentation = node.Value<string>("presentation") ?? "";
                    changes.Add(() => ReplicaPresentation.For(root).Apply(presentation, true));
                    continue;
                }
                if (node.Value<string>("unavailable") is { } unavailable) throw new InvalidOperationException(unavailable);
                string? relative = node.Value<string>("relative");
                var machine = machines.SingleOrDefault(item => item.FsmName == node.Value<string>("fsm") &&
                    (relative == null ? CombatSceneObjects.PathOf(item.transform) == node.Value<string>("path") :
                     NativeChildOwnership.Relative(root, item.transform) == relative)) ??
                    throw new InvalidOperationException($"Native machine layout mismatch: {node.Value<string>("path")} / {node.Value<string>("fsm")}");
                var fsm = machine.Fsm;
                var state = fsm.States.SingleOrDefault(item => item.Name == node.Value<string>("state")) ?? throw new InvalidOperationException("Native state layout mismatch.");
                var actions = state.Actions;
                var delayed = RestoreEvents(fsm, node["delayed"] as JArray ?? new JArray(), objects);
                var records = (JArray)node["actions"]!;
                if (actions.Length != records.Count) throw new InvalidOperationException("Native action count mismatch.");
                foreach (var variable in fsm.Variables.GetAllNamedVariables())
                    if (node["variables"] is JObject vars && vars.TryGetValue(variable.Name, out var token))
                    {
                        var type = VariableType(variable);
                        if (type == null) continue;
                        var value = Decode(token, type, objects);
                        changes.Add(() => variable.RawValue = value);
                    }
                for (int i = 0; i < actions.Length; i++)
                {
                    var action = actions[i]; var record = records[i];
                    if (record.Value<string>("type") != action.GetType().FullName) throw new InvalidOperationException("Native action schema mismatch.");
                    var fields = (JObject)record["fields"]!;
                    foreach (var (field, key) in Schema(action.GetType()).Fields)
                    {
                        if (!fields.TryGetValue(key, out var token)) continue;
                        if (typeof(NamedVariable).IsAssignableFrom(field.FieldType))
                        {
                            if (PrepareVariableField(action, field, token, objects) is { } restore) changes.Add(restore);
                        }
                        else
                        {
                            object? value;
                            if (field.FieldType == typeof(DelayedEvent) && token.Type != JTokenType.Null)
                            {
                                int delayedIndex = token.Value<int>("delayedIndex");
                                value = delayedIndex >= 0 && delayedIndex < delayed.Count ? delayed[delayedIndex] : null;
                            }
                            else value = Decode(token, field.FieldType, objects);
                            // Verified Wait realTime uses the process-local real clock.
                            if (action.GetType().FullName == "HutongGames.PlayMaker.Actions.Wait" && field.Name == "startTime" && value is float clock)
                                value = clock + Time.realtimeSinceStartup - node.Value<float>("realClock");
                            if (NativePhysicsCallbacks.IsCollisionAction(action.GetType()) &&
                                field.Name is "lastUpdateCycle" or "lastTriggerCycle" && value is int cycle)
                                value = unchecked(cycle + CustomPlayerLoop.FixedUpdateCycle - node.Value<int>("fixedCycle"));
                            var assigned = value; changes.Add(() => field.SetValue(action, assigned));
                        }
                    }
                }
                int[] indices = ((JArray)node["active"]!).Values<int>().ToArray();
                if (indices.Any(index => index < 0 || index >= actions.Length)) throw new InvalidOperationException("Native active-action index mismatch.");
                string? pendingName = node.Value<string>("pending");
                var pendingState = pendingName == null ? null : fsm.States.Single(item => item.Name == pendingName);
                changes.Add(() =>
                {
                    if (fsm.ActiveState is { } prior && prior != state)
                    {
                        Field(typeof(FsmState), "active").SetValue(prior, false);
                        (Field(typeof(FsmState), "activeActions").GetValue(prior) as IList)?.Clear();
                    }
                    foreach (string queue in new[] { "delayedEvents", "updateEvents", "removeEvents" })
                        (Field(typeof(Fsm), queue).GetValue(fsm) as IList)?.Clear();
                    Field(typeof(Fsm), "delayedEvents").SetValue(fsm, delayed);
                    Field(typeof(Fsm), "activeState").SetValue(fsm, state);
                    Field(typeof(Fsm), "activeStateName").SetValue(fsm, state.Name);
                    Field(typeof(Fsm), "activeStateEntered").SetValue(fsm, node.Value<bool>("entered"));
                    Field(typeof(Fsm), "switchToState").SetValue(fsm, pendingState);
                    Field(typeof(Fsm), "<Started>k__BackingField").SetValue(fsm, node.Value<bool>("started"));
                    Field(typeof(Fsm), "<Finished>k__BackingField").SetValue(fsm, node.Value<bool>("machineFinished"));
                    Field(typeof(FsmState), "active").SetValue(state, true);
                    Field(typeof(FsmState), "finished").SetValue(state, node.Value<bool>("finished"));
                    Field(typeof(FsmState), "<StateTime>k__BackingField").SetValue(state, node.Value<float>("time"));
                    Field(typeof(FsmState), "<RealStartTime>k__BackingField").SetValue(state, Time.realtimeSinceStartup - node.Value<float>("elapsedReal"));
                    int index = node.Value<int>("actionIndex");
                    Field(typeof(FsmState), "activeActionIndex").SetValue(state, index);
                    Field(typeof(FsmState), "activeAction").SetValue(state, index >= 0 && index < actions.Length ? actions[index] : null);
                    Field(typeof(FsmState), "activeActions").SetValue(state, indices.Select(index => actions[index]).ToList());
                    (Field(typeof(FsmState), "_finishedActions").GetValue(state) as IList)?.Clear();
                });
            }
            var bindings = new AnimationBindings(root, machines);
            using (CombatTiming.Measure("NativeFsmCheckpoint.Apply"))
                foreach (var change in changes) change();
            animationBindings.Remove(root);
            animationBindings.Add(root, bindings);
            return true;
        }
        catch (Exception exception) { error = exception.Message; return false; }
    }
}
#endif

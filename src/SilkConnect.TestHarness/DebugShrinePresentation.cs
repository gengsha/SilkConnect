#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect;

// Read-only evidence from isolated combat smoke tests. Native simulation, input,
// audio configuration and packet routing are untouched by this observer.
internal sealed class DebugShrinePresentation : IDisposable
{
    private const string Shrine = "Belltown_Shrine";
    private const string Song = "Song_04";
    private readonly string scene;
    private readonly bool verticalWarnings;
    private bool capturedVerticalWarning;
    private const string Spinner = "Spinner Boss";
    private static DebugShrinePresentation? active;
    private static readonly FieldInfo HitLatch = AccessTools.Field(typeof(EnemyHitEffectsRegular), "didFireThisFrame");
    private static readonly Func<AudioClip, bool> CanPlayClip = AccessTools.MethodDelegate<Func<AudioClip, bool>>(
        AccessTools.Method(typeof(AudioEventManager), "CanPlayAudioClip", new[] { typeof(AudioClip) }));
    private readonly Harmony harmony = new("org.silkconnect.testharness.shrine-presentation");
    private readonly JArray events = new();
    private readonly string directory;
    private readonly Dictionary<string, string> lastBellSprites = new(StringComparer.Ordinal);
    private int frames, hitCaptures, staggerCaptures;
    private float nextBells, lastScale = -1;
    private string? pendingFrame;
    private string? stagger;
    private int staggerFrame;
    private readonly float[] output = new float[512];
    private readonly Dictionary<string, int> audioFrames = new(StringComparer.Ordinal);

    internal DebugShrinePresentation(string directory, bool song04 = false, bool verticalWarnings = false)
    {
        this.directory = directory;
        this.verticalWarnings = verticalWarnings;
        scene = song04 ? Song : Shrine;
        Directory.CreateDirectory(directory);
        try
        {
            if (verticalWarnings) return;
            if (scene == Shrine)
            {
                Patch(AccessTools.Method(typeof(EnemyHitEffectsRegular), nameof(EnemyHitEffectsRegular.ReceiveHitEffect),
                    new[] { typeof(HitInstance), typeof(Vector2) }), nameof(Impact));
                Patch(AccessTools.GetDeclaredMethods(typeof(SpriteFlash)).Single(m => m.Name == "Flash" && m.GetParameters().Length == 10), nameof(Flash));
                Patch(AccessTools.Method(typeof(Fsm), "EnterState", new[] { typeof(FsmState) }), nameof(State));
                Patch(AccessTools.Method(typeof(Combat.NativeDeathPresentation), nameof(Combat.NativeDeathPresentation.PlaySpinnerStagger)),
                    nameof(ReplicaFakeStagger));
            }
            else
            {
                Patch(AccessTools.Method(typeof(Combat.NativeDeathPresentation), "EmitLive"), nameof(LiveDeath));
                Patch(AccessTools.Method(typeof(Combat.NativeDeathPresentation), nameof(Combat.NativeDeathPresentation.Play)), nameof(ReplicaDeath));
                var admission = AccessTools.Method(typeof(AudioEventManager), "TryPlayAudioClip",
                    new[] { typeof(AudioClip), typeof(AudioSource), typeof(Vector3) });
                harmony.Patch(admission,
                    prefix: new HarmonyMethod(typeof(DebugShrinePresentation), nameof(BeforeAudioAdmission)),
                    postfix: new HarmonyMethod(typeof(DebugShrinePresentation), nameof(AfterAudioAdmission)));
            }
            foreach (var method in AccessTools.GetDeclaredMethods(typeof(AudioEvent)).Where(method => method.Name == nameof(AudioEvent.SpawnAndPlayOneShot) &&
                method.ReturnType == typeof(AudioSource)))
                Patch(method, nameof(Audio), postfix: true);
            Patch(AccessTools.Method(typeof(CameraShakeManager), "FreezeFrames", new[] { typeof(int) }), nameof(Freeze));
            active = this;
        }
        catch { Dispose(); throw; }
    }

    private void Patch(MethodInfo method, string callback, bool postfix = false)
    {
        var patch = new HarmonyMethod(typeof(DebugShrinePresentation), callback);
        harmony.Patch(method, prefix: postfix ? null : patch, postfix: postfix ? patch : null);
    }

    private static bool InScene => active?.scene == SceneManager.GetActiveScene().name;
    private void Event(string kind, JObject data)
    {
        if (events.Count >= 1400) return;
        data["kind"] = kind;
        data["frame"] = Time.frameCount;
        data["seconds"] = Time.realtimeSinceStartup;
        events.Add(data);
    }

    private static void Impact(EnemyHitEffectsRegular __instance, HitInstance __0)
    {
        if (active == null || !InScene || __instance.name != Spinner) return;
        active.Event("impact", new JObject { ["latched"] = (bool)HitLatch.GetValue(__instance),
            ["source"] = __0.Source?.name, ["effects"] = __0.HitEffectsType.ToString() });
    }

    private static void Flash(SpriteFlash __instance)
    {
        if (active == null || !InScene) return;
        var owner = __instance.transform;
        while (owner != null && owner.name != Spinner) owner = owner.parent;
        if (owner == null || !owner.gameObject.activeInHierarchy) return;
        active.Event("flash", new JObject { ["hp"] = owner.GetComponent<HealthManager>()?.hp });
        if (active.hitCaptures < 12)
            active.pendingFrame = $"hit-{++active.hitCaptures:D2}";
    }

    private static void State(Fsm __instance, FsmState __0)
    {
        if (active == null || !InScene || __instance.Owner == null || __instance.Owner.name != Spinner ||
            __0?.Name is not ("Death Stagger F" or "Death Stagger" or "Final Bind Burst")) return;
        active.Event("state", new JObject { ["state"] = __0.Name });
        if (__0.Name != "Final Bind Burst") active.ArmStagger(__0.Name);
    }

    private void ArmStagger(string state)
    {
        stagger = state.Replace(' ', '-');
        staggerFrame = Time.frameCount;
    }

    private static void Audio(AudioEvent __instance, AudioSource __result)
    {
        if (active == null || !InScene || __instance.Clip == null || __result == null ||
            active.stagger == null || Time.frameCount - active.staggerFrame > 120) return;
        string clip = __instance.Clip.name;
        if (active.audioFrames.TryGetValue(clip, out int frame) && frame == Time.frameCount) return;
        active.audioFrames[clip] = Time.frameCount;
        var position = __result.transform.position;
        active.Event("audio", new JObject { ["clip"] = clip, ["created"] = true, ["isPlaying"] = __result.isPlaying,
            ["listenerVolume"] = AudioListener.volume, ["x"] = position.x, ["y"] = position.y });
    }

    private static void BeforeAudioAdmission(AudioClip __0, out bool? __state)
    {
        __state = null;
        if (active == null || !InScene || active.stagger == null || Time.frameCount - active.staggerFrame > 120 ||
            __0 == null || __0.name != "enemy_death_sword_old") return;
        __state = CanPlayClip(__0);
    }

    private static void AfterAudioAdmission(AudioClip __0, AudioSource __1, Vector3 __2, bool? __state, bool __result)
    {
        if (active == null || __state == null || __result) return;
        var camera = GameCameras.SilentInstance?.mainCamera;
        active.Event("audioDenied", new JObject { ["clip"] = __0.name, ["cooldownAllowed"] = __state.Value,
            ["cameraDistance"] = camera == null ? null : (float?)Vector3.Distance(camera.transform.position, __2),
            ["spatialBlend"] = __1.spatialBlend, ["maxDistance"] = __1.maxDistance });
    }

    private static void Freeze(int __0)
    {
        if (active == null || !InScene) return;
        active.Event("freeze", new JObject { ["frames"] = __0 });
    }

    private static void LiveDeath(EnemyDeathEffects __0) => RecordDeath(__0, replica: false);
    private static void ReplicaDeath(HealthManager __0) => RecordDeath(__0, replica: true);

    private static void RecordDeath(Component target, bool replica)
    {
        if (active == null || !InScene || target == null) return;
        active.Event("deathEffect", new JObject { ["target"] = target.name, ["replica"] = replica });
        active.ArmStagger("Encounter Death");
    }

    private static void ReplicaFakeStagger()
    {
        if (active == null || !InScene) return;
        active.Event("fakeStaggerReplay", new JObject());
        active.ArmStagger("Death Stagger F");
    }

    internal void Tick()
    {
        if (SceneManager.GetActiveScene().name != scene) return;
        if (lastScale != Time.timeScale)
        {
            lastScale = Time.timeScale;
            Event("timeScale", new JObject { ["value"] = lastScale });
        }
        int offset = Time.frameCount - staggerFrame;
        if (stagger != null && AudioListener.volume > 0 && offset is 1 or 3 or 6 or 10)
        {
            AudioListener.GetOutputData(output, 0);
            Event("audioOutput", new JObject { ["stagger"] = stagger, ["peak"] = output.Max(sample => Mathf.Abs(sample)) });
        }
        if (stagger != null && offset is 0 or 1 or 3 or 6 or 10 && staggerCaptures < 16)
            Capture($"{stagger}-{++staggerCaptures:D2}-frame-{offset:D2}");
        else if (pendingFrame != null)
        {
            Capture(pendingFrame);
            pendingFrame = null;
        }
        if (scene != Shrine || Time.unscaledTime < nextBells) return;
        nextBells = Time.unscaledTime + .075f;
        if (verticalWarnings)
        {
            TraceVerticalWarnings();
            return;
        }
        var actors = Combat.WorldCombat.ProbeInventory().OfType<JObject>()
            .Where(item => item.Value<string>("prefab") == "Spinner AtkBell" && item.Value<bool>("active"))
            .ToDictionary(item => item.Value<int>("instance"));
        if (actors.Count == 0) return;
        foreach (var renderer in UnityEngine.Object.FindObjectsByType<SpriteRenderer>(FindObjectsSortMode.None))
        {
            if (renderer.transform.parent is not { } parent || !actors.TryGetValue(parent.gameObject.GetInstanceID(), out var actor)) continue;
            var key = $"{actor["entity"]}/{actor["lifecycle"]}";
            string name = renderer.sprite != null ? renderer.sprite.name : "";
            if (lastBellSprites.TryGetValue(key, out string prior) && prior == name) continue;
            lastBellSprites[key] = name;
            Event("bell", new JObject { ["entity"] = actor["entity"], ["lifecycle"] = actor["lifecycle"],
                ["sprite"] = name, ["scene"] = parent.gameObject.scene.name });
        }
    }

    private void TraceVerticalWarnings()
    {
        var actors = Combat.WorldCombat.ProbeInventory().OfType<JObject>()
            .Where(actor => actor.Value<bool>("active") &&
                actor.Value<string>("prefab") is "Spinner_vertical_slash" or "Spinner_vertical_slash_long_new")
            .ToDictionary(actor => actor.Value<int>("instance"));
        if (actors.Count == 0) return;
        foreach (var renderer in UnityEngine.Object.FindObjectsByType<SpriteRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (renderer.name != "antic_string" || renderer.transform.parent is not { } parent ||
                !actors.TryGetValue(parent.gameObject.GetInstanceID(), out var actor)) continue;
            var animator = parent.GetComponent<Animator>();
            var animation = animator != null && animator.isInitialized ? animator.GetCurrentAnimatorStateInfo(0) : default;
            var bounds = renderer.bounds;
            var sprite = renderer.sprite;
            bool enabled = renderer.enabled && renderer.gameObject.activeInHierarchy;
            bool shown = enabled && !renderer.forceRenderingOff && sprite != null &&
                renderer.color.a > .1f && bounds.size.y > 4f;
            Event("verticalWarning", new JObject
            {
                ["entity"] = actor["entity"], ["lifecycle"] = actor["lifecycle"], ["prefab"] = actor["prefab"],
                ["shown"] = shown, ["cameraVisible"] = renderer.isVisible,
                ["enabled"] = enabled, ["alpha"] = renderer.color.a, ["sprite"] = sprite?.name,
                ["x"] = bounds.center.x, ["y"] = bounds.center.y, ["z"] = bounds.center.z,
                ["width"] = bounds.size.x, ["height"] = bounds.size.y,
                ["state"] = animation.fullPathHash, ["normalizedTime"] = animation.normalizedTime
            });
            if (!capturedVerticalWarning && shown && renderer.isVisible && actor.Value<uint>("lifecycle") > 1)
            {
                capturedVerticalWarning = true;
                Capture("vertical-warning");
            }
        }
    }

    private void Capture(string name)
    {
        if (frames >= 36 || DebugCapture.Render() is not { } bytes) return;
        ++frames;
        string file = Path.Combine(directory, name + ".png");
        File.WriteAllBytes(file, bytes);
        Event("image", new JObject { ["path"] = file });
    }

    internal JObject Report() => new() { ["directory"] = directory, ["events"] = events.DeepClone() };
    public void Dispose()
    {
        if (active == this) active = null;
        harmony.UnpatchSelf();
    }
}
#endif

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine.SceneManagement;
namespace SilkConnect;

// Bounded, opt-in diagnostic for isolated profiles. All patches are removed on
// completion, cancellation, or scene change. This never changes native state.
internal sealed class DebugNativeProfile : IDisposable
{
    private sealed class Sample { internal long Calls, Total, Max; }
    private static DebugNativeProfile? active;
    private readonly Harmony harmony = new("org.silkconnect.debug-native-profile");
    private readonly Dictionary<MethodBase, Sample> samples = new();
    private readonly List<(string Name, string Unit, ProfilerRecorder Recorder)> engine = new();
    private float deadline;
    private readonly Camera[] suspendedCameras;
    private readonly int sceneHandle = SceneManager.GetActiveScene().handle;
    private int firstFrame;
    private float started;
    internal readonly string RequestId;
    internal DebugNativeProfile(string requestId, float seconds, bool suspendRender, bool pluginsOnly)
    {
        if (active != null) throw new InvalidOperationException("A native profile is already active.");
        RequestId = requestId;
        suspendedCameras = suspendRender ? Camera.allCameras.Where(camera => camera.enabled).ToArray() : Array.Empty<Camera>();
        var methods = new HashSet<MethodBase>();
        // Include persistent Hero/Camera/services as well as the active scene.
        // Native callbacks in DontDestroyOnLoad were absent from scene-root scans.
        foreach (var behaviour in Resources.FindObjectsOfTypeAll<MonoBehaviour>().Where(item => item != null && item.gameObject.scene.IsValid()))
        {
            if (behaviour == null) continue;
            var type = behaviour.GetType();
            bool native = type.Assembly == typeof(GameManager).Assembly || type.Assembly == typeof(PlayMakerFSM).Assembly;
            bool plugin = type.Assembly == typeof(TestRuntime).Assembly || type.Assembly.GetName().Name == "SSMP";
            if (pluginsOnly ? !plugin : !native) continue;
            foreach (string name in new[] { "Update", "FixedUpdate", "LateUpdate" })
                if (type.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null) is { IsAbstract: false, ContainsGenericParameters: false } method && method.GetMethodBody() != null)
                    methods.Add(method);
        }
        if (!pluginsOnly)
            foreach (string name in new[] { "Update", "FixedUpdate", "LateUpdate" })
                if (AccessTools.Method(typeof(Fsm), name, Type.EmptyTypes) is { } method) methods.Add(method);
        try
        {
            foreach (var method in methods)
            {
                samples.Add(method, new Sample());
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(DebugNativeProfile), nameof(Begin)),
                    finalizer: new HarmonyMethod(typeof(DebugNativeProfile), nameof(End)));
            }
            var handles = new List<ProfilerRecorderHandle>();
            ProfilerRecorderHandle.GetAvailable(handles);
            foreach (var handle in handles)
            {
                var description = ProfilerRecorderHandle.GetDescription(handle);
                string name = description.Name;
                if (!new[] { "Main Thread", "PlayerLoop", "Physics", "GC.", "WaitFor", "Render Thread", "Behaviour", "FixedUpdate" }.Any(part => name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                if (engine.Count >= 80) break;
                var recorder = new ProfilerRecorder(handle, 64, ProfilerRecorderOptions.Default);
                if (!recorder.Valid) { recorder.Dispose(); continue; }
                recorder.Start(); engine.Add((name, description.UnitType.ToString(), recorder));
            }
            foreach (var camera in suspendedCameras) camera.enabled = false;
            started = Time.realtimeSinceStartup; firstFrame = Time.frameCount;
            deadline = started + Mathf.Clamp(seconds, 1f, 8f);
            active = this;
        }
        catch { Dispose(); throw; }
    }
    private static void Begin(out long __state) => __state = active == null ? 0 : Stopwatch.GetTimestamp();
    private static void End(MethodBase __originalMethod, long __state)
    {
        if (active == null || __state == 0 || !active.samples.TryGetValue(__originalMethod, out var sample)) return;
        long elapsed = Stopwatch.GetTimestamp() - __state;
        sample.Calls++; sample.Total += elapsed; sample.Max = Math.Max(sample.Max, elapsed);
    }
    internal bool Finished => Time.realtimeSinceStartup >= deadline || SceneManager.GetActiveScene().handle != sceneHandle;
    internal JObject Report() => new()
    {
        ["renderSuspended"] = suspendedCameras.Length != 0,
        ["seconds"] = Time.realtimeSinceStartup - started, ["frames"] = Time.frameCount - firstFrame,
        ["scope"] = "Inclusive managed native callbacks across loaded and persistent scenes; engine recorders report their own units and available samples.",
        ["engine"] = new JArray(engine.Select(item =>
        {
            var values = item.Recorder.ToArray();
            return new JObject { ["name"] = item.Name, ["unit"] = item.Unit, ["samples"] = values.Length,
                ["mean"] = values.Length == 0 ? 0 : values.Average(value => (double)value.Value),
                ["max"] = values.Length == 0 ? 0 : values.Max(value => value.Value) };
        })),
        ["callbacks"] = new JArray(samples.OrderByDescending(pair => pair.Value.Total).Take(60).Select(pair => new JObject
        {
            ["method"] = pair.Key.DeclaringType?.FullName + "." + pair.Key.Name,
            ["calls"] = pair.Value.Calls,
            ["totalMs"] = Math.Round(pair.Value.Total * 1000.0 / Stopwatch.Frequency, 3),
            ["maxMs"] = Math.Round(pair.Value.Max * 1000.0 / Stopwatch.Frequency, 3)
        }))
    };
    public void Dispose() { if (ReferenceEquals(active, this)) active = null; harmony.UnpatchSelf(); foreach (var item in engine) item.Recorder.Dispose(); engine.Clear(); foreach (var camera in suspendedCameras) if (camera != null) camera.enabled = true; }
}

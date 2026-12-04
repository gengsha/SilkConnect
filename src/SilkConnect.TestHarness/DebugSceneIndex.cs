#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Newtonsoft.Json.Linq;
using SilkConnect.Combat;
using UnityEngine;

namespace SilkConnect;

// Read-only comparison in a paused main-thread call. It is a diagnostic of
// object-reference equivalence, never evidence of native gameplay completion.
internal static class DebugSceneIndex
{
    internal static JObject Check()
    {
        if (!TestRuntime.IsRoomTest) throw new InvalidOperationException("Scene index checks require an isolated room-test profile.");
        var rows = new JArray();
        var proxyRows = new JArray();
        for (int iteration = 0; iteration < 4; iteration++)
        {
            Dictionary<string, GameObject> baseline = null!, candidate = null!;
            double baselineMs = 0, candidateMs = 0;
            void Original()
            {
                var timer = Stopwatch.StartNew();
                baseline = CombatSceneObjects.Roots().SelectMany(root => root.GetComponentsInChildren<Transform>(true))
                    .GroupBy(item => CombatSceneObjects.PathOf(item)).ToDictionary(group => group.Key, group => group.First().gameObject);
                WorldCombat.AddCheckpointAliases(baseline);
                baselineMs = timer.Elapsed.TotalMilliseconds;
            }
            void Candidate()
            {
                var timer = Stopwatch.StartNew();
                candidate = NativeFsmCheckpoint.BuildSceneIndex();
                candidateMs = timer.Elapsed.TotalMilliseconds;
            }
            if (iteration % 2 == 0) { Original(); Candidate(); } else { Candidate(); Original(); }
            var missing = baseline.Where(pair => !candidate.TryGetValue(pair.Key, out var item) || item != pair.Value).Select(pair => pair.Key).ToArray();
            var extra = candidate.Keys.Where(key => !baseline.ContainsKey(key)).ToArray();
            var proxyTimer = Stopwatch.StartNew();
            var originalProxies = Resources.FindObjectsOfTypeAll<Component>().Where(component => component != null && component.gameObject.scene.IsValid() &&
                component is PlayMakerUnity2DProxy or PlayMakerProxyBase or CustomPlayMakerCollisionStay2D or CustomPlayMakerTriggerStay2D).ToArray();
            double originalProxyMs = proxyTimer.Elapsed.TotalMilliseconds;
            proxyTimer.Restart();
            var candidateProxies = Resources.FindObjectsOfTypeAll<PlayMakerUnity2DProxy>().Cast<Component>()
                .Concat(Resources.FindObjectsOfTypeAll<PlayMakerProxyBase>())
                .Concat(Resources.FindObjectsOfTypeAll<CustomPlayMakerCollisionStay2D>())
                .Concat(Resources.FindObjectsOfTypeAll<CustomPlayMakerTriggerStay2D>())
                .Where(component => component != null && component.gameObject.scene.IsValid()).Distinct().ToArray();
            double candidateProxyMs = proxyTimer.Elapsed.TotalMilliseconds;
            var originalIds = new HashSet<int>(originalProxies.Select(component => component.GetInstanceID()));
            var candidateIds = new HashSet<int>(candidateProxies.Select(component => component.GetInstanceID()));
            proxyRows.Add(new JObject { ["originalMs"] = originalProxyMs, ["candidateMs"] = candidateProxyMs,
                ["originalCount"] = originalProxies.Length, ["candidateCount"] = candidateProxies.Length, ["matched"] = originalIds.SetEquals(candidateIds) });
            rows.Add(new JObject { ["iteration"] = iteration, ["originalMs"] = baselineMs, ["candidateMs"] = candidateMs,
                ["originalCount"] = baseline.Count, ["candidateCount"] = candidate.Count,
                ["missingOrChanged"] = new JArray(missing), ["extra"] = new JArray(extra) });
        }
        return new JObject { ["scope"] = "read-only alternating main-thread index comparison; not gameplay", ["rows"] = rows, ["proxyRows"] = proxyRows,
            ["matched"] = rows.All(row => !row["missingOrChanged"]!.Any() && !row["extra"]!.Any()) && proxyRows.All(row => row.Value<bool>("matched")) };
    }
}
#endif

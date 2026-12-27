#if WITH_SSMP
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SilkConnect.Room;

// The native display event is independent of SilkConnect's map hooks. Sample while
// InControl still holds QuickMap, before the route sends the release edge.
internal sealed class QuickMapProbe : IDisposable
{
    private readonly GameMap map;
    private readonly string directory;
    private readonly PlayMakerFSM control;
    private readonly JArray samples = new();
    private readonly JArray events = new();
    private readonly float start = Time.unscaledTime;
    private bool displayed;
    private int nextSample;
    private string? lastState;
    internal readonly JObject Report;

    internal QuickMapProbe(GameMap map, HeroController hero, string directory)
    {
        if (map == null) throw new InvalidOperationException("QuickMap trace requires a loaded GameMap.");
        this.map = map;
        this.directory = directory;
        Directory.CreateDirectory(directory);
        control = PlayMakerFSM.FindFsmOnGameObject(hero.gameObject, "Map Control");
        if (control == null) throw new InvalidOperationException("Missing Hornet Map Control FSM.");
        Report = new JObject { ["owner"] = hero.name, ["events"] = events, ["samples"] = samples };
        map.UpdateQuickMapDisplay += OnDisplay;
    }

    private int Ms => Mathf.RoundToInt((Time.unscaledTime - start) * 1000);

    private void OnDisplay(bool quick, GlobalEnums.MapZone zone)
    {
        displayed = quick;
        events.Add(new JObject { ["ms"] = Ms, ["quick"] = quick, ["zone"] = zone.ToString() });
    }

    internal void Observe(bool pressed)
    {
        if (map == null || control == null || samples.Count >= 160 || RoomPlugin.Client is not { } client) return;
        int ms = Ms;
        string state = control.ActiveStateName;
        if (ms < nextSample && state == lastState) return;
        nextSample = ms + 120;
        lastState = state;
        var markers = new JArray();
        foreach (var entry in client.TeammateMapEntries())
        {
            var icon = map.transform.Find("SilkConnect Map Marker " + entry.Player);
            markers.Add(new JObject
            {
                ["name"] = entry.Name, ["scene"] = entry.Scene, ["fresh"] = entry.Fresh, ["hasMap"] = entry.HasMap,
                ["id"] = icon != null ? icon.GetInstanceID() : 0,
                ["x"] = entry.MapX, ["y"] = entry.MapY,
                ["active"] = icon != null && icon.gameObject.activeInHierarchy,
                ["visible"] = icon != null && icon.GetComponentsInChildren<Renderer>().Any(r => r.enabled && !r.forceRenderingOff && r.isVisible),
                ["atPeer"] = icon != null && (Vector2)icon.localPosition == new Vector2(entry.MapX, entry.MapY)
            });
        }
        var compass = map.transform.Find("Compass Icon");
        samples.Add(new JObject
        {
            ["ms"] = ms, ["pressed"] = pressed, ["state"] = state, ["native"] = displayed,
            ["compass"] = compass != null ? compass.GetInstanceID() : 0,
            ["open"] = client.MapService?.IsMapOpen, ["count"] = client.MapService?.ActiveMarkerCount, ["markers"] = markers
        });
        if (pressed && ms >= 2300 && Report["shot"] == null)
        {
            var path = Path.Combine(directory, "quick-map-" + Guid.NewGuid().ToString("N") + ".png");
            ScreenCapture.CaptureScreenshot(path);
            Report["shot"] = path;
        }
    }

    public void Dispose()
    {
        if (map != null) map.UpdateQuickMapDisplay -= OnDisplay;
    }
}
#endif

#if WITH_SSMP
// Teammate map marker projection and overlay adapted from HollowConnect v0.3.3
// (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd), src/HollowConnect/MapService.cs
// — GPL-3.0-only, Copyright (c) 2026 HollowConnect contributors.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Room;

internal readonly struct TeammateMapEntry
{
    internal readonly ushort Player;
    internal readonly string Name;
    internal readonly string Scene;
    internal readonly bool Fresh;
    internal readonly bool HasMap;
    internal readonly float MapX;
    internal readonly float MapY;
    internal readonly bool Dead;

    internal TeammateMapEntry(ushort player, string name, string scene, bool fresh,
        bool hasMap, float mapX, float mapY, bool dead) =>
        (Player, Name, Scene, Fresh, HasMap, MapX, MapY, Dead) = (player, name, scene, fresh, hasMap, mapX, mapY, dead);
}

internal sealed class TeammateMapService
{
    private const float LocationCacheSeconds = 1.5f;
    private const float ProjectionInterval = .5f;
    private const float MarkerInterval = .25f;
    private static readonly FieldInfo CurrentSceneField = AccessTools.Field(typeof(GameMap), "currentScene");
    private static readonly FieldInfo CurrentSceneObjField = AccessTools.Field(typeof(GameMap), "currentSceneObj");
    private static readonly FieldInfo CurrentScenePosField = AccessTools.Field(typeof(GameMap), "currentScenePos");
    private static readonly FieldInfo CurrentSceneSizeField = AccessTools.Field(typeof(GameMap), "currentSceneSize");
    private static readonly FieldInfo CompassIconField = AccessTools.Field(typeof(GameMap), "compassIcon");
    private static readonly FieldInfo MapManagerField = AccessTools.Field(typeof(GameMap), "mapManager");
    private static readonly FieldInfo MapCameraField = AccessTools.Field(typeof(InventoryMapManager), "mapCamera");
    private static readonly MethodInfo UpdateCurrentSceneMethod = AccessTools.Method(typeof(GameMap), "UpdateCurrentScene");
    private static readonly MethodInfo GetMapPositionMethod = AccessTools.Method(typeof(GameMap), "GetMapPosition",
        new[] { typeof(Vector2), typeof(GameMapScene), typeof(GameObject), typeof(Vector2), typeof(Vector2) });

    private static TeammateMapService? instance;
    private readonly Dictionary<ushort, GameObject> icons = new();
    private readonly List<ushort> staleKeys = new();
    private readonly HashSet<ushort> seen = new();
    private GameMap? currentMap;
    private Camera? mapCamera;
    private bool open;
    private Vector2 lastLocation;
    private string lastScene = "";
    private int lastMapHandle = int.MinValue;
    private float lastLocationAt = float.NegativeInfinity;
    private float nextProjection, nextMarkers;
    private string projectionScene = "";
    private int projectionMapHandle;
    private bool projectionHasMap;
    private GUIStyle? labelStyle;

    internal bool IsMapOpen => open;
    internal bool LastLocalHasMap { get; private set; }
    internal Vector2 LastLocalMapPos { get; private set; }
    internal int ActiveMarkerCount { get; private set; }

    internal TeammateMapService(Harmony harmony)
    {
        instance = this;
        PatchIfPresent(harmony, AccessTools.Method(typeof(GameMap), "PositionCompassAndCorpse"), nameof(AfterOpen));
        PatchIfPresent(harmony, AccessTools.Method(typeof(GameMap), "WorldMap"), nameof(AfterOpen));
        PatchIfPresent(harmony, AccessTools.Method(typeof(GameMap), "TryOpenQuickMap"), nameof(AfterQuickMap));
        PatchIfPresent(harmony, AccessTools.Method(typeof(GameMap), "CloseQuickMap"), nameof(AfterClose));
        PatchIfPresent(harmony, AccessTools.Method(typeof(GameMap), "DisableAllAreas"), nameof(AfterClose));
    }

    private static void PatchIfPresent(Harmony harmony, MethodInfo? target, string postfixName)
    {
        if (target == null) return;
        harmony.Patch(target, postfix: new HarmonyMethod(typeof(TeammateMapService), postfixName));
    }

    private static void AfterOpen(GameMap __instance) => instance?.MarkOpen(__instance);
    private static void AfterClose(GameMap __instance) => instance?.MarkClosed(__instance);

    private static void AfterQuickMap(GameMap __instance, bool __result)
    {
        // Quick map resets areas, then positions the compass via the NoUpdate path.
        // Only a successful open should undo the reset, including on a repeated press.
        if (__result) instance?.MarkOpen(__instance);
    }

    internal void MarkOpen(GameMap map)
    {
        if (currentMap != map)
        {
            Clear();
            currentMap = map;
        }
        var manager = MapManagerField?.GetValue(map) as InventoryMapManager;
        mapCamera = manager != null ? MapCameraField?.GetValue(manager) as Camera : null;
        open = true;
        nextMarkers = 0;
    }

    internal void MarkClosed(GameMap map)
    {
        if (currentMap != map) return;
        open = false;
        ActiveMarkerCount = 0;
        foreach (var icon in icons.Values)
            if (icon != null && icon.activeSelf) icon.SetActive(false);
    }

    internal static Color PeerColor(ushort id) => Color.HSVToRGB(((id * 0.618034f) + 0.1f) % 1f, 0.65f, 1f);

    internal bool TryLocalMapPosition(out Vector2 location)
    {
        location = Vector2.zero;
        var manager = GameManager.instance;
        var hero = HeroController.instance;
        var map = manager != null ? manager.gameMap : null;
        string scene = SceneManager.GetActiveScene().name;
        if (map == null || manager == null || hero == null || manager.IsInSceneTransition || !hero.isHeroInPosition ||
            UpdateCurrentSceneMethod == null || GetMapPositionMethod == null)
        {
            bool cached = TryCached(map, scene, out location);
            LastLocalHasMap = cached;
            if (cached) LastLocalMapPos = location;
            return cached;
        }

        float now = Time.unscaledTime;
        int mapHandle = map.GetInstanceID();
        if (now < nextProjection && scene == projectionScene && mapHandle == projectionMapHandle)
        {
            LastLocalHasMap = projectionHasMap;
            if (projectionHasMap) location = lastLocation;
            return projectionHasMap;
        }
        projectionScene = scene;
        projectionMapHandle = mapHandle;
        projectionHasMap = false;
        nextProjection = now + ProjectionInterval;
        try
        {
            var sceneObj = CurrentSceneObjField?.GetValue(map) as GameObject;
            if (sceneObj == null || lastScene != scene)
            {
                UpdateCurrentSceneMethod.Invoke(map, null);
                sceneObj = CurrentSceneObjField?.GetValue(map) as GameObject;
            }
            if (sceneObj == null || CurrentSceneField == null || CurrentScenePosField == null || CurrentSceneSizeField == null)
            {
                LastLocalHasMap = false;
                return false;
            }

            var mapScene = CurrentSceneField.GetValue(map);
            var scenePos = (Vector2)CurrentScenePosField.GetValue(map);
            var sceneSize = (Vector2)CurrentSceneSizeField.GetValue(map);
            if (sceneSize.x <= 0.01f || sceneSize.y <= 0.01f)
            {
                LastLocalHasMap = false;
                return false;
            }

            var heroPos = (Vector2)hero.transform.position;
            var projected = (Vector2)GetMapPositionMethod.Invoke(map,
                new object[] { heroPos, mapScene, sceneObj, scenePos, sceneSize });
            if (float.IsNaN(projected.x) || float.IsNaN(projected.y) ||
                float.IsInfinity(projected.x) || float.IsInfinity(projected.y) ||
                projected.x < -900f || projected.y < -900f)
            {
                LastLocalHasMap = false;
                return false;
            }

            location = projected;
            lastLocation = projected;
            lastScene = scene;
            lastMapHandle = mapHandle;
            lastLocationAt = Time.unscaledTime;
            LastLocalHasMap = projectionHasMap = true;
            LastLocalMapPos = projected;
            return true;
        }
        catch
        {
            LastLocalHasMap = false;
            return false;
        }
    }

    private bool TryCached(GameMap? map, string scene, out Vector2 location)
    {
        location = Vector2.zero;
        if (map == null || scene != lastScene || map.GetInstanceID() != lastMapHandle ||
            Time.unscaledTime - lastLocationAt > LocationCacheSeconds) return false;
        location = lastLocation;
        return true;
    }

    internal void Tick(RoomClient client)
    {
        if (!client.IsConnected)
        {
            Clear();
            ActiveMarkerCount = 0;
            return;
        }

        var map = GameManager.instance != null ? GameManager.instance.gameMap : null;
        if (currentMap != map)
        {
            Clear();
            currentMap = map;
            lastScene = "";
            lastMapHandle = int.MinValue;
            lastLocationAt = float.NegativeInfinity;
        }
        if (map == null)
        {
            ActiveMarkerCount = 0;
            return;
        }

        if (!open || Time.unscaledTime < nextMarkers) return;
        nextMarkers = Time.unscaledTime + MarkerInterval;

        var compass = CompassIconField?.GetValue(map) as GameObject;
        seen.Clear();
        int activeCount = 0;
        bool created = false;
        foreach (var entry in client.TeammateMapEntries())
        {
            seen.Add(entry.Player);
            bool valid = entry.Fresh && entry.HasMap && !float.IsNaN(entry.MapX) && !float.IsNaN(entry.MapY);
            if (!icons.TryGetValue(entry.Player, out var icon) || icon == null)
            {
                if (!valid || compass == null || created) continue;
                created = true;
                icon = UnityEngine.Object.Instantiate(compass, map.transform);
                icon.name = "SilkConnect Map Marker " + entry.Player;
                foreach (var fsm in icon.GetComponentsInChildren<PlayMakerFSM>(true))
                {
                    fsm.enabled = false;
                    UnityEngine.Object.Destroy(fsm);
                }
                var tint = PeerColor(entry.Player);
                foreach (var renderer in icon.GetComponentsInChildren<SpriteRenderer>(true)) renderer.color = tint;
                foreach (var sprite in icon.GetComponentsInChildren<tk2dSprite>(true)) sprite.color = tint;
                icons[entry.Player] = icon;
            }
            bool visible = open && valid;
            if (icon.activeSelf != visible) icon.SetActive(visible);
            if (valid)
            {
                float z = compass != null ? compass.transform.localPosition.z - 0.01f : -1.01f;
                var position = new Vector3(entry.MapX, entry.MapY, z);
                if (icon.transform.localPosition != position) icon.transform.localPosition = position;
            }
            if (visible) activeCount++;
        }
        ActiveMarkerCount = activeCount;

        staleKeys.Clear();
        foreach (var id in icons.Keys)
            if (!seen.Contains(id)) staleKeys.Add(id);
        foreach (var id in staleKeys) Remove(id);
    }

    internal void DrawOverlay(RoomClient client)
    {
        if (!open || !client.IsConnected || !client.HasLocalGameplay || Event.current?.type != EventType.Repaint) return;
        var camera = mapCamera;
        if (camera == null) camera = GameCameras.instance != null ? GameCameras.instance.hudCamera ?? GameCameras.instance.mainCamera : Camera.main;
        if (camera == null) return;
        labelStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 15,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter,
            wordWrap = false
        };

        float fallbackRow = 120f;
        foreach (var entry in client.TeammateMapEntries())
        {
            labelStyle.normal.textColor = PeerColor(entry.Player);
            string label = entry.Dead ? entry.Name + " [倒地]" : entry.Name;
            if (entry.Fresh && entry.HasMap && icons.TryGetValue(entry.Player, out var icon) && icon != null && icon.activeInHierarchy)
            {
                // The map camera renders to a texture. Project through its viewport,
                // then place the IMGUI label in window pixels above the marker.
                var anchor = icon.transform.position;
                var renderer = icon.GetComponentInChildren<Renderer>();
                if (renderer != null) anchor.y = renderer.bounds.max.y;
                var pt = camera.WorldToViewportPoint(anchor);
                if (pt.z > 0f && pt.x is >= 0f and <= 1f && pt.y is >= 0f and <= 1f)
                {
                    GUI.Label(new Rect(pt.x * Screen.width - 90f, (1f - pt.y) * Screen.height - 26f, 180f, 26f), label, labelStyle);
                    continue;
                }
            }
            labelStyle.alignment = TextAnchor.MiddleLeft;
            string detail = entry.Fresh && entry.Scene.Length > 0 ? $"{label} · {entry.Scene}" : $"{label} · 定位更新中";
            GUI.Label(new Rect(24f, fallbackRow, 360f, 26f), detail, labelStyle);
            labelStyle.alignment = TextAnchor.MiddleCenter;
            fallbackRow += 26f;
        }
    }

    internal bool HasIconFor(ushort player) => icons.TryGetValue(player, out var icon) && icon != null;
    internal bool IsIconActiveFor(ushort player) => icons.TryGetValue(player, out var icon) && icon != null && icon.activeSelf;

    internal void Clear()
    {
        foreach (var icon in icons.Values)
            if (icon != null) UnityEngine.Object.Destroy(icon);
        icons.Clear();
        mapCamera = null;
        nextProjection = nextMarkers = 0;
        open = false;
        ActiveMarkerCount = 0;
    }

    private void Remove(ushort id)
    {
        if (icons.TryGetValue(id, out var icon) && icon != null) UnityEngine.Object.Destroy(icon);
        icons.Remove(id);
    }
}
#endif

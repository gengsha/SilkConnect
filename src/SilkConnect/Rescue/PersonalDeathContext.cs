#if WITH_SSMP
// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// HollowConnect/PersonalDeath.cs.
// Adapted for Hollow Knight: Silksong:
// Preserves each player's own native respawn bench, temp respawn, and dream return fields,
// and executes the original HeroController.Die(nonLethal, deathTypes) coroutine on HeroController.

using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace SilkConnect.Rescue;

internal sealed class PersonalDeathContext
{
    // DeathTypes is non-public in the game assembly. Use its boxed values for Harmony and reflection.
    private static readonly Type? DeathTypes = typeof(HeroController).GetNestedType("DeathTypes", BindingFlags.NonPublic);
    private static readonly object? NormalDeath = DeathTypes?.GetField("Normal")?.GetValue(null);
    private static readonly object? FrostDeath = DeathTypes?.GetField("Frost")?.GetValue(null);
    private static readonly object? SaltDeath = DeathTypes?.GetField("Salt")?.GetValue(null);
    internal static readonly MethodInfo? DieMethod = DeathTypes != null && NormalDeath != null && FrostDeath != null
        ? AccessTools.Method(typeof(HeroController), "Die", new[] { typeof(bool), DeathTypes })
        : null;

    internal static bool IsNormalOrFrost(object deathType) => Equals(deathType, NormalDeath) || IsFrost(deathType);
    internal static bool IsFrost(object deathType) => Equals(deathType, FrostDeath);
    internal static bool IsSalt(object deathType) => SaltDeath != null && Equals(deathType, SaltDeath);

    private readonly HeroController hero;
    private readonly PlayerData? player;
    private readonly int slot;
    private readonly bool nonLethal;
    private readonly bool frostDeath;
    private readonly Action<bool> setBypass;
    private readonly string benchScene;
    private readonly string benchMarker;
    private readonly int benchType;
    private readonly string tempScene;
    private readonly string tempMarker;
    private readonly int tempType;
    private readonly string dreamScene;
    private readonly string bossGate;

    internal string Destination { get; }
    internal string Marker { get; }
    internal int RespawnType { get; }
    internal int OriginHandle { get; }
    internal Vector3 Position { get; }
    internal bool Started { get; private set; }

    internal PersonalDeathContext(HeroController hero, bool nonLethal, bool frostDeath, Action<bool> setBypass)
    {
        this.hero = hero;
        this.nonLethal = nonLethal;
        this.frostDeath = frostDeath;
        this.setBypass = setBypass;

        var pd = player = PlayerData.instance;
        slot = GameManager.UnsafeInstance?.profileID ?? 0;
        benchScene = pd?.respawnScene ?? "";
        benchMarker = pd?.respawnMarkerName ?? "";
        benchType = pd?.respawnType ?? 0;
        tempScene = pd?.tempRespawnScene ?? "";
        tempMarker = pd?.tempRespawnMarker ?? "";
        tempType = pd?.tempRespawnType ?? 0;
        dreamScene = pd?.dreamReturnScene ?? "";
        bossGate = pd?.bossReturnEntryGate ?? "";

        bool memory = GameManager.instance != null && GameManager.instance.IsMemoryScene();
        if (memory && !string.IsNullOrEmpty(dreamScene))
        {
            Destination = dreamScene;
            Marker = "door_dreamReturn";
            RespawnType = 2;
        }
        else if (!string.IsNullOrEmpty(tempScene))
        {
            Destination = tempScene;
            Marker = tempMarker;
            RespawnType = tempType;
        }
        else
        {
            Destination = benchScene;
            Marker = benchMarker;
            RespawnType = benchType;
        }

        Position = hero.transform.position;
        OriginHandle = UnitySceneManager.GetActiveScene().handle;
    }

    private bool SameSave => ReferenceEquals(player, PlayerData.instance) &&
        GameManager.UnsafeInstance is { } game && game.profileID == slot &&
        game.GameState is not (GlobalEnums.GameState.MAIN_MENU or GlobalEnums.GameState.INACTIVE);

    internal bool IsPending => Started && SameSave && !Arrived;

    internal void Start()
    {
        if (Started || hero == null || !SameSave) return;
        Started = true;

        if (PlayerData.instance is { } pd)
        {
            pd.respawnScene = benchScene;
            pd.respawnMarkerName = benchMarker;
            pd.respawnType = benchType;
            pd.tempRespawnScene = tempScene;
            pd.tempRespawnMarker = tempMarker;
            pd.tempRespawnType = tempType;
            pd.dreamReturnScene = dreamScene;
            pd.bossReturnEntryGate = bossGate;
            pd.health = 0;
            pd.healthBlue = 0;
        }

        hero.transform.position = Position;
        hero.cState.dead = false;

        if (DieMethod == null)
        {
            GameManager.instance?.ReadyForRespawn(false);
            return;
        }

        setBypass(true);
        try
        {
            if (DieMethod.Invoke(hero, new object?[] { nonLethal, frostDeath ? FrostDeath : NormalDeath }) is IEnumerator routine)
                hero.StartCoroutine(routine);
        }
        finally
        {
            setBypass(false);
        }
    }

    internal bool Arrived
    {
        get
        {
            if (!Started) return false;
            var activeScene = UnitySceneManager.GetActiveScene();
            if (activeScene.handle == OriginHandle) return false;
            string baseName = GameManager.GetBaseSceneName(activeScene.name);
            if (Destination.Length != 0 && baseName != Destination && activeScene.name != Destination) return false;

            var gm = GameManager.instance;
            var currentHero = HeroController.instance;
            var cam = GameCameras.instance?.cameraController;
            return gm != null && !gm.IsInSceneTransition && !gm.RespawningHero &&
                gm.HasFinishedEnteringScene && gm.GameState == GlobalEnums.GameState.PLAYING &&
                currentHero != null && currentHero.isHeroInPosition && !currentHero.cState.dead &&
                cam != null && cam.mode != CameraController.CameraMode.FROZEN;
        }
    }
}
#endif

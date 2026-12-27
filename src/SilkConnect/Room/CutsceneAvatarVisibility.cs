#if WITH_SSMP
using System.Collections.Generic;
using SilkConnect.Combat;
using SilkConnect.Rescue;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Room;

// Presentation only. Keep the SSMP container, transforms and combat callbacks alive.
internal sealed class CutsceneAvatarVisibility
{
    private readonly Dictionary<ushort, RescueVisualHide> hidden = new();
    private readonly List<ushort> stale = new();
    private HeroController? cachedHero;
    private Transform? cachedToolHornet;
    private bool toolHornetResolved;
    private int sceneHandle, visit;

    internal void Tick(RoomClient? room)
    {
        var game = GameManager.UnsafeInstance;
        var hero = HeroController.UnsafeInstance;
        if (room == null || !room.IsConnected || room.Api?.ClientManager is not { } manager ||
            game == null || game.IsInSceneTransition || hero == null || hero.cState == null)
        {
            Restore();
            return;
        }
        var scene = SceneManager.GetActiveScene();
        if (scene.handle != sceneHandle || room.CurrentVisit != visit)
        {
            Restore();
            sceneHandle = scene.handle;
            visit = room.CurrentVisit;
            toolHornetResolved = false;
        }
        bool unavailable = hero.cState.dead || hero.cState.hazardDeath || hero.cState.hazardRespawning ||
            RescueClient.IsLocalHeroUnavailableForDeathCocoon || Spectate.SpectateRuntime.IsActive;
        bool pauseLocked = PlayerData.instance != null && PlayerData.instance.disablePause;
        bool authored = (scene.name == SilkMotherIntro.Scene && SilkMotherPresentation.InAftermath) ||
            (scene.name == BossOutcomeRules.PhantomScene && BossOutcomeSync.InPhantomFinale && pauseLocked);
        bool usingToolActor = IsToolActorActive(hero);
        if (!CutsceneVisibilityRules.ShouldHide(unavailable, authored, game.GameState == GlobalEnums.GameState.CUTSCENE,
            hero.cState.isInCutsceneMovement, hero.controlReqlinquished, pauseLocked,
            hero.controlReqlinquished && !hero.IsRendererEnabled, usingToolActor))
        {
            Restore();
            return;
        }

        stale.Clear();
        foreach (var id in hidden.Keys) stale.Add(id);
        foreach (var player in manager.Players)
        {
            if (!player.IsInLocalScene || player.PlayerContainer is not { } avatar || avatar == null) continue;
            stale.Remove(player.Id);
            if (!hidden.TryGetValue(player.Id, out var hide)) hidden[player.Id] = hide = new RescueVisualHide();
            hide.Hide(avatar);
            hide.Apply();
        }
        foreach (var id in stale)
            if (hidden.Remove(id, out var hide)) hide.Restore();
    }

    internal void Restore()
    {
        if (hidden.Count == 0) return;
        foreach (var hide in hidden.Values) hide.Restore();
        hidden.Clear();
    }

    private bool IsToolActorActive(HeroController hero)
    {
        if (hero.cState.lineCasterActive) return true;
        if (!ReferenceEquals(cachedHero, hero) || (!toolHornetResolved && cachedToolHornet == null))
        {
            cachedHero = hero;
            cachedToolHornet = hero.transform.Find("Tool Effects/Tool Hornet");
            toolHornetResolved = true;
        }
        return cachedToolHornet != null && cachedToolHornet.gameObject.activeInHierarchy;
    }
}
#endif

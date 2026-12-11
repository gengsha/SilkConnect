#if WITH_SSMP
using System;
using UnityEngine;

namespace SilkConnect.Combat;

internal static class CarmelitaPresentation
{
    internal const string Scene = "Memory_Ant_Queen";
    internal const ushort Encounter = 131;
    internal const string BossPath = "Boss Scene[0]/Hunter Queen Boss[0]";
    private const string IntroSingerName = "Audio Loop Carmelita Singing";
    private const string ChallengePath = "Boss Scene[0]/Challenge Region[0]";

    internal static bool OwnsChallenge(string scene, string path) => scene == Scene &&
        (path == ChallengePath || path.StartsWith(ChallengePath + "/", StringComparison.Ordinal));

    internal static bool IsBoss(Transform actor) => actor.gameObject.scene.name == Scene &&
        actor.name == "Hunter Queen Boss" && actor.parent != null && actor.parent.parent == null && actor.parent.name == "Boss Scene";

    internal static void ReplayOpeningRoar(Action<string>? log) =>
        EndIntroSinging(GameObject.Find("/Boss Scene")?.transform, log);

    private static void EndIntroSinging(Transform? bossScene, Action<string>? log)
    {
        var singer = bossScene?.Find(IntroSingerName);
        if (singer == null || !singer.gameObject.activeInHierarchy) return;
        foreach (var machine in singer.GetComponents<PlayMakerFSM>())
        {
            if (!machine.isActiveAndEnabled || machine.FsmName != "Control" ||
                machine.ActiveStateName != "State 1") continue;
            // Battle Roar Antic sends this event to fade and retire the scene-local singing loop.
            machine.SendEvent("INTRO SING END");
            if (TestRuntime.IsRoomTest) log?.Invoke($"[carmelita] guest intro singing end state={machine.ActiveStateName}");
            break;
        }
    }

    internal static bool FinishLocalChallenge(BattleScene battle, HeroController hero, Action<string> log)
    {
        var bossScene = battle.transform.parent;
        var challenge = bossScene.Find("Challenge Region");
        if (challenge == null) return false;
        // The same camera is activated by the authoritative boss's Battle Roar before wave one.
        bossScene.Find("CamLock Boss")?.gameObject.SetActive(true);
        // The transient opening roar is absent for guests joining a fight already in progress.
        EndIntroSinging(bossScene, log);
        var animator = hero.GetComponent<tk2dSpriteAnimator>();
        if (hero.controlReqlinquished && animator != null && animator.CurrentClip?.name is ("Taunt Back" or "Taunt Straight Back"))
        {
            // The replicated boss never runs its opening roar, which replaces the local challenge pose.
            if (PlayerData.instance is { } data) data.disablePause = false;
            hero.RegainControl();
            hero.GetComponent<HeroAnimationController>()?.StartControlToIdle();
            if (TestRuntime.IsRoomTest) log("[carmelita] guest challenge control restored");
        }
        BossStageSync.DisableChallengeRegion(challenge);
        return true;
    }
}
#endif

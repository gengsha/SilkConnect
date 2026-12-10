#if WITH_SSMP
using System;
using HutongGames.PlayMaker;
using UnityEngine;

namespace SilkConnect.Combat;

internal static class SilkMotherIntro
{
    internal const string Scene = "Cradle_03";
    private const string Root = "Boss Scene[0]/";
    private const string IntroPath = Root + "Intro Sequence[0]";
    internal const string ChallengePath = IntroPath + "/Challenge Region[0]";
    internal const string TitlePath = Root + "Boss Title[0]";
    private const string CocoonPath = Root + "silk_cocoon_core[0]";

    private static PlayMakerFSM? challenge, intro, title;
    private static Transform? root;
    private static bool titleStarted, finished;

    // These objects run the local player's cutscene and title. Mirroring a collider or
    // active flag here can interrupt the event that hands control back to Hornet.
    internal static bool OwnsPresentation(string scene, string path) => scene == Scene &&
        (InSubtree(path, IntroPath) || InSubtree(path, TitlePath) || InSubtree(path, CocoonPath));

    private static bool InSubtree(string path, string parent) => path == parent ||
        path.StartsWith(parent + "/", StringComparison.Ordinal);

    internal static void ObserveStateEntry(Fsm machine, FsmState state)
    {
        if (machine.Owner is not PlayMakerFSM owner || owner.gameObject.scene.name != Scene) return;
        if (state.Name == "Challenge Cam" && owner.FsmName == "First Challenge" &&
            CombatSceneObjects.PathOf(owner.transform) == IntroPath)
            NativeStageSync.Publish(Scene, 0, ChallengePath, true);
        else if (state.Name == "Title Up" && owner.FsmName == "Control" &&
            CombatSceneObjects.PathOf(owner.transform) == Root + "Silk Boss[0]")
            NativeStageSync.Publish(Scene, 0, TitlePath, true);
    }

    internal static void Receive(string path, Transform target)
    {
        if (finished) return;
        if (path == ChallengePath)
        {
            root = target.parent.parent;
            challenge = FindMachine(target, "Challenge");
            intro = FindMachine(target.parent, "First Challenge");
        }
        else if (path == TitlePath)
            title = FindMachine(target, "Title Control");
    }

    internal static void Tick()
    {
        if (finished || intro == null || HeroController.UnsafeInstance is not { } hero || hero.cState.dead) return;
        if (intro.ActiveStateName == "Idle" && challenge != null && challenge.ActiveStateName == "In Region" && hero.CanInteract())
            challenge.SendEvent("SPECIAL CHALLENGE");

        if (title == null || intro.ActiveStateName is not ("Silk Enter" or "Quick Start")) return;
        if (!titleStarted && title.ActiveStateName == "Idle")
        {
            titleStarted = true;
            title.SendEvent("TITLE UP");
        }
        if (titleStarted && title.ActiveStateName == "Title Down") Finish();
    }

    internal static void EndFight()
    {
        if (!finished && intro != null && intro.ActiveStateName is not ("Init" or "Idle")) Finish();
        finished = true;
    }

    private static void Finish()
    {
        finished = true;
        // The replicated Boss never runs Control/Begin. Do its local camera,
        // HUD and player handoff after this player's native title sequence.
        if (root != null)
        {
            root.Find("CamLock Battle")?.gameObject.SetActive(true);
            root.Find("CamLock Intro")?.gameObject.SetActive(false);
            root.Find("CamLock IntroCocoon")?.gameObject.SetActive(false);
        }
        if (PlayerData.instance is { } data) data.disablePause = false;
        GameCameras.instance?.hudCanvasSlideOut?.SendEvent("IN");
        if (HeroController.UnsafeInstance is { } hero && !hero.cState.dead && hero.controlReqlinquished)
        {
            hero.RegainControl();
            hero.GetComponent<HeroAnimationController>()?.StartControlToIdle();
        }
    }

    private static PlayMakerFSM? FindMachine(Transform node, string name)
    {
        foreach (var machine in node.GetComponents<PlayMakerFSM>())
            if (machine.FsmName == name) return machine;
        return null;
    }

    internal static void Reset()
    {
        challenge = intro = title = null;
        root = null;
        titleStarted = finished = false;
    }
}
#endif

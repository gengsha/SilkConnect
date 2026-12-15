#if WITH_SSMP
using System;
using HutongGames.PlayMaker.Actions;
using SilkConnect.Rescue;
using UnityEngine;

namespace SilkConnect.Combat;

internal sealed class BarnacleGrab
{
    private const string LethalState = "Kill Hornet";
    private PlayMakerFSM? pendingReset;

    internal void BeforeChomp(CallMethodProper action, Action<string> log)
    {
        if (action.State?.Name != LethalState || action.methodName?.Value != nameof(HeroController.TakeChompDamage) ||
            action.Owner == null || !LocalTraversalRules.IsBarnacle(action.Owner.name) ||
            HeroController.UnsafeInstance is not { } hero || hero == null || hero.cState.dead ||
            RescuePlugin.Client is { Down: true } || action.Fsm.GetOwnerDefaultTarget(action.gameObject) != hero.gameObject)
            return;

        var control = Array.Find(action.Owner.GetComponents<PlayMakerFSM>(), f => f.Fsm == action.Fsm && f.FsmName == "Control");
        var wound = Array.Find(hero.GetComponents<PlayMakerFSM>(), f => f.ActiveStateName == "Hero Grab" &&
            f.Fsm.GetState("Hero Grab Release Soft") != null);
        if (control == null || wound == null) return;

        // Release before the original bite can enter native death or co-op rescue.
        // Stop the release animation from regaining control later, after rescue takes over.
        wound.SetState("Hero Grab Release Soft");
        wound.SetState("Idle");
        hero.SetHeroParent(null);
        hero.AffectedByGravity(true);
        hero.RegainControl();
        hero.StartAnimationControl();
        GameCameras.instance?.cameraTarget?.StopCamRising();
        if (control.FsmVariables.FindFsmGameObject("Hornet Dummy")?.Value is { } dummy && dummy != null)
            dummy.SetActive(false);
        if (hero.TryGetComponent(out Rigidbody2D body)) body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();

        // If there's no nearby floor, the death/rescue flow still owns the safe-anchor search and return.
        var landing = RescuePlugin.Client?.FindSafeTeleportLanding(hero, hero.transform.position);
        if (landing is { } position)
        {
            hero.transform.position = position;
            Physics2D.SyncTransforms();
        }

        // Let the original bite and animation finish entering the state before resetting the tendril.
        pendingReset = control;
        log($"[world-combat] barnacle.release enemy={control.name} landed={landing.HasValue} invincible={PlayerData.instance.isInvincible}");
    }

    internal void FinishChomp()
    {
        var control = pendingReset;
        pendingReset = null;
        if (control != null && control.isActiveAndEnabled && control.ActiveStateName == LethalState)
            control.SetState("Set Can Damage");
    }
}
#endif

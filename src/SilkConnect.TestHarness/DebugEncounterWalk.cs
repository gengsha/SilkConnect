using System;
using System.Globalization;
using HarmonyLib;
using InControl;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect;

// A disposable native movement-input driver for the hidden isolated client.
internal sealed class DebugEncounterWalk : IDisposable
{
    private static DebugEncounterWalk? active;
    private readonly HeroController hero;
    private readonly float targetX;
    private readonly bool eastExit, jumpAtLedges;
    private readonly string scene;
    private float lastProgressX, stallSince;
    private readonly PlayerAction? jump;
    private readonly float deadline = Time.realtimeSinceStartup + 12f;
    private readonly Action<string> log;
    private readonly Harmony harmony = new("org.silkconnect.debug-encounter-walk");
    private bool reached;
    private bool pulseJump, readingInput;
    private int jumpStage;
    private float holdUntil, nextExitSample;

    internal bool Finished => reached || Time.realtimeSinceStartup >= deadline || hero == null ||
        hero.cState.dead || SceneManager.GetActiveScene().name != scene;

    internal DebugEncounterWalk(HeroController hero, string argument, Action<string> log,
        bool eastExit = false, bool jumpAtLedges = false)
    {
        scene = SceneManager.GetActiveScene().name;
        if (!TestRuntime.IsRoomTest || Combat.EncounterCatalog.ForScene(scene).Length == 0 ||
            !float.TryParse(argument, NumberStyles.Float, CultureInfo.InvariantCulture, out targetX) ||
            !(targetX is >= 0 and <= 2000) || eastExit && (scene != "Song_04" || targetX != 143))
            throw new ArgumentException("Walking requires an isolated encounter and a finite target x.");
        this.hero = hero;
        this.log = log;
        this.eastExit = eastExit;
        this.jumpAtLedges = jumpAtLedges;
        lastProgressX = hero.transform.position.x;
        stallSince = Time.time;
        try
        {
            harmony.Patch(AccessTools.Method(typeof(HeroController), nameof(HeroController.DoMovement)),
                prefix: new HarmonyMethod(typeof(DebugEncounterWalk), nameof(Movement)));
            if (eastExit || jumpAtLedges)
            {
                jump = InputHandler.Instance.inputActions.Jump;
                var control = typeof(OneAxisInputControl);
                harmony.Patch(AccessTools.PropertyGetter(control, nameof(OneAxisInputControl.WasPressed)),
                    postfix: new HarmonyMethod(typeof(DebugEncounterWalk), nameof(JumpPressed)));
                harmony.Patch(AccessTools.PropertyGetter(control, nameof(OneAxisInputControl.IsPressed)),
                    postfix: new HarmonyMethod(typeof(DebugEncounterWalk), nameof(JumpHeld)));
                harmony.Patch(AccessTools.Method(typeof(HeroController), "LookForQueueInput"),
                    prefix: new HarmonyMethod(typeof(DebugEncounterWalk), nameof(BeginInput)),
                    finalizer: new HarmonyMethod(typeof(DebugEncounterWalk), nameof(EndInput)));
            }
            active = this;
        }
        catch
        {
            harmony.UnpatchSelf();
            throw;
        }
        log(FormattableString.Invariant($"target={targetX} start={hero.transform.position}"));
    }

    private static void Movement(HeroController __instance)
    {
        if (active is not { Finished: false } walk || !ReferenceEquals(walk.hero, __instance)) return;
        float delta = walk.targetX - __instance.transform.position.x;
        if (walk.eastExit)
        {
            __instance.move_input = 1f;
            return;
        }
        walk.reached = Mathf.Abs(delta) <= .55f;
        __instance.move_input = walk.reached ? 0f : Mathf.Sign(delta);
    }

    private static void BeginInput(HeroController __instance)
    {
        if (active is not { Finished: false } walk || !ReferenceEquals(walk.hero, __instance)) return;
        walk.readingInput = true;
        if (!__instance.CanInput() || __instance.IsInputBlocked()) return;
        var position = __instance.transform.position;
        if (walk.jumpAtLedges)
        {
            if (Mathf.Abs(position.x - walk.lastProgressX) > .25f)
            {
                walk.lastProgressX = position.x;
                walk.stallSince = Time.time;
            }
            else if (Time.time >= walk.stallSince + .22f && __instance.CanJump())
            {
                walk.stallSince = Time.time;
                walk.QueueJump(.20f);
            }
            return;
        }
        // Clear the two low ledges, then gain height before reaching the lip of the roof at x=135.5.
        if (walk.jumpStage == 0 && position.x >= 99.4f && __instance.CanJump()) walk.QueueJump(.10f);
        else if (walk.jumpStage == 1 && position.x >= 109.4f && __instance.CanJump()) walk.QueueJump(.10f);
        else if (walk.jumpStage == 2 && position.x >= 132.5f && __instance.CanJump()) walk.QueueJump(.23f);
        else if (walk.jumpStage == 3 && position.x >= 134.0f && position.y >= 6.2f &&
            !__instance.cState.onGround && __instance.CanDoubleJump(true)) walk.QueueJump(.30f);
        if (position.x >= 132f && walk.nextExitSample <= Time.time && Time.time < walk.holdUntil + .8f)
        {
            walk.nextExitSample = Time.time + .10f;
            walk.log($"exitPosition={position} grounded={__instance.cState.onGround}");
        }
    }

    private void QueueJump(float hold)
    {
        jumpStage++;
        pulseJump = true;
        holdUntil = Time.time + hold;
        log($"jump={jumpStage} position={hero.transform.position}");
    }

    private static void EndInput()
    {
        if (active is not { } walk) return;
        walk.readingInput = false;
        walk.pulseJump = false;
    }

    private static void JumpPressed(OneAxisInputControl __instance, ref bool __result)
    {
        if (active is not { readingInput: true, pulseJump: true } walk || !ReferenceEquals(__instance, walk.jump)) return;
        walk.pulseJump = false;
        __result = true;
    }

    private static void JumpHeld(OneAxisInputControl __instance, ref bool __result)
    {
        if (active is { } walk && ReferenceEquals(__instance, walk.jump) && Time.time < walk.holdUntil) __result = true;
    }

    public void Dispose()
    {
        if (ReferenceEquals(active, this)) active = null;
        harmony.UnpatchSelf();
        if (hero != null) log($"reached={reached} end={hero.transform.position}");
    }
}

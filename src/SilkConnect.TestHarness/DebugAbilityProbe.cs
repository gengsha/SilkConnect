using System;
using HarmonyLib;
using InControl;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SilkConnect;

internal sealed class DebugAbilityProbe : IDisposable
{
    private const string PatchId = "io.github.silkconnect.debug-ability-probe";
    private static DebugAbilityProbe? active;
    private PlayerAction? injectedAction;
    private bool readingHeroInput;
    private bool holdJump;
    private readonly HeroController hero;
    private readonly HeroActions actions;
    private readonly Harmony harmony = new(PatchId);
    private readonly float deadline = Time.realtimeSinceStartup + 6f;
    private int stage;
    private int doubleJumps;
    private int inputPulses;
    private float maxJumpHeight;
    private float jumpStartY;
    private string? initialClawlineState;
    private string? activatedClawlineState;
    private Vector3 clawlineStart;
    private float stageTime;

    internal DebugAbilityProbe(HeroController hero)
    {
        this.hero = hero;
        if (!PlayerData.instance.hasDoubleJump || !hero.HasHarpoonDash() || PlayerData.instance.infiniteAirJump)
            throw new ArgumentException("Enable Faydown Cloak and Clawline, and disable infiniteJump before probing.");
        actions = InputHandler.Instance.inputActions;
        try
        {
            var inputType = typeof(OneAxisInputControl);
            harmony.Patch(AccessTools.PropertyGetter(inputType, nameof(OneAxisInputControl.WasPressed)),
                postfix: new HarmonyMethod(typeof(DebugAbilityProbe), nameof(Pressed)));
            harmony.Patch(AccessTools.PropertyGetter(inputType, nameof(OneAxisInputControl.IsPressed)),
                postfix: new HarmonyMethod(typeof(DebugAbilityProbe), nameof(Held)));
            harmony.Patch(AccessTools.Method(typeof(HeroController), "LookForQueueInput"),
                prefix: new HarmonyMethod(typeof(DebugAbilityProbe), nameof(BeginInput)),
                finalizer: new HarmonyMethod(typeof(DebugAbilityProbe), nameof(EndInput)));
            hero.OnDoubleJumped += OnDoubleJump;
            active = this;
        }
        catch
        {
            harmony.UnpatchSelf();
            throw;
        }
    }

    private static void BeginInput(HeroController __instance)
    {
        if (active is { } probe && ReferenceEquals(__instance, probe.hero))
        {
            probe.readingHeroInput = true;
            probe.QueueInput();
        }
    }

    private static void EndInput()
    {
        if (active is { } probe)
        {
            probe.readingHeroInput = false;
            probe.injectedAction = null;
        }
    }

    private static void Pressed(OneAxisInputControl __instance, ref bool __result)
    {
        if (active is not { readingHeroInput: true } probe || !ReferenceEquals(__instance, probe.injectedAction)) return;
        probe.injectedAction = null;
        probe.inputPulses++;
        __result = true;
    }

    private static void Held(OneAxisInputControl __instance, ref bool __result)
    {
        if (active is { holdJump: true } probe && ReferenceEquals(__instance, probe.actions.Jump)) __result = true;
    }

    private void OnDoubleJump() => doubleJumps++;

    private void QueueInput()
    {
        if (Time.realtimeSinceStartup >= deadline || hero.cState.dead || !hero.CanInput() || hero.IsInputBlocked()) return;
        float now = Time.time;
        if (stage == 2 && doubleJumps == 0 && now - stageTime > 0.15f)
            stage = hero.cState.onGround ? 0 : 1;

        switch (stage)
        {
            case 0 when hero.cState.onGround && hero.CanJump():
                jumpStartY = hero.transform.position.y;
                holdJump = true;
                injectedAction = actions.Jump;
                stageTime = now;
                stage = 1;
                break;
            case 1 when now - stageTime >= 0.08f:
                holdJump = false;
                maxJumpHeight = Mathf.Max(maxJumpHeight, hero.transform.position.y - jumpStartY);
                if (!hero.cState.onGround && !hero.CanJump() && hero.CanDoubleJump(true))
                {
                    injectedAction = actions.Jump;
                    stageTime = now;
                    stage = 2;
                }
                else if (hero.cState.onGround && now - stageTime > 0.2f)
                    stage = 0;
                break;
            case 2 when doubleJumps > 0 && hero.cState.onGround && hero.CanHarpoonDash():
                initialClawlineState = hero.harpoonDashFSM.ActiveStateName;
                clawlineStart = hero.transform.position;
                injectedAction = actions.SuperDash;
                stage = 3;
                break;
        }
    }

    internal bool Update(out JObject? report)
    {
        report = null;
        float now = Time.realtimeSinceStartup;
        if (now >= deadline || hero == null || hero.cState.dead)
        {
            report = Report(false, "Timed out or the hero died. Choose a room with safe ground and overhead space.");
            return true;
        }
        if (stage == 3)
        {
            string state = hero.harpoonDashFSM.ActiveStateName;
            if (state == "Dash") activatedClawlineState = state;
            if (activatedClawlineState != null && Mathf.Abs(hero.transform.position.x - clawlineStart.x) > 0.3f)
            {
                report = Report(true, null);
                return true;
            }
        }
        return false;
    }

    private JObject Report(bool passed, string? error) => new()
    {
        ["passed"] = passed,
        ["doubleJumpEvents"] = doubleJumps,
        ["inputPulses"] = inputPulses,
        ["maxJumpHeight"] = maxJumpHeight,
        ["clawlineBefore"] = initialClawlineState,
        ["clawlineActivated"] = activatedClawlineState,
        ["clawlineDeltaX"] = hero != null && stage == 3 ? hero.transform.position.x - clawlineStart.x : 0,
        ["stage"] = stage,
        ["error"] = error
    };

    public void Dispose()
    {
        if (ReferenceEquals(active, this)) active = null;
        injectedAction = null;
        holdJump = false;
        readingHeroInput = false;
        if (hero != null) hero.OnDoubleJumped -= OnDoubleJump;
        harmony.UnpatchSelf();
    }
}

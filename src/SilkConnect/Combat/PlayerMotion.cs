#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SilkConnect.Room;
using SilkConnect.Visuals;
using SSMP.Api.Client;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;
namespace SilkConnect.Combat;

// HC v0.3.3 PlayerManager / PositionInterpolation design adaptation.
// ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd; original HC authors.
// SPDX-License-Identifier: GPL-3.0-only
// Replace the actual SSMP player write path, not the unused helper in its tree.
internal static class PlayerMotion
{
    private static int localVisit;
    private static RoomClient? localRoom;
    private static ulong localConnection;
    private static uint audienceRevision;
    private static readonly PresentationCadence<(tk2dSpriteAnimator Animator, tk2dSpriteAnimationClip? Clip, uint Serial, float Fps, int Wrap, bool Playing, bool Enabled, bool PreferOverride)> cadence = new();
    private static uint sequence;
    private static readonly Dictionary<ushort, (ulong Connection, int Visit, uint Sequence)> received = new();
    private static tk2dSpriteAnimation? checkedLibrary;
    private static tk2dSpriteAnimationClip? checkedClip;
    private static bool checkedPreferOverride;
    private static readonly FieldInfo? windyAnimLibField = AccessTools.Field(typeof(HeroAnimationController), "windyAnimLib");
    private static readonly FieldInfo? heroConfigsField = AccessTools.Field(typeof(HeroController), "configs");
    private static readonly FieldInfo? heroSpecialConfigsField = AccessTools.Field(typeof(HeroController), "specialConfigs");
    private static tk2dSpriteAnimation? toolsAnimLib;
    private static float nextToolsAnimScan;
    private static bool lifecycleHooked;

    internal static void Warmup(tk2dSpriteAnimator animator)
    {
        var state = (animator, (tk2dSpriteAnimationClip?)null, 1u, 24f, 0, false, false, false);
        cadence.CanSample(0);
        cadence.ShouldSend(state, 0);
        cadence.ShouldSend(state, .1); // Exercise the tuple comparer as well as the initial state.
        ReplicaPresentation.PlaybackSerial(animator);
        cadence.Reset();
    }

    internal static void Tick(RoomClient room, int visit)
    {
        if (!room.IsConnected || HeroController.instance is not { } hero || !room.TryGetLocalParticipant(out _, out var connection) || visit == 0) return;
        if (localRoom != room || localConnection != connection || localVisit != visit)
        {
            localRoom = room; localConnection = connection; localVisit = visit; sequence = 0;
            cadence.Reset(); received.Clear(); audienceRevision = room.PresentationAudienceRevision;
            checkedLibrary = null; checkedClip = null; checkedPreferOverride = false;
        }
        if (audienceRevision != room.PresentationAudienceRevision)
        { audienceRevision = room.PresentationAudienceRevision; cadence.Reset(); }
        if (!room.HasSceneAudience) return;
        var animator = hero.AnimCtrl != null ? hero.AnimCtrl.animator : hero.GetComponent<tk2dSpriteAnimator>();
        if (animator == null) return;
        double now = Time.unscaledTime;
        using var captureTrace = PerformanceTrace.BeginSync(32);
        var clip = animator.CurrentClip;
        bool preferOverride = IsOverrideClip(animator, clip);
        bool advancing = ReplicaPresentation.IsAnimatorAdvancing(animator);
        uint serial = ReplicaPresentation.PlaybackSerial(animator);
        float fps = Math.Max(0f, animator.ClipFps);
        int wrap = (int)(clip?.wrapMode ?? tk2dSpriteAnimationClip.WrapMode.Once);
        bool enabled = animator.enabled;
        using (PerformanceTrace.BeginSync(33))
            if (!cadence.ShouldSend((animator, clip, serial, fps, wrap, advancing, enabled, preferOverride), now)) return;
        var state = new PlayerAnimationState(clip?.name ?? "", serial,
            clip == null ? 0f : Math.Max(0f, animator.ClipTimeSeconds), fps, wrap, advancing, enabled, preferOverride);
        using var sendTrace = PerformanceTrace.BeginSync(34);
        room.SendCombat(new CombatPacket { Kind = CombatKind.PlayerPresentation, Visit = visit, Revision = ++sequence,
            Presentation = state.Encode() });
    }

    internal static void Receive(RoomClient room, CombatPacket packet)
    {
        using var measurement = CombatTiming.Measure("PlayerMotion.Receive");
        if (!room.MatchesPresentation(packet) || room.Api?.ClientManager.GetPlayer(packet.Attacker) is not { IsInLocalScene: true, PlayerObject: { } avatar } player) return;
        if (received.TryGetValue(packet.Attacker, out var prior) && prior.Connection == packet.AttackerConnection && prior.Visit == packet.AttackerVisit && packet.Revision <= prior.Sequence) return;
        if (avatar.GetComponent<tk2dSpriteAnimator>() is not { } animator) return;
        PlayerAnimationState state;
        using (PerformanceTrace.BeginSync(20))
            if (!PlayerAnimationState.TryDecode(packet.Presentation, out state)) return;
        var resolvedClip = ResolvePlayerClip(animator, player, state.Clip, state.PreferOverride);
        using (PerformanceTrace.BeginSync(21))
            ReplicaPresentation.For(avatar.transform).ApplyCompactAnimation(animator, state.Clip, state.Serial, state.Time,
                state.Fps, state.Wrap, state.Playing, state.Enabled, resolvedClip);
        received[packet.Attacker] = (packet.AttackerConnection, packet.AttackerVisit, packet.Revision);
    }

    internal static void BeginVisit(Transform target)
    {
        var motion = ReplicaMotion.For(target);
        motion.PredictPlayer = true;
        motion.Push(target.position, immediate: true);
    }

    internal static void EndVisit(ushort playerId) => received.Remove(playerId);

    internal static void Install(Harmony harmony)
    {
        var manager = AccessTools.TypeByName("SSMP.Game.Client.PlayerManager");
        var predictor = AccessTools.TypeByName("SSMP.Fsm.PredictiveInterpolation");
        var animationManager = AccessTools.TypeByName("SSMP.Animation.AnimationManager");
        var updateAnimation = animationManager == null ? null : AccessTools.Method(animationManager, "UpdatePlayerAnimation");
        if (manager == null || predictor == null || updateAnimation == null)
            throw new TypeLoadException("SSMP 0.3.1 player interpolation or animation methods are missing.");
        harmony.Patch(AccessTools.Method(manager, "UpdatePosition"), prefix: new HarmonyMethod(typeof(PlayerMotion), nameof(BeforePosition)));
        harmony.Patch(AccessTools.Method(predictor, "ManualUpdate"), prefix: new HarmonyMethod(typeof(PlayerMotion), nameof(BeforeOldUpdate)));
        // PlayerMotion resolves both base and override libraries directly, so once a
        // remote avatar is under PlayerMotion control, suppress SSMP's duplicate body
        // writes while leaving SSMP's AnimationEffects callbacks intact.
        harmony.Patch(updateAnimation, prefix: new HarmonyMethod(typeof(PlayerMotion), nameof(BeforeSsmpAnimation)));
        if (!lifecycleHooked)
        {
            RemoteAvatarLifecycle.Released += OnAvatarReleased;
            lifecycleHooked = true;
        }
    }

    private static void OnAvatarReleased(IClientPlayer player) => received.Remove(player.Id);

    private static bool IsOverrideClip(tk2dSpriteAnimator animator, tk2dSpriteAnimationClip? clip)
    {
        if (clip == null) return false;
        var library = animator.Library;
        if (ReferenceEquals(clip, checkedClip) && ReferenceEquals(library, checkedLibrary))
            return checkedPreferOverride;
        checkedLibrary = library;
        checkedClip = clip;
        checkedPreferOverride = !ReferenceEquals(clip, animator.GetClipByName(clip.name));
        return checkedPreferOverride;
    }

    private static tk2dSpriteAnimationClip? ResolvePlayerClip(tk2dSpriteAnimator animator, IClientPlayer player, string clipName, bool preferOverride)
    {
        if (clipName.Length == 0) return null;
        var baseClip = animator.GetClipByName(clipName);
        if (!preferOverride && baseClip != null)
        {
            RemoteAvatarLifecycle.RepairClipMaterials(baseClip);
            return baseClip;
        }

        var resolved = TryResolveCrestClip(player.CrestType, clipName)
            ?? TryResolveWindyClip(clipName)
            ?? (baseClip == null ? TryResolveAuxiliaryClip(clipName) : null);
        if (resolved != null)
        {
            RemoteAvatarLifecycle.RepairClipMaterials(resolved);
            return resolved;
        }
        if (baseClip != null) RemoteAvatarLifecycle.RepairClipMaterials(baseClip);
        return baseClip;
    }

    internal static tk2dSpriteAnimationClip? TryResolveCrestClip(CrestType crestType, string clipName)
    {
        if (HeroController.instance == null ||
            !AnimationUtil.GetConfigsFromCrestType(crestType, out var configGroup, out var overrideGroup, false))
            return null;
        if (overrideGroup != null && AnimationUtil.TryFindClipInOverrideGroup(overrideGroup, clipName, out var clip))
            return clip;
        if (configGroup != null && AnimationUtil.TryFindClipInOverrideGroup(configGroup, clipName, out clip))
            return clip;
        // Beast/Warrior Rage clips live in specialConfigs, which SSMP only returns when includeWarriorSpecial is true.
        if (AnimationUtil.GetConfigsFromCrestType(crestType, out _, out var specialGroup, true) &&
            specialGroup != null && !ReferenceEquals(specialGroup, overrideGroup) &&
            AnimationUtil.TryFindClipInOverrideGroup(specialGroup, clipName, out clip))
            return clip;
        return null;
    }

    private static tk2dSpriteAnimationClip? TryResolveWindyClip(string clipName)
    {
        var animCtrl = HeroController.instance?.AnimCtrl;
        if (animCtrl == null || windyAnimLibField?.GetValue(animCtrl) is not tk2dSpriteAnimation windyLib || windyLib == null)
            return null;
        return windyLib.GetClipByName(clipName);
    }

    private static tk2dSpriteAnimationClip? TryResolveAuxiliaryClip(string clipName)
    {
        if (HeroController.instance is { } hero)
        {
            if (TryFindInConfigGroups(heroConfigsField?.GetValue(hero) as HeroController.ConfigGroup[], clipName) is { } configClip)
                return configClip;
            if (TryFindInConfigGroups(heroSpecialConfigsField?.GetValue(hero) as HeroController.ConfigGroup[], clipName) is { } specialClip)
                return specialClip;
        }
        if (toolsAnimLib == null && Time.unscaledTime >= nextToolsAnimScan)
        {
            nextToolsAnimScan = Time.unscaledTime + 5f;
            foreach (var library in Resources.FindObjectsOfTypeAll<tk2dSpriteAnimation>())
            {
                if (library != null && library.name == "Tools Anim") { toolsAnimLib = library; break; }
            }
        }
        return toolsAnimLib != null ? toolsAnimLib.GetClipByName(clipName) : null;
    }

    private static tk2dSpriteAnimationClip? TryFindInConfigGroups(HeroController.ConfigGroup[]? groups, string clipName)
    {
        if (groups == null) return null;
        foreach (var group in groups)
        {
            if (group != null && AnimationUtil.TryFindClipInOverrideGroup(group, clipName, out var clip))
                return clip;
        }
        return null;
    }

    private static bool BeforePosition(ushort __0, SSMP.Math.Vector2 __1)
    {
        if (RoomPlugin.Client is not { IsConnected: true, Api: { } api }) return true;
        var player = api.ClientManager.GetPlayer(__0);
        if (player?.PlayerContainer == null || !player.IsInLocalScene) return false;
        var motion = ReplicaMotion.For(player.PlayerContainer.transform);
        motion.PredictPlayer = true;
        motion.Push(new Vector3(__1.X, __1.Y, player.PlayerContainer.transform.position.z));
        return false;
    }

    private static bool BeforeOldUpdate(Component __instance) =>
        __instance.GetComponent<ReplicaMotion>() is not { Controlled: true };

    private static bool BeforeSsmpAnimation(ushort __0)
    {
        if (!received.ContainsKey(__0) || RoomPlugin.Client is not { IsConnected: true, Api: { } api }) return true;
        var player = api.ClientManager.GetPlayer(__0);
        if (player?.PlayerContainer is not { } container) return true;
        return container.GetComponent<ReplicaMotion>() is not { Controlled: true };
    }
}
#endif

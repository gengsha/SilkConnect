#if WITH_SSMP
using System;
using HarmonyLib;
using SilkConnect.Room;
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
    private static readonly PresentationCadence<(tk2dSpriteAnimator Animator, tk2dSpriteAnimationClip? Clip, uint Serial, float Fps, int Wrap, bool Playing, bool Enabled)> cadence = new();
    private static uint sequence;
    private static readonly System.Collections.Generic.Dictionary<ushort, (ulong Connection, int Visit, uint Sequence)> received = new();
    internal static void Warmup(tk2dSpriteAnimator animator)
    {
        var state = (animator, (tk2dSpriteAnimationClip?)null, 1u, 24f, 0, false, false);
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
        }
        if (audienceRevision != room.PresentationAudienceRevision)
        { audienceRevision = room.PresentationAudienceRevision; cadence.Reset(); }
        if (!room.HasSceneAudience) return;
        double now = Time.unscaledTime;
        if (!cadence.CanSample(now) || hero.GetComponent<tk2dSpriteAnimator>() is not { } animator) return;
        using var captureTrace = PerformanceTrace.BeginSync(32);
        var clip = animator.CurrentClip;
        var state = new PlayerAnimationState(clip?.name ?? "", ReplicaPresentation.PlaybackSerial(animator),
            clip == null ? 0 : Math.Max(0, animator.ClipTimeSeconds), Math.Max(0, animator.ClipFps),
            (int)(clip?.wrapMode ?? tk2dSpriteAnimationClip.WrapMode.Once), animator.Playing, animator.enabled);
        using (PerformanceTrace.BeginSync(33))
            if (!cadence.ShouldSend((animator, clip, state.Serial, state.Fps, state.Wrap, state.Playing, state.Enabled), now)) return;
        using var sendTrace = PerformanceTrace.BeginSync(34);
        room.SendCombat(new CombatPacket { Kind = CombatKind.PlayerPresentation, Visit = visit, Revision = ++sequence,
            Presentation = state.Encode() });
    }
    internal static void Receive(RoomClient room, CombatPacket packet)
    {
        using var measurement = CombatTiming.Measure("PlayerMotion.Receive");
        if (!room.MatchesPresentation(packet) || room.Api?.ClientManager.GetPlayer(packet.Attacker) is not { IsInLocalScene: true, PlayerObject: { } avatar }) return;
        if (received.TryGetValue(packet.Attacker, out var prior) && prior.Connection == packet.AttackerConnection && prior.Visit == packet.AttackerVisit && packet.Revision <= prior.Sequence) return;
        if (avatar.GetComponent<tk2dSpriteAnimator>() is not { } animator) return;
        PlayerAnimationState state;
        using (PerformanceTrace.BeginSync(20))
            if (!PlayerAnimationState.TryDecode(packet.Presentation, out state)) return;
        using (PerformanceTrace.BeginSync(21))
            ReplicaPresentation.For(avatar.transform).ApplyCompactAnimation(animator, state.Clip, state.Serial, state.Time,
                state.Fps, state.Wrap, state.Playing, state.Enabled);
        received[packet.Attacker] = (packet.AttackerConnection, packet.AttackerVisit, packet.Revision);
    }
    internal static void BeginVisit(Transform target)
    {
        var motion = ReplicaMotion.For(target);
        motion.PredictPlayer = true;
        motion.Push(target.position, immediate: true);
    }
    internal static void Install(Harmony harmony)
    {
        var manager = AccessTools.TypeByName("SSMP.Game.Client.PlayerManager");
        var predictor = AccessTools.TypeByName("SSMP.Fsm.PredictiveInterpolation");
        if (manager == null || predictor == null) throw new TypeLoadException("SSMP 0.3.1 player interpolation types are missing.");
        harmony.Patch(AccessTools.Method(manager, "UpdatePosition"), prefix: new HarmonyMethod(typeof(PlayerMotion), nameof(BeforePosition)));
        harmony.Patch(AccessTools.Method(predictor, "ManualUpdate"), prefix: new HarmonyMethod(typeof(PlayerMotion), nameof(BeforeOldUpdate)));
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
}
#endif

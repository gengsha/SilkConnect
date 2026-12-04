#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using HutongGames.PlayMaker;
using UnityEngine;
namespace SilkConnect.Combat;

// Native subscriptions checked against Assembly-CSharp MVID d16b7df8-836a-4f56-9471-1c32983a4eee.
// A checkpoint never enters an action. These delegates only resume collision
// observations after the authority barrier has opened.
internal static class NativePhysicsCallbacks
{
    internal static bool IsCollisionAction(Type type) => type.FullName is
        "HutongGames.PlayMaker.Actions.CheckCollisionSide" or
        "HutongGames.PlayMaker.Actions.CheckCollisionSideV2" or
        "HutongGames.PlayMaker.Actions.AdjustColliderPosToEdge" or
        "HutongGames.PlayMaker.Actions.AdjustColliderPosToEdgeV2" or
        "HutongGames.PlayMaker.Actions.Collision2dEvent";

    internal static bool EnsureProxy(GameObject target, string name, int index)
    {
        if (index != 0) return false;
        // GetEventSender only creates the component and registers its lookup in
        // Awake. Do not use arbitrary AddComponent on a peer-supplied type.
        if (name == typeof(CustomPlayMakerCollisionStay2D).FullName)
            return CustomPlayMakerCollisionStay2D.GetEventSender(target) != null;
        if (name == typeof(CustomPlayMakerTriggerStay2D).FullName)
            return CustomPlayMakerTriggerStay2D.GetEventSender(target) != null;
        if (name == typeof(PlayMakerUnity2DProxy).FullName)
            return (target.GetComponent<PlayMakerUnity2DProxy>() ?? target.AddComponent<PlayMakerUnity2DProxy>()) != null;
        return name switch
        {
            nameof(PlayMakerCollisionEnter2D) => PlayMakerFSM.GetEventHandlerComponent<PlayMakerCollisionEnter2D>(target) != null,
            nameof(PlayMakerCollisionStay2D) => PlayMakerFSM.GetEventHandlerComponent<PlayMakerCollisionStay2D>(target) != null,
            nameof(PlayMakerCollisionExit2D) => PlayMakerFSM.GetEventHandlerComponent<PlayMakerCollisionExit2D>(target) != null,
            nameof(PlayMakerTriggerEnter2D) => PlayMakerFSM.GetEventHandlerComponent<PlayMakerTriggerEnter2D>(target) != null,
            nameof(PlayMakerTriggerStay2D) => PlayMakerFSM.GetEventHandlerComponent<PlayMakerTriggerStay2D>(target) != null,
            nameof(PlayMakerTriggerExit2D) => PlayMakerFSM.GetEventHandlerComponent<PlayMakerTriggerExit2D>(target) != null,
            nameof(PlayMakerParticleCollision) => PlayMakerFSM.GetEventHandlerComponent<PlayMakerParticleCollision>(target) != null,
            _ => false
        };
    }

}
#endif

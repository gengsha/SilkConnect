using System;

namespace SilkConnect.Combat;

// A body is local presentation, never a second death or a second damage source.
// Unknown scripted endings must stay with their dedicated outcome adapter.
internal static class CorpseRules
{
    internal static bool StalledLanding(float elapsed, int frames, float fps) =>
        frames > 0 && fps > 0 && !float.IsInfinity(fps) && elapsed >= frames / fps + 1f;

    internal static bool VisualMachine(string name) => name is
        "Shove From Wall" or "coal_burn" or "Crust Away" or "corpse_chunk_flinger" or "Rotation" or "Rotater";

    internal static bool VisualScript(string name) => name is
        "CorpseRegular" or "CorpseLandTint" or "ActiveCorpse" or "FlingChildrenOnStart" or "FlingSelf" or "CorpseChunker" or
        "tk2dSprite" or "tk2dSpriteAnimator" or "SetZRandom" or "SetZ" or "SpriteFlash" or "ObjectBounce" or
        "SpinSelf" or "SpinSelfSimple" or "SetParticleScale" or "DeactivateAfter2dtkAnimation" or
        "DeactivateAfterDelay" or "ResetDynamicHierarchy" or "AudioSourceGamePause" or "AudioSourcePitchRandomizer" or
        "LowPassDistance" or "AudioSourcePitchRandomizerV3" or "AudioSourceVisibilityPause" or "ParticleSystemCollisionLagFix" or "ParticleSystemAutoDestroy" or
        "ParticleSystemAutoRecycle" or "PlayRandomAudioEvent" or "CameraShakeOnEnable" or "AutoRecycleSelf" or
        "BreakOnHazard" or "SurfaceWaterFloater" or "CoalBurn" or "QuickBurn" or "NonTinter" or "NonBouncer" or
        "KeepRotation" or "ConstrainPosition" or "DropRecycle" or "ReduceParticleEffects" or "VibrationPlayer" or
        "BlackThreadEffectRendererGroup" or "PlayFromRandomFrameMecanim" or "RandomlyFlipScale" or "RandomRotation";

    // A nested prefab has no standalone asset name. Resolve only against the native
    // corpse's ordered health slots, not scene-root sibling numbers or clone names.
    internal const string Prefix = "@corpse/";
    internal static string ChildKey(string prefab, int index) => Prefix + prefab + "/" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
    internal static bool IsChild(string key) => key.StartsWith(Prefix, StringComparison.Ordinal);
}

#if WITH_SSMP
using System;

namespace SilkConnect.Combat;

// Native terminal outcomes are observed after an authoritative actor death.
// Each visitor receives only the authored local continuation event; damage,
// actor death, and the room's completion decision remain single-authority.
internal sealed class NativeOutcomeDefinition
{
    internal readonly byte Id;
    internal readonly string Scene, SourceScene, SourcePath, SourceFsm, SourceState;
    internal readonly string TargetScene, TargetPath, TargetFsm, TargetEvent, CompletionFlag;
    internal NativeOutcomeDefinition(byte id, string scene, string sourceScene, string sourcePath, string sourceFsm,
        string sourceState, string targetScene, string targetPath, string targetFsm, string targetEvent, string completionFlag)
    {
        Id = id; Scene = scene; SourceScene = sourceScene; SourcePath = sourcePath; SourceFsm = sourceFsm;
        SourceState = sourceState; TargetScene = targetScene; TargetPath = targetPath; TargetFsm = targetFsm;
        TargetEvent = targetEvent; CompletionFlag = completionFlag;
    }
}

internal static class NativeOutcomeCatalog
{
    internal const byte BellBeast = 1;
    // Death Broadcast identifies the authoritative actor. Its corpse's End
    // state commits the fallback for visitors without a local ending.
    internal static readonly NativeOutcomeDefinition[] Definitions =
    {
        new(BellBeast, "Bone_05", "Bone_05_boss", BossOutcomeRules.BellBeastPath,
            "Control", "Death Broadcast", "Bone_05_boss", "Boss Scene[0]", "Battle End",
            "BATTLE END", "defeatedBellBeast")
    };

    internal static NativeOutcomeDefinition? ById(byte id) => Array.Find(Definitions, item => item.Id == id);
    internal static NativeOutcomeDefinition? ForSource(PlayMakerFSM owner, string state)
    {
        string? path = null;
        foreach (var item in Definitions)
        {
            if (item.SourceState != state || item.SourceFsm != owner.FsmName || item.SourceScene != owner.gameObject.scene.name) continue;
            path ??= CombatSceneObjects.PathOf(owner.transform);
            if (item.SourcePath == path) return item;
        }
        return null;
    }
}
#endif

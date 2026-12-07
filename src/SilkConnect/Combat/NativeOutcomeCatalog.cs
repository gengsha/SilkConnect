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
    // Bone_05_boss is additive to Bone_05. The Bone Beast/Control FSM enters
    // Death Broadcast; the local Boss Scene/Battle End FSM owns the Silk Heart
    // and each visitor's native completion flag.
    internal static readonly NativeOutcomeDefinition[] Definitions =
    {
        new(1, "Bone_05", "Bone_05_boss", "$scene:Bone_05_boss/Boss Scene[0]/Bone Beast[0]",
            "Control", "Death Broadcast", "Bone_05_boss", "Boss Scene[0]", "Battle End",
            "BATTLE END", "defeatedBellBeast")
    };

    internal static NativeOutcomeDefinition? ById(byte id) => Array.Find(Definitions, item => item.Id == id);
    internal static NativeOutcomeDefinition? ForSource(string scene, string path, string fsm, string state) =>
        Array.Find(Definitions, item => item.SourceScene == scene && item.SourcePath == path &&
            item.SourceFsm == fsm && item.SourceState == state);
}
#endif
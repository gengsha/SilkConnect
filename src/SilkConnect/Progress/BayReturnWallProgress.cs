#if WITH_SSMP
using System.Linq;
using UnityEngine.SceneManagement;

namespace SilkConnect.Progress;

internal static class BayReturnWallProgress
{
    private const string Scene = "Bay_04";
    private const string Marker = "BayReturnOnewayWall";
    private const string Flag = "bay04_brokeReturnWall";

    internal static bool HasClaim(PlayerData player, SceneData data) =>
        player.GetBool(Flag) && data.PersistentBools.GetValueOrDefault(Scene, Marker);

    internal static bool TryApply(GameManager manager, PlayerData player, SceneData data, string scene)
    {
        var current = SceneManager.GetActiveScene();
        if (scene != Scene || current.name != Scene) return false;
        var wall = current.GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<PersistentBoolItem>(true))
            .SingleOrDefault(marker => marker.name == "One Way Wall" && marker.GetId() == Marker &&
                marker.GetSceneName() == Scene && !marker.GetIsSemiPersistent());
        if (wall == null) return false;
        var controller = wall.GetComponents<PlayMakerFSM>().SingleOrDefault(fsm => fsm.FsmName == "break_floor");
        if (controller == null || !controller.isActiveAndEnabled) return false;

        // Initial states resolve the child colliders referenced by the native Activated state.
        if (controller.ActiveStateName is not ("Idle" or "Activated" or "Break")) return false;
        if (controller.ActiveStateName == "Idle") controller.SetState("Activated");
        wall.SetValueOverride(true);
        data.PersistentBools.SetValue(new PersistentItemData<bool> { SceneName = Scene, ID = Marker, Value = true });
        manager.SetPlayerDataBool(Flag, true);
        return HasClaim(player, data);
    }
}
#endif

#if WITH_SSMP
using HarmonyLib;
using HutongGames.PlayMaker.Actions;

namespace SilkConnect.Progress;

internal static class DivingBellKeyProgress
{
    internal const string Scene = "Dock_12";
    internal const string ItemName = "Dock Key";
    internal const string NpcName = "Ballow Diving Bell NPC";
    private const string ReceiptScene = "SilkConnect";
    private const string Receipt = "Ballow/DivingBellKey";

    internal static void Install(Harmony harmony) => harmony.Patch(
        AccessTools.Method(typeof(CollectableItemCollect), "DoAction"),
        prefix: new HarmonyMethod(typeof(DivingBellKeyProgress), nameof(BeforeNativeReward)));

    internal static bool HasClaim(PlayerData player, SceneData data) => player.BallowGivenKey || HasReceipt(data);

    internal static bool TryGrantRemote(PlayerData player, SceneData data, string scene, out CollectableItem item)
    {
        item = null!;
        if (GameManager.GetBaseSceneName(scene) == Scene || HasClaim(player, data)) return false;
        var key = CollectableItemManager.GetItemByName(ItemName);
        if (key == null || !TryGrant(key, data, false)) return false;
        item = key;
        return true;
    }

    private static bool BeforeNativeReward(CollectableItemCollect __instance, CollectableItem item)
    {
        if (item == null || item.name != ItemName || __instance.Owner is not { } npc || npc == null ||
            npc.scene.name != Scene || npc.name != NpcName || __instance.Fsm.Name != "Dialogue" ||
            __instance.State.Name != "Give Key" || PlayerData.instance is not { } player ||
            SceneData.instance is not { } data || !player.BallowGivenKey) return true;

        // Give Key has already set BallowGivenKey. Preserve the dialogue path even when its reward was shared earlier.
        if (HasReceipt(data)) return false;
        bool granted = false;
        try
        {
            granted = TryGrant(item, data, true);
        }
        finally
        {
            if (!granted) player.SetBool(nameof(PlayerData.BallowGivenKey), false);
        }
        return false;
    }

    private static bool HasReceipt(SceneData data) => data.PersistentBools.GetValueOrDefault(ReceiptScene, Receipt);

    private static bool TryGrant(CollectableItem item, SceneData data, bool nativePopup) =>
        ProgressRuntime.TryGrantCollectable(item, data, ReceiptScene, Receipt, nativePopup);
}
#endif

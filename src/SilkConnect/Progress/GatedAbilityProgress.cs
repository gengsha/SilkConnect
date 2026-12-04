#if WITH_SSMP
namespace SilkConnect.Progress;

internal static class GatedAbilityProgress
{
    private const string ReceiptScene = "SilkConnect";

    internal static bool HasEligibility(GatedAbilitySource source, SceneData data) =>
        data.PersistentBools.GetValueOrDefault(ReceiptScene, source.Receipt);

    internal static bool HasNativeGrant(GatedAbilitySource source, PlayerData player, SceneData data) =>
        player.GetBool(source.NativeFlag) && (source.Id != ProgressId.NeedleStrike ||
            !data.PersistentBools.GetValueOrDefault(ReceiptScene, "RemoteAbility/NeedleStrike"));

    internal static void RecordEligibility(GatedAbilitySource source, PlayerData player, SceneData data)
    {
        if (HasNativeGrant(source, player, data) || HasEligibility(source, data)) return;
        // These flags gate local scenes or plot progression. Only the vanilla sequence grants the ability.
        data.PersistentBools.SetValue(new PersistentItemData<bool>
        {
            SceneName = ReceiptScene,
            ID = source.Receipt,
            Value = true
        });
    }
}
#endif

#if WITH_SSMP
using System.Linq;
using UnityEngine.SceneManagement;

namespace SilkConnect.Progress;

internal static class FragmentProgress
{
    internal static bool HasReceipt(FragmentSource source, SceneData data) =>
        data.PersistentBools.GetValueOrDefault(ProgressCatalog.ReceiptScene, source.ReceiptKey);

    internal static void RecordReceipt(FragmentSource source, SceneData data) =>
        data.PersistentBools.SetValue(new PersistentItemData<bool>
        {
            SceneName = ProgressCatalog.ReceiptScene, ID = source.ReceiptKey, Value = true
        });

    internal static bool HasClaim(FragmentSource source, PlayerData player, SceneData data) => source.SourceType switch
    {
        FragmentSourceType.WorldPickup =>
            data.PersistentBools.GetValueOrDefault(GameManager.GetBaseSceneName(source.Scene), source.Marker),
        FragmentSourceType.ShopBool =>
            player.GetBool(source.Key) || HasReceipt(source, data),
        FragmentSourceType.QuestCompletion =>
            QuestProgress.HasNativeRewardClaim(source.Key, source.Id, player, data) || HasReceipt(source, data),
        FragmentSourceType.PlayerDataBool =>
            player.GetBool(source.Key) || HasReceipt(source, data),
        _ => false
    };

    internal static (PersistentBoolItem Marker, PlayMakerFSM Fsm)? Resolve(FragmentSource source)
    {
        if (source.SourceType != FragmentSourceType.WorldPickup) return null;
        var markers = SceneManager.GetActiveScene().GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<PersistentBoolItem>(true))
            .Where(marker => TransformPath.PathOf(marker.transform) == source.Path).ToArray();
        if (markers.Length != 1) return null;
        var marker = markers[0];
        _ = marker.ItemData;
        if (marker.GetIsSemiPersistent() || marker.GetSceneName() != GameManager.GetBaseSceneName(source.Scene) ||
            marker.GetId() != source.Marker) return null;
        var fsm = marker.GetComponents<PlayMakerFSM>().SingleOrDefault(candidate => candidate.FsmName == source.FsmName);
        return fsm != null ? (marker, fsm) : null;
    }

    internal static void CaptureNativeClaim(FragmentSource source, PlayerData player, SceneData data)
    {
        if (source.SourceType != FragmentSourceType.WorldPickup || HasClaim(source, player, data) ||
            Resolve(source) is not { } local || !local.Marker.GetCurrentValue()) return;
        local.Marker.SaveState();
    }

    internal static bool TryGrant(FragmentSource source, GameManager manager, HeroController hero, PlayerData player,
        SceneData data, string scene, out bool upgraded, out UnionGrantBlock block)
    {
        upgraded = false;
        block = UnionGrantBlock.None;
        if (HasClaim(source, player, data)) return false;
        if (!StoryGateGuard.CanApplyRemote(manager, player, scene)) return false;

        (PersistentBoolItem Marker, PlayMakerFSM Fsm)? binding = null;
        if (source.SourceType == FragmentSourceType.WorldPickup && source.Scene == scene)
        {
            binding = Resolve(source);
            // If the actual pickup sequence is running, let it finish and record its native receipt.
            if (binding == null || (binding.Value.Fsm.isActiveAndEnabled &&
                binding.Value.Fsm.ActiveStateName != "Idle")) return false;
        }

        bool mask = source.Kind == FragmentKind.Mask;
        int limit = mask ? player.maxHealthBase : player.silkMax;
        int remainder = mask ? player.heartPieces : player.silkSpoolParts;
        int known = ProgressCatalog.Fragments.Count(knownSource =>
            knownSource.Kind == source.Kind && HasClaim(knownSource, player, data));
        block = FragmentRules.GrantBlock(source.Kind, limit, remainder, known);
        if (block != UnionGrantBlock.None) return false;

        var step = FragmentRules.StepAdd(source.Kind, limit, remainder);
        upgraded = step.Upgraded;
        if (mask)
        {
            if (upgraded) hero.AddToMaxHealth(1);
            player.SetInt(nameof(PlayerData.heartPieces), step.NextRemainder);
        }
        else
        {
            if (upgraded) hero.AddToMaxSilk(1);
            player.SetInt(nameof(PlayerData.silkSpoolParts), step.NextRemainder);
        }

        switch (source.SourceType)
        {
            case FragmentSourceType.WorldPickup:
                data.PersistentBools.SetValue(new PersistentItemData<bool>
                {
                    SceneName = GameManager.GetBaseSceneName(source.Scene), ID = source.Marker, Value = true
                });
                if (binding is { } local)
                {
                    local.Marker.SetValueOverride(true);
                    if (local.Fsm.isActiveAndEnabled) local.Fsm.SetState("Activated");
                }
                break;

            case FragmentSourceType.ShopBool:
                manager.SetPlayerDataBool(source.Key, true);
                RecordReceipt(source, data);
                break;

            case FragmentSourceType.QuestCompletion:
            case FragmentSourceType.PlayerDataBool:
                // Keep local quest / NPC progression intact; only store a coop receipt so the
                // local reward sequence skips granting a duplicate fragment later.
                RecordReceipt(source, data);
                break;
        }

        if (mask)
        {
            manager.CheckHeartAchievements();
            if (upgraded)
            {
                hero.MaxHealth();
                EventRegister.SendEvent("MAX HP UP");
            }
        }
        else
        {
            manager.CheckSilkSpoolAchievements();
            if (SilkSpool.Instance != null) SilkSpool.Instance.DrawSpool();
            // The pickup cutscene's SPOOL MAX UP event can clear the silk being refilled.
            if (upgraded) hero.RefillSilkToMax();
        }
        return true;
    }
}
#endif

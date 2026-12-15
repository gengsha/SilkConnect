#if WITH_SSMP
using System;
using System.Linq;

namespace SilkConnect.Progress;

internal static class EncounterDefeatProgress
{
    private static readonly ToolSource DazzleBindTool =
        ProgressCatalog.Tools.Single(tool => tool.Id == ProgressId.ToolDazzleBind);
    private static readonly ToolSource DazzleBindUpgradedTool =
        ProgressCatalog.Tools.Single(tool => tool.Id == ProgressId.ToolDazzleBindUpgraded);

    internal static bool HasClaim(EncounterDefeatSource source, PlayerData player, SceneData data)
    {
        if (source.HasPlayerDataBool && !player.GetBool(source.PlayerDataBool!)) return false;
        if (source.HasPersistentBool && !data.PersistentBools.GetValueOrDefault(source.PersistentScene!, source.PersistentId!))
            return false;
        foreach (string flag in source.CompanionTrueFlags)
            if (!player.GetBool(flag)) return false;
        foreach (string flag in source.CompanionFalseFlags)
            if (player.GetBool(flag)) return false;
        return true;
    }

    internal static bool CanOffer(EncounterDefeatSource source, PlayerData player, SceneData data) =>
        EncounterDefeatCatalog.CanOffer(source, Snapshot(source, player, data, string.Empty));

    internal static bool TryApply(EncounterDefeatSource source, GameManager manager, PlayerData player,
        SceneData data, string scene, out bool longTermDefer)
    {
        if (HasClaim(source, player, data))
        {
            longTermDefer = false;
            return true;
        }

        var snapshot = Snapshot(source, player, data, scene);
        if (!EncounterDefeatCatalog.CanApply(source, snapshot, out longTermDefer))
            return false;

        if (source.HasPlayerDataBool && !player.GetBool(source.PlayerDataBool!))
            manager.SetPlayerDataBool(source.PlayerDataBool!, true);

        if (source.HasPersistentBool &&
            !data.PersistentBools.GetValueOrDefault(source.PersistentScene!, source.PersistentId!))
        {
            data.PersistentBools.SetValue(new PersistentItemData<bool>
            {
                SceneName = source.PersistentScene!,
                ID = source.PersistentId!,
                Value = true
            });
        }

        bool hadFastTravel = player.UnlockedFastTravel;
        foreach (string flag in source.CompanionTrueFlags)
            if (!player.GetBool(flag)) manager.SetPlayerDataBool(flag, true);

        foreach (string flag in source.CompanionFalseFlags)
            if (player.GetBool(flag)) manager.SetPlayerDataBool(flag, false);

        if (!hadFastTravel && player.UnlockedFastTravel)
            EventRegister.SendEvent("BELLWAY UNLOCKED", null);

        return HasClaim(source, player, data);
    }

    private static EncounterDefeatSnapshot Snapshot(EncounterDefeatSource source, PlayerData player, SceneData data, string scene)
    {
        bool hasTrobbioReward = source.Guard == EncounterDefeatGuard.GuardTrobbioStartAct3 &&
            (SharedItemProgress.HasToolClaim(DazzleBindTool) || SharedItemProgress.HasToolClaim(DazzleBindUpgradedTool));
        return new EncounterDefeatSnapshot(
            hasPrimaryClaim: HasClaim(source, player, data),
            blackThreadWorld: player.blackThreadWorld,
            hasNeedolin: player.hasNeedolin,
            hasParry: player.hasParry,
            hasBrolly: player.hasBrolly,
            unlockedFastTravel: player.UnlockedFastTravel,
            pinsmithMetBelltown: player.PinsmithMetBelltown,
            hasTrobbioReward: hasTrobbioReward,
            currentScene: scene);
    }
}
#endif

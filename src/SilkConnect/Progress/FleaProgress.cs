#if WITH_SSMP
using System.Collections.Generic;
using System.Linq;

namespace SilkConnect.Progress;

internal static class FleaProgress
{
    internal const string QuestName = "Save the Fleas";
    private const string CounterName = "FleasCollected Target";

    internal static QuestTargetPlayerDataBools? ResolveCounter()
    {
        var quest = QuestManager.GetQuest(QuestName);
        if (quest == null) return null;
        return quest.Targets.Select(target => target.Counter).OfType<QuestTargetPlayerDataBools>()
            .SingleOrDefault(counter => counter != null && counter.name == CounterName);
    }

    internal static bool TryGrant(FleaSource source, GameManager manager, PlayerData player, string scene)
    {
        // The rescue FSM sets this same flag and reads it on scene entry. While the local
        // rescue scene is loaded, let its own sequence finish or apply on a later visit.
        if (!SharedItemProgress.CanApplyRemote(manager, player) ||
            GameManager.GetBaseSceneName(scene) == source.Scene || player.GetBool(source.Flag)) return false;
        var counter = ResolveCounter();
        if (counter == null) return false;

        // The native counter's Get would use the current scene. Address the actual rescue's
        // flag instead, then let the counter update achievement and per-save collection order.
        var previousOrder = player.FleasCollectedTargetOrder?.ToArray();
        player.SetBool(source.Flag, true);
        if (!player.GetBool(source.Flag)) return false;
        try
        {
            counter.CheckAchievements();
            return true;
        }
        catch
        {
            player.SetBool(source.Flag, false);
            player.FleasCollectedTargetOrder = previousOrder == null ? null : new List<int>(previousOrder);
            throw;
        }
    }
}
#endif

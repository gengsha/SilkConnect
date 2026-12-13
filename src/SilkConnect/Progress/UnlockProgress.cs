#if WITH_SSMP
using UnityEngine;

namespace SilkConnect.Progress;

internal static class UnlockProgress
{
    internal static bool HasClaim(UnlockSource source, PlayerData player) => source.Flag is { } flag
        ? player.GetBool(flag)
        : ToolItemManager.GetCrestByName(source.Asset)?.IsUnlocked == true;

    internal static bool CanApplyRemote(string nativeScene, GameManager manager, PlayerData player, string scene,
        bool allowNativeScene = false) =>
        (allowNativeScene || nativeScene != GameManager.GetBaseSceneName(scene)) &&
        StoryGateGuard.CanApplyRemote(manager, player, scene);

    internal static bool TryGrant(UnlockSource source, GameManager manager, PlayerData player, string scene,
        out ICollectableUIMsgItem popup)
    {
        popup = null!;
        // Let the local ability or crest sequence retain control of its own acquisition and equipment.
        var baseScene = GameManager.GetBaseSceneName(scene);
        if (scene == source.Scene || scene == source.AlternateScene ||
            (source.AlternateScene != null && baseScene == source.AlternateScene) ||
            !CanApplyRemote(source.Scene, manager, player, scene) || HasClaim(source, player)) return false;
        if (source.Flag is { } flag)
        {
            var skill = ToolItemManager.GetToolByName(source.Asset);
            if (skill == null || skill.Type != ToolItemType.Skill) return false;
            manager.SetPlayerDataBool(flag, true);
            if (!player.GetBool(flag)) return false;
            if (source.EnablesSilkSpecial) manager.SetPlayerDataBool(nameof(PlayerData.hasSilkSpecial), true);
            skill.SetHasNew(true);
            ToolItemManager.ReportToolUnlocked(skill.Type);
            popup = skill;
            return true;
        }

        var crest = ToolItemManager.GetCrestByName(source.Asset);
        if (crest == null) return false;
        bool seafarerUpgrade = source.Id == ProgressId.CrestSeafarerUpgrade;
        if (seafarerUpgrade)
        {
            // The memory and story transitions belong to the local visit to the shrine.
            if (!player.GetBool("completedMemory_seafarer") ||
                ToolItemManager.GetCrestByName("Seafarer")?.IsUnlocked != true) return false;
        }
        else if (!crest.IsBaseVersion) return false;

        crest.Unlock();
        if (!crest.IsUnlocked) return false;
        if (seafarerUpgrade) manager.SetPlayerDataBool("upgradedSeafarerCrest", true);
        popup = new CrestPopup(crest);
        return true;
    }

    private sealed class CrestPopup : ICollectableUIMsgItem
    {
        private readonly ToolCrest crest;

        internal CrestPopup(ToolCrest crest) => this.crest = crest;

        public Sprite GetUIMsgSprite() => crest.GetPopupIcon();
        public string GetUIMsgName() => crest.DisplayName;
        public float GetUIMsgIconScale() => 1f;
        public bool HasUpgradeIcon() => false;
        public Object GetRepresentingObject() => crest;
    }
}
#endif

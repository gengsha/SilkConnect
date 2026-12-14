#if WITH_SSMP
using HutongGames.PlayMaker;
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
        var baseScene = GameManager.GetBaseSceneName(scene);
        if (baseScene == source.AlternateScene || scene == source.AlternateScene ||
            !CanApplyRemote(source.Scene, manager, player, scene, allowNativeScene: source.UsesWeaverAbilityShrine) ||
            HasClaim(source, player)) return false;

        PlayMakerFSM? shrine = null;
        if (source.UsesWeaverAbilityShrine && !TryGetIdleShrine(source.Scene, baseScene, out shrine)) return false;

        if (source.Flag is { } flag)
        {
            var skill = ToolItemManager.GetToolByName(source.Asset);
            if (skill == null || skill.Type != ToolItemType.Skill) return false;
            manager.SetPlayerDataBool(flag, true);
            if (!player.GetBool(flag)) return false;
            if (source.EnablesSilkSpecial) manager.SetPlayerDataBool(nameof(PlayerData.hasSilkSpecial), true);
            skill.SetHasNew(true);
            EquipSkillIfEmpty(skill, player);
            ToolItemManager.ReportToolUnlocked(skill.Type);
            shrine?.SetState("Ability Collected");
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

    internal static bool TryGetIdleShrine(string nativeScene, string baseScene, out PlayMakerFSM? shrine)
    {
        shrine = null;
        if (baseScene != nativeScene) return true;

        var shrineObject = GameObject.Find("Shrine Weaver Ability");
        if (shrineObject == null) return false;
        foreach (var candidate in shrineObject.GetComponents<PlayMakerFSM>())
        {
            if (candidate.FsmName != "Inspection" || !candidate.isActiveAndEnabled ||
                candidate.ActiveStateName != "Idle") continue;
            shrine = candidate;
            return true;
        }
        return false;
    }

    private static void EquipSkillIfEmpty(ToolItem skill, PlayerData player)
    {
        if (ToolItemManager.IsCustomToolOverride || ToolItemManager.GetCrestByName(player.CurrentCrestID) is not { } crest ||
            crest == null || crest.Slots == null) return;
        var savedSlots = player.ToolEquips.GetData(crest.name).Slots;

        int neutralSkillSlot = -1;
        for (int i = 0; i < crest.Slots.Length; i++)
        {
            var slot = crest.Slots[i];
            if (slot.Type != ToolItemType.Skill) continue;
            if (savedSlots != null && i < savedSlots.Count && !string.IsNullOrEmpty(savedSlots[i].EquippedTool)) return;
            if (neutralSkillSlot < 0 && slot.AttackBinding == AttackToolBinding.Neutral) neutralSkillSlot = i;
        }
        if (neutralSkillSlot < 0) return;
        if (!crest.Slots[neutralSkillSlot].IsLocked ||
            (savedSlots != null && neutralSkillSlot < savedSlots.Count && savedSlots[neutralSkillSlot].IsUnlocked))
            ToolItemManager.AutoEquip(skill);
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

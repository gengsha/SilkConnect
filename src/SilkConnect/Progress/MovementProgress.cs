#if WITH_SSMP
using System;
using TeamCherry.Localization;
using UnityEngine;

namespace SilkConnect.Progress;

internal interface IInventoryAtlasPopup
{
    bool TryPrepare(out string? failure);
}

internal static class MovementProgress
{
    internal static bool HasClaim(MovementSource source, PlayerData player) => player.GetBool(source.Flag);

    internal static bool HasRemoteReceipt(MovementSource source, SceneData data) =>
        source.RemoteReceipt != null && data.PersistentBools.GetValueOrDefault(ProgressCatalog.ReceiptScene, source.RemoteReceipt);

    internal static bool HasRemoteOnlyMarker(MovementSource source, SceneData data) =>
        source.GuardsTimePasses && data.PersistentBools.GetValueOrDefault(ProgressCatalog.ReceiptScene, source.RemoteOnlyKey);

    internal static bool TryRecordNativeClaim(MovementSource source, PlayerData player, SceneData data, out bool changed)
    {
        changed = false;
        if (source.RemoteReceipt == null || !HasClaim(source, player) || HasRemoteOnlyMarker(source, data)) return false;

        if (!HasRemoteReceipt(source, data))
        {
            SetReceipt(source.RemoteReceipt, true, data);
            changed = true;
        }
        if (source.GuardsTimePasses &&
            !data.PersistentBools.TryGetValue(ProgressCatalog.ReceiptScene, source.RemoteOnlyKey, out _))
        {
            SetReceipt(source.RemoteOnlyKey, false, data);
            changed = true;
        }
        return true;
    }

    internal static bool HasNativeClaimReceipt(MovementSource source, PlayerData player, SceneData data) =>
        source.RemoteReceipt != null && HasClaim(source, player) && HasRemoteReceipt(source, data) && !HasRemoteOnlyMarker(source, data);

    internal static bool TryGrant(MovementSource source, GameManager manager, PlayerData player, SceneData data,
        string scene, out ICollectableUIMsgItem popup)
    {
        popup = null!;
        if (!UnlockProgress.CanApplyRemote(source.Scene, manager, player, scene,
                source.AllowNativeScene || source.UsesWeaverAbilityShrine) ||
            HasClaim(source, player)) return false;

        PlayMakerFSM? shrine = null;
        if (source.UsesWeaverAbilityShrine &&
            !UnlockProgress.TryGetIdleShrine(source.Scene, GameManager.GetBaseSceneName(scene), out shrine))
            return false;

        manager.SetPlayerDataBool(source.Flag, true);
        if (!HasClaim(source, player)) return false;

        if (source.RemoteReceipt != null) SetReceipt(source.RemoteReceipt, true, data);
        if (source.GuardsTimePasses)
            SetReceipt(source.RemoteOnlyKey, true, data);

        shrine?.SetState("Ability Collected");
        popup = new MovementPopup(source);
        return true;
    }

    internal static void ReconcileNativeArrival(string scene, PlayerData player, SceneData data, Action<string>? log)
    {
        string baseScene = GameManager.GetBaseSceneName(scene);
        foreach (var source in ProgressCatalog.MovementAbilities)
            if (source.GuardsTimePasses) ClearOnArrival(source.Id, source.RemoteOnlyKey);
        // Protocol 52 could set this marker before the native Pinstress visit.
        ClearOnArrival(ProgressId.NeedleStrike, $"RemoteAbility/{ProgressId.NeedleStrike}");

        void ClearOnArrival(ProgressId id, string marker)
        {
            if (!StoryGateRules.ShouldClearRemoteOnlyMarker(id, baseScene, player.completedSuperJumpSequence) ||
                !data.PersistentBools.GetValueOrDefault(ProgressCatalog.ReceiptScene, marker)) return;

            SetReceipt(marker, false, data);
            log?.Invoke($"[progress] storyGate.remoteOnlyCleared id={id} scene={baseScene}");
        }
    }

    private static void SetReceipt(string id, bool value, SceneData data) =>
        data.PersistentBools.SetValue(new PersistentItemData<bool>
        {
            SceneName = ProgressCatalog.ReceiptScene,
            ID = id,
            Value = value
        });

    private sealed class MovementPopup : ICollectableUIMsgItem, IInventoryAtlasPopup
    {
        private readonly MovementSource source;
        private Sprite? icon;

        internal MovementPopup(MovementSource source) => this.source = source;

        bool IInventoryAtlasPopup.TryPrepare(out string? failure) =>
            NativeInventoryAtlas.TryGetSprite(source.Icon, out icon, out failure);

        public Sprite GetUIMsgSprite() => icon!;
        public string GetUIMsgName() => new LocalisedString("UI", source.NameKey);
        public float GetUIMsgIconScale() => 1f;
        public bool HasUpgradeIcon() => false;
        public UnityEngine.Object GetRepresentingObject() => null!;
    }
}
#endif

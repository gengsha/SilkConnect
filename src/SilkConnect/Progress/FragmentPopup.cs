#if WITH_SSMP
using TeamCherry.Localization;
using UnityEngine;

namespace SilkConnect.Progress;

// The pickup animations mutate the save. This item only provides art and text
// to the general acquisition popup.
internal sealed class FragmentPopup : ICollectableUIMsgItem, IInventoryAtlasPopup
{
    private const string MaskSprite = "Hornet_Spool_Upgrade_Shop_Icon_Heart";
    private const string SpoolSprite = "Hornet_Spool_Upgrade_Shop_Icon";
    private readonly FragmentKind kind;
    private readonly bool upgraded;
    private Sprite? icon;

    internal FragmentPopup(FragmentKind kind, bool upgraded) => (this.kind, this.upgraded) = (kind, upgraded);

    bool IInventoryAtlasPopup.TryPrepare(out string? failure) =>
        NativeInventoryAtlas.TryGetSprite(kind == FragmentKind.Mask ? MaskSprite : SpoolSprite, out icon, out failure);

    public Sprite GetUIMsgSprite() => icon!;

    public string GetUIMsgName() => new LocalisedString("UI", kind == FragmentKind.Mask
        ? upgraded ? "INV_NAME_HEART_PIECE_FULL" : "INV_NAME_HEART_PIECE_1"
        : upgraded ? "INV_NAME_SPOOL_PIECE_FULL" : "INV_NAME_SPOOL_PIECE_HALF");

    public float GetUIMsgIconScale() => 1f;
    public bool HasUpgradeIcon() => upgraded;
    public UnityEngine.Object GetRepresentingObject() => null!;
}
#endif

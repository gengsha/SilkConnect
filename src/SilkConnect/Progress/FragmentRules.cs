namespace SilkConnect.Progress;

internal enum UnionGrantBlock { None, AtCap, InvalidNativeState, MissingReceipts, ExcessReceipts }

internal static class FragmentRules
{
    internal static int Threshold(FragmentKind kind) => kind == FragmentKind.Mask ? 4 : 2;
    internal static int BaseLimit(FragmentKind kind) => kind == FragmentKind.Mask ? 5 : 9;
    internal static int SourceLimit(FragmentKind kind) => kind == FragmentKind.Mask ? 20 : 18;
    internal static int UpgradeCap(UpgradeKind kind) => kind == UpgradeKind.ToolPouch ? 4 : 4;

    internal static int TotalCount(FragmentKind kind, int permanentLimit, int remainder)
    {
        int threshold = Threshold(kind);
        return (permanentLimit - BaseLimit(kind)) * threshold + remainder;
    }

    internal static bool CanAdd(FragmentKind kind, int permanentLimit, int remainder, int knownReceipts) =>
        GrantBlock(kind, permanentLimit, remainder, knownReceipts) == UnionGrantBlock.None;

    internal static UnionGrantBlock GrantBlock(FragmentKind kind, int permanentLimit, int remainder, int knownReceipts)
    {
        int threshold = Threshold(kind);
        int baseline = BaseLimit(kind), cap = SourceLimit(kind);
        if (permanentLimit < baseline || permanentLimit > baseline + cap / threshold || remainder < 0 || remainder >= threshold)
            return UnionGrantBlock.InvalidNativeState;
        return CountBlock(TotalCount(kind, permanentLimit, remainder), knownReceipts, cap);
    }

    internal static (int NextLimit, int NextRemainder, bool Upgraded) StepAdd(FragmentKind kind, int permanentLimit, int remainder)
    {
        int threshold = Threshold(kind);
        bool upgraded = remainder + 1 == threshold;
        return (upgraded ? permanentLimit + 1 : permanentLimit, upgraded ? 0 : remainder + 1, upgraded);
    }

    internal static bool CanAddUpgrade(UpgradeKind kind, int currentLevel, int knownReceipts) =>
        UpgradeBlock(kind, currentLevel, knownReceipts) == UnionGrantBlock.None;

    internal static UnionGrantBlock UpgradeBlock(UpgradeKind kind, int currentLevel, int knownReceipts) =>
        CountBlock(currentLevel, knownReceipts, UpgradeCap(kind));

    internal static int CountRetiredBellhartPouch(bool purchased, bool coopReceipt) => purchased || coopReceipt ? 1 : 0;

    private static UnionGrantBlock CountBlock(int actual, int known, int cap)
    {
        if (actual < 0 || actual > cap) return UnionGrantBlock.InvalidNativeState;
        if (actual == cap) return UnionGrantBlock.AtCap;
        if (actual > known) return UnionGrantBlock.MissingReceipts;
        if (actual < known) return UnionGrantBlock.ExcessReceipts;
        return UnionGrantBlock.None;
    }
}

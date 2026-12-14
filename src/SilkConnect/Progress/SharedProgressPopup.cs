#if WITH_SSMP
using System.Linq;
using System.Text.RegularExpressions;
using TeamCherry.Localization;
using UnityEngine;

namespace SilkConnect.Progress;

// Presentation for shared progress that has no native acquisition item.
internal sealed class SharedProgressPopup : ICollectableUIMsgItem, IInventoryAtlasPopup
{
    private const string GenericIcon = "Hornet_Inv_pane_icons_0002_wish";
    private const string TravelIcon = "T_Compass";
    private readonly string name;
    private readonly string spriteName;
    private Sprite? icon;

    private SharedProgressPopup(string name, string spriteName, Sprite? icon = null) =>
        (this.name, this.spriteName, this.icon) = (name, spriteName, icon);

    internal static SharedProgressPopup Create(ProgressId id, string? nativeName = null)
    {
        if (!string.IsNullOrWhiteSpace(nativeName)) return new(nativeName!, GenericIcon);

        switch (id)
        {
            case ProgressId.NeedleStrike:
                return Learn("UI", "INV_NAME_SKILL_CHARGESLASH", "Needle Strike", "Hornet_Inv_pane_icons_0003_needle_sharpened");
            case ProgressId.ElegyOfTheDeep:
                return Learn("UI", "INV_NAME_SKILL_MEMORY_MELODY", "Elegy of the Deep", "QI_Main_0000_1_weave");
            case ProgressId.BeastlingCall:
                return Learn("UI", "INV_NAME_SKILL_BELLBEAST_MELODY", "Beastling Call", "QI_Main_bell_beast");
            case ProgressId.MelodyArchitect:
                return new(Text("Quests", "SQ_MELODY_ARCHITECT_NAME", "Architect’s Melody"), "QI_Main__0001_architect_lit");
            case ProgressId.MelodyConductor:
                return new(Text("Quests", "SQ_MELODY_CONDUCTOR_NAME", "Conductor’s Melody"), "QI_Main__0000_conductor_lit");
            case ProgressId.MelodyLibrarian:
                return new(Text("Quests", "SQ_MELODY_LIBRARIAN_NAME", "Vaultkeeper’s Melody"), "QI_Main__0002_librarian_lit");
            case ProgressId.Journal:
                return new(Text("UI", "INV_NAME_JOURNAL", "Hunter’s Journal"), "Hornet_Inv_pane_icons_0003_journal");
            case ProgressId.BaySubmersible:
                return new(Text("Bay", "BAY_SUBMERSIBLE", "Seaswimmer"), TravelIcon);
            case ProgressId.BaySubmersibleShells:
                return new(Phrase("Seaswimmer shells installed", "泅海号已安装贝壳", "泅海號已安裝貝殼"), TravelIcon);
            case ProgressId.BayReturnWall:
                return new(Phrase("Bay return passage opened", "海湾回程通道已打开", "海灣回程通道已打開"), TravelIcon);
            case ProgressId.BayDiscoveredReef:
                return Destination("BAY_REEF", "Sharpshoal Reef");
            case ProgressId.BayDiscoveredRaft:
                return Destination("BAY_RAFT", Phrase("Raft", "木筏", "木筏"));
            case ProgressId.BayDiscoveredBlue:
                return Destination("BAY_BLUEISLAND", "Gamorga");
            case ProgressId.BayDiscoveredFort:
                return Destination("BAY_FORT", "Scourer’s Fort");
            case ProgressId.BayDiscoveredMansion:
                return Destination("BAY_MANSION", "Saltbreak Manor");
        }

        if (id == ProgressId.GreatGourmandCompleted) return Quest(GourmandProgress.QuestName);
        if (QuestCatalog.TryGetById(id, out var quest)) return Quest(quest.Name);
        if (ProgressCatalog.Fleas.Any(source => source.Id == id))
            return new(Phrase("Flea rescued", "跳蚤已获救", "跳蚤已獲救"), "QI_Flea");

        foreach (var deposit in ProgressCatalog.ReelbugDeposits)
        {
            if (deposit.Id != id) continue;
            var title = Phrase("Reelbug deposited", "已存入卷虫", "已存入卷蟲");
            if (CollectableItemManager.GetItemByName(deposit.Asset) is CollectableItemReelbug reelbug &&
                ((ICollectableUIMsgItem)reelbug).GetUIMsgName() is { Length: > 0 } species)
                title += " · " + species;
            return new(title, "QI_gather");
        }

        if (ProgressCatalog.Bellways.Any(source => source.Id == id))
            return Facility(id, Phrase("Bellway opened", "钟道已开启", "鐘道已開啟"), "pin_stag_station_shop_icon");
        if (ProgressCatalog.Tubes.Any(source => source.Id == id))
            return Facility(id, Phrase("Tube station opened", "管道站已开启", "管道站已開啟"), "pin_tube_station_shop_icon");
        if (ProgressCatalog.Benches.Any(source => source.Id == id))
            return Facility(id, Phrase("Bench unlocked", "长椅已解锁", "長椅已解鎖"), "pin_bench_shop_icon");

        return new(ReadableId(id), GenericIcon);
    }

    private static SharedProgressPopup Learn(string sheet, string key, string fallback, string sprite) =>
        new(Text(sheet, key, fallback) + Phrase(" (available to learn)", "（可学习）", "（可學習）"), sprite);

    private static SharedProgressPopup Destination(string key, string fallback) =>
        new(Phrase("Destination discovered", "已发现航点", "已發現航點") + " · " + Text("Bay", key, fallback), TravelIcon);

    private static SharedProgressPopup Quest(string asset)
    {
        var quest = QuestManager.GetQuest(asset);
        string title = quest != null ? (string)quest.DisplayName : asset;
        return new(Phrase("Quest completed", "任务已完成", "任務已完成") + " · " + title,
            GenericIcon, quest != null ? quest.GetPopupIcon() : null);
    }

    private static SharedProgressPopup Facility(ProgressId id, string title, string icon)
    {
        string zone = id switch
        {
            ProgressId.BellwayDeepDocks or ProgressId.BenchDeepDocks => "DOCKS",
            ProgressId.BellwayFarFields or ProgressId.BenchFarFieldsBellway or ProgressId.BenchFarFieldsEast => "WILDS",
            ProgressId.BellwayGreymoor => "GREYMOOR",
            ProgressId.BellwayBellhart => "BELLTOWN",
            ProgressId.BellwayBlastedSteps or ProgressId.BenchBlastedStepsBellway or ProgressId.BenchBlastedSteps => "JUDGE_STEPS",
            ProgressId.BellwayCitadel or ProgressId.TubeGrandBellway => "CITADEL_STATION",
            ProgressId.BellwaySlab or ProgressId.BenchSlabBellway => "THE_SLAB",
            ProgressId.BellwayShellwood or ProgressId.BenchShellwoodWest or ProgressId.BenchShellwoodEast => "SHELLWOOD_THICKET",
            ProgressId.BellwayBilewater or ProgressId.BenchBilewaterBellway => "SWAMP",
            ProgressId.BellwayPutrifiedDucts or ProgressId.BenchPutrifiedDuctsBellway => "AQUEDUCT",
            ProgressId.TubeChoralChambers or ProgressId.BenchChoralChambers => "HIGH_HALLS",
            ProgressId.TubeUnderworks => "UNDERSTORE",
            ProgressId.TubeHighHalls => "HANG",
            ProgressId.TubeSongclave => "ENCLAVE",
            ProgressId.TubeMemorium => "ARBORIUM",
            ProgressId.BenchMossGrotto => "MOSS_CAVE",
            _ => ""
        };
        return new(title + " · " + Text("Map Zones", zone, ReadableId(id)), icon);
    }

    private static string ReadableId(ProgressId id) => Regex.Replace(id.ToString(), "(?<=[a-z0-9])(?=[A-Z])", " ");
    private static string Text(string sheet, string key, string fallback) => Language.Has(key, sheet)
        ? Language.Get(key, sheet) : fallback;

    private static string Phrase(string english, string chinese, string traditional) => Language.CurrentLanguage().ToString() switch
    {
        "ZH" => chinese,
        "ZH_TW" => traditional,
        _ => english
    };

    bool IInventoryAtlasPopup.TryPrepare(out string? failure)
    {
        failure = null;
        if (icon != null || NativeInventoryAtlas.TryGetSprite(spriteName, out icon, out failure)) return true;
        if (failure == null) return false;
        if (spriteName != GenericIcon && NativeInventoryAtlas.TryGetSprite(GenericIcon, out icon, out failure)) return true;
        return failure != null; // Even if both art lookups fail, the native popup can show the name.
    }

    public Sprite GetUIMsgSprite() => icon!;
    public string GetUIMsgName() => name;
    public float GetUIMsgIconScale() => 1f;
    public bool HasUpgradeIcon() => false;
    public UnityEngine.Object GetRepresentingObject() => null!;
}
#endif

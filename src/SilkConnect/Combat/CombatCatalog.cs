#if WITH_SSMP
namespace SilkConnect.Combat;

internal static class CombatCatalog
{
    internal const string CrawlerScene = "Tut_02";
    internal const string CrawlerPath = "MossBone Crawler (1)[0]";
    internal const string GloomflyScene = "Abyss_02";
    internal const string CocoonPath = "Gloomfly Cocoon S (3)[0]";
    internal const string GloomflyVariable = "Gloomfly";
    internal const string MotherScene = "Tut_03";
    internal const string MotherPath = "Black Thread States[0]/Normal World[0]/Battle Scene[0]/Wave 1[0]/Mossbone Mother[0]";
    internal const ulong Mother = 2;
    internal const ulong Crawler = 1;
    internal const string CollectorScene = "Mosstown_02";
    internal const string CollectorPath = "Aspid Collector[0]";
    internal const string GlobPrefab = "Glob Bullet";
    internal const ulong Collector = 3;
    internal const ulong Gloomfly = 1UL << 63;

    // 10c:e0012–e0015. These are scene-world actors with stable authored paths.
    internal const string BlueAngelScene = "Bay_Cave_10";
    internal static bool IsBlueAngelHeatseeker(string scene, string prefab) => scene == BlueAngelScene &&
        prefab is "BlueAngel Heatseeker" or "BlueAngel Heatseeker Storm Variant";
    internal const string BlueAngelRoot = "Boss Scene[0]";
    internal const string BlueAngelPath = BlueAngelRoot + "/Blue Angel[0]";
    internal const string BlueAngelBubblePath = BlueAngelRoot + "/Blue Angel Bubble[0]";
    internal const string BlueAngelWater = BlueAngelRoot + "/Surface Water Region Control[0]";
    internal const string BlueAngelPlatforms = BlueAngelRoot + "/Drop Plat Control[0]";
    internal const string BlueAngelDefeated = "defeatedBlueAngel";

    internal static ulong Entity(string scene) => scene switch
    {
        CrawlerScene => Crawler,
        GloomflyScene => Gloomfly,
        MotherScene => Mother,
        CollectorScene => Collector,
        _ => 0
    };

    internal static int MaxHp(ulong entity) => entity switch
    {
        Crawler => 10,
        Gloomfly => 50,
        Mother => 120,
        Collector => 15,
        _ => 0
    };
}
#endif

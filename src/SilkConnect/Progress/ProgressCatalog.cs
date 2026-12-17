using System;
using System.Collections.Generic;
using System.Linq;

namespace SilkConnect.Progress;

// Append IDs, never renumber them. Several sources may grant the same item.
internal enum ProgressId : ushort
{
    None = 0,
    Journal = 1,
    CoralBellshrineKey = 2,
    BlastedStepsCraftmetal = 3,
    UnderworksCraftmetal = 4,
    WhisperingVaultsPaleOil = 5,
    GreatGourmandCompleted = 6,
    GreatGourmandPaleOil = 7,
    DeepDocksCraftmetal = 8,
    SpoolArborium_09 = 40,
    SpoolBone_11b = 41,
    SpoolBone_East_13 = 42,
    MaskBone_East_20 = 43,
    MaskBone_East_LavaChallenge = 44,
    SpoolCog_07 = 45,
    MaskCoral_19b = 46,
    MaskCrawl_02 = 47,
    SpoolDock_03c = 48,
    MaskDock_08 = 49,
    SpoolGreymoor_02 = 50,
    SpoolHang_03_top = 51,
    MaskLibrary_05 = 52,
    SpoolLibrary_11b = 53,
    SpoolPeak_01 = 54,
    MaskPeak_04c = 55,
    MaskPeak_06 = 56,
    MaskShadow_13 = 57,
    MaskShellwood_14 = 58,
    MaskSlab_17 = 59,
    MaskSong_09 = 60,
    SpoolSong_19_entrance = 61,
    SpoolUnder_10 = 62,
    SpoolWard_01 = 63,
    MaskWeave_05b = 64,
    SpoolWeave_11 = 65,
    MaskWisp_07 = 66,
    AqueductCraftmetal = 67,
    BonebottomCraftmetal = 68,
    WispThicketCraftmetal = 69,
    MemoryLocketAnt_20 = 70,
    MemoryLocketArborium_05 = 71,
    MemoryLocketBelltown = 72,
    MemoryLocketBellway_City = 73,
    MemoryLocketBone_East_25 = 74,
    MemoryLocketCoral_02 = 75,
    MemoryLocketCoral_23 = 76,
    MemoryLocketCrawl_09 = 77,
    MemoryLocketDock_13 = 78,
    MemoryLocketGreymoor_16 = 79,
    MemoryLocketHalfway_01 = 80,
    MemoryLocketLibrary_08 = 81,
    MemoryLocketShadow_20 = 82,
    MemoryLocketShadow_27 = 83,
    MemoryLocketSlab_Cell_Quiet = 84,
    MemoryLocketUnder_08 = 85,
    FleaBone_06 = 100,
    FleaDock_16 = 101,
    FleaBone_East_05 = 102,
    FleaBone_East_17b = 103,
    FleaAnt_03 = 104,
    FleaGreymoor_15b = 105,
    FleaGreymoor_06 = 106,
    FleaShellwood_03 = 107,
    FleaBone_East_10_Church = 108,
    FleaCoral_35 = 109,
    FleaDust_12 = 110,
    FleaDust_09 = 111,
    FleaBelltown_04 = 112,
    FleaCrawl_06 = 113,
    FleaSlab_Cell = 114,
    FleaShadow_28 = 115,
    FleaDock_03d = 116,
    FleaUnder_23 = 117,
    FleaShadow_10 = 118,
    FleaSong_14 = 119,
    FleaCoral_24 = 120,
    FleaPeak_05c = 121,
    FleaLibrary_09 = 122,
    FleaSong_11 = 123,
    FleaLibrary_01 = 124,
    FleaUnder_21 = 125,
    FleaSlab_06 = 126,
    Silkspear = 140,
    ThreadStorm = 141,
    Sharpdart = 142,
    CrossStitch = 143,
    RuneRage = 144,
    PaleNails = 145,
    CrestWanderer = 146,
    CrestReaper = 147,
    CrestBeast = 148,
    CrestArchitect = 149,
    CrestShaman = 150,
    CrestWitch = 151,
    DivingBellKey = 152,
    SilkSoar = 153,
    SwiftStep = 154,
    ClingGrip = 155,
    Clawline = 156,
    FaydownCloak = 157,
    Needolin = 158,
    MapMossGrotto = 200,
    MapFarFields = 201,
    MapMarrow = 202,
    MapDeepDocks = 203,
    MapGreymoor = 204,
    MapBellhart = 205,
    MapShellwood = 206,
    MapWormways = 207,
    MapHuntersMarch = 208,
    MapBlastedSteps = 209,
    MapSinnersRoad = 210,
    MapMountFay = 211,
    MapSandsOfKarak = 212,
    MapBilewater = 213,
    BellwayDeepDocks = 220,
    BellwayFarFields = 221,
    BellwayGreymoor = 222,
    BellwayBellhart = 223,
    BellwayBlastedSteps = 224,
    BellwayCitadel = 225,
    BellwaySlab = 226,
    BellwayShellwood = 227,
    BellwayBilewater = 228,
    BellwayPutrifiedDucts = 229,
    BenchFarFieldsBellway = 240,
    BenchBlastedStepsBellway = 241,
    BenchPutrifiedDuctsBellway = 242,
    BenchSlabBellway = 243,
    BenchBilewaterBellway = 244,
    BenchMossGrotto = 245,
    BenchFarFieldsEast = 246,
    BenchBlastedSteps = 247,
    BenchDeepDocks = 248,
    BenchChoralChambers = 249,
    BenchShellwoodWest = 250,
    BenchShellwoodEast = 251,

    // Protocol 26: remaining world pickups (special/multi-variant)
    SinnerRoadSimpleKey = 260,
    FleaFestivalPaleOil = 261,
    Bone18MemoryLocket = 262,
    Bone10MemoryLocket = 263,

    // Protocol 26: shop collectables & unique keys
    BonebottomSimpleKey = 270,
    SongclaveSimpleKey = 271,
    BonebottomShopCraftmetal = 272,
    SongclaveShopCraftmetal = 273,
    BellhartShopMemoryLocket = 274,
    PilgrimsRestShopMemoryLocket = 275,
    ArchitectKey = 276,
    WardKey = 277,

    // Protocol 26: Tool Pouch & Tool Kit upgrades (4 + 4)
    ToolPouchPilgrimsRest = 280,
    // Deprecated unused orphan Belltown Tool Pouch asset; kept in enum to avoid renumbering.
    ToolPouchBellhart = 281,
    ToolPouchJournal = 282,
    ToolPouchPinGallery = 283,
    ToolKitForge = 284,
    ToolKitArchitect = 285,
    ToolKitGrindle = 286,
    ToolKitCrowFeathers = 287,

    // Protocol 26: remaining Mask Shards (completing 20/20)
    MaskShopBonebottom = 290,
    MaskShopSongclave = 291,
    MaskQuestAntTrapper = 292,
    MaskQuestBeastflyHunt = 293,
    MaskQuestDestroyThreadCores = 294,
    MaskQuestSprintmasterRace = 295,

    // Protocol 26: remaining Spool Fragments (completing 18/18)
    SpoolShopBellhart = 300,
    SpoolShopSongclave = 301,
    SpoolShopGrindle = 302,
    SpoolCaravanJudge = 303,
    SpoolQuestSaveSherma = 304,

    // Protocol 26: permanent Red / Blue / Yellow Tool unlocks (55 tools)
    ToolCogworkFlier = 320,
    ToolCogworkSaw = 321,
    ToolConchDrill = 322,
    ToolCurveClaws = 323,
    ToolCurveClawsUpgraded = 324,
    ToolDustpilo = 325,
    ToolFleaBrew = 326,
    ToolFlintstone = 327,
    ToolHarpoon = 328,
    ToolLifebloodSyringe = 329,
    ToolLightningRod = 330,
    ToolPimpilo = 331,
    ToolRosaryCannon = 332,
    ToolScrewAttack = 333,
    ToolShakraRing = 334,
    ToolStingShard = 335,
    ToolStraightPin = 336,
    ToolTack = 337,
    ToolTriPin = 338,
    ToolBellBind = 339,
    ToolBrollySpike = 340,
    ToolDazzleBind = 341,
    ToolDazzleBindUpgraded = 342,
    ToolFleaCharm = 343,
    ToolFracturedMask = 344,
    ToolLavaCharm = 345,
    ToolLongneedle = 346,
    ToolMaggotCharm = 347,
    ToolMosscreep1 = 348,
    ToolMosscreep2 = 349,
    ToolMultibind = 350,
    ToolPinstress = 351,
    ToolPoisonPouch = 352,
    ToolQuickSling = 353,
    ToolQuickbind = 354,
    ToolReserveBind = 355,
    ToolRevengeCrystal = 356,
    ToolSpoolExtender = 357,
    ToolThiefClaw = 358,
    ToolWhiteRing = 359,
    ToolWispLantern = 360,
    ToolZapImbuement = 361,
    ToolBarbedWire = 362,
    ToolBoneNecklace = 363,
    ToolCompass = 364,
    ToolDeadMansPurse = 365,
    ToolMagnetiteDice = 366,
    ToolMusicianCharm = 367,
    ToolRosaryMagnet = 368,
    ToolScuttlebrace = 369,
    ToolShellSatchel = 370,
    ToolSprintmaster = 371,
    ToolThiefCharm = 372,
    ToolWallcling = 373,
    ToolWeightedAnklet = 374,
    ToolDeepPearl = 375,

    // Remaining 14 non-Shakra world maps (completing 28/28 Has*Map)
    MapUnderworks = 400,
    MapAbyss = 401,
    MapVerdania = 402,
    MapGrandGate = 403,
    MapHighHalls = 404,
    MapCogworkCore = 405,
    MapCradle = 406,
    MapWeavenestAtla = 407,
    MapPutrifiedDucts = 408,
    MapMemorium = 409,
    MapSlab = 410,
    MapWhiteward = 411,
    MapWhisperingVaults = 412,
    MapChoralChambers = 413,

    // Citadel pneumatic tube stations (6/6 paid Unlocked*Tube stations; Tube_Hub is open by default)
    TubeChoralChambers = 420,
    TubeUnderworks = 421,
    TubeGrandBellway = 422,
    TubeHighHalls = 423,
    TubeSongclave = 424,
    TubeMemorium = 425,

    // Special flea rescues counted in FleasCollected Target pdBools (completing 30/30 fleas)
    FleaCaravanLech = 430,
    FleaTroupeHunterWild = 431,
    FleaGiantFlea = 432,

    // Story/progression-gated permanent abilities (eligibility receipts only; native grant stays local)
    DriftersCloak = 440,
    NeedleStrike = 441,
    ElegyOfTheDeep = 442,
    BeastlingCall = 443,

    // General Quest Sync: 46 AcceptGatedSettle wishes (500..545)
    QuestAntTrapper = 500,
    QuestBeastflyHunt = 501,
    QuestBelltownHouseStart = 502,
    QuestBelltownHouseMid = 503,
    QuestBroodmotherHunt = 504,
    QuestBuildingMaterials = 505,
    QuestBuildingMaterialsBridge = 506,
    QuestBuildingMaterialsStatue = 507,
    QuestCrowFeathersPre = 508,
    QuestCrowFeathers = 509,
    QuestDestroyThreadCores = 510,
    QuestExtractorBlue = 511,
    QuestExtractorBlueWorms = 512,
    QuestFinePins = 513,
    QuestGarmondBlackThreaded = 514,
    QuestHuntress = 515,
    QuestHuntressRunt = 516,
    QuestJournal = 517,
    QuestMossberryCollectionPre = 518,
    QuestMossberryCollection1 = 519,
    QuestMrMushroom = 520,
    QuestPilgrimRags = 521,
    QuestPinstressBattlePre = 522,
    QuestPinstressBattle = 523,
    QuestRoachKilling = 524,
    QuestRockRollers = 525,
    QuestSaveCityMerchant = 526,
    QuestSaveCityMerchantBridge = 527,
    QuestSaveCourierShort = 528,
    QuestSaveCourierTall = 529,
    QuestSaveSherma = 530,
    QuestSaveTheFleasPre = 531,
    QuestSaveTheFleas = 532,
    QuestShakraFinal = 533,
    QuestShellFlowers = 534,
    QuestShinyBellGoomba = 535,
    QuestSkullKing = 536,
    QuestSongKnight = 537,
    QuestSongPilgrimCloaks = 538,
    QuestSongclaveDonation1 = 539,
    QuestSongclaveDonation2 = 540,
    QuestSprintmasterPre = 541,
    QuestSprintmasterRace = 542,
    QuestSteelSentinel = 543,
    QuestSteelSentinelPt2 = 544,
    QuestTormentedTrobbio = 545,

    // General Quest Sync: 8 LocalStoryGate wishes (546..553; recorded in room set, settled locally)
    QuestPinsmithsTools = 546,
    QuestBrollyGet = 547,
    QuestDoctorCurseCure = 548,
    QuestFleaGamesPre = 549,
    QuestFleaGames = 550,
    QuestSoulSnarePre = 551,
    QuestSoulSnare = 552,
    QuestWoodWitchCurse = 553,

    // General Quest Sync: 20 LocalStoryGate MainQuests (554..573; recorded in room set, native story gates stay local)
    QuestMainBellbeastRescue = 554,
    QuestMainBlackThreadPt0 = 555,
    QuestMainBlackThreadPt1Shamans = 556,
    QuestMainDivingBellPt1Inspect = 557,
    QuestMainDivingBellPt2Ballow = 558,
    QuestMainDivingBellPt3Descend = 559,
    QuestMainBlackThreadPt2Abyss = 560,
    QuestMainBlackThreadPt3Escape = 561,
    QuestMainBlackThreadPt4Return = 562,
    QuestMainBlackThreadPt5Heart = 563,
    QuestMainBlackThreadPt6Flower = 564,
    QuestMainCitadelSeeker = 565,
    QuestMainCitadelInvestigate = 566,
    QuestMainCitadelAscent = 567,
    QuestMainCitadelAscentMelodies = 568,
    QuestMainCitadelAscentLift = 569,
    QuestMainCitadelAscentSilkDefeat = 570,
    QuestMainGrandGateBellshrines = 571,
    QuestMainSilkDefeatSnare = 572,
    QuestMainTheThreadspunTown = 573,

    // Story Gates: Slab Keys (independent HasSlabKeyA/B/C sources sharing the native Slab Key keyring)
    SlabKeyA = 580,
    SlabKeyB = 581,
    SlabKeyC = 582,

    // Three independent Melody ownership flags. The lift has its own native progression.
    MelodyArchitect = 583,
    MelodyConductor = 584,
    MelodyLibrarian = 585,

    // Policy boundary fixes (2026-12-02): real Fleatopia Caravan Tool Pouch source & Broken SilkShot pickup
    ToolPouchCaravan = 586,
    BrokenSilkShot = 587,
    KelpWayfinderStone = 588,

    BayTownMap = 589,
    BaySeaMap = 590,
    BayKelpForestMap = 591,
    BayFortMap = 592,
    BayGalleonMap = 593,
    BlueIslandMap = 594,
    ToolTreasureTracker = 595,
    ToolSaltSatchel = 596,
    ToolLinecaster = 597,
    BaySimpleKey = 598,
    BayShopMemoryLocket = 599,
    BayIslandLabKey = 600,
    FortCellKey = 601,
    MansionBedroomKey = 602,
    BaySubmersible = 603,
    BaySubmersibleShells = 604,
    BayDiscoveredReef = 605,
    BayDiscoveredRaft = 606,
    BayDiscoveredBlue = 607,
    BayDiscoveredFort = 608,
    BayDiscoveredMansion = 609,
    CrestSeafarer = 610,
    QuestBayCrest = 611,
    QuestBayCrestPt2 = 612,
    QuestBayCrestPt3 = 613,
    QuestBayFinalTreasurePre = 614,
    QuestBayFinalTreasure = 615,
    QuestBayFinalTreasure2 = 616,
    QuestBayFinalTreasureFinal = 617,
    QuestGiantGullHuntPre = 618,
    QuestGiantGullHunt = 619,
    QuestCourierBayAccessPre = 620,
    QuestCourierBayAccess = 621,
    QuestCourierBayAccessPt2 = 622,
    QuestBayGullEggs = 623,
    QuestBayDonation1 = 624,
    QuestBayDonation2 = 625,
    QuestRetrieveFishingHooks = 626,
    QuestObtainLightningShield = 627,
    QuestBayLinecaster = 628,
    CrestSeafarerUpgrade = 629,
    BayReturnWall = 630,

    // Stable IDs for the native ReelbugsDeposited collection.
    ReelbugAngel = 631,
    ReelbugBlueJelly = 632,
    ReelbugBluePrawn = 633,
    ReelbugBlueTock = 634,
    ReelbugBoneBasic = 635,
    ReelbugBoneUrchin = 636,
    ReelbugBoneWormTiny = 637,
    ReelbugBoneWorm = 638,
    ReelbugCauldronBug = 639,
    ReelbugChunky = 640,
    ReelbugCloverleaf = 641,
    ReelbugCoralnut = 642,
    ReelbugCucumber = 643,
    ReelbugDeepFly = 644,
    ReelbugDeepJelly = 645,
    ReelbugDeepWorm = 646,
    ReelbugDragonfly = 647,
    ReelbugFlit = 648,
    ReelbugGoldSpindle = 649,
    ReelbugGoldsack = 650,
    ReelbugGourd = 651,
    ReelbugGrandIceflake = 652,
    ReelbugGrandJelly = 653,
    ReelbugGreyrag = 654,
    ReelbugHermitBasic = 655,
    ReelbugHermitPod = 656,
    ReelbugHermitPoint = 657,
    ReelbugIceflake = 658,
    ReelbugIceshard = 659,
    ReelbugJelly = 660,
    ReelbugKelpJelly = 661,
    ReelbugKite = 662,
    ReelbugLongKite = 663,
    ReelbugMosquitoLarva = 664,
    ReelbugMosquitoSpitLarva = 665,
    ReelbugMoss = 666,
    ReelbugMuckbaby = 667,
    ReelbugMucklip = 668,
    ReelbugPondskater = 669,
    ReelbugPrawnBaby = 670,
    ReelbugRedCrab = 671,
    ReelbugRedleaf = 672,
    ReelbugRedwing = 673,
    ReelbugRockGlow = 674,
    ReelbugRock = 675,
    ReelbugSail = 676,
    ReelbugScuttler = 677,
    ReelbugSeaCrab = 678,
    ReelbugSeaSlug = 679,
    ReelbugSeahorse = 680,
    ReelbugServitor = 681,
    ReelbugShardswimmer = 682,
    ReelbugSpindle = 683,
    ReelbugStickInsect = 684,
    ReelbugSwampWorm = 685,
    ReelbugTarSlug = 686,
    ReelbugUrchin = 687,
    ReelbugWhiteFlit = 688,
    ReelbugWispcroak = 689,
    ReelbugWorm = 690,
    LastJudgeGate = 691,
    SilkHeartLevel1 = 692,
    SilkHeartLevel2 = 693,
    SilkHeartLevel3 = 694,

    // Tier 1 direct safe Bosses (700..729)
    BossMossMother = 700,
    BossTwinMossMothers = 701,
    BossLaceGrotto = 702,
    BossSkullKing = 703,
    BossMoorwing = 704,
    BossSplinterQueen = 705,
    BossSavageBeastfly = 706,
    BossSavageBeastflyRematch = 707,
    BossAntTrapper = 708,
    BossDockForemen = 709,
    BossPhantom = 710,
    BossCoralDrillers = 711,
    BossCoralDrillerSolo = 712,
    BossVoltvyrm = 713,
    BossGreyWarrior = 714,
    BossLostGarmond = 715,
    BossTrobbio = 716,
    BossTormentedTrobbio = 717,
    BossSwampShaman = 718,
    BossRoachkeeperChef = 719,
    BossBroodmother = 720,
    BossCrawfather = 721,
    BossSecondSentinel = 722,
    BossWispPyreEffigy = 723,
    BossSeth = 724,
    BossRoofCrab = 725,
    BossBlueAngel = 726,
    BossKelpPirateCrew = 727,
    BossBayFort08KelpPirate = 728,
    BossBayGull = 729,

    // Tier 2 guarded roadblock story / world-state Bosses (730..737)
    BossCogworkDancers = 730,
    BossWidow = 731,
    BossBellBeast = 732,
    BossSongGolem = 733,
    BossWardConductor = 734,
    BossLaceTower = 735,
    BossBayTownAssault = 736,
    BossBonetownSkullKing = 737,

    // Standalone PlayerData-bool BattleScene arenas (740..754)
    ArenaAnt04 = 740,
    ArenaAnt21Init = 741,
    ArenaBayFort04 = 742,
    ArenaBayCrashedAirship = 743,
    ArenaCog10Abyss = 744,
    ArenaDust03 = 745,
    ArenaDust11SilkFarm = 746,
    ArenaDust11AbyssCores = 747,
    ArenaGreymoor04 = 748,
    ArenaHang04Forum = 749,
    ArenaLibrary02Entry = 750,
    ArenaLibrary02Acolyte = 751,
    ArenaShellgravePlinney = 752,
    ArenaSong04 = 753,
    ArenaUnder07 = 754,

    // Standalone PersistentBoolItem BattleScene arenas (760..785)
    ArenaAnt02 = 760,
    ArenaAnt04BlackThread = 761,
    ArenaAnt05b = 762,
    ArenaAnt21Extra = 763,
    ArenaArborium07 = 764,
    ArenaBayShip06 = 765,
    ArenaBayShip08 = 766,
    ArenaBone01 = 767,
    ArenaBoneEast25 = 768,
    ArenaChapelWanderer = 769,
    ArenaCog05 = 770,
    ArenaCog07 = 771,
    ArenaDock03c = 772,
    ArenaDock08 = 773,
    ArenaGreymoor04BlackThread = 774,
    ArenaGreymoor20c = 775,
    ArenaHang04Act3 = 776,
    ArenaRoomCrowCourt = 777,
    ArenaRoomForge = 778,
    ArenaShellwood01b = 779,
    ArenaSlab23 = 780,
    ArenaUnder07c = 781,
    ArenaUnder10 = 782,
    ArenaUnder18 = 783,
    ArenaBayRaft = 784,
    ArenaBone18 = 785,

    // Standalone external-FSM-flag arena (790)
    ArenaLavaChallenge = 790,

    // Protocol 72: Whiteward Surgeon's Key (Ward_07 -> Ward_02)
    WardBossKey = 791
}

internal readonly struct PickupSource
{
    internal ProgressId Id { get; }
    internal string Scene { get; }
    internal string Path { get; }
    internal string Marker { get; }
    internal string Item { get; }
    internal bool CanDetach { get; }
    internal string? PlayerDataBool { get; }
    internal string[] AlternatePaths { get; }
    internal string? LinkedQuest { get; }

    internal PickupSource(ProgressId id, string scene, string path, string marker, string item,
        bool canDetach = false, string? playerDataBool = null, string[]? alternatePaths = null, string? linkedQuest = null) =>
        (Id, Scene, Path, Marker, Item, CanDetach, PlayerDataBool, AlternatePaths, LinkedQuest) =
        (id, scene, path, marker, item, canDetach, playerDataBool, alternatePaths ?? Array.Empty<string>(), linkedQuest);

    internal string ReceiptKey => $"Pickup/{Id}";

    internal bool MatchesPath(string path)
    {
        if (path == Path) return true;
        foreach (var alt in AlternatePaths)
            if (path == alt) return true;
        return CanDetach && path == Marker + "[0]";
    }
}

internal readonly struct ShopCollectableSource
{
    internal ProgressId Id { get; }
    internal string Item { get; }
    internal string Flag { get; }
    internal string[] ShopAssets { get; }
    internal string? WorldScene { get; }
    internal string? WorldPath { get; }
    internal string? WorldMarker { get; }
    internal string? WorldFlag { get; }

    internal ShopCollectableSource(ProgressId id, string item, string flag, string[] shopAssets,
        string? worldScene = null, string? worldPath = null, string? worldMarker = null, string? worldFlag = null) =>
        (Id, Item, Flag, ShopAssets, WorldScene, WorldPath, WorldMarker, WorldFlag) =
        (id, item, flag, shopAssets, worldScene, worldPath, worldMarker, worldFlag);

    internal string ReceiptKey => $"ShopItem/{Id}";

    internal bool MatchesShopAsset(string assetName, string? pdBool)
    {
        if (!string.IsNullOrEmpty(pdBool) && pdBool == Flag) return true;
        foreach (var asset in ShopAssets)
            if (asset == assetName) return true;
        return false;
    }
}

internal enum UpgradeKind { ToolPouch, ToolKit }
internal enum UpgradeSourceType { ShopBool, QuestCompletion, PlayerDataIntMin, PersistentBool }

internal readonly struct UpgradeSource
{
    internal ProgressId Id { get; }
    internal UpgradeKind Kind { get; }
    internal UpgradeSourceType SourceType { get; }
    internal string Key { get; }
    internal string Scene { get; }
    internal string[] ShopAssets { get; }
    internal int MinValue { get; }

    internal UpgradeSource(ProgressId id, UpgradeKind kind, UpgradeSourceType sourceType, string key,
        string[]? shopAssets = null, int minValue = 1, string scene = "") =>
        (Id, Kind, SourceType, Key, Scene, ShopAssets, MinValue) =
        (id, kind, sourceType, key, scene, shopAssets ?? Array.Empty<string>(), minValue);

    internal string ReceiptKey => $"Upgrade/{Id}";
    internal string SavedItemName => Kind == UpgradeKind.ToolPouch ? "Tool Pouch Pickup" : "Tool Kit Pickup";
    internal string PlayerDataInt => Kind == UpgradeKind.ToolPouch ? "ToolPouchUpgrades" : "ToolKitUpgrades";

    internal bool MatchesShopAsset(string assetName, string? pdBool)
    {
        if (SourceType != UpgradeSourceType.ShopBool) return false;
        if (!string.IsNullOrEmpty(pdBool) && pdBool == Key) return true;
        foreach (var asset in ShopAssets)
            if (asset == assetName) return true;
        return false;
    }
}

internal readonly struct ToolSource
{
    internal ProgressId Id { get; }
    internal string Asset { get; }
    internal ProgressId ReplacedBy { get; }

    internal ToolSource(ProgressId id, string asset, ProgressId replacedBy = ProgressId.None) =>
        (Id, Asset, ReplacedBy) = (id, asset, replacedBy);
}

internal readonly struct FleaSource
{
    internal ProgressId Id { get; }
    internal string Scene { get; }
    internal string Flag { get; }

    internal FleaSource(ProgressId id, string scene, string? flag = null) =>
        (Id, Scene, Flag) = (id, scene, flag ?? ("SavedFlea_" + scene));
}

internal readonly struct UnlockSource
{
    internal ProgressId Id { get; }
    internal string Asset { get; }
    internal string Scene { get; }
    internal string? Flag { get; }
    internal bool EnablesSilkSpecial { get; }
    internal string? AlternateScene { get; }
    internal bool UsesWeaverAbilityShrine { get; }

    internal UnlockSource(ProgressId id, string asset, string scene, string? flag = null, bool enablesSilkSpecial = false,
        string? alternateScene = null, bool usesWeaverAbilityShrine = false) =>
        (Id, Asset, Scene, Flag, EnablesSilkSpecial, AlternateScene, UsesWeaverAbilityShrine) =
        (id, asset, scene, flag, enablesSilkSpecial, alternateScene, usesWeaverAbilityShrine);
}

internal readonly struct MovementSource
{
    internal ProgressId Id { get; }
    internal string Scene { get; }
    internal string Flag { get; }
    internal string NameKey { get; }
    internal string Icon { get; }
    internal string? RemoteReceipt { get; }
    internal bool GuardsTimePasses { get; }
    internal bool AllowNativeScene { get; }
    internal bool UsesWeaverAbilityShrine { get; }

    internal string RemoteOnlyKey => $"RemoteAbility/{Id}";

    internal MovementSource(ProgressId id, string scene, string flag, string nameKey, string icon,
        string? remoteReceipt = null, bool guardsTimePasses = false, bool allowNativeScene = false,
        bool usesWeaverAbilityShrine = false) =>
        (Id, Scene, Flag, NameKey, Icon, RemoteReceipt, GuardsTimePasses, AllowNativeScene, UsesWeaverAbilityShrine) =
        (id, scene, flag, nameKey, icon, remoteReceipt, guardsTimePasses, allowNativeScene, usesWeaverAbilityShrine);
}

internal readonly struct GatedAbilitySource
{
    internal ProgressId Id { get; }
    internal string NativeFlag { get; }
    internal string Receipt { get; }

    internal GatedAbilitySource(ProgressId id, string nativeFlag, string receipt) =>
        (Id, NativeFlag, Receipt) = (id, nativeFlag, receipt);
}

internal readonly struct ShopMapSource
{
    internal ProgressId Id { get; }
    internal string Asset { get; }
    internal string Flag { get; }

    internal bool FromBayShop { get; }

    internal ShopMapSource(ProgressId id, string asset, string flag, bool fromBayShop = false) =>
        (Id, Asset, Flag, FromBayShop) = (id, asset, flag, fromBayShop);
}

internal readonly struct WorldMapSource
{
    internal ProgressId Id { get; }
    internal string Asset { get; }
    internal string Flag { get; }
    internal string[] Scenes { get; }
    internal string AssetPath => $"Assets/Data Assets/Collectables/Fake Collectables/{Asset}.asset";

    internal WorldMapSource(ProgressId id, string asset, string flag, params string[] scenes) =>
        (Id, Asset, Flag, Scenes) = (id, asset, flag, scenes);

    internal bool MatchesScene(string scene)
    {
        foreach (var candidate in Scenes)
            if (candidate == scene) return true;
        return false;
    }
}

internal readonly struct SlabKeySource
{
    internal ProgressId Id { get; }
    internal string Asset { get; }
    internal string Flag { get; }
    internal string Scene { get; }
    internal string AssetPath => $"Assets/Data Assets/Collectables/Fake Collectables/{Asset}.asset";
    internal string ReceiptKey => $"SlabKey/{Id}";

    internal SlabKeySource(ProgressId id, string asset, string flag, string scene) =>
        (Id, Asset, Flag, Scene) = (id, asset, flag, scene);
}

internal readonly struct BellwaySource
{
    internal ProgressId Id { get; }
    internal string Scene { get; }
    internal string Flag { get; }

    internal BellwaySource(ProgressId id, string scene, string flag) => (Id, Scene, Flag) = (id, scene, flag);
}

internal readonly struct TubeSource
{
    internal ProgressId Id { get; }
    internal string Scene { get; }
    internal string Flag { get; }

    internal TubeSource(ProgressId id, string scene, string flag) => (Id, Scene, Flag) = (id, scene, flag);
}

internal readonly struct BenchSource
{
    internal const string Marker = "bell_toll_machine";
    internal ProgressId Id { get; }
    internal string Scene { get; }
    internal string? RepairFlag { get; }

    internal BenchSource(ProgressId id, string scene, string? repairFlag = null) =>
        (Id, Scene, RepairFlag) = (id, scene, repairFlag);
}

internal enum FragmentKind { Mask, Spool }
internal enum FragmentSourceType { WorldPickup, ShopBool, QuestCompletion, PlayerDataBool }

internal readonly struct FragmentSource
{
    internal ProgressId Id { get; }
    internal FragmentKind Kind { get; }
    internal FragmentSourceType SourceType { get; }
    internal string Scene { get; }
    internal string Path { get; }
    internal string Marker { get; }
    internal string Key { get; }
    internal string[] ShopAssets { get; }

    internal FragmentSource(ProgressId id, string scene, string path, string marker, FragmentKind kind) =>
        (Id, Kind, SourceType, Scene, Path, Marker, Key, ShopAssets) =
        (id, kind, FragmentSourceType.WorldPickup, scene, path, marker, "", Array.Empty<string>());

    internal FragmentSource(ProgressId id, FragmentKind kind, FragmentSourceType sourceType, string key,
        string scene = "", string[]? shopAssets = null) =>
        (Id, Kind, SourceType, Scene, Path, Marker, Key, ShopAssets) =
        (id, kind, sourceType, scene, "", "", key, shopAssets ?? Array.Empty<string>());

    internal string FsmName => Kind == FragmentKind.Mask ? "Heart Container Control" : "Control";
    internal string ReceiptKey => $"Fragment/{Id}";

    internal bool MatchesShopAsset(string assetName, string? pdBool)
    {
        if (SourceType != FragmentSourceType.ShopBool) return false;
        if (!string.IsNullOrEmpty(pdBool) && pdBool == Key) return true;
        foreach (var asset in ShopAssets)
            if (asset == assetName) return true;
        return false;
    }
}

internal static class ProgressCatalog
{
    internal const string ReceiptScene = "SilkConnect";
    internal const string KelpStoneScene = "Bay_Cave_11";
    internal const string KelpStoneItem = "Bay Wayfinder Stone";
    internal const string KelpStoneReturn = "Collectable Item Pickup Return";
    internal const string KelpStoneCorpse = "Pickup";

    internal static readonly PickupSource[] Pickups =
    {
        new(ProgressId.KelpWayfinderStone, KelpStoneScene, "Battle Return Scene[0]/Collectable Item Pickup Return[0]", KelpStoneReturn, KelpStoneItem),
        new(ProgressId.BayIslandLabKey, "Bay_Island_Lab", "Collectable Item Pickup[0]", "Collectable Item Pickup", "Bay Island Lab Key"),
        new(ProgressId.FortCellKey, "Bay_Island_Test", "airship states[0]/present[0]/End Scene[0]/Collectable Item Pickup Brig Key[0]",
            "Collectable Item Pickup Brig Key", "Fort Cell Key", playerDataBool: "collectedFortCellKey"),
        new(ProgressId.WardBossKey, "Ward_07", "Group[0]/Junk Hatch[0]/Collectable Item Pickup[0]",
            "Collectable Item Pickup", "Ward Boss Key", playerDataBool: "collectedWardBossKey",
            alternatePaths: new[] { "Group[0]/Junk Hatch[0]/Return Corpse[0]/Collectable Item Pickup[0]" }),
        new(ProgressId.CoralBellshrineKey, "Bellshrine_Coral", "Collectable Item Pickup[0]", "Collectable Item Pickup", "Simple Key"),
        new(ProgressId.SinnerRoadSimpleKey, "Dust_06", "Roachkeeper Key Control[0]/Collectable Item SimpleKey[0]", "Collectable Item SimpleKey", "Simple Key",
            canDetach: true, playerDataBool: "CollectedDustCageKey"),
        new(ProgressId.BlastedStepsCraftmetal, "Coral_32", "tool_metal_deposit[0]/Collectable Item Pickup - Tool Metal[0]", "Collectable Item Pickup - Tool Metal", "Tool Metal", canDetach: true),
        new(ProgressId.UnderworksCraftmetal, "Under_19b", "tool_metal_deposit[0]/Collectable Item Pickup - Tool Metal[0]", "Collectable Item Pickup - Tool Metal", "Tool Metal", canDetach: true),
        new(ProgressId.WhisperingVaultsPaleOil, "Library_03", "Collectable Item Pickup[0]", "Collectable Item Pickup", "Pale_Oil"),
        new(ProgressId.FleaFestivalPaleOil, "Aqueduct_05_festival",
            "Caravan_States[0]/Flea Festival Outro[0]/Flea Festival Pinata[0]/Item Reward Final[0]/Collectable Item Pickup Reward 3[0]",
            "Collectable Item Pickup Reward 3", "Pale_Oil", canDetach: true,
            alternatePaths: new[]
            {
                "Caravan_States[0]/Flea Festival[0]/Flea Festival Pinata Inert[0]/Item Reward Final[0]/Collectable Item Pickup Reward 3[0]",
                "Caravan_States[0]/Flea_Festival_Intro[0]/Flea Festival Pinata Inert[0]/Item Reward Final[0]/Collectable Item Pickup Reward 3[0]"
            }),
        new(ProgressId.DeepDocksCraftmetal, "Dock_03", "City Shard Chest[0]/Item[0]/Collectable Item Pickup[0]", "Collectable Item Pickup", "Tool Metal", canDetach: true),
        new(ProgressId.AqueductCraftmetal, "Aqueduct_05", "tool_metal_deposit[0]/Collectable Item Pickup - Tool Metal[0]", "Collectable Item Pickup - Tool Metal", "Tool Metal", canDetach: true),
        new(ProgressId.BonebottomCraftmetal, "Bone_07", "Explode Sequence[0]/tool_metal_deposit[0]/Collectable Item Pickup - Tool Metal[0]", "Collectable Item Pickup - Tool Metal", "Tool Metal", canDetach: true),
        new(ProgressId.WispThicketCraftmetal, "Wisp_05", "sc_cart_plat[0]/Art[0]/tool_metal_deposit[0]/Collectable Item Pickup - Tool Metal[0]", "Collectable Item Pickup - Tool Metal", "Tool Metal", canDetach: true),
        new(ProgressId.MemoryLocketAnt_20, "Ant_20", "Enemy Break Cage (2)[0]/Corpse[0]/Collectable Item Pickup[0]", "Collectable Item Pickup", "Crest Socket Unlocker", canDetach: true),
        new(ProgressId.MemoryLocketArborium_05, "Arborium_05", "Collectable Item Pickup[0]", "Collectable Item Pickup", "Crest Socket Unlocker"),
        new(ProgressId.MemoryLocketBelltown, "Belltown", "Collectable Item Pickup[0]", "Collectable Item Pickup", "Crest Socket Unlocker"),
        new(ProgressId.MemoryLocketBellway_City, "Bellway_City", "Collectable Item Pickup[0]", "Collectable Item Pickup", "Crest Socket Unlocker"),
        new(ProgressId.MemoryLocketBone_East_25, "Bone_East_25", "Collectable Item Pickup[0]", "Collectable Item Pickup", "Crest Socket Unlocker"),
        new(ProgressId.MemoryLocketCoral_02, "Coral_02", "Collectable Item Pickup (1)[0]", "Collectable Item Pickup (1)", "Crest Socket Unlocker"),
        new(ProgressId.MemoryLocketCoral_23, "Coral_23", "GameObject (3)[0]/Collectable Item Pickup[0]", "Collectable Item Pickup", "Crest Socket Unlocker"),
        new(ProgressId.MemoryLocketCrawl_09, "Crawl_09", "Collectable Item Pickup[0]", "Collectable Item Pickup", "Crest Socket Unlocker"),
        new(ProgressId.MemoryLocketDock_13, "Dock_13", "Collectable Item Pickup[0]", "Collectable Item Pickup", "Crest Socket Unlocker"),
        new(ProgressId.MemoryLocketGreymoor_16, "Greymoor_16", "Collectable Item Pickup[0]", "Collectable Item Pickup", "Crest Socket Unlocker"),
        new(ProgressId.MemoryLocketHalfway_01, "Halfway_01", "Collectable Item Pickup[0]", "Collectable Item Pickup", "Crest Socket Unlocker"),
        new(ProgressId.MemoryLocketLibrary_08, "Library_08", "Collectable Item Pickup[0]", "Collectable Item Pickup", "Crest Socket Unlocker"),
        new(ProgressId.MemoryLocketShadow_20, "Shadow_20", "Collectable Item Pickup[0]", "Collectable Item Pickup", "Crest Socket Unlocker"),
        new(ProgressId.MemoryLocketShadow_27, "Shadow_27", "Breakable Hang Sack Memory Locket[0]/Corpse Pilgrim 03[0]/Sack Corpse Pickup[0]", "Sack Corpse Pickup", "Crest Socket Unlocker"),
        new(ProgressId.MemoryLocketSlab_Cell_Quiet, "Slab_Cell_Quiet", "Collectable Item Pickup[0]", "Collectable Item Pickup", "Crest Socket Unlocker"),
        new(ProgressId.MemoryLocketUnder_08, "Under_08", "Collectable Item Pickup[0]", "Collectable Item Pickup", "Crest Socket Unlocker"),
        new(ProgressId.Bone18MemoryLocket, "Bone_18",
            "Quest Scene[0]/Final Encounter[0]/Battle Scene[0]/Collectable Item Pickup[0]",
            "Collectable Item Pickup", "Crest Socket Unlocker",
            alternatePaths: new[] { "Black Thread States[0]/Black Thread World[0]/Battle Scene[0]/Collectable Item Pickup[0]" }),
        new(ProgressId.Bone10MemoryLocket, "Bone_10",
            "Black Thread States Thread Only Variant[0]/Black Thread World[0]/Rock Rollers Quest Not Completed[0]/Collectable Item Pickup Locket[0]",
            "Collectable Item Pickup Locket", "Crest Socket Unlocker",
            linkedQuest: "Rock Rollers"),
        // Broken SilkShot pickup is shared; the mutually-exclusive Forge / Architect / Weaver repair branch stays local.
        new(ProgressId.BrokenSilkShot, "Shadow_Weavehome", "Collectable Item Pickup[0]", "Collectable Item Pickup", "Broken SilkShot")
    };

    // All non-map progression collectables sold in shops (plus unified world pickup for Ward Key).
    // Currency-exchange items (Rosary Strings, Shard Pouches, Relics) are intentionally excluded.
    internal static readonly ShopCollectableSource[] ShopCollectables =
    {
        new(ProgressId.BonebottomSimpleKey, "Simple Key", "PurchasedBonebottomFaithToken", new[] { "Bonebottom Faith Token", "Grindle Simple Key" }),
        new(ProgressId.SongclaveSimpleKey, "Simple Key", "MerchantEnclaveSimpleKey", new[] { "City Merchant Simple Key" }),
        new(ProgressId.BonebottomShopCraftmetal, "Tool Metal", "PurchasedBonebottomToolMetal", new[] { "Bonebottom Tool Metal", "Grindle Tool Metal" }),
        new(ProgressId.SongclaveShopCraftmetal, "Tool Metal", "MerchantEnclaveToolMetal", new[] { "City Merchant Tool Metal" }),
        new(ProgressId.BellhartShopMemoryLocket, "Crest Socket Unlocker", "PurchasedBelltownMemoryLocket", new[] { "Bellhart Crest Socket" }),
        new(ProgressId.PilgrimsRestShopMemoryLocket, "Crest Socket Unlocker", "PurchasedPilgrimsRestMemoryLocket", new[] { "Pilgrims Rest Crest Socket Unlocker", "Grindle Crest Socket" }),
        new(ProgressId.ArchitectKey, "Architect Key", "PurchasedArchitectKey", new[] { "Architect Key" }),
        new(ProgressId.BaySimpleKey, "Simple Key", "PurchasedBaySimpleKey", new[] { "Bay Simple Key" }),
        new(ProgressId.BayShopMemoryLocket, "Crest Socket Unlocker", "PurchasedBayMemoryLocket", new[] { "Bay Memory Locket" }),
        new(ProgressId.MansionBedroomKey, "Mansion Bedroom Key", "BayMansionAttendantGaveKey", Array.Empty<string>()),
        new(ProgressId.WardKey, "Ward Key", "MerchantEnclaveWardKey", new[] { "City Merchant Ward Key" },
            worldScene: "Song_Enclave", worldPath: "Collectable Item Pickup[0]", worldMarker: "Collectable Item Pickup", worldFlag: "collectedWardKey")
    };

    // Complete 4/4 real native Tool Pouch upgrades & 4/4 Tool Kit upgrades.
    internal static readonly UpgradeSource[] Upgrades =
    {
        new(ProgressId.ToolPouchPilgrimsRest, UpgradeKind.ToolPouch, UpgradeSourceType.ShopBool, "PurchasedPilgrimsRestToolPouch", new[] { "Pilgrims Rest Tool Pouch", "Grindle Tool Pouch" }),
        new(ProgressId.ToolPouchCaravan, UpgradeKind.ToolPouch, UpgradeSourceType.PersistentBool, "Caravan Troupe Leader Fleatopia NPC", scene: "Aqueduct_05_caravan"),
        new(ProgressId.ToolPouchJournal, UpgradeKind.ToolPouch, UpgradeSourceType.QuestCompletion, "Journal"),
        new(ProgressId.ToolPouchPinGallery, UpgradeKind.ToolPouch, UpgradeSourceType.PlayerDataIntMin, "pinGalleriesCompleted", minValue: 1),
        new(ProgressId.ToolKitForge, UpgradeKind.ToolKit, UpgradeSourceType.ShopBool, "PurchasedForgeToolKit", new[] { "Forge Tool Kit" }),
        new(ProgressId.ToolKitArchitect, UpgradeKind.ToolKit, UpgradeSourceType.ShopBool, "PurchasedArchitectToolKit", new[] { "Architect Tool Kit" }),
        new(ProgressId.ToolKitGrindle, UpgradeKind.ToolKit, UpgradeSourceType.ShopBool, "purchasedGrindleToolKit", new[] { "Grindle Tool Kit" }),
        new(ProgressId.ToolKitCrowFeathers, UpgradeKind.ToolKit, UpgradeSourceType.QuestCompletion, "Crow Feathers")
    };

    // Complete 20/20 Mask Shards (14 fixed + 2 shop + 4 quest) & 18/18 Spool Fragments (13 fixed + 3 shop + 1 NPC + 1 quest).
    internal static readonly FragmentSource[] Fragments =
    {
        new(ProgressId.SpoolArborium_09, "Arborium_09", "Silk Spool[0]", "Silk Spool", FragmentKind.Spool),
        new(ProgressId.SpoolBone_11b, "Bone_11b", "Silk Spool[0]", "Silk Spool", FragmentKind.Spool),
        new(ProgressId.SpoolBone_East_13, "Bone_East_13", "Silk Spool[0]", "Silk Spool", FragmentKind.Spool),
        new(ProgressId.MaskBone_East_20, "Bone_East_20", "Group[0]/Heart Piece[0]", "Heart Piece", FragmentKind.Mask),
        new(ProgressId.MaskBone_East_LavaChallenge, "Bone_East_LavaChallenge", "Heart Piece (1)[0]", "Heart Piece (1)", FragmentKind.Mask),
        new(ProgressId.SpoolCog_07, "Cog_07", "Silk Spool[0]", "Silk Spool", FragmentKind.Spool),
        new(ProgressId.MaskCoral_19b, "Coral_19b", "Heart Piece[0]", "Heart Piece", FragmentKind.Mask),
        new(ProgressId.MaskCrawl_02, "Crawl_02", "Heart Piece[0]", "Heart Piece", FragmentKind.Mask),
        new(ProgressId.SpoolDock_03c, "Dock_03c", "Silk Spool[0]", "Silk Spool", FragmentKind.Spool),
        new(ProgressId.MaskDock_08, "Dock_08", "Heart Piece Sound Control[0]/Heart Piece[0]", "Heart Piece", FragmentKind.Mask),
        new(ProgressId.SpoolGreymoor_02, "Greymoor_02", "Silk Spool[0]", "Silk Spool", FragmentKind.Spool),
        new(ProgressId.SpoolHang_03_top, "Hang_03_top", "Silk Spool[0]", "Silk Spool", FragmentKind.Spool),
        new(ProgressId.MaskLibrary_05, "Library_05", "library_glass_heart_piece[0]/Heart Piece[0]", "Heart Piece", FragmentKind.Mask),
        new(ProgressId.SpoolLibrary_11b, "Library_11b", "Silk Spool[0]", "Silk Spool", FragmentKind.Spool),
        new(ProgressId.SpoolPeak_01, "Peak_01", "Silk Spool[0]", "Silk Spool", FragmentKind.Spool),
        new(ProgressId.MaskPeak_04c, "Peak_04c", "Heart Piece[0]", "Heart Piece", FragmentKind.Mask),
        new(ProgressId.MaskPeak_06, "Peak_06", "Heart Piece[0]", "Heart Piece", FragmentKind.Mask),
        new(ProgressId.MaskShadow_13, "Shadow_13", "Heart Piece[0]", "Heart Piece", FragmentKind.Mask),
        new(ProgressId.MaskShellwood_14, "Shellwood_14", "Heart Piece[0]", "Heart Piece", FragmentKind.Mask),
        new(ProgressId.MaskSlab_17, "Slab_17", "Slab Chain cage_small_break[0]/lamp[0]/Active[0]/Heart Piece[0]", "Heart Piece", FragmentKind.Mask),
        new(ProgressId.MaskSong_09, "Song_09", "Heart Piece[0]", "Heart Piece", FragmentKind.Mask),
        new(ProgressId.SpoolSong_19_entrance, "Song_19_entrance", "Silk Spool[0]", "Silk Spool", FragmentKind.Spool),
        new(ProgressId.SpoolUnder_10, "Under_10", "Silk Spool[0]", "Silk Spool", FragmentKind.Spool),
        new(ProgressId.SpoolWard_01, "Ward_01", "Silk Spool[0]", "Silk Spool", FragmentKind.Spool),
        new(ProgressId.MaskWeave_05b, "Weave_05b", "Weave_05b[0]/Heart Piece[0]", "Heart Piece", FragmentKind.Mask),
        new(ProgressId.SpoolWeave_11, "Weave_11", "Silk Spool[0]", "Silk Spool", FragmentKind.Spool),
        new(ProgressId.MaskWisp_07, "Wisp_07", "Heart Piece[0]", "Heart Piece", FragmentKind.Mask),
        new(ProgressId.MaskShopBonebottom, FragmentKind.Mask, FragmentSourceType.ShopBool, "PurchasedBonebottomHeartPiece",
            shopAssets: new[] { "Bonebottom Mask Shard", "Grindle Mask Shard" }),
        new(ProgressId.MaskShopSongclave, FragmentKind.Mask, FragmentSourceType.ShopBool, "MerchantEnclaveShellFragment",
            shopAssets: new[] { "City Merchant Heart Piece" }),
        new(ProgressId.MaskQuestAntTrapper, FragmentKind.Mask, FragmentSourceType.QuestCompletion, "Ant Trapper"),
        new(ProgressId.MaskQuestBeastflyHunt, FragmentKind.Mask, FragmentSourceType.QuestCompletion, "Beastfly Hunt"),
        new(ProgressId.MaskQuestDestroyThreadCores, FragmentKind.Mask, FragmentSourceType.QuestCompletion, "Destroy Thread Cores"),
        new(ProgressId.MaskQuestSprintmasterRace, FragmentKind.Mask, FragmentSourceType.QuestCompletion, "Sprintmaster Race", scene: "Sprintmaster_Cave"),
        new(ProgressId.SpoolShopBellhart, FragmentKind.Spool, FragmentSourceType.ShopBool, "PurchasedBelltownSpoolSegment",
            shopAssets: new[] { "Belltown Spool Segment" }),
        new(ProgressId.SpoolShopSongclave, FragmentKind.Spool, FragmentSourceType.ShopBool, "MerchantEnclaveSpoolPiece",
            shopAssets: new[] { "City Merchant Spool Piece" }),
        new(ProgressId.SpoolShopGrindle, FragmentKind.Spool, FragmentSourceType.ShopBool, "purchasedGrindleSpoolPiece",
            shopAssets: new[] { "Grindle Spool Piece" }),
        new(ProgressId.SpoolCaravanJudge, FragmentKind.Spool, FragmentSourceType.PlayerDataBool, "MetCaravanTroupeLeaderJudge",
            scene: "Coral_Judge_Arena"),
        new(ProgressId.SpoolQuestSaveSherma, FragmentKind.Spool, FragmentSourceType.QuestCompletion, "Save Sherma",
            scene: "Ward_09")
    };

    // Permanent Red / Blue / Yellow tool unlocks. Story-quest tools (Extractor, Silk Snare) and
    // mutually-exclusive SilkShot craft choices (WebShot Forge/Architect/Weaver) remain local.
    internal static readonly ToolSource[] Tools =
    {
        new(ProgressId.ToolCogworkFlier, "Cogwork Flier"),
        new(ProgressId.ToolCogworkSaw, "Cogwork Saw"),
        new(ProgressId.ToolConchDrill, "Conch Drill"),
        // Curve Claws Upgraded has getReplaces=null natively, so both tools may coexist without forced locking.
        new(ProgressId.ToolCurveClaws, "Curve Claws"),
        new(ProgressId.ToolCurveClawsUpgraded, "Curve Claws Upgraded"),
        new(ProgressId.ToolDustpilo, "Dustpilo"),
        new(ProgressId.ToolDeepPearl, "Deep Pearl"),
        new(ProgressId.ToolTreasureTracker, "Treasure Tracker"),
        new(ProgressId.ToolSaltSatchel, "Salt Satchel"),
        new(ProgressId.ToolLinecaster, "Linecaster"),
        new(ProgressId.ToolFleaBrew, "Flea Brew"),
        new(ProgressId.ToolFlintstone, "Flintstone"),
        new(ProgressId.ToolHarpoon, "Harpoon"),
        new(ProgressId.ToolLifebloodSyringe, "Lifeblood Syringe"),
        new(ProgressId.ToolLightningRod, "Lightning Rod"),
        new(ProgressId.ToolPimpilo, "Pimpilo"),
        new(ProgressId.ToolRosaryCannon, "Rosary Cannon"),
        new(ProgressId.ToolScrewAttack, "Screw Attack"),
        new(ProgressId.ToolShakraRing, "Shakra Ring"),
        new(ProgressId.ToolStingShard, "Sting Shard"),
        new(ProgressId.ToolStraightPin, "Straight Pin"),
        new(ProgressId.ToolTack, "Tack"),
        new(ProgressId.ToolTriPin, "Tri Pin"),
        new(ProgressId.ToolBellBind, "Bell Bind"),
        new(ProgressId.ToolBrollySpike, "Brolly Spike"),
        new(ProgressId.ToolDazzleBind, "Dazzle Bind", replacedBy: ProgressId.ToolDazzleBindUpgraded),
        new(ProgressId.ToolDazzleBindUpgraded, "Dazzle Bind Upgraded"),
        new(ProgressId.ToolFleaCharm, "Flea Charm"),
        new(ProgressId.ToolFracturedMask, "Fractured Mask"),
        new(ProgressId.ToolLavaCharm, "Lava Charm"),
        new(ProgressId.ToolLongneedle, "Longneedle"),
        new(ProgressId.ToolMaggotCharm, "Maggot Charm"),
        new(ProgressId.ToolMosscreep1, "Mosscreep Tool 1", replacedBy: ProgressId.ToolMosscreep2),
        new(ProgressId.ToolMosscreep2, "Mosscreep Tool 2"),
        new(ProgressId.ToolMultibind, "Multibind"),
        new(ProgressId.ToolPinstress, "Pinstress Tool"),
        new(ProgressId.ToolPoisonPouch, "Poison Pouch"),
        new(ProgressId.ToolQuickSling, "Quick Sling"),
        new(ProgressId.ToolQuickbind, "Quickbind"),
        new(ProgressId.ToolReserveBind, "Reserve Bind"),
        new(ProgressId.ToolRevengeCrystal, "Revenge Crystal"),
        new(ProgressId.ToolSpoolExtender, "Spool Extender"),
        new(ProgressId.ToolThiefClaw, "Thief Claw"),
        new(ProgressId.ToolWhiteRing, "White Ring"),
        new(ProgressId.ToolWispLantern, "Wisp Lantern"),
        new(ProgressId.ToolZapImbuement, "Zap Imbuement"),
        new(ProgressId.ToolBarbedWire, "Barbed Wire"),
        new(ProgressId.ToolBoneNecklace, "Bone Necklace"),
        new(ProgressId.ToolCompass, "Compass"),
        new(ProgressId.ToolDeadMansPurse, "Dead Mans Purse"),
        new(ProgressId.ToolMagnetiteDice, "Magnetite Dice"),
        new(ProgressId.ToolMusicianCharm, "Musician Charm"),
        new(ProgressId.ToolRosaryMagnet, "Rosary Magnet"),
        new(ProgressId.ToolScuttlebrace, "Scuttlebrace"),
        new(ProgressId.ToolShellSatchel, "Shell Satchel"),
        new(ProgressId.ToolSprintmaster, "Sprintmaster"),
        new(ProgressId.ToolThiefCharm, "Thief Charm"),
        new(ProgressId.ToolWallcling, "Wallcling"),
        new(ProgressId.ToolWeightedAnklet, "Weighted Anklet")
    };

    internal static readonly FleaSource[] Fleas =
    {
        new(ProgressId.FleaBone_06, "Bone_06"),
        new(ProgressId.FleaDock_16, "Dock_16"),
        new(ProgressId.FleaBone_East_05, "Bone_East_05"),
        new(ProgressId.FleaBone_East_17b, "Bone_East_17b"),
        new(ProgressId.FleaAnt_03, "Ant_03"),
        new(ProgressId.FleaGreymoor_15b, "Greymoor_15b"),
        new(ProgressId.FleaGreymoor_06, "Greymoor_06"),
        new(ProgressId.FleaShellwood_03, "Shellwood_03"),
        new(ProgressId.FleaBone_East_10_Church, "Bone_East_10_Church"),
        new(ProgressId.FleaCoral_35, "Coral_35"),
        new(ProgressId.FleaDust_12, "Dust_12"),
        new(ProgressId.FleaDust_09, "Dust_09"),
        new(ProgressId.FleaBelltown_04, "Belltown_04"),
        new(ProgressId.FleaCrawl_06, "Crawl_06"),
        new(ProgressId.FleaSlab_Cell, "Slab_Cell"),
        new(ProgressId.FleaShadow_28, "Shadow_28"),
        new(ProgressId.FleaDock_03d, "Dock_03d"),
        new(ProgressId.FleaUnder_23, "Under_23"),
        new(ProgressId.FleaShadow_10, "Shadow_10"),
        new(ProgressId.FleaSong_14, "Song_14"),
        new(ProgressId.FleaCoral_24, "Coral_24"),
        new(ProgressId.FleaPeak_05c, "Peak_05c"),
        new(ProgressId.FleaLibrary_09, "Library_09"),
        new(ProgressId.FleaSong_11, "Song_11"),
        new(ProgressId.FleaLibrary_01, "Library_01"),
        new(ProgressId.FleaUnder_21, "Under_21"),
        new(ProgressId.FleaSlab_06, "Slab_06"),
        new(ProgressId.FleaCaravanLech, "Greymoor_24", "CaravanLechSaved"),
        new(ProgressId.FleaTroupeHunterWild, "Bellway_Aqueduct", "MetTroupeHunterWild"),
        new(ProgressId.FleaGiantFlea, "Arborium_08", "tamedGiantFlea")
    };

    internal static readonly UnlockSource[] Unlocks =
    {
        new(ProgressId.CrestSeafarer, "Seafarer", "Bay_02", alternateScene: "Bay_Fort_08"),
        new(ProgressId.CrestSeafarerUpgrade, "Seafarer_v2", "Bay_01_boss", alternateScene: "Bay_Treasure_Island"),
        new(ProgressId.Silkspear, "Silk Spear", "Mosstown_02", "hasNeedleThrow",
            enablesSilkSpecial: true, usesWeaverAbilityShrine: true),
        new(ProgressId.ThreadStorm, "Thread Sphere", "Greymoor_22", "hasThreadSphere",
            enablesSilkSpecial: true, usesWeaverAbilityShrine: true),
        new(ProgressId.Sharpdart, "Silk Charge", "Crawl_05", "hasSilkCharge",
            enablesSilkSpecial: true, usesWeaverAbilityShrine: true),
        new(ProgressId.CrossStitch, "Parry", "Organ_01", "hasParry"),
        new(ProgressId.RuneRage, "Silk Bomb", "Slab_10b", "hasSilkBomb"),
        new(ProgressId.PaleNails, "Silk Boss Needle", "Cradle_03_Destroyed", "hasSilkBossNeedle"),
        new(ProgressId.CrestWanderer, "Wanderer", "Chapel_Wanderer"),
        new(ProgressId.CrestReaper, "Reaper", "Greymoor_20c"),
        new(ProgressId.CrestBeast, "Warrior", "Ant_19"),
        new(ProgressId.CrestArchitect, "Toolmaster", "Under_20"),
        new(ProgressId.CrestShaman, "Spell", "Tut_05"),
        new(ProgressId.CrestWitch, "Witch", "Belltown_Room_doctor")
    };

    // Immediate-sync movement and combat abilities (Route B, 2026-12-02).
    // Story-sensitive abilities record their remote receipt so StoryGateGuard redirects hard story gates
    // (Diving Bell / Abyss_08 / Belltown_Shrine) and masks premature GameManager.TimePasses() side effects
    // until the local save reaches the native milestone.
    internal static readonly MovementSource[] MovementAbilities =
    {
        new(ProgressId.SwiftStep, "Bone_East_05", "hasDash", "INV_NAME_SKILL_SPRINT", "Inv_0029_spell_core_outer_icons_0000_1_sprint",
            usesWeaverAbilityShrine: true),
        new(ProgressId.ClingGrip, "Shellwood_10", "hasWalljump", "INV_NAME_WALLJUMP", "Inv_0029_spell_core_outer_icons_0000_1_wall_jump",
            usesWeaverAbilityShrine: true),
        new(ProgressId.Clawline, "Under_18", "hasHarpoonDash", "INV_NAME_SKILL_HARPOON", "Inv_0029_spell_core_outer_icons_0000_1_harpoon_dash",
            allowNativeScene: true),
        new(ProgressId.FaydownCloak, "Peak_08b", "hasDoubleJump", "INV_NAME_DRESS_DJ", "Inv_0015_dash-cloak",
            remoteReceipt: "Peak_08b/FaydownCloakEligibility", guardsTimePasses: true),
        new(ProgressId.Needolin, "Belltown_Shrine", "hasNeedolin", "INV_NAME_SKILL_NEEDOLIN", "Inv_0029_spell_core_outer_icons_0000_1",
            remoteReceipt: "Belltown_Shrine/NeedolinEligibility"),
        new(ProgressId.SilkSoar, "Abyss_08", "hasSuperJump", "INV_NAME_SKILL_ASCENT", "Inv_0029_spell_core_outer_icons_0000_1_super_jump",
            remoteReceipt: "Abyss/SilkSoarEligibility", guardsTimePasses: true),
        new(ProgressId.DriftersCloak, "Bone_East_Umbrella", "hasBrolly", "INV_NAME_DRESS_BROLLY", "I_spine_cloak",
            remoteReceipt: "Bone_East_Umbrella/DriftersCloakEligibility", allowNativeScene: true)
    };

    // Native story rewards and world-state switches receive eligibility only.
    internal static readonly GatedAbilitySource[] GatedAbilities =
    {
        new(ProgressId.NeedleStrike, "hasChargeSlash", "Room_Pinstress/NeedleStrikeEligibility"),
        new(ProgressId.ElegyOfTheDeep, "hasNeedolinMemoryPowerup", "Tut_04/ElegyOfTheDeepEligibility"),
        new(ProgressId.BeastlingCall, "UnlockedFastTravelTeleport", "Bellway_Centipede_Arena/BeastlingCallEligibility")
    };

    internal static readonly (ProgressId Id, string Flag, string LegacyReceipt)[] Melodies =
    {
        (ProgressId.MelodyArchitect, "HasMelodyArchitect", "Under_17/MelodyArchitectEligibility"),
        (ProgressId.MelodyConductor, "HasMelodyConductor", "Hang_12/MelodyConductorEligibility"),
        (ProgressId.MelodyLibrarian, "HasMelodyLibrarian", "Library_08/MelodyLibrarianEligibility")
    };

    // Three independent Slab keys backed by PlayerDataCollectable assets in fakecollectables.bundle
    // and displayed together in the native Slab Key keyring inventory item.
    internal static readonly SlabKeySource[] SlabKeys =
    {
        new(ProgressId.SlabKeyA, "Slab Key A", "HasSlabKeyA", "Slab_14"),
        new(ProgressId.SlabKeyB, "Slab Key B", "HasSlabKeyB", "Slab_16"),
        new(ProgressId.SlabKeyC, "Slab Key C", "HasSlabKeyC", "Aqueduct_04")
    };

    internal static readonly ShopMapSource[] ShopMaps =
    {
        new(ProgressId.MapMossGrotto, "Mapper Moss Grotto Map", "HasMossGrottoMap"),
        new(ProgressId.MapFarFields, "Mapper Wilds Map", "HasWildsMap"),
        new(ProgressId.MapMarrow, "Mapper Boneforest Map", "HasBoneforestMap"),
        new(ProgressId.MapDeepDocks, "Mapper Docks Map", "HasDocksMap"),
        new(ProgressId.MapGreymoor, "Mapper Greymoor Map", "HasGreymoorMap"),
        new(ProgressId.MapBellhart, "Mapper Bellhart Map", "HasBellhartMap"),
        new(ProgressId.MapShellwood, "Mapper Shellwood Map", "HasShellwoodMap"),
        new(ProgressId.MapWormways, "Mapper Crawl Map", "HasCrawlMap"),
        new(ProgressId.MapHuntersMarch, "Mapper Hunters Nest Map", "HasHuntersNestMap"),
        new(ProgressId.MapBlastedSteps, "Mapper JudgeSteps Map", "HasJudgeStepsMap"),
        new(ProgressId.MapSinnersRoad, "Mapper Dustpens Map", "HasDustpensMap"),
        new(ProgressId.MapMountFay, "Mapper Peak Map", "HasPeakMap"),
        new(ProgressId.MapSandsOfKarak, "Mapper Coral Caverns Map", "HasCoralMap"),
        new(ProgressId.MapBilewater, "Mapper Shadow Map", "HasSwampMap"),
        new(ProgressId.BayTownMap, "Bay Town Map", "HasBayTownMap", fromBayShop: true),
        new(ProgressId.BaySeaMap, "Bay Undersea Map", "HasBaySeaMap", fromBayShop: true)
    };

    // Fixed pickups and paid Map Machines backed by PlayerDataCollectable assets.
    internal static readonly WorldMapSource[] WorldMaps =
    {
        new(ProgressId.MapUnderworks, "Understore Map", "HasCitadelUnderstoreMap", "Under_16"),
        new(ProgressId.MapAbyss, "Abyss Map", "HasAbyssMap", "Abyss_12"),
        new(ProgressId.MapVerdania, "Clover Map", "HasCloverMap", "Clover_20"),
        new(ProgressId.MapGrandGate, "Song Gate Map", "HasSongGateMap", "Song_19_entrance"),
        new(ProgressId.MapHighHalls, "Hang Map", "HasHangMap", "Hang_06b"),
        new(ProgressId.MapCogworkCore, "Cog Map", "HasCogMap", "Cog_Bench"),
        new(ProgressId.MapCradle, "Cradle Map", "HasCradleMap", "Cradle_02", "Tube_Hub"),
        new(ProgressId.MapWeavenestAtla, "Weavehome Map", "HasWeavehomeMap", "Weave_12"),
        new(ProgressId.MapPutrifiedDucts, "Aqueduct Map", "HasAqueductMap", "Aqueduct_07"),
        new(ProgressId.MapMemorium, "Arborium Map", "HasArboriumMap", "Arborium_11"),
        new(ProgressId.MapSlab, "Slab Map", "HasSlabMap", "Slab_20"),
        new(ProgressId.MapWhiteward, "Ward Map", "HasWardMap", "Ward_01"),
        new(ProgressId.MapWhisperingVaults, "Library Map", "HasLibraryMap", "Library_04"),
        new(ProgressId.MapChoralChambers, "Halls Map", "HasHallsMap", "Bellway_City", "Song_01b"),
        new(ProgressId.BayKelpForestMap, "Bay Kelp Cave Map", "HasBayKelpForestMap", "Bay_Cave_08"),
        new(ProgressId.BayFortMap, "Bay Fort Map", "HasBayFortMap", "Bay_Fort_11"),
        new(ProgressId.BayGalleonMap, "BayGalleonMap", "HasBayGalleonMap", "Bay_Ship_01", "Bay_Ship_06", "Bay_Ship_08"),
        new(ProgressId.BlueIslandMap, "Blue Island Map", "HasBlueIslandMap", "Bay_Island_Lab")
    };

    // Only permanent transport access. The native travel flow owns each player's trip and respawn.
    internal static readonly (ProgressId Id, string Flag)[] BayTravelAccess =
    {
        (ProgressId.BaySubmersible, "UnlockedBaySubmersible"),
        (ProgressId.BaySubmersibleShells, "SubmersibleInstalledShells"),
        (ProgressId.BayDiscoveredReef, "DiscoveredLocation_Reef"),
        (ProgressId.BayDiscoveredRaft, "DiscoveredLocation_Raft"),
        (ProgressId.BayDiscoveredBlue, "DiscoveredLocation_Blue"),
        (ProgressId.BayDiscoveredFort, "DiscoveredLocation_Fort"),
        (ProgressId.BayDiscoveredMansion, "DiscoveredLocation_Mansion")
    };

    internal static readonly (ProgressId Id, string Asset)[] ReelbugDeposits =
    {
        (ProgressId.ReelbugAngel, "Reelbug Angel"),
        (ProgressId.ReelbugBlueJelly, "Reelbug Blue Jelly"),
        (ProgressId.ReelbugBluePrawn, "Reelbug Blue Prawn"),
        (ProgressId.ReelbugBlueTock, "Reelbug Blue Tock"),
        (ProgressId.ReelbugBoneBasic, "Reelbug Bone Basic"),
        (ProgressId.ReelbugBoneUrchin, "Reelbug Bone Urchin"),
        (ProgressId.ReelbugBoneWormTiny, "Reelbug Bone Worm Tiny"),
        (ProgressId.ReelbugBoneWorm, "Reelbug Bone Worm"),
        (ProgressId.ReelbugCauldronBug, "Reelbug Cauldron Bug"),
        (ProgressId.ReelbugChunky, "Reelbug Chunky"),
        (ProgressId.ReelbugCloverleaf, "Reelbug Cloverleaf"),
        (ProgressId.ReelbugCoralnut, "Reelbug Coralnut"),
        (ProgressId.ReelbugCucumber, "Reelbug Cucumber"),
        (ProgressId.ReelbugDeepFly, "Reelbug Deep Fly"),
        (ProgressId.ReelbugDeepJelly, "Reelbug Deep Jelly"),
        (ProgressId.ReelbugDeepWorm, "Reelbug Deep Worm"),
        (ProgressId.ReelbugDragonfly, "Reelbug Dragonfly"),
        (ProgressId.ReelbugFlit, "Reelbug Flit"),
        (ProgressId.ReelbugGoldSpindle, "Reelbug Gold Spindle"),
        (ProgressId.ReelbugGoldsack, "Reelbug Goldsack"),
        (ProgressId.ReelbugGourd, "Reelbug Gourd"),
        (ProgressId.ReelbugGrandIceflake, "Reelbug Grand Iceflake"),
        (ProgressId.ReelbugGrandJelly, "Reelbug Grand Jelly"),
        (ProgressId.ReelbugGreyrag, "Reelbug Greyrag"),
        (ProgressId.ReelbugHermitBasic, "Reelbug Hermit Basic"),
        (ProgressId.ReelbugHermitPod, "Reelbug Hermit Pod"),
        (ProgressId.ReelbugHermitPoint, "Reelbug Hermit Point"),
        (ProgressId.ReelbugIceflake, "Reelbug Iceflake"),
        (ProgressId.ReelbugIceshard, "Reelbug Iceshard"),
        (ProgressId.ReelbugJelly, "Reelbug Jelly"),
        (ProgressId.ReelbugKelpJelly, "Reelbug Kelp Jelly"),
        (ProgressId.ReelbugKite, "Reelbug Kite"),
        (ProgressId.ReelbugLongKite, "Reelbug Long Kite"),
        (ProgressId.ReelbugMosquitoLarva, "Reelbug Mosquito Larva"),
        (ProgressId.ReelbugMosquitoSpitLarva, "Reelbug Mosquito Spit Larva"),
        (ProgressId.ReelbugMoss, "Reelbug Moss"),
        (ProgressId.ReelbugMuckbaby, "Reelbug Muckbaby"),
        (ProgressId.ReelbugMucklip, "Reelbug Mucklip"),
        (ProgressId.ReelbugPondskater, "Reelbug Pondskater"),
        (ProgressId.ReelbugPrawnBaby, "Reelbug Prawn Baby"),
        (ProgressId.ReelbugRedCrab, "Reelbug Red Crab"),
        (ProgressId.ReelbugRedleaf, "Reelbug Redleaf"),
        (ProgressId.ReelbugRedwing, "Reelbug Redwing"),
        (ProgressId.ReelbugRockGlow, "Reelbug Rock Glow"),
        (ProgressId.ReelbugRock, "Reelbug Rock"),
        (ProgressId.ReelbugSail, "Reelbug Sail"),
        (ProgressId.ReelbugScuttler, "Reelbug Scuttler"),
        (ProgressId.ReelbugSeaCrab, "Reelbug Sea Crab"),
        (ProgressId.ReelbugSeaSlug, "Reelbug Sea Slug"),
        (ProgressId.ReelbugSeahorse, "Reelbug Seahorse"),
        (ProgressId.ReelbugServitor, "Reelbug Servitor"),
        (ProgressId.ReelbugShardswimmer, "Reelbug Shardswimmer"),
        (ProgressId.ReelbugSpindle, "Reelbug Spindle"),
        (ProgressId.ReelbugStickInsect, "Reelbug Stick Insect"),
        (ProgressId.ReelbugSwampWorm, "Reelbug Swamp Worm"),
        (ProgressId.ReelbugTarSlug, "Reelbug Tar Slug"),
        (ProgressId.ReelbugUrchin, "Reelbug Urchin"),
        (ProgressId.ReelbugWhiteFlit, "Reelbug White Flit"),
        (ProgressId.ReelbugWispcroak, "Reelbug Wispcroak"),
        (ProgressId.ReelbugWorm, "Reelbug Worm"),
    };

    internal static readonly BellwaySource[] Bellways =
    {
        new(ProgressId.BellwayDeepDocks, "Bellway_02", "UnlockedDocksStation"),
        new(ProgressId.BellwayFarFields, "Bellway_03", "UnlockedBoneforestEastStation"),
        new(ProgressId.BellwayGreymoor, "Bellway_04", "UnlockedGreymoorStation"),
        new(ProgressId.BellwayBellhart, "Belltown_basement", "UnlockedBelltownStation"),
        new(ProgressId.BellwayBlastedSteps, "Bellway_08", "UnlockedCoralTowerStation"),
        new(ProgressId.BellwayCitadel, "Bellway_City", "UnlockedCityStation"),
        new(ProgressId.BellwaySlab, "Slab_06", "UnlockedPeakStation"),
        new(ProgressId.BellwayShellwood, "Shellwood_19", "UnlockedShellwoodStation"),
        new(ProgressId.BellwayBilewater, "Bellway_Shadow", "UnlockedShadowStation"),
        new(ProgressId.BellwayPutrifiedDucts, "Bellway_Aqueduct", "UnlockedAqueductStation")
    };

    // All six paid Citadel pneumatic tube stations counted by GameManager.CheckTubeAchievements.
    // Tube_Hub has an empty Unlocked PD Bool and starts open by default.
    internal static readonly TubeSource[] Tubes =
    {
        new(ProgressId.TubeChoralChambers, "Song_01b", "UnlockedSongTube"),
        new(ProgressId.TubeUnderworks, "Under_22", "UnlockedUnderTube"),
        new(ProgressId.TubeGrandBellway, "Bellway_City", "UnlockedCityBellwayTube"),
        new(ProgressId.TubeHighHalls, "Hang_06b", "UnlockedHangTube"),
        new(ProgressId.TubeSongclave, "Song_Enclave_Tube", "UnlockedEnclaveTube"),
        new(ProgressId.TubeMemorium, "Arborium_Tube", "UnlockedArboriumTube")
    };

    // All twelve markers are permanent SceneData bools with the same object name and separate scene keys.
    internal static readonly BenchSource[] Benches =
    {
        new(ProgressId.BenchFarFieldsBellway, "Bellway_03"),
        new(ProgressId.BenchBlastedStepsBellway, "Bellway_08"),
        new(ProgressId.BenchPutrifiedDuctsBellway, "Bellway_Aqueduct"),
        new(ProgressId.BenchSlabBellway, "Bellway_Peak"),
        new(ProgressId.BenchBilewaterBellway, "Bellway_Shadow"),
        new(ProgressId.BenchMossGrotto, "Bone_01c"),
        new(ProgressId.BenchFarFieldsEast, "Bone_East_15"),
        new(ProgressId.BenchBlastedSteps, "Coral_02"),
        new(ProgressId.BenchDeepDocks, "Dock_01"),
        new(ProgressId.BenchChoralChambers, "Dust_10", "FixedDustBellBench"),
        new(ProgressId.BenchShellwoodWest, "Shellwood_01b"),
        new(ProgressId.BenchShellwoodEast, "Shellwood_08c")
    };

    internal const int MaxSilkHeartLevel = 3;

    // Descending order lets the receiver apply the highest advertised level in one write.
    internal static readonly ProgressId[] SilkHeartLevels =
        { ProgressId.SilkHeartLevel3, ProgressId.SilkHeartLevel2, ProgressId.SilkHeartLevel1 };

    internal static int GetSilkHeartLevel(ProgressId id) => id switch
    {
        ProgressId.SilkHeartLevel1 => 1,
        ProgressId.SilkHeartLevel2 => 2,
        ProgressId.SilkHeartLevel3 => MaxSilkHeartLevel,
        _ => 0
    };

    internal static int LimitSilkHeartGain(int currentLevel, int gain) =>
        gain > 0 ? Math.Min(gain, Math.Max(0, MaxSilkHeartLevel - currentLevel)) : gain;

    internal static readonly HashSet<ProgressId> RetiredIds = new() { ProgressId.ToolPouchBellhart };

    private static readonly ProgressId[] AllRegisteredIds = BuildAllIds();
    private static readonly HashSet<ProgressId> RegisteredSet = new(AllRegisteredIds);

    private static ProgressId[] BuildAllIds()
    {
        var list = new List<ProgressId>
        {
            ProgressId.Journal,
            ProgressId.GreatGourmandCompleted,
            ProgressId.GreatGourmandPaleOil,
            ProgressId.DivingBellKey,
            ProgressId.BayReturnWall,
            ProgressId.LastJudgeGate
        };
        list.AddRange(SilkHeartLevels);
        list.AddRange(GatedAbilities.Select(x => x.Id));
        list.AddRange(Melodies.Select(x => x.Id));
        list.AddRange(Pickups.Select(x => x.Id));
        list.AddRange(ShopCollectables.Select(x => x.Id));
        list.AddRange(Upgrades.Select(x => x.Id));
        list.AddRange(Fragments.Select(x => x.Id));
        list.AddRange(Tools.Select(x => x.Id));
        list.AddRange(Fleas.Select(x => x.Id));
        list.AddRange(Unlocks.Select(x => x.Id));
        list.AddRange(MovementAbilities.Select(x => x.Id));
        list.AddRange(ShopMaps.Select(x => x.Id));
        list.AddRange(WorldMaps.Select(x => x.Id));
        list.AddRange(Bellways.Select(x => x.Id));
        list.AddRange(Tubes.Select(x => x.Id));
        list.AddRange(BayTravelAccess.Select(x => x.Id));
        list.AddRange(ReelbugDeposits.Select(x => x.Id));
        list.AddRange(Benches.Select(x => x.Id));
        list.AddRange(SlabKeys.Select(x => x.Id));
        list.AddRange(QuestCatalog.GenericQuests.Select(x => x.Id));
        list.AddRange(EncounterDefeatCatalog.All.Select(x => x.Id));
        return list.ToArray();
    }

    internal static ProgressId[] AllIds() => AllRegisteredIds;

    internal static bool Contains(ProgressId id) => RegisteredSet.Contains(id);
}

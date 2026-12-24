// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// src/HollowConnect/CoopMenu.cs & CoopMod.cs room-rule lock semantics.
// Pure C# settings descriptors, preset cycling, and host-rule lock checks (no Unity/SSMP deps).

using System;

namespace SilkConnect.Ux;

public enum SettingCategory
{
    LocalInterface = 0,
    HostRoomRule = 1,
    Experimental = 2
}

public enum SettingKind
{
    Toggle = 0,
    Choice = 1,
    PercentInput = 2
}

public sealed class SettingDescriptor
{
    public string Id { get; }
    public string PluginGuid { get; }
    public string Section { get; }
    public string Key { get; }
    public SettingCategory Category { get; }
    public SettingKind Kind { get; }
    public string LabelKey { get; }
    public string DescriptionKey { get; }
    public string[] ChoiceKeys { get; }
    public bool RequiresRestartToApply { get; }
    public string? ParentId { get; }

    public SettingDescriptor(
        string id,
        string pluginGuid,
        string section,
        string key,
        SettingCategory category,
        SettingKind kind,
        string labelKey,
        string descriptionKey,
        string[]? choiceKeys = null,
        bool requiresRestartToApply = false,
        string? parentId = null)
    {
        Id = id;
        PluginGuid = pluginGuid;
        Section = section;
        Key = key;
        Category = category;
        Kind = kind;
        LabelKey = labelKey;
        DescriptionKey = descriptionKey;
        ChoiceKeys = choiceKeys ?? Array.Empty<string>();
        RequiresRestartToApply = requiresRestartToApply;
        ParentId = parentId;
    }

    public bool IsLocked(bool isConnectedOrHosting) =>
        Category != SettingCategory.LocalInterface && isConnectedOrHosting;
}

public static class SettingsCatalog
{
    public const string UxPluginGuid = "org.silkconnect.ux";
    public const string RoomPluginGuid = "org.silkconnect.room";
    public const string RescuePluginGuid = "org.silkconnect.rescue";
    public const string VisualsPluginGuid = "org.silkconnect.visuals";
    public const string SkinsPluginGuid = "org.silkconnect.skins";
    public const string ScalingPluginGuid = "org.silkconnect.scaling";
    public const string TargetingPluginGuid = "org.silkconnect.targeting";

    public static readonly int[] RescueLimitPresets = { 0, 1, 2, 3, 5, 10 };
    public static readonly float[] TeammateOpacityPresets = { 1.0f, 0.75f, 0.50f, 0.25f, 0.0f };
    public static readonly LanguagePreference[] LanguagePresets =
    {
        LanguagePreference.Auto,
        LanguagePreference.Zh,
        LanguagePreference.En,
        LanguagePreference.Ja
    };

    public static readonly SettingDescriptor[] All =
    {
        new("ux.language", UxPluginGuid, "Localization", "Language",
            SettingCategory.LocalInterface, SettingKind.Choice,
            "界面语言",
            "选择 SilkConnect 界面与提示语言；默认跟随游戏当前语言。",
            new[] { "跟随游戏", "简体中文", "English", "日本語" }),

        new("room.teammateStatus", RoomPluginGuid, "Interface", "TeammateStatus",
            SettingCategory.LocalInterface, SettingKind.Toggle,
            "队友状态条（本机）",
            "在右上角显示队友姓名、延迟和面具状态。仅影响本机，可随时开关。"),

        new("visuals.teammateOpacity", VisualsPluginGuid, "Visuals", "TeammateOpacity",
            SettingCategory.LocalInterface, SettingKind.Choice,
            "队友透明度（本机）",
            "调整本机看到的队友身体、刀光、丝技能与道具特效透明度；名字保持清晰可读，立即生效。",
            new[] { "关闭（不透明）", "75% 不透明", "50% 不透明", "25% 不透明", "完全透明" }),

        new("visuals.toolEffects", VisualsPluginGuid, "Visuals", "TeammateToolEffects",
            SettingCategory.LocalInterface, SettingKind.Toggle,
            "队友道具轻量特效（本机）",
            "同步显示队友使用红道具的精简无伤害特效（防卡顿池化），透明度自动跟随队友透明度设置。"),

        new("ux.offscreen", UxPluginGuid, "Interface", "OffscreenIndicators",
            SettingCategory.LocalInterface, SettingKind.Toggle,
            "屏外队友方位（本机）",
            "当同场景队友离开当前视野时，在屏幕边缘显示方向箭头、名字与距离。"),

        new("ux.chatEnhance", UxPluginGuid, "Chat", "HistoryAndCompletion",
            SettingCategory.LocalInterface, SettingKind.Toggle,
            "聊天历史与 Tab 补全（本机）",
            "聊天框支持 ↑/↓ 浏览历史消息、输入 / 显示命令提示，按 Tab 补全命令和队友名。"),

        new("ux.emergencyBench", UxPluginGuid, "Diagnostics", "EmergencyBenchEnabled",
            SettingCategory.LocalInterface, SettingKind.Toggle,
            "允许紧急回椅快捷键（本机）",
            "允许随时按 Ctrl+Alt+F12 断开联机、解除卡死并安全返回长椅保存（不扣念珠）。"),

        new("targeting.flexible", TargetingPluginGuid, "Targeting", "FlexibleTargeting",
            SettingCategory.HostRoomRule, SettingKind.Toggle,
            "Boss 与敌人索敌模式（房主）",
            "默认开启「灵活」：Boss 与普通敌人会在同场存活队友间灵活选靶，支持近身快速转火、受击拉仇恨与多玩家警戒感知（攻击连招中途不乱换人）；可切回「原版」。"),

        new("scaling.dynamicBossHealth", ScalingPluginGuid, "Scaling", "DynamicBossHealth",
            SettingCategory.HostRoomRule, SettingKind.Toggle,
            "Boss 动态血量（房主）",
            "默认关闭。按同场活跃人数增加 Boss 等效血量，不影响普通敌人。"),

        new("scaling.extraHealthPercent", ScalingPluginGuid, "Scaling", "ExtraHealthPerPlayer",
            SettingCategory.HostRoomRule, SettingKind.PercentInput,
            "Boss 血量加成（%）",
            "输入 0–400，默认 60。设为 60 时，双人 Boss 血量为 160%，三人为 196%，最高 10 倍。",
            parentId: "scaling.dynamicBossHealth"),

        new("scaling.ordinaryEnemyHealth", ScalingPluginGuid, "Scaling", "DynamicOrdinaryEnemyHealth",
            SettingCategory.HostRoomRule, SettingKind.Toggle,
            "普通敌人动态血量（房主）",
            "默认关闭。按同场活跃人数增加普通敌人等效血量，不影响 Boss。"),

        new("scaling.ordinaryExtraHealthPercent", ScalingPluginGuid, "Scaling", "OrdinaryExtraHealthPerPlayer",
            SettingCategory.HostRoomRule, SettingKind.PercentInput,
            "普通敌人血量加成（%）",
            "输入 0–400，默认 60。设为 20 时，双人普通敌人血量为 120%，三人为 124%，最高 10 倍。",
            parentId: "scaling.ordinaryEnemyHealth"),

        new("room.bossRanking", RoomPluginGuid, "Cooperation", "BossDamageRanking",
            SettingCategory.HostRoomRule, SettingKind.Toggle,
            "Boss 伤害占比榜（房主）",
            "统计并显示 Boss 与多波遭遇战的队伍伤害占比（按 F1 本机显隐）。房主开房前设置，开房后本局即刻生效并锁定。"),

        new("room.syncEncounterDefeats", RoomPluginGuid, "Cooperation", "SyncEncounterDefeats",
            SettingCategory.HostRoomRule, SettingKind.Toggle,
            "Boss 与连战击败进度同步（房主）",
            "默认开启。同步队伍已击败的 Boss 与连战状态给未击败的队友（自动避开记忆之心、结局与高危剧情战），防止老玩家看不见 Boss 而新人被独自拉进战斗；房主开房前可关闭，开房后本局锁定。"),

        new("rescue.enabled", RescuePluginGuid, "Rescue", "Enabled",
            SettingCategory.HostRoomRule, SettingKind.Toggle,
            "丝茧救援（房主）",
            "联机致死时原地化为可被队友针击救起的丝茧；钢魂存档沿用原生死亡。"),

        new("rescue.limit", RescuePluginGuid, "Rescue", "Limit",
            SettingCategory.HostRoomRule, SettingKind.Choice,
            "每人救援次数上限（房主）",
            "每位玩家坐长椅前可被救起的次数上限（默认不限）；设为有限次数时自动默认开启「救援耗尽后死亡观战」（仍可手动关闭）。",
            new[] { "不限", "1 次", "2 次", "3 次", "5 次", "10 次" }),

        new("rescue.bossVictory", RescuePluginGuid, "Rescue", "BossVictoryRescue",
            SettingCategory.HostRoomRule, SettingKind.Toggle,
            "Boss 击败后自动救起（房主）",
            "Boss 触发死亡事件或战局胜利后，在存活队友身旁以 1 格血免费救起本场成茧与观战队友，并保护剧情过场流程。",
            null),

        new("rescue.deathSpectate", RescuePluginGuid, "Rescue", "DeathSpectate",
            SettingCategory.HostRoomRule, SettingKind.Toggle,
            "救援耗尽后死亡观战（房主）",
            "Boss 战或跑图同房有存活队友时，救援次数耗尽或放弃后进入观战；次数耗尽观战中队友坐长椅可直接原地复活，随时可按 F6 或输入 /unwatch 返回。"),

        new("rescue.entryInvul", RescuePluginGuid, "Rescue", "PostEntryInvulnerability",
            SettingCategory.HostRoomRule, SettingKind.Toggle,
            "入场 1.5 秒免伤（房主）",
            "默认关闭。开启后，从场景激活开始最多免疫 1.5 秒敌人伤害。"),

        new("ux.ssmpSteamEntry", UxPluginGuid, "Experimental", "ShowSsmpSteamLobbyEntry",
            SettingCategory.Experimental, SettingKind.Toggle,
            "显示 Steam / 大厅联机入口（风险自担）",
            "默认隐藏 SSMP 原生 Steam 与大厅联机入口，仅保留局域网/直连。开启后可在「局域网联机」界面切换至 SSMP 原生 Steam/大厅页面；可能出现连接异常、同步不稳或版本兼容问题，相关风险由玩家自行承担。")
    };

    public static int RescueLimitToIndex(int limit)
    {
        for (int i = 0; i < RescueLimitPresets.Length; i++)
            if (RescueLimitPresets[i] == limit) return i;
        return 0;
    }

    public static int IndexToRescueLimit(int index)
    {
        if (index < 0 || index >= RescueLimitPresets.Length) return 0;
        return RescueLimitPresets[index];
    }

    public static int CycleIndex(int current, int count, int delta)
    {
        if (count <= 0) return 0;
        int next = (current + delta) % count;
        return next < 0 ? next + count : next;
    }

    public static string FormatRescueLimit(int limit, string language) =>
        limit <= 0
            ? UxLocalization.Get("不限", language)
            : UxLocalization.Format("{0} 次", language, limit);

    public static int TeammateOpacityToIndex(float opacity)
    {
        float clamped = float.IsNaN(opacity) || float.IsInfinity(opacity) ? 1.0f : Math.Max(0f, Math.Min(1f, opacity));
        int best = 0;
        float bestDiff = float.MaxValue;
        for (int i = 0; i < TeammateOpacityPresets.Length; i++)
        {
            float diff = Math.Abs(TeammateOpacityPresets[i] - clamped);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = i;
            }
        }
        return best;
    }

    public static float IndexToTeammateOpacity(int index)
    {
        if (index < 0 || index >= TeammateOpacityPresets.Length) return 1.0f;
        return TeammateOpacityPresets[index];
    }

    public static string FormatTeammateOpacity(float opacity, string language)
    {
        float clamped = float.IsNaN(opacity) || float.IsInfinity(opacity) ? 1.0f : Math.Max(0f, Math.Min(1f, opacity));
        if (clamped >= 0.999f) return UxLocalization.Get("关闭（不透明）", language);
        if (clamped <= 0.001f) return UxLocalization.Get("完全透明", language);
        int pct = (int)Math.Round(clamped * 100f);
        return UxLocalization.Format("{0}% 不透明", language, pct);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using SilkConnect.Ux;

int passed = 0;

void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException("FAILED: " + label);
    passed++;
}

void CheckEq<T>(T actual, T expected, string label)
{
    if (!EqualityComparer<T>.Default.Equals(actual, expected))
        throw new InvalidOperationException($"FAILED [{label}]: expected '{expected}', actual '{actual}'");
    passed++;
}

// 1. Localization tests
Check(UxLocalization.EntryCount >= 60, "catalog has full UX entries");
CheckEq(UxLocalization.NormalizeLanguage("ZH_CN"), "ZH", "normalize ZH_CN");
CheckEq(UxLocalization.NormalizeLanguage("zh-tw"), "ZH", "normalize zh-tw");
CheckEq(UxLocalization.NormalizeLanguage("JA"), "JA", "normalize JA");
CheckEq(UxLocalization.NormalizeLanguage("ja-JP"), "JA", "normalize ja-JP");
CheckEq(UxLocalization.NormalizeLanguage("EN_US"), "EN", "normalize EN_US");
CheckEq(UxLocalization.NormalizeLanguage("FR"), "EN", "normalize fallback FR->EN");
CheckEq(UxLocalization.NormalizeLanguage(null), "EN", "normalize null->EN");

CheckEq(UxLocalization.ResolveLanguage(LanguagePreference.Auto, "ZH_CN"), "ZH", "resolve Auto ZH");
CheckEq(UxLocalization.ResolveLanguage(LanguagePreference.Auto, "JA"), "JA", "resolve Auto JA");
CheckEq(UxLocalization.ResolveLanguage(LanguagePreference.En, "ZH_CN"), "EN", "resolve explicit EN override");
CheckEq(UxLocalization.ResolveLanguage(LanguagePreference.Ja, "EN"), "JA", "resolve explicit JA override");

Check(UxLocalization.TryParsePreference("auto", out var pAuto) && pAuto == LanguagePreference.Auto, "parse auto");
Check(UxLocalization.TryParsePreference("zh-cn", out var pZh) && pZh == LanguagePreference.Zh, "parse zh-cn");
Check(UxLocalization.TryParsePreference("EN", out var pEn) && pEn == LanguagePreference.En, "parse EN");
Check(UxLocalization.TryParsePreference("jp", out var pJa) && pJa == LanguagePreference.Ja, "parse jp");
Check(!UxLocalization.TryParsePreference("klingon", out _), "reject unknown language");

CheckEq(UxLocalization.Get("SilkConnect 设置", "ZH"), "SilkConnect 设置", "exact ZH");
CheckEq(UxLocalization.Get("SilkConnect 设置", "EN"), "SilkConnect Settings", "exact EN");
CheckEq(UxLocalization.Get("SilkConnect 设置", "JA"), "SilkConnect 設定", "exact JA");

CheckEq(
    UxLocalization.Get("SilkConnect：诊断已导出到 C:\\Users\\测试\\diag.json", "EN"),
    "SilkConnect: Diagnostics exported to C:\\Users\\测试\\diag.json",
    "template capture preserves path opaquely in EN");
CheckEq(
    UxLocalization.Get("已回到安全长椅（Bone_04）并保存；可重新联机", "JA"),
    "安全なベンチ（Bone_04）へ戻り保存しました。再接続できます。",
    "template capture preserves scene name opaquely in JA");
CheckEq(
    UxLocalization.Get("关闭\n开启", "EN"),
    "Off\nOn",
    "multiline translation splits cleanly");

// 2. Settings catalog & lock semantics
var settingIds = new HashSet<string>(StringComparer.Ordinal);
var catalogSources = new HashSet<string>(UxLocalization.Sources, StringComparer.Ordinal);
foreach (var item in SettingsCatalog.All)
{
    Check(settingIds.Add(item.Id), "unique setting id: " + item.Id);
    Check(catalogSources.Contains(item.LabelKey), "label translated: " + item.Id);
    Check(catalogSources.Contains(item.DescriptionKey), "description translated: " + item.Id);
    foreach (var choice in item.ChoiceKeys)
    {
        Check(catalogSources.Contains(choice) || UxLocalization.Get(choice, "EN") != choice || choice == "English",
            "choice localized: " + choice);
    }
    if (item.Category == SettingCategory.LocalInterface)
    {
        Check(!item.IsLocked(false) && !item.IsLocked(true), "local setting never locked: " + item.Id);
    }
    else
    {
        Check(!item.IsLocked(false), "host rule unlocked offline: " + item.Id);
        Check(item.IsLocked(true), "host rule locked online: " + item.Id);
    }
}
CheckEq(SettingsCatalog.RescueLimitToIndex(0), 0, "limit 0 -> idx 0");
CheckEq(SettingsCatalog.RescueLimitToIndex(5), 4, "limit 5 -> idx 4");
CheckEq(SettingsCatalog.RescueLimitToIndex(999), 0, "unknown limit -> idx 0");
CheckEq(SettingsCatalog.IndexToRescueLimit(5), 10, "idx 5 -> 10");
CheckEq(SettingsCatalog.CycleIndex(0, 4, -1), 3, "cycle wrap backward");
CheckEq(SettingsCatalog.CycleIndex(3, 4, 1), 0, "cycle wrap forward");
CheckEq(SettingsCatalog.FormatRescueLimit(0, "EN"), "Unlimited", "format unlimited EN");
CheckEq(SettingsCatalog.FormatRescueLimit(3, "EN"), "3x", "format 3x EN");
CheckEq(SettingsCatalog.FormatRescueLimit(3, "JA"), "3 回", "format 3 JA");
Check(settingIds.Contains("visuals.teammateOpacity"), "contains visuals.teammateOpacity");
Check(settingIds.Contains("visuals.toolEffects"), "contains visuals.toolEffects");
CheckEq(SettingsCatalog.TeammateOpacityToIndex(1.0f), 0, "opacity 1.0 -> idx 0");
CheckEq(SettingsCatalog.TeammateOpacityToIndex(0.5f), 2, "opacity 0.5 -> idx 2");
CheckEq(SettingsCatalog.TeammateOpacityToIndex(0.0f), 4, "opacity 0.0 -> idx 4");
CheckEq(SettingsCatalog.FormatTeammateOpacity(1.0f, "EN"), "Off (100%)", "format opacity 100 EN");
CheckEq(SettingsCatalog.FormatTeammateOpacity(0.5f, "EN"), "50% Opacity", "format opacity 50 EN");
CheckEq(SettingsCatalog.FormatTeammateOpacity(0.0f, "JA"), "完全透明（0%）", "format opacity 0 JA");
var opacitySubs = ChatCompletionEngine.GetCompletions("/scopacity ", connected: true, new[] { "/scopacity" }, null, null);
Check(opacitySubs.Count == 5 && opacitySubs.Contains("/scopacity 50"), "scopacity subcommand completion");
var toolsSubs = ChatCompletionEngine.GetCompletions("/sctools ", connected: true, new[] { "/sctools" }, null, null);
Check(toolsSubs.Count == 3 && toolsSubs.Contains("/sctools toggle"), "sctools subcommand completion");
var skinSubs = ChatCompletionEngine.GetCompletions("/scskin ", connected: true, new[] { "/scskin" }, null, null);
Check(skinSubs.Contains("/scskin teammates on") && skinSubs.Contains("/scskin teammates off"), "scskin teammates completion");
Check(skinSubs.Contains("/scskin share on") && skinSubs.Contains("/scskin share off"), "scskin sharing completion");
CheckEq(UxLocalization.Get("向队友展示我的皮肤", "EN"), "Show My Skin to Teammates", "outbound sharing label");
CheckEq(UxLocalization.Format("队友看到的我 · {0}：{1}", "JA", "A", "WP"), "A から見た自分：WP", "outbound view JA");
CheckEq(UxLocalization.Format("我看到的队友 · {0}：{1}", "EN", "B", "WP"), "My view of B: WP", "inbound view EN");
foreach (var key in new[] { "本机预览", "查看队友", "暂无队友", "未确认", "等待同场确认", "已匹配，等待加载", "已显示「{0}」",
    "扫描未完成，请检查皮肤包后重试。", "正在验证皮肤，请稍候。", "当前皮肤已移除，已恢复原版外观。", "无法确认原皮肤，请重新选择。", "已验证并更新当前皮肤。",
    "缺少对应变体 · 请核对武器和特效", "无法确认变体 · 暂用原版", "仅确认本体 · 武器和特效使用原版", "仅按名称匹配 · 无法确认版本",
    "缺少「{0}」· 安装后重新扫描", "版本不一致 · 请核对皮肤包版本", "已关闭队友皮肤", "部分加载 · 部分动作使用原版", "加载失败 · 请检查皮肤包" })
    Check(UxLocalization.Get(key, "EN") != key && UxLocalization.Get(key, "JA") != key, "translated skin status: " + key);
CheckEq(UxLocalization.Get("显示队友皮肤", "EN"), "Show Teammate Skins", "skin teammate toggle EN");
CheckEq(UxLocalization.Get("打开皮肤目录", "JA"), "スキンフォルダを開く", "skin folder button JA");
Check(settingIds.Contains("targeting.flexible"), "contains targeting.flexible");
var targetDesc = SettingsCatalog.All.Single(s => s.Id == "targeting.flexible");
CheckEq(targetDesc.Category, SettingCategory.HostRoomRule, "targeting.flexible is HostRoomRule");
Check(!targetDesc.RequiresRestartToApply, "targeting.flexible applies on host start without restart");
CheckEq(UxLocalization.Get("灵活", "EN"), "Flexible", "targeting mode Flexible EN");
CheckEq(UxLocalization.Get("原版", "JA"), "バニラ", "targeting mode Vanilla JA");

Check(settingIds.Contains("scaling.dynamicBossHealth"), "contains scaling.dynamicBossHealth");
Check(settingIds.Contains("scaling.extraHealthPercent"), "contains scaling.extraHealthPercent");
Check(settingIds.Contains("scaling.ordinaryEnemyHealth"), "contains scaling.ordinaryEnemyHealth");
var ordDesc = SettingsCatalog.All.Single(s => s.Id == "scaling.ordinaryEnemyHealth");
var pctDesc = SettingsCatalog.All.Single(s => s.Id == "scaling.extraHealthPercent");
Check(ordDesc.ParentId == null, "Ordinary toggle independent of boss");
var ordPct = SettingsCatalog.All.Single(s => s.Id == "scaling.ordinaryExtraHealthPercent");
CheckEq(ordPct.ParentId, ordDesc.Id, "Ordinary percent grouped with ordinary toggle");
CheckEq(ordPct.Kind, SettingKind.PercentInput, "Ordinary percent is editable");
CheckEq(ordPct.Key, "OrdinaryExtraHealthPerPlayer", "Separate ordinary config key");
CheckEq(pctDesc.Key, "ExtraHealthPerPlayer", "Preserve legacy boss config key");
Check(ordPct.IsLocked(true) && !ordPct.IsLocked(false), "Ordinary percent is a host rule");
CheckEq(pctDesc.ParentId, "scaling.dynamicBossHealth", "extraHealthPercent is child of dynamicBossHealth");
CheckEq(pctDesc.Kind, SettingKind.PercentInput, "extraHealthPercent uses PercentInput");
CheckEq(UxLocalization.Get("确认配置并进入游戏", "EN"), "Confirm & Enter Game", "host launch CTA EN");

// Boss Damage Ranking now hot-reads at host start (no restart required)
var rankDesc = SettingsCatalog.All.Single(s => s.Id == "room.bossRanking");
Check(!rankDesc.RequiresRestartToApply, "bossRanking no longer requires restart");

// Boss & Arena Defeat Sync is a HostRoomRule toggle applied on host start
var encounterSyncDesc = SettingsCatalog.All.Single(s => s.Id == "room.syncEncounterDefeats");
CheckEq(encounterSyncDesc.Category, SettingCategory.HostRoomRule, "room.syncEncounterDefeats is HostRoomRule");
CheckEq(encounterSyncDesc.Kind, SettingKind.Toggle, "room.syncEncounterDefeats is Toggle");
Check(!encounterSyncDesc.RequiresRestartToApply, "room.syncEncounterDefeats applies on host start without restart");
CheckEq(UxLocalization.Get(encounterSyncDesc.LabelKey, "EN"), "Boss & Arena Defeat Sync (Host)", "syncEncounterDefeats label EN");
CheckEq(UxLocalization.Get(encounterSyncDesc.LabelKey, "JA"), "ボス・連戦撃破状態の同期（ホスト）", "syncEncounterDefeats label JA");

CheckEq(UxLocalization.Get("局域网联机", "EN"), "LAN Multiplayer", "LAN menu title EN");
CheckEq(UxLocalization.Get("局域网联机", "JA"), "LANマルチプレイ", "LAN menu title JA");

Check(!SettingsCatalog.All.Any(s => s.Id == "ux.ssmpSteamEntry" || s.Key == "ShowSsmpSteamLobbyEntry"),
    "Legacy SSMP Steam mode cannot be selected");

// 2b. LAN menu validation, masking & failure mapping
Check(LanMenuRules.ValidateUsername("  大黄蜂_01  ", out var uOk, out _) && uOk == "大黄蜂_01", "valid CJK username");
Check(!LanMenuRules.ValidateUsername("   ", out _, out _), "reject blank username");
Check(!LanMenuRules.ValidateUsername(new string('a', 21), out _, out _), "reject >20 username");
Check(LanMenuRules.ValidateAddress("127.0.0.1", out var aOk, out _) && aOk == "127.0.0.1", "valid IP address");
Check(!LanMenuRules.ValidateAddress("127.0.0.1 80", out _, out _), "reject address with space");
Check(!LanMenuRules.ValidateAddress("", out _, out _), "reject empty address");
Check(LanMenuRules.ValidatePort("26960", out var pOk, out _) && pOk == 26960, "valid port");
Check(!LanMenuRules.ValidatePort("0", out _, out _), "reject port 0");
Check(!LanMenuRules.ValidatePort("65536", out _, out _), "reject port 65536");
CheckEq(LanMenuRules.SanitizePortInput("26a9b60xyz"), "26960", "sanitize port digits capped at 5");
CheckEq(LanMenuRules.MaskAddress(""), "", "mask empty");
CheckEq(LanMenuRules.MaskAddress("1.1.1.1"), "•••••••", "mask IPv4");
CheckEq(LanMenuRules.MaskAddress("very-long-frp-domain.example.com").Length, 16, "mask long address capped at 16");
CheckEq(LanMenuRules.MapFailureReasonKey("InvalidAddons"), "双方模组不兼容", "map InvalidAddons");
CheckEq(LanMenuRules.MapFailureReasonKey("TimedOut"), "连接超时", "map TimedOut");
CheckEq(LanMenuRules.MapFailureReasonKey("SocketException"), "网络错误", "map SocketException");

// 3. Chat history state
var history = new ChatHistoryState(limit: 3);
history.RecordSubmit("   ");
CheckEq(history.Count, 0, "whitespace submit ignored");
history.RecordSubmit("/tp SilkHost");
history.RecordSubmit("/tp SilkHost");
CheckEq(history.Count, 1, "consecutive duplicate deduplicated");
history.RecordSubmit("hello");
history.RecordSubmit("/schud on");
history.RecordSubmit("/scdebug show");
CheckEq(history.Count, 3, "history bounded at limit");

Check(history.TryStepUp("draft text", out var h1) && h1 == "/scdebug show", "up 1");
Check(history.TryStepUp(h1, out var h2) && h2 == "/schud on", "up 2");
Check(history.TryStepUp(h2, out var h3) && h3 == "hello", "up 3 (oldest kept)");
Check(!history.TryStepUp(h3, out _), "up past oldest stops");
Check(history.TryStepDown(out var d1) && d1 == "/schud on", "down 1");
Check(history.TryStepDown(out var d2) && d2 == "/scdebug show", "down 2");
Check(history.TryStepDown(out var d3) && d3 == "draft text", "down restores draft");
Check(!history.TryStepDown(out _), "down past draft stops");

// 4. Chat completion & Tab cycling
var primaries = new[] { "/tp", "/schud", "/scroom", "/screscue", "/scdebug", "/scsettings" };
var aliases = new[] { "/teleport", "/sc_debug", "/scmenu" };
var peers = new[] { "SilkHost", "Silk Guest", "Hornet", "silkhost" };

var cmdMatches = ChatCompletionEngine.GetCompletions("/t", connected: true, primaries, aliases, peers);
Check(cmdMatches.Count == 3 && cmdMatches[0] == "/tp " && cmdMatches[1] == "/team" && cmdMatches[2] == "/teleport ",
    "command priority: primary < built-in connected < alias, argument-taking appends space");

var offlineCmdMatches = ChatCompletionEngine.GetCompletions("/t", connected: false, primaries, aliases, peers);
Check(offlineCmdMatches.Count == 2 && offlineCmdMatches[0] == "/tp " && offlineCmdMatches[1] == "/teleport ",
    "offline hides built-in server /team");

var tpAll = ChatCompletionEngine.GetCompletions("/tp ", connected: true, primaries, aliases, peers);
CheckEq(tpAll.Count, 3, "tp deduplicates case-insensitively");
CheckEq(tpAll[0], "/tp Hornet", "tp sorted alpha 0");
CheckEq(tpAll[1], "/tp \"Silk Guest\"", "tp auto-quotes spaced name");
CheckEq(tpAll[2], "/tp SilkHost", "tp sorted alpha 2");

var tpQuoted = ChatCompletionEngine.GetCompletions("/tp \"silk ", connected: true, primaries, aliases, peers);
CheckEq(tpQuoted.Count, 1, "tp quoted prefix match");
CheckEq(tpQuoted[0], "/tp \"Silk Guest\"", "tp quoted result");

var tpInvalid = ChatCompletionEngine.GetCompletions("/tp Silk G", connected: true, primaries, aliases, peers);
CheckEq(tpInvalid.Count, 0, "tp rejects unquoted whitespace");

var watchCmds = ChatCompletionEngine.GetCompletions("/w", connected: true, new[] { "/watch", "/unwatch" }, new[] { "/spectate" }, peers);
Check(watchCmds.Count == 1 && watchCmds[0] == "/watch ", "watch command appends trailing space");

var watchPeers = ChatCompletionEngine.GetCompletions("/watch ", connected: true, new[] { "/watch", "/unwatch" }, new[] { "/spectate" }, peers);
CheckEq(watchPeers.Count, 3, "watch completes online teammate names");
CheckEq(watchPeers[0], "/watch Hornet", "watch peer 0");
CheckEq(watchPeers[1], "/watch \"Silk Guest\"", "watch auto-quotes spaced name");
CheckEq(watchPeers[2], "/watch SilkHost", "watch peer 2");

var unwatchCmd = ChatCompletionEngine.GetCompletions("/unw", connected: true, new[] { "/watch", "/unwatch" }, new[] { "/unspectate" }, peers);
Check(unwatchCmd.Count == 1 && unwatchCmd[0] == "/unwatch", "unwatch takes no trailing space");

var subHud = ChatCompletionEngine.GetCompletions("/schud o", connected: true, primaries, aliases, peers);
Check(subHud.SequenceEqual(new[] { "/schud off", "/schud on" }), "schud subcommands");

var subDebug = ChatCompletionEngine.GetCompletions("/scdebug r", connected: true, primaries, aliases, peers);
Check(subDebug.SequenceEqual(new[] { "/scdebug recover confirm" }), "scdebug recover confirm");

var cycler = new ChatTabCycler();
IReadOnlyList<string> Provider(string p) => ChatCompletionEngine.GetCompletions(p, true, primaries, aliases, peers);
Check(cycler.TryAdvance("/tp S", Provider, out var c1) && c1 == "/tp \"Silk Guest\"", "tab cycle 1");
Check(cycler.TryAdvance(c1, Provider, out var c2) && c2 == "/tp SilkHost", "tab cycle 2");
Check(cycler.TryAdvance(c2, Provider, out var c3) && c3 == "/tp \"Silk Guest\"", "tab cycle wraps");
cycler.Clear();

CheckEq(ChatCompletionEngine.ComputeGhostSuffix("/tp Silk", "/tp \"Silk Guest\""), " Guest",
    "ghost suffix unquotes spaced teammate name seamlessly");
CheckEq(ChatCompletionEngine.ComputeGhostSuffix("/scde", "/scdebug "), "bug ",
    "ghost suffix for command completion");
CheckEq(ChatCompletionEngine.ComputeGhostSuffix("/tp \"Silk", "/tp \"Silk Guest\""), " Guest\"",
    "ghost suffix keeps closing quote when user typed opening quote");

// 5. Same-room off-screen locator rules
var onScreen = LocatorRules.ProjectOffscreen(0.5f, 0.5f, 10f, 1280f, 720f);
Check(onScreen.VisibleOnScreen, "center viewport is visible");

var rightOff = LocatorRules.ProjectOffscreen(1.4f, 0.5f, 10f, 1280f, 720f);
Check(!rightOff.VisibleOnScreen && rightOff.Arrow == "▶" && Math.Abs(rightOff.ScreenX - (1280f - 112f)) < 0.5f,
    "right offscreen projects to right margin");

var leftOff = LocatorRules.ProjectOffscreen(-0.3f, 0.5f, 10f, 1280f, 720f);
Check(!leftOff.VisibleOnScreen && leftOff.Arrow == "◀" && Math.Abs(leftOff.ScreenX - 112f) < 0.5f,
    "left offscreen projects to left margin");

var topOff = LocatorRules.ProjectOffscreen(0.5f, 1.3f, 10f, 1280f, 720f);
Check(!topOff.VisibleOnScreen && topOff.Arrow == "▲" && Math.Abs(topOff.ScreenY - 54f) < 0.5f,
    "top offscreen projects to top margin");

var bottomOff = LocatorRules.ProjectOffscreen(0.5f, -0.3f, 10f, 1280f, 720f);
Check(!bottomOff.VisibleOnScreen && bottomOff.Arrow == "▼" && Math.Abs(bottomOff.ScreenY - (720f - 54f)) < 0.5f,
    "bottom offscreen projects to bottom margin");

var behindCam = LocatorRules.ProjectOffscreen(0.8f, 0.5f, -5f, 1280f, 720f);
Check(!behindCam.VisibleOnScreen && behindCam.Arrow == "◀",
    "behind camera flips horizontal direction");

var overlaps = new List<OffscreenMarkerLayout>
{
    new() { PlayerId = 1, ScreenX = 1168f, ScreenY = 360f },
    new() { PlayerId = 2, ScreenX = 1168f, ScreenY = 364f },
    new() { PlayerId = 3, ScreenX = 112f, ScreenY = 362f }
};
LocatorRules.SeparateVerticalOverlaps(overlaps, minGap: 30f, minY: 40f, maxY: 680f);
Check(Math.Abs(overlaps[1].ScreenY - overlaps[0].ScreenY) >= 29.5f, "same-edge markers separated");
Check(Math.Abs(overlaps[2].ScreenY - 362f) < 0.01f, "opposite-edge marker untouched");

// 6. Diagnostics event ring, emergency bench resolver, risks & redacted JSON
var ring = new UxDebugEventRing(capacity: 3);
ring.Add(1.0, UxDebugSeverity.Info, "e1", "Tut_01", "player=Alice ip=192.168.1.50");
ring.Add(2.0, UxDebugSeverity.Warning, "e2", "Tut_02", "token=secret123");
ring.Add(3.0, UxDebugSeverity.Critical, "e3", "Bone_04", "ok");
ring.Add(4.0, UxDebugSeverity.Info, "e4", "Bonetown", "done");
var ringSnap = ring.Snapshot();
CheckEq(ringSnap.Count, 3, "ring bounded at 3");
CheckEq(ringSnap[0].Code, "e2", "ring drops oldest");
CheckEq(ringSnap[2].Code, "e4", "ring keeps newest");
CheckEq(ringSnap[2].Sequence, 4L, "ring sequence monotonic");

var normalBench = EmergencyBenchTargetResolver.Resolve(blackThreadWorld: false, skullKingInvaded: false, skullKingBenchMended: false);
CheckEq(normalBench.Scene, "Bonetown", "normal emergency target Bonetown");
CheckEq(normalBench.Marker, "RestBench", "normal emergency marker RestBench");
CheckEq(normalBench.RespawnType, 1, "normal emergency respawnType=1");

var invadedBench = EmergencyBenchTargetResolver.Resolve(blackThreadWorld: false, skullKingInvaded: true, skullKingBenchMended: false);
CheckEq(invadedBench.Scene, "Bone_04", "skull king unmended falls back to Bone_04");

var mendedBench = EmergencyBenchTargetResolver.Resolve(blackThreadWorld: false, skullKingInvaded: true, skullKingBenchMended: true);
CheckEq(mendedBench.Scene, "Bonetown", "skull king mended uses Bonetown");

var act3Bench = EmergencyBenchTargetResolver.Resolve(blackThreadWorld: true, skullKingInvaded: false, skullKingBenchMended: true);
CheckEq(act3Bench.Scene, "Bone_04", "Act 3 falls back to Bone_04");

var cleanSnap = new SilkSafetySnapshot
{
    SceneName = "Tut_02",
    GameManagerScene = "Tut_02",
    GameStateName = "PLAYING",
    HasFinishedEnteringScene = true,
    HeroInPosition = true,
    HeroCanInput = true,
    HeroAcceptingInput = true,
    BodySimulated = true,
    Connected = true
};
CheckEq(cleanSnap.RiskCodes().Count, 0, "clean snapshot has 0 risks");

var lockedSnap = new SilkSafetySnapshot
{
    SceneName = "Tut_02",
    GameManagerScene = "Tut_02",
    GameStateName = "PLAYING",
    HasFinishedEnteringScene = true,
    HeroInPosition = true,
    HeroAcceptingInput = false,
    HeroControlRelinquished = true,
    HeroBoxInactive = true,
    BodySimulated = false,
    DisablePause = true,
    Connected = false,
    RescueDown = false
};
var risks = lockedSnap.RiskCodes();
Check(risks.Contains("hero-control-lock"), "detects hero-control-lock");
Check(risks.Contains("hero-box-left-inactive"), "detects hero-box-left-inactive");
Check(risks.Contains("hero-rigidbody-disabled"), "detects hero-rigidbody-disabled");
Check(risks.Contains("pause-disabled-during-play"), "detects pause-disabled-during-play");

lockedSnap.IsInSceneTransition = true;
lockedSnap.HasActiveSceneLoad = true;
CheckEq(lockedSnap.RiskCodes().Count, 0, "active scene load suppresses false lock risks");

var offlineRescue = new SilkSafetySnapshot { Connected = false, RescueDown = true };
Check(offlineRescue.RiskCodes().Contains("rescue-transient-while-offline"), "detects offline rescue transient");

string json = SafeDiagnosticsFormatter.Format(cleanSnap, ringSnap, "2026-12-01T19:45:00Z");
using var doc = JsonDocument.Parse(json);
CheckEq(doc.RootElement.GetProperty("scene").GetString(), "Tut_02", "JSON scene round-trip");
Check(!json.Contains("secret123", StringComparison.Ordinal), "JSON redacts token");
CheckEq(SafeDiagnosticsFormatter.Redact("player=Bob ip=10.0.0.42 token=abc"), "player=<redacted> ip=<redacted> token=<redacted>",
    "redactor scrubs player, ip, and token");
CheckEq(SafeDiagnosticsFormatter.Redact("connect to 192.168.12.34:7777"), "connect to <redacted>:7777",
    "redactor scrubs bare IPv4");

// 7. F3 random-sequence teleport localization
CheckEq(
    UxLocalization.Get("快捷键：F3 传送队友 · F8 设置 · F9 诊断 · Ctrl+Alt+F12 紧急回椅", "EN"),
    "Hotkeys: F3 Teleport · F8 Settings · F9 Diagnostics · Ctrl+Alt+F12 Emergency Bench",
    "F3 hotkey footer EN");
CheckEq(
    UxLocalization.Get("快捷键：F3 传送队友 · F8 设置 · F9 诊断 · Ctrl+Alt+F12 紧急回椅", "JA"),
    "ショートカット：F3 仲間へ転送 · F8 設定 · F9 診断 · Ctrl+Alt+F12 緊急ベンチ帰還",
    "F3 hotkey footer JA");
CheckEq(
    UxLocalization.Format("正在按随机顺序传送到 {0}…", "EN", "SilkGuest"),
    "Teleporting to SilkGuest (random order)...",
    "F3 random-order teleport notice EN");
CheckEq(
    UxLocalization.Format("正在传送到 {0}…", "JA", "SilkHost"),
    "SilkHost へ転送中…",
    "F3 single-target teleport notice JA");
CheckEq(
    UxLocalization.Format("已传送到 {0} 附近", "EN", "SilkHost"),
    "Teleported near SilkHost.",
    "teleport arrival notice EN");

Console.WriteLine($"UxRules passed: {passed} assertions.");

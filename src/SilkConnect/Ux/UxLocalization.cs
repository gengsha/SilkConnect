// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// src/Shared/Translation.cs & src/Shared/Translations.tsv.
// Pure C# localization engine and catalog (ZH / EN / JA) with opaque placeholder captures;
// no Unity, BepInEx, or SSMP dependencies so it can be unit-tested standalone.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace SilkConnect.Ux;

public enum LanguagePreference
{
    Auto = 0,
    Zh = 1,
    En = 2,
    Ja = 3
}

public static class UxLocalization
{
    private sealed class Entry
    {
        internal readonly string Source;
        internal readonly string English;
        internal readonly string Japanese;
        internal readonly Regex? Pattern;

        internal Entry(string source, string english, string japanese, Regex? pattern)
        {
            Source = source;
            English = english;
            Japanese = japanese;
            Pattern = pattern;
        }

        internal string Value(string language) => language == "JA" ? Japanese : English;
    }

    private static readonly (string Zh, string En, string Ja)[] RawCatalog =
    {
        // Settings panel chrome & categories
        ("SilkConnect 设置", "SilkConnect Settings", "SilkConnect 設定"),
        ("SilkConnect 设置 (F8)", "SilkConnect Settings (F8)", "SilkConnect 設定 (F8)"),
        ("开房前模组配置", "Pre-Host Mod Settings", "ホスト開始前の設定"),
        ("返回选档", "Back to Saves", "セーブ選択へ戻る"),
        ("确认配置并进入游戏", "Confirm & Enter Game", "設定を確定してゲーム開始"),
        ("房主开房前提示：可先核对下方房主联机规则（进入房间后将锁定），配置完成后点击底部按钮直接进入游戏。", "Host Pre-Launch Notice: review Host Room Rules below (locked once hosting), then click below to enter the game.", "ホスト開始前案内：下のホスト設定を確認してから、下のボタンでゲームに入ってください（開始後はロックされます）。"),
        ("界面与体验（本机即时生效）", "Interface & Experience (Local, Instant)", "UI・体験（ローカル即時反映）"),
        ("房主联机规则（开房前设置）", "Host Room Rules (Set Before Hosting)", "ホスト設定（部屋作成前に変更）"),
        ("联机中已锁定。请先断开联机；房主还需停止开房，再返回此处修改。", "Locked while connected. Disconnect first; hosts must stop hosting before changing this.", "接続中はロックされています。切断し、ホストは部屋を閉じてから変更してください。"),
        ("修改后需重新开房生效；Boss 伤害占比榜需重启游戏后生效。", "Takes effect on next host start; Boss Damage Ranking requires restarting the game.", "次回ホスト開始時に反映されます（ボスダメージ割合表はゲーム再起動が必要）。"),
        ("房主规则将在开房后生效并锁定；Boss 伤害占比榜需重启游戏后生效。", "Host rules take effect and lock when hosting starts; Boss Damage Ranking requires restarting the game.", "ホスト設定は部屋開始時に反映・ロックされます（ボスダメージ割合表のみゲーム再起動が必要）。"),
        ("房主规则将在开房后即刻生效并锁定（无需重启游戏）。", "Host rules take effect immediately and lock once hosting starts (no restart needed).", "ホスト設定は部屋作成後ただちに反映・ロックされます（再起動不要）。"),
        ("无效增血参数：请输入 0–400 之间的数值", "Invalid scaling parameter: enter a number between 0 and 400.", "無効な増加パラメータです：0〜400 の数値を入力してください。"),
        ("（已锁定）", " (Locked)", "（ロック中）"),
        ("说明：", "Note: ", "説明："),
        ("关闭窗口", "Close", "閉じる"),
        ("关闭", "Off", "オフ"),
        ("开启", "On", "オン"),
        ("关", "Off", "オフ"),
        ("开", "On", "オン"),
        ("不限", "Unlimited", "無制限"),
        ("{0} 次", "{0}x", "{0} 回"),
        ("跟随游戏", "Follow Game", "ゲーム言語に従う"),
        ("简体中文", "Simplified Chinese", "簡体字中国語"),
        ("English", "English", "English"),
        ("日本語", "Japanese", "日本語"),
        ("已保存配置", "Settings saved", "設定を保存しました"),
        ("插件未加载", "Plugin not loaded", "プラグイン未読込"),
        ("快捷键：F3 传送队友 · F8 设置 · F9 诊断 · Ctrl+Alt+F12 紧急回椅", "Hotkeys: F3 Teleport · F8 Settings · F9 Diagnostics · Ctrl+Alt+F12 Emergency Bench", "ショートカット：F3 仲間へ転送 · F8 設定 · F9 診断 · Ctrl+Alt+F12 緊急ベンチ帰還"),
        ("皮肤管理器", "Skin Manager", "スキン管理"),
        ("打开管理", "Open Manager", "開く"),
        ("返回", "Back", "戻る"),
        ("本机皮肤", "Local Skin", "ローカルスキン"),
        ("原版外观", "Default Appearance", "標準の外観"),
        ("显示队友皮肤", "Show Teammate Skins", "仲間のスキンを表示"),
        ("向队友展示我的皮肤", "Show My Skin to Teammates", "仲間に自分のスキンを表示"),
        ("查看队友", "View Teammate", "仲間を選択"),
        ("暂无队友", "No teammates", "仲間がいません"),
        ("本机预览", "Local preview", "ローカルプレビュー"),
        ("已应用", "Applied", "適用済み"),
        ("部分加载 {0} 项", "Partially loaded · {0} unavailable", "一部読み込み済み · {0} 件未適用"),
        ("主题贴图读取失败", "Could not read theme texture", "テーマ画像の読み込みに失敗"),
        ("纹理预算不足，暂用原版", "Texture budget exceeded, using default", "テクスチャ容量不足のため標準表示"),
        ("贴图加载失败，暂用原版", "Texture load failed, using default", "テクスチャ読み込み失敗のため標準表示"),
        ("仅本机可见", "Local only", "自分にのみ表示"),
        ("角色、武器和动作特效可联机显示；HUD、世界和 Boss 主题仅本机生效。", "Characters, weapons and action effects can sync. HUD, world and boss themes are local only.", "キャラクター、武器、動作エフェクトは同期可能。HUD・ワールド・ボスのテーマは本機のみです。"),
        ("我看到的队友 · {0}：{1}", "My view of {0}: {1}", "こちらから見た {0}：{1}"),
        ("队友看到的我 · {0}：{1}", "How {0} sees me: {1}", "{0} から見た自分：{1}"),
        ("未确认", "Unconfirmed", "未確認"),
        ("等待同场确认", "Waiting to meet in the same area", "同じエリアで確認待ち"),
        ("已匹配，等待加载", "Matched, loading", "一致、読み込み中"),
        ("已显示「{0}」", "Showing {0}", "「{0}」を表示中"),
        ("缺少「{0}」· 安装后重新扫描", "Missing {0} · Install and rescan", "「{0}」がありません。導入後に再スキャン"),
        ("版本不一致 · 请核对皮肤包版本", "Version mismatch · Check the skin pack version", "バージョン不一致。スキンパックの版を確認してください"),
        ("缺少对应变体 · 请核对武器和特效", "Missing variant · Check weapons and effects", "該当するバリエーションがありません。武器とエフェクトを確認してください"),
        ("无法确认变体 · 暂用原版", "Variant unknown · Using default appearance", "バリエーションを特定できないため標準の外観を使用中"),
        ("仅确认本体 · 武器和特效使用原版", "Body only · Default weapons and effects", "本体のみ確認済み。武器とエフェクトは標準です"),
        ("仅按名称匹配 · 无法确认版本", "Name match only · Version unconfirmed", "名前のみ一致。バージョンは未確認です"),
        ("已关闭队友皮肤", "Teammate skins disabled", "仲間のスキン表示はオフ"),
        ("部分加载 · 部分动作使用原版", "Partially loaded · Some animations use the default skin", "一部読み込み済み。一部の動作は標準の外観です"),
        ("加载失败 · 请检查皮肤包", "Load failed · Check the skin pack", "読み込み失敗。スキンパックを確認してください"),
        ("加载失败，已恢复上次选择。请检查皮肤包并重新扫描。", "Load failed. Previous selection restored. Check the pack and rescan.", "読み込みに失敗したため前の選択に戻しました。パックを確認して再スキャンしてください。"),
        ("打开皮肤目录", "Open Skin Folder", "スキンフォルダを開く"),
        ("当前：{0} · 已发现 {1} 套皮肤 · 队友皮肤：{2}", "Active: {0} · {1} pack(s) found · Teammate Skins: {2}", "現在：{0} · {1} 個検出 · 仲間スキン：{2}"),
        ("集中管理本机大黄蜂外观与联机队友皮肤显示；支持免解压放入文件夹或 .zip 压缩包，联机按核心指纹自动匹配。", "Manage local Hornet appearance and teammate skin visibility; drop folders or .zip archives directly, matched by fingerprint online.", "本機ホーネットの外観と仲間スキン表示を一括管理します。フォルダや .zip を直接配置でき、マルチでは指紋で自動照合します。"),
        ("当前使用原版大黄蜂外观（已发现 {0} 套皮肤，点击名称可展开直选）", "Using native Hornet appearance ({0} pack(s) found; click name to pick directly)", "標準ホーネットを使用中（{0} 個検出・名前クリックで直接選択）"),
        ("未找到皮肤包。请点击下方「打开皮肤目录」，放入文件夹或 .zip 后点击「重新扫描」。", "No skin packs found. Click Open Skin Folder below, drop folders or .zip archives, then click Rescan.", "スキンパックが見つかりません。下の「スキンフォルダを開く」から配置後、「再スキャン」を押してください。"),
        ("本机装有队友正在用的皮肤包时，才能看到这套皮肤。缺少皮肤包时显示原版。", "Teammate skins are visible when you have the same pack installed locally; missing packs display as default.", "仲間と同じスキンパックを導入している場合に表示されます。未導入の場合は標準の外観になります。"),
        ("默认仅替换角色本体与纹章武器；开启后按需额外替换本机 HUD、贴图与 Boss（不影响队友）。", "Default swaps Hornet & crests only; enable to lazily apply local HUD, Texture2D, and Boss overrides (does not affect teammates).", "既定は本体とクレストのみ置換。有効化すると本機限定で HUD・画像・ボスも遅延適用します（仲間には影響しません）。"),
        ("已打开皮肤目录，放入文件夹或 .zip 后点击「重新扫描」。", "Opened skin folder. Drop folders or .zip archives inside, then click Rescan.", "スキンフォルダを開きました。フォルダや .zip を配置後、「再スキャン」を押してください。"),
        ("无法打开皮肤目录。", "Could not open the skin folder.", "スキンフォルダを開けませんでした。"),
        ("已关闭显示队友皮肤（联机队友均显示原版外观）。", "Teammate skins disabled (all online teammates show default appearance).", "仲間スキン表示がオフです（仲間は全員標準の外観で表示されます）。"),
        ("当前房间暂无其他队友；联机时将按核心指纹自动匹配队友皮肤。", "No other teammates in room yet; teammate skins match automatically by core fingerprint online.", "ルーム内に他の仲間はいません。マルチ中は指紋で自動的にスキンを照合します。"),
        ("当前房间队友皮肤（按核心指纹自动匹配）", "Room Teammate Skins (auto-matched by fingerprint)", "ルーム内の仲間スキン（指紋で自動照合）"),
        ("无法读取皮肤「{0}」，已跳过。", "Could not read skin '{0}'; skipped.", "スキン「{0}」を読み込めないためスキップしました。"),
        ("未找到可切换的皮肤包。", "No switchable skin packs found.", "切り替え可能なスキンパックが見つかりません。"),
        ("已开启显示队友皮肤", "Teammate skins enabled", "仲間スキン表示をオンにしました"),
        ("已关闭显示队友皮肤（队友已恢复原版）", "Teammate skins disabled (teammates restored to default)", "仲間スキン表示をオフにしました（標準外観に復元）"),
        ("已开启向队友展示我的皮肤", "My skin is now shown to teammates", "自分のスキンを仲間に表示します"),
        ("已关闭向队友展示我的皮肤（队友显示原版）", "My skin is hidden from teammates (they see default)", "自分のスキンを仲間から隠します（標準表示）"),
        ("关闭后队友只会看到原版外观，不影响你自己正在穿的皮肤。", "When off, teammates see my default appearance; my own skin is unchanged.", "オフにすると仲間には標準の外観が表示されます。自分のスキンには影響しません。"),
        ("已关闭向队友展示我的皮肤（队友看到原版外观）。", "My skin is hidden from teammates (they see default).", "自分のスキンを仲間から隠しています（仲間には標準表示）。"),
        ("正在加载皮肤：{0}", "Loading skin: {0}", "スキン読込中：{0}"),
        ("已保存的皮肤不可用：{0}", "Saved skin unavailable: {0}", "保存済みスキンが利用不可：{0}"),
        ("重新扫描", "Rescan", "再スキャン"),
        ("已扫描到 {0} 套皮肤", "Discovered {0} skin packs", "{0} 個のスキンパックを検出"),
        ("扫描未完成，请检查皮肤包后重试。", "Scan incomplete. Check the skin pack and try again.", "スキャンが完了しませんでした。スキンパックを確認して再試行してください。"),
        ("正在验证皮肤，请稍候。", "Checking the skin. Please wait.", "スキンを確認中です。しばらくお待ちください。"),
        ("当前皮肤已移除，已恢复原版外观。", "Current skin removed. Default appearance restored.", "現在のスキンが削除されたため、標準の外観に戻しました。"),
        ("无法确认原皮肤，请重新选择。", "Could not identify the previous skin. Please choose again.", "以前のスキンを特定できません。もう一度選択してください。"),
        ("已验证并更新当前皮肤。", "Current skin verified and updated.", "現在のスキンを確認して更新しました。"),
        ("恢复原版", "Reset Default", "標準に戻す"),
        ("已恢复原版大黄蜂外观", "Restored native Hornet appearance", "標準ホーネットに戻しました"),
        ("本机完整主题（HUD / 贴图 / Boss）", "Local Full Theme (HUD / Texture2D / Boss)", "ローカル完全テーマ（HUD/Texture2D/ボス）"),
        ("已开启完整主题模式（仅本机生效）", "Full theme mode enabled (local only)", "完全テーマを有効化（ローカルのみ）"),
        ("已切回角色核心模式", "Switched back to character-core mode", "キャラクター中心モードに戻しました"),
        ("默认目录：{0}", "Default Folder: {0}", "既定フォルダ：{0}"),
        ("正在应用皮肤：{0}", "Applying skin: {0}", "スキンを適用中：{0}"),
        ("已匹配：{0}", "Matched: {0}", "一致：{0}"),
        ("本机未安装「{0}」（显示原版）", "Not installed locally: '{0}' (showing default)", "未導入「{0}」（標準表示）"),
        ("本体", "Body", "本体"),
        ("纹章×{0}", "Crests×{0}", "クレスト×{0}"),
        ("贴图×{0}", "Tex2D×{0}", "Tex2D×{0}"),
        ("世界/Boss×{0}", "World/Boss×{0}", "世界/ボス×{0}"),

        // Settings option names & descriptions
        ("界面语言", "Interface Language", "表示言語"),
        ("选择 SilkConnect 界面与提示语言；默认跟随游戏当前语言。", "Choose language for SilkConnect UI and notices; defaults to game language.", "SilkConnect のUIと通知言語を選択します。既定はゲーム言語に従います。"),
        ("队友状态条（本机）", "Teammate Status Bar (Local)", "仲間ステータス表示（ローカル）"),
        ("在右上角显示队友姓名、延迟和面具状态。仅影响本机，可随时开关。", "Show teammates' names, ping, and masks in the top-right corner. Local only.", "右上に仲間の名前・遅延・仮面数を表示します。ローカル専用で随時切替可能。"),
        ("队友透明度（本机）", "Teammate Opacity (Local)", "仲間の透明度（ローカル）"),
        ("调整本机看到的队友身体、刀光、丝技能与道具特效透明度；名字保持清晰可读，立即生效。", "Adjust local opacity of teammate bodies, slashes, silk skills, and tool effects; usernames stay crisp. Applies immediately.", "仲間の本体・斬撃・シルクスキル・道具エフェクトの透明度を調整します。名前は鮮明なまま即時反映。"),
        ("关闭（不透明）", "Off (100%)", "オフ（不透明）"),
        ("完全透明", "Hidden (0%)", "完全透明（0%）"),
        ("{0}% 不透明", "{0}% Opacity", "{0}% 不透明"),
        ("75% 不透明", "75% Opacity", "75% 不透明"),
        ("50% 不透明", "50% Opacity", "50% 不透明"),
        ("25% 不透明", "25% Opacity", "25% 不透明"),
        ("队友道具轻量特效（本机）", "Lightweight Teammate Tool Effects (Local)", "仲間の道具軽量エフェクト（ローカル）"),
        ("同步显示队友使用红道具的精简无伤害特效（防卡顿池化），透明度自动跟随队友透明度设置。", "Show simplified, non-damaging pooled visual cues for teammates' red tools; opacity follows Teammate Opacity.", "仲間が使う赤道具の軽量・無害エフェクトを同期表示します。透明度は仲間の透明度設定に連動。"),
        ("屏外队友方位（本机）", "Off-Screen Teammate Arrows (Local)", "画面外の味方方向（ローカル）"),
        ("当同场景队友离开当前视野时，在屏幕边缘显示方向箭头、名字与距离。", "Show edge arrows, names, and distance for same-room teammates outside the camera.", "同じ部屋の味方が画面外にいるとき、画面端に矢印・名前・距離を表示します。"),
        ("在左下角精简显示不在同一场景的队友所在区域与房间名，开图或暂停时自动隐藏。", "Show a compact bottom-left list of teammates in other scenes; auto-hides on map or pause.", "別シーンにいる仲間のエリアと部屋名を左下に表示。マップ・一時停止時は自動非表示。"),
        ("聊天历史与 Tab 补全（本机）", "Chat History & Tab Completion (Local)", "チャット履歴と Tab 補完（ローカル）"),
        ("聊天框支持 ↑/↓ 浏览历史消息、输入 / 显示命令提示，按 Tab 补全命令和队友名。", "Use Up/Down for chat history, inline / command previews, and Tab completion for commands and player names.", "チャット欄で ↑/↓ 履歴、/ コマンド候補表示、Tab でのコマンド・仲間名補完を有効にします。"),
        ("允许紧急回椅快捷键（本机）", "Enable Emergency Bench Hotkey (Local)", "緊急ベンチ帰還ショートカット（ローカル）"),
        ("允许随时按 Ctrl+Alt+F12 断开联机、解除卡死并安全返回长椅保存（不扣念珠）。", "Allow Ctrl+Alt+F12 at any time to disconnect, clear softlocks, and return safely to a bench and save without losing rosaries.", "いつでも Ctrl+Alt+F12 で切断し、操作不能を解除して安全にベンチへ帰還・保存します（ロザリー消費なし）。"),
        ("放弃救援快捷键（本机）", "Abandon Rescue Key (Local)", "救助放棄キー（ローカル）"),
        ("倒地等待救援时按下以放弃并返回个人复活点，或退出死亡观战。", "Press while downed to abandon rescue and return to your respawn point, or exit death spectating.", "ダウン中に押すと救助を諦めて復活地点へ戻り、死亡観戦も終了します。"),
        ("Boss 与敌人索敌模式（房主）", "Boss & Enemy Targeting (Host)", "ボス・敵のターゲット方式（ホスト）"),
        ("默认开启「灵活」：Boss 与普通敌人会在同场存活队友间灵活选靶，支持近身快速转火、受击拉仇恨与多玩家警戒感知（攻击连招中途不乱换人）；可切回「原版」。", "Default Flexible: Bosses and ordinary enemies dynamically target living same-scene teammates with fast close-range snaps, hit-aggro pull, and multi-player alert perception (preserving mid-attack commitment). Can switch to Vanilla.", "既定「柔軟」：同シーンの生存仲間から動的に対象を選択し、近距離即切替・被弾ヘイト・複数人警戒感知に対応（攻撃コンボ中は維持）。「バニラ」へ切替可能。"),
        ("灵活", "Flexible", "柔軟"),
        ("原版", "Vanilla", "バニラ"),
        ("Boss 动态血量（房主）", "Dynamic Boss HP (Host)", "ボスの動的体力（ホスト）"),
        ("默认关闭。按同场活跃人数增加 Boss 等效血量，不影响普通敌人。", "Off by default. Scale boss HP with active players in the same scene without changing ordinary enemies.", "既定はオフ。同じシーンの参加人数に応じてボスの実質体力のみを増やします。"),
        ("Boss 血量加成（%）", "Boss HP Bonus (%)", "ボスの体力増加率（%）"),
        ("输入 0–400，默认 60。设为 60 时，双人 Boss 血量为 160%，三人为 196%，最高 10 倍。", "Enter 0–400 (default 60). At 60, boss HP is 160% for two players and 196% for three. Cap: 10x.", "0～400（既定60）。60の場合、ボスの体力は2人で160%、3人で196%、上限は10倍です。"),
        ("普通敌人动态血量（房主）", "Dynamic Enemy HP (Host)", "通常敵の動的体力（ホスト）"),
        ("默认关闭。按同场活跃人数增加普通敌人等效血量，不影响 Boss。", "Off by default. Scale ordinary enemy HP with active players in the same scene without changing bosses.", "既定はオフ。同じシーンの参加人数に応じて通常敵の実質体力のみを増やします。"),
        ("普通敌人血量加成（%）", "Ordinary Enemy HP Bonus (%)", "通常敵の体力増加率（%）"),
        ("输入 0–400，默认 60。设为 20 时，双人普通敌人血量为 120%，三人为 124%，最高 10 倍。", "Enter 0–400 (default 60). At 20, ordinary enemy HP is 120% for two players and 124% for three. Cap: 10x.", "0～400（既定60）。20の場合、通常敵の体力は2人で120%、3人で124%、上限は10倍です。"),
        ("Boss 伤害占比榜（房主）", "Boss Damage Ranking (Host)", "ボスダメージ割合表（ホスト）"),
        ("统计并显示 Boss 与多波遭遇战的队伍伤害占比（按 F1 本机显隐）。修改后需重启游戏重新开房。", "Track and display Boss/encounter damage share (toggle with F1). Requires restart before hosting.", "ボス・連戦のダメージ割合を表示します（F1で表示切替）。変更後は再起動してホスト開始が必要。"),
        ("统计并显示 Boss 与多波遭遇战的队伍伤害占比（按 F1 本机显隐）。房主开房前设置，开房后本局即刻生效并锁定。", "Track and display Boss/encounter damage share (toggle with F1). Host configures before hosting; takes effect immediately and locks once hosting starts.", "ボス・連戦のダメージ割合を表示します（F1で表示切替）。ホストが部屋作成前に設定し、開始後ただちに反映・ロックされます。"),
        ("Boss 与连战击败进度同步（房主）", "Boss & Arena Defeat Sync (Host)", "ボス・連戦撃破状態の同期（ホスト）"),
        ("默认开启。同步队伍已击败的 Boss 与连战状态给未击败的队友（自动避开记忆之心、结局与高危剧情战），防止老玩家看不见 Boss 而新人被独自拉进战斗；房主开房前可关闭，开房后本局锁定。", "On by default. Syncs defeated Boss and multi-wave arena states to teammates who have not cleared them (skipping memory hearts, endings, and high-risk story sequences) so newcomers are not pulled into solo fights invisible to veterans. Host configures before hosting; locks once started.", "既定オン。仲間が撃破済みのボスや連戦の状態を未撃破のプレイヤーへ同期します（記憶の心臓・エンディング・高リスクイベント戦は除外）。熟練者に見えないボス戦へ新規が巻き込まれるのを防ぎます。部屋作成前に設定し、開始後はロックされます。"),

        // HC-style Silksong LAN Multiplayer menu
        ("局域网联机", "LAN Multiplayer", "LANマルチプレイ"),
        ("支持局域网、直连及内网穿透", "Supports LAN, Direct IP, and port-forwarding / FRP", "LAN・直接IP接続・ポート開放/FRPに対応"),
        ("玩家名", "Username", "プレイヤー名"),
        ("服务器地址", "Server Address", "サーバーアドレス"),
        ("端口", "Port", "ポート"),
        ("加入游戏", "Join Game", "ゲームに参加"),
        ("主持游戏", "Host Game", "ホストを開始"),
        ("正在连接…", "Connecting...", "接続中…"),
        ("已连接", "Connected", "接続済み"),
        ("模组配置", "Mod Config", "Mod設定"),
        ("显示", "Show", "表示"),
        ("隐藏", "Hide", "隠す"),
        ("输入玩家名", "Enter username", "プレイヤー名を入力"),
        ("例如 127.0.0.1", "e.g. 127.0.0.1", "例：127.0.0.1"),
        ("房主选档前将自动展示一次模组配置，确认后即刻进服。", "Mod Config opens once before host save loading; confirm to enter immediately.", "ホストのセーブ選択時に一度Mod設定が表示されます。確認後すぐに開始します。"),
        ("SSMP 联机组件尚未就绪", "SSMP multiplayer subsystem is not ready yet", "SSMP マルチプレイ機能の準備が完了していません"),
        ("连接失败：{0}", "Failed to connect: {0}", "接続失敗：{0}"),
        ("开房失败：{0}", "Failed to host: {0}", "ホスト開始失敗：{0}"),
        ("请输入 1–20 位玩家名", "Please enter a username (1–20 characters)", "1〜20文字のプレイヤー名を入力してください"),
        ("请输入服务器地址", "Please enter a server address", "サーバーアドレスを入力してください"),
        ("服务器地址不能包含空格或控制字符", "Server address cannot contain spaces or control characters", "サーバーアドレスに空白や制御文字は使用できません"),
        ("请输入 1–65535 之间的端口", "Please enter a port between 1 and 65535", "1〜65535 のポート番号を入力してください"),
        ("双方模组不兼容", "Incompatible mods/addons", "双方のMod構成が非互換です"),
        ("连接超时", "Connection timed out", "接続がタイムアウトしました"),
        ("网络错误", "Network error", "ネットワークエラー"),
        ("未知原因", "Unknown reason", "不明なエラー"),
        ("丝茧救援（房主）", "Silk Cocoon Rescue (Host)", "シルク繭救助（ホスト）"),
        ("联机致死时原地化为可被队友针击救起的丝茧；钢魂存档沿用原生死亡。", "Turn lethal multiplayer deaths into a silk cocoon teammates can strike to revive; Steel Soul keeps native death.", "マルチプレイの致死ダメージ時に味方の針撃で救助できるシルク繭になります（スティールソウルは原生死亡）。"),
        ("每人救援次数上限（房主）", "Rescues Per Bench Limit (Host)", "ベンチごとの救助上限（ホスト）"),
        ("每位玩家坐长椅前可被救起的次数上限（默认不限）；设为有限次数时自动默认开启「救援耗尽后死亡观战」（仍可手动关闭）。", "Max rescues per player before resting at a bench (default Unlimited). Setting a finite limit auto-enables Death Spectate by default (can still be toggled off).", "ベンチで休むまでに救助できる上限回数（既定は無制限）。有限回数に設定すると「回数切れ後の死亡観戦」が既定でオンになります（手動オフ可）。"),
        ("Boss 击败后自动救起（房主）", "Revive On Boss Victory (Host)", "ボス撃破時の自動蘇生（ホスト）"),
        ("Boss 触发死亡事件或战局胜利后，在存活队友身旁以 1 格血免费救起本场成茧与观战队友，并保护剧情过场流程。", "When a Boss dies or a Boss encounter is won, revive cocooned and spectating teammates beside a living teammate at 1 mask without interrupting story cutscenes.", "ボス死亡イベントまたは勝利時、繭・観戦中の仲間を生存仲間の傍で体力1・回数消費なしで蘇生し、イベント演出も保護します。"),
        ("救援耗尽后死亡观战（房主）", "Death Spectate After Exhaustion (Host)", "回数切れ後の死亡観戦（ホスト）"),
        ("Boss 战或跑图同房有存活队友时，救援次数耗尽或放弃后进入观战；次数耗尽观战中队友坐长椅可直接原地复活，随时可按 F6 或输入 /unwatch 返回。", "Enter spectating after rescue exhaustion or abandoning when a living teammate is in the same room (Boss or exploration). Teammate bench rest revives exhaustion spectators in place; exit anytime via F6 or /unwatch.", "ボス戦や探索中に同室の生存仲間がいる場合、救助回数切れ・放棄で観戦へ移行。回数切れ観戦中は仲間のベンチ休憩でその場蘇生でき、F6 や /unwatch でいつでも離脱可能。"),
        ("入场 1.5 秒免伤（房主）", "1.5s Entry Protection (Host)", "入場 1.5 秒無敵（ホスト）"),
        ("默认关闭。开启后，从场景激活开始最多免疫 1.5 秒敌人伤害。", "Off by default. When enabled, blocks enemy damage for up to 1.5 seconds after the scene activates.", "初期設定ではオフです。有効にすると、シーンが有効になってから最大 1.5 秒間、敵からのダメージを受けません。"),

        // Locator tags & labels
        (" [倒地]", " [Down]", " [ダウン]"),
        (" [观战]", " [Spectating]", " [観戦中]"),
        (" [回椅中]", " [Returning]", " [帰還中]"),
        (" [离线]", " [Offline]", " [オフライン]"),
        ("定位更新中", "Updating location", "位置更新中"),

        // Diagnostics panel & commands
        ("SilkConnect 诊断（只读；F9 开关）", "SilkConnect Diagnostics (Read-Only; F9 Toggle)", "SilkConnect 診断（読み取り専用・F9 切替）"),
        ("场景：{0} / GM：{1} / 入口：{2}", "Scene: {0} / GM: {1} / Gate: {2}", "シーン：{0} / GM：{1} / 入口：{2}"),
        ("状态：{0} · 档位：{1} · 转场：{2} · 入场完成：{3}", "State: {0} · Slot: {1} · Transition: {2} · Entered: {3}", "状態：{0} · スロット：{1} · 遷移中：{2} · 入場完了：{3}"),
        ("角色：就位={0} 可输入={1} 控制锁={2} 受击盒禁用={3} 刚体={4}", "Hero: InPos={0} CanInput={1} ControlLock={2} BoxInactive={3} Body={4}", "操作：配置={0} 入力可={1} 制御ロック={2} 当たり無効={3} 物理={4}"),
        ("联机：已连={0} · 队友={1} · 延迟={2} · 语言={3}", "Room: Connected={0} · Peers={1} · RTT={2} · Lang={3}", "通信：接続={0} · 仲間={1} · RTT={2} · 言語={3}"),
        ("救援：启用={0} 倒地={1} 观战={2} 返回={3} 重置={4} 轮次={5}", "Rescue: On={0} Down={1} Spectate={2} Return={3} Reset={4} Round={5}", "救助：有効={0} ダウン={1} 観戦={2} 帰還={3} リセット={4} ラウンド={5}"),
        ("复活点：{0} / {1} (type={2}) · 临时={3}", "Respawn: {0} / {1} (type={2}) · Temp={3}", "復活地点：{0} / {1} (type={2}) · 一時={3}"),
        ("定位：屏外箭头={0}", "Locator: Offscreen={0}", "位置表示：画面外矢印={0}"),
        ("风险：未发现临时锁异常", "Risks: No transient lock anomaly detected", "リスク：一時的なロック異常なし"),
        ("风险：{0}", "Risks: {0}", "リスク：{0}"),
        ("事件记录（最近 {0}/{1}）", "Recent Events ({0}/{1})", "イベント履歴（直近 {0}/{1}）"),
        ("导出诊断", "Export Report", "診断を書き出す"),
        ("准备恢复临时状态", "Arm Transient Recovery", "一時状態の回復を準備"),
        ("确认恢复（不改存档）", "Confirm Recovery (Safe)", "回復を実行（セーブ不変）"),
        ("准备紧急回椅", "Arm Emergency Bench", "緊急ベンチ帰還を準備"),
        ("确认断开并回椅保存", "Confirm Disconnect & Bench", "切断してベンチ帰還・保存"),
        ("最近导出：{0}", "Last export: {0}", "直近の書き出し：{0}"),

        // Chat command feedback & emergency recovery notices
        ("SilkConnect：诊断导出失败，请查看日志", "SilkConnect: Diagnostic export failed; see BepInEx log.", "SilkConnect：診断の書き出しに失敗しました。ログを確認してください。"),
        ("SilkConnect：诊断已导出到 {0}", "SilkConnect: Diagnostics exported to {0}", "SilkConnect：診断を {0} に書き出しました"),
        ("SilkConnect：恢复临时状态请使用 /scdebug recover confirm（不会修改存档进度）", "SilkConnect: Run /scdebug recover confirm to release transient locks (does not modify save progress).", "SilkConnect：一時状態の回復は /scdebug recover confirm を実行してください（セーブ進行は変更しません）。"),
        ("SilkConnect：已执行受控临时状态恢复；若仍卡住请按 F9 导出诊断或按 Ctrl+Alt+F12 紧急回椅", "SilkConnect: Transient state recovery completed; if still stuck, export via F9 or press Ctrl+Alt+F12.", "SilkConnect：一時状態の回復を実行しました。改善しない場合は F9 で診断出力か Ctrl+Alt+F12 を使用してください。"),
        ("SilkConnect：当前正在场景切换中，跳过临时恢复；如需强制脱离请按 Ctrl+Alt+F12", "SilkConnect: Scene transition in progress; skipped transient recovery. Press Ctrl+Alt+F12 for emergency recovery.", "SilkConnect：シーン遷移中のため一時回復をスキップしました。強制脱出には Ctrl+Alt+F12 を使用してください。"),
        ("用法：/scdebug [show|export|recover confirm]", "Usage: /scdebug [show|export|recover confirm]", "使い方：/scdebug [show|export|recover confirm]"),
        ("用法：/scsettings [show|lang auto|lang zh|lang en|lang ja]", "Usage: /scsettings [show|lang auto|lang zh|lang en|lang ja]", "使い方：/scsettings [show|lang auto|lang zh|lang en|lang ja]"),
        ("SilkConnect：语言已切换为 {0}", "SilkConnect: Language switched to {0}", "SilkConnect：言語を {0} に切り替えました"),
        ("紧急脱离：正在断开联机并返回安全长椅（{0}）…", "Emergency escape: disconnecting and returning to safe bench ({0})...", "緊急脱出：切断して安全なベンチ（{0}）へ戻っています…"),
        ("紧急回椅未完成；可按 F9 导出诊断后重试", "Emergency bench recovery did not finish; press F9 to export diagnostics and retry.", "緊急ベンチ帰還が完了しませんでした。F9 で診断を出力して再試行してください。"),
        ("已回到安全长椅（{0}）并保存；可重新联机", "Returned to safe bench ({0}) and saved; ready to reconnect.", "安全なベンチ（{0}）へ戻り保存しました。再接続できます。"),
        ("已回到安全长椅（{0}）；保存尚未确认，请正常退出保存", "Returned to safe bench ({0}); save unconfirmed, please quit normally to save.", "安全なベンチ（{0}）へ戻りましたが保存未確認です。通常終了して保存してください。"),
        ("紧急回椅已禁用；可在 F8 设置中开启", "Emergency bench hotkey is disabled; enable it in F8 settings.", "緊急ベンチ帰還は無効です。F8 の設定で有効にできます。"),

        // Voluntary Spectating (/watch & /unwatch)
        ("用法：/watch <玩家名>；名字含空格时加引号", "Usage: /watch <player>; quote names containing spaces.", "使い方：/watch <プレイヤー名>（空白を含む場合は引用符で囲んでください）"),
        ("未连接到联机房间，无法使用观战", "Not connected to a multiplayer room; cannot spectate.", "マルチプレイルームに接続していないため観戦できません。"),
        ("当前处于倒地救援或重置流程中，无法进入观战", "Cannot start spectating while downed, reviving, or resetting.", "ダウン・救助・リセット中のため観戦を開始できません。"),
        ("当前正在执行紧急回椅恢复，无法进入观战", "Cannot start spectating during emergency bench recovery.", "緊急ベンチ帰還の実行中は観戦を開始できません。"),
        ("正在切换观战场景，请稍候…", "Switching spectate scene, please wait...", "観戦シーンへ移動中です。しばらくお待ちください…"),
        ("正在返回最后重生点，请稍候…", "Returning to your last respawn point, please wait...", "最後の復活地点へ戻っています。しばらくお待ちください…"),
        ("目标队友 {0} 正在观战中，无法作为观战目标", "Teammate {0} is currently spectating and cannot be watched.", "仲間 {0} は観戦中のため観戦対象にできません。"),
        ("当前已在观战 {0}", "Already spectating {0}.", "すでに {0} を観戦中です。"),
        ("当前未在观战中", "You are not currently spectating.", "現在は観戦していません。"),
        ("当前状态无法进入观战", "Cannot start spectating in your current state.", "現在の状態では観戦を開始できません。"),
        ("不能观战自己", "You cannot spectate yourself.", "自分自身を観戦することはできません。"),
        ("房间里没有其他在线队友", "There are no other online teammates in the room.", "ルーム内に他のオンライン仲間がいません。"),
        ("存在同名队友：{0}", "Multiple teammates share the name: {0}", "同名の仲間が複数います：{0}"),
        ("匹配到多位队友：{0}", "Multiple teammates matched: {0}", "複数の仲間が一致しました：{0}"),
        ("找不到在线队友：{0}", "No online teammate found matching: {0}", "オンラインの仲間が見つかりません：{0}"),
        ("无法获取队友 {0} 所在场景，请稍后重试", "Could not determine {0}'s current scene; please try again.", "{0} の現在シーンを取得できませんでした。もう一度お試しください。"),
        ("获取队友 {0} 所在场景超时，请重试", "Timed out looking up {0}'s scene; please try again.", "{0} のシーン取得がタイムアウトしました。もう一度お試しください。"),
        ("无法载入目标所在场景 {0}", "Cannot load target scene: {0}", "対象のシーン {0} を読み込めません。"),
        ("正在前往 {0} 所在场景（{1}）进入观战…", "Moving to {0}'s scene ({1}) to spectate...", "{0} のいるシーン（{1}）へ移動して観戦を開始します…"),
        ("已进入观战：{0}（输入 /unwatch 退出并返回最后重生点）", "Now spectating {0} (type /unwatch to exit and return to your last respawn point).", "{0} の観戦を開始しました（/unwatch で終了して最後の復活地点へ戻ります）。"),
        ("已切换观战目标：{0}（输入 /unwatch 退出并返回最后重生点）", "Switched spectate target to {0} (type /unwatch to exit and return to your last respawn point).", "観戦対象を {0} に切り替えました（/unwatch で終了して最後の復活地点へ戻ります）。"),
        ("跨场景观战载入失败，正在返回最后重生点…", "Failed to load spectate scene; returning to your last respawn point...", "観戦シーンの読み込みに失敗しました。最後の復活地点へ戻ります…"),
        ("跨场景观战载入超时，正在返回最后重生点…", "Timed out loading spectate scene; returning to your last respawn point...", "観戦シーンの読み込みがタイムアウトしました。最後の復活地点へ戻ります…"),
        ("正在退出观战，返回最后重生点（{0}）…", "Exiting spectate and returning to your last respawn point ({0})...", "観戦を終了し、最後の復活地点（{0}）へ戻っています…"),
        ("已退出观战，回到最后重生点（{0}）", "Exited spectate and returned to your last respawn point ({0}).", "観戦を終了し、最後の復活地点（{0}）へ戻りました。"),
        ("观战目标 {0} 已离开房间，正在返回最后重生点…", "Spectate target {0} left the room; returning to your last respawn point...", "観戦対象の {0} が退出したため、最後の復活地点へ戻ります…"),
        ("观战目标 {0} 已进入观战状态，正在返回最后重生点…", "Spectate target {0} started spectating; returning to your last respawn point...", "観戦対象の {0} が観戦を開始したため、最後の復活地点へ戻ります…"),
        ("正在前往观战目标：{0}…", "Traveling to spectate target: {0}...", "観戦対象へ移動中：{0}…"),
        ("输入 /unwatch 可取消并返回最后重生点", "Type /unwatch to cancel and return to your last respawn point", "/unwatch でキャンセルして最後の復活地点へ戻る"),
        ("正在退出观战，返回最后重生点…", "Exiting spectate, returning to your last respawn point...", "観戦を終了し、最後の復活地点へ戻っています…"),
        ("正在观战：{0} [倒地]", "Spectating: {0} [Down]", "観戦中：{0} [ダウン]"),
        ("正在观战：{0}", "Spectating: {0}", "観戦中：{0}"),
        ("输入 /unwatch 退出并返回最后重生点 · /watch <玩家名> 切换目标", "Type /unwatch to return to your last respawn point · /watch <player> to switch", "/unwatch で最後の復活地点へ戻る · /watch <名前> で対象切替"),

        // Cocoon / Rescue / Death-Spectate native key & event prompts
        ("按", "Press", "押す"),
        ("长按", "Hold", "長押し"),
        ("放弃", "Abandon", "諦める"),
        ("转入观战", "Spectate", "観戦する"),
        ("返回复活点", "Respawn", "復活地点へ"),
        ("切换队友", "Switch Teammate", "仲間を切替"),
        ("取消", "Cancel", "キャンセル"),
        ("退出观战", "Exit Spectate", "観戦終了"),
        ("等待救援", "Awaiting Rescue", "救助を待機中"),
        ("等待救援（{0}/{1}）", "Awaiting Rescue ({0}/{1})", "救助を待機中（{0}/{1}）"),
        ("观战：{0} · 队友坐椅可复活", "Watching {0} · Bench rest revives", "観戦：{0} · 仲間のベンチ休息で復活"),
        ("救援已耗尽 · 队友坐椅可复活", "Rescues exhausted · Bench rest revives", "救助回数終了 · 仲間のベンチ休息で復活"),
        ("正在观战", "Spectating", "観戦中"),
        ("已选观战队友：{0}", "Now watching: {0}", "観戦対象：{0}"),
        ("全队倒下，正在返回各自复活点重新开始…", "All teammates fell; returning to respawn points...", "全員ダウンしました。それぞれの復活地点へ戻ります…"),
        ("全队加载完成，重新出发", "Party ready — back in action", "全員の準備が完了しました。再出発します"),
        ("当前无法放弃或观战：没有可用队友／复活点，或团灭重置已开始", "Cannot abandon or spectate right now: no available teammate/respawn or reset already started.", "現在は放棄・観戦できません（対象不在またはリセット開始済み）"),
        ("地形已无法承载复活，正在返回自己的复活点…", "Unsafe terrain for revival; returning to your respawn point...", "復活できない地形のため、自分の復活地点へ戻ります…"),
        ("Boss 房内无人能继续战斗，本场失败，返回自己的复活点…", "No fighters left in the Boss arena; returning to your respawn point...", "ボスエリアに戦闘可能な仲間がいません。復活地点へ戻ります…"),
        ("本场已结束，已回到自己的复活点", "Encounter finished; returned to your respawn point.", "戦闘が終了し、自分の復活地点へ戻りました。"),
        ("已回到自己的复活点，队友继续当前战斗", "Returned to your respawn point while teammates continue.", "自分の復活地点へ戻りました（仲間は戦闘続行中）。"),
        ("正在按原版死亡规则返回自己的复活点…", "Returning to your respawn point via native death flow...", "通常の死亡ルールで復活地点へ戻っています…"),
        ("正在放弃救援；无同场队友时返回自己的复活点…", "Abandoning rescue; returning to bench if no same-room teammate is alive...", "救助を放棄しています（同じ部屋に生存仲間がいない場合は帰還）…"),
        ("正在退出死亡观战，返回自己的复活点…", "Exiting death spectate and returning to your respawn point...", "死亡観戦を終了し、自分の復活地点へ戻っています…"),
        ("当前位置无法安全救援，正在按原版死亡规则返回…", "Cannot place rescue cocoon safely here; returning to your respawn point...", "ここでは安全に救助繭を設置できないため復活地点へ戻ります…"),
        ("个人死亡上下文不匹配，已断开联机并保留本机死亡流程", "Personal death context mismatch; disconnected to preserve local death flow.", "死亡コンテキスト不一致のため切断し、ローカルの死亡処理を継続します。"),
        ("队友坐下了长椅，你已原地复活", "A teammate rested at a bench — you revived in place.", "仲間がベンチで休息し、その場で復活しました。"),
        ("队友 {0} 坐下了长椅，你已原地复活", "{0} rested at a bench — you revived in place.", "{0} がベンチで休息し、その場で復活しました。"),

        // Teammate Teleport (/tp & F3 random-sequence hotkey)
        ("用法：/tp <队友名>；名字含空格时加引号", "Usage: /tp <teammate>; quote names containing spaces.", "使い方：/tp <仲間名>（空白を含む場合は引用符で囲んでください）"),
        ("请先加入房间并进入游戏存档", "Please join a room and load into a save first.", "先にルームへ参加してセーブデータに入ってください。"),
        ("上一次传送仍在进行", "A teleport is already in progress.", "前の転送がまだ進行中です。"),
        ("没有可传送的在线队友", "No online teammates are currently available to teleport to.", "現在転送できるオンラインの仲間がいません。"),
        ("目标队友已不在房间", "Target teammate is no longer in the room.", "対象の仲間はルームにいません。"),
        ("目标队友正在转场或暂未就位", "Target teammate is transitioning or not ready yet.", "対象の仲間はシーン遷移中または準備中です。"),
        ("当前状态无法传送", "Cannot teleport in your current state.", "現在の状態では転送できません。"),
        ("不能传送到自己", "You cannot teleport to yourself.", "自分自身には転送できません。"),
        ("目标所在场景不可传送", "Target's current scene cannot be teleported to.", "対象の現在シーンへは転送できません。"),
        ("当前无法传送", "Cannot teleport right now.", "現在は転送できません。"),
        ("队友位置暂不可用", "Teammate's position is not available yet.", "仲間の位置がまだ利用できません。"),
        ("当前状态无法传送，请在恢复操作后重试", "Cannot teleport right now; retry after regaining control.", "現在の状態では転送できません。操作可能になってから再試行してください。"),
        ("跨场传送失败，请稍后重试", "Cross-scene teleport failed; please try again.", "シーン間転送に失敗しました。少し待ってから再試行してください。"),
        ("传送请求超时，请重试", "Teleport request timed out; please try again.", "転送リクエストがタイムアウトしました。再試行してください。"),
        ("目标场景未准备好，传送落地超时", "Destination scene was not ready; teleport landing timed out.", "移動先シーンの準備が間に合わず、転送がタイムアウトしました。"),
        ("已移动到队友附近，角色控制仍被锁定", "Moved near teammate, but character control is still locked.", "仲間の近くへ移動しましたが、操作ロックが残っています。"),
        ("正在传送到 {0}…", "Teleporting to {0}...", "{0} へ転送中…"),
        ("正在按随机顺序传送到 {0}…", "Teleporting to {0} (random order)...", "ランダム順で {0} へ転送中…"),
        ("已传送到 {0} 附近", "Teleported near {0}.", "{0} の近くへ転送しました。"),

        // Author GitHub footer link & native menu helper lines
        ("访问主页 ↗", "Visit Profile ↗", "ページを開く ↗"),
        ("点击使用默认浏览器打开作者 GitHub 主页：{0}", "Click to open the author's GitHub profile in your default browser: {0}", "クリックで既定のブラウザから作者の GitHub ページを開きます：{0}"),
        ("已在浏览器打开 {0}", "Opened {0} in your browser.", "ブラウザで {0} を開きました。"),
        ("已发现 {0} 套皮肤 · 左右键或点击可切换", "{0} skin pack(s) discovered · Use Left/Right or click to switch", "{0} 個のスキンパックを検出 · 左右キーまたはクリックで切替"),
        ("缺少「{0}」", "Missing \"{0}\"", "「{0}」未導入"),
        ("返回存档选择界面，暂不开房。", "Return to save selection without starting the host.", "ホストを開始せずセーブ選択画面へ戻ります。")
    };

    private static readonly Dictionary<string, Entry> Entries = BuildCatalog();
    private static readonly Entry[] Patterns = Entries.Values
        .Where(e => e.Pattern != null)
        .OrderByDescending(e => Regex.Replace(e.Source, @"\{\d+\}", "").Length)
        .ToArray();

    public static string NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return "EN";
        string code = language.Trim().Replace('_', '-').ToUpperInvariant();
        if (code == "ZH" || code.StartsWith("ZH-", StringComparison.Ordinal)) return "ZH";
        if (code == "JA" || code.StartsWith("JA-", StringComparison.Ordinal)) return "JA";
        return "EN";
    }

    public static string ResolveLanguage(LanguagePreference preference, string? gameLanguage) =>
        preference switch
        {
            LanguagePreference.Zh => "ZH",
            LanguagePreference.En => "EN",
            LanguagePreference.Ja => "JA",
            _ => NormalizeLanguage(gameLanguage)
        };

    public static bool TryParsePreference(string? raw, out LanguagePreference preference)
    {
        preference = LanguagePreference.Auto;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        switch (raw.Trim().ToLowerInvariant())
        {
            case "auto":
            case "game":
            case "default":
                preference = LanguagePreference.Auto;
                return true;
            case "zh":
            case "zh-cn":
            case "zh_cn":
            case "cn":
                preference = LanguagePreference.Zh;
                return true;
            case "en":
            case "en-us":
            case "en_us":
                preference = LanguagePreference.En;
                return true;
            case "ja":
            case "ja-jp":
            case "ja_jp":
            case "jp":
                preference = LanguagePreference.Ja;
                return true;
            default:
                return false;
        }
    }

    public static string Get(string source, string language)
    {
        if (string.IsNullOrEmpty(source)) return source;
        string normalized = NormalizeLanguage(language);
        if (normalized == "ZH") return source;
        if (Entries.TryGetValue(source, out var entry)) return entry.Value(normalized);
        foreach (var template in Patterns)
        {
            var match = template.Pattern!.Match(source);
            if (!match.Success) continue;
            var args = new object[match.Groups.Count - 1];
            for (int i = 0; i < args.Length; i++) args[i] = match.Groups[i + 1].Value;
            // Captures remain opaque: never translate player names, paths, scenes, or error codes.
            return string.Format(CultureInfo.InvariantCulture, template.Value(normalized), args);
        }
        if (source.IndexOf('\n') >= 0)
            return string.Join("\n", source.Split('\n').Select(line => Get(line, normalized)));
        return source;
    }

    public static string Format(string template, string language, params object[] args)
    {
        string localized = Get(template, language);
        return args.Length == 0
            ? localized
            : string.Format(CultureInfo.InvariantCulture, localized, args);
    }

    public static IEnumerable<string> Sources => Entries.Keys;
    public static int EntryCount => Entries.Count;

    private static Dictionary<string, Entry> BuildCatalog()
    {
        var result = new Dictionary<string, Entry>(StringComparer.Ordinal);
        foreach (var (zh, en, ja) in RawCatalog)
        {
            if (string.IsNullOrEmpty(zh) || string.IsNullOrEmpty(en) || string.IsNullOrEmpty(ja))
                throw new InvalidOperationException("Incomplete localization entry.");
            if (result.ContainsKey(zh))
                throw new InvalidOperationException("Duplicate localization entry: " + zh);

            Regex? pattern = null;
            var tokens = Regex.Matches(zh, @"\{(\d+)\}");
            if (tokens.Count > 0)
            {
                int position = 0;
                string regex = "\\A";
                for (int i = 0; i < tokens.Count; i++)
                {
                    if (tokens[i].Groups[1].Value != i.ToString(CultureInfo.InvariantCulture))
                        throw new InvalidOperationException("Unordered placeholders in localization entry: " + zh);
                    regex += Regex.Escape(zh.Substring(position, tokens[i].Index - position)) + "(.*?)";
                    position = tokens[i].Index + tokens[i].Length;
                }
                regex += Regex.Escape(zh.Substring(position)) + "\\z";
                pattern = new Regex(regex, RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

                var expectedTokens = tokens.Cast<Match>().Select(m => m.Groups[1].Value).OrderBy(v => v, StringComparer.Ordinal).ToArray();
                foreach (var candidate in new[] { en, ja })
                {
                    var actualTokens = Regex.Matches(candidate, @"\{(\d+)\}").Cast<Match>()
                        .Select(m => m.Groups[1].Value).OrderBy(v => v, StringComparer.Ordinal).ToArray();
                    if (!actualTokens.SequenceEqual(expectedTokens))
                        throw new InvalidOperationException("Mismatched placeholders in localization entry: " + zh);
                    _ = string.Format(CultureInfo.InvariantCulture, candidate,
                        Enumerable.Repeat<object>("test", tokens.Count).ToArray());
                }
            }

            result.Add(zh, new Entry(zh, en, ja, pattern));
        }
        return result;
    }
}

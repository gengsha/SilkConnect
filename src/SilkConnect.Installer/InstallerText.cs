// Provenance: Adapted from HollowConnect v0.3.3 (HollowConnect.Installer, GPL-3.0-only)
// for SilkConnect (Hollow Knight: Silksong).
using System;
using System.Collections.Generic;
using System.Globalization;

namespace SilkConnect.Installer;

internal static class InstallerText {
    internal static string Language = Normalize(CultureInfo.CurrentUICulture.Name);

    private static readonly Dictionary<string, (string En, string Ja)> Entries = new Dictionary<string, (string En, string Ja)>(StringComparer.Ordinal) {
        ["SilkConnect 安装器"] = ("SilkConnect Installer", "SilkConnect インストーラー"),
        ["安装 SilkConnect 丝之歌协作联机模组"] = ("Install SilkConnect Co-op Mod for Silksong", "SilkConnect 協力マルチプレイModをインストール"),
        ["自动识别各盘的 Steam 游戏库。也可选择 Hollow Knight Silksong.exe，或粘贴游戏目录。"] = (
            "Automatically detects Steam libraries across drives. You can also choose Hollow Knight Silksong.exe or paste the game folder.",
            "各ドライブの Steam ライブラリを自動検出します。Hollow Knight Silksong.exe の選択やフォルダ貼り付けも可能です。"),
        ["选择游戏…"] = ("Browse...", "ゲームを選択…"),
        ["重新查找"] = ("Rescan", "再検索"),
        ["安装 / 更新"] = ("Install / Update", "インストール / 更新"),
        ["卸载并恢复"] = ("Uninstall & Restore", "アンインストールと復元"),
        ["安装前请关闭游戏。自动备份；卸载保留当前存档。"] = (
            "Close the game before installing. Backups are created automatically; uninstall keeps current saves.",
            "インストール前にゲームを閉じてください。自動バックアップあり。アンインストール時も現在のセーブは保持されます。"),
        ["正在查找 Steam 游戏库…"] = ("Searching Steam libraries...", "Steam ライブラリを検索中…"),
        ["已找到游戏，点击“安装 / 更新”即可。"] = ("Game found. Click \"Install / Update\" to continue.", "ゲームを検出しました。「インストール / 更新」をクリックしてください。"),
        ["找到多个游戏副本，请从列表选择要安装的目录。"] = ("Multiple game installations found. Select one from the list.", "複数のゲームが見つかりました。一覧から対象フォルダを選択してください。"),
        ["未自动找到游戏，请点击“选择游戏…”找到 Hollow Knight Silksong.exe。"] = (
            "Game not found automatically. Click \"Browse...\" to select Hollow Knight Silksong.exe.",
            "ゲームが自動検出されませんでした。「ゲームを選択…」から Hollow Knight Silksong.exe を指定してください。"),
        ["自动查找失败，可手动选择游戏。"] = ("Auto-detection failed. You can choose the game folder manually.", "自動検出に失敗しました。手動でゲームを選択してください。"),
        ["已选择游戏，点击“安装 / 更新”即可。"] = ("Game selected. Click \"Install / Update\" to continue.", "ゲームを選択しました。「インストール / 更新」をクリックしてください。"),
        ["选择《空洞骑士：丝之歌》的 Hollow Knight Silksong.exe"] = (
            "Select Hollow Knight Silksong.exe",
            "Hollow Knight: Silksong の Hollow Knight Silksong.exe を選択"),
        ["所选目录不是《空洞骑士：丝之歌》游戏目录，请重新选择。"] = (
            "The selected folder is not a Hollow Knight: Silksong game directory.",
            "選択されたフォルダは Hollow Knight: Silksong のゲームディレクトリではありません。"),
        ["正在完成操作，请稍候。"] = ("Operation in progress, please wait.", "処理を実行中です。しばらくお待ちください。"),
        ["正在校验、备份和安装…"] = ("Verifying, backing up, and installing...", "検証・バックアップ・インストール中…"),
        ["正在强制替换 BepInEx 并安装…"] = ("Force-replacing BepInEx and installing...", "BepInEx を強制置換してインストール中…"),
        ["正在卸载并恢复安装前文件…"] = ("Uninstalling and restoring pre-install files...", "アンインストールして元のファイルを復元中…"),
        ["安装完成！可以启动游戏；所有队友请使用同一模组版本。"] = (
            "Installation complete! Launch the game; all teammates must use the same mod version.",
            "インストール完了！ゲームを起動できます。全員同じModバージョンを使用してください。"),
        ["安装完成（已附带安装 SilkConnect.CoopActions 合作动作拓展包；游戏内按 F8 可配置）。"] = (
            "Installation complete (including optional SilkConnect.CoopActions expansion; press F8 in-game to configure).",
            "インストール完了（オプション拡張 SilkConnect.CoopActions を含みます。ゲーム内で F8 から設定できます）。"),
        ["更新完成（已单独移除 SilkConnect.CoopActions，保留 SilkConnect 主模组与存档）。"] = (
            "Update complete (SilkConnect.CoopActions was removed; SilkConnect and saves were preserved).",
            "更新完了（SilkConnect.CoopActions のみ削除し、SilkConnect 本体とセーブは保持しました）。"),
        ["安装完成（提示：游戏版本哈希与已验证版本不同，已按 BepInEx 模式完成安装）。"] = (
            "Installation complete (note: game assembly hash differs from verified target; installed via BepInEx).",
            "インストール完了（注意：ゲームバージョンが検証済み対象と異なりますが、BepInEx経由で配置しました）。"),
        ["卸载完成，当前存档已保留。"] = ("Uninstall complete. Current saves were preserved.", "アンインストール完了。現在のセーブデータは保持されました。"),
        ["已取消安装：BepInEx 版本不兼容，未修改任何文件。"] = (
            "Installation cancelled: incompatible BepInEx version; no files were modified.",
            "インストールを中止しました：BepInEx バージョン不一致のためファイルは変更されていません。"),
        ["操作失败，请查看下方日志。"] = ("Operation failed. See the log below.", "操作に失敗しました。下のログを確認してください。"),
        ["操作失败，请查看下方日志。 写入权限不足时，请右键安装器选择“以管理员身份运行”。"] = (
            "Operation failed. See the log below. If access was denied, right-click the installer and run as Administrator.",
            "操作に失敗しました。書き込み権限が不足している場合は、インストーラーを管理者として実行してください。"),
        ["操作未完成，请查看下方日志。"] = ("Operation did not finish. See the log below.", "操作が完了しませんでした。下のログを確認してください。"),
        ["请先完整解压安装包，保留安装器旁的所有文件。"] = (
            "Please extract the entire archive first and keep all files alongside the installer.",
            "アーカイブをすべて展開し、インストーラーと同じフォルダに全ファイルを残してください。"),
        ["日志："] = ("Log: ", "ログ: "),
        ["卸载 SilkConnect"] = ("Uninstall SilkConnect", "SilkConnect をアンインストール"),
        ["确定要卸载 SilkConnect 并恢复安装前的 BepInEx / 模组状态吗？\r\n当前游戏存档不会被回滚。"] = (
            "Uninstall SilkConnect and restore the pre-install BepInEx / mod state?\r\nYour current game saves will NOT be rolled back.",
            "SilkConnect をアンインストールし、インストール前の BepInEx / Mod 状態に戻しますか？\r\n現在のセーブデータは上書きされません。"),
        ["确定"] = ("OK", "OK"),
        ["取消"] = ("Cancel", "キャンセル"),

        // Live BepInEx banner messages
        ["请选择有效的《空洞骑士：丝之歌》游戏目录以检查 BepInEx 环境。"] = (
            "Select a valid Hollow Knight: Silksong directory to inspect BepInEx status.",
            "有効な Hollow Knight: Silksong フォルダを選択すると BepInEx 状態を確認します。"),
        ["正在检查 BepInEx 状态…"] = ("Inspecting BepInEx status...", "BepInEx の状態を確認中…"),
        ["BepInEx 状态：未检测到 BepInEx — 安装时将自动连带安装 BepInEx {0} 与联机模组。"] = (
            "BepInEx: Not installed — BepInEx {0} will be installed automatically with SilkConnect.",
            "BepInEx：未導入 — インストール時に BepInEx {0} と一緒に自動導入されます。"),
        ["BepInEx 状态：已匹配 {0}（已安装 SilkConnect，可原地更新；将保留其他 {1} 个模组）。"] = (
            "BepInEx: Matching {0} (SilkConnect already installed — ready to update; {1} other mod(s) preserved).",
            "BepInEx：{0} 一致（SilkConnect 導入済み・上書き更新可能、他 {1} 個のModを保持）。"),
        ["BepInEx 状态：已匹配 {0} — 安装时将保留现有 BepInEx 及其他模组（{1} 个）。"] = (
            "BepInEx: Matching {0} — existing BepInEx and {1} other mod(s) will be preserved.",
            "BepInEx：{0} 一致 — 既存の BepInEx と他のMod（{1} 個）をそのまま保持します。"),
        ["BepInEx 状态：版本不兼容！检测到 {0}（{1}），需要 {2}（其他模组：{3} 个）。继续安装需确认强制替换。"] = (
            "BepInEx: INCOMPATIBLE! Detected {0} ({1}), required {2} ({3} other mod(s)). Install will warn before replacing.",
            "BepInEx：バージョン不一致！検出: {0}（{1}）、必要: {2}（他のMod: {3} 個）。インストール時に警告します。"),

        // Optional CoopActions expansion panel
        ["同时安装可选拓展包："] = ("Also install optional expansion:", "オプション拡張も導入："),
        ["SilkConnect.CoopActions（玩法来自 https://github.com/JadeWithinInk/SSMP）"] = (
            "SilkConnect.CoopActions (gameplay from https://github.com/JadeWithinInk/SSMP)",
            "SilkConnect.CoopActions（玩法出典 https://github.com/JadeWithinInk/SSMP）"),
        ["默认不安装，保持纯净 SilkConnect；勾选后可体验 9 项合作动作与 9 项双人灵丝组合技（游戏内按 F8 配置）。"] = (
            "Off by default for pure SilkConnect. Check to enable 9 co-op actions & 9 silk combos (configure via F8 in-game).",
            "既定オフ（純粋な SilkConnect のみ導入）。チェックすると 9 種の協力アクションと 9 種の霊糸コンボを有効化（ゲーム内 F8 設定）。"),
        ["已打开链接："] = ("Opened link: ", "リンクを開きました："),
        ["无法自动打开浏览器，已复制链接到剪贴板："] = ("Could not open browser; link copied to clipboard: ", "ブラウザを開けなかったためリンクをコピーしました："),
        ["已勾选：本次安装将附带安装 SilkConnect.CoopActions {0}（单边安装自动降级；问题请报拓展包仓库，勿扰 SSMP 原作者）。"] = (
            "Selected: SilkConnect.CoopActions {0} will be installed too (unilateral-install safe; report issues to SilkConnect, not SSMP authors).",
            "選択中：SilkConnect.CoopActions {0} も一緒に導入します（片側導入でも安全に動作・不具合は本拡張側へ報告してください）。"),
        ["检测到当前目录已安装 CoopActions {0}：保持勾选将一并更新至 {1}；取消勾选将在点击“安装 / 更新”时单独移除该拓展包。"] = (
            "Detected existing CoopActions {0}: keep checked to update to {1}, or uncheck to remove only CoopActions when you click \"Install / Update\".",
            "既存の CoopActions {0} を検出：チェック維持で {1} へ更新、チェックを外すと「インストール / 更新」時に拡張のみ削除します。"),
        ["已取消勾选：点击“安装 / 更新”后将仅移除 SilkConnect.CoopActions，保留 SilkConnect 主模组、BepInEx 与当前存档。"] = (
            "Unchecked: clicking \"Install / Update\" will remove only SilkConnect.CoopActions while keeping SilkConnect, BepInEx, and saves.",
            "チェック解除：「インストール / 更新」を実行すると SilkConnect.CoopActions のみ削除し、本体・BepInEx・セーブは保持します。"),

        // Mismatch warning dialog
        ["BepInEx 版本不兼容 — 警告"] = ("Incompatible BepInEx Version — Warning", "BepInEx バージョン不一致 — 警告"),
        ["检测到不兼容的 BepInEx 版本，安装已中止！"] = (
            "Incompatible BepInEx version detected — installation aborted!",
            "互換性のない BepInEx バージョンが検出されたため、インストールを中止しました！"),
        ["当前检测：{0}（{1}）\r\n要求版本：BepInEx {2}\r\n现有其他模组数：{3}"] = (
            "Detected: {0} ({1})\r\nRequired: BepInEx {2}\r\nExisting other mods: {3}",
            "検出状態：{0}（{1}）\r\n必要バージョン：BepInEx {2}\r\n既存の他のMod数：{3}"),
        ["警告：如果选择“强制删除并继续安装”，安装器将会强制删除原版本的 BepInEx 及其下支持的所有 Mod，然后重新安装适配的 BepInEx {0} 和 SilkConnect！\r\n\r\n原有 BepInEx、Mod 及当前存档会先自动备份到 .SilkConnectBackups 目录，之后仍可通过“卸载并恢复”还原。"] = (
            "WARNING: If you choose \"Force Delete & Continue\", the installer will FORCIBLY DELETE the existing BepInEx installation and ALL mods installed under it, then install a clean BepInEx {0} with SilkConnect!\r\n\r\nYour original BepInEx, mods, and current saves will first be backed up to .SilkConnectBackups so you can still restore them via \"Uninstall & Restore\".",
            "警告：「強制削除して続行」を選ぶと、元のバージョンの BepInEx と配下の全Modが強制削除され、対応する BepInEx {0} と SilkConnect が新規導入されます！\r\n\r\n元の BepInEx・Mod・現在のセーブは事前に .SilkConnectBackups へ自動バックアップされ、「アンインストールと復元」で元に戻せます。"),
        ["取消（不修改文件）"] = ("Cancel (Keep Files Untouched)", "キャンセル（変更しない）"),
        ["强制删除旧版并继续安装"] = ("Force Delete & Continue", "強制削除して続行"),

        // Reason labels
        ["BepInEx6Detected"] = ("BepInEx 6 detected (incompatible with BepInEx 5)", "BepInEx 6 検出（BepInEx 5 と非互換）"),
        ["VersionMismatch"] = ("BepInEx version mismatch", "BepInEx バージョン不一致"),
        ["PrereleaseBepInEx"] = ("Prerelease / Bleeding-Edge BepInEx", "プレリリース版 BepInEx"),
        ["MissingBepInExCoreDll"] = ("Incomplete BepInEx (missing BepInEx.dll)", "不完全な BepInEx（BepInEx.dll 不足）"),
        ["UnreadableBepInExDll"] = ("Corrupted or unreadable BepInEx.dll", "破損した BepInEx.dll"),
        ["MissingPreloaderDll"] = ("Incomplete BepInEx (missing Preloader)", "不完全な BepInEx（Preloader 不足）"),
        ["PreloaderVersionMismatch"] = ("BepInEx.Preloader version mismatch", "Preloader バージョン不一致"),
        ["MissingWinhttpDll"] = ("Missing Doorstop winhttp.dll", "winhttp.dll 不足"),
        ["DoorstopVersionMismatch"] = ("Incompatible Doorstop version", "Doorstop バージョン不一致"),
        ["Doorstop4ArtifactPresent"] = ("Doorstop 4 files detected (BepInEx 5.4.23+/6)", "Doorstop 4 ファイル検出（5.4.23+/6）"),
        ["MissingDoorstopConfig"] = ("Missing doorstop_config.ini", "doorstop_config.ini 不足"),
        ["DoorstopConfigInvalid"] = ("Disabled or invalid doorstop_config.ini", "doorstop_config.ini が無効または不正")
    };

    private static readonly Dictionary<string, string> ZhReasons = new Dictionary<string, string>(StringComparer.Ordinal) {
        ["BepInEx6Detected"] = "检测到 BepInEx 6，与 BepInEx 5 不兼容",
        ["VersionMismatch"] = "BepInEx 版本号不一致",
        ["PrereleaseBepInEx"] = "检测到测试版 / Bleeding-Edge BepInEx",
        ["MissingBepInExCoreDll"] = "BepInEx 不完整（缺少 BepInEx.dll）",
        ["UnreadableBepInExDll"] = "BepInEx.dll 损坏或无法读取版本",
        ["MissingPreloaderDll"] = "BepInEx 不完整（缺少 BepInEx.Preloader.dll）",
        ["PreloaderVersionMismatch"] = "BepInEx.Preloader.dll 版本不一致",
        ["MissingWinhttpDll"] = "缺少 Doorstop 入口 winhttp.dll",
        ["DoorstopVersionMismatch"] = "Doorstop (winhttp.dll) 版本不兼容",
        ["Doorstop4ArtifactPresent"] = "检测到 Doorstop 4 文件（常见于 BepInEx 5.4.23+/6）",
        ["MissingDoorstopConfig"] = "缺少 doorstop_config.ini",
        ["DoorstopConfigInvalid"] = "doorstop_config.ini 未启用或目标配置错误"
    };

    internal static string Normalize(string name) {
        if (string.IsNullOrEmpty(name)) return "EN";
        if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "ZH";
        if (name.StartsWith("ja", StringComparison.OrdinalIgnoreCase)) return "JA";
        return "EN";
    }

    internal static string T(string zhSource) {
        if (string.IsNullOrEmpty(zhSource)) return zhSource;
        if (Language == "ZH") return zhSource;
        if (Entries.TryGetValue(zhSource, out var pair)) {
            return Language == "JA" ? pair.Ja : pair.En;
        }
        return zhSource;
    }

    internal static string Reason(string code) {
        if (string.IsNullOrEmpty(code)) return "";
        if (Language == "ZH") {
            return ZhReasons.TryGetValue(code, out var zh) ? zh : code;
        }
        return T(code);
    }

    internal static string F(string zhTemplate, params object[] args) {
        return string.Format(CultureInfo.CurrentCulture, T(zhTemplate), args);
    }
}

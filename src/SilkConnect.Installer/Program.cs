// Provenance: Adapted from HollowConnect v0.3.3 (src/HollowConnect.Installer/Program.cs, GPL-3.0-only)
// for SilkConnect (Hollow Knight: Silksong + BepInEx 5.4.22.0).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SilkConnect.Installer;

internal static class Program {
    private const string GameExeName = "Hollow Knight Silksong.exe";
    internal const string SilkConnectRepoUrl = "https://github.com/gengsha/SilkConnect";
    internal const string CoopActionsRepoUrl = "https://github.com/gengsha/SilkConnect.CoopActions";
    internal const string UpstreamSsmpRepoUrl = "https://github.com/JadeWithinInk/SSMP";

    [STAThread]
    private static int Main(string[] args) {
        if (args.Length > 0) {
            return RunCli(args);
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new InstallerForm());
        return 0;
    }

    private static int RunCli(string[] args) {
        string mode = null;
        string targetPath = null;
        string backupPath = null;
        bool forceReplace = false;
        bool strictGameVersion = false;
        bool withCoopActions = false;
        bool withoutCoopActions = false;

        for (int i = 0; i < args.Length; i++) {
            string arg = args[i];
            if (arg == "--detect") {
                mode = "detect";
            } else if (arg == "--inspect" || arg == "--install" || arg == "--uninstall") {
                if (i + 1 >= args.Length) {
                    WriteOutput("Missing path argument after " + arg + Environment.NewLine);
                    return 2;
                }
                mode = arg.Substring(2);
                targetPath = args[++i];
            } else if (arg == "--force-replace-bepinex") {
                forceReplace = true;
            } else if (arg == "--strict-game-version") {
                strictGameVersion = true;
            } else if (arg == "--with-coop-actions") {
                withCoopActions = true;
            } else if (arg == "--without-coop-actions") {
                withoutCoopActions = true;
            } else if (arg == "--backup") {
                if (i + 1 >= args.Length) {
                    WriteOutput("Missing path argument after --backup" + Environment.NewLine);
                    return 2;
                }
                backupPath = args[++i];
            } else {
                WriteOutput("Unknown argument: " + arg + Environment.NewLine +
                    "Usage: --detect | --inspect <gameDir> | --install <gameDir> [--force-replace-bepinex] [--strict-game-version] [--with-coop-actions | --without-coop-actions] | --uninstall <gameDir> [--backup <backupDir>]" + Environment.NewLine);
                return 2;
            }
        }

        if (withCoopActions && withoutCoopActions) {
            WriteOutput("Cannot specify both --with-coop-actions and --without-coop-actions." + Environment.NewLine);
            return 2;
        }

        try {
            ScriptResult result;
            if (mode == "detect") {
                result = ScriptRunner.RunAsync("GamePath.ps1", " -List").GetAwaiter().GetResult();
            } else if (mode == "inspect" && !string.IsNullOrEmpty(targetPath)) {
                result = ScriptRunner.RunAsync("GamePath.ps1", " -InspectBepInEx " + ScriptRunner.Quote(targetPath)).GetAwaiter().GetResult();
            } else if (mode == "install" && !string.IsNullOrEmpty(targetPath)) {
                var sb = new StringBuilder();
                sb.Append(" -GamePath ").Append(ScriptRunner.Quote(targetPath));
                if (forceReplace) sb.Append(" -ForceReplaceBepInEx");
                if (strictGameVersion) sb.Append(" -StrictGameVersion");
                if (withCoopActions) sb.Append(" -WithCoopActions");
                if (withoutCoopActions) sb.Append(" -WithoutCoopActions");
                result = ScriptRunner.RunAsync("Install.ps1", sb.ToString()).GetAwaiter().GetResult();
            } else if (mode == "uninstall" && !string.IsNullOrEmpty(targetPath)) {
                var sb = new StringBuilder();
                sb.Append(" -GamePath ").Append(ScriptRunner.Quote(targetPath));
                if (!string.IsNullOrEmpty(backupPath)) sb.Append(" -BackupPath ").Append(ScriptRunner.Quote(backupPath));
                result = ScriptRunner.RunAsync("Uninstall.ps1", sb.ToString()).GetAwaiter().GetResult();
            } else {
                WriteOutput("Usage: --detect | --inspect <gameDir> | --install <gameDir> [--force-replace-bepinex] [--strict-game-version] [--with-coop-actions | --without-coop-actions] | --uninstall <gameDir> [--backup <backupDir>]" + Environment.NewLine);
                return 2;
            }
            WriteOutput(result.Output);
            return result.ExitCode;
        } catch (Exception ex) {
            WriteOutput(ex.Message + Environment.NewLine);
            return 1;
        }
    }

    internal static void WriteOutput(string text) {
        // A Windows GUI executable has no console code page. Write UTF-8 directly to stdout pipe.
        using (var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false))) {
            writer.Write(text ?? "");
        }
    }

    internal static bool IsValidSilksongDirectory(string path) {
        if (string.IsNullOrWhiteSpace(path)) return false;
        return File.Exists(Path.Combine(path, GameExeName)) &&
               File.Exists(Path.Combine(path, @"Hollow Knight Silksong_Data\Managed\Assembly-CSharp.dll"));
    }

    internal static bool TryOpenHttpsUrl(string url) {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        try {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            return true;
        } catch {
            return false;
        }
    }

    internal static bool TryCopyToClipboard(string text) {
        if (string.IsNullOrEmpty(text)) return false;
        try {
            Clipboard.SetText(text);
            return true;
        } catch {
            return false;
        }
    }
}

internal sealed class ScriptResult {
    internal int ExitCode;
    internal string Output;
}

internal sealed class BepInExInspectInfo {
    internal string Status = "";
    internal string Detected = "";
    internal string Expected = "5.4.22.0";
    internal string Reason = "";
    internal int OtherModCount;
    internal string OtherMods = "";
    internal bool HasSilkConnect;
    internal bool HasSsmp;
    internal bool HasCoopActions;
    internal string CoopActionsVersion = "";
    internal bool PackageHasCoopActions;
    internal string PackageCoopActionsVersion = "";
    internal bool HasBackup;

    internal static BepInExInspectInfo ParsePairs(string output) {
        var info = new BepInExInspectInfo();
        if (string.IsNullOrEmpty(output)) return info;
        foreach (var rawLine in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
            int eq = rawLine.IndexOf('=');
            if (eq <= 0) continue;
            string key = rawLine.Substring(0, eq).Trim();
            string val = rawLine.Substring(eq + 1).Trim();
            switch (key) {
                case "STATUS": info.Status = val; break;
                case "DETECTED": info.Detected = val; break;
                case "EXPECTED": if (!string.IsNullOrEmpty(val)) info.Expected = val; break;
                case "REASON": info.Reason = val; break;
                case "OTHER_MOD_COUNT": int.TryParse(val, out info.OtherModCount); break;
                case "OTHER_MODS": info.OtherMods = val; break;
                case "HAS_SILKCONNECT": bool.TryParse(val, out info.HasSilkConnect); break;
                case "HAS_SSMP": bool.TryParse(val, out info.HasSsmp); break;
                case "HAS_COOPACTIONS": bool.TryParse(val, out info.HasCoopActions); break;
                case "COOPACTIONS_VERSION": info.CoopActionsVersion = val; break;
                case "PACKAGE_HAS_COOPACTIONS": bool.TryParse(val, out info.PackageHasCoopActions); break;
                case "PACKAGE_COOPACTIONS_VERSION": info.PackageCoopActionsVersion = val; break;
                case "HAS_BACKUP": bool.TryParse(val, out info.HasBackup); break;
            }
        }
        return info;
    }

    internal static bool TryParseMismatchHeader(string output, out BepInExInspectInfo info) {
        info = null;
        if (string.IsNullOrEmpty(output)) return false;
        var match = Regex.Match(output, @"\[BEPINEX_VERSION_MISMATCH\]\s*detected=([^;\r\n]*);\s*expected=([^;\r\n]*);\s*reason=([^;\r\n]*);\s*otherMods=(\d+)(?:;\s*modList=([^\r\n]*))?");
        if (!match.Success) return false;
        int mods = 0;
        int.TryParse(match.Groups[4].Value, out mods);
        string modList = match.Groups[5].Success ? match.Groups[5].Value.Trim() : "";
        info = new BepInExInspectInfo {
            Status = "Mismatch",
            Detected = string.IsNullOrWhiteSpace(match.Groups[1].Value) ? "unknown" : match.Groups[1].Value.Trim(),
            Expected = string.IsNullOrWhiteSpace(match.Groups[2].Value) ? "5.4.22.0" : match.Groups[2].Value.Trim(),
            Reason = match.Groups[3].Value.Trim(),
            OtherModCount = mods,
            OtherMods = modList
        };
        return true;
    }
}

internal static class ScriptRunner {
    internal static string Quote(string text) => "'" + text.Replace("'", "''") + "'";

    internal static async Task<ScriptResult> RunAsync(string script, string arguments) {
        var scriptPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, script);
        if (!File.Exists(scriptPath)) {
            throw new FileNotFoundException(InstallerText.T("请先完整解压安装包，保留安装器旁的所有文件。"), scriptPath);
        }
        // EncodedCommand keeps apostrophes, spaces, brackets, ampersands, and Chinese characters literal.
        var command = "$ProgressPreference = 'SilentlyContinue'; [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false); " +
            "$ErrorActionPreference = 'Stop'; try { & " + Quote(scriptPath) + arguments +
            "; exit 0 } catch { [Console]::Error.WriteLine($_.ToString()); exit 1 }";
        var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
        var start = new ProcessStartInfo(powershell, "-NoLogo -NoProfile -NonInteractive -OutputFormat Text -ExecutionPolicy Bypass -EncodedCommand " +
            Convert.ToBase64String(Encoding.Unicode.GetBytes(command))) {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
        };
        // Isolate PSModulePath so launching from PowerShell 7 never breaks Windows PowerShell 5.1 modules.
        start.EnvironmentVariables["PSModulePath"] = Path.Combine(Path.GetDirectoryName(powershell), "Modules") +
            Path.PathSeparator + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"WindowsPowerShell\Modules");
        using (var process = Process.Start(start)) {
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await Task.WhenAll(output, error);
            await Task.Run(() => process.WaitForExit());
            return new ScriptResult { ExitCode = process.ExitCode, Output = output.Result + error.Result };
        }
    }
}

internal sealed class InstallerForm : Form {
    private const string GameExeName = "Hollow Knight Silksong.exe";

    private readonly ComboBox language = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
    private readonly Dictionary<Control, string> captions = new Dictionary<Control, string>();
    private string statusSource = "正在查找 Steam 游戏库…";
    private readonly LinkLabel titleLink = new LinkLabel {
        AutoSize = true,
        LinkColor = Color.FromArgb(10, 88, 202),
        ActiveLinkColor = Color.FromArgb(13, 110, 253),
        VisitedLinkColor = Color.FromArgb(10, 88, 202),
        LinkBehavior = LinkBehavior.AlwaysUnderline,
        Margin = new Padding(0, 4, 0, 12),
        UseMnemonic = false
    };
    private readonly ComboBox paths = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown };
    private readonly Button browse = new Button { Text = "选择游戏…", AutoSize = true };
    private readonly Button scan = new Button { Text = "重新查找", AutoSize = true };
    private readonly Label bepBanner = new Label {
        Text = "请选择有效的《空洞骑士：丝之歌》游戏目录以检查 BepInEx 环境。",
        AutoSize = true,
        Dock = DockStyle.Fill,
        Padding = new Padding(8, 6, 8, 6),
        Margin = new Padding(0, 8, 0, 4),
        BorderStyle = BorderStyle.FixedSingle
    };
    private readonly TableLayoutPanel optionalPanel = new TableLayoutPanel {
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Dock = DockStyle.Fill,
        ColumnCount = 1,
        RowCount = 2,
        Padding = new Padding(10, 7, 10, 7),
        Margin = new Padding(0, 2, 0, 6),
        BorderStyle = BorderStyle.FixedSingle,
        Visible = false
    };
    private readonly CheckBox installCoopActions = new CheckBox {
        Text = "同时安装可选拓展包：",
        AutoSize = true,
        Checked = false,
        UseMnemonic = false,
        Margin = new Padding(0, 0, 0, 0)
    };
    private readonly LinkLabel coopLinks = new LinkLabel {
        AutoSize = true,
        LinkColor = Color.FromArgb(10, 88, 202),
        ActiveLinkColor = Color.FromArgb(13, 110, 253),
        VisitedLinkColor = Color.FromArgb(10, 88, 202),
        LinkBehavior = LinkBehavior.AlwaysUnderline,
        Margin = new Padding(0, 2, 0, 0),
        UseMnemonic = false
    };
    private readonly Label optionalHint = new Label {
        AutoSize = true,
        Dock = DockStyle.Fill,
        Margin = new Padding(20, 4, 0, 0)
    };
    private readonly Button install = new Button { Text = "安装 / 更新", AutoSize = true, Enabled = false, UseMnemonic = false };
    private readonly Button restore = new Button { Text = "卸载并恢复", AutoSize = true, Enabled = false, UseMnemonic = false };
    private readonly Label status = new Label { Text = "正在查找 Steam 游戏库…", AutoSize = true, Dock = DockStyle.Fill };
    private readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };

    private bool busy;
    private int inspectGeneration;
    private BepInExInspectInfo currentInspect;
    private bool packageHasCoopActions;
    private string packageCoopActionsVersion = "";
    private bool updatingCoopCheckbox;
    private string userTouchedCoopForPath;

    internal InstallerForm() {
        Text = "SilkConnect 安装器";
        Font = new Font("Microsoft YaHei UI", 10f);
        ClientSize = new Size(960, 660);
        MinimumSize = new Size(840, 590);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;

        DetectBundledOptionalCoopActions();

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22), ColumnCount = 1, RowCount = 9 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var languageRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        languageRow.Controls.Add(new Label { Text = "Language / 言語 / 语言", AutoSize = true, Padding = new Padding(0, 6, 12, 0) });
        language.Items.AddRange(new object[] { "简体中文", "English", "日本語" });
        languageRow.Controls.Add(language);
        layout.Controls.Add(languageRow, 0, 0);

        titleLink.Font = new Font(Font.FontFamily, 16, FontStyle.Bold);
        titleLink.LinkClicked += (_, e) => OpenLink(e.Link?.LinkData as string);
        layout.Controls.Add(titleLink, 0, 1);

        layout.Controls.Add(new Label {
            Text = "自动识别各盘的 Steam 游戏库。也可选择 Hollow Knight Silksong.exe，或粘贴游戏目录。",
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 10)
        }, 0, 2);

        var location = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = true };
        location.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        location.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        location.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        location.Controls.Add(paths, 0, 0);
        location.Controls.Add(browse, 1, 0);
        location.Controls.Add(scan, 2, 0);
        layout.Controls.Add(location, 0, 3);

        layout.Controls.Add(bepBanner, 0, 4);

        optionalPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        optionalPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        optionalPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var coopHeaderRow = new FlowLayoutPanel {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            WrapContents = true,
            Margin = new Padding(0)
        };
        coopLinks.LinkClicked += (_, e) => OpenLink(e.Link?.LinkData as string);
        coopHeaderRow.Controls.Add(installCoopActions);
        coopHeaderRow.Controls.Add(coopLinks);
        optionalPanel.Controls.Add(coopHeaderRow, 0, 0);
        optionalPanel.Controls.Add(optionalHint, 0, 1);
        optionalPanel.Visible = packageHasCoopActions;
        layout.Controls.Add(optionalPanel, 0, 5);

        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 10) };
        actions.Controls.Add(install);
        actions.Controls.Add(restore);
        actions.Controls.Add(new Label { Text = "安装前请关闭游戏。自动备份；卸载保留当前存档。", AutoSize = true, Padding = new Padding(8) });
        layout.Controls.Add(actions, 0, 6);

        status.Margin = new Padding(0, 0, 0, 8);
        layout.Controls.Add(status, 0, 7);
        layout.Controls.Add(log, 0, 8);
        Controls.Add(layout);

        CaptureCaptions(this);
        language.SelectedIndex = InstallerText.Language == "ZH" ? 0 : InstallerText.Language == "JA" ? 2 : 1;
        language.SelectedIndexChanged += (_, _) => {
            InstallerText.Language = new[] { "ZH", "EN", "JA" }[language.SelectedIndex];
            ApplyLanguage();
        };
        ApplyLanguage();

        installCoopActions.CheckedChanged += (_, _) => {
            if (!updatingCoopCheckbox) {
                userTouchedCoopForPath = NormalizeCandidateGamePath(paths.Text);
            }
            RenderOptionalPanel();
        };
        paths.TextChanged += async (_, _) => {
            RefreshActions();
            await InspectSelectedDirectoryAsync();
        };
        browse.Click += (_, _) => Browse();
        scan.Click += async (_, _) => await DetectAsync();
        install.Click += async (_, _) => await ApplyAsync(false);
        restore.Click += async (_, _) => await ApplyAsync(true);
        Shown += async (_, _) => await DetectAsync();
        FormClosing += (_, e) => {
            if (busy) {
                e.Cancel = true;
                SetStatus("正在完成操作，请稍候。");
            }
        };
    }

    private void DetectBundledOptionalCoopActions() {
        try {
            var manifestPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "manifest.json");
            if (!File.Exists(manifestPath)) return;
            var json = File.ReadAllText(manifestPath, Encoding.UTF8);
            var idMatch = Regex.Match(json, @"""id""\s*:\s*""coop-actions""", RegexOptions.IgnoreCase);
            if (!idMatch.Success) return;
            packageHasCoopActions = true;
            var verMatch = Regex.Match(json.Substring(idMatch.Index), @"""version""\s*:\s*""([^""]+)""");
            if (verMatch.Success) {
                packageCoopActionsVersion = verMatch.Groups[1].Value.Trim();
            }
        } catch { }
    }

    private void CaptureCaptions(Control control) {
        if (!(control is TextBox) && !(control is ComboBox) && control != status && control != bepBanner &&
            control != optionalHint && control != titleLink && control != coopLinks &&
            control.Text.Any(c => c >= '\u4e00' && c <= '\u9fff') && control.Text != "Language / 言語 / 语言") {
            captions[control] = control.Text;
        }
        foreach (Control child in control.Controls) CaptureCaptions(child);
    }

    private void ApplyLanguage() {
        Font = new Font(InstallerText.Language == "JA" ? "Yu Gothic UI" : (InstallerText.Language == "ZH" ? "Microsoft YaHei UI" : "Segoe UI"), 10f);
        titleLink.Font = new Font(Font.FontFamily, 16f, FontStyle.Bold);
        foreach (var item in captions) item.Key.Text = InstallerText.T(item.Value);
        status.Text = InstallerText.T(statusSource);
        RenderTitleLink();
        RenderBepBanner();
        RenderOptionalPanel();
    }

    private static void AddLinkSpan(LinkLabel label, string token, string url) {
        if (string.IsNullOrEmpty(label.Text) || string.IsNullOrEmpty(token)) return;
        int idx = label.Text.IndexOf(token, StringComparison.Ordinal);
        if (idx >= 0) {
            label.Links.Add(idx, token.Length, url);
        }
    }

    private void RenderTitleLink() {
        titleLink.Links.Clear();
        titleLink.Text = InstallerText.T("安装 SilkConnect 丝之歌协作联机模组");
        AddLinkSpan(titleLink, "SilkConnect", Program.SilkConnectRepoUrl);
    }

    private void OpenLink(string url) {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (Program.TryOpenHttpsUrl(url)) {
            status.Text = InstallerText.T("已打开链接：") + url;
        } else {
            Program.TryCopyToClipboard(url);
            status.Text = InstallerText.T("无法自动打开浏览器，已复制链接到剪贴板：") + url;
        }
    }

    private void SetStatus(string source) {
        statusSource = source;
        status.Text = InstallerText.T(source);
    }

    private void RefreshActions() {
        install.Enabled = restore.Enabled = !busy && !string.IsNullOrWhiteSpace(paths.Text);
        installCoopActions.Enabled = !busy;
    }

    private void SetBusy(bool value) {
        busy = value;
        browse.Enabled = scan.Enabled = paths.Enabled = !value;
        RefreshActions();
    }

    private string NormalizeCandidateGamePath(string raw) {
        var game = (raw ?? "").Trim().Trim('"');
        if (File.Exists(game) && Path.GetFileName(game).Equals(GameExeName, StringComparison.OrdinalIgnoreCase)) {
            game = Path.GetDirectoryName(game);
        }
        return game;
    }

    private void RenderOptionalPanel() {
        bool hasOpt = packageHasCoopActions || (currentInspect != null && currentInspect.PackageHasCoopActions);
        optionalPanel.Visible = hasOpt;
        if (!hasOpt) return;

        coopLinks.Links.Clear();
        coopLinks.Text = InstallerText.T("SilkConnect.CoopActions（玩法来自 https://github.com/JadeWithinInk/SSMP）");
        AddLinkSpan(coopLinks, "SilkConnect.CoopActions", Program.CoopActionsRepoUrl);
        AddLinkSpan(coopLinks, Program.UpstreamSsmpRepoUrl, Program.UpstreamSsmpRepoUrl);

        string pkgVer = !string.IsNullOrEmpty(currentInspect?.PackageCoopActionsVersion)
            ? currentInspect.PackageCoopActionsVersion
            : (!string.IsNullOrEmpty(packageCoopActionsVersion) ? packageCoopActionsVersion : "0.1.0");
        bool installedInGame = currentInspect != null && currentInspect.HasCoopActions;

        if (installedInGame) {
            string curVer = !string.IsNullOrEmpty(currentInspect.CoopActionsVersion) ? currentInspect.CoopActionsVersion : pkgVer;
            if (installCoopActions.Checked) {
                optionalPanel.BackColor = Color.FromArgb(236, 246, 255);
                optionalHint.ForeColor = Color.FromArgb(10, 88, 202);
                optionalHint.Text = InstallerText.F("检测到当前目录已安装 CoopActions {0}：保持勾选将一并更新至 {1}；取消勾选将在点击“安装 / 更新”时单独移除该拓展包。", curVer, pkgVer);
            } else {
                optionalPanel.BackColor = Color.FromArgb(255, 248, 232);
                optionalHint.ForeColor = Color.FromArgb(148, 82, 0);
                optionalHint.Text = InstallerText.T("已取消勾选：点击“安装 / 更新”后将仅移除 SilkConnect.CoopActions，保留 SilkConnect 主模组、BepInEx 与当前存档。");
            }
        } else if (installCoopActions.Checked) {
            optionalPanel.BackColor = Color.FromArgb(236, 246, 255);
            optionalHint.ForeColor = Color.FromArgb(10, 88, 202);
            optionalHint.Text = InstallerText.F("已勾选：本次安装将附带安装 SilkConnect.CoopActions {0}（单边安装自动降级；问题请报拓展包仓库，勿扰 SSMP 原作者）。", pkgVer);
        } else {
            optionalPanel.BackColor = SystemColors.ControlLight;
            optionalHint.ForeColor = SystemColors.GrayText;
            optionalHint.Text = InstallerText.T("默认不安装，保持纯净 SilkConnect；勾选后可体验 9 项合作动作与 9 项双人灵丝组合技（游戏内按 F8 配置）。");
        }
    }

    private void RenderBepBanner() {
        if (currentInspect == null) {
            bepBanner.ForeColor = SystemColors.GrayText;
            bepBanner.BackColor = SystemColors.ControlLight;
            bepBanner.Text = InstallerText.T("请选择有效的《空洞骑士：丝之歌》游戏目录以检查 BepInEx 环境。");
            return;
        }
        if (currentInspect.Status == "None") {
            bepBanner.ForeColor = Color.FromArgb(10, 88, 202);
            bepBanner.BackColor = Color.FromArgb(232, 244, 253);
            bepBanner.Text = InstallerText.F("BepInEx 状态：未检测到 BepInEx — 安装时将自动连带安装 BepInEx {0} 与联机模组。", currentInspect.Expected);
        } else if (currentInspect.Status == "Matching") {
            bepBanner.ForeColor = Color.FromArgb(20, 108, 67);
            bepBanner.BackColor = Color.FromArgb(232, 246, 238);
            if (currentInspect.HasSilkConnect) {
                bepBanner.Text = InstallerText.F("BepInEx 状态：已匹配 {0}（已安装 SilkConnect，可原地更新；将保留其他 {1} 个模组）。",
                    currentInspect.Detected, currentInspect.OtherModCount);
            } else {
                bepBanner.Text = InstallerText.F("BepInEx 状态：已匹配 {0} — 安装时将保留现有 BepInEx 及其他模组（{1} 个）。",
                    currentInspect.Detected, currentInspect.OtherModCount);
            }
        } else {
            bepBanner.ForeColor = Color.FromArgb(176, 42, 55);
            bepBanner.BackColor = Color.FromArgb(253, 236, 238);
            bepBanner.Text = InstallerText.F("BepInEx 状态：版本不兼容！检测到 {0}（{1}），需要 {2}（其他模组：{3} 个）。继续安装需确认强制替换。",
                string.IsNullOrEmpty(currentInspect.Detected) ? "unknown" : currentInspect.Detected,
                InstallerText.Reason(currentInspect.Reason),
                currentInspect.Expected,
                currentInspect.OtherModCount);
        }
    }

    private async Task InspectSelectedDirectoryAsync() {
        int gen = ++inspectGeneration;
        var game = NormalizeCandidateGamePath(paths.Text);
        if (!Program.IsValidSilksongDirectory(game)) {
            currentInspect = null;
            RenderBepBanner();
            RenderOptionalPanel();
            return;
        }
        bepBanner.ForeColor = SystemColors.ControlText;
        bepBanner.BackColor = SystemColors.ControlLight;
        bepBanner.Text = InstallerText.T("正在检查 BepInEx 状态…");
        try {
            var result = await ScriptRunner.RunAsync("GamePath.ps1", " -InspectBepInEx " + ScriptRunner.Quote(game) + " -Format Pairs");
            if (gen != inspectGeneration) return;
            if (result.ExitCode == 0) {
                currentInspect = BepInExInspectInfo.ParsePairs(result.Output);
                if (currentInspect.PackageHasCoopActions) {
                    packageHasCoopActions = true;
                    if (!string.IsNullOrEmpty(currentInspect.PackageCoopActionsVersion)) {
                        packageCoopActionsVersion = currentInspect.PackageCoopActionsVersion;
                    }
                }
                if (!string.Equals(userTouchedCoopForPath, game, StringComparison.OrdinalIgnoreCase)) {
                    updatingCoopCheckbox = true;
                    try {
                        installCoopActions.Checked = currentInspect.HasCoopActions;
                    } finally {
                        updatingCoopCheckbox = false;
                    }
                }
                RenderBepBanner();
                RenderOptionalPanel();
            } else {
                currentInspect = null;
                RenderBepBanner();
                RenderOptionalPanel();
            }
        } catch {
            if (gen != inspectGeneration) return;
            currentInspect = null;
            RenderBepBanner();
            RenderOptionalPanel();
        }
    }

    private void Browse() {
        using (var picker = new OpenFileDialog {
            Title = InstallerText.T("选择《空洞骑士：丝之歌》的 Hollow Knight Silksong.exe"),
            Filter = "Hollow Knight Silksong|Hollow Knight Silksong.exe",
            CheckFileExists = true
        }) {
            if (Directory.Exists(paths.Text)) picker.InitialDirectory = paths.Text;
            if (picker.ShowDialog(this) == DialogResult.OK) {
                paths.Text = Path.GetDirectoryName(picker.FileName);
                SetStatus("已选择游戏，点击“安装 / 更新”即可。");
            }
        }
    }

    private async Task DetectAsync() {
        SetBusy(true);
        SetStatus("正在查找 Steam 游戏库…");
        try {
            var result = await ScriptRunner.RunAsync("GamePath.ps1", " -List");
            if (result.ExitCode != 0) throw new InvalidOperationException(result.Output);
            var found = result.Output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Where(Directory.Exists).ToArray();
            paths.Items.Clear();
            paths.Items.AddRange(found);
            if (found.Length == 1) {
                paths.Text = found[0];
                SetStatus("已找到游戏，点击“安装 / 更新”即可。");
            } else if (found.Length > 1) {
                paths.Text = "";
                SetStatus("找到多个游戏副本，请从列表选择要安装的目录。");
            } else {
                SetStatus("未自动找到游戏，请点击“选择游戏…”找到 Hollow Knight Silksong.exe。");
            }
        } catch (Exception e) {
            SetStatus("自动查找失败，可手动选择游戏。");
            log.Text = e.Message;
        } finally {
            SetBusy(false);
            await InspectSelectedDirectoryAsync();
        }
    }

    private bool ConfirmRestore() {
        using (var dialog = new Form {
            Text = InstallerText.T("卸载 SilkConnect"),
            Font = Font,
            ClientSize = new Size(560, 185),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false
        }) {
            var message = new Label {
                Text = InstallerText.T("确定要卸载 SilkConnect 并恢复安装前的 BepInEx / 模组状态吗？\r\n当前游戏存档不会被回滚。"),
                AutoSize = false,
                Dock = DockStyle.Top,
                Height = 115,
                Padding = new Padding(18)
            };
            var ok = new Button { Text = InstallerText.T("确定"), DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = InstallerText.T("取消"), DialogResult = DialogResult.Cancel, AutoSize = true };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12) };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            dialog.Controls.Add(message);
            dialog.Controls.Add(buttons);
            dialog.AcceptButton = cancel;
            dialog.CancelButton = cancel;
            return dialog.ShowDialog(this) == DialogResult.OK;
        }
    }

    private bool ConfirmForceReplaceBepInEx(BepInExInspectInfo mismatch) {
        using (var dialog = new Form {
            Text = InstallerText.T("BepInEx 版本不兼容 — 警告"),
            Font = Font,
            ClientSize = new Size(640, 340),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false
        }) {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 1, RowCount = 4 };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var title = new Label {
                Text = InstallerText.T("检测到不兼容的 BepInEx 版本，安装已中止！"),
                ForeColor = Color.FromArgb(176, 42, 55),
                Font = new Font(Font.FontFamily, 12f, FontStyle.Bold),
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 10)
            };
            string modsDetail = mismatch.OtherModCount > 0 && !string.IsNullOrEmpty(mismatch.OtherMods) && mismatch.OtherMods != "none"
                ? mismatch.OtherModCount + " (" + mismatch.OtherMods + ")"
                : mismatch.OtherModCount.ToString();
            var summary = new Label {
                Text = InstallerText.F("当前检测：{0}（{1}）\r\n要求版本：BepInEx {2}\r\n现有其他模组数：{3}",
                    mismatch.Detected, InstallerText.Reason(mismatch.Reason), mismatch.Expected, modsDetail),
                AutoSize = true,
                MaximumSize = new Size(590, 0),
                Margin = new Padding(0, 0, 0, 12)
            };
            var warning = new Label {
                Text = InstallerText.F("警告：如果选择“强制删除并继续安装”，安装器将会强制删除原版本的 BepInEx 及其下支持的所有 Mod，然后重新安装适配的 BepInEx {0} 和 SilkConnect！\r\n\r\n原有 BepInEx、Mod 及当前存档会先自动备份到 .SilkConnectBackups 目录，之后仍可通过“卸载并恢复”还原。",
                    mismatch.Expected),
                ForeColor = Color.FromArgb(132, 32, 41),
                BackColor = Color.FromArgb(253, 236, 238),
                BorderStyle = BorderStyle.FixedSingle,
                Padding = new Padding(12),
                Dock = DockStyle.Fill
            };

            var cancel = new Button { Text = InstallerText.T("取消（不修改文件）"), DialogResult = DialogResult.Cancel, AutoSize = true };
            var force = new Button {
                Text = InstallerText.T("强制删除旧版并继续安装"),
                DialogResult = DialogResult.OK,
                AutoSize = true,
                ForeColor = Color.FromArgb(176, 42, 55)
            };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 12, 0, 0) };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(force);

            root.Controls.Add(title, 0, 0);
            root.Controls.Add(summary, 0, 1);
            root.Controls.Add(warning, 0, 2);
            root.Controls.Add(buttons, 0, 3);
            dialog.Controls.Add(root);
            // Default button is Cancel so pressing Enter or Esc never deletes existing mods.
            dialog.AcceptButton = cancel;
            dialog.CancelButton = cancel;
            return dialog.ShowDialog(this) == DialogResult.OK;
        }
    }

    private void SavePersistentLog(string game, string content) {
        var logDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SilkConnect", "Installer");
        try {
            Directory.CreateDirectory(logDirectory);
            var logPath = Path.Combine(logDirectory, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".log");
            File.WriteAllText(logPath, "Game: " + game + Environment.NewLine + content, Encoding.UTF8);
            log.AppendText(Environment.NewLine + InstallerText.T("日志：") + logPath);
        } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private async Task ApplyAsync(bool uninstall) {
        var game = NormalizeCandidateGamePath(paths.Text);
        if (!Program.IsValidSilksongDirectory(game)) {
            SetStatus("所选目录不是《空洞骑士：丝之歌》游戏目录，请重新选择。");
            return;
        }
        if (uninstall && !ConfirmRestore()) return;
        SetBusy(true);
        SetStatus(uninstall ? "正在卸载并恢复安装前文件…" : "正在校验、备份和安装…");
        log.Clear();
        try {
            var scriptName = uninstall ? "Uninstall.ps1" : "Install.ps1";
            var extraArgs = "";
            if (!uninstall && (packageHasCoopActions || (currentInspect != null && currentInspect.PackageHasCoopActions))) {
                extraArgs = installCoopActions.Checked ? " -WithCoopActions" : " -WithoutCoopActions";
            }
            var result = await ScriptRunner.RunAsync(scriptName, " -GamePath " + ScriptRunner.Quote(game) + extraArgs);
            log.Text = result.Output;

            if (!uninstall && result.ExitCode != 0 && BepInExInspectInfo.TryParseMismatchHeader(result.Output, out var mismatch)) {
                SavePersistentLog(game, result.Output);
                if (!ConfirmForceReplaceBepInEx(mismatch)) {
                    SetStatus("已取消安装：BepInEx 版本不兼容，未修改任何文件。");
                    return;
                }
                SetStatus("正在强制替换 BepInEx 并安装…");
                var forceResult = await ScriptRunner.RunAsync("Install.ps1", " -GamePath " + ScriptRunner.Quote(game) + " -ForceReplaceBepInEx" + extraArgs);
                result = forceResult;
                log.AppendText(Environment.NewLine + "=== Force Replace BepInEx ===" + Environment.NewLine + forceResult.Output);
            }

            SavePersistentLog(game, log.Text);
            if (result.ExitCode == 0) {
                userTouchedCoopForPath = null;
                if (uninstall) {
                    SetStatus("卸载完成，当前存档已保留。");
                } else if (result.Output.Contains("[GAME_VERSION_WARNING]")) {
                    SetStatus("安装完成（提示：游戏版本哈希与已验证版本不同，已按 BepInEx 模式完成安装）。");
                } else if (result.Output.Contains("CoopActions action: installed")) {
                    SetStatus("安装完成（已附带安装 SilkConnect.CoopActions 合作动作拓展包；游戏内按 F8 可配置）。");
                } else if (result.Output.Contains("CoopActions action: removed")) {
                    SetStatus("更新完成（已单独移除 SilkConnect.CoopActions，保留 SilkConnect 主模组与存档）。");
                } else {
                    SetStatus("安装完成！可以启动游戏；所有队友请使用同一模组版本。");
                }
            } else {
                if (result.Output.IndexOf("denied", StringComparison.OrdinalIgnoreCase) >= 0 || result.Output.Contains("拒绝访问")) {
                    SetStatus("操作失败，请查看下方日志。 写入权限不足时，请右键安装器选择“以管理员身份运行”。");
                } else {
                    SetStatus("操作失败，请查看下方日志。");
                }
            }
        } catch (Exception e) {
            SetStatus("操作未完成，请查看下方日志。");
            log.Text = e.Message;
        } finally {
            SetBusy(false);
            await InspectSelectedDirectoryAsync();
        }
    }
}

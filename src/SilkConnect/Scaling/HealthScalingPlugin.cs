#if WITH_SSMP
// Standalone BepInEx plugin entry for SilkConnect Dynamic Health Scaling:
// - Dynamic Boss Health (default OFF, HC geometric formula M(N, p) with default p=60%, range 0-400%)
// - Independent ordinary enemy switch and coefficient (default OFF, 60%).
// - Host-authoritative sync via dedicated SSMP addon ("SilkConnectScaling") with zero restart required
//   when adjusted in the Host Pre-Game Config Prompt.

using System;
using System.Globalization;
using BepInEx;
using BepInEx.Configuration;
using SSMP.Api.Client;
using SSMP.Api.Command.Client;
using SSMP.Api.Server;
using UnityEngine.SceneManagement;

namespace SilkConnect.Scaling;

[BepInPlugin("org.silkconnect.scaling", "SilkConnect Scaling", PluginVersion.Current)]
[BepInDependency("ssmp")]
public sealed class HealthScalingPlugin : BaseUnityPlugin
{
    internal static HealthScalingPlugin? Instance { get; private set; }
    internal static HealthScalingServer? Server { get; private set; }
    internal static HealthScalingClient? Client { get; private set; }

    private ConfigEntry<bool>? dynamicBossHealthConfig;
    private ConfigEntry<float>? extraHealthPerPlayerConfig;
    private ConfigEntry<bool>? dynamicOrdinaryEnemyHealthConfig;

    private ConfigEntry<float>? ordinaryExtraHealthPerPlayerConfig;
    private bool commandsRegistered;

    private bool ConfiguredBossHealth => dynamicBossHealthConfig?.Value ?? false;
    private float ConfiguredExtraHealth => extraHealthPerPlayerConfig?.Value ?? HealthScalingSettings.DefaultExtraHealthPerPlayer;
    private bool ConfiguredOrdinaryEnemyHealth => dynamicOrdinaryEnemyHealthConfig?.Value ?? false;
    private float ConfiguredOrdinaryExtraHealth => ordinaryExtraHealthPerPlayerConfig?.Value ?? ConfiguredExtraHealth;

    private ConfigEntry<float> BindParameter(string key, float initial, string target)
    {
        var entry = Config.Bind("Scaling", key, initial,
            $"{target} extra health coefficient per additional active player (0.0 to 4.0 = 0%-400%). Host-only.");
        void Normalize()
        {
            float normalized = HealthScalingRules.NormalizeParameter(entry.Value);
            if (entry.Value != normalized) entry.Value = normalized;
        }
        Normalize();
        entry.SettingChanged += (_, _) => Normalize();
        return entry;
    }

    private void Awake()
    {
        Instance = this;

        dynamicBossHealthConfig = Config.Bind("Scaling", "DynamicBossHealth", false,
            "Scale Boss effective health with active same-scene players using HC geometric formula M(N,p) = min(10, 1+p+p^2+...). Host-only; default OFF.");
        extraHealthPerPlayerConfig = BindParameter("ExtraHealthPerPlayer", HealthScalingSettings.DefaultExtraHealthPerPlayer, "Boss");
        dynamicOrdinaryEnemyHealthConfig = Config.Bind("Scaling", "DynamicOrdinaryEnemyHealth", false,
            "Scale ordinary enemies independently of Boss health. Host-only; default OFF.");
        // BepInEx uses the default only for a missing key. Seed old profiles once from their shared value.
        ordinaryExtraHealthPerPlayerConfig = BindParameter("OrdinaryExtraHealthPerPlayer", ConfiguredExtraHealth, "Ordinary enemy");

        DynamicHealthRuntime.Install();

        Server = new HealthScalingServer(LogScaling, ReadHostSettings);
        Client = new HealthScalingClient(LogScaling, this);
        ServerAddon.RegisterAddon(Server);
        ClientAddon.RegisterAddon(Client);

        SceneManager.sceneUnloaded += OnSceneUnloaded;

        LogScaling($"[scaling] ready boss={ConfiguredBossHealth} ordinary={ConfiguredOrdinaryEnemyHealth} param={HealthScalingRules.FormatPercentLabel(ConfiguredExtraHealth)} ordinaryParam={HealthScalingRules.FormatPercentLabel(ConfiguredOrdinaryExtraHealth)}");
    }

    private void Update()
    {
        Server?.Tick();
        Client?.Tick();
    }

    private void OnSceneUnloaded(Scene scene)
    {
        DynamicHealthRuntime.ClearBudgets();
    }

    private void OnDestroy()
    {
        SceneManager.sceneUnloaded -= OnSceneUnloaded;
        DynamicHealthRuntime.Uninstall();
        if (ReferenceEquals(Instance, this)) Instance = null;
    }

    internal HealthScalingSettings ReadHostSettings()
    {
        bool boss = ConfiguredBossHealth;
        bool ordinary = ConfiguredOrdinaryEnemyHealth;
        float param = ConfiguredExtraHealth;
        float ordinaryParam = ConfiguredOrdinaryExtraHealth;

        if (TestRuntime.IsRoomTest)
        {
            if (TestRuntime.HasArgument("--silkconnect-dynamic-health")) boss = true;
            if (TestRuntime.HasArgument("--silkconnect-ordinary-health")) ordinary = true;
            if (TestRuntime.GetArgumentValue("--silkconnect-health-param") is { } rawParam &&
                HealthScalingRules.TryParsePercent(rawParam, out var parsed))
                param = ordinaryParam = parsed;
            if (TestRuntime.GetArgumentValue("--silkconnect-ordinary-health-param") is { } rawOrdinary &&
                HealthScalingRules.TryParsePercent(rawOrdinary, out var parsedOrdinary))
                ordinaryParam = parsedOrdinary;
        }

        return new HealthScalingSettings(boss, ordinary, param, ordinaryParam);
    }

    internal void RegisterClientCommands(IClientApi api)
    {
        if (commandsRegistered) return;
        commandsRegistered = true;
        api.CommandManager.RegisterCommand(new ScalingStatusCommand(api));
        if (TestRuntime.IsRoomTest)
        {
            api.CommandManager.RegisterCommand(new ScalingProbeCommand(this));
        }
    }

    private void HandleProbeCommand(string[] args)
    {
        if (!TestRuntime.IsRoomTest) return;
        string sub = args.Length >= 2 ? args[1].ToLowerInvariant() : "status";
        switch (sub)
        {
            case "status":
            {
                var active = Client?.ActiveSettings ?? HealthScalingSettings.Default;
                double mBoss = DynamicHealthRuntime.CurrentMultiplier(EnemyScalingKind.Boss, out int nBoss);
                double mOrd = DynamicHealthRuntime.CurrentMultiplier(EnemyScalingKind.Ordinary, out int nOrd);
                LogScaling(
                    $"[scaling] probe.status connected={Client?.IsConnected == true} hasRoom={Client?.HasRoomSettings == true} " +
                    $"boss={active.DynamicBossHealth} ordinary={active.EffectiveOrdinaryEnemyHealth} " +
                    $"param={HealthScalingRules.FormatPercentNumber(active.ExtraHealthPerPlayer)} ordinaryParam={HealthScalingRules.FormatPercentNumber(active.OrdinaryExtraHealthPerPlayer)} " +
                    $"playersBoss={nBoss} multBoss={mBoss.ToString("0.###", CultureInfo.InvariantCulture)} " +
                    $"playersOrd={nOrd} multOrd={mOrd.ToString("0.###", CultureInfo.InvariantCulture)} " +
                    $"hits={DynamicHealthRuntime.TotalScaledHits} lastRaw={DynamicHealthRuntime.LastRawDamage} " +
                    $"lastScaled={DynamicHealthRuntime.LastScaledDamage} lastRem={DynamicHealthRuntime.LastRemainder.ToString("0.###", CultureInfo.InvariantCulture)} " +
                    $"lastKind={DynamicHealthRuntime.LastEnemyKind} lastTarget=\"{DynamicHealthRuntime.LastTargetName}\"");
                break;
            }
            case "set":
            {
                // /scscalingprobe set <boss:on|off> <ordinary:on|off> <bossPercent:0..400> [ordinaryPercent:0..400]
                bool boss = args.Length >= 3 && (string.Equals(args[2], "on", StringComparison.OrdinalIgnoreCase) || string.Equals(args[2], "true", StringComparison.OrdinalIgnoreCase));
                bool ordinary = args.Length >= 4 && (string.Equals(args[3], "on", StringComparison.OrdinalIgnoreCase) || string.Equals(args[3], "true", StringComparison.OrdinalIgnoreCase));
                float param = ConfiguredExtraHealth;
                if (args.Length >= 5 && HealthScalingRules.TryParsePercent(args[4], out var parsed)) param = parsed;
                // Keep the historical single-parameter probe as shorthand for both values.
                float ordinaryParam = args.Length >= 5 ? param : ConfiguredOrdinaryExtraHealth;
                if (args.Length >= 6 && HealthScalingRules.TryParsePercent(args[5], out var parsedOrdinary)) ordinaryParam = parsedOrdinary;
                var settings = new HealthScalingSettings(boss, ordinary, param, ordinaryParam);
                DynamicHealthRuntime.ClearBudgets();
                DynamicHealthRuntime.ResetTelemetry();
                Server?.ApplyTestSettings(settings);
                LogScaling($"[scaling] probe.set boss={settings.DynamicBossHealth} ordinary={settings.EffectiveOrdinaryEnemyHealth} param={HealthScalingRules.FormatPercentNumber(settings.ExtraHealthPerPlayer)} ordinaryParam={HealthScalingRules.FormatPercentNumber(settings.OrdinaryExtraHealthPerPlayer)}");
                break;
            }
            case "reset-telemetry":
                DynamicHealthRuntime.ClearBudgets();
                DynamicHealthRuntime.ResetTelemetry();
                LogScaling("[scaling] probe.reset ok=True");
                break;
        }
    }

    private void LogScaling(string message)
    {
        Logger.LogInfo($"{TestRuntime.LogPrefix()} {message}");
        ProbePlugin.Instance?.RecordExternalLog("scaling", message);
    }

    private sealed class ScalingStatusCommand : IClientCommand
    {
        private readonly IClientApi api;
        public string Trigger => "/scscaling";
        public string[] Aliases => Array.Empty<string>();
        internal ScalingStatusCommand(IClientApi api) => this.api = api;
        public void Execute(string[] arguments)
        {
            var c = Client;
            if (c == null || !c.HasRoomSettings)
            {
                api.UiManager.ChatBox.AddMessage("SilkConnect: 当前未连接房间；动态血量可在开房前于模组配置（F8）中调整。");
                return;
            }
            var s = c.ActiveSettings;
            double mBoss = DynamicHealthRuntime.CurrentMultiplier(EnemyScalingKind.Boss, out int nBoss);
            double mOrd = DynamicHealthRuntime.CurrentMultiplier(EnemyScalingKind.Ordinary, out _);
            string bossText = s.DynamicBossHealth ? $"开启（{HealthScalingRules.FormatPercentLabel(s.ExtraHealthPerPlayer)}，当前 {mBoss:0.##}x，同场 {nBoss} 人）" : "关闭";
            string ordText = s.EffectiveOrdinaryEnemyHealth ? $"开启（{HealthScalingRules.FormatPercentLabel(s.OrdinaryExtraHealthPerPlayer)}，当前 {mOrd:0.##}x）" : "关闭";
            api.UiManager.ChatBox.AddMessage(
                $"SilkConnect 动态血量：Boss={bossText} · 普通敌人={ordText}");
        }
    }

    private sealed class ScalingProbeCommand : IClientCommand
    {
        private readonly HealthScalingPlugin owner;
        public string Trigger => "/scscalingprobe";
        public string[] Aliases => Array.Empty<string>();
        internal ScalingProbeCommand(HealthScalingPlugin owner) => this.owner = owner;
        public void Execute(string[] arguments) => owner.HandleProbeCommand(arguments);
    }
}
#endif

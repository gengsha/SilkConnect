#if WITH_SSMP
// Standalone BepInEx plugin entry for SilkConnect Dynamic Health Scaling:
// - Dynamic Boss Health (default OFF, HC geometric formula M(N, p) with default p=60%, range 0-400%)
// - Child opt-in: Ordinary Enemy Dynamic Health (default OFF; stays OFF when Dynamic Boss Health is
//   turned ON and requires explicit manual activation; automatically disabled when master toggle is OFF)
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

[BepInPlugin("org.silkconnect.scaling", "SilkConnect Scaling", "0.1.0")]
[BepInDependency("ssmp")]
public sealed class HealthScalingPlugin : BaseUnityPlugin
{
    internal static HealthScalingPlugin? Instance { get; private set; }
    internal static HealthScalingServer? Server { get; private set; }
    internal static HealthScalingClient? Client { get; private set; }

    private ConfigEntry<bool>? dynamicBossHealthConfig;
    private ConfigEntry<float>? extraHealthPerPlayerConfig;
    private ConfigEntry<bool>? dynamicOrdinaryEnemyHealthConfig;

    private bool commandsRegistered;
    private bool normalizingConfig;

    internal bool ConfiguredBossHealth => dynamicBossHealthConfig?.Value ?? false;
    internal float ConfiguredExtraHealth => HealthScalingRules.NormalizeParameter(extraHealthPerPlayerConfig?.Value ?? HealthScalingSettings.DefaultExtraHealthPerPlayer);
    internal bool ConfiguredOrdinaryEnemyHealth => ConfiguredBossHealth && (dynamicOrdinaryEnemyHealthConfig?.Value ?? false);

    private void Awake()
    {
        Instance = this;

        dynamicBossHealthConfig = Config.Bind("Scaling", "DynamicBossHealth", false,
            "Scale Boss effective health with active same-scene players using HC geometric formula M(N,p) = min(10, 1+p+p^2+...). Host-only; default OFF.");
        extraHealthPerPlayerConfig = Config.Bind("Scaling", "ExtraHealthPerPlayer", HealthScalingSettings.DefaultExtraHealthPerPlayer,
            "Extra health scaling parameter p per additional player (0.0 to 4.0, representing 0%-400%; default 0.6 = 60%). Host-only.");
        dynamicOrdinaryEnemyHealthConfig = Config.Bind("Scaling", "DynamicOrdinaryEnemyHealth", false,
            "Child option of DynamicBossHealth: also scale ordinary non-Boss enemies. Always defaults OFF and requires explicit manual activation even after DynamicBossHealth is turned ON. Host-only.");

        // Enforce strict parent-child invariant on load & on every config edit:
        // If master DynamicBossHealth is OFF, ordinary enemy scaling must also be OFF.
        EnforceParentChildInvariant(saveIfChanged: false);

        dynamicBossHealthConfig.SettingChanged += (_, _) =>
        {
            if (normalizingConfig) return;
            EnforceParentChildInvariant(saveIfChanged: true);
        };
        dynamicOrdinaryEnemyHealthConfig.SettingChanged += (_, _) =>
        {
            if (normalizingConfig) return;
            EnforceParentChildInvariant(saveIfChanged: true);
        };
        extraHealthPerPlayerConfig.SettingChanged += (_, _) =>
        {
            if (normalizingConfig || extraHealthPerPlayerConfig == null) return;
            float norm = HealthScalingRules.NormalizeParameter(extraHealthPerPlayerConfig.Value);
            if (Math.Abs(norm - extraHealthPerPlayerConfig.Value) > 1e-6f)
            {
                normalizingConfig = true;
                try { extraHealthPerPlayerConfig.Value = norm; }
                finally { normalizingConfig = false; }
            }
        };

        DynamicHealthRuntime.Install();

        Server = new HealthScalingServer(LogScaling, ReadHostSettings);
        Client = new HealthScalingClient(LogScaling, this);
        ServerAddon.RegisterAddon(Server);
        ClientAddon.RegisterAddon(Client);

        SceneManager.sceneUnloaded += OnSceneUnloaded;

        LogScaling($"[scaling] ready boss={ConfiguredBossHealth} ordinary={ConfiguredOrdinaryEnemyHealth} param={HealthScalingRules.FormatPercentLabel(ConfiguredExtraHealth)}");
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

        if (TestRuntime.IsRoomTest)
        {
            if (TestRuntime.HasArgument("--silkconnect-dynamic-health")) boss = true;
            if (TestRuntime.HasArgument("--silkconnect-ordinary-health")) ordinary = boss;
            if (TestRuntime.GetArgumentValue("--silkconnect-health-param") is { } rawParam &&
                HealthScalingRules.TryParsePercent(rawParam, out var parsed))
                param = parsed;
        }

        return new HealthScalingSettings(boss, ordinary, param);
    }

    internal void SetBossHealthEnabled(bool enabled)
    {
        if (dynamicBossHealthConfig == null || dynamicOrdinaryEnemyHealthConfig == null) return;
        normalizingConfig = true;
        try
        {
            bool wasEnabled = dynamicBossHealthConfig.Value;
            dynamicBossHealthConfig.Value = enabled;
            // Turning master OFF clears child; turning master ON from OFF always starts with child OFF (manual opt-in!).
            if (!enabled || !wasEnabled)
                dynamicOrdinaryEnemyHealthConfig.Value = false;
            Config.Save();
        }
        finally { normalizingConfig = false; }
    }

    internal bool SetOrdinaryEnemyHealthEnabled(bool enabled)
    {
        if (dynamicBossHealthConfig == null || dynamicOrdinaryEnemyHealthConfig == null) return false;
        if (enabled && !dynamicBossHealthConfig.Value) return false;
        normalizingConfig = true;
        try
        {
            dynamicOrdinaryEnemyHealthConfig.Value = enabled && dynamicBossHealthConfig.Value;
            Config.Save();
            return true;
        }
        finally { normalizingConfig = false; }
    }

    internal bool TrySetExtraHealthPercent(string rawText)
    {
        if (extraHealthPerPlayerConfig == null) return false;
        if (!HealthScalingRules.TryParsePercent(rawText, out float param)) return false;
        normalizingConfig = true;
        try
        {
            extraHealthPerPlayerConfig.Value = param;
            Config.Save();
            return true;
        }
        finally { normalizingConfig = false; }
    }

    internal void SetExtraHealthParameter(float param)
    {
        if (extraHealthPerPlayerConfig == null) return;
        normalizingConfig = true;
        try
        {
            extraHealthPerPlayerConfig.Value = HealthScalingRules.NormalizeParameter(param);
            Config.Save();
        }
        finally { normalizingConfig = false; }
    }

    private void EnforceParentChildInvariant(bool saveIfChanged)
    {
        if (dynamicBossHealthConfig == null || dynamicOrdinaryEnemyHealthConfig == null) return;
        if (!dynamicBossHealthConfig.Value && dynamicOrdinaryEnemyHealthConfig.Value)
        {
            normalizingConfig = true;
            try
            {
                dynamicOrdinaryEnemyHealthConfig.Value = false;
                if (saveIfChanged) Config.Save();
            }
            finally { normalizingConfig = false; }
        }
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
                    $"param={HealthScalingRules.FormatPercentNumber(active.ExtraHealthPerPlayer)} " +
                    $"playersBoss={nBoss} multBoss={mBoss.ToString("0.###", CultureInfo.InvariantCulture)} " +
                    $"playersOrd={nOrd} multOrd={mOrd.ToString("0.###", CultureInfo.InvariantCulture)} " +
                    $"hits={DynamicHealthRuntime.TotalScaledHits} lastRaw={DynamicHealthRuntime.LastRawDamage} " +
                    $"lastScaled={DynamicHealthRuntime.LastScaledDamage} lastRem={DynamicHealthRuntime.LastRemainder.ToString("0.###", CultureInfo.InvariantCulture)} " +
                    $"lastKind={DynamicHealthRuntime.LastEnemyKind} lastTarget=\"{DynamicHealthRuntime.LastTargetName}\"");
                break;
            }
            case "set":
            {
                // /scscalingprobe set <boss:on|off> <ordinary:on|off> <percent:0..400>
                bool boss = args.Length >= 3 && (string.Equals(args[2], "on", StringComparison.OrdinalIgnoreCase) || string.Equals(args[2], "true", StringComparison.OrdinalIgnoreCase));
                bool ordinary = args.Length >= 4 && (string.Equals(args[3], "on", StringComparison.OrdinalIgnoreCase) || string.Equals(args[3], "true", StringComparison.OrdinalIgnoreCase));
                float param = ConfiguredExtraHealth;
                if (args.Length >= 5 && HealthScalingRules.TryParsePercent(args[4], out var parsed)) param = parsed;
                var settings = new HealthScalingSettings(boss, ordinary, param);
                DynamicHealthRuntime.ClearBudgets();
                DynamicHealthRuntime.ResetTelemetry();
                Server?.ApplyTestSettings(settings);
                LogScaling($"[scaling] probe.set boss={settings.DynamicBossHealth} ordinary={settings.EffectiveOrdinaryEnemyHealth} param={HealthScalingRules.FormatPercentNumber(settings.ExtraHealthPerPlayer)}");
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
            string bossText = s.DynamicBossHealth ? $"开启（当前 {mBoss:0.##}x，同场 {nBoss} 人）" : "关闭";
            string ordText = s.EffectiveOrdinaryEnemyHealth ? $"开启（当前 {mOrd:0.##}x）" : "关闭";
            api.UiManager.ChatBox.AddMessage(
                $"SilkConnect 动态血量：Boss={bossText} · 普通敌人={ordText} · 参数={HealthScalingRules.FormatPercentLabel(s.ExtraHealthPerPlayer)}");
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

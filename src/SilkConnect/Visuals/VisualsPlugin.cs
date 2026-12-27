#if WITH_SSMP
// Standalone BepInEx plugin entry for SilkConnect Visuals:
// 1. Unified Teammate Opacity (bodies + SSMP attacks/skills/tools + SilkConnect lightweight tool visuals)
// 2. Anti-Lag Lightweight Teammate Tool Effects (covers 16+ Red/Active tools omitted by SSMP 0.3.1)
//
// Strictly isolated in src/SilkConnect/Visuals/* with dedicated unreliable SSMP addon
// ("SilkConnectVisuals"), zero conflict with Combat/*, Room/*, Progress/*, or Rescue/*.

using System;
using System.Globalization;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using SSMP.Api.Client;
using SSMP.Api.Command.Client;
using SSMP.Api.Server;
using UnityEngine;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace SilkConnect.Visuals;

[BepInPlugin("org.silkconnect.visuals", "SilkConnect Visuals", PluginVersion.Current)]
[BepInDependency("ssmp")]
public sealed class VisualsPlugin : BaseUnityPlugin
{
    internal static VisualsPlugin? Instance { get; private set; }

    private ConfigEntry<float>? teammateOpacity;
    private ConfigEntry<bool>? teammateToolEffects;

    private TeammateOpacityManager? opacityManager;
    private LiteToolEffectPool? toolPool;
    private ToolEffectServer? server;
    private ToolEffectClient? client;
    private bool commandsRegistered;

    internal float TeammateOpacity => ToolEffectRules.ClampOpacity(teammateOpacity?.Value ?? 1.0f);
    internal bool TeammateToolEffectsEnabled => teammateToolEffects?.Value ?? true;

    private void Awake()
    {
        Instance = this;

        teammateOpacity = Config.Bind("Visuals", "TeammateOpacity", 1.0f,
            "Local teammate visual opacity (0.0 = hidden, 1.0 = opaque). Applies to teammate bodies, SSMP attacks/skills/tools, and lightweight tool effects; usernames stay crisp.");
        teammateToolEffects = Config.Bind("Visuals", "TeammateToolEffects", true,
            "Show simplified, anti-lag visual effects for teammate tools not synced by SSMP 0.3.1.");

        teammateOpacity.SettingChanged += (_, _) => ApplyConfiguredOpacity();

        opacityManager = new TeammateOpacityManager(LogVisuals);
        toolPool = new LiteToolEffectPool(LogVisuals);
        ApplyConfiguredOpacity();

        if (Chainloader.PluginInfos.TryGetValue("ssmp", out var ssmpInfo) && ssmpInfo?.Instance != null)
        {
            opacityManager.Install(ssmpInfo.Instance.GetType().Assembly);
        }

        server = new ToolEffectServer(LogVisuals);
        client = new ToolEffectClient(LogVisuals, this, toolPool, opacityManager, () => TeammateToolEffectsEnabled);
        ServerAddon.RegisterAddon(server);
        ClientAddon.RegisterAddon(client);

        UnitySceneManager.activeSceneChanged += OnActiveSceneChanged;

        LogVisuals($"[visuals] ready opacity={TeammateOpacity:0.##} toolEffects={TeammateToolEffectsEnabled}");
    }

    private void Update()
    {
        server?.Tick();
        client?.Tick();
        opacityManager?.Tick();
    }

    private void OnActiveSceneChanged(UnityEngine.SceneManagement.Scene previous, UnityEngine.SceneManagement.Scene next)
    {
        toolPool?.ClearActive();
    }

    private void OnDestroy()
    {
        UnitySceneManager.activeSceneChanged -= OnActiveSceneChanged;
        client?.Unhook();
        toolPool?.Dispose();
        opacityManager?.Dispose();
        if (ReferenceEquals(Instance, this)) Instance = null;
    }

    internal void SetTeammateOpacity(float value)
    {
        if (teammateOpacity == null) return;
        float clamped = ToolEffectRules.ClampOpacity(value);
        teammateOpacity.Value = clamped;
        Config.Save();
        ApplyConfiguredOpacity();
    }

    internal void SetTeammateToolEffects(bool enabled)
    {
        if (teammateToolEffects == null) return;
        teammateToolEffects.Value = enabled;
        Config.Save();
        if (!enabled) toolPool?.ClearActive();
    }

    private void ApplyConfiguredOpacity()
    {
        float value = TeammateOpacity;
        TeammateOpacityManager.SetOpacity(value);
        if (value <= ToolEffectRules.MinOpacityThreshold)
        {
            toolPool?.ClearActive();
        }
    }

    internal void RegisterClientCommands(IClientApi api)
    {
        if (commandsRegistered) return;
        commandsRegistered = true;

        api.CommandManager.RegisterCommand(new OpacityCommand(this, api));
        api.CommandManager.RegisterCommand(new ToolEffectsCommand(this, api));
        if (TestRuntime.IsRoomTest)
        {
            api.CommandManager.RegisterCommand(new VisualProbeCommand(this));
        }
    }

    internal void HandleOpacityCommand(string[] args, IClientApi api)
    {
        if (args.Length < 2)
        {
            api.UiManager.ChatBox.AddMessage($"SilkConnect: 队友透明度当前为 {Mathf.RoundToInt(TeammateOpacity * 100f)}% (用法: /scopacity [100|75|50|25|0])");
            return;
        }
        if (ToolEffectRules.TryParseOpacityInput(args[1], out float parsed))
        {
            SetTeammateOpacity(parsed);
            int pct = Mathf.RoundToInt(TeammateOpacity * 100f);
            api.UiManager.ChatBox.AddMessage($"SilkConnect: 队友透明度已设为 {pct}%");
            LogVisuals($"[visuals] opacity.set value={TeammateOpacity:0.###} pct={pct}");
            return;
        }
        api.UiManager.ChatBox.AddMessage("SilkConnect: 用法 /scopacity [100|75|50|25|0|off|hide]");
    }

    internal void HandleToolEffectsCommand(string[] args, IClientApi api)
    {
        string mode = args.Length >= 2 ? args[1].ToLowerInvariant() : "toggle";
        bool next = mode switch
        {
            "on" or "true" or "1" => true,
            "off" or "false" or "0" => false,
            _ => !TeammateToolEffectsEnabled
        };
        SetTeammateToolEffects(next);
        api.UiManager.ChatBox.AddMessage(next
            ? "SilkConnect: 队友道具轻量特效已开启"
            : "SilkConnect: 队友道具轻量特效已关闭");
        LogVisuals($"[visuals] tools.set enabled={next}");
    }

    internal void HandleProbeCommand(string[] args)
    {
        if (!TestRuntime.IsRoomTest || opacityManager == null || toolPool == null || client == null) return;
        string sub = args.Length >= 2 ? args[1].ToLowerInvariant() : "status";
        switch (sub)
        {
            case "status":
            {
                bool hasRemote = opacityManager.TryReadFirstRemoteSpriteAlpha(out float spriteAlpha, out bool compEnabled, out string peerName);
                bool safe = toolPool.VerifyAllSlotsNonDamaging(out int colliders, out int bodies, out int fsms, out int damagers);
                LogVisuals(
                    $"[visuals] probe.status opacity={TeammateOpacity:0.###} toolEffects={TeammateToolEffectsEnabled} " +
                    $"tracked={TeammateOpacityManager.TrackedCount} detached={TeammateOpacityManager.TrackedDetachedSpawns} " +
                    $"remoteFound={hasRemote} peer={peerName} remoteAlpha={spriteAlpha:0.###} remoteCompEnabled={compEnabled} " +
                    $"sent={client.SentCount} skippedSsmp={client.SkippedSsmpCount} recv={client.ReceivedCount} " +
                    $"serverRelayed={server?.RelayedCount ?? 0} poolSize={toolPool.PoolSize} active={toolPool.ActiveCount} " +
                    $"spawned={toolPool.TotalSpawned} culled={toolPool.TotalCulled} lastTool={toolPool.LastToolName} " +
                    $"lastAlpha={toolPool.LastSpawnedAlpha:0.###} nonDamaging={safe} colliders={colliders} bodies={bodies} fsms={fsms} damagers={damagers}");
                break;
            }
            case "opacity":
            {
                if (args.Length >= 3 && ToolEffectRules.TryParseOpacityInput(args[2], out float val))
                {
                    SetTeammateOpacity(val);
                    LogVisuals($"[visuals] probe.opacity value={TeammateOpacity:0.###}");
                }
                break;
            }
            case "tools":
            {
                if (args.Length >= 3 && bool.TryParse(args[2], out bool flag))
                {
                    SetTeammateToolEffects(flag);
                    LogVisuals($"[visuals] probe.tools enabled={TeammateToolEffectsEnabled}");
                }
                break;
            }
            case "emit":
            {
                if (args.Length >= 3)
                {
                    // Allow underscores for space-containing tool names in chat args (e.g. Curve_Claws)
                    string toolName = args[2].Replace('_', ' ');
                    bool poison = args.Length >= 4 && string.Equals(args[3], "poison", StringComparison.OrdinalIgnoreCase);
                    bool emitted = client.TryEmitToolCue(toolName, forcePoison: poison);
                    LogVisuals($"[visuals] probe.emit tool={toolName} poison={poison} emitted={emitted} sent={client.SentCount} skippedSsmp={client.SkippedSsmpCount}");
                }
                break;
            }
            case "clear":
            {
                toolPool.ClearActive();
                LogVisuals($"[visuals] probe.clear active={toolPool.ActiveCount}");
                break;
            }
        }
    }

    private void LogVisuals(string message)
    {
        Logger.LogInfo($"{TestRuntime.LogPrefix()} {message}");
        ProbePlugin.Instance?.RecordExternalLog("visuals", message);
    }

    private sealed class OpacityCommand : IClientCommand
    {
        private readonly VisualsPlugin owner;
        private readonly IClientApi api;
        public string Trigger => "/scopacity";
        public string[] Aliases => new[] { "/sctransparency" };
        internal OpacityCommand(VisualsPlugin owner, IClientApi api) { this.owner = owner; this.api = api; }
        public void Execute(string[] arguments) => owner.HandleOpacityCommand(arguments, api);
    }

    private sealed class ToolEffectsCommand : IClientCommand
    {
        private readonly VisualsPlugin owner;
        private readonly IClientApi api;
        public string Trigger => "/sctools";
        public string[] Aliases => Array.Empty<string>();
        internal ToolEffectsCommand(VisualsPlugin owner, IClientApi api) { this.owner = owner; this.api = api; }
        public void Execute(string[] arguments) => owner.HandleToolEffectsCommand(arguments, api);
    }

    private sealed class VisualProbeCommand : IClientCommand
    {
        private readonly VisualsPlugin owner;
        public string Trigger => "/scvisualprobe";
        public string[] Aliases => Array.Empty<string>();
        internal VisualProbeCommand(VisualsPlugin owner) { this.owner = owner; }
        public void Execute(string[] arguments) => owner.HandleProbeCommand(arguments);
    }
}
#endif

#if WITH_SSMP
// Standalone BepInEx plugin entry for SilkConnect Flexible Targeting (default ON, more agile than HC v0.3.3).
// Registers dedicated SSMP ServerAddon/ClientAddon ("SilkConnectTargeting") and installs Silksong AI
// target-read hooks, AlertRange/LineOfSight multi-player perception, and Hit-Aggro Pull.

using System;
using BepInEx;
using BepInEx.Configuration;
using SSMP.Api.Client;
using SSMP.Api.Command.Client;
using SSMP.Api.Server;
using UnityEngine;

namespace SilkConnect.Targeting;

[BepInPlugin("org.silkconnect.targeting", "SilkConnect Targeting", PluginVersion.Current)]
[BepInDependency("ssmp")]
public sealed class TargetingPlugin : BaseUnityPlugin
{
    internal static TargetingPlugin? Instance { get; private set; }
    internal static TargetingServer? Server { get; private set; }
    internal static TargetingClient? Client { get; private set; }

    private ConfigEntry<bool>? flexibleTargetingConfig;
    private bool commandsRegistered;

    internal bool ConfiguredFlexibleTargeting => flexibleTargetingConfig?.Value ?? true;
    internal TargetingSettings ConfiguredSettings => new(ConfiguredFlexibleTargeting);

    private void Awake()
    {
        Instance = this;

        flexibleTargetingConfig = Config.Bind("Targeting", "FlexibleTargeting", true,
            "Host room rule (default ON). Enables agile multi-player targeting for Bosses and ordinary enemies (closer-target switching, melee close-snap, hit-aggro pull, and multi-player AlertRange perception).");

        Server = new TargetingServer(LogTargeting, () => ConfiguredSettings);
        Client = new TargetingClient(LogTargeting, this);
        ServerAddon.RegisterAddon(Server);
        ClientAddon.RegisterAddon(Client);

        TargetingRuntime.Install(LogTargeting);

        LogTargeting($"[targeting] ready flexible={ConfiguredFlexibleTargeting} hooked={TargetingRuntime.HookedActionCount} skipped={TargetingRuntime.SkippedActionCount}");
    }

    private void Update()
    {
        Server?.Tick();
        Client?.Tick();
    }

    private void OnDestroy()
    {
        TargetingRuntime.Uninstall();
        if (ReferenceEquals(Instance, this)) Instance = null;
    }

    internal void SetFlexibleTargeting(bool enabled)
    {
        if (flexibleTargetingConfig == null) return;
        flexibleTargetingConfig.Value = enabled;
        Config.Save();
    }

    internal void RegisterClientCommands(IClientApi api)
    {
        if (commandsRegistered) return;
        commandsRegistered = true;
        api.CommandManager.RegisterCommand(new TargetingStatusCommand(api));
        if (TestRuntime.IsRoomTest)
        {
            api.CommandManager.RegisterCommand(new TargetingProbeCommand(this));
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
                var active = Client?.ActiveSettings ?? TargetingSettings.Default;
                ushort localPid = 0;
                Room.RoomPlugin.Client?.TryGetLocalParticipant(out localPid, out _);
                LogTargeting(
                    $"[targeting] probe.status connected={Client?.IsConnected == true} hasRoom={Client?.HasRoomSettings == true} " +
                    $"localPlayer={localPid} flexible={active.FlexibleTargeting} hooked={TargetingRuntime.HookedActionCount} skipped={TargetingRuntime.SkippedActionCount} " +
                    $"switches={TargetingRuntime.TotalTargetSwitches} aggro={TargetingRuntime.TotalAggroSwitches} closeSnap={TargetingRuntime.TotalCloseSnapSwitches} " +
                    $"redirects={TargetingRuntime.TotalActionRedirects} remoteRedirects={TargetingRuntime.TotalRemoteRedirects} candidates={TargetingRuntime.LastCandidateCount} " +
                    $"alertRemote={TargetingRuntime.TotalAlertRangeRemoteHits} unalertResets={TargetingRuntime.TotalUnalertRemoteResets} " +
                    $"losRedirects={TargetingRuntime.TotalLineOfSightRedirects} losPatches={TargetingRuntime.LineOfSightTranspilerPatches} " +
                    $"inherited={TargetingRuntime.TotalSpawnInheritances} " +
                    $"lastTarget={TargetingRuntime.LastTargetPlayerId} lastReason={TargetingRuntime.LastSwitchReason} lastEntity=\"{TargetingRuntime.LastEntityName}\" " +
                    $"tracked=\"{TargetingRuntime.DescribeTrackedEntities()}\"");
                break;
            }
            case "set":
            {
                // /sctargetingprobe set <flexible|vanilla>
                bool flex = args.Length < 3 ||
                            string.Equals(args[2], "flexible", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(args[2], "on", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(args[2], "true", StringComparison.OrdinalIgnoreCase);
                var settings = new TargetingSettings(flex);
                TargetingRuntime.ResetAll();
                Server?.ApplyTestSettings(settings);
                LogTargeting($"[targeting] probe.set flexible={settings.FlexibleTargeting}");
                break;
            }
            case "eval":
            {
                // /sctargetingprobe eval <decision:true|false> <objectName...>  (or legacy: <needle> [decision])
                bool decision = false;
                string needle = "";
                if (args.Length >= 3 && (string.Equals(args[2], "true", StringComparison.OrdinalIgnoreCase) || string.Equals(args[2], "false", StringComparison.OrdinalIgnoreCase)))
                {
                    decision = string.Equals(args[2], "true", StringComparison.OrdinalIgnoreCase);
                    needle = args.Length >= 4 ? string.Join(" ", args, 3, args.Length - 3) : "";
                }
                else if (args.Length >= 3)
                {
                    int end = args.Length;
                    if (args.Length >= 4 && (string.Equals(args[^1], "true", StringComparison.OrdinalIgnoreCase) || string.Equals(args[^1], "false", StringComparison.OrdinalIgnoreCase)))
                    {
                        decision = string.Equals(args[^1], "true", StringComparison.OrdinalIgnoreCase);
                        end = args.Length - 1;
                    }
                    needle = string.Join(" ", args, 2, end - 2);
                }
                HealthManager? found = null;
                foreach (var hm in UnityEngine.Object.FindObjectsByType<HealthManager>(FindObjectsSortMode.None))
                {
                    if (hm == null || hm.isDead || !hm.gameObject.activeInHierarchy) continue;
                    if (string.IsNullOrEmpty(needle) || string.Equals(hm.gameObject.name, needle, StringComparison.OrdinalIgnoreCase))
                    {
                        found = hm;
                        break;
                    }
                }
                if (found == null && !string.IsNullOrEmpty(needle))
                {
                    foreach (var hm in UnityEngine.Object.FindObjectsByType<HealthManager>(FindObjectsSortMode.None))
                    {
                        if (hm == null || hm.isDead || !hm.gameObject.activeInHierarchy) continue;
                        if (hm.gameObject.name.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            found = hm;
                            break;
                        }
                    }
                }
                if (found == null)
                {
                    LogTargeting($"[targeting] probe.eval found=False needle=\"{needle}\"");
                }
                else
                {
                    int chosen = TargetingRuntime.ResolveDebugTargetFor(found.gameObject, decision, out var reason, out bool isBoss);
                    LogTargeting($"[targeting] probe.eval found=True name=\"{found.gameObject.name}\" isBoss={isBoss} decision={decision} target={chosen} reason={reason}");
                }
                break;
            }
            case "inspect":
            {
                // /sctargetingprobe inspect <objectName...>
                string needle = args.Length >= 3 ? string.Join(" ", args, 2, args.Length - 2) : "";
                GameObject? foundObj = null;
                foreach (var hm in UnityEngine.Object.FindObjectsByType<HealthManager>(FindObjectsSortMode.None))
                {
                    if (hm == null || !hm.gameObject.activeInHierarchy) continue;
                    if (string.IsNullOrEmpty(needle) || string.Equals(hm.gameObject.name, needle, StringComparison.OrdinalIgnoreCase))
                    {
                        foundObj = hm.gameObject;
                        break;
                    }
                }
                if (foundObj == null && !string.IsNullOrEmpty(needle))
                {
                    foreach (var hm in UnityEngine.Object.FindObjectsByType<HealthManager>(FindObjectsSortMode.None))
                    {
                        if (hm == null || !hm.gameObject.activeInHierarchy) continue;
                        if (hm.gameObject.name.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            foundObj = hm.gameObject;
                            break;
                        }
                    }
                }
                if (foundObj == null && !string.IsNullOrEmpty(needle))
                {
                    foreach (var range in UnityEngine.Object.FindObjectsByType<AlertRange>(FindObjectsSortMode.None))
                    {
                        if (range == null || !range.gameObject.activeInHierarchy) continue;
                        var candidate = range.transform.parent != null ? range.transform.parent.gameObject : range.gameObject;
                        if (candidate.name.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            foundObj = candidate;
                            break;
                        }
                    }
                }
                if (foundObj == null)
                {
                    LogTargeting($"[targeting] probe.inspect found=False needle=\"{needle}\"");
                }
                else
                {
                    string detail = TargetingRuntime.DescribePerceptionForTest(foundObj);
                    LogTargeting($"[targeting] probe.inspect found=True name=\"{foundObj.name}\" {detail}");
                }
                break;
            }
            case "coverage":
            {
                LogTargeting($"[targeting] probe.coverage hooked={TargetingRuntime.HookedActionCount} skipped={TargetingRuntime.SkippedActionCount} skippedList=\"{string.Join(",", TargetingRuntime.SkippedActions)}\"");
                break;
            }
            case "reset":
                TargetingRuntime.ResetAll();
                LogTargeting("[targeting] probe.reset ok=True");
                break;
        }
    }

    private void LogTargeting(string message)
    {
        Logger.LogInfo($"{TestRuntime.LogPrefix()} {message}");
        ProbePlugin.Instance?.RecordExternalLog("targeting", message);
    }

    private sealed class TargetingStatusCommand : IClientCommand
    {
        private readonly IClientApi api;
        public string Trigger => "/sctargeting";
        public string[] Aliases => Array.Empty<string>();
        internal TargetingStatusCommand(IClientApi api) => this.api = api;
        public void Execute(string[] arguments)
        {
            var c = Client;
            if (c == null || !c.HasRoomSettings)
            {
                api.UiManager.ChatBox.AddMessage("SilkConnect: 当前未连接房间；索敌模式可在开房前于模组配置（F8）中调整（默认灵活）。");
                return;
            }
            string mode = c.ActiveSettings.FlexibleTargeting ? "灵活（默认）" : "原版";
            api.UiManager.ChatBox.AddMessage(
                $"SilkConnect 索敌模式：{mode} · 已挂接 {TargetingRuntime.HookedActionCount} 项 AI 入口 · 本场切换 {TargetingRuntime.TotalTargetSwitches} 次（仇恨拉扯 {TargetingRuntime.TotalAggroSwitches}）");
        }
    }

    private sealed class TargetingProbeCommand : IClientCommand
    {
        private readonly TargetingPlugin owner;
        public string Trigger => "/sctargetingprobe";
        public string[] Aliases => Array.Empty<string>();
        internal TargetingProbeCommand(TargetingPlugin owner) => this.owner = owner;
        public void Execute(string[] arguments) => owner.HandleProbeCommand(arguments);
    }
}
#endif

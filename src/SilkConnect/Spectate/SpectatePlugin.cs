#if WITH_SSMP
// Standalone BepInEx plugin entry for SilkConnect Voluntary Spectating (/watch <player> & /unwatch).
// Registers dedicated SSMP ServerAddon/ClientAddon ("SilkConnectSpectate"), chat commands, and runtime hooks.

using System;
using System.Globalization;
using System.Linq;
using BepInEx;
using GlobalEnums;
using SilkConnect.Scaling;
using SilkConnect.Targeting;
using SSMP.Api.Client;
using SSMP.Api.Command.Client;
using SSMP.Api.Server;
using UnityEngine;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace SilkConnect.Spectate;

[BepInPlugin("org.silkconnect.spectate", "SilkConnect Spectate", PluginVersion.Current)]
[BepInDependency("ssmp")]
public sealed class SpectatePlugin : BaseUnityPlugin
{
    internal static SpectatePlugin? Instance { get; private set; }
    internal static SpectateServer? Server { get; private set; }
    internal static SpectateClient? Client { get; private set; }
    internal static SpectateRuntime? Runtime { get; private set; }

    private bool commandsRegistered;

    private void Awake()
    {
        Instance = this;

        Server = new SpectateServer(LogSpectate);
        Client = new SpectateClient(LogSpectate, this);
        Runtime = new SpectateRuntime(this, () => Client, LogSpectate);
        Runtime.Install();
        Runtime.BindClientEvents(Client);

        ServerAddon.RegisterAddon(Server);
        ClientAddon.RegisterAddon(Client);

        LogSpectate("[spectate] ready commands=/watch,/unwatch");
    }

    private void Update()
    {
        Server?.Tick();
        Client?.Tick();
        Runtime?.Tick();
    }

    private void OnGUI()
    {
        Runtime?.DrawHud();
    }

    private void OnDestroy()
    {
        Runtime?.Uninstall();
        if (ReferenceEquals(Instance, this)) Instance = null;
    }

    internal void RegisterClientCommands(IClientApi api)
    {
        if (commandsRegistered) return;
        commandsRegistered = true;
        api.CommandManager.RegisterCommand(new WatchCommand(this));
        api.CommandManager.RegisterCommand(new UnwatchCommand(this));
        if (TestRuntime.IsRoomTest)
        {
            api.CommandManager.RegisterCommand(new WatchProbeCommand(this));
        }
    }

    private void HandleProbeCommand(string[] args)
    {
        if (!TestRuntime.IsRoomTest || Runtime == null) return;
        string sub = args.Length >= 2 ? args[1].ToLowerInvariant() : "status";
        switch (sub)
        {
            case "status":
            {
                var hero = HeroController.UnsafeInstance;
                var pd = PlayerData.instance;
                var cam = GameCameras.instance != null ? GameCameras.instance.cameraController : null;
                var rb = hero != null ? hero.GetComponent<Rigidbody2D>() : null;
                bool heroRenderersHidden = hero != null && hero.GetComponentsInChildren<Renderer>(true)
                    .Any(r => r != null && r.forceRenderingOff);
                int activePlayersBoss = 0;
                double multBoss = DynamicHealthRuntime.CurrentMultiplier(EnemyScalingKind.Boss, out activePlayersBoss);
                int activePlayersOrd = 0;
                double multOrd = DynamicHealthRuntime.CurrentMultiplier(EnemyScalingKind.Ordinary, out activePlayersOrd);
                var anchor = SpectateRuntime.CurrentSavedAnchor;
                string camPos = cam != null
                    ? string.Format(CultureInfo.InvariantCulture, "{0:F2},{1:F2}", cam.transform.position.x, cam.transform.position.y)
                    : "none";
                string heroPos = hero != null
                    ? string.Format(CultureInfo.InvariantCulture, "{0:F2},{1:F2}", hero.transform.position.x, hero.transform.position.y)
                    : "none";
                string observingPeers = Client != null
                    ? string.Join(",", Client.PeerStates.Values.Where(v => v.Observing).Select(v => v.PlayerId))
                    : "";

                LogSpectate(
                    $"[spectate] probe.status phase={SpectateRuntime.CurrentPhase} observing={SpectateRuntime.IsObserving} " +
                    $"targetId={(SpectateRuntime.CurrentTargetId.HasValue ? SpectateRuntime.CurrentTargetId.Value.ToString(CultureInfo.InvariantCulture) : "none")} targetName=\"{SpectateRuntime.CurrentTargetName}\" " +
                    $"lastStatus=\"{SpectateRuntime.LastStatus}\" scene={UnitySceneManager.GetActiveScene().name} " +
                    $"respawnScene={pd?.respawnScene ?? ""} respawnMarker=\"{pd?.respawnMarkerName ?? ""}\" respawnType={pd?.respawnType ?? -1} " +
                    $"anchorScene={anchor?.EffectiveScene ?? ""} anchorMarker=\"{anchor?.EffectiveMarker ?? ""}\" " +
                    $"rosaries={pd?.geo ?? -1} hp={pd?.health ?? -1} canInput={hero?.CanInput() == true} heroInPos={hero?.isHeroInPosition == true} " +
                    $"boxInactive={HeroBox.Inactive} bodySim={rb == null || rb.simulated} hiddenLocal={heroRenderersHidden} " +
                    $"hiddenRemoteCount={SpectateRuntime.HiddenRemoteObserverCount} observingPeers=\"{observingPeers}\" " +
                    $"camMode={cam?.mode.ToString() ?? "none"} camPos={camPos} heroPos={heroPos} " +
                    $"bossPlayers={activePlayersBoss} bossMult={multBoss.ToString("F2", CultureInfo.InvariantCulture)} " +
                    $"ordPlayers={activePlayersOrd} ordMult={multOrd.ToString("F2", CultureInfo.InvariantCulture)} " +
                    $"targetingCandidates={TargetingRuntime.LastCandidateCount}");
                break;
            }
            case "damage":
            {
                // Verify observer takes zero damage when hit during spectating.
                var hero = HeroController.UnsafeInstance;
                int beforeHp = PlayerData.instance?.health ?? -1;
                if (hero != null)
                {
                    hero.TakeDamage(hero.gameObject, GlobalEnums.CollisionSide.left, 1, GlobalEnums.HazardType.ENEMY, DamagePropertyFlags.None);
                }
                int afterHp = PlayerData.instance?.health ?? -1;
                LogSpectate($"[spectate] probe.damage beforeHp={beforeHp} afterHp={afterHp} blocked={beforeHp == afterHp} phase={SpectateRuntime.CurrentPhase}");
                break;
            }
            case "watch":
            {
                var forwarded = new string[Math.Max(1, args.Length - 1)];
                forwarded[0] = "/watch";
                for (int i = 2; i < args.Length; i++) forwarded[i - 1] = args[i];
                Runtime.HandleWatchCommand(forwarded);
                break;
            }
            case "unwatch":
            {
                Runtime.HandleUnwatchCommand();
                break;
            }
        }
    }

    private void LogSpectate(string message)
    {
        Logger.LogInfo($"{TestRuntime.LogPrefix()} {message}");
        ProbePlugin.Instance?.RecordExternalLog("spectate", message);
    }

    private sealed class WatchCommand : IClientCommand
    {
        private readonly SpectatePlugin plugin;
        internal WatchCommand(SpectatePlugin plugin) => this.plugin = plugin;
        public string Trigger => "/watch";
        public string[] Aliases => new[] { "/spectate", "/obs" };
        public void Execute(string[] arguments) => Runtime?.HandleWatchCommand(arguments);
    }

    private sealed class UnwatchCommand : IClientCommand
    {
        private readonly SpectatePlugin plugin;
        internal UnwatchCommand(SpectatePlugin plugin) => this.plugin = plugin;
        public string Trigger => "/unwatch";
        public string[] Aliases => new[] { "/unspectate", "/stopwatch" };
        public void Execute(string[] arguments) => Runtime?.HandleUnwatchCommand();
    }

    private sealed class WatchProbeCommand : IClientCommand
    {
        private readonly SpectatePlugin plugin;
        internal WatchProbeCommand(SpectatePlugin plugin) => this.plugin = plugin;
        public string Trigger => "/scwatchprobe";
        public string[] Aliases => Array.Empty<string>();
        public void Execute(string[] arguments) => plugin.HandleProbeCommand(arguments);
    }
}
#endif

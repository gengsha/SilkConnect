#if WITH_SSMP
// Standalone BepInEx plugin entry for SilkConnect.Rescue.
// Registers its own SSMP ClientAddon/ServerAddon ("SilkConnectRescue") so death/rescue/revive/wipe
// runs with HC v0.3.3 defaults completely decoupled from SilkConnect.Room & SilkConnect.Combat.

using System;
using System.Globalization;
using BepInEx;
using BepInEx.Configuration;
using SSMP.Api.Client;
using SSMP.Api.Server;
using UnityEngine;

namespace SilkConnect.Rescue;

[BepInPlugin("org.silkconnect.rescue", "SilkConnect Rescue", "0.1.0")]
[BepInDependency("ssmp")]
public sealed class RescuePlugin : BaseUnityPlugin
{
    internal static RescuePlugin? Instance { get; private set; }
    internal static RescueClient? Client { get; private set; }
    internal static RescueServer? Server { get; private set; }

    private ConfigEntry<bool>? rescueEnabled;
    private ConfigEntry<int>? rescueLimit;
    private ConfigEntry<bool>? bossVictoryRescue;
    private ConfigEntry<bool>? deathSpectate;
    private ConfigEntry<bool>? entryInvulnerability;
    private ConfigEntry<KeyCode>? abandonKey;

    internal int ConfiguredRescueLimit => rescueLimit?.Value ?? 0;
    internal bool ConfiguredDeathSpectate => deathSpectate?.Value ?? false;

    private void Awake()
    {
        Instance = this;
        rescueEnabled = Config.Bind("Rescue", "Enabled", true,
            "Turn lethal multiplayer deaths into a rescuable silk cocoon instead of immediate bench return.");
        rescueLimit = Config.Bind("Rescue", "Limit", 0,
            "Max rescues per player before resting at a bench (0 = unlimited; presets: 0, 1, 2, 3, 5, 10). Switching from 0 to a finite limit auto-enables DeathSpectate by default.");
        bossVictoryRescue = Config.Bind("Rescue", "BossVictoryRescue", true,
            "Automatically revive downed participants beside a living teammate at 1 mask when a Boss dies or a Boss encounter is won.");
        deathSpectate = Config.Bind("Rescue", "DeathSpectate", false,
            "Allow spectating surviving teammates (in Boss fights or same-room exploration) after rescue exhaustion or abandoning rescue; teammate bench rest revives exhaustion-spectating players in place.");
        entryInvulnerability = Config.Bind("Rescue", "EntryInvulnerability", true,
            "Grant 1.5s enemy-damage protection after native scene entry, control restoration, and sync complete.");
        abandonKey = Config.Bind("Rescue", "AbandonKey", KeyCode.F6,
            "Key to abandon rescue (or exit death spectating) and return to your personal bench.");

        Server = new RescueServer(LogRescue, ReadHostSettings);
        Client = new RescueClient(LogRescue, this, () => abandonKey?.Value ?? KeyCode.F6, () => Server);
        ClientAddon.RegisterAddon(Client);
        ServerAddon.RegisterAddon(Server);
    }

    internal void SetRescueLimit(int newLimit)
    {
        if (rescueLimit == null) return;
        int prev = rescueLimit.Value;
        int next = RescueSettings.NormalizeLimit(newLimit);
        rescueLimit.Value = next;
        if (deathSpectate != null)
        {
            bool linked = RescueSettings.ComputeLinkedDeathSpectate(prev, next, deathSpectate.Value);
            if (linked != deathSpectate.Value)
            {
                deathSpectate.Value = linked;
                LogRescue($"[rescue] config.linkedDeathSpectate limit={prev}->{next} deathSpectate={linked}");
            }
        }
        Config.Save();
    }

    internal void SetDeathSpectate(bool enabled)
    {
        if (deathSpectate == null) return;
        deathSpectate.Value = enabled;
        Config.Save();
    }

    private RescueSettings ReadHostSettings()
    {
        bool enabled = rescueEnabled?.Value ?? true;
        int limit = rescueLimit?.Value ?? 0;
        bool boss = bossVictoryRescue?.Value ?? true;
        bool spectate = deathSpectate?.Value ?? false;
        bool entry = entryInvulnerability?.Value ?? true;

        if (TestRuntime.IsRoomTest)
        {
            if (TestRuntime.HasArgument("--silkconnect-rescue-disabled")) enabled = false;
            if (TestRuntime.GetArgumentValue("--silkconnect-rescue-limit") is { } limitArg &&
                int.TryParse(limitArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLimit))
                limit = parsedLimit;
            if (TestRuntime.HasArgument("--silkconnect-rescue-spectate")) spectate = true;
            if (TestRuntime.HasArgument("--silkconnect-rescue-no-boss")) boss = false;
            if (TestRuntime.HasArgument("--silkconnect-rescue-no-entry")) entry = false;
        }

        return new RescueSettings(enabled, limit, boss, spectate, entry);
    }

    private void Update()
    {
        Server?.Tick();
        Client?.Tick();
    }

    private void OnDestroy() => Client?.UnhookSceneEvents();

    private void LateUpdate()
    {
        Client?.LateTick();
    }

    private void OnGUI()
    {
        Client?.HandleGui(Event.current);
    }

    private void LogRescue(string message)
    {
        Logger.LogInfo($"{TestRuntime.LogPrefix()} {message}");
        ProbePlugin.Instance?.RecordExternalLog("rescue", message);
    }
}
#endif

using System;
using System.Linq;
using BepInEx;
using HarmonyLib;
using InControl;

namespace SilkConnect;

[BepInPlugin("org.silkconnect.testharness", "SilkConnect TestHarness", "0.1.0")]
[BepInDependency("org.silkconnect.probe")]
[BepInDependency("org.silkconnect.room", BepInDependency.DependencyFlags.SoftDependency)]
public sealed class TestHarnessPlugin : BaseUnityPlugin, ITestHarnessHost
{
    private DebugWarp? debugWarp;
    private const string KeyboardOnlyEnvironment = "SILKCONNECT_ROOM_TEST_KEYBOARD_ONLY";

    private void Awake()
    {
        if (TestRuntime.IsRoomTest && Environment.GetEnvironmentVariable(KeyboardOnlyEnvironment) == "1")
        {
            // Automated runs have no controller operator. Filter at discovery
            // so a drifting device cannot steer the title menu or the player.
            var harmony = new Harmony("org.silkconnect.testharness.keyboard-only");
            harmony.Patch(AccessTools.Method(typeof(InputManager), nameof(InputManager.AttachDevice)),
                prefix: new HarmonyMethod(typeof(TestHarnessPlugin), nameof(AllowInputDevice)));
            if (InputManager.IsSetup)
                foreach (var device in InputManager.Devices.Where(device => !AllowInputDevice(device)).ToArray())
                    InputManager.DetachDevice(device);
            Logger.LogInfo("RoomTest keyboard-only input enabled.");
        }
#if WITH_SSMP
        TestRuntime.RegisterClientReady(log => Room.RoomSmokeDriver.ObserveChat(log));
#endif
        TestRuntime.RegisterHarness(this);
    }

    private static bool AllowInputDevice(InputDevice __0) => __0.DeviceClass is InputDeviceClass.Keyboard or InputDeviceClass.Mouse;

    public void Initialize(string run, Func<string, string, string> emit)
    {
        debugWarp = DebugWarp.TryEnable(run, emit);
    }

    public void TickFrame(GameManager? manager, HeroController? hero, int? slot, int visit, string scene, bool ready)
    {
        debugWarp?.Tick(manager, hero, slot, visit, scene, ready);
    }

    public void LateUpdateFrame(int visit, string scene, int? slot)
    {
        debugWarp?.ObserveAbilityProbe(visit, scene, slot);
#if WITH_SSMP
        debugWarp?.RecordMotion();
#endif
    }

    public void Stop()
    {
        debugWarp?.Shutdown();
    }
}

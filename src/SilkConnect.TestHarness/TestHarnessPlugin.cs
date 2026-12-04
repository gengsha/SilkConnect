using System;
using BepInEx;

namespace SilkConnect;

[BepInPlugin("org.silkconnect.testharness", "SilkConnect TestHarness", "0.1.0")]
[BepInDependency("org.silkconnect.probe")]
[BepInDependency("org.silkconnect.room", BepInDependency.DependencyFlags.SoftDependency)]
public sealed class TestHarnessPlugin : BaseUnityPlugin, ITestHarnessHost
{
    private DebugWarp? debugWarp;

    private void Awake()
    {
#if WITH_SSMP
        TestRuntime.RegisterClientReady(log => Room.RoomSmokeDriver.ObserveChat(log));
#endif
        TestRuntime.RegisterHarness(this);
    }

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

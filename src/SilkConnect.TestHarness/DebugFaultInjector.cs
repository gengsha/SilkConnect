using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SilkConnect;

// Generic test-mode fault injector for SaveGame failure/delay/hold and SSMP packet drop/delay/duplicate/replay.
internal sealed class DebugFaultInjector : IDisposable
{
    private static DebugFaultInjector? active;
    private readonly Harmony harmony = new("org.silkconnect.debug-fault-injector");
    private readonly Action<string, string> emit;
    private readonly object gate = new();

    private string saveMode = "none";
    private int saveDelayMs;
    private int saveIntercepted;
    private bool savePatched;
    private System.Reflection.MethodInfo? saveGameMethod;
    private readonly List<HeldSave> heldSaves = new();
    private bool bypassSavePrefix;

    private readonly List<PacketRule> packetRules = new();
    private readonly List<(float DueTime, string Channel, Action Deliver)> delayedPackets = new();
    private readonly List<(string Channel, string PacketType, Action Deliver)> capturedPackets = new();
    private int packetsIntercepted;

    internal DebugFaultInjector(Action<string, string> emit)
    {
        this.emit = emit;
        active = this;
        TestRuntime.InterceptPacket = OnPacket;
    }

    internal JObject Inject(JObject args)
    {
        string target = args.Value<string>("target") ?? throw new ArgumentException("Missing 'target' (save|network).");
        string mode = args.Value<string>("mode") ?? throw new ArgumentException("Missing 'mode'.");

        if (target == "save")
        {
            EnsureSavePatch();
            lock (gate)
            {
                if (mode == "release")
                {
                    int released = ReleaseHeldSavesLocked();
                    saveMode = "none";
                    emit("fault.saveRelease", $"released={released}");
                    return Status();
                }
                if (mode is not ("failOnce" or "failAlways" or "delayMs" or "hold" or "none"))
                    throw new ArgumentException($"Unsupported save fault mode '{mode}'.");
                saveMode = mode;
                saveDelayMs = mode == "delayMs" ? Math.Clamp(args.Value<int?>("ms") ?? 500, 10, 30000) : 0;
                emit("fault.saveInject", $"mode={saveMode} delayMs={saveDelayMs}");
            }
            return Status();
        }

        if (target == "network")
        {
            lock (gate)
            {
                if (mode == "replay")
                {
                    string? filter = args.Value<string>("channel");
                    int count = 0;
                    var toReplay = new List<(string Channel, Action Deliver)>();
                    foreach (var item in capturedPackets)
                    {
                        if (string.IsNullOrEmpty(filter) || filter == "*" || item.Channel == filter)
                            toReplay.Add((item.Channel, item.Deliver));
                    }
                    foreach (var item in toReplay)
                    {
                        delayedPackets.Add((Time.realtimeSinceStartup, item.Channel, item.Deliver));
                        count++;
                    }
                    emit("fault.netReplay", $"count={count} filter=\"{filter ?? "*"}\"");
                    return new JObject { ["replayed"] = count, ["status"] = Status() };
                }

                if (mode is not ("drop" or "delayMs" or "duplicate" or "capture"))
                    throw new ArgumentException($"Unsupported network fault mode '{mode}'.");

                string channel = args.Value<string>("channel") ?? "*";
                string? kind = args.Value<string>("kind");
                int ms = mode == "delayMs" ? Math.Clamp(args.Value<int?>("ms") ?? 250, 10, 15000) : 0;
                int remaining = args["count"]?.Value<int>() ?? -1; // -1 = unlimited
                packetRules.Add(new PacketRule(channel, mode, ms, remaining, kind));
                emit("fault.netInject", $"channel=\"{channel}\" mode={mode} ms={ms} count={remaining}");
            }
            return Status();
        }

        throw new ArgumentException($"Unknown fault target '{target}'.");
    }

    internal JObject Clear(string? target = null)
    {
        string scope = string.IsNullOrEmpty(target) ? "all" : target;
        lock (gate)
        {
            if (scope is "all" or "save")
            {
                saveMode = "none";
                saveDelayMs = 0;
                ReleaseHeldSavesLocked();
            }
            if (scope is "all" or "network")
            {
                packetRules.Clear();
                capturedPackets.Clear();
                // Flush any delayed packets immediately so connections don't stall.
                var pending = delayedPackets.ToArray();
                delayedPackets.Clear();
                foreach (var item in pending)
                {
                    try { item.Deliver(); } catch { }
                }
            }
        }
        emit("fault.clear", $"target={scope}");
        return Status();
    }

    internal JObject Status()
    {
        lock (gate)
        {
            return new JObject
            {
                ["save"] = new JObject
                {
                    ["mode"] = saveMode,
                    ["delayMs"] = saveDelayMs,
                    ["intercepted"] = saveIntercepted,
                    ["heldCount"] = heldSaves.Count
                },
                ["network"] = new JObject
                {
                    ["intercepted"] = packetsIntercepted,
                    ["delayedCount"] = delayedPackets.Count,
                    ["capturedCount"] = capturedPackets.Count,
                    ["rules"] = new JArray(packetRules.Select(r => new JObject
                    {
                        ["channel"] = r.Channel,
                        ["mode"] = r.Mode,
                        ["kind"] = r.Kind,
                        ["ms"] = r.DelayMs,
                        ["remaining"] = r.Remaining
                    }))
                }
            };
        }
    }

    internal void Tick()
    {
        float now = Time.realtimeSinceStartup;
        List<Action>? dueActions = null;
        List<HeldSave>? dueSaves = null;

        lock (gate)
        {
            for (int i = delayedPackets.Count - 1; i >= 0; i--)
            {
                if (delayedPackets[i].DueTime <= now)
                {
                    dueActions ??= new List<Action>();
                    dueActions.Add(delayedPackets[i].Deliver);
                    delayedPackets.RemoveAt(i);
                }
            }
            for (int i = heldSaves.Count - 1; i >= 0; i--)
            {
                if (heldSaves[i].DueTime is { } due && due <= now)
                {
                    dueSaves ??= new List<HeldSave>();
                    dueSaves.Add(heldSaves[i]);
                    heldSaves.RemoveAt(i);
                }
            }
        }

        if (dueActions != null)
        {
            foreach (var action in dueActions)
            {
                try { action(); } catch (Exception ex) { Debug.LogException(ex); }
            }
        }
        if (dueSaves != null)
        {
            foreach (var saved in dueSaves)
                InvokeRealSave(saved);
        }
    }

    private bool OnPacket(string channel, object packet, Action deliver)
    {
        lock (gate)
        {
            if (packetRules.Count == 0) return false;
            var rule = packetRules.FirstOrDefault(r =>
                (r.Remaining != 0) && (r.Channel == "*" || r.Channel == channel) &&
                (r.Kind == null || AccessTools.Field(packet.GetType(), "Kind")?.GetValue(packet)?.ToString() == r.Kind));
            if (rule == null) return false;

            packetsIntercepted++;
            if (rule.Remaining > 0) rule.Remaining--;

            switch (rule.Mode)
            {
                case "drop":
                    emit("fault.netDropped", $"channel=\"{channel}\" type={packet.GetType().Name}");
                    if (rule.Remaining == 0) packetRules.Remove(rule);
                    return true;
                case "delayMs":
                    delayedPackets.Add((Time.realtimeSinceStartup + rule.DelayMs / 1000f, channel, deliver));
                    if (rule.Remaining == 0) packetRules.Remove(rule);
                    return true;
                case "duplicate":
                    delayedPackets.Add((Time.realtimeSinceStartup + 0.05f, channel, deliver));
                    if (rule.Remaining == 0) packetRules.Remove(rule);
                    return false; // Deliver original now + duplicate 50ms later.
                case "capture":
                    if (capturedPackets.Count < 64)
                        capturedPackets.Add((channel, packet.GetType().Name, deliver));
                    if (rule.Remaining == 0) packetRules.Remove(rule);
                    return false; // Capture a replayable closure and still let the original flow.
            }
        }
        return false;
    }

    private void EnsureSavePatch()
    {
        if (savePatched) return;
        var method = AccessTools.Method(typeof(GameManager), nameof(GameManager.SaveGame),
            new[] { typeof(int), typeof(Action<bool>), typeof(bool), typeof(AutoSaveName) });
        if (method == null) throw new MissingMethodException(nameof(GameManager), nameof(GameManager.SaveGame));
        saveGameMethod = method;
        harmony.Patch(method, prefix: new HarmonyMethod(typeof(DebugFaultInjector), nameof(BeforeSaveGame)));
        savePatched = true;
    }

    private static bool BeforeSaveGame(GameManager __instance, int saveSlot, Action<bool>? ogCallback,
        bool withAutoSave, AutoSaveName autoSaveName)
    {
        if (active is not { } injector || injector.bypassSavePrefix) return true;
        string mode;
        int delayMs;
        lock (injector.gate)
        {
            mode = injector.saveMode;
            if (mode == "none") return true;
            delayMs = injector.saveDelayMs;
            injector.saveIntercepted++;
            if (mode == "failOnce") injector.saveMode = "none";
            if (mode == "hold")
            {
                injector.heldSaves.Add(new HeldSave(__instance, saveSlot, ogCallback, withAutoSave, autoSaveName, null));
                injector.emit("fault.saveHeld", $"slot={saveSlot} held={injector.heldSaves.Count}");
                return false;
            }
            if (mode == "delayMs")
            {
                injector.heldSaves.Add(new HeldSave(__instance, saveSlot, ogCallback, withAutoSave, autoSaveName,
                    Time.realtimeSinceStartup + delayMs / 1000f));
                injector.emit("fault.saveDelayed", $"slot={saveSlot} delayMs={delayMs}");
                return false;
            }
        }
        if (mode is "failOnce" or "failAlways")
        {
            injector.emit("fault.saveFailed", $"slot={saveSlot} mode={mode}");
            ogCallback?.Invoke(false);
            return false;
        }
        return true;
    }

    private int ReleaseHeldSavesLocked()
    {
        if (heldSaves.Count == 0) return 0;
        var pending = heldSaves.ToArray();
        heldSaves.Clear();
        foreach (var saved in pending)
            InvokeRealSave(saved);
        return pending.Length;
    }

    private void InvokeRealSave(HeldSave saved)
    {
        if (saved.Manager == null || saveGameMethod == null) return;
        bypassSavePrefix = true;
        try
        {
            saveGameMethod.Invoke(saved.Manager, new object?[] { saved.Slot, saved.Callback, saved.WithAutoSave, saved.AutoSaveName });
        }
        finally
        {
            bypassSavePrefix = false;
        }
    }

    public void Dispose()
    {
        Clear("all");
        if (ReferenceEquals(TestRuntime.InterceptPacket, (Func<string, object, Action, bool>)OnPacket))
            TestRuntime.InterceptPacket = null;
        if (ReferenceEquals(active, this)) active = null;
        harmony.UnpatchSelf();
    }

    private sealed class PacketRule
    {
        internal readonly string Channel, Mode;
        internal readonly string? Kind;
        internal readonly int DelayMs;
        internal int Remaining;
        internal PacketRule(string channel, string mode, int delayMs, int remaining, string? kind) =>
            (Channel, Mode, DelayMs, Remaining, Kind) = (channel, mode, delayMs, remaining, kind);
    }

    private sealed class HeldSave
    {
        internal readonly GameManager Manager;
        internal readonly int Slot;
        internal readonly Action<bool>? Callback;
        internal readonly bool WithAutoSave;
        internal readonly AutoSaveName AutoSaveName;
        internal readonly float? DueTime;
        internal HeldSave(GameManager manager, int slot, Action<bool>? callback, bool withAutoSave,
            AutoSaveName autoSaveName, float? dueTime) =>
            (Manager, Slot, Callback, WithAutoSave, AutoSaveName, DueTime) =
            (manager, slot, callback, withAutoSave, autoSaveName, dueTime);
    }
}

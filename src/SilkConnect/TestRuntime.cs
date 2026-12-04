using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SilkConnect;

internal interface ITestHarnessHost
{
    void Initialize(string run, Func<string, string, string> emit);
    void TickFrame(GameManager? manager, HeroController? hero, int? slot, int visit, string scene, bool ready);
    void LateUpdateFrame(int visit, string scene, int? slot);
    void Stop();
}

internal static class TestRuntime
{
    private static readonly object EventLock = new();
    private static StreamWriter? eventWriter;
    private static string activeRun = "";
    private static Func<string, string, string>? emitProbe;
    private static ITestHarnessHost? harness;
    private static bool initializedHarness;

    private static readonly string[] arguments = Environment.GetCommandLineArgs();
    internal static readonly bool IsRoomTest = HasArgument("--silkconnect-room-test");
    internal static bool IsSilent => HasArgument("--silkconnect-silent");
    internal static bool IsDebugWarp => HasArgument("--silkconnect-debug-warp");

    private static Action<Action<string>>? onClientReady;
    private static Action<string>? clientReadyLog;

    internal static void NotifyClientReady(Action<string> log)
    {
        clientReadyLog = log;
        onClientReady?.Invoke(log);
    }

    internal static void RegisterClientReady(Action<Action<string>> handler)
    {
        onClientReady = handler;
        if (clientReadyLog != null)
            handler(clientReadyLog);
    }

    /// <summary>
    /// Optional packet fault hook installed only by SilkConnect.TestHarness.
    /// Parameters: (directionAndKind, packet, deliverAction) -> returns true if intercepted/handled.
    /// </summary>
    internal static Func<string, object, Action, bool>? InterceptPacket { get; set; }

    internal static bool HasArgument(string argument) =>
        arguments.Contains(argument, StringComparer.Ordinal);

    internal static string? GetArgumentValue(string argument)
    {
        var args = arguments;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], argument, StringComparison.Ordinal))
                return args[i + 1];
        }
        return null;
    }

    internal static string UtcStamp() =>
        DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    internal static string MonoSeconds() =>
        Time.realtimeSinceStartup.ToString("F3", CultureInfo.InvariantCulture);

    internal static string LogPrefix() => $"ts={UtcStamp()} t={MonoSeconds()}";

    internal static void OpenEventLog(string run)
    {
        activeRun = run;
        if (IsDebugWarp || IsRoomTest)
            AccelerateBepInExDiskFlush();
        string? path = GetArgumentValue("--silkconnect-event-log");
        if (string.IsNullOrWhiteSpace(path))
            return;

        lock (EventLock)
        {
            try
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                eventWriter = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SilkConnect] Could not open event log '{path}': {ex.Message}");
            }
        }
    }

    internal static void CloseEventLog()
    {
        lock (EventLock)
        {
            if (eventWriter == null) return;
            try { eventWriter.Flush(); eventWriter.Dispose(); }
            catch { }
            eventWriter = null;
        }
    }

    internal static void WriteJsonEvent(string source, string name, int seq, int visit, string scene, int? slot, string message)
    {
        if (eventWriter == null) return;
        var entry = new JObject
        {
            ["ts"] = UtcStamp(),
            ["t"] = Math.Round(Time.realtimeSinceStartup, 3),
            ["run"] = activeRun,
            ["source"] = source,
            ["event"] = name,
            ["seq"] = seq,
            ["frame"] = Time.frameCount,
            ["visit"] = visit,
            ["scene"] = scene,
            ["slot"] = slot,
            ["message"] = message
        };
        string line = entry.ToString(Formatting.None);
        lock (EventLock)
        {
            try { eventWriter?.WriteLine(line); }
            catch { }
        }
        FlushBepInExDiskLogs();
    }

    internal static void AccelerateBepInExDiskFlush()
    {
        try
        {
            foreach (var listener in BepInEx.Logging.Logger.Listeners)
            {
                if (listener is BepInEx.Logging.DiskLogListener disk)
                    disk.FlushTimer?.Change(50, 50);
            }
        }
        catch { }
    }

    internal static void FlushBepInExDiskLogs()
    {
        if (!IsDebugWarp && !IsRoomTest) return;
        try
        {
            foreach (var listener in BepInEx.Logging.Logger.Listeners)
            {
                if (listener is BepInEx.Logging.DiskLogListener disk)
                    disk.LogWriter?.Flush();
            }
        }
        catch { }
    }

    internal static void AttachProbe(string run, Func<string, string, string> emit)
    {
        activeRun = run;
        emitProbe = emit;
        if (harness != null && !initializedHarness)
        {
            initializedHarness = true;
            harness.Initialize(run, emit);
        }
    }

    internal static void RegisterHarness(ITestHarnessHost host)
    {
        harness = host;
        if (emitProbe != null && activeRun.Length > 0 && !initializedHarness)
        {
            initializedHarness = true;
            harness.Initialize(activeRun, emitProbe);
        }
    }

    internal static void TickFrame(GameManager? manager, HeroController? hero, int? slot, int visit, string scene, bool ready) =>
        harness?.TickFrame(manager, hero, slot, visit, scene, ready);

    internal static void LateUpdateFrame(int visit, string scene, int? slot) =>
        harness?.LateUpdateFrame(visit, scene, slot);

    internal static void StopHarness()
    {
        harness?.Stop();
        CloseEventLog();
    }
}

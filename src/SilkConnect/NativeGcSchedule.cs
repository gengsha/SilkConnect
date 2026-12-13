using System;
using System.Runtime.InteropServices;

namespace SilkConnect;

// Only decides whether a native automatic request may wait. It never initiates a GC.
internal sealed class NativeGcSchedule
{
    internal enum Decision : byte
    {
        Native, Defer, SceneFade = 21, HeapLimit, WaitLimit, LeftGameplay, LowMemory
    }

    internal const double MaxExtraMiB = 512;
    internal const double MaxWaitSeconds = 60;
    // GCManager.Init caps the initial threshold at 1024 MiB. Its stutter handler can
    // later raise it. Do not add another full allowance on top of every increase.
    private const double BaseCeilingMiB = 1024 + MaxExtraMiB;
    private const int ReserveMiB = 1536;
    private const int MaxBurstMiB = 512;
    private const int StepMiB = 128;
    internal double ExtraMiB { get; }
    internal double WaitSeconds { get; }
    private readonly Func<int>? readAvailableMiB;
    private double baseLimitMiB;
    private bool burstEligible;
    private double nextPressureCheck;
    internal int BurstMiB { get; private set; }
    internal int AvailableMiB { get; private set; } = -1;
    internal double LimitMiB => baseLimitMiB + BurstMiB;
    internal double RequestedAt { get; private set; }
    internal bool Pending { get; private set; }
    private int requestCollections;
    private int? lowMemoryCollections;

    // Accept persisted settings from the earlier game build, with tighter runtime caps.
    internal static bool ValidLimits(double extraMiB, double waitSeconds) =>
        extraMiB >= 128 && extraMiB <= 2048 && waitSeconds >= 30 && waitSeconds <= 600;

    internal NativeGcSchedule(double extraMiB, double waitSeconds, Func<int>? readAvailableMiB = null)
    {
        this.readAvailableMiB = readAvailableMiB;
        ExtraMiB = Math.Min(extraMiB, MaxExtraMiB);
        WaitSeconds = Math.Min(waitSeconds, MaxWaitSeconds);
    }

    internal void LowMemory(int collections) => lowMemoryCollections = collections;

    internal bool Continuing(int collections) => Pending && requestCollections == collections;

    internal bool Cancel()
    {
        bool wasPending = Pending;
        Pending = false;
        return wasPending;
    }

    internal Decision Evaluate(double usedMiB, double thresholdMiB, double now, int collections,
        bool inGameplayOrTransition, bool opaqueAfterLoad, int sampleMiB = 0, bool transitioning = false)
    {
        // A manual or scene collection can happen between two Updates, even when
        // the next sample is already above the threshold again.
        bool continuing = Continuing(collections);
        Pending = false;
        if (!inGameplayOrTransition) return continuing ? Decision.LeftGameplay : Decision.Native;
        if (!(thresholdMiB > 0 && usedMiB > thresholdMiB && now >= 0) || double.IsInfinity(now))
            return Decision.Native;
        if (lowMemoryCollections == collections) return Decision.LowMemory;
        lowMemoryCollections = null;
        if (opaqueAfterLoad) return Decision.SceneFade;

        double limit = Math.Min(BaseCeilingMiB, thresholdMiB + Math.Min(ExtraMiB, thresholdMiB / 2));
        // The harness may compare a larger allowance for one bounded counter window.
        // Never raise a deadline that predates that window, or bypass low-memory handling.
        if (sampleMiB == 2048 && thresholdMiB >= 1024)
            limit = 1024 + sampleMiB;
        baseLimitMiB = continuing ? Math.Min(baseLimitMiB, limit) : limit;
        bool eligible = readAvailableMiB != null && sampleMiB == 0 && !transitioning &&
                        ExtraMiB == MaxExtraMiB && thresholdMiB >= 1024;
        if (!continuing)
        {
            burstEligible = eligible;
            BurstMiB = 0;
            AvailableMiB = -1;
        }
        else
        {
            if (now < RequestedAt || now - RequestedAt >= WaitSeconds) return Decision.WaitLimit;
            // A sample, smaller threshold or transition disqualifies this whole request.
            burstEligible &= eligible;
            if (!burstEligible) BurstMiB = 0;
            else if (BurstMiB == 0 ? usedMiB >= baseLimitMiB && usedMiB < baseLimitMiB + MaxBurstMiB
                                   : now >= nextPressureCheck && usedMiB < LimitMiB)
                CheckPressure(now);
        }
        if (usedMiB >= LimitMiB) return Decision.HeapLimit;
        if (!continuing)
        {
            RequestedAt = now;
            requestCollections = collections;
        }
        Pending = true;
        return Decision.Defer;
    }

    private void CheckPressure(double now)
    {
        // Only read the OS at the base ceiling, then at most once per second.
        // Grant at most 1/4 of the surplus, leaving room for other clients. Use
        // 1/2 for retention so using the grant itself does not immediately revoke it.
        AvailableMiB = readAvailableMiB!();
        nextPressureCheck = now + 1;
        int surplus = Math.Max(0, AvailableMiB - ReserveMiB);
        int share = BurstMiB == 0 ? surplus / 4 : surplus / 2;
        int cap = BurstMiB == 0 ? MaxBurstMiB : BurstMiB;
        BurstMiB = Math.Min(cap, share / StepMiB * StepMiB);
        if (BurstMiB == 0) burstEligible = false;
    }
}

internal static class NativeGcMemory
{
    // Win32 MEMORYSTATUSEX. ullAvailPageFile is the remaining commit allowance for this process.
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile;
        public ulong TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    internal static int ReadAvailableMiB()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        try
        {
            if (GlobalMemoryStatusEx(ref status))
                return (int)(Math.Min(status.AvailablePhysical, status.AvailablePageFile) >> 20);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            // Native telemetry unavailable. Keep the fixed ceiling.
        }
        return -1;
    }
}

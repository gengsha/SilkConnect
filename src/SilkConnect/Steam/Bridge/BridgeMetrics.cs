#if WITH_SSMP
using System;
using System.Threading;

namespace SilkConnect.Steam.Bridge;

internal interface ISteamLinkStats
{
    bool Sample(BridgeMetrics metrics);
}

// One window per peer, owned exclusively by the bridge worker. No packet contents or Steam IDs.
internal sealed class BridgeMetrics
{
    private static int nextId;
    internal int Id { get; } = Interlocked.Increment(ref nextId);
    private readonly string role;
    private readonly ISteamLinkStats? source;
    private long start = -1, lastPump = -1, lastReceive = -1, nextSample;
    private long pumpGap, receiveGap, queueUs = -1, pendingBytes = -1;
    private int minPing = int.MaxValue, maxPing = -1, samples, failures;
    private float local = -1, remote = -1;
    private bool disabled;
    internal int Sent, Received, SendFailed, UdpFailed;

    internal BridgeMetrics(string role, ISteamLinkStats? source)
    {
        this.role = role;
        this.source = source;
    }

    internal void Observe(int ping, float localQuality, float remoteQuality, long queuedUs, long pending)
    {
        ++samples;
        if (ping >= 0)
        {
            minPing = Math.Min(minPing, ping);
            maxPing = Math.Max(maxPing, ping);
        }
        if (localQuality >= 0 && (local < 0 || localQuality < local)) local = localQuality;
        if (remoteQuality >= 0 && (remote < 0 || remoteQuality < remote)) remote = remoteQuality;
        queueUs = Math.Max(queueUs, queuedUs);
        pendingBytes = Math.Max(pendingBytes, pending);
    }

    internal void OnReceive(long now)
    {
        if (lastReceive >= 0) receiveGap = Math.Max(receiveGap, now - lastReceive);
        lastReceive = now;
        ++Received;
    }

    internal void Tick(long now)
    {
        if (start < 0) start = now;
        if (lastPump >= 0) pumpGap = Math.Max(pumpGap, now - lastPump);
        lastPump = now;
        if (now < nextSample) return;
        nextSample = now + 250;
        if (!disabled && source != null)
        {
            try { if (!source.Sample(this)) ++failures; }
            catch (Exception ex)
            {
                disabled = true;
                ++failures;
                Write($"[steam-net] peer={Id} sampling disabled: {ex.GetType().Name}");
            }
        }
        if (now - start >= 5000) Flush(now, false);
    }

    private static void Write(string line)
    {
        // Diagnostics must never abort forwarding or prevent socket cleanup.
        try { BridgeLog.Info(line); }
        catch (Exception) { }
    }

    internal void Flush(long now, bool final = true)
    {
        if (start < 0) return;
        Write(FormattableString.Invariant($"[steam-net] role={role} peer={Id} final={final} windowMs={now-start} samples={samples} sampleErrors={failures} pingMinMs={(maxPing < 0 ? -1 : minPing)} pingMaxMs={maxPing} qualityLocalMin={local:F4} qualityRemoteMin={remote:F4} queueMaxUs={queueUs} pendingMaxBytes={pendingBytes} pumpGapMaxMs={pumpGap} rxGapMaxMs={receiveGap} tx={Sent} rx={Received} steamSendFailed={SendFailed} udpSendFailed={UdpFailed}"));
        start = final ? -1 : now;
        pumpGap = receiveGap = 0;
        queueUs = pendingBytes = maxPing = -1;
        minPing = int.MaxValue;
        local = remote = -1;
        samples = failures = Sent = Received = SendFailed = UdpFailed = 0;
    }
}
#endif

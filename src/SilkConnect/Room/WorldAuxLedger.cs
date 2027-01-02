#if WITH_SSMP
using System;
using System.Collections.Generic;
using SilkConnect.Combat;

namespace SilkConnect.Room;

// Owned by RoomServer under its existing gate. The server validates the sender,
// world, source lifecycle and claimant position before changing these facts.
internal sealed class WorldAuxLedger
{
    private readonly Dictionary<Guid, WorldAuxPacket> live = new();
    private readonly Dictionary<Guid, (string Scene, bool Drop)> retired = new();
    private readonly Dictionary<Guid, (WorldAuxPacket Fact, HashSet<(string Session, int Slot)> Pending)> grants = new();
    private int liveDrops, retiredDrops;

    internal int LiveVisuals => live.Count - liveDrops;
    internal int LiveDrops => liveDrops;
    internal int RetiredCount => retired.Count;
    internal int GrantCount => grants.Count;
    internal long LiveVisualBytes { get; private set; }
    internal long VisualRefusals { get; private set; }
    internal long DropRefusals { get; private set; }

    internal bool TryPublish(WorldAuxPacket packet, string scene, string sourcePath, out WorldAuxPacket accepted)
    {
        accepted = null!;
        if (packet.Kind is not (WorldAuxKind.Spawn or WorldAuxKind.Frame or WorldAuxKind.Retire) ||
            !Guid.TryParseExact(packet.Id, "N", out var key)) return false;
        if (live.TryGetValue(key, out var prior))
        {
            if (prior.Id != packet.Id || prior.Scene != scene || prior.Source != packet.Source || prior.SourceLife != packet.SourceLife ||
                prior.Scope != packet.Scope || prior.Attempt != packet.Attempt || prior.Prefab != packet.Prefab || prior.Item != packet.Item ||
                prior.PersistentDrop != packet.PersistentDrop || prior.Persistence != packet.Persistence || prior.SemiPersistent != packet.SemiPersistent ||
                packet.Epoch < prior.Epoch || packet.Epoch == prior.Epoch && packet.Sequence <= prior.Sequence) return false;
            LiveVisualBytes -= prior.VisualBytes;
        }
        else
        {
            if (packet.Kind != WorldAuxKind.Spawn || retired.ContainsKey(key) || grants.ContainsKey(key)) return false;
            // Reserve a terminal slot on admission. Even at capacity a checkout
            // can always retire or be granted, and no committed proof is evicted.
            if (packet.IsDrop)
            {
                if (liveDrops + retiredDrops + grants.Count >= WorldAuxOrder.MaxDropIds) { DropRefusals++; return false; }
                liveDrops++;
            }
            else if (LiveVisuals >= WorldAuxOrder.MaxLiveVisuals ||
                LiveVisuals + retired.Count - retiredDrops >= WorldAuxOrder.MaxVisualIds)
            { VisualRefusals++; return false; }
        }

        accepted = packet.Copy(); accepted.Scene = scene; accepted.SourcePath = sourcePath;
        if (packet.Kind == WorldAuxKind.Retire)
        {
            live.Remove(key);
            if (packet.IsDrop) { liveDrops--; retiredDrops++; }
            retired.Add(key, (scene, packet.IsDrop));
            accepted.ClearVisual();
        }
        else
        {
            live[key] = accepted;
            LiveVisualBytes += accepted.VisualBytes;
        }
        return true;
    }

    internal bool TryGetDrop(string id, out WorldAuxPacket drop)
    {
        drop = null!;
        if (!Guid.TryParseExact(id, "N", out var key)) return false;
        if (grants.TryGetValue(key, out var grant)) drop = grant.Fact;
        else if (live.TryGetValue(key, out var active) && active.IsDrop) drop = active;
        else return false;
        return drop.Id == id;
    }

    internal bool TryGrant(WorldAuxPacket drop, HashSet<(string Session, int Slot)> audience, out WorldAuxPacket grant)
    {
        grant = null!;
        if (!drop.IsDrop || !Guid.TryParseExact(drop.Id, "N", out var key) ||
            !live.TryGetValue(key, out var current) || !ReferenceEquals(current, drop)) return false;
        grant = drop.Copy(); grant.Kind = WorldAuxKind.Grant; grant.ClearVisual();
        if (grant.Sequence < uint.MaxValue) grant.Sequence++;
        live.Remove(key); liveDrops--; LiveVisualBytes -= drop.VisualBytes;
        grants.Add(key, (grant, audience));
        return true;
    }

    // Acknowledging removes only this original recipient's pending delivery.
    // The grant itself remains a room-lifetime proof even after the last receipt.
    internal bool Acknowledge(string id, (string Session, int Slot) identity) =>
        Guid.TryParseExact(id, "N", out var key) && grants.TryGetValue(key, out var grant) &&
        grant.Fact.Id == id && grant.Pending.Remove(identity);

    internal IEnumerable<WorldAuxPacket> Replay(string scene, (string Session, int Slot) identity)
    {
        foreach (var grant in grants.Values)
            if (grant.Pending.Contains(identity)) yield return grant.Fact;
        // Resolving a scoped replay can advance its ledger and retire the old
        // epoch. Never keep a live Dictionary enumerator across that callback.
        foreach (var key in new List<Guid>(live.Keys))
        {
            if (!live.TryGetValue(key, out var current) || current.Scene != scene) continue;
            // A late visitor needs a full Spawn even if the last update was a Frame.
            var replay = current.Copy(); replay.Kind = WorldAuxKind.Spawn;
            yield return replay;
        }
    }

    internal void ExpireVisuals(string scene, ushort scope, ulong epoch)
    {
        if (LiveVisuals == 0) return;
        var expired = new List<Guid>();
        foreach (var pair in live)
        {
            var p = pair.Value;
            if (!p.IsDrop && p.Scene == scene && p.Scope == scope && p.Epoch < epoch) expired.Add(pair.Key);
        }
        foreach (var key in expired)
        {
            LiveVisualBytes -= live[key].VisualBytes;
            live.Remove(key);
            retired.Add(key, (scene, false));
        }
    }

    internal void ClearScene(string scene)
    {
        var remove = new List<Guid>();
        foreach (var pair in live)
        {
            if (pair.Value.Scene != scene) continue;
            remove.Add(pair.Key);
            LiveVisualBytes -= pair.Value.VisualBytes;
            if (pair.Value.IsDrop) liveDrops--;
        }
        foreach (var key in remove) live.Remove(key);
        remove.Clear();
        foreach (var pair in retired)
        {
            if (pair.Value.Scene != scene) continue;
            remove.Add(pair.Key);
            if (pair.Value.Drop) retiredDrops--;
        }
        foreach (var key in remove) retired.Remove(key);
    }

    internal void Clear()
    {
        live.Clear(); retired.Clear(); grants.Clear(); liveDrops = retiredDrops = 0;
        LiveVisualBytes = VisualRefusals = DropRefusals = 0;
    }
}
#endif

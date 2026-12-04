// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// HollowConnect.Core/BossVictoryRecovery.cs.
// Scopes each Boss victory settlement to the round, scene, and per-participant scene visits present
// when the victory is reported, ensuring one-shot revival beside a living participant.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SilkConnect.Rescue;

public sealed class BossVictoryRecovery
{
    public const double SettlementTtlSeconds = 15.0;

    private sealed class Victory
    {
        internal uint Round;
        internal string Scene = "";
        internal double Expires;
        internal Dictionary<ushort, uint> Visits = new();
        internal readonly HashSet<ushort> Used = new();
        internal readonly HashSet<ushort> Settled = new();
    }

    private readonly Dictionary<uint, Victory> victories = new();
    private uint next;

    public uint Open(uint round, string scene, IDictionary<ushort, uint> visits, double now)
    {
        foreach (var expired in victories
            .Where(p => p.Value.Expires < now || p.Value.Round != round)
            .Select(p => p.Key)
            .ToArray())
        {
            victories.Remove(expired);
        }

        if (string.IsNullOrEmpty(scene) || visits == null || visits.Count == 0 || victories.Count >= 128)
            return 0;

        uint token = ++next;
        if (token == 0) token = ++next;
        victories[token] = new Victory
        {
            Round = round,
            Scene = scene,
            Visits = new Dictionary<ushort, uint>(visits),
            Expires = now + SettlementTtlSeconds
        };
        return token;
    }

    public bool Revive(
        RescueParty party,
        ushort id,
        uint round,
        uint token,
        uint serial,
        string scene,
        uint visit,
        double now,
        out ushort survivor,
        Func<ushort, uint, bool>? occupiesVisit = null)
    {
        survivor = 0;
        if (!victories.TryGetValue(token, out var victory) ||
            victory.Round != round || victory.Scene != scene ||
            now > victory.Expires || victory.Settled.Contains(id) ||
            !victory.Visits.TryGetValue(id, out var expectedVisit) || expectedVisit != visit)
            return false;

        foreach (var participant in victory.Visits.OrderBy(p => p.Key))
        {
            if (participant.Key == id || victory.Used.Contains(participant.Key) ||
                (occupiesVisit != null && !occupiesVisit(participant.Key, participant.Value)) ||
                !party.ReviveAfterBoss(id, round, serial, scene, participant.Key, now))
                continue;

            survivor = participant.Key;
            victory.Used.Add(id);
            victory.Settled.Add(id);
            return true;
        }

        return false;
    }

    public bool Acknowledge(uint round, uint token, ushort id, string scene, uint visit, double now)
    {
        if (!victories.TryGetValue(token, out var victory) ||
            victory.Round != round || victory.Scene != scene ||
            now > victory.Expires ||
            !victory.Visits.TryGetValue(id, out var expectedVisit) || expectedVisit != visit)
            return false;

        victory.Settled.Add(id);
        return true;
    }

    public bool IsSettled(uint token, ushort id) =>
        victories.TryGetValue(token, out var victory) && victory.Settled.Contains(id);

    public void RemoveParticipant(ushort id)
    {
        foreach (var key in victories.Keys.ToArray())
        {
            var victory = victories[key];
            victory.Visits.Remove(id);
            if (victory.Visits.Count == 0) victories.Remove(key);
        }
    }

    public void Clear() => victories.Clear();
}

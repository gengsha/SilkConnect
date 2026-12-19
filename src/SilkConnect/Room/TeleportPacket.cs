using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SilkConnect.Room;

internal enum TeleportResult : byte
{
    Request = 0,
    Granted = 1,
    TargetMissing = 2,
    TargetBusy = 3,
    RequesterBusy = 4,
    SameTarget = 5,
    InvalidScene = 6
}

// Pure C# command parsing and target matching for `/tp <teammate>` (also tested in RoomRules).
// Design inspired by HollowConnect v0.3.3 TeammateTeleportCommand (GPL-3.0-only).
internal static class TeleportCommandParser
{
    internal const string Usage = "用法：/tp <队友名>；名字含空格时加引号";

    internal static bool TryParseTarget(string[] arguments, out string target, out string error)
    {
        target = "";
        error = "";
        if (arguments == null || arguments.Length < 2)
        {
            error = Usage;
            return false;
        }

        // SSMP splits chat arguments on ASCII whitespace without quote handling.
        // Rejoin arguments[1..] and parse either a single unquoted token or a quoted name.
        string raw = string.Join(" ", arguments.Skip(1)).Trim();
        if (raw.Length == 0)
        {
            error = Usage;
            return false;
        }

        if (raw[0] == '"' || raw[0] == '\'')
        {
            char quote = raw[0];
            var sb = new StringBuilder();
            bool closed = false;
            int i = 1;
            for (; i < raw.Length; i++)
            {
                if (raw[i] == quote)
                {
                    closed = true;
                    i++;
                    break;
                }
                sb.Append(raw[i]);
            }
            if (!closed || raw.Substring(i).Trim().Length > 0)
            {
                error = Usage;
                return false;
            }
            target = sb.ToString().Trim();
            if (target.Length == 0)
            {
                error = Usage;
                return false;
            }
            return true;
        }

        if (arguments.Length > 2)
        {
            error = Usage;
            return false;
        }
        target = raw;
        return true;
    }

    internal static bool TryResolveTarget(string query, IReadOnlyList<(ushort Id, string Name)> teammates,
        out ushort playerId, out string matchedName, out string error)
    {
        playerId = 0;
        matchedName = "";
        error = "";
        if (teammates.Count == 0)
        {
            error = "房间里没有其他在线队友";
            return false;
        }

        var exact = teammates.Where(t => string.Equals(t.Name, query, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (exact.Length == 1)
        {
            (playerId, matchedName) = exact[0];
            return true;
        }
        if (exact.Length > 1)
        {
            error = $"存在同名队友：{query}";
            return false;
        }

        var prefix = teammates.Where(t => t.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (prefix.Length == 1)
        {
            (playerId, matchedName) = prefix[0];
            return true;
        }
        if (prefix.Length > 1)
        {
            error = "匹配到多位队友：" + string.Join("、", prefix.Take(5).Select(p => p.Name));
            return false;
        }

        error = $"找不到在线队友：{query}";
        return false;
    }

    private static readonly string[] HazardousGateTokens =
    {
        "caravan", "travel", "cutscene", "cinematic", "wake", "memory", "curse",
        "ritual", "caged", "capture", "first", "tube", "arrive", "centipede",
        "gameend", "act3", "tiedup", "startgame", "test", "escape"
    };

    /// <summary>
    /// Selects a neutral room-entry gate from SceneTeleportMap.SceneInfo.TransitionGates for
    /// cross-scene `/tp` and `/watch` transitions. Silksong's SceneTeleportMap often places
    /// event/cutscene/caravan/cage/fast-travel gates at index 0 (for example Coral_Judge_Arena
    /// lists "door_caravanTravelEnd" first, whose Travel End FSM overwrites PlayerData.respawnScene
    /// to Coral_Judge_Arena and queues a save; Slab_03 lists "door_slabCaged" first).
    /// Ranking (single-pass, zero allocation, preserving authored order within each tier):
    ///   0: plain cardinal edge gate (leftN / rightN / topN / botN)
    ///   1: plain numbered doorway (doorN)
    ///   2: other directional gate without cutscene/first-entry markers (e.g. bot_sub)
    ///   3: generic non-special gate (no hazardous event token)
    ///   4: first non-empty gate fallback (for scenes that only author a special gate)
    /// </summary>
    internal static string? SelectEntryGate(IReadOnlyList<string>? gates)
    {
        if (gates == null || gates.Count == 0) return null;
        string? best = null;
        int bestRank = int.MaxValue;
        for (int i = 0; i < gates.Count; i++)
        {
            string? gate = gates[i];
            if (string.IsNullOrEmpty(gate)) continue;
            int rank = RankEntryGate(gate);
            if (rank < bestRank)
            {
                best = gate;
                bestRank = rank;
                if (bestRank == 0) break;
            }
        }
        return best;
    }

    private static int RankEntryGate(string gate)
    {
        if (IsPrefixPlusDigits(gate, "left") || IsPrefixPlusDigits(gate, "right") ||
            IsPrefixPlusDigits(gate, "top") || IsPrefixPlusDigits(gate, "bot"))
            return 0;

        if (IsPrefixPlusDigits(gate, "door"))
            return 1;

        if ((gate.StartsWith("left", StringComparison.OrdinalIgnoreCase) ||
             gate.StartsWith("right", StringComparison.OrdinalIgnoreCase) ||
             gate.StartsWith("top", StringComparison.OrdinalIgnoreCase) ||
             gate.StartsWith("bot", StringComparison.OrdinalIgnoreCase)) &&
            !ContainsIgnoreCase(gate, "first") &&
            !ContainsIgnoreCase(gate, "cutscene"))
            return 2;

        for (int i = 0; i < HazardousGateTokens.Length; i++)
            if (ContainsIgnoreCase(gate, HazardousGateTokens[i]))
                return 4;

        return 3;
    }

    private static bool IsPrefixPlusDigits(string value, string prefix)
    {
        if (value.Length <= prefix.Length || !value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;
        for (int i = prefix.Length; i < value.Length; i++)
        {
            char c = value[i];
            if (c < '0' || c > '9') return false;
        }
        return true;
    }

    private static bool ContainsIgnoreCase(string value, string token) =>
        value.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>
    /// Validates whether the server can grant a teleport request to a teammate.
    /// Never grants a teleport with missing or uninitialized coordinates (which would
    /// drop the traveler at scene origin (0, 0) outside offset maps such as Mount Fay).
    /// </summary>
    internal static TeleportResult EvaluateServerTarget(ushort requesterId, ushort targetId,
        bool targetConnected, string? targetScene, bool hasPosition, float x, float y)
    {
        if (!targetConnected) return TeleportResult.TargetMissing;
        if (targetId == requesterId) return TeleportResult.SameTarget;
        if (string.IsNullOrEmpty(targetScene)) return TeleportResult.TargetBusy;
        if (!hasPosition || float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y) ||
            Math.Abs(x) >= 4096f || Math.Abs(y) >= 4096f)
            return TeleportResult.TargetBusy;
        return TeleportResult.Granted;
    }
}

#if WITH_SSMP
internal sealed class TeleportPacket : SSMP.Networking.Packet.IPacketData
{
    internal string Session = "";
    internal uint Serial;
    internal ushort TargetPlayer;
    internal TeleportResult Result;
    internal string Scene = "";
    internal float X;
    internal float Y;

    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public void WriteData(SSMP.Networking.Packet.IPacket packet)
    {
        packet.Write(Session);
        packet.Write(Serial);
        packet.Write(TargetPlayer);
        packet.Write((byte)Result);
        packet.Write(Scene);
        packet.Write(X);
        packet.Write(Y);
    }

    public void ReadData(SSMP.Networking.Packet.IPacket packet)
    {
        Session = packet.ReadString();
        Serial = packet.ReadUInt();
        TargetPlayer = packet.ReadUShort();
        Result = (TeleportResult)packet.ReadByte();
        Scene = packet.ReadString();
        X = packet.ReadFloat();
        Y = packet.ReadFloat();
    }
}
#endif
